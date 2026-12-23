using System.Collections.Immutable;
using Microsoft.CodeAnalysis.CSharp;
using CodeAnalysis = Microsoft.CodeAnalysis;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Symbols;

/// <summary>
/// The symbols of one compilation that don't come from Nyxel source: the referenced assemblies, read through a
/// Roslyn compilation that has the references and no source (docs/design/semantic-analysis.md), plus the array types.
/// Every Roslyn symbol is wrapped once; generic types are wrapped as definitions and constructed here.
/// </summary>
internal sealed class SymbolTable
{
    private readonly Dictionary<CodeAnalysis.ISymbol, Symbol?> _metadata = new(CodeAnalysis.SymbolEqualityComparer.Default);
    private readonly Dictionary<(TypeSymbol Element, int Rank), ArrayTypeSymbol> _arrays = [];
    private readonly Dictionary<TypeSymbol, NullableTypeSymbol> _nullables = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CodeAnalysis.INamespaceSymbol, NamespaceSymbol> _namespaces = new(CodeAnalysis.SymbolEqualityComparer.Default);
    private Dictionary<string, List<CodeAnalysis.INamespaceSymbol>>? _extensionNamespaces;

    public SymbolTable(CSharpCompilation references)
    {
        References = references;
        GlobalNamespace = new NamespaceSymbol(this, null, "", references.GlobalNamespace);
    }

    /// <summary>The Roslyn compilation with only the references; the back end adds the lowered C# to it.</summary>
    public CSharpCompilation References { get; }

    public NamespaceSymbol GlobalNamespace { get; }

    public NamedTypeSymbol GetSpecialType(SpecialType type) => (NamedTypeSymbol)GetType(References.GetSpecialType(type));

    /// <summary>A type by its metadata name, such as <c>System.Collections.Generic.List`1</c>.</summary>
    public NamedTypeSymbol? GetWellKnownType(string metadataName) =>
        References.GetTypeByMetadataName(metadataName) is { } type ? GetType(type) as NamedTypeSymbol : null;

    public ArrayTypeSymbol GetArrayType(TypeSymbol elementType, int rank)
    {
        if (!_arrays.TryGetValue((elementType, rank), out var array))
        {
            array = new ArrayTypeSymbol(this, elementType, rank);
            _arrays.Add((elementType, rank), array);
        }
        return array;
    }

    /// <summary>
    /// <c>func(A, B) -&gt; R</c>: the .NET <c>Func&lt;A, B, R&gt;</c>, or <c>Action&lt;A, B&gt;</c> when it returns nothing
    /// (ADR-0012). Null when .NET has none with that many parameters (more than 16).
    /// </summary>
    public NamedTypeSymbol? GetFunctionType(ImmutableArray<TypeSymbol> parameterTypes, TypeSymbol returnType)
    {
        var returnsValue = !returnType.IsVoid;
        var arity = parameterTypes.Length + (returnsValue ? 1 : 0);
        var name = (returnsValue ? "System.Func" : "System.Action") + (arity > 0 ? $"`{arity}" : "");
        if (parameterTypes.Any(t => t.IsError) || returnType.IsError || GetWellKnownType(name) is not { } definition)
        {
            return null;
        }
        return arity == 0 ? definition : definition.Construct(returnsValue ? parameterTypes.Add(returnType) : parameterTypes);
    }

