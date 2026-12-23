using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

// .NET's default values, all zeros, of types that don't take them (ADR-0057).
internal sealed partial class MethodBinder
{
    /// <summary>
    /// .NET functions whose <c>T?</c> is for classes only: with nothing to give they throw when T is a struct (Max of
    /// an empty list, a JSON null), or it is for values the caller gave (EqualityComparer.Create). The signature
    /// doesn't say so. ZeroValueTests calls them.
    /// </summary>
    private static readonly Dictionary<string, string[]> _noZerosFrom = new()
    {
        ["System.Linq.Enumerable"] = ["Max", "MaxBy", "Min", "MinBy"],
        ["System.Linq.ParallelEnumerable"] = ["Max", "Min"],
        ["System.Linq.Queryable"] = ["Max", "MaxBy", "Min", "MinBy"],
        ["System.Linq.AsyncEnumerable"] = ["MaxAsync", "MaxByAsync", "MinAsync", "MinByAsync"],
        ["System.Text.Json.JsonSerializer"] = ["Deserialize", "DeserializeAsync", "DeserializeAsyncEnumerable"],
        ["System.Net.Http.Json.HttpClientJsonExtensions"] = ["DeleteFromJsonAsync", "GetFromJsonAsync", "GetFromJsonAsAsyncEnumerable"],
        ["System.Net.Http.Json.HttpContentJsonExtensions"] = ["ReadFromJsonAsync", "ReadFromJsonAsAsyncEnumerable"],
        ["System.Data.DataRowExtensions"] = ["Field"],
        ["System.Collections.Generic.EqualityComparer"] = ["Create"],
    };

    /// <summary>
    /// A .NET function that returns an unconstrained <c>T?</c> gives T's default value when it has nothing to give, and
    /// so does one that passes it to a lambda (<c>LeftJoin</c>). For a class that is null, and the type says so; for a
    /// value type the type is T itself (ADR-0031), so the value must be one T allows.
    /// </summary>
    private bool CheckGivesNoInvalidZeros(MethodSymbol method, SyntaxNode name)
    {
        if (method.OriginalDefinition is not MetadataMethodSymbol definition
            || (_noZerosFrom.TryGetValue(FullNameOf(definition.ContainingType), out var functions) && functions.Contains(definition.Name)))
        {
            return true;
        }
        TypeSymbol ArgumentOf(TypeParameterSymbol parameter)
        {
            var own = definition.TypeParameters.IndexOf(parameter, ReferenceEqualityComparer.Instance);
            return own >= 0 ? method.TypeArguments[own] : ArgumentOfType(method.ContainingType, parameter);
        }
        if (InvalidZeros(DefaultsIn(definition.ReturnType), ArgumentOf) is var (parameter, argument, problem))
        {
            ReportGivesInvalidZeros(name, definition, "", parameter, argument, problem);
            return false;
        }
        var passed = definition.Parameters.Select(p => SymbolTable.DelegateInvoke(p.Type.NonNullable)).OfType<MethodSymbol>()
            .SelectMany(invoke => invoke.Parameters).SelectMany(p => DefaultsIn(p.Type));
        if (InvalidZeros(passed, ArgumentOf) is var (toLambda, lambdaArgument, lambdaProblem))
        {
            ReportGivesInvalidZeros(name, definition, "the function passed to it ", toLambda, lambdaArgument, lambdaProblem);
            return false;
        }
        return true;
    }

    /// <summary>As for a function, for reading a property (<c>SortedSet&lt;T&gt;.Max</c>) or an indexer.</summary>
    private bool CheckGivesNoInvalidZeros(PropertySymbol property, ExpressionSyntax syntax)
    {
        if (property is ExtensionPropertySymbol { Getter: { } getter })
        {
            return IsAssigned(syntax) || CheckGivesNoInvalidZeros(getter, NameOf(syntax));
        }
        if (property.OriginalDefinition is not MetadataPropertySymbol definition || IsAssigned(syntax)
            || InvalidZeros(DefaultsIn(definition.Type), p => ArgumentOfType(property.ContainingType, p)) is not var (parameter, argument, problem))
        {
            return true;
        }
        ReportGivesInvalidZeros(NameOf(syntax), definition, "", parameter, argument, problem);
        return false;

        static bool IsAssigned(ExpressionSyntax syntax) => syntax.Parent is AssignmentStatementSyntax assignment && ReferenceEquals(assignment.Target, syntax);

        static SyntaxNode NameOf(ExpressionSyntax syntax) => (syntax as MemberAccessExpressionSyntax)?.Name ?? syntax;
    }

