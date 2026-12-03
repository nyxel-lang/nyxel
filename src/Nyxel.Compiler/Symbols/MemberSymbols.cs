using System.Collections.Immutable;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Symbols;

public enum MethodKind
{
    Ordinary,
    Constructor,
    Operator,
    Conversion,

    /// <summary>The <c>get</c> of a property.</summary>
    PropertyGet,

    /// <summary>The <c>set</c> of a property.</summary>
    PropertySet,

    /// <summary>A lambda, <c>func(e) = e.HP &gt; 0</c> (ADR-0012).</summary>
    Lambda,

    /// <summary>The <c>Invoke</c> of a function type: calling a value such as <c>pred(x)</c>.</summary>
    DelegateInvoke,
}

public enum RefKind
{
    None,
    Ref,
    Out,
    In,
}

/// <summary>A function, an <c>init</c> (named <c>.ctor</c>, as in .NET), an operator or a conversion.</summary>
public abstract class MethodSymbol : Symbol
{
    public const string ConstructorName = ".ctor";

    public override SymbolKind Kind => SymbolKind.Method;

    public abstract MethodKind MethodKind { get; }

    /// <summary>
    /// <c>init FromPolar(...)</c> (ADR-0008): an init with a name of its own instead of <c>.ctor</c>, created with
    /// <c>new Point.FromPolar(...)</c> and not found as a member by its name.
    /// </summary>
    public bool IsNamedInit => MethodKind == MethodKind.Constructor && Name != ConstructorName;

    public abstract NamedTypeSymbol ContainingType { get; }

    public override Symbol ContainingSymbol => ContainingType;

    /// <summary>A function without <c>self</c> (ADR-0008).</summary>
    public abstract bool IsStatic { get; }

    /// <summary><c>void</c> when the function returns nothing.</summary>
    public abstract TypeSymbol ReturnType { get; }

    public abstract ImmutableArray<ParameterSymbol> Parameters { get; }

    public virtual ImmutableArray<TypeParameterSymbol> TypeParameters => [];

    /// <summary>
    /// The type arguments of a generic method with them filled in (<c>Array.Empty&lt;int&gt;</c>, see
    /// <see cref="Construct"/>); until then, its own type parameters.
    /// </summary>
    public virtual ImmutableArray<TypeSymbol> TypeArguments => [.. TypeParameters];

    public bool IsGeneric => TypeParameters.Length > 0;

    /// <summary>The generic method a constructed one was made from; the method itself otherwise.</summary>
    public virtual MethodSymbol ConstructedFrom => this;

    /// <summary>A generic method whose type arguments aren't known yet: a call writes them or they are inferred.</summary>
    public bool NeedsTypeArguments => IsGeneric && ReferenceEquals(ConstructedFrom, this);

    /// <summary>This generic method with its type arguments: <c>Repeat&lt;T&gt;</c> with <c>int</c> is <c>Repeat&lt;int&gt;</c>.</summary>
    public MethodSymbol Construct(ImmutableArray<TypeSymbol> typeArguments)
    {
        if (!NeedsTypeArguments || typeArguments.Length != TypeParameters.Length)
        {
            throw new InvalidOperationException($"{Name} takes {TypeParameters.Length} type arguments, not {typeArguments.Length}, and needs them: {NeedsTypeArguments}.");
        }
        return new ConstructedMethodSymbol(this, typeArguments);
    }

    public bool ReturnsVoid => ReturnType.IsVoid;

    public virtual bool IsAbstract => false;

    public virtual bool IsVirtual => false;

    public virtual bool IsOverride => false;

    /// <summary>A <c>sealed override</c>: types further down can't override it again.</summary>
    public virtual bool IsSealed => false;

    public virtual bool IsAsync => false;

    /// <summary>
    /// A struct method that doesn't change the value it is called on: Nyxel's <c>self</c> methods and getters, C#'s
    /// <c>readonly</c> members and the methods of a <c>readonly struct</c> (ADR-0032).
    /// </summary>
    public virtual bool IsReadOnly => false;

