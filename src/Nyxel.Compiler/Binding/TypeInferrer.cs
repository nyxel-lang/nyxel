using System.Collections.Immutable;
using Nyxel.Compiler.Symbols;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// The bounds and fixing of C#'s type inference (the C# specification, "type inference": exact, lower-bound and
/// upper-bound inferences, and fixing). Each type parameter of the method is unfixed with a set of bounds, or fixed to
/// a type. The phases that decide which inferences to make, from which arguments, are in MethodBinder.Inference.cs.
/// </summary>
/// <remarks>
/// <para>
/// Nyxel writes <c>T?</c> the same way for a reference type and for <c>Nullable&lt;T&gt;</c> (ADR-0009). C# infers
/// through <c>Nullable&lt;T&gt;</c> only from another <c>Nullable&lt;U&gt;</c>, while the <c>?</c> of a reference type is an
/// annotation it looks past when it matches the shapes of types; so does this.
/// </para>
/// <para>
/// A bound keeps its <c>?</c>: two arguments <c>string</c> and <c>string?</c> for one <c>T</c> make it <c>string?</c>,
/// as C#'s nullable analysis infers it too.
/// </para>
/// </remarks>
internal sealed class TypeInferrer
{
    private readonly ImmutableArray<TypeParameterSymbol> _parameters;
    private readonly TypeSymbol?[] _fixed;
    private readonly List<TypeSymbol>[] _exact;
    private readonly List<TypeSymbol>[] _lower;
    private readonly List<TypeSymbol>[] _upper;

    public TypeInferrer(ImmutableArray<TypeParameterSymbol> parameters)
    {
        _parameters = parameters;
        _fixed = new TypeSymbol?[parameters.Length];
        _exact = [.. parameters.Select(_ => new List<TypeSymbol>())];
        _lower = [.. parameters.Select(_ => new List<TypeSymbol>())];
        _upper = [.. parameters.Select(_ => new List<TypeSymbol>())];
    }

    public int Count => _parameters.Length;

    public bool IsFixed(int index) => _fixed[index] is not null;

    public bool HasBounds(int index) => _exact[index].Count + _lower[index].Count + _upper[index].Count > 0;

    public bool AllFixed => _fixed.All(t => t is not null);

    /// <summary>The fixed types, in the order of the type parameters; only once <see cref="AllFixed"/>.</summary>
    public ImmutableArray<TypeSymbol> Result => [.. _fixed.Select(t => t!)];

    /// <summary>The index of <paramref name="type"/> when it is one of the method's type parameters, unfixed.</summary>
    public int UnfixedIndex(TypeSymbol type)
    {
        if (type is not TypeParameterSymbol parameter)
        {
            return -1;
        }
        var index = _parameters.IndexOf(parameter, ReferenceEqualityComparer.Instance);
        return index >= 0 && _fixed[index] is null ? index : -1;
    }

    /// <summary>Whether an unfixed type parameter occurs in <paramref name="type"/>.</summary>
    public bool ContainsUnfixed(TypeSymbol type) => Occurs(type, t => UnfixedIndex(t) >= 0);

    /// <summary>Whether the type parameter at <paramref name="index"/> occurs in <paramref name="type"/>.</summary>
    public bool Contains(TypeSymbol type, int index) => Occurs(type, t => ReferenceEquals(t, _parameters[index]));

    private static bool Occurs(TypeSymbol type, Func<TypeSymbol, bool> match) => type switch
    {
        TypeParameterSymbol => match(type),
        ArrayTypeSymbol array => Occurs(array.ElementType, match),
        NullableTypeSymbol nullable => Occurs(nullable.UnderlyingType, match),
        NamedTypeSymbol named => named.AllTypeArguments.Any(a => Occurs(a, match)),
        _ => false,
    };

    /// <summary>The fixed type parameters replaced by their types; the unfixed ones stay as they are.</summary>
    public TypeSymbol Substitute(TypeSymbol type)
    {
        var parameters = ImmutableArray.CreateBuilder<TypeParameterSymbol>();
        var arguments = ImmutableArray.CreateBuilder<TypeSymbol>();
        for (var i = 0; i < _parameters.Length; i++)
        {
            if (_fixed[i] is { } fixedType)
            {
                parameters.Add(_parameters[i]);
                arguments.Add(fixedType);
            }
        }
        return parameters.Count == 0 ? type : new TypeMap(parameters.ToImmutable(), arguments.ToImmutable()).Substitute(type);
    }

    // Inferences ---------------------------------------------------------------------------------------------------

