using System.Collections.Immutable;

namespace Nyxel.Compiler.Symbols;

/// <summary>
/// The static method C# makes of a function or accessor of a Nyxel <c>extension</c> block (ADR-0014, ADR-0054), as
/// callers see it: the value before the dot is its first parameter (<c>self</c>), its type parameters are the block's
/// and then the function's own. <c>pos.Flat()</c> is the call <c>Vector3Extensions.Flat(pos)</c>, found and chosen as
/// a C# extension method is (ADR-0051), and lowered as that call. A property's accessors are <c>get_X</c> and
/// <c>set_X</c>, held by an <see cref="ExtensionPropertySymbol"/>. The function itself, with <c>self</c>, is
/// <see cref="Declared"/>: its body is bound and lowered as declared.
/// </summary>
internal sealed class SourceExtensionMethodSymbol : MethodSymbol
{
    private readonly SourceNamedTypeSymbol _block;
    private ImmutableArray<ParameterSymbol> _parameters;

    public SourceExtensionMethodSymbol(SourceMethodSymbol declared)
    {
        Declared = declared;
        _block = declared.ContainingType;
    }

    /// <summary>The function or accessor declared in the block.</summary>
    public SourceMethodSymbol Declared { get; }

    /// <summary>The function's name; <c>get_X</c> or <c>set_X</c> for an accessor, as C# names them.</summary>
    public override string Name => Declared.MethodKind switch
    {
        MethodKind.PropertyGet => "get_" + Declared.Name,
        MethodKind.PropertySet => "set_" + Declared.Name,
        _ => Declared.Name,
    };

    public override MethodKind MethodKind => MethodKind.Ordinary;

    /// <summary>The block: private members are for its own code (ADR-0014).</summary>
    public override NamedTypeSymbol ContainingType => _block;

    public override Accessibility Accessibility => Declared.Accessibility;

    public override bool IsStatic => true;

    public override bool IsAsync => Declared.IsAsync;

    /// <summary>A function with <c>self</c>: called on a value.</summary>
    public override bool IsExtensionMethod => Declared is { MethodKind: MethodKind.Ordinary, IsStatic: false };

    /// <summary>The block's type parameters, then the function's own, as in the static method C# makes.</summary>
    public override ImmutableArray<TypeParameterSymbol> TypeParameters => _block.TypeParameters.AddRange(Declared.TypeParameters);

    /// <summary>How many of <see cref="TypeParameters"/> are the block's.</summary>
    public int BlockArity => _block.Arity;

    public override TypeSymbol ReturnType => Declared.ReturnType;

    /// <summary>For a member with <c>self</c>, the receiver first: by <c>ref</c> for <c>var self</c> (ADR-0032); then the declared parameters.</summary>
    public override ImmutableArray<ParameterSymbol> Parameters
    {
        get
        {
            if (_parameters.IsDefault)
            {
                _parameters = Declared.IsStatic
                    ? Declared.Parameters
                    : Declared.Parameters.Insert(0, new ExtensionReceiverParameterSymbol(this, _block.SelfType, Declared.HasVarSelf ? RefKind.Ref : RefKind.None));
            }
            return _parameters;
        }
    }
}

/// <summary>The value before the dot of a Nyxel extension's function, as the first parameter of its static method: <c>self</c>.</summary>
internal sealed class ExtensionReceiverParameterSymbol(MethodSymbol method, TypeSymbol type, RefKind refKind) : ParameterSymbol
{
    public override string Name => "self";

    public override Symbol ContainingSymbol => method;

    public override TypeSymbol Type => type;

    public override int Ordinal => 0;

    public override RefKind RefKind => refKind;
}