    /// <summary>Whether a type is one of .NET's <c>Func</c> and <c>Action</c> delegates, which Nyxel writes as <c>func(...)</c>.</summary>
    public static bool IsFunctionType(TypeSymbol type) =>
        type is NamedTypeSymbol { TypeKind: TypeKind.Delegate, Name: "Func" or "Action", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobal: true } };

    /// <summary>The <c>Invoke</c> of a delegate type (a function type), which says its parameters and return type.</summary>
    public static MethodSymbol? DelegateInvoke(TypeSymbol type) =>
        type.TypeKind == TypeKind.Delegate ? type.GetMembers("Invoke").OfType<MethodSymbol>().FirstOrDefault(m => m.MethodKind == MethodKind.DelegateInvoke) : null;

    /// <summary><c>T?</c>; already nullable types, <c>null</c> itself and the error type stay as they are.</summary>
    public TypeSymbol GetNullableType(TypeSymbol underlying)
    {
        if (underlying.IsNullable || underlying.IsError || underlying is NullTypeSymbol)
        {
            return underlying;
        }
        if (!_nullables.TryGetValue(underlying, out var nullable))
        {
            nullable = new NullableTypeSymbol(this, underlying);
            _nullables.Add(underlying, nullable);
        }
        return nullable;
    }

    /// <summary>
    /// The Nyxel symbol for a Roslyn type, with C#'s nullable annotations: <c>string?</c> and <c>int?</c> are
    /// <c>T?</c>, a type without an annotation is not. Types Nyxel can't use (pointers, function pointers,
    /// <c>dynamic</c>) and types missing from the references are the error type; members that use them are left out.
    /// </summary>
    public TypeSymbol GetType(CodeAnalysis.ITypeSymbol type) => GetType(type, obliviousIsNullable: false);

    /// <summary>
    /// The type of a member (a return value, parameter, field or property): as <see cref="GetType(CodeAnalysis.ITypeSymbol)"/>,
    /// and a reference type from code compiled without nullable annotations is <c>T?</c> (ADR-0009). Only the
    /// outermost type: the type arguments and array elements of such a type keep what the assembly says.
    /// </summary>
    public TypeSymbol GetMemberType(CodeAnalysis.ITypeSymbol type) => GetType(type, obliviousIsNullable: true);

    private TypeSymbol GetType(CodeAnalysis.ITypeSymbol type, bool obliviousIsNullable)
    {
        var result = GetTypeIgnoringAnnotation(type);
        if (result.IsError || result.IsNullable)
        {
            return result;
        }
        var nullable = type.NullableAnnotation switch
        {
            CodeAnalysis.NullableAnnotation.Annotated => type.IsReferenceType || type is CodeAnalysis.ITypeParameterSymbol,
            CodeAnalysis.NullableAnnotation.None => obliviousIsNullable && type.IsReferenceType,
            _ => false,
        };
        return nullable ? GetNullableType(result) : result;
    }

    private TypeSymbol GetTypeIgnoringAnnotation(CodeAnalysis.ITypeSymbol type)
    {
        switch (type)
        {
            case CodeAnalysis.IArrayTypeSymbol array:
                var element = GetType(array.ElementType);
                return element.IsError ? element : GetArrayType(element, array.Rank);
            case CodeAnalysis.ITypeParameterSymbol parameter:
                return (TypeSymbol)Wrap(parameter, () => new MetadataTypeParameterSymbol(this, parameter))!;
            case CodeAnalysis.INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, IsDefinition: false } nullableValue:
                // int? is Nullable<int> in .NET; in Nyxel it is the same T? as string? (ADR-0009).
                return GetNullableType(GetType(nullableValue.TypeArguments[0]));
            case CodeAnalysis.INamedTypeSymbol named when named.TypeKind != CodeAnalysis.TypeKind.Error:
                var definition = named.OriginalDefinition;
                var wrapped = (NamedTypeSymbol)Wrap(definition, () => new MetadataNamedTypeSymbol(this, definition))!;
                if (CodeAnalysis.SymbolEqualityComparer.Default.Equals(named, definition))
                {
                    return wrapped;
                }
                var arguments = AllTypeArguments(named).Select(GetType).ToImmutableArray();
                return arguments.Any(a => a.IsError) ? ErrorTypeSymbol.Instance : wrapped.ConstructAll(arguments);
            default:
                return ErrorTypeSymbol.Instance;
        }

        static IEnumerable<CodeAnalysis.ITypeSymbol> AllTypeArguments(CodeAnalysis.INamedTypeSymbol type) =>
            (type.ContainingType is { } outer ? AllTypeArguments(outer) : []).Concat(type.TypeArguments);
    }

    public NamespaceSymbol GetNamespace(CodeAnalysis.INamespaceSymbol ns)
    {
        if (ns.IsGlobalNamespace)
        {
            return GlobalNamespace;
        }
        if (!_namespaces.TryGetValue(ns, out var result))
        {
            result = GetNamespace(ns.ContainingNamespace).GetNamespace(ns.Name)!;
            _namespaces.Add(ns, result);
        }
        return result;
    }

    /// <summary>
    /// The namespaces of the references with a static class that has an extension named <paramref name="name"/>: an
    /// extension method, or a member of a C# 14 extension block. For saying which <c>import</c> is missing; the first
    /// time it is asked, every namespace is read.
    /// </summary>
    public ImmutableArray<NamespaceSymbol> NamespacesWithExtension(string name)
    {
        if (_extensionNamespaces is null)
        {
            _extensionNamespaces = [];
            var pending = new Stack<CodeAnalysis.INamespaceSymbol>([References.GlobalNamespace]);
            while (pending.TryPop(out var ns))
            {
                foreach (var child in ns.GetNamespaceMembers())
                {
                    pending.Push(child);
                }
                foreach (var type in ns.GetTypeMembers().Where(IsExtensionClass))
                {
                    var names = type.MemberNames.Concat(type.GetTypeMembers().Where(t => t.IsExtension).SelectMany(t => t.MemberNames));
                    foreach (var member in names.Distinct())
                    {
                        if (!_extensionNamespaces.TryGetValue(member, out var namespaces))
                        {
                            _extensionNamespaces[member] = namespaces = [];
                        }
                        if (!namespaces.Contains(ns, CodeAnalysis.SymbolEqualityComparer.Default))
                        {
                            namespaces.Add(ns);
                        }
                    }
                }
            }
        }
        return _extensionNamespaces.TryGetValue(name, out var found) ? [.. found.Select(GetNamespace)] : [];
    }

    /// <summary>
    /// A public static class that may hold extensions: extension methods (C# marks the class) or C# 14 extension
    /// blocks. C# only allows them in classes that aren't generic or nested.
    /// </summary>
    internal static bool IsExtensionClass(CodeAnalysis.INamedTypeSymbol type) =>
        type is { IsStatic: true, Arity: 0, ContainingType: null, DeclaredAccessibility: CodeAnalysis.Accessibility.Public }
        && (type.MightContainExtensionMethods || type.GetTypeMembers().Any(t => t.IsExtension));

    /// <summary>A member Nyxel code can use, or null: accessors, events and members with unusable types are left out.</summary>
    public Symbol? GetMember(CodeAnalysis.ISymbol member)
    {
        if (member.DeclaredAccessibility is not (CodeAnalysis.Accessibility.Public or CodeAnalysis.Accessibility.Protected or CodeAnalysis.Accessibility.ProtectedOrInternal)
            || member.IsImplicitlyDeclared && member is not CodeAnalysis.IMethodSymbol { MethodKind: CodeAnalysis.MethodKind.Constructor })
        {
            return null;
        }
        return member switch
        {
            CodeAnalysis.IMethodSymbol { MethodKind: CodeAnalysis.MethodKind.Ordinary or CodeAnalysis.MethodKind.Constructor or CodeAnalysis.MethodKind.UserDefinedOperator or CodeAnalysis.MethodKind.Conversion or CodeAnalysis.MethodKind.DelegateInvoke } method =>
                Wrap(method, () => Usable(new MetadataMethodSymbol(this, method))),
            CodeAnalysis.IFieldSymbol field => Wrap(field, () => Usable(new MetadataFieldSymbol(this, field))),
            CodeAnalysis.IPropertySymbol property => Wrap(property, () => Usable(new MetadataPropertySymbol(this, property))),
            // A C# 14 extension block is no type to Nyxel: its members are found as extensions (ADR-0051).
            CodeAnalysis.INamedTypeSymbol { IsExtension: true } => null,
            CodeAnalysis.INamedTypeSymbol type => GetType(type) as NamedTypeSymbol,
            _ => null,
        };
    }

    private Symbol? Wrap(CodeAnalysis.ISymbol symbol, Func<Symbol?> create)
    {
        if (!_metadata.TryGetValue(symbol, out var wrapped))
        {
            wrapped = create();
            _metadata.Add(symbol, wrapped);
        }
        return wrapped;
    }

    private static Symbol? Usable(Symbol member)
    {
        var types = member switch
        {
            MethodSymbol method => method.Parameters.Select(p => p.Type).Append(method.ReturnType),
            FieldSymbol field => [field.Type],
            PropertySymbol property => property.Parameters.Select(p => p.Type).Append(property.Type),
            _ => [],
        };
        return types.Any(t => t.IsError) ? null : member;
    }

    internal static Accessibility ToAccessibility(CodeAnalysis.Accessibility accessibility) => accessibility switch
    {
        CodeAnalysis.Accessibility.Public => Accessibility.Public,
        CodeAnalysis.Accessibility.Protected or CodeAnalysis.Accessibility.ProtectedOrInternal => Accessibility.Protected,
        CodeAnalysis.Accessibility.Internal or CodeAnalysis.Accessibility.ProtectedAndInternal => Accessibility.Internal,
        _ => Accessibility.Private,
    };

    /// <summary>How a C# method or property returns: by value, <c>ref</c> (<see cref="RefKind.Ref"/>) or <c>ref readonly</c> (<see cref="RefKind.In"/>).</summary>
    internal static RefKind ToRefKind(CodeAnalysis.RefKind refKind) => refKind switch
    {
        CodeAnalysis.RefKind.Ref => RefKind.Ref,
        CodeAnalysis.RefKind.RefReadOnly => RefKind.In,
        _ => RefKind.None,
    };

    /// <summary>
    /// Whether <paramref name="member"/> is what its type implements the interface's member with. A public function
    /// with the interface's name and parameters isn't when the type has an explicit implementation beside it. Both are
    /// definitions.
    /// </summary>
    internal static bool Implements(CodeAnalysis.ISymbol member, CodeAnalysis.ISymbol interfaceMember)
    {
        var same = CodeAnalysis.SymbolEqualityComparer.Default;
        return member.ContainingType.AllInterfaces
            .Where(i => same.Equals(i.OriginalDefinition, interfaceMember.ContainingType))
            .SelectMany(i => i.GetMembers(interfaceMember.Name))
            .Any(m => same.Equals(m.OriginalDefinition, interfaceMember) && same.Equals(member.ContainingType.FindImplementationForInterfaceMember(m), member));
    }
}