    /// <summary><see cref="RefKind.Ref"/> or <see cref="RefKind.In"/> for a C# method that returns <c>ref</c> or <c>ref readonly</c>.</summary>
    public virtual RefKind ReturnRefKind => RefKind.None;

    /// <summary>The method this one overrides, as its definition.</summary>
    public virtual MethodSymbol? OverriddenMethod => null;

    /// <summary>
    /// A C# extension method: a static method whose first parameter (C#'s <c>this</c>) takes the value before the dot,
    /// <c>list.Where(f)</c> for <c>Enumerable.Where(list, f)</c> (ADR-0051). A function of a C# 14 extension block is
    /// one too, as the static method C# makes of it.
    /// </summary>
    public virtual bool IsExtensionMethod => false;

    /// <summary>For a member of a constructed type (<c>List&lt;int&gt;.Add</c>), the member of the definition.</summary>
    public virtual MethodSymbol OriginalDefinition => this;

    /// <summary>
    /// A Nyxel <c>var self</c> function (ADR-0008, ADR-0052), which may change the struct it is called on; also as a
    /// member of a constructed type (<c>ICooldown&lt;int&gt;.Tick</c>).
    /// </summary>
    public bool ChangesSelf => OriginalDefinition is SourceMethodSymbol { HasVarSelf: true };
}

public abstract class FieldSymbol : Symbol
{
    public override SymbolKind Kind => SymbolKind.Field;

    public abstract NamedTypeSymbol ContainingType { get; }

    public override Symbol ContainingSymbol => ContainingType;

    public abstract TypeSymbol Type { get; }

    public abstract bool IsStatic { get; }

    /// <summary>A <c>let</c> field, or a C# <c>readonly</c> field.</summary>
    public abstract bool IsReadOnly { get; }

    /// <summary>A C# <c>const</c> such as <c>int.MaxValue</c>: a static value known at compile time.</summary>
    public virtual bool IsConst => false;

    public virtual object? ConstantValue => null;

    public virtual FieldSymbol OriginalDefinition => this;
}

/// <summary>A property, or an indexer (named <c>this[]</c>, as in Roslyn).</summary>
public abstract class PropertySymbol : Symbol
{
    public const string IndexerName = "this[]";

    public override SymbolKind Kind => SymbolKind.Property;

    public abstract NamedTypeSymbol ContainingType { get; }

    public override Symbol ContainingSymbol => ContainingType;

    public abstract TypeSymbol Type { get; }

    public abstract bool IsStatic { get; }

    public bool IsIndexer => Name == IndexerName;

    public virtual ImmutableArray<ParameterSymbol> Parameters => [];

    public abstract bool HasGetter { get; }

    public abstract bool HasSetter { get; }

    /// <summary>Who can read the property: its own visibility, or the narrower one written on <c>get</c>.</summary>
    public virtual Accessibility GetterAccessibility => Accessibility;

    /// <summary>Who can set the property: its own visibility, or the narrower one written on <c>set</c> (<c>private set</c>).</summary>
    public virtual Accessibility SetterAccessibility => Accessibility;

    /// <summary><see cref="RefKind.Ref"/> or <see cref="RefKind.In"/> for a C# indexer that returns <c>ref</c> or <c>ref readonly</c> (<c>Span&lt;T&gt;</c>).</summary>
    public virtual RefKind ReturnRefKind => RefKind.None;

    public virtual bool IsAbstract => false;

    public virtual bool IsVirtual => false;

    public virtual bool IsOverride => false;

    /// <summary>A <c>sealed override</c>: types further down can't override it again.</summary>
    public virtual bool IsSealed => false;

    /// <summary>The property this one overrides, as its definition.</summary>
    public virtual PropertySymbol? OverriddenProperty => null;

    public virtual PropertySymbol OriginalDefinition => this;
}

public abstract class ParameterSymbol : Symbol
{
    public override SymbolKind Kind => SymbolKind.Parameter;

    public abstract TypeSymbol Type { get; }

    public abstract int Ordinal { get; }

    public virtual RefKind RefKind => RefKind.None;

