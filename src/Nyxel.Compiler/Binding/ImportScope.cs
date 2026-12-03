using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// The names one file sees (ADR-0012, ADR-0033): the types of its own namespace and the namespaces around it, then
/// those of its imports, and the namespace aliases written with <c>under</c>. Resolves the types written in the file.
/// Inside a generic type or function the scope has its type parameters too (<see cref="WithTypeParameters"/>), which
/// come before every other name.
/// </summary>
internal sealed class ImportScope
{
    private readonly BinderContext _context;
    private readonly ImmutableArray<NamespaceSymbol> _imports;
    private readonly Dictionary<string, NamespaceSymbol> _aliases;

    // Outermost first: a type's, then a function's.
    private readonly ImmutableArray<TypeParameterSymbol> _typeParameters;

    private ImportScope(BinderContext context, SyntaxTree tree, NamespaceSymbol ns, ImmutableArray<NamespaceSymbol> imports, Dictionary<string, NamespaceSymbol> aliases,
        ImmutableArray<TypeParameterSymbol> typeParameters)
    {
        _context = context;
        Tree = tree;
        Namespace = ns;
        _imports = imports;
        _aliases = aliases;
        _typeParameters = typeParameters;
    }

    public SyntaxTree Tree { get; }

    /// <summary>The namespace the file declares its types in; the global namespace without a <c>namespace</c> line.</summary>
    public NamespaceSymbol Namespace { get; }

    public static ImportScope Create(BinderContext context, SyntaxTree tree, NamespaceSymbol ns)
    {
        var imports = ImmutableArray.CreateBuilder<NamespaceSymbol>();
        var aliases = new Dictionary<string, NamespaceSymbol>();
        foreach (var import in tree.Root.Imports)
        {
            if (import.Name.GetFirstToken().IsMissing || import.Name.GetLastToken().IsMissing)
            {
                continue;
            }
            var imported = FindNamespace(context.Table.GlobalNamespace, import.Name);
            if (imported is null)
            {
                context.Report(DiagnosticDescriptors.NamespaceNotFound, tree, import.Name, import.Name.ToString());
                continue;
            }
            if (import.Alias is { IsMissing: false } alias)
            {
                aliases.TryAdd(alias.Text, imported);
            }
            else if (import.Alias is null)
            {
                imports.Add(imported);
            }
        }
        return new ImportScope(context, tree, ns, imports.ToImmutable(), aliases, []);
    }

    /// <summary>The scope inside a generic type or function: its type parameters, after those already in scope.</summary>
    public ImportScope WithTypeParameters(ImmutableArray<TypeParameterSymbol> typeParameters) =>
        typeParameters.IsEmpty ? this : new(_context, Tree, Namespace, _imports, _aliases, _typeParameters.AddRange(typeParameters));

    /// <summary>The scope of a member: the file's, with the type parameters of its type and of the function itself.</summary>
    public ImportScope ForMember(NamedTypeSymbol type, MethodSymbol? method) =>
        WithTypeParameters(type.TypeParameters).WithTypeParameters(method?.TypeParameters ?? []);

    /// <summary>The type parameter of this name in scope, the innermost one first.</summary>
    public TypeParameterSymbol? LookupTypeParameter(string name)
    {
        for (var i = _typeParameters.Length - 1; i >= 0; i--)
        {
            if (_typeParameters[i].Name == name)
            {
                return _typeParameters[i];
            }
        }
        return null;
    }

    /// <summary><c>System.Collections.Generic</c> from the global namespace, or null.</summary>
    public static NamespaceSymbol? FindNamespace(NamespaceSymbol global, NameSyntax name) => name switch
    {
        IdentifierNameSyntax identifier => global.GetNamespace(identifier.Identifier.Text),
        QualifiedNameSyntax qualified when qualified.Right is IdentifierNameSyntax right =>
            FindNamespace(global, qualified.Left)?.GetNamespace(right.Identifier.Text),
        _ => null,
    };

