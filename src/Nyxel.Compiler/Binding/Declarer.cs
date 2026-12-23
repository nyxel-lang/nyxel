using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

/// <summary>The program after the declaration passes: its types with their members, and the scope of each file.</summary>
internal sealed class DeclaredProgram(
    ImmutableArray<SourceNamedTypeSymbol> types,
    ImmutableArray<SourceNamedTypeSymbol> extensions,
    ImmutableDictionary<SyntaxTree, ImportScope> scopes,
    SourceMethodSymbol? entryPoint,
    IReadOnlyDictionary<Symbol, List<Symbol>> implementations)
{
    public ImmutableArray<SourceNamedTypeSymbol> Types => types;

    /// <summary>The <c>extension</c> blocks (ADR-0014, ADR-0054), declared as types but no types of their own.</summary>
    public ImmutableArray<SourceNamedTypeSymbol> Extensions => extensions;

    /// <summary>The interface members each function and property implements (ADR-0052).</summary>
    public IReadOnlyDictionary<Symbol, List<Symbol>> Implementations => implementations;

    public ImmutableDictionary<SyntaxTree, ImportScope> Scopes => scopes;

    public SourceMethodSymbol? EntryPoint => entryPoint;
}

/// <summary>
/// Passes 1 to 4 of docs/design/semantic-analysis.md: types, imports, base types, member signatures. Function bodies
/// are bound afterwards, each on its own.
/// </summary>
internal sealed partial class Declarer(BinderContext context)
{
    private readonly List<SourceNamedTypeSymbol> _types = [];
    private readonly List<SourceNamedTypeSymbol> _extensions = [];

    public DeclaredProgram Declare(ImmutableArray<SyntaxTree> trees, bool needsEntryPoint)
    {
        var scopes = ImmutableDictionary.CreateBuilder<SyntaxTree, ImportScope>(ReferenceEqualityComparer.Instance);
        foreach (var tree in trees)
        {
            var ns = DeclareNamespace(tree);
            DeclareTypes(tree, ns);
            var scope = ImportScope.Create(context, tree, ns);
            scopes.Add(tree, scope);
            context.Scopes[tree] = scope;
        }
        foreach (var type in _types.Concat(_extensions))
        {
            DeclareConstraints(type.TypeParameters, scopes[type.SyntaxTree].ForMember(type, null), type.SyntaxTree, type.Accessibility == Accessibility.Public);
        }
        foreach (var type in _types)
        {
            DeclareBaseType(type);
        }
        foreach (var extension in _extensions)
        {
            DeclareExtendedType(extension, scopes[extension.SyntaxTree]);
        }
        BreakInheritanceCycles();
        foreach (var type in _types.Concat(_extensions))
        {
            DeclareMembers(type, scopes[type.SyntaxTree]);
        }
        // The types written so far are checked against the constraints: new() asks for the inits of the type arguments,
        // unmanaged for their fields.
        context.MembersDeclared();
        CheckExtensions();
        foreach (var type in _types.Where(t => t.TypeKind == TypeKind.Struct))
        {
            CheckStructLayout(type);
        }
        // The values of the cases can name constants of any type, so they come once every member is declared.
        foreach (var type in _types.Where(t => t.TypeKind == TypeKind.Enum))
        {
            CheckCaseValues(type);
        }
        CheckInheritance();
        var entryPoint = needsEntryPoint ? FindEntryPoint() : null;
        return new DeclaredProgram([.. _types], [.. _extensions], scopes.ToImmutable(), entryPoint, _implementations);
    }

    private NamespaceSymbol DeclareNamespace(SyntaxTree tree)
    {
        var ns = context.Table.GlobalNamespace;
        if (tree.Root.Namespace is { } declaration)
        {
            foreach (var part in NameParts(declaration.Name))
            {
                ns = ns.GetOrAddNamespace(part);
            }
        }
        return ns;

        static IEnumerable<string> NameParts(NameSyntax name) => name switch
        {
            QualifiedNameSyntax qualified => NameParts(qualified.Left).Append(qualified.Right.Identifier.Text),
            SimpleNameSyntax simple when !simple.Identifier.IsMissing => [simple.Identifier.Text],
            _ => [],
        };
    }

