using Nyxel.Compiler.Symbols;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// Flags enums (ADR-0024, ADR-0059): a value holds any number of cases, so it is compared as a whole with <c>==</c>
/// and asked for a case with .NET's <c>HasFlag</c>, not with <c>is</c>.
/// </summary>
internal static class FlagsEnums
{
    /// <summary>
    /// Nyxel's <c>flags enum</c>, or a .NET enum marked <c>[Flags]</c>. One that an engine forgot to mark is an enum
    /// like the others: its values don't tell (ADR-0059).
    /// </summary>
    public static bool IsFlagsEnum(TypeSymbol type) => type switch
    {
        SourceNamedTypeSymbol source => source.IsFlags,
        MetadataNamedTypeSymbol { TypeKind: TypeKind.Enum } metadata =>
            metadata.RoslynSymbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"),
        _ => false,
    };

    /// <summary>
    /// An enum of Nyxel's declared without <c>flags</c>: its values don't combine (ADR-0024). .NET's enums can all be
    /// combined, as in C#: engines don't always mark theirs.
    /// </summary>
    public static bool IsPlainNyxelEnum(TypeSymbol type) => type is SourceNamedTypeSymbol { TypeKind: TypeKind.Enum, IsFlags: false };

    /// <summary>.NET's <c>Enum.HasFlag</c>, not a function of the same name that an enum declares.</summary>
    public static bool IsHasFlag(MethodSymbol method) =>
        method is { Name: "HasFlag", IsStatic: false, ContainingType.SpecialType: SpecialType.System_Enum };

    /// <summary>
    /// The two enum values of <c>mask.HasFlag(Layer.Air)</c>, not necessarily of one enum; null for any other call,
    /// and for a <c>HasFlag</c> where either is only known to be some <c>System.Enum</c>.
    /// </summary>
    public static (BoundExpression Value, BoundExpression Flag)? HasFlagOperands(BoundCall call) =>
        call is
        {
            Method: var method,
            Receiver: { Type.TypeKind: TypeKind.Enum } value,
            Arguments: [{ Value: BoundConversion { ConversionKind: ConversionKind.Boxing, Operand: { Type.TypeKind: TypeKind.Enum } flag } }],
        } && IsHasFlag(method) ? (value, flag) : null;

    /// <summary>
    /// The operands of a <c>HasFlag</c> that can be written with bit operations. Called as it is, it puts both values
    /// in boxes, 48 bytes each time, until .NET optimizes the caller, which it never does in a debug build.
    /// </summary>
    public static (BoundExpression Value, BoundExpression Flag)? BitTest(BoundCall call) =>
        HasFlagOperands(call) is var (value, flag) && ReferenceEquals(value.Type, flag.Type)
        && value.Type is NamedTypeSymbol { EnumUnderlyingType: { } underlying } && Conversions.IsWholeNumber(underlying.SpecialType)
            ? (value, flag)
            : null;
}