    /// <summary>C#'s <c>params</c>: the last parameter takes any number of arguments.</summary>
    public virtual bool IsParams => false;

    public virtual bool HasDefaultValue => false;

    public virtual object? DefaultValue => null;

    /// <summary>For a parameter of a member of a constructed type or a constructed generic method, the parameter of the definition.</summary>
    public virtual ParameterSymbol OriginalDefinition => this;
}

/// <summary>A <c>let</c> or <c>var</c> inside a function, or a loop variable.</summary>
public sealed class LocalSymbol : Symbol
{
    internal LocalSymbol(string name, TypeSymbol type, bool isReadOnly, SyntaxToken identifier)
    {
        Name = name;
        Type = type;
        IsReadOnly = isReadOnly;
        Identifier = identifier;
    }

    public override SymbolKind Kind => SymbolKind.Local;

    public override string Name { get; }

    public TypeSymbol Type { get; }

    public bool IsReadOnly { get; }

    /// <summary>Where the name is declared.</summary>
    public SyntaxToken Identifier { get; }
}

/// <summary>
/// A lambda (ADR-0012): a function without a name inside another one. Its parameter types come from the function type
/// it is converted to, or from the lambda itself; so does its return type. Made by the binder each time it binds the
/// lambda, since a lambda passed to an overloaded function is tried with each candidate's parameter types.
/// </summary>
public sealed class LambdaSymbol : MethodSymbol
{
    internal LambdaSymbol(NamedTypeSymbol containingType, LambdaExpressionSyntax syntax, bool isStatic)
    {
        ContainingType = containingType;
        Syntax = syntax;
        IsStatic = isStatic;
    }

    public LambdaExpressionSyntax Syntax { get; }

    public override string Name => "lambda";

    public override MethodKind MethodKind => MethodKind.Lambda;

    public override NamedTypeSymbol ContainingType { get; }

    public override Accessibility Accessibility => Accessibility.Private;

    /// <summary>Whether the function around it has no <c>self</c>, so the lambda can't use it either.</summary>
    public override bool IsStatic { get; }

    public override TypeSymbol ReturnType => DeclaredReturnType;

    internal TypeSymbol DeclaredReturnType { get; set; } = ErrorTypeSymbol.Instance;

    public override ImmutableArray<ParameterSymbol> Parameters => DeclaredParameters;

    internal ImmutableArray<ParameterSymbol> DeclaredParameters { get; set; } = [];
}

/// <summary>A member of a constructed type: the definition's member with the type arguments filled in.</summary>
internal sealed class SubstitutedMethodSymbol(MethodSymbol original, NamedTypeSymbol containingType, TypeMap map) : MethodSymbol
{
    private ImmutableArray<ParameterSymbol> _parameters;

    public override string Name => original.Name;

    public override MethodKind MethodKind => original.MethodKind;

    public override NamedTypeSymbol ContainingType => containingType;

    public override Accessibility Accessibility => original.Accessibility;

    public override bool IsStatic => original.IsStatic;

    public override bool IsAsync => original.IsAsync;

    public override TypeSymbol ReturnType => map.Substitute(original.ReturnType);

    public override ImmutableArray<ParameterSymbol> Parameters
    {
        get
        {
            if (_parameters.IsDefault)
            {
                _parameters = [.. original.Parameters.Select(p => new SubstitutedParameterSymbol(p, this, map.Substitute(p.Type)))];
            }
            return _parameters;
        }
    }

    public override ImmutableArray<TypeParameterSymbol> TypeParameters => original.TypeParameters;

    public override bool IsAbstract => original.IsAbstract;

    public override bool IsVirtual => original.IsVirtual;

    public override bool IsOverride => original.IsOverride;

    public override bool IsSealed => original.IsSealed;

    public override bool IsReadOnly => original.IsReadOnly;

    public override RefKind ReturnRefKind => original.ReturnRefKind;

    public override MethodSymbol? OverriddenMethod => original.OverriddenMethod;

    public override bool IsExtensionMethod => original.IsExtensionMethod;

    public override MethodSymbol OriginalDefinition => original.OriginalDefinition;
}