    private void DeclareTypes(SyntaxTree tree, NamespaceSymbol ns)
    {
        foreach (var member in tree.Root.Members)
        {
            switch (member)
            {
                case TypeDeclarationSyntax { Kind: SyntaxKind.ClassDeclaration or SyntaxKind.StructDeclaration or SyntaxKind.InterfaceDeclaration } declaration:
                    DeclareType(tree, ns, declaration, declaration.Identifier);
                    break;
                case EnumDeclarationSyntax enumeration when enumeration.IsStruct || enumeration.IsClass || enumeration.Cases.All(c => c.ParameterList is null):
                    DeclareType(tree, ns, enumeration, enumeration.Identifier);
                    break;
                case EnumDeclarationSyntax:
                    // An enum with data that says neither 'struct enum' nor 'class enum' was reported by the parser (NYX1235).
                    break;
                case ExtensionDeclarationSyntax extension:
                    DeclareExtension(tree, ns, extension);
                    break;
                default:
                    context.Report(DiagnosticDescriptors.NotSupportedYet, tree, DeclarationKeyword(member), Describe(member));
                    break;
            }
        }
    }

    private void DeclareType(SyntaxTree tree, NamespaceSymbol ns, MemberDeclarationSyntax declaration, SyntaxToken identifier)
    {
        if (identifier.IsMissing)
        {
            return;
        }
        // Pool and Pool<T> would be two types to .NET, but one name in Nyxel's messages and to its readers.
        if (ns.GetTypes(identifier.Text).Any(t => t is SourceNamedTypeSymbol))
        {
            context.Report(DiagnosticDescriptors.DuplicateTypeName, tree, identifier, identifier.Text, ns.IsGlobal ? "(global)" : ns.FullName);
            return;
        }
        var type = new SourceNamedTypeSymbol(declaration, tree, ns);
        type.DeclaredTypeParameters = DeclareTypeParameters(type, type.TypeParameterList, tree, []);
        ns.AddType(type);
        _types.Add(type);
        CheckTypeModifiers(type);
    }

