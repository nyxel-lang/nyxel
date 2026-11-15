using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

// Generic functions: type arguments inferred from a call's arguments (C#'s rules, docs/design/semantic-analysis.md,
// "泛型推断"), or from the function type a function name is converted to; and the constraints the type arguments must
// satisfy. The bounds and fixing are in TypeInferrer.

internal sealed partial class MethodBinder
{
    /// <summary>
    /// The type arguments of a call to a generic method, inferred from its arguments in C#'s two phases: first from
    /// the arguments with a type and the types written on lambdas, then, as type parameters get fixed, from what the
    /// lambdas and function names given as arguments return with the parameter types known by then. With
    /// <paramref name="literalsFollow"/> (ADR-0037, step 1) a type argument comes from the other arguments and the
    /// literals follow it; only a type parameter nothing else gives a bound to gets the literals' default types
    /// (<c>Pick(1)</c> is <c>Pick&lt;int&gt;</c>). Null when inference fails.
    /// </summary>
    private ImmutableArray<TypeSymbol>? InferTypeArguments(MethodSymbol method, int[] parameterOf, ImmutableArray<PendingArgument> arguments, bool literalsFollow)
    {
        var inferrer = Infer(method, parameterOf, arguments, literalsFollow);
        return inferrer.AllFixed ? inferrer.Result : null;
    }

    /// <summary>
    /// For reporting a failed inference: the parameter types with the type arguments C#'s rules got to before they
    /// failed, and the type parameters they didn't get to left in.
    /// </summary>
    private Func<TypeSymbol, TypeSymbol> InferKnownTypes(MethodSymbol method, int[] parameterOf, ImmutableArray<PendingArgument> arguments) =>
        Infer(method, parameterOf, arguments, literalsFollow: false).Substitute;

    /// <summary>The inference itself; it stops where it fails, with the type parameters fixed so far.</summary>
    private TypeInferrer Infer(MethodSymbol method, int[] parameterOf, ImmutableArray<PendingArgument> arguments, bool literalsFollow)
    {
        var inferrer = new TypeInferrer(method.TypeParameters);
        var types = parameterOf.Select(p => method.Parameters[p].Type).ToImmutableArray();
        // ADR-0037: the literals whose bounds wait until nothing else gives their type parameters one.
        var waiting = new List<int>();

        // The first phase.
        for (var i = 0; i < arguments.Length; i++)
        {
            switch (arguments[i])
            {
                case { Value: BoundUnboundLambda lambda }:
                    if (FunctionInvoke(types[i]) is { } invoke)
                    {
                        ExplicitLambdaInferences(lambda.Syntax, invoke, inferrer);
                    }
                    break;
                case { Value: BoundMethodGroup }:
                case { Value.Type: NullTypeSymbol }:
                    break;
                case { IsLiteral: true } when literalsFollow:
                    waiting.Add(i);
                    break;
                case var argument:
                    inferrer.LowerBound(argument.Value.Type, types[i]);
                    break;
            }
        }

        // The second phase, as Roslyn orders it: the output type inferences that can be made, then fixing.
        while (!inferrer.AllFixed)
        {
            var progress = Step();
            if (progress is null)
            {
                break;
            }
            if (progress == false)
            {
                // Stuck. A literal waiting for a type parameter that nothing else gave a bound gives it its default
                // type (ADR-0037: only literals, the default type), and inference goes on.
                var bounded = Enumerable.Range(0, inferrer.Count).Where(inferrer.HasBounds).ToHashSet();
                var unbounded = waiting.Where(i => Enumerable.Range(0, inferrer.Count)
                    .Any(p => !inferrer.IsFixed(p) && !bounded.Contains(p) && inferrer.Contains(types[i], p))).ToList();
                if (unbounded.Count == 0)
                {
                    break;
                }
                foreach (var i in unbounded)
                {
                    inferrer.LowerBound(arguments[i].Value.Type, types[i]);
                    waiting.Remove(i);
                }
            }
        }
        return inferrer;

        // One round: the output type inferences that can be made, then fixing. False when there was nothing to fix,
        // null when fixing failed.
        bool? Step()
        {
            for (var i = 0; i < arguments.Length; i++)
            {
                if (arguments[i].IsFunction && FunctionInvoke(types[i]) is { } invoke
                    && inferrer.ContainsUnfixed(invoke.ReturnType) && !InputTypes(arguments[i], invoke).Any(inferrer.ContainsUnfixed))
                {
                    OutputTypeInference(arguments[i], types[i], invoke, inferrer);
                }
            }
            var dependsOn = Dependencies(arguments, types, inferrer);
            var progress = FixWhere(inferrer, i => !Enumerable.Range(0, inferrer.Count).Any(j => dependsOn[i, j]));
            if (progress == false)
            {
                progress = FixWhere(inferrer, i => Enumerable.Range(0, inferrer.Count).Any(j => dependsOn[j, i]));
            }
            return progress;
        }
    }