/// <summary>A generic method with its type arguments: its parameter and return types have them in place of its type parameters.</summary>
internal sealed class ConstructedMethodSymbol : MethodSymbol
{
    private readonly MethodSymbol _constructedFrom;
    private readonly TypeMap _map;
    private ImmutableArray<ParameterSymbol> _parameters;

    public ConstructedMethodSymbol(MethodSymbol constructedFrom, ImmutableArray<TypeSymbol> typeArguments)
    {
        _constructedFrom = constructedFrom;
        TypeArguments = typeArguments;
        _map = new TypeMap(constructedFrom.TypeParameters, typeArguments);
    }

    public override ImmutableArray<TypeSymbol> TypeArguments { get; }

    public override MethodSymbol ConstructedFrom => _constructedFrom;

    /// <summary>Puts the type arguments in place of the method's type parameters, as in its parameter types.</summary>
    internal TypeSymbol Substitute(TypeSymbol type) => _map.Substitute(type);

    public override string Name => _constructedFrom.Name;

    public override MethodKind MethodKind => _constructedFrom.MethodKind;

    public override NamedTypeSymbol ContainingType => _constructedFrom.ContainingType;

    public override Accessibility Accessibility => _constructedFrom.Accessibility;

    public override bool IsStatic => _constructedFrom.IsStatic;

    public override TypeSymbol ReturnType => _map.Substitute(_constructedFrom.ReturnType);

    public override ImmutableArray<ParameterSymbol> Parameters
    {
        get
        {
            if (_parameters.IsDefault)
            {
                _parameters = [.. _constructedFrom.Parameters.Select(p => new SubstitutedParameterSymbol(p, this, _map.Substitute(p.Type)))];
            }
            return _parameters;
        }
    }

    public override ImmutableArray<TypeParameterSymbol> TypeParameters => _constructedFrom.TypeParameters;

    public override bool IsAbstract => _constructedFrom.IsAbstract;

    public override bool IsVirtual => _constructedFrom.IsVirtual;

    public override bool IsOverride => _constructedFrom.IsOverride;

    public override bool IsSealed => _constructedFrom.IsSealed;

    public override bool IsAsync => _constructedFrom.IsAsync;

    public override bool IsReadOnly => _constructedFrom.IsReadOnly;

    public override RefKind ReturnRefKind => _constructedFrom.ReturnRefKind;

    public override MethodSymbol? OverriddenMethod => _constructedFrom.OverriddenMethod;

    public override bool IsExtensionMethod => _constructedFrom.IsExtensionMethod;

    public override MethodSymbol OriginalDefinition => _constructedFrom.OriginalDefinition;
}

internal sealed class SubstitutedFieldSymbol(FieldSymbol original, NamedTypeSymbol containingType, TypeMap map) : FieldSymbol
{
    public override string Name => original.Name;

    public override NamedTypeSymbol ContainingType => containingType;

    public override Accessibility Accessibility => original.Accessibility;

    public override TypeSymbol Type => map.Substitute(original.Type);

    public override bool IsStatic => original.IsStatic;

    public override bool IsReadOnly => original.IsReadOnly;

    public override bool IsConst => original.IsConst;

    public override object? ConstantValue => original.ConstantValue;

    public override FieldSymbol OriginalDefinition => original.OriginalDefinition;
}

internal sealed class SubstitutedPropertySymbol(PropertySymbol original, NamedTypeSymbol containingType, TypeMap map) : PropertySymbol
{
    private ImmutableArray<ParameterSymbol> _parameters;

    public override string Name => original.Name;

    public override NamedTypeSymbol ContainingType => containingType;

    public override Accessibility Accessibility => original.Accessibility;

    public override TypeSymbol Type => map.Substitute(original.Type);

    public override bool IsStatic => original.IsStatic;

    public override ImmutableArray<ParameterSymbol> Parameters
    {
        get
        {
            if (_parameters.IsDefault)
            {
                _parameters = [.. original.Parameters.Select(p => new SubstitutedParameterSymbol(p, this, map.Substitute(p.Type)))];
            }
            return _parameters;
        }
    }