internal sealed class MetadataNamedTypeSymbol(SymbolTable table, CodeAnalysis.INamedTypeSymbol type) : NamedTypeSymbol
{
    private readonly Dictionary<string, ImmutableArray<Symbol>> _membersByName = [];
    private ImmutableArray<Symbol> _members;
    private ImmutableArray<TypeParameterSymbol> _typeParameters;
    private ImmutableArray<TypeSymbol> _storedTypeArguments;
    private Dictionary<string, ImmutableArray<ExtensionBlockMember>>? _blockMembers;
    private HashSet<CodeAnalysis.IMethodSymbol>? _accessorImplementations;

    public CodeAnalysis.INamedTypeSymbol RoslynSymbol => type;

    public override string Name => type.Name;

    public override TypeKind TypeKind => type.TypeKind switch
    {
        CodeAnalysis.TypeKind.Struct => TypeKind.Struct,
        CodeAnalysis.TypeKind.Interface => TypeKind.Interface,
        CodeAnalysis.TypeKind.Enum => TypeKind.Enum,
        CodeAnalysis.TypeKind.Delegate => TypeKind.Delegate,
        _ => TypeKind.Class,
    };

    public override SpecialType SpecialType => type.SpecialType;

    public override Accessibility Accessibility => SymbolTable.ToAccessibility(type.DeclaredAccessibility);