    public void Exact(TypeSymbol u, TypeSymbol v)
    {
        if (UnfixedIndex(v) is >= 0 and var index)
        {
            _exact[index].Add(u);
            return;
        }
        if (v is NullableTypeSymbol nullableV)
        {
            if (u is NullableTypeSymbol nullableU)
            {
                Exact(nullableU.UnderlyingType, nullableV.UnderlyingType);
            }
            else if (!IsNullableValueType(nullableV))
            {
                Exact(u, nullableV.UnderlyingType);
            }
            return;
        }
        u = WithoutAnnotation(u);
        switch (u, v)
        {
            case (ArrayTypeSymbol arrayU, ArrayTypeSymbol arrayV) when arrayU.Rank == arrayV.Rank:
                Exact(arrayU.ElementType, arrayV.ElementType);
                break;
            case (NamedTypeSymbol namedU, NamedTypeSymbol namedV) when namedV.AllTypeArguments.Length > 0 && ReferenceEquals(namedU.OriginalDefinition, namedV.OriginalDefinition):
                foreach (var (a, b) in namedU.AllTypeArguments.Zip(namedV.AllTypeArguments))
                {
                    Exact(a, b);
                }
                break;
        }
    }

    public void LowerBound(TypeSymbol u, TypeSymbol v)
    {
        if (UnfixedIndex(v) is >= 0 and var index)
        {
            _lower[index].Add(u);
            return;
        }
        if (v is NullableTypeSymbol nullableV)
        {
            if (u is NullableTypeSymbol nullableU)
            {
                LowerBound(nullableU.UnderlyingType, nullableV.UnderlyingType);
            }
            else if (!IsNullableValueType(nullableV))
            {
                LowerBound(u, nullableV.UnderlyingType);
            }
            return;
        }
        u = WithoutAnnotation(u);
        if (u is ArrayTypeSymbol arrayU)
        {
            // An array's elements vary as a reference type allows (array covariance), and a one-dimensional one is
            // the generic collection interfaces of its elements.
            if (v is ArrayTypeSymbol arrayV && arrayV.Rank == arrayU.Rank)
            {
                ElementInference(arrayU.ElementType, arrayV.ElementType, lower: true);
                return;
            }
            if (arrayU.Rank == 1 && IsArrayInterface(v, out var elementV))
            {
                ElementInference(arrayU.ElementType, elementV, lower: true);
                return;
            }
        }
        if (v is not NamedTypeSymbol { AllTypeArguments.Length: > 0 } constructedV || FindUnique(u, constructedV) is not { } match)
        {
            return;
        }
        var parameters = constructedV.OriginalDefinition.AllTypeParameters;
        for (var i = 0; i < parameters.Length; i++)
        {
            var (a, b) = (match.AllTypeArguments[i], constructedV.AllTypeArguments[i]);
            if (!a.IsReferenceType)
            {
                Exact(a, b);
                continue;
            }
            switch (parameters[i].Variance)
            {
                case VarianceKind.Out:
                    LowerBound(a, b);
                    break;
                case VarianceKind.In:
                    UpperBound(a, b);
                    break;
                default:
                    Exact(a, b);
                    break;
            }
        }
    }

    public void UpperBound(TypeSymbol u, TypeSymbol v)
    {
        if (UnfixedIndex(v) is >= 0 and var index)
        {
            _upper[index].Add(u);
            return;
        }
        if (u is NullableTypeSymbol nullableU && v is NullableTypeSymbol nullableV)
        {
            UpperBound(nullableU.UnderlyingType, nullableV.UnderlyingType);
            return;
        }
        if (v is NullableTypeSymbol annotatedV && !IsNullableValueType(annotatedV))
        {
            UpperBound(u, annotatedV.UnderlyingType);
            return;
        }
        u = WithoutAnnotation(u);
        if (v is ArrayTypeSymbol arrayV)
        {
            if (u is ArrayTypeSymbol arrayU && arrayU.Rank == arrayV.Rank)
            {
                ElementInference(arrayU.ElementType, arrayV.ElementType, lower: false);
                return;
            }
            if (arrayV.Rank == 1 && IsArrayInterface(u, out var elementU))
            {
                ElementInference(elementU, arrayV.ElementType, lower: false);
                return;
            }
        }
        if (u is not NamedTypeSymbol { AllTypeArguments.Length: > 0 } constructedU || FindUnique(v, constructedU) is not { } match)
        {
            return;
        }
        var parameters = constructedU.OriginalDefinition.AllTypeParameters;
        for (var i = 0; i < parameters.Length; i++)
        {
            var (a, b) = (constructedU.AllTypeArguments[i], match.AllTypeArguments[i]);
            if (!a.IsReferenceType)
            {
                Exact(a, b);
                continue;
            }
            switch (parameters[i].Variance)
            {
                case VarianceKind.Out:
                    UpperBound(a, b);
                    break;
                case VarianceKind.In:
                    LowerBound(a, b);
                    break;
                default:
                    Exact(a, b);
                    break;
            }
        }
    }