    /// <summary>
    /// What a name without a qualifier means as a type or namespace: a type of the file's namespace or one around it,
    /// then a type of an import, then an alias or a namespace. Null when it is none of them; two imports with the
    /// type are reported as ambiguous.
    /// </summary>
    public Symbol? LookupTypeOrNamespace(string name, int arity, SyntaxNode location)
    {
        if (arity == 0 && LookupTypeParameter(name) is { } typeParameter)
        {
            return typeParameter;
        }
        for (var ns = Namespace; ns != null; ns = ns.ContainingNamespace)
        {
            var own = ns.GetTypes(name).Where(t => t.Arity == arity).ToList();
            if (own.Count > 0)
            {
                return own[0];
            }
        }

        var imported = _imports.SelectMany(ns => ns.GetTypes(name)).Where(t => t.Arity == arity).Distinct().ToList();
        if (imported.Count > 1)
        {
            _context.Report(DiagnosticDescriptors.AmbiguousType, Tree, location, name, QualifiedName(imported[0]), QualifiedName(imported[1]));
            return ErrorTypeSymbol.Instance;
        }
        if (imported.Count == 1)
        {
            return imported[0];
        }

        if (arity == 0)
        {
            if (_aliases.TryGetValue(name, out var aliased))
            {
                return aliased;
            }
            for (var ns = Namespace; ns != null; ns = ns.ContainingNamespace)
            {
                if (ns.GetNamespace(name) is { } child)
                {
                    return child;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Where extensions are looked for, layer by layer as types are (ADR-0033, ADR-0051): the file's namespace and each
    /// one around it to the global namespace, then the imports together. A namespace imported under an alias isn't
    /// among them, as in C#: its types and extensions are reached through the alias.
    /// </summary>
    public IEnumerable<ImmutableArray<NamespaceSymbol>> ExtensionLayers()
    {
        for (var ns = Namespace; ns != null; ns = ns.ContainingNamespace)
        {
            yield return [ns];
        }
        if (!_imports.IsEmpty)
        {
            yield return [.. _imports.Distinct()];
        }
    }

    /// <summary>The type a type annotation names. Problems are reported and give the error type.</summary>
    public TypeSymbol BindType(TypeSyntax syntax)
    {
        if (syntax.GetFirstToken().IsMissing && syntax.GetLastToken().IsMissing)
        {
            return ErrorTypeSymbol.Instance;
        }
        switch (syntax)
        {
            case PredefinedTypeSyntax predefined:
                return (TypeSymbol?)_context.GetPredefinedType(predefined.Keyword.Kind) ?? ErrorTypeSymbol.Instance;
            case ArrayTypeSyntax array:
                var element = BindType(array.ElementType);
                return element.IsError ? element : _context.Table.GetArrayType(element, array.Rank);
            case NameSyntax name:
                return BindNamespaceOrType(name) switch
                {
                    TypeSymbol type => type,
                    NamespaceSymbol ns => Error(DiagnosticDescriptors.TypeNotFound, name, ns.FullName),
                    _ => ErrorTypeSymbol.Instance,
                };
            case NullableTypeSyntax nullable:
                var underlying = BindType(nullable.ElementType);
                // T? must say whether it is a reference that may be null or a Nullable<T> (ADR-0031).
                if (underlying is TypeParameterSymbol { IsValueType: false, IsReferenceType: false } typeParameter)
                {
                    return Error(DiagnosticDescriptors.NullableTypeParameter, syntax, typeParameter.Name);
                }
                return _context.Table.GetNullableType(underlying);
            case FunctionTypeSyntax { AsyncKeyword: { } asyncKeyword }:
                return Error(DiagnosticDescriptors.NotSupportedYet, asyncKeyword, "An 'async' function type");
            case FunctionTypeSyntax function:
                return BindFunctionType(function);
            case TupleTypeSyntax:
                return Error(DiagnosticDescriptors.NotSupportedYet, syntax, "A tuple type");
            default:
                return ErrorTypeSymbol.Instance;
        }
    }

    /// <summary><c>func(A, B) -&gt; R</c> is .NET's <c>Func&lt;A, B, R&gt;</c>, <c>func(A)</c> its <c>Action&lt;A&gt;</c> (ADR-0012).</summary>
    private TypeSymbol BindFunctionType(FunctionTypeSyntax syntax)
    {
        var parameters = syntax.ParameterTypes.Select(BindType).ToImmutableArray();
        var returnType = syntax.ReturnType is { } clause ? BindType(clause.Type) : _context.Void;
        if (parameters.Any(p => p.IsError) || returnType.IsError)
        {
            return ErrorTypeSymbol.Instance;
        }
        return (TypeSymbol?)_context.Table.GetFunctionType(parameters, returnType)
            ?? Error(DiagnosticDescriptors.NotSupportedYet, syntax, "A function type with more than 16 parameters");
    }

    /// <summary>A name in a type position: a type, a namespace (the left of a qualified name), or null after an error.</summary>
    public Symbol? BindNamespaceOrType(NameSyntax syntax)
    {
        switch (syntax)
        {
            case SimpleNameSyntax simple when simple.Identifier.IsMissing:
                return ErrorTypeSymbol.Instance;
            case SimpleNameSyntax simple:
                var typeArguments = TypeArguments(simple);
                var found = LookupTypeOrNamespace(simple.Identifier.Text, typeArguments.Length, simple);
                if (found is null)
                {
                    if (ReportTypeArgumentCount(simple.Identifier.Text, typeArguments.Length, simple))
                    {
                        return ErrorTypeSymbol.Instance;
                    }
                    return Error(DiagnosticDescriptors.TypeNotFound, simple, simple.ToString());
                }
                return found is NamedTypeSymbol named ? Construct(named, typeArguments, simple) : found;
            case QualifiedNameSyntax qualified:
                return BindQualified(BindNamespaceOrType(qualified.Left), qualified);
            default:
                return ErrorTypeSymbol.Instance;
        }
    }

    /// <summary>
    /// The type <c>Left.Right</c> names once its left is bound with <see cref="BindNamespaceOrType"/>, as
    /// <see cref="BindType"/> gives it: problems are reported and give the error type.
    /// </summary>
    public TypeSymbol BindMember(Symbol? left, QualifiedNameSyntax qualified) => BindQualified(left, qualified) switch
    {
        TypeSymbol type => type,
        NamespaceSymbol ns => Error(DiagnosticDescriptors.TypeNotFound, qualified, ns.FullName),
        _ => ErrorTypeSymbol.Instance,
    };

    private Symbol? BindQualified(Symbol? left, QualifiedNameSyntax qualified)
    {
        if (left is null or ErrorTypeSymbol || qualified.Right.Identifier.IsMissing)
        {
            return ErrorTypeSymbol.Instance;
        }
        var rightArguments = TypeArguments(qualified.Right);
        var name = qualified.Right.Identifier.Text;
        Symbol? member = left switch
        {
            NamespaceSymbol ns => (Symbol?)ns.GetTypes(name).FirstOrDefault(t => t.Arity == rightArguments.Length)
                ?? (rightArguments.Length == 0 ? ns.GetNamespace(name) : null),
            TypeSymbol type => type.GetMembers(name).OfType<NamedTypeSymbol>().FirstOrDefault(t => t.Arity == rightArguments.Length),
            _ => null,
        };
        if (member is null)
        {
            return Error(DiagnosticDescriptors.MemberNotFound, qualified.Right, name, SymbolDisplay.Format(left));
        }
        return member is NamedTypeSymbol nested ? Construct(nested, rightArguments, qualified.Right) : member;
    }

    private ImmutableArray<TypeSymbol> TypeArguments(SimpleNameSyntax name) =>
        name is GenericNameSyntax generic ? [.. generic.TypeArgumentList.Arguments.Select(BindType)] : [];

    /// <summary>
    /// The generic type with its type arguments, which must satisfy its constraints (C#'s CS0452 and the rest,
    /// ADR-0031); they are checked once every type parameter's constraints are known (<see cref="BinderContext.CheckConstraints"/>).
    /// </summary>
    private TypeSymbol Construct(NamedTypeSymbol type, ImmutableArray<TypeSymbol> arguments, SyntaxNode location)
    {
        if (arguments.Length == 0)
        {
            return type;
        }
        if (arguments.Any(a => a.IsError))
        {
            return ErrorTypeSymbol.Instance;
        }
        if (type.SpecialType == Microsoft.CodeAnalysis.SpecialType.System_Nullable_T)
        {
            return _context.Table.GetNullableType(arguments[0]);
        }
        var constructed = type.Construct(arguments);
        _context.CheckConstraints(constructed, Tree, location);
        return constructed;
    }

    /// <summary>
    /// <c>Pool</c> where only <c>Pool&lt;T&gt;</c> exists, or the other way round (C#'s CS0305): the type is there,
    /// with another number of type arguments. Inside the generic type itself it is written with its own type
    /// parameters (ADR-0053: <c>Pool&lt;T&gt;.created</c>).
    /// </summary>
    public bool ReportTypeArgumentCount(string name, int arity, SyntaxNode location)
    {
        if (TypesNamed(name).FirstOrDefault(t => t.Arity != arity) is not { } other)
        {
            return false;
        }
        var written = other.Arity == 0 ? other.Name
            : _typeParameters.Any(p => ReferenceEquals(p.ContainingSymbol, other)) ? SymbolDisplay.FormatType(other)
            : $"{other.Name}<{string.Join(", ", other.TypeParameters.Select(_ => "..."))}>";
        var count = other.Arity switch
        {
            0 => "no type arguments",
            1 => "1 type argument",
            var n => $"{n} type arguments",
        };
        _context.Report(DiagnosticDescriptors.GenericTypeArity, Tree, location, name, count, written);
        return true;
    }

    /// <summary>The types of a name visible here, with any number of type arguments.</summary>
    private IEnumerable<NamedTypeSymbol> TypesNamed(string name)
    {
        for (var ns = Namespace; ns != null; ns = ns.ContainingNamespace)
        {
            foreach (var type in ns.GetTypes(name))
            {
                yield return type;
            }
        }
        foreach (var type in _imports.SelectMany(ns => ns.GetTypes(name)))
        {
            yield return type;
        }
    }

    private static string QualifiedName(NamedTypeSymbol type) =>
        type.ContainingNamespace is { IsGlobal: false } ns ? $"{ns.FullName}.{SymbolDisplay.FormatType(type)}" : SymbolDisplay.FormatType(type);

    private ErrorTypeSymbol Error(DiagnosticDescriptor descriptor, SyntaxNode node, params object[] args)
    {
        _context.Report(descriptor, Tree, node, args);
        return ErrorTypeSymbol.Instance;
    }
}