    public override NamespaceSymbol? ContainingNamespace => type.ContainingNamespace is { } ns ? table.GetNamespace(ns) : null;

    public override NamedTypeSymbol? ContainingType => type.ContainingType is { } outer ? table.GetType(outer) as NamedTypeSymbol : null;

    public override ImmutableArray<TypeParameterSymbol> TypeParameters
    {
        get
        {
            if (_typeParameters.IsDefault)
            {
                _typeParameters = [.. type.TypeParameters.Select(p => (TypeParameterSymbol)table.GetType(p))];
            }
            return _typeParameters;
        }
    }

    /// <summary>
    /// What a value of this generic struct holds of its type arguments, in its private fields too: <c>T</c> itself, or
    /// another struct with <c>T</c> in it (<c>KeyValuePair&lt;K, V&gt;</c>). Not what it refers to (<c>T[]</c>). Roslyn
    /// reads the private fields of a struct for this kind of question.
    /// </summary>
    public ImmutableArray<TypeSymbol> StoredTypeArguments
    {
        get
        {
            if (_storedTypeArguments.IsDefault)
            {
                _storedTypeArguments = [.. type.GetMembers().OfType<CodeAnalysis.IFieldSymbol>()
                    .Where(f => !f.IsStatic && f.RefKind == CodeAnalysis.RefKind.None
                        && f.Type is CodeAnalysis.ITypeParameterSymbol or CodeAnalysis.INamedTypeSymbol { IsValueType: true, TypeArguments.Length: > 0 })
                    .Select(f => table.GetType(f.Type))];
            }
            return _storedTypeArguments;
        }
    }