    /// <summary>From an array's element type to another: lower or upper bound for a reference type, exact otherwise.</summary>
    private void ElementInference(TypeSymbol u, TypeSymbol v, bool lower)
    {
        if (!u.IsReferenceType)
        {
            Exact(u, v);
        }
        else if (lower)
        {
            LowerBound(u, v);
        }
        else
        {
            UpperBound(u, v);
        }
    }

    /// <summary>
    /// The one type made from the same generic type as <paramref name="pattern"/> that <paramref name="type"/> is,
    /// inherits from or implements; null when there is none, or more than one (C# makes no inference then).
    /// </summary>
    private static NamedTypeSymbol? FindUnique(TypeSymbol type, NamedTypeSymbol pattern)
    {
        var definition = pattern.OriginalDefinition;
        var found = new List<NamedTypeSymbol>();
        // The type itself (a class, struct, interface or delegate) and its base classes.
        for (TypeSymbol? current = type; current != null; current = current.BaseType)
        {
            if (current is NamedTypeSymbol named && ReferenceEquals(named.OriginalDefinition, definition))
            {
                found.Add(named);
            }
        }
        found.AddRange(type.AllInterfaces().Where(i => ReferenceEquals(i.OriginalDefinition, definition) && !found.Contains(i)));
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>
    /// Whether a type is one of the generic interfaces a one-dimensional array implements, as C#'s inference lists
    /// them: <c>IEnumerable&lt;T&gt;</c>, <c>ICollection&lt;T&gt;</c>, <c>IList&lt;T&gt;</c>, <c>IReadOnlyCollection&lt;T&gt;</c>,
    /// <c>IReadOnlyList&lt;T&gt;</c>.
    /// </summary>
    private static bool IsArrayInterface(TypeSymbol type, out TypeSymbol element)
    {
        element = ErrorTypeSymbol.Instance;
        if (type is not NamedTypeSymbol { TypeKind: TypeKind.Interface, Arity: 1, Name: "IEnumerable" or "ICollection" or "IList" or "IReadOnlyCollection" or "IReadOnlyList" } named
            || named.ContainingNamespace?.FullName != "System.Collections.Generic")
        {
            return false;
        }
        element = named.TypeArguments[0];
        return true;
    }

    /// <summary>The .NET <c>Nullable&lt;T&gt;</c>: a <c>T?</c> of a value type, or of a type parameter that must be one.</summary>
    private static bool IsNullableValueType(NullableTypeSymbol type) =>
        type.UnderlyingType.IsValueType || type.UnderlyingType is TypeParameterSymbol { HasValueTypeConstraint: true };

    /// <summary>The type without the <c>?</c> of a reference type, which C# looks past when it matches shapes.</summary>
    private static TypeSymbol WithoutAnnotation(TypeSymbol type) =>
        type is NullableTypeSymbol nullable && !IsNullableValueType(nullable) ? nullable.UnderlyingType : type;

    // Fixing -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Fixes a type parameter to the one of its bounds that every other candidate converts to, after leaving out the
    /// candidates an exact bound isn't, a lower bound doesn't convert to, or that don't convert to an upper bound.
    /// False when there is no such type, or more than one.
    /// </summary>
    public bool Fix(int index)
    {
        var candidates = _exact[index].Concat(_lower[index]).Concat(_upper[index]).Distinct(ReferenceEqualityComparer.Instance).Cast<TypeSymbol>().ToList();
        foreach (var bound in _exact[index])
        {
            candidates.RemoveAll(c => !ReferenceEquals(c, bound));
        }
        foreach (var bound in _lower[index])
        {
            candidates.RemoveAll(c => Conversions.ClassifyImplicit(bound, c) is null);
        }
        foreach (var bound in _upper[index])
        {
            candidates.RemoveAll(c => Conversions.ClassifyImplicit(c, bound) is null);
        }
        var best = candidates.Where(c => candidates.All(other => ReferenceEquals(other, c) || Conversions.ClassifyImplicit(other, c) is not null)).ToList();
        if (best.Count != 1)
        {
            return false;
        }
        _fixed[index] = best[0];
        return true;
    }
}
