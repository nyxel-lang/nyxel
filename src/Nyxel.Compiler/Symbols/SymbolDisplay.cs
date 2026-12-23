using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Symbols;

/// <summary>
/// Names of symbols as diagnostics show them, in Nyxel's spelling: <c>int</c> rather than <c>Int32</c>,
/// <c>array&lt;int&gt;</c> rather than <c>int[]</c> (docs/design/semantic-analysis.md, "诊断").
/// </summary>
public static class SymbolDisplay
{
    public static string Format(Symbol symbol) => symbol switch
    {
        TypeSymbol type => FormatType(type),
        MethodSymbol { IsNamedInit: true } namedInit =>
            $"init {FormatType(namedInit.ContainingType)}.{namedInit.Name}({FormatParameters(namedInit)})",
        MethodSymbol { MethodKind: MethodKind.Constructor } constructor =>
            $"init {FormatType(constructor.ContainingType)}({FormatParameters(constructor)})",
        MethodSymbol method => $"{FormatType(method.ContainingType)}.{SyntaxFacts.EscapeName(method.Name)}{FormatTypeArguments(method)}({FormatParameters(method)})"
            + (method.ReturnsVoid ? "" : $" -> {FormatType(method.ReturnType)}"),
        SourceEnumCaseSymbol { HasData: true } dataCase => $"{FormatType(dataCase.ContainingType)}.{dataCase.Name}({string.Join(", ", dataCase.Items.Select(FormatParameter))})",
        FieldSymbol field => $"{FormatType(field.ContainingType)}.{SyntaxFacts.EscapeName(field.Name)}",
        PropertySymbol { IsIndexer: true } indexer => $"{FormatType(indexer.ContainingType)}[{string.Join(", ", indexer.Parameters.Select(FormatParameter))}]",
        PropertySymbol property => $"{FormatType(property.ContainingType)}.{SyntaxFacts.EscapeName(property.Name)}",
        NamespaceSymbol ns => ns.FullName,
        _ => symbol.Name,
    };

    public static string FormatType(TypeSymbol type) => type switch
    {
        ArrayTypeSymbol array => $"{array.Name}<{FormatType(array.ElementType)}>",
        NullableTypeSymbol nullable => $"{FormatType(nullable.UnderlyingType)}?",
        NamedTypeSymbol named when Keyword(named.SpecialType) is { } keyword => keyword,
        NamedTypeSymbol function when SymbolTable.IsFunctionType(function) => FormatFunctionType(function),
        // An extension block is shown as the C# class its members are in, whose static methods they are to callers.
        SourceNamedTypeSymbol { IsExtension: true } extension => extension.Name,
        NamedTypeSymbol { Arity: > 0 } generic => $"{generic.Name}<{string.Join(", ", generic.TypeArguments.Select(FormatType))}>",
        _ => type.Name,
    };

    /// <summary><c>Func&lt;Enemy, bool&gt;</c> as <c>func(Enemy) -&gt; bool</c>, <c>Action&lt;int&gt;</c> as <c>func(int)</c> (ADR-0012).</summary>
    private static string FormatFunctionType(NamedTypeSymbol function)
    {
        var arguments = function.TypeArguments;
        if (function.Name == "Action")
        {
            return $"func({string.Join(", ", arguments.Select(FormatType))})";
        }
        return $"func({string.Join(", ", arguments[..^1].Select(FormatType))}) -> {FormatType(arguments[^1])}";
    }

    /// <summary><c>&lt;T&gt;</c> for a generic method, <c>&lt;int&gt;</c> once its type arguments are known; nothing otherwise.</summary>
    public static string FormatTypeArguments(MethodSymbol method) =>
        method.IsGeneric ? $"<{string.Join(", ", method.TypeArguments.Select(FormatType))}>" : "";

    private static string FormatParameters(MethodSymbol method) => string.Join(", ", method.Parameters.Select(FormatParameter));

    private static string FormatParameter(ParameterSymbol parameter) => $"{SyntaxFacts.EscapeName(parameter.Name)}: {FormatType(parameter.Type)}";

    /// <summary>The Nyxel keyword for a built-in type (ADR-0007), or null.</summary>
    public static string? Keyword(SpecialType type) => type switch
    {
        SpecialType.System_Boolean => "bool",
        SpecialType.System_Byte => "byte",
        SpecialType.System_SByte => "sbyte",
        SpecialType.System_Int16 => "short",
        SpecialType.System_UInt16 => "ushort",
        SpecialType.System_Int32 => "int",
        SpecialType.System_UInt32 => "uint",
        SpecialType.System_Int64 => "long",
        SpecialType.System_UInt64 => "ulong",
        SpecialType.System_Single => "float",
        SpecialType.System_Double => "double",
        SpecialType.System_Decimal => "decimal",
        SpecialType.System_Char => "char",
        SpecialType.System_String => "string",
        SpecialType.System_Object => "object",
        SpecialType.System_Void => "void",
        _ => null,
    };
}