    public override bool IsStatic => type.IsStatic;

    public override bool IsAbstract => type.IsAbstract;

    public override bool IsSealed => type.IsSealed;

    public override NamedTypeSymbol? EnumUnderlyingType =>
        type.EnumUnderlyingType is { } underlying ? table.GetType(underlying) as NamedTypeSymbol : null;

    public override NamedTypeSymbol? BaseType => type.BaseType is { } baseType ? table.GetType(baseType) as NamedTypeSymbol : null;

    public override ImmutableArray<NamedTypeSymbol> Interfaces => [.. type.Interfaces.Select(table.GetType).OfType<NamedTypeSymbol>()];

    public override ImmutableArray<Symbol> GetMembers()
    {
        if (_members.IsDefault)
        {
            _members = [.. type.GetMembers().Where(IsUsable).Select(table.GetMember).OfType<Symbol>()];
        }
        return _members;
    }

    public override ImmutableArray<Symbol> GetMembers(string name)
    {
        if (!_membersByName.TryGetValue(name, out var members))
        {
            members = [.. type.GetMembers(name).Where(IsUsable).Select(table.GetMember).OfType<Symbol>()];
            _membersByName.Add(name, members);
        }
        return members;
    }

    /// <summary>
    /// The properties and static functions named <paramref name="name"/> of the C# 14 extension blocks in this static
    /// class (ADR-0051). Their instance functions aren't here: C# makes each an extension method of the class, which
    /// is found as one.
    /// </summary>
    internal ImmutableArray<ExtensionBlockMember> GetBlockMembers(string name)
    {
        ReadBlocks();
        return _blockMembers!.TryGetValue(name, out var members) ? members : [];
    }

    /// <summary>
    /// The accessors of an extension property are static methods of the class to C# (<c>get_Second(list)</c>); to
    /// Nyxel they belong to the property, as the accessors of any property do (ADR-0051).
    /// </summary>
    private bool IsUsable(CodeAnalysis.ISymbol member)
    {
        if (member is not CodeAnalysis.IMethodSymbol method || !type.IsStatic)
        {
            return true;
        }
        ReadBlocks();
        return !_accessorImplementations!.Contains(method);
    }