    private static TypeSymbol ArgumentOfType(NamedTypeSymbol type, TypeParameterSymbol parameter)
    {
        var index = type.OriginalDefinition.AllTypeParameters.IndexOf(parameter, ReferenceEqualityComparer.Instance);
        return index < 0 ? ErrorTypeSymbol.Instance : type.AllTypeArguments[index];
    }

    /// <summary>
    /// The unconstrained type parameters a .NET type has as <c>T?</c>, also inside it: <c>IEnumerable&lt;T?&gt;</c>,
    /// <c>ValueTask&lt;T?&gt;</c>. With <c>class</c> or a base class it is null, and with <c>struct</c> <c>Nullable&lt;T&gt;</c>.
    /// </summary>
    private static IEnumerable<TypeParameterSymbol> DefaultsIn(TypeSymbol type) => type switch
    {
        NullableTypeSymbol { UnderlyingType: TypeParameterSymbol parameter } => parameter.HasValueTypeConstraint || parameter.IsKnownReferenceType ? [] : [parameter],
        NullableTypeSymbol nullable => DefaultsIn(nullable.UnderlyingType),
        ArrayTypeSymbol array => DefaultsIn(array.ElementType),
        NamedTypeSymbol { TypeKind: not TypeKind.Delegate } named => named.AllTypeArguments.SelectMany(DefaultsIn),
        _ => [],
    };

    /// <summary>The first of the type parameters whose argument is a type that all zeros isn't a value of, or a type parameter that may be one.</summary>
    private (TypeParameterSymbol Parameter, TypeSymbol Argument, string Problem)? InvalidZeros(IEnumerable<TypeParameterSymbol> parameters, Func<TypeParameterSymbol, TypeSymbol> argumentOf)
    {
        foreach (var parameter in parameters)
        {
            var argument = argumentOf(parameter);
            if ((argument.IsValueType || argument is TypeParameterSymbol { IsKnownReferenceType: false }) && _context.Zeros.Problem(argument) is { } problem)
            {
                return (parameter, argument, problem);
            }
        }
        return null;
    }

    private void ReportGivesInvalidZeros(SyntaxNode name, Symbol definition, string to, TypeParameterSymbol parameter, TypeSymbol argument, string problem)
    {
        var type = SymbolDisplay.FormatType(argument);
        var advice = argument is TypeParameterSymbol { HasValueTypeConstraint: false }
            ? $"constrain '{type}' with 'class', so that finding nothing gives null"
            : $"look among '{type}?' values, where finding nothing gives null ('.Cast<{type}?>()' on a sequence)";
        // GetValueOrDefault(key, defaultValue), FirstOrDefault(defaultValue): an overload that takes a T as well.
        if (definition is MethodSymbol method && !TakesValue(method)
            && method.ContainingType.GetMembers(method.Name).OfType<MethodSymbol>().Any(o => o.Parameters.Length == method.Parameters.Length + 1 && TakesValue(o)))
        {
            advice = $"pass the '{type}' to give instead as one more argument, or {advice}";
        }
        Report(DiagnosticDescriptors.GivesInvalidZeros, name, definition.Name, to,
            $"{(argument is TypeParameterSymbol ? "may not be" : "isn't")} a valid '{type}': {problem}", advice);

        bool TakesValue(MethodSymbol candidate) => candidate.Parameters.Any(p => p.Type is TypeParameterSymbol t && t.Name == parameter.Name);
    }

    /// <summary><c>new array&lt;T&gt;(n)</c> of a type whose values can't be null or all zeros (ADR-0023, ADR-0057).</summary>
    private void ReportArrayElementsStartInvalid(ObjectCreationExpressionSyntax syntax, ArrayTypeSymbol array, string problem)
    {
        var element = array.ElementType;
        var type = SymbolDisplay.FormatType(element);
        var (start, instead) = element switch
        {
            TypeParameterSymbol { IsKnownReferenceType: false } => ($"null or all zeros, which may not be a valid '{type}': {problem}", ""),
            { IsValueType: true } => ($"all zeros, which isn't a valid '{type}': {problem}", ""),
            _ => ($"null, which '{type}' doesn't allow", $"make the elements '{type}?', or "),
        };
        Report(DiagnosticDescriptors.ArrayElementsStartInvalid, syntax.Type, SymbolDisplay.FormatType(array), start, instead);
    }

    private static string FullNameOf(NamedTypeSymbol type) => type.ContainingNamespace is { IsGlobal: false } ns ? $"{ns.FullName}.{type.Name}" : type.Name;
}