    private void DeclareBaseType(SourceNamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            // An enum is a System.Enum (HasFlag, ToString); its underlying type follows the colon, int if none
            // (ADR-0024). The parser checked that only one integer type can be there; an interface it reported.
            type.DeclaredBaseType = context.GetSpecialType(SpecialType.System_Enum);
            var underlying = type.BaseList is { Types: { Count: 1 } types } && types[0] is PredefinedTypeSyntax predefined
                ? context.GetPredefinedType(predefined.Keyword.Kind)
                : null;
            type.DeclaredEnumUnderlyingType = underlying is not null && Conversions.IsWholeNumber(underlying.SpecialType) ? underlying : context.Int;
            return;
        }
        DeclareBaseList(type);
    }

    private void DeclareMembers(SourceNamedTypeSymbol type, ImportScope fileScope)
    {
        var tree = type.SyntaxTree;
        var scope = fileScope.ForMember(type, null);
        var names = new HashSet<string>();
        var overrideNames = new HashSet<string>();
        var hasInit = false;
        var hasUnnamedInit = false;
        var isEnum = type.IsDeclaredEnum;
        var isExtension = type.IsExtension;
        if (type.Syntax is EnumDeclarationSyntax enumeration)
        {
            // Without written values the cases count from 0 in order, missing names included, as in C#.
            for (var ordinal = 0; ordinal < enumeration.Cases.Count; ordinal++)
            {
                var @case = enumeration.Cases[ordinal];
                if (!@case.Identifier.IsMissing && CheckName(@case.Identifier))
                {
                    var symbol = new SourceEnumCaseSymbol(type, @case, ordinal, context.Constants);
                    symbol.DeclaredItems = DeclareCaseItems(symbol, scope);
                    type.AddMember(symbol);
                }
            }
        }
        var isInterface = type.TypeKind == TypeKind.Interface;
        foreach (var member in type.MemberSyntaxes)
        {
            // An enum's 'protected' was reported by the parser (NYX1207).
            if (type.TypeKind == TypeKind.Struct && !isEnum)
            {
                CheckNotProtected(tree, member.Modifiers);
            }
            if (isExtension)
            {
                CheckExtensionMemberModifiers(type, member);
            }
            else if (!isEnum)
            {
                CheckMemberModifiers(type, member);
            }
            switch (member)
            {
                case FieldDeclarationSyntax or InitDeclarationSyntax when isInterface:
                    context.Report(DiagnosticDescriptors.InterfaceMemberKind, tree, DeclarationKeyword(member), member is InitDeclarationSyntax ? "an init" : "a field");
                    break;
                case FieldDeclarationSyntax or InitDeclarationSyntax or EventDeclarationSyntax when isExtension:
                    // A static let too: C#'s extension blocks hold no fields (CS9282), and the extended type's values
                    // are held by the type (ADR-0014).
                    context.Report(DiagnosticDescriptors.ExtensionMemberKind, tree, DeclarationKeyword(member),
                        member switch { InitDeclarationSyntax => "an init", EventDeclarationSyntax => "an event", _ => "a field" });
                    break;
                case IndexerDeclarationSyntax when isExtension:
                    // Reported by the parser (NYX1202): C# 14's extension blocks have no indexers.
                    break;
                case PropertyDeclarationSyntax property when isExtension && !property.Identifier.IsMissing && !CheckExtensionProperty(type, property):
                    break;
                case PropertyDeclarationSyntax property when !property.Identifier.IsMissing:
                    if (isEnum && property.AccessorList.Accessors.FirstOrDefault(a => a.Kind == SyntaxKind.SetAccessorDeclaration) is { } setter)
                    {
                        context.Report(DiagnosticDescriptors.NotSupportedYet, tree, setter.Keyword, "A 'set' in an enum");
                        break;
                    }
                    if (CheckName(property.Identifier))
                    {
                        type.AddMember(DeclareProperty(type, property, scope));
                    }
                    break;
                case FieldDeclarationSyntax field when isEnum && !(field.Keyword.Kind == SyntaxKind.LetKeyword && field.Modifiers.Any(m => m.Kind == SyntaxKind.StaticKeyword)):
                case InitDeclarationSyntax when isEnum:
                    // An enum has no storage besides its cases, only static let (ADR-0045); the parser reported these (NYX1206).
                    break;
                case FieldDeclarationSyntax field when !field.Identifier.IsMissing:
                    if (CheckName(field.Identifier))
                    {
                        var fieldType = field.TypeAnnotation is { } annotation ? scope.BindType(annotation.Type) : ErrorTypeSymbol.Instance;
                        type.AddMember(new SourceFieldSymbol(type, field, fieldType, context.Constants));
                    }
                    break;
                case FunctionDeclarationSyntax function when !function.Identifier.IsMissing:
                    // A .NET base type's virtual functions may be overloaded; each can be overridden (ADR-0011), and
                    // two overrides of the same one are reported with the overrides.
                    var isOverride = function.Modifiers.Any(m => m.Kind == SyntaxKind.OverrideKeyword) && !isExtension;
                    if (isOverride ? CheckOverrideName(function.Identifier) : CheckName(function.Identifier))
                    {
                        type.AddMember(DeclareFunction(type, function, scope));
                    }
                    break;
                case InitDeclarationSyntax init:
                    // At most one init without a name; the named ones share the names of the other members, since
                    // C# sees each as a static method by that name (ADR-0008). Either kind keeps the implicit init away.
                    if (init.Identifier is { } initName)
                    {
                        hasInit = true;
                        if (!initName.IsMissing && CheckName(initName))
                        {
                            type.AddMember(DeclareInit(type, init, scope));
                        }
                        break;
                    }
                    if (hasUnnamedInit)
                    {
                        context.Report(DiagnosticDescriptors.DuplicateMemberName, tree, init.InitKeyword, "init", type.Name);
                        break;
                    }
                    hasInit = hasUnnamedInit = true;
                    type.AddMember(DeclareInit(type, init, scope));
                    break;
                case FieldDeclarationSyntax or FunctionDeclarationSyntax or PropertyDeclarationSyntax:
                    break;
                default:
                    context.Report(DiagnosticDescriptors.NotSupportedYet, tree, DeclarationKeyword(member), Describe(member));
                    break;
            }
        }

        if (!hasInit && !isEnum && !isInterface && !isExtension)
        {
            // A class without an init gets a public one without parameters, if every field has a value (ADR-0013).
            type.AddMember(new SourceMethodSymbol(type, null, MethodSymbol.ConstructorName, MethodKind.Constructor, isStatic: false)
            {
                DeclaredReturnType = context.Void,
            });
        }
        // A field, or an auto property (ADR-0044), without an initial value is set by every init.
        foreach (var field in type.GetMembers().OfType<SourceFieldSymbol>())
        {
            if (field.Syntax.Initializer is null && (!hasInit || field.IsStatic))
            {
                context.Report(DiagnosticDescriptors.FieldNeedsInitialValue, tree, field.Syntax.Identifier, field.Name);
            }
        }
        foreach (var property in type.GetMembers().OfType<SourcePropertySymbol>().Where(p => p.IsAuto))
        {
            if (property.Syntax.Initializer is null && (!hasInit || property.IsStatic))
            {
                context.Report(DiagnosticDescriptors.FieldNeedsInitialValue, tree, property.Syntax.Identifier, property.Name);
            }
        }

        // An extension's names are checked with those of the namespace's other extensions of its type (ADR-0054).
        bool CheckName(SyntaxToken identifier)
        {
            if (names.Add(identifier.Text) || isExtension)
            {
                return true;
            }
            context.Report(DiagnosticDescriptors.DuplicateMemberName, tree, identifier, identifier.Text, type.Name);
            return false;
        }

        // Several overrides may share a name, one per overload of the base type's function; nothing else may.
        bool CheckOverrideName(SyntaxToken identifier)
        {
            if (overrideNames.Contains(identifier.Text))
            {
                return true;
            }
            if (!CheckName(identifier))
            {
                return false;
            }
            overrideNames.Add(identifier.Text);
            return true;
        }
    }

    private SourceMethodSymbol DeclareFunction(SourceNamedTypeSymbol type, FunctionDeclarationSyntax syntax, ImportScope scope)
    {
        var tree = type.SyntaxTree;
        var parameters = syntax.ParameterList.Parameters;
        var self = parameters.Count > 0 ? parameters[0] as SelfParameterSyntax : null;
        var method = new SourceMethodSymbol(type, syntax, syntax.Identifier.Text, MethodKind.Ordinary, isStatic: self is null)
        {
            HasVarSelf = self?.VarKeyword is not null,
        };
        // An enum's 'var self' was reported by the parser (NYX1208).
        if (self?.VarKeyword is { } extensionVarKeyword && type.IsExtension)
        {
            CheckExtensionVarSelf(type, extensionVarKeyword);
        }
        else if (self?.VarKeyword is { } varKeyword && type.TypeKind == TypeKind.Class && !type.IsDeclaredEnum)
        {
            context.Report(DiagnosticDescriptors.VarSelfInClass, tree, varKeyword);
        }
        if (syntax.Modifiers.FirstOrDefault(m => m.Kind == SyntaxKind.AsyncKeyword) is { } asyncKeyword)
        {
            context.Report(DiagnosticDescriptors.NotSupportedYet, tree, asyncKeyword, "'async'");
        }
        CheckBody(type, method);
        method.DeclaredTypeParameters = DeclareTypeParameters(method, syntax.TypeParameterList, tree, type.TypeParameters);
        var methodScope = scope.WithTypeParameters(method.TypeParameters);
        if (!method.TypeParameters.IsEmpty)
        {
            DeclareConstraints(method.TypeParameters, methodScope, tree, isPublic: type.Accessibility == Accessibility.Public && method.Accessibility is Accessibility.Public or Accessibility.Protected);
        }
        method.DeclaredParameters = DeclareParameters(method, parameters.Skip(self is null ? 0 : 1), methodScope);
        method.DeclaredReturnType = syntax.ReturnType is { } returnType ? methodScope.BindType(returnType.Type) : context.Void;
        return method;
    }

    /// <summary>
    /// A property and its accessors (ADR-0011, ADR-0044): all with bodies or none, an initial value only without
    /// bodies, a <c>get</c> always, <c>set(value)</c> named when it has a body, and visibility on accessors as in C#.
    /// </summary>
    private SourcePropertySymbol DeclareProperty(SourceNamedTypeSymbol type, PropertyDeclarationSyntax syntax, ImportScope scope)
    {
        var tree = type.SyntaxTree;
        var propertyType = scope.BindType(syntax.TypeAnnotation.Type);
        var property = new SourcePropertySymbol(type, syntax, propertyType);

        var accessors = syntax.AccessorList.Accessors;
        var withBodies = accessors.Count(a => a.Body is not null || a.ExpressionBody is not null);
        if (withBodies > 0 && withBodies < accessors.Count)
        {
            context.Report(DiagnosticDescriptors.AccessorBodiesMixed, tree, syntax.Identifier, property.Name);
        }
        if (property.IsAbstract)
        {
            CheckAbstractProperty(type, property, withBodies > 0);
        }
        else if (withBodies > 0 && syntax.Initializer is { } initializer)
        {
            context.Report(DiagnosticDescriptors.ComputedPropertyInitializer, tree, initializer, property.Name);
        }

        foreach (var accessor in accessors)
        {
            var isGet = accessor.Kind == SyntaxKind.GetAccessorDeclaration;
            if ((isGet ? property.Getter : property.Setter) is not null)
            {
                context.Report(DiagnosticDescriptors.DuplicateAccessor, tree, accessor.Keyword, property.Name, accessor.Keyword.Text);
                continue;
            }
            var method = new SourceMethodSymbol(type, accessor, property.Name, isGet ? MethodKind.PropertyGet : MethodKind.PropertySet, property.IsStatic)
            {
                Property = property,
                DeclaredReturnType = isGet ? propertyType : context.Void,
            };
            if (!isGet)
            {
                var hasBody = accessor.Body is not null || accessor.ExpressionBody is not null;
                if (hasBody && accessor.Parameter is null)
                {
                    context.Report(DiagnosticDescriptors.SetterNeedsParameter, tree, accessor.Keyword);
                }
                else if (!hasBody && accessor.Parameter is { } parameter)
                {
                    context.Report(DiagnosticDescriptors.AutoSetterParameter, tree, parameter, parameter.Identifier.Text);
                }
                else if (accessor.Parameter is { Identifier.IsMissing: false } value)
                {
                    method.DeclaredParameters = [new SourceParameterSymbol(method, value, value.Identifier, propertyType, 0)];
                }
            }
            if (isGet)
            {
                property.Getter = method;
            }
            else
            {
                property.Setter = method;
            }
        }
        if (property.Getter is null)
        {
            context.Report(DiagnosticDescriptors.PropertyNeedsGetter, tree, syntax.Identifier, property.Name, SymbolDisplay.FormatType(propertyType));
        }
        CheckAccessorVisibility(type, property);
        return property;
    }

    /// <summary>
    /// <c>private set</c> (ADR-0011, rules as in C#): only <c>private</c> or <c>protected</c>, on one of the two accessors
    /// of a property that has both, and narrower than the property itself.
    /// </summary>
    private void CheckAccessorVisibility(SourceNamedTypeSymbol type, SourcePropertySymbol property)
    {
        var tree = type.SyntaxTree;
        var narrowed = false;
        foreach (var accessor in property.Syntax.AccessorList.Accessors)
        {
            if (type.TypeKind == TypeKind.Struct)
            {
                CheckNotProtected(tree, accessor.Modifiers);
            }
            foreach (var modifier in accessor.Modifiers)
            {
                if (type.TypeKind == TypeKind.Struct && modifier.Kind == SyntaxKind.ProtectedKeyword)
                {
                    continue;
                }
                var reason = modifier.Kind is not (SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword)
                    ? "an accessor can only narrow the property's visibility, with 'private' or 'protected'"
                    : narrowed ? "only one of 'get' and 'set' can have a visibility of its own"
                    : property.Getter is null || property.Setter is null ? "only a property with both 'get' and 'set' can narrow one of them"
                    : SourceMethodSymbol.AccessorAccessibility(accessor.Modifiers) >= property.Accessibility
                        ? $"the property itself is {(property.Accessibility == Accessibility.Private ? "private" : "protected")}, so this narrows nothing"
                    : null;
                if (reason is not null)
                {
                    context.Report(DiagnosticDescriptors.AccessorVisibility, tree, modifier, modifier.Text, accessor.Keyword.Text, reason);
                }
                narrowed |= modifier.Kind is SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword;
            }
        }
    }

    /// <summary>A struct can't be inherited, so nothing in it is <c>protected</c>.</summary>
    private void CheckNotProtected(SyntaxTree tree, SyntaxList<SyntaxToken> modifiers)
    {
        if (modifiers.FirstOrDefault(m => m.Kind == SyntaxKind.ProtectedKeyword) is { } protectedKeyword)
        {
            context.Report(DiagnosticDescriptors.ProtectedInStruct, tree, protectedKeyword);
        }
    }

    /// <summary>
    /// A struct holds its fields in place, so it can't contain itself, directly or through other structs (C#'s
    /// CS0523). <c>S?</c> of a struct contains an <c>S</c> too, and so does a <c>KeyValuePair&lt;int, S&gt;</c>.
    /// </summary>
    private void CheckStructLayout(SourceNamedTypeSymbol type)
    {
        foreach (var (name, location, memberType) in StoredMembers(type))
        {
            if (Contains(memberType, type, []))
            {
                context.Report(DiagnosticDescriptors.StructContainsItself, type.SyntaxTree, location, type.Name, name);
            }
        }

        // A generic struct with any type arguments holds what its definition holds (S<int> in S<T> is S again).
        static bool Contains(TypeSymbol memberType, SourceNamedTypeSymbol target, HashSet<SourceNamedTypeSymbol> visited)
        {
            var stored = memberType is NullableTypeSymbol { UnderlyingType.IsValueType: true } nullable ? nullable.UnderlyingType : memberType;
            // A C# struct may hold its type arguments: KeyValuePair<int, S>.
            if (stored is ConstructedNamedTypeSymbol { TypeKind: TypeKind.Struct, OriginalDefinition: MetadataNamedTypeSymbol definition } constructed)
            {
                return definition.StoredTypeArguments.Any(t => Contains(constructed.TypeMap.Substitute(t), target, visited));
            }
            if (stored is not NamedTypeSymbol { OriginalDefinition: SourceNamedTypeSymbol { TypeKind: TypeKind.Struct } structType })
            {
                return false;
            }
            return ReferenceEquals(structType, target)
                || (visited.Add(structType) && StoredMembers(structType).Any(m => Contains(m.Type, target, visited)));
        }
    }

    /// <summary>What a value of a Nyxel type holds: its fields and auto-properties; a struct enum's case data too (ADR-0024).</summary>
    internal static IEnumerable<(string Name, SyntaxNode Location, TypeSymbol Type)> StoredMembers(SourceNamedTypeSymbol type) =>
        type.GetMembers().SelectMany(m => m switch
        {
            SourceFieldSymbol { IsStatic: false } field => [(field.Name, (SyntaxNode)field.Syntax.Identifier, field.Type)],
            SourcePropertySymbol { IsStatic: false, IsAuto: true } property => [(property.Name, property.Syntax.Identifier, property.Type)],
            SourceEnumCaseSymbol @case => @case.Items.OfType<SourceParameterSymbol>().Select(i => (i.Name, (SyntaxNode)i.Identifier, i.Type)),
            _ => [],
        });

    private SourceMethodSymbol DeclareInit(SourceNamedTypeSymbol type, InitDeclarationSyntax syntax, ImportScope scope)
    {
        var method = new SourceMethodSymbol(type, syntax, syntax.Identifier?.Text ?? MethodSymbol.ConstructorName, MethodKind.Constructor, isStatic: false);
        method.DeclaredParameters = DeclareParameters(method, syntax.ParameterList.Parameters, scope);
        method.DeclaredReturnType = context.Void;
        return method;
    }

    private ImmutableArray<ParameterSymbol> DeclareParameters(SourceMethodSymbol method, IEnumerable<BaseParameterSyntax> parameters, ImportScope scope)
    {
        var tree = method.ContainingType.SyntaxTree;
        var result = ImmutableArray.CreateBuilder<ParameterSymbol>();
        var names = new HashSet<string>();
        ParameterSyntax? firstOptional = null;
        foreach (var parameter in parameters.OfType<ParameterSyntax>())
        {
            if (parameter.RefKindKeyword is { } refKind)
            {
                context.Report(DiagnosticDescriptors.NotSupportedYet, tree, refKind, $"'{refKind.Text}' parameters");
            }
            // The values themselves are bound with the bodies; parameters with them go last, as in C# (CS1737).
            if (parameter.Default is not null)
            {
                firstOptional ??= parameter;
            }
            else if (firstOptional is not null && !parameter.Identifier.IsMissing)
            {
                context.Report(DiagnosticDescriptors.OptionalParameterBeforeRequired, tree, parameter.Identifier, parameter.Identifier.Text, firstOptional.Identifier.Text);
            }
            if (!parameter.Identifier.IsMissing && !names.Add(parameter.Identifier.Text))
            {
                var first = parameters.OfType<ParameterSyntax>().First(p => p.Identifier.Text == parameter.Identifier.Text);
                context.Report(DiagnosticDescriptors.NameAlreadyDeclared, tree, parameter.Identifier, parameter.Identifier.Text,
                    tree.Text.GetLinePosition(first.Identifier.Position).Line + 1);
            }
            else if (method.TypeParameters.Any(t => t.Name == parameter.Identifier.Text))
            {
                // A function's documentation names both with '- Parameter', so they can't share a name (ADR-0035).
                context.Report(DiagnosticDescriptors.TypeParameterNameTaken, tree, parameter.Identifier, parameter.Identifier.Text, $"a type parameter of '{method.Name}'");
            }
            var type = parameter.Type is { } typeSyntax ? scope.BindType(typeSyntax) : ErrorTypeSymbol.Instance;
            result.Add(new SourceParameterSymbol(method, parameter, type, result.Count));
        }
        return result.ToImmutable();
    }

    /// <summary>
    /// The data of a case, <c>case Burn(Amount: int, Seconds: float)</c>: named and typed as the elements of a tuple
    /// type (ADR-0024), so no default values and no <c>ref</c>.
    /// </summary>
    private ImmutableArray<ParameterSymbol> DeclareCaseItems(SourceEnumCaseSymbol @case, ImportScope scope)
    {
        if (@case.Syntax.ParameterList is not { } list)
        {
            return [];
        }
        var tree = @case.ContainingType.SyntaxTree;
        var result = ImmutableArray.CreateBuilder<ParameterSymbol>();
        var names = new HashSet<string>();
        foreach (var item in list.Parameters.OfType<ParameterSyntax>())
        {
            if (item.RefKindKeyword is { } refKind)
            {
                context.Report(DiagnosticDescriptors.NotSupportedYet, tree, refKind, $"'{refKind.Text}' in the data of a case");
            }
            if (item.Default is { } defaultValue)
            {
                context.Report(DiagnosticDescriptors.NotSupportedYet, tree, defaultValue, "A default value in the data of a case");
            }
            if (!item.Identifier.IsMissing && !names.Add(item.Identifier.Text))
            {
                var first = list.Parameters.OfType<ParameterSyntax>().First(p => p.Identifier.Text == item.Identifier.Text);
                context.Report(DiagnosticDescriptors.NameAlreadyDeclared, tree, item.Identifier, item.Identifier.Text,
                    tree.Text.GetLinePosition(first.Identifier.Position).Line + 1);
            }
            var type = item.Type is { } typeSyntax ? scope.BindType(typeSyntax) : ErrorTypeSymbol.Instance;
            result.Add(new SourceParameterSymbol(@case, item, type, result.Count));
        }
        return result.ToImmutable();
    }

    /// <summary>
    /// Two cases of an enum can't have the same value (ADR-0040): a case is one of several choices. Working the values
    /// out also reports a value that isn't a constant or doesn't fit.
    /// </summary>
    private void CheckCaseValues(SourceNamedTypeSymbol type)
    {
        var seen = new Dictionary<object, SourceEnumCaseSymbol>();
        foreach (var @case in type.Cases)
        {
            if (@case.ConstantValue is not { } value)
            {
                continue;
            }
            if (seen.TryGetValue(value, out var first))
            {
                context.Report(DiagnosticDescriptors.DuplicateCaseValue, type.SyntaxTree, @case.Syntax.Identifier, @case.Name, first.Name, value, type.Name);
            }
            else
            {
                seen.Add(value, @case);
            }
        }
    }

    /// <summary>The <c>Main</c> without <c>self</c> to start the program from (ADR-0036).</summary>
    private SourceMethodSymbol? FindEntryPoint()
    {
        var valid = new List<SourceMethodSymbol>();
        // An enum's functions become C# extension members, which can't be an entry point; so it is for every enum.
        foreach (var main in _types.Where(t => !t.IsDeclaredEnum).SelectMany(t => t.GetMembers("Main")).OfType<SourceMethodSymbol>().Where(m => m.IsStatic))
        {
            var tree = main.ContainingType.SyntaxTree;
            if (main.IsGeneric || main.ContainingType.Arity > 0)
            {
                context.Report(DiagnosticDescriptors.GenericEntryPoint, tree, main.NameLocation);
                continue;
            }
            if (main.IsAsync)
            {
                context.Report(DiagnosticDescriptors.AsyncEntryPoint, tree, main.NameLocation);
                continue;
            }
            var parameters = main.Parameters;
            var parametersOk = parameters.Length == 0
                || parameters is [{ Type: ArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_String } }];
            var returnOk = main.ReturnsVoid || main.ReturnType.SpecialType == SpecialType.System_Int32 || main.ReturnType.IsError;
            if (!parametersOk || !returnOk)
            {
                context.Report(DiagnosticDescriptors.BadEntryPointSignature, tree, main.NameLocation);
                continue;
            }
            valid.Add(main);
        }
        if (valid.Count == 0)
        {
            if (!_types.SelectMany(t => t.GetMembers("Main")).Any())
            {
                context.Diagnostics.Report(DiagnosticDescriptors.NoEntryPoint, Location.None);
            }
            return null;
        }
        if (valid.Count > 1)
        {
            context.Report(DiagnosticDescriptors.MultipleEntryPoints, valid[1].ContainingType.SyntaxTree, valid[1].NameLocation,
                $"{valid[0].ContainingType.Name}.Main", $"{valid[1].ContainingType.Name}.Main");
        }
        return valid[0];
    }

    private static SyntaxNode DeclarationKeyword(MemberDeclarationSyntax member) => member switch
    {
        TypeDeclarationSyntax type => type.Keyword,
        EnumDeclarationSyntax enumeration => enumeration.EnumKeyword,
        ExtensionDeclarationSyntax extension => extension.ExtensionKeyword,
        PropertyDeclarationSyntax or IndexerDeclarationSyntax or EventDeclarationSyntax or OperatorDeclarationSyntax =>
            member.GetChildren().OfType<SyntaxToken>().First(t => t.Kind is SyntaxKind.PropertyKeyword or SyntaxKind.EventKeyword or SyntaxKind.OperatorKeyword),
        _ => member,
    };

    private static string Describe(MemberDeclarationSyntax member) => member switch
    {
        TypeDeclarationSyntax { Kind: SyntaxKind.StructDeclaration } => "A struct",
        TypeDeclarationSyntax { Kind: SyntaxKind.InterfaceDeclaration } => "An interface",
        TypeDeclarationSyntax => "A nested type",
        EnumDeclarationSyntax => "An enum",
        ExtensionDeclarationSyntax => "An extension",
        PropertyDeclarationSyntax => "A property",
        IndexerDeclarationSyntax => "An indexer",
        EventDeclarationSyntax => "An event",
        OperatorDeclarationSyntax => "An operator",
        _ => "This declaration",
    };
}