    private void ReadBlocks()
    {
        if (_blockMembers is not null)
        {
            return;
        }
        var members = new Dictionary<string, List<ExtensionBlockMember>>();
        _accessorImplementations = new(CodeAnalysis.SymbolEqualityComparer.Default);
        foreach (var block in type.IsStatic ? type.GetTypeMembers().Where(t => t.IsExtension && t.ExtensionParameter is not null) : [])
        {
            foreach (var member in block.GetMembers())
            {
                switch (member)
                {
                    case CodeAnalysis.IPropertySymbol property:
                        // Roslyn gives the implementation constructed with the block's type parameters; the method itself
                        // is the definition, in its own.
                        var (getter, setter) = (property.GetMethod?.AssociatedExtensionImplementation?.OriginalDefinition, property.SetMethod?.AssociatedExtensionImplementation?.OriginalDefinition);
                        _accessorImplementations.UnionWith(new[] { getter, setter }.OfType<CodeAnalysis.IMethodSymbol>());
                        if (property.IsIndexer || property.DeclaredAccessibility != CodeAnalysis.Accessibility.Public)
                        {
                            break;
                        }
                        var get = getter is not null && property.GetMethod!.DeclaredAccessibility == CodeAnalysis.Accessibility.Public ? table.GetMember(getter) as MethodSymbol : null;
                        var set = setter is not null ? table.GetMember(setter) as MethodSymbol : null;
                        if ((get ?? set) is not { } accessor)
                        {
                            break;
                        }
                        var setterAccessibility = SymbolTable.ToAccessibility(property.SetMethod?.DeclaredAccessibility ?? CodeAnalysis.Accessibility.Private);
                        var extended = property.IsStatic ? ExtendedType(block, accessor) : accessor.Parameters[0].Type;
                        Add(property.Name, new(new ExtensionPropertySymbol(property.Name, property.IsStatic, get, set, setterAccessibility), extended, block.Arity));
                        break;
                    case CodeAnalysis.IMethodSymbol { IsStatic: true, MethodKind: CodeAnalysis.MethodKind.Ordinary, DeclaredAccessibility: CodeAnalysis.Accessibility.Public } function
                        when function.AssociatedExtensionImplementation?.OriginalDefinition is { } implementation && table.GetMember(implementation) is MethodSymbol method:
                        Add(function.Name, new(method, ExtendedType(block, method), block.Arity));
                        break;
                }
            }
        }
        _blockMembers = members.ToDictionary(pair => pair.Key, pair => pair.Value.ToImmutableArray());

        void Add(string name, ExtensionBlockMember member)
        {
            if (!members.TryGetValue(name, out var list))
            {
                members[name] = list = [];
            }
            list.Add(member);
        }
    }

    /// <summary>
    /// The type a block extends, for a static member, which has no receiver parameter: written in the type parameters
    /// of the method that implements the member, whose first ones are the block's.
    /// </summary>
    private TypeSymbol ExtendedType(CodeAnalysis.INamedTypeSymbol block, MethodSymbol implementation)
    {
        var extended = table.GetMemberType(block.ExtensionParameter!.Type);
        if (block.Arity == 0)
        {
            return extended;
        }
        var blockParameters = block.TypeParameters.Select(p => (TypeParameterSymbol)table.GetType(p)).ToImmutableArray();
        return new TypeMap(blockParameters, [.. implementation.TypeParameters.Take(block.Arity)]).Substitute(extended);
    }
}

/// <summary>
/// A property or static function of a C# 14 extension block (ADR-0051), with the type the block extends. The member
/// is an <see cref="ExtensionPropertySymbol"/>, or the static method C# implements a static function with. The
/// extended type is written in that method's type parameters (an accessor's, for a property), whose first
/// <see cref="BlockArity"/> are the block's own.
/// </summary>
internal sealed record ExtensionBlockMember(Symbol Member, TypeSymbol ExtendedType, int BlockArity)
{
    public bool IsStatic => Member is not ExtensionPropertySymbol { IsStatic: false };

    /// <summary>The method that carries the block's type parameters: the static function, or an accessor.</summary>
    public MethodSymbol Implementation => Member as MethodSymbol ?? ((ExtensionPropertySymbol)Member).Getter ?? ((ExtensionPropertySymbol)Member).Setter!;

    /// <summary>The block's type parameters, as the implementing method's first ones.</summary>
    public ImmutableArray<TypeParameterSymbol> BlockTypeParameters => [.. Implementation.TypeParameters.Take(BlockArity)];
}

internal sealed class MetadataTypeParameterSymbol(SymbolTable table, CodeAnalysis.ITypeParameterSymbol parameter) : TypeParameterSymbol
{
    private ImmutableArray<TypeSymbol> _constraintTypes;

    public override string Name => parameter.Name;

    public override int Ordinal => parameter.Ordinal;

    public override bool HasValueTypeConstraint => parameter.HasValueTypeConstraint || parameter.HasUnmanagedTypeConstraint;

    public override bool HasUnmanagedTypeConstraint => parameter.HasUnmanagedTypeConstraint;

    public override bool HasReferenceTypeConstraint => parameter.HasReferenceTypeConstraint;

    public override bool HasConstructorConstraint => parameter.HasConstructorConstraint;