    /// <summary>The <c>Invoke</c> of a function type, or of the <c>T?</c> of one; null for any other type.</summary>
    private static MethodSymbol? FunctionInvoke(TypeSymbol type) =>
        type.NonNullable is { TypeKind: TypeKind.Delegate } functionType ? SymbolTable.DelegateInvoke(functionType) : null;

    /// <summary>
    /// What a lambda says by itself: the types written on all its parameters are exactly the function type's, and so
    /// is the return type written on it (C#'s explicit parameter type and explicit return type inferences).
    /// </summary>
    private void ExplicitLambdaInferences(LambdaExpressionSyntax lambda, MethodSymbol invoke, TypeInferrer inferrer)
    {
        var parameters = lambda.ParameterList.Parameters.OfType<ParameterSyntax>().ToImmutableArray();
        if (IsExplicitlyTyped(lambda) && parameters.Length == invoke.Parameters.Length)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                inferrer.Exact(_scope.BindType(parameters[i].Type!), invoke.Parameters[i].Type);
            }
        }
        if (lambda.ReturnType is { } returnType)
        {
            inferrer.Exact(_scope.BindType(returnType.Type), invoke.ReturnType);
        }
    }

    /// <summary>A lambda with a type written on each of its parameters (C#'s explicitly typed anonymous function).</summary>
    private static bool IsExplicitlyTyped(LambdaExpressionSyntax lambda) =>
        lambda.ParameterList.Parameters.OfType<ParameterSyntax>().All(p => p.Type is not null);

    /// <summary>
    /// The types that must be known before an argument can say what it returns: the parameter types of the function
    /// type, for a lambda without types on its parameters and for a function name. None for other arguments.
    /// </summary>
    private static IEnumerable<TypeSymbol> InputTypes(PendingArgument argument, MethodSymbol invoke) => argument.Value switch
    {
        BoundUnboundLambda lambda when !IsExplicitlyTyped(lambda.Syntax) => invoke.Parameters.Select(p => p.Type),
        BoundMethodGroup => invoke.Parameters.Select(p => p.Type),
        _ => [],
    };

    /// <summary>
    /// What a lambda or function name returns, with the parameter types fixed so far, is a lower bound for the return
    /// type of the function type. A lambda with a written return type made its inference in the first phase.
    /// </summary>
    private void OutputTypeInference(PendingArgument argument, TypeSymbol parameterType, MethodSymbol invoke, TypeInferrer inferrer)
    {
        if (FunctionInvoke(inferrer.Substitute(parameterType)) is not { } known)
        {
            return;
        }
        var returned = argument.Value switch
        {
            BoundUnboundLambda { Syntax.ReturnType: null } lambda => InferredReturnType(lambda.Syntax, known),
            BoundMethodGroup group => FunctionValueTarget(group, [.. known.Parameters.Select(p => p.Type)], null) is { ReturnsVoid: false } target ? target.ReturnType : null,
            _ => null,
        };
        if (returned is not null)
        {
            inferrer.LowerBound(returned, invoke.ReturnType);
        }
    }

    /// <summary>
    /// <c>dependsOn[i, j]</c>: type parameter i depends on j, both unfixed. i depends directly on j when an argument
    /// needs j to be known before it says what it returns (an input type), and i is in what it returns (the output
    /// type); "depends on" goes on through other type parameters.
    /// </summary>
    private static bool[,] Dependencies(ImmutableArray<PendingArgument> arguments, ImmutableArray<TypeSymbol> types, TypeInferrer inferrer)
    {
        var count = inferrer.Count;
        var dependsOn = new bool[count, count];
        for (var a = 0; a < arguments.Length; a++)
        {
            if (!arguments[a].IsFunction || FunctionInvoke(types[a]) is not { } invoke)
            {
                continue;
            }
            var inputs = InputTypes(arguments[a], invoke).ToList();
            for (var i = 0; i < count; i++)
            {
                if (inferrer.IsFixed(i) || !inferrer.Contains(invoke.ReturnType, i))
                {
                    continue;
                }
                for (var j = 0; j < count; j++)
                {
                    if (!inferrer.IsFixed(j) && inputs.Any(t => inferrer.Contains(t, j)))
                    {
                        dependsOn[i, j] = true;
                    }
                }
            }
        }
        // The transitive closure.
        for (var k = 0; k < count; k++)
        {
            for (var i = 0; i < count; i++)
            {
                for (var j = 0; j < count; j++)
                {
                    dependsOn[i, j] |= dependsOn[i, k] && dependsOn[k, j];
                }
            }
        }
        return dependsOn;
    }

    /// <summary>
    /// Fixes each unfixed type parameter that has bounds and meets <paramref name="condition"/>. True when it fixed
    /// some, false when there were none to fix, null when fixing one failed.
    /// </summary>
    private static bool? FixWhere(TypeInferrer inferrer, Func<int, bool> condition)
    {
        var toFix = Enumerable.Range(0, inferrer.Count).Where(i => !inferrer.IsFixed(i) && inferrer.HasBounds(i) && condition(i)).ToList();
        foreach (var index in toFix)
        {
            if (!inferrer.Fix(index))
            {
                return null;
            }
        }
        return toFix.Count > 0;
    }

    // Constraints ------------------------------------------------------------------------------------------------

    /// <summary>
    /// The first type argument of a generic method that doesn't satisfy its type parameter's constraints by C#'s rules,
    /// with what is wrong; null when they all do. Such a method doesn't apply to the call, as in C#. A <c>T?</c> where
    /// the constraints rule out null is <see cref="CheckNullableTypeArguments"/>'s: C# only warns about it, so it
    /// doesn't change which overload is chosen.
    /// </summary>
    private (TypeParameterSymbol Parameter, TypeSymbol Argument, string Reason)? ConstraintProblem(MethodSymbol method)
    {
        var map = new TypeMap(method.TypeParameters, method.TypeArguments);
        for (var i = 0; i < method.TypeParameters.Length; i++)
        {
            var (parameter, argument) = (method.TypeParameters[i], method.TypeArguments[i]);
            if (argument.IsError)
            {
                continue;
            }
            if (parameter.HasReferenceTypeConstraint && !argument.IsReferenceType)
            {
                return (parameter, argument, "it must be a reference type (a class, interface, array or function type)");
            }
            if (parameter.HasValueTypeConstraint && (!argument.IsValueType || argument.IsNullable))
            {
                return (parameter, argument, "it must be a struct or an enum, without '?'");
            }
            if (parameter.HasUnmanagedTypeConstraint && !IsUnmanaged(argument, []))
            {
                return (parameter, argument, "it must be a struct with no references in it (no class, string or array, also in its fields)");
            }
            if (parameter.HasConstructorConstraint && !CanCreateWithoutArguments(argument))
            {
                return (parameter, argument, "it must have a public 'init' without parameters, and not be abstract");
            }
            // C# looks past the ? of a reference type here: whether null may go in is CheckNullableTypeArguments's.
            var source = argument.IsReferenceType ? argument.NonNullable : argument;
            foreach (var constraint in parameter.ConstraintTypes.Select(map.Substitute))
            {
                if (Conversions.ClassifyImplicit(source, constraint.NonNullable) is not (ConversionKind.Identity or ConversionKind.ImplicitReference or ConversionKind.Boxing))
                {
                    return (parameter, argument, $"it must be, inherit from or implement '{SymbolDisplay.FormatType(constraint)}'");
                }
            }
        }
        return null;
    }

    /// <summary>
    /// A <c>T?</c> of a reference type as the type argument of a type parameter whose constraints rule out null
    /// (ADR-0031: C# warns, CS8631; Nyxel reports it). Checked on the method a call has chosen.
    /// </summary>
    private bool CheckNullableTypeArguments(MethodSymbol method, SyntaxNode syntax)
    {
        for (var i = 0; i < method.TypeParameters.Length; i++)
        {
            var (parameter, argument) = (method.TypeParameters[i], method.TypeArguments[i]);
            if (argument is { IsNullable: true, IsReferenceType: true } && !parameter.AllowsNullableArgument)
            {
                Report(DiagnosticDescriptors.ConstraintNotSatisfied, syntax, SymbolDisplay.FormatType(argument), parameter.Name, SymbolDisplay.Format(method.ConstructedFrom),
                    $"it may be null, and the constraints of '{parameter.Name}' rule null out; check the value first");
                return false;
            }
        }
        return true;
    }

    private void ReportConstraintProblem(MethodSymbol method, SyntaxNode syntax, (TypeParameterSymbol Parameter, TypeSymbol Argument, string Reason) problem) =>
        Report(DiagnosticDescriptors.ConstraintNotSatisfied, syntax, SymbolDisplay.FormatType(problem.Argument), problem.Parameter.Name, SymbolDisplay.Format(method.ConstructedFrom), problem.Reason);

    /// <summary>
    /// For the <c>unmanaged</c> constraint: a struct or enum that holds no references, also in its fields. A .NET
    /// struct is as Roslyn says; a generic one counts when its type arguments do.
    /// </summary>
    private static bool IsUnmanaged(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (type.IsNullable || !type.IsValueType)
        {
            return false;
        }
        if (type.TypeKind == TypeKind.Enum || Conversions.IsNumeric(type.SpecialType) || type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char)
        {
            return true;
        }
        return type switch
        {
            SourceNamedTypeSymbol source => !visited.Add(source) || Declarer.StoredMembers(source).All(m => IsUnmanaged(m.Type, visited)),
            MetadataNamedTypeSymbol metadata => metadata.RoslynSymbol.IsUnmanagedType,
            NamedTypeSymbol { OriginalDefinition: MetadataNamedTypeSymbol } constructed => constructed.TypeArguments.All(a => IsUnmanaged(a, visited)),
            _ => false,
        };
    }

    /// <summary>For the <c>new()</c> constraint: a struct, or a class that isn't abstract and has a public <c>init</c> without parameters.</summary>
    private static bool CanCreateWithoutArguments(TypeSymbol type) =>
        type.IsValueType
        || (type is NamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false } named
            && named.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>().Any(c => !c.IsStatic && c.Parameters.Length == 0 && c.Accessibility == Accessibility.Public));

    // Function names as values ------------------------------------------------------------------------------------

    /// <summary>
    /// The function of a group a function type with these parameter types can refer to, as C# chooses it: its
    /// parameters take the function type's (unchanged or as a base type), and its return value comes out as
    /// <paramref name="returnType"/> (unchanged or as a base type; not checked when null, which is how a call's
    /// inference asks what the function returns). A generic function gets its type arguments from the parameter
    /// types (C#'s inference for a method group converted to a function type).
    /// </summary>
    private MethodSymbol? FunctionValueTarget(BoundMethodGroup group, ImmutableArray<TypeSymbol> parameterTypes, TypeSymbol? returnType)
    {
        var candidates = new List<MethodSymbol>();
        foreach (var method in group.Methods)
        {
            if (method.Parameters.Length != parameterTypes.Length || method.Parameters.Any(p => p.RefKind != RefKind.None))
            {
                continue;
            }
            var candidate = method;
            if (method.NeedsTypeArguments)
            {
                // Lower bounds from the function type's parameter types; every type parameter needs one.
                var inferrer = new TypeInferrer(method.TypeParameters);
                for (var i = 0; i < parameterTypes.Length; i++)
                {
                    inferrer.LowerBound(parameterTypes[i], method.Parameters[i].Type);
                }
                if (Enumerable.Range(0, inferrer.Count).Any(i => !inferrer.HasBounds(i) || !inferrer.Fix(i)))
                {
                    continue;
                }
                candidate = method.Construct(inferrer.Result);
            }
            if (candidate.IsGeneric && ConstraintProblem(candidate) is not null)
            {
                continue;
            }
            if (!candidate.Parameters.Zip(parameterTypes).All(pair => ReferenceOrIdentity(pair.Second, pair.First.Type)))
            {
                continue;
            }
            if (returnType is not null && !(candidate.ReturnsVoid ? returnType.IsVoid : !returnType.IsVoid && ReferenceOrIdentity(candidate.ReturnType, returnType)))
            {
                continue;
            }
            candidates.Add(candidate);
        }
        // The one whose parameters are closest to the function type's, as for a call with arguments of those types;
        // with the same parameters, one that isn't generic.
        return candidates.FirstOrDefault(c => candidates.All(other => ReferenceEquals(c, other) || Closer(c, other) > 0));

        int Closer(MethodSymbol c, MethodSymbol other)
        {
            var comparisons = parameterTypes.Select((t, i) => BetterConversion(t, c.Parameters[i].Type, other.Parameters[i].Type)).ToList();
            if (comparisons.Any(b => b < 0))
            {
                return comparisons.Any(b => b > 0) ? 0 : -1;
            }
            if (comparisons.Any(b => b > 0))
            {
                return 1;
            }
            return c.IsGeneric == other.IsGeneric ? 0 : c.IsGeneric ? -1 : 1;
        }

        static bool ReferenceOrIdentity(TypeSymbol from, TypeSymbol to) =>
            Conversions.ClassifyImplicit(from, to) is ConversionKind.Identity or ConversionKind.ImplicitReference
            || (from.IsReferenceType && Conversions.ClassifyImplicit(from, to) is ConversionKind.ImplicitNullable);
    }
}