    public override bool HasGetter => original.HasGetter;

    public override bool HasSetter => original.HasSetter;

    public override Accessibility GetterAccessibility => original.GetterAccessibility;

    public override Accessibility SetterAccessibility => original.SetterAccessibility;

    public override RefKind ReturnRefKind => original.ReturnRefKind;

    public override bool IsAbstract => original.IsAbstract;

    public override bool IsVirtual => original.IsVirtual;

    public override bool IsOverride => original.IsOverride;

    public override bool IsSealed => original.IsSealed;

    public override PropertySymbol? OverriddenProperty => original.OverriddenProperty;

    public override PropertySymbol OriginalDefinition => original.OriginalDefinition;
}

internal sealed class SubstitutedParameterSymbol(ParameterSymbol original, Symbol containingSymbol, TypeSymbol type) : ParameterSymbol
{
    public override string Name => original.Name;

    public override Symbol ContainingSymbol => containingSymbol;

    public override TypeSymbol Type => type;

    public override int Ordinal => original.Ordinal;

    public override RefKind RefKind => original.RefKind;

    public override bool IsParams => original.IsParams;

    public override bool HasDefaultValue => original.HasDefaultValue;

    public override object? DefaultValue => original.DefaultValue;

    public override ParameterSymbol OriginalDefinition => original.OriginalDefinition;
}

/// <summary>
/// A property of a C# 14 extension block (ADR-0014, ADR-0051): <c>list.Second</c>, or <c>Vector3.Up2</c> for a static
/// one. C# implements its accessors as static methods of the class around the block, <c>get_Second(list)</c>; this
/// symbol holds them, with the block's type arguments in place once they are known from the value or type before the
/// dot (<see cref="Construct"/>). The type of the property comes from them. A property of a Nyxel extension block
/// (ADR-0054) is one too, its accessors <see cref="SourceExtensionMethodSymbol"/>s and its visibility its own.
/// </summary>
internal sealed class ExtensionPropertySymbol(string name, bool isStatic, MethodSymbol? getter, MethodSymbol? setter, Accessibility setterAccessibility,
    Accessibility accessibility = Accessibility.Public) : PropertySymbol
{
    public override string Name => name;

    /// <summary>The static class the block is in, whose methods the accessors are; for a Nyxel block, the block.</summary>
    public override NamedTypeSymbol ContainingType => (getter ?? setter)!.ContainingType;

    public override Accessibility Accessibility => accessibility;

    public override TypeSymbol Type => getter?.ReturnType ?? setter!.Parameters[^1].Type;

    public override bool IsStatic => isStatic;

    public override bool HasGetter => getter is not null;

    /// <summary>A C# setter only when public; a Nyxel one may be private to its block (<c>private set</c>), which is checked where it is set.</summary>
    public override bool HasSetter => setter is not null && (setterAccessibility == Accessibility.Public || setter.OriginalDefinition is SourceExtensionMethodSymbol);

    public override Accessibility GetterAccessibility => getter?.Accessibility ?? accessibility;

    public override Accessibility SetterAccessibility => setterAccessibility;

    /// <summary>The static method C# makes of the <c>get</c>; for an instance property its first parameter is the receiver.</summary>
    public MethodSymbol? Getter => getter;

    /// <summary>The static method C# makes of the <c>set</c>: the receiver (for an instance property), then the value.</summary>
    public MethodSymbol? Setter => setter;

    /// <summary>How the receiver is passed to the accessors: by value, <c>ref</c> or <c>in</c>.</summary>
    public RefKind ReceiverRefKind => !isStatic && (getter ?? setter)!.Parameters is [var receiver, ..] ? receiver.RefKind : RefKind.None;

    /// <summary>The property with the block's type arguments in place in its accessors.</summary>
    public ExtensionPropertySymbol Construct(ImmutableArray<TypeSymbol> typeArguments) =>
        typeArguments.IsEmpty ? this : new(name, isStatic, getter?.Construct(typeArguments), setter?.Construct(typeArguments), setterAccessibility, accessibility);
}