    public override bool HasNotNullConstraint => parameter.HasNotNullConstraint;

    internal override SymbolTable Table => table;

    /// <summary>Read lazily: a constraint such as <c>IComparable&lt;T&gt;</c> refers to the parameter itself.</summary>
    public override ImmutableArray<TypeSymbol> ConstraintTypes
    {
        get
        {
            if (_constraintTypes.IsDefault)
            {
                _constraintTypes = [.. parameter.ConstraintTypes.Select(t => table.GetType(t).NonNullable)];
            }
            return _constraintTypes;
        }
    }

    public override bool AllowsNullableArgument =>
        !parameter.HasNotNullConstraint
        && !(parameter.HasReferenceTypeConstraint && parameter.ReferenceTypeConstraintNullableAnnotation == CodeAnalysis.NullableAnnotation.NotAnnotated)
        && !parameter.ConstraintTypes.Zip(parameter.ConstraintNullableAnnotations)
            .Any(c => c.First is not CodeAnalysis.ITypeParameterSymbol && c.Second == CodeAnalysis.NullableAnnotation.NotAnnotated);

    public override VarianceKind Variance => parameter.Variance switch
    {
        CodeAnalysis.VarianceKind.Out => VarianceKind.Out,
        CodeAnalysis.VarianceKind.In => VarianceKind.In,
        _ => VarianceKind.None,
    };
}

internal sealed class MetadataMethodSymbol(SymbolTable table, CodeAnalysis.IMethodSymbol method) : MethodSymbol
{
    private ImmutableArray<ParameterSymbol> _parameters;

    public CodeAnalysis.IMethodSymbol RoslynSymbol => method;

    public override string Name => method.Name;

    public override MethodKind MethodKind => method.MethodKind switch
    {
        CodeAnalysis.MethodKind.Constructor => MethodKind.Constructor,
        CodeAnalysis.MethodKind.UserDefinedOperator => MethodKind.Operator,
        CodeAnalysis.MethodKind.Conversion => MethodKind.Conversion,
        CodeAnalysis.MethodKind.DelegateInvoke => MethodKind.DelegateInvoke,
        _ => MethodKind.Ordinary,
    };

    public override Accessibility Accessibility => SymbolTable.ToAccessibility(method.DeclaredAccessibility);

    public override NamedTypeSymbol ContainingType => (NamedTypeSymbol)table.GetType(method.ContainingType);

    public override bool IsStatic => method.IsStatic;

    public override TypeSymbol ReturnType => table.GetMemberType(method.ReturnType);

    public override ImmutableArray<ParameterSymbol> Parameters
    {
        get
        {
            if (_parameters.IsDefault)
            {
                _parameters = [.. method.Parameters.Select(p => new MetadataParameterSymbol(table, p, this))];
            }
            return _parameters;
        }
    }

    public override ImmutableArray<TypeParameterSymbol> TypeParameters => [.. method.TypeParameters.Select(p => (TypeParameterSymbol)table.GetType(p))];

    public override bool IsAbstract => method.IsAbstract;

    public override bool IsVirtual => method.IsVirtual;

    public override bool IsOverride => method.IsOverride;

    public override bool IsSealed => method.IsSealed;

    public override bool IsAsync => method.IsAsync;

    public override bool IsReadOnly => method.IsReadOnly;

    public override RefKind ReturnRefKind => SymbolTable.ToRefKind(method.RefKind);

    public override MethodSymbol? OverriddenMethod =>
        method.OverriddenMethod is { } overridden ? table.GetMember(overridden.OriginalDefinition) as MethodSymbol : null;

    public override bool IsExtensionMethod => method.IsExtensionMethod;

    /// <summary>Whether this is what runs when the interface's function is called on a value of the type; both are definitions.</summary>
    internal bool Implements(MethodSymbol declared) =>
        declared is MetadataMethodSymbol other && SymbolTable.Implements(method, other.RoslynSymbol);
}

internal sealed class MetadataParameterSymbol(SymbolTable table, CodeAnalysis.IParameterSymbol parameter, Symbol containingSymbol) : ParameterSymbol
{
    public override string Name => parameter.Name;

    public override Symbol ContainingSymbol => containingSymbol;

    public override TypeSymbol Type => table.GetMemberType(parameter.Type);

    public override int Ordinal => parameter.Ordinal;

    public override RefKind RefKind => parameter.RefKind switch
    {
        CodeAnalysis.RefKind.Ref => RefKind.Ref,
        CodeAnalysis.RefKind.Out => RefKind.Out,
        CodeAnalysis.RefKind.In or CodeAnalysis.RefKind.RefReadOnlyParameter => RefKind.In,
        _ => RefKind.None,
    };

    public override bool IsParams => parameter.IsParams;

    public override bool HasDefaultValue => parameter.HasExplicitDefaultValue;

    public override object? DefaultValue => parameter.HasExplicitDefaultValue ? parameter.ExplicitDefaultValue : null;
}

internal sealed class MetadataFieldSymbol(SymbolTable table, CodeAnalysis.IFieldSymbol source) : FieldSymbol
{
    public override string Name => source.Name;

    public override Accessibility Accessibility => SymbolTable.ToAccessibility(source.DeclaredAccessibility);

    public override NamedTypeSymbol ContainingType => (NamedTypeSymbol)table.GetType(source.ContainingType);

    public override TypeSymbol Type => table.GetMemberType(source.Type);

    public override bool IsStatic => source.IsStatic;

    public override bool IsReadOnly => source.IsReadOnly || source.IsConst;

    public override bool IsConst => source.IsConst;

    public override object? ConstantValue => source.HasConstantValue ? source.ConstantValue : null;
}

internal sealed class MetadataPropertySymbol(SymbolTable table, CodeAnalysis.IPropertySymbol property) : PropertySymbol
{
    private ImmutableArray<ParameterSymbol> _parameters;

    public CodeAnalysis.IPropertySymbol RoslynSymbol => property;

    public override string Name => property.Name;

    public override Accessibility Accessibility => SymbolTable.ToAccessibility(property.DeclaredAccessibility);

    public override NamedTypeSymbol ContainingType => (NamedTypeSymbol)table.GetType(property.ContainingType);

    public override TypeSymbol Type => table.GetMemberType(property.Type);

    public override bool IsStatic => property.IsStatic;

    public override ImmutableArray<ParameterSymbol> Parameters
    {
        get
        {
            if (_parameters.IsDefault)
            {
                _parameters = [.. property.Parameters.Select(p => new MetadataParameterSymbol(table, p, this))];
            }
            return _parameters;
        }
    }

    public override RefKind ReturnRefKind => SymbolTable.ToRefKind(property.RefKind);

    public override bool IsAbstract => property.IsAbstract;

    public override bool IsVirtual => property.IsVirtual;

    public override bool IsOverride => property.IsOverride;

    public override bool IsSealed => property.IsSealed;

    public override PropertySymbol? OverriddenProperty =>
        property.OverriddenProperty is { } overridden ? table.GetMember(overridden.OriginalDefinition) as PropertySymbol : null;

    public override Accessibility GetterAccessibility =>
        property.GetMethod is { } getter ? SymbolTable.ToAccessibility(getter.DeclaredAccessibility) : Accessibility;

    public override Accessibility SetterAccessibility =>
        property.SetMethod is { } setter ? SymbolTable.ToAccessibility(setter.DeclaredAccessibility) : Accessibility;

    public override bool HasGetter => property.GetMethod is { } getter && IsAccessible(getter);

    /// <summary>An <c>init</c> setter only works in <c>with</c> (ADR-0027), so it doesn't count here.</summary>
    public override bool HasSetter => property.SetMethod is { IsInitOnly: false } setter && IsAccessible(setter);

    /// <summary>As <see cref="MetadataMethodSymbol.Implements"/>, for a property or indexer.</summary>
    internal bool Implements(PropertySymbol declared) =>
        declared is MetadataPropertySymbol other && SymbolTable.Implements(property, other.RoslynSymbol);

    private static bool IsAccessible(CodeAnalysis.IMethodSymbol accessor) =>
        accessor.DeclaredAccessibility is CodeAnalysis.Accessibility.Public or CodeAnalysis.Accessibility.Protected or CodeAnalysis.Accessibility.ProtectedOrInternal;
}
