using System.Collections.Immutable;
using System.Numerics;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

internal sealed partial class MethodBinder
{
    /// <summary>
    /// An argument before overload resolution. A number-only argument is bound with its natural type for now and
    /// again with the chosen parameter's type afterwards, since the parameter decides its type (ADR-0013). So is a
    /// lambda or a function name (<see cref="IsFunction"/>): the parameter's function type gives it its meaning.
    /// </summary>
    private sealed record PendingArgument(ArgumentSyntax Syntax, string? Name, BoundExpression Value, bool IsLiteral)
    {
        /// <summary>A lambda (<see cref="BoundUnboundLambda"/>) or a function name (<see cref="BoundMethodGroup"/>).</summary>
        public bool IsFunction => Value is BoundUnboundLambda or BoundMethodGroup;

        public bool HasErrors => !IsFunction && Value.HasErrors;
    }

    private ImmutableArray<PendingArgument> BindArguments(ArgumentListSyntax syntax)
    {
        var arguments = ImmutableArray.CreateBuilder<PendingArgument>();
        foreach (var argument in syntax.Arguments)
        {
            if (argument.RefKindKeyword is { } refKind)
            {
                arguments.Add(new PendingArgument(argument, null, NotSupported(refKind, $"'{refKind.Text}' arguments"), false));
                continue;
            }
            var name = argument.NameEquals?.Name.Identifier is { IsMissing: false } identifier ? identifier.Text : null;
            var isLiteral = IsLiteralOnly(argument.Expression);
            BoundExpression value;
            if (isLiteral)
            {
                value = BindLiteralOnly(argument.Expression, null);
            }
            else if (Unparenthesized(argument.Expression) is LambdaExpressionSyntax lambda)
            {
                value = new BoundUnboundLambda(lambda);
            }
            else
            {
                var bound = BindExpression(argument.Expression, null);
                value = bound is BoundMethodGroup ? bound : CheckValue(bound, argument.Expression, null);
            }
            arguments.Add(new PendingArgument(argument, name, value, isLiteral));
        }
        return arguments.ToImmutable();
    }

    private static ExpressionSyntax Unparenthesized(ExpressionSyntax syntax) =>
        syntax is ParenthesizedExpressionSyntax parenthesized ? Unparenthesized(parenthesized.Expression) : syntax;

    private BoundExpression BindInvocation(InvocationExpressionSyntax syntax)
    {
        var target = BindExpression(syntax.Expression, null);
        var arguments = BindArguments(syntax.ArgumentList);
        switch (target)
        {
            case BoundMethodGroup group:
                return BindCall(syntax, group, arguments);
            case BoundTypeExpression { Type.IsError: false } type:
                Report(DiagnosticDescriptors.CreateWithNew, syntax.Expression, SymbolDisplay.FormatType(type.Type));
                return Bad(syntax);
            case BoundNamespaceExpression:
                Report(DiagnosticDescriptors.NotCallable, syntax.Expression);
                return Bad(syntax);
            case { HasErrors: true }:
                return Bad(syntax, target);
            case { Type.NonNullable.TypeKind: TypeKind.Delegate }:
                return BindFunctionValueCall(syntax, CheckValue(target, syntax.Expression, null), arguments);
            default:
                Report(DiagnosticDescriptors.NotCallable, syntax.Expression);
                return Bad(syntax, target);
        }
    }

    /// <summary>
    /// <c>pred(x)</c>, <c>self.onHit(enemy)</c>: calling a value of a function type, through its <c>Invoke</c>. A
    /// <c>func(...)</c> has no parameter names, so its arguments go by position (ADR-0049); a delegate declared in C#
    /// has the names its author gave, and takes them as in C#.
    /// </summary>
    private BoundExpression BindFunctionValueCall(InvocationExpressionSyntax syntax, BoundExpression function, ImmutableArray<PendingArgument> arguments)
    {
        if (function.HasErrors || arguments.Any(a => a.HasErrors))
        {
            return Bad(syntax, function);
        }
        if (SymbolTable.IsFunctionType(function.Type.NonNullable) && arguments.FirstOrDefault(a => a.Name is not null) is { } named)
        {
            Report(DiagnosticDescriptors.NamedArgumentToFunctionValue, named.Syntax.NameEquals!, SymbolDisplay.FormatType(function.Type.NonNullable), named.Name!);
            return Bad(syntax, function);
        }
        if (function.Type.IsNullable)
        {
            ReportMaybeNull(function, syntax.Expression, suggestConditional: false);
            return Bad(syntax, function);
        }
        if (SymbolTable.DelegateInvoke(function.Type) is not { } invoke)
        {
            Report(DiagnosticDescriptors.NotCallable, syntax.Expression);
            return Bad(syntax, function);
        }
        var resolved = Resolve(syntax, syntax.Expression.ToString(), [invoke], arguments);
        return resolved is null ? Bad(syntax, function) : new BoundCall(syntax, function, invoke, resolved.Arguments);
    }

    private BoundExpression BindCall(InvocationExpressionSyntax syntax, BoundMethodGroup group, ImmutableArray<PendingArgument> arguments)
    {
        if (arguments.Any(a => a.HasErrors))
        {
            return Bad(syntax);
        }
        var resolved = Resolve(syntax, group.Name, group.Methods.CastArray<Symbol>(), arguments);
        if (resolved is not { Member: MethodSymbol method } result)
        {
            return Bad(syntax);
        }
        var name = (syntax.Expression as MemberAccessExpressionSyntax)?.Name ?? (SyntaxNode)syntax.Expression;
        if (!CheckAccessible(method, name))
        {
            return Bad(syntax);
        }
        switch (group.Receiver)
        {
            case BoundTypeExpression type when !method.IsStatic:
                Report(DiagnosticDescriptors.InstanceMemberOnType, name, group.Name, SymbolDisplay.FormatType(type.Type));
                return Bad(syntax);
            case BoundExpression receiver when receiver is not BoundTypeExpression && method.IsStatic:
                Report(DiagnosticDescriptors.StaticMemberOnValue, name, group.Name, SymbolDisplay.FormatType(method.ContainingType));
                return Bad(syntax);
        }
        var instance = method.IsStatic ? null : group.Receiver;
        var call = new BoundCall(syntax, instance, method, result.Arguments);
        return CheckVarSelfCall(call) ? call : Bad(syntax, call);
    }

    private BoundExpression BindObjectCreation(ObjectCreationExpressionSyntax syntax)
    {
        if (syntax.WithClause is { } with)
        {
            return NotSupported(with.WithKeyword, "'with'");
        }
        var (type, @case) = BindCreated(syntax.Type);
        var arguments = BindArguments(syntax.ArgumentList);
        if (type.IsError || arguments.Any(a => a.HasErrors))
        {
            return Bad(syntax);
        }
        if (@case is not null)
        {
            return BindEnumCaseCreation(syntax, @case, arguments);
        }

        if (type is ArrayTypeSymbol array)
        {
            if (arguments.Length != array.Rank)
            {
                Report(DiagnosticDescriptors.IndexCount, syntax.ArgumentList, SymbolDisplay.FormatType(array), array.Rank, arguments.Length);
                return Bad(syntax);
            }
            if (EnumLacksZero(array.ElementType))
            {
                Report(DiagnosticDescriptors.ArrayOfEnumWithoutZero, syntax.Type, SymbolDisplay.FormatType(array), SymbolDisplay.FormatType(array.ElementType));
                return Bad(syntax);
            }
            if (!ZeroIsValid(array.ElementType))
            {
                Report(DiagnosticDescriptors.ArrayElementsStartNull, syntax.Type, SymbolDisplay.FormatType(array), SymbolDisplay.FormatType(array.ElementType));
                return Bad(syntax);
            }
            if (arguments.FirstOrDefault(a => a.IsFunction) is { } function)
            {
                return NotSupported(function.Syntax, "A function for the elements of an array");
            }
            var lengths = arguments.Select(a => Convert(a.IsLiteral ? BindLiteralOnly(a.Syntax.Expression, _context.Int) : a.Value, _context.Int)).ToImmutableArray();
            return new BoundArrayCreation(syntax, array, lengths);
        }

        var named = (NamedTypeSymbol)type;
        var reason = named.IsStatic ? "it is a static class"
            : named.TypeKind == TypeKind.Interface ? "it is an interface"
            : named.TypeKind == TypeKind.Enum ? "it is an enum"
            : named is SourceNamedTypeSymbol { IsDataEnum: true } ? $"it is an enum; its values are its cases ('new {named.Name}.Case(...)' for one with data)"
            : named.TypeKind == TypeKind.Delegate ? "it is a function type"
            : named.IsAbstract ? "it is abstract"
            : null;
        if (reason is not null)
        {
            Report(DiagnosticDescriptors.CannotCreate, syntax.Type, SymbolDisplay.FormatType(named), reason);
            return Bad(syntax);
        }
        var constructors = named.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>().Where(c => !c.IsStatic).ToImmutableArray();
        // new S() of a C# struct is all zeros. A Nyxel struct that declares an init can only be made through it
        // (ADR-0013): zeros would skip it, as for arrays (ADR-0023).
        if (named.IsValueType && named is not SourceNamedTypeSymbol && arguments.Length == 0 && !constructors.Any(c => c.Parameters.Length == 0))
        {
            return new BoundObjectCreation(syntax, named, null, []);
        }
        var resolved = Resolve(syntax, $"init {SymbolDisplay.FormatType(named)}", constructors.CastArray<Symbol>(), arguments);
        if (resolved is not { Member: MethodSymbol constructor } result || !CheckAccessible(constructor, syntax.Type))
        {
            return Bad(syntax);
        }
        return new BoundObjectCreation(syntax, named, constructor, result.Arguments);
    }

    /// <summary>
    /// What <c>new</c> creates: a type, or the case of a <c>struct enum</c> or <c>class enum</c> in
    /// <c>new Damage.Burn(...)</c> (ADR-0024). A case without data, of any enum, is reported: it is a value already.
    /// </summary>
    private (TypeSymbol Type, SourceEnumCaseSymbol? Case) BindCreated(TypeSyntax syntax)
    {
        if (syntax is not QualifiedNameSyntax { Right: IdentifierNameSyntax { Identifier.IsMissing: false } name } qualified)
        {
            return (_scope.BindType(syntax), null);
        }
        var left = _scope.BindNamespaceOrType(qualified.Left);
        if (left is NamedTypeSymbol enumType && (enumType.TypeKind == TypeKind.Enum || enumType is SourceNamedTypeSymbol { IsDataEnum: true })
            && enumType.GetMembers(name.Identifier.Text).OfType<FieldSymbol>().FirstOrDefault(f => ReferenceEquals(f.Type, enumType)) is { } field)
        {
            if (field is SourceEnumCaseSymbol { HasData: true } dataCase)
            {
                return (enumType, dataCase);
            }
            Report(DiagnosticDescriptors.CaseWithoutDataIsValue, syntax, $"{qualified.Left}.{name.Identifier.Text}");
            return (ErrorTypeSymbol.Instance, null);
        }
        return (_scope.BindMember(left, qualified), null);
    }

    /// <summary><c>new Damage.Burn(12, 3)</c>, <c>new Damage.Burn(Amount = 12, Seconds = 3)</c>: the data as a call's arguments (ADR-0024).</summary>
    private BoundExpression BindEnumCaseCreation(ObjectCreationExpressionSyntax syntax, SourceEnumCaseSymbol @case, ImmutableArray<PendingArgument> arguments)
    {
        var resolved = Resolve(syntax, $"{@case.ContainingType.Name}.{@case.Name}", [@case], arguments);
        return resolved is null ? Bad(syntax) : new BoundEnumCase(syntax, @case, resolved.Arguments);
    }

    /// <summary>
    /// Whether an array of the type can start as .NET makes it, all zeros (ADR-0023): <c>T?</c>, numbers, <c>bool</c>,
    /// <c>char</c>, enums and the structs of C#. Not classes, interfaces or arrays (the elements would be null) and not
    /// Nyxel's own structs (zero would skip their <c>init</c>), except a <c>struct enum</c> whose first case has no
    /// data: all zeros is that case (ADR-0024).
    /// </summary>
    private static bool ZeroIsValid(TypeSymbol element) =>
        element.IsError || element.IsNullable || element.TypeKind == TypeKind.Enum
        || (element.TypeKind == TypeKind.Struct && element is not SourceNamedTypeSymbol)
        || (element is SourceNamedTypeSymbol { IsDataEnum: true, TypeKind: TypeKind.Struct } structEnum && structEnum.Cases.FirstOrDefault() is { HasData: false });

    private BoundExpression BindElementAccess(ElementAccessExpressionSyntax syntax)
    {
        var receiver = BindValue(syntax.Expression);
        if (receiver.Type.IsNullable)
        {
            ReportMaybeNull(receiver, syntax.Expression, suggestConditional: false);
            return Bad(syntax, receiver);
        }
        if (syntax.ArgumentList.Arguments.FirstOrDefault(a => a.Expression is RangeExpressionSyntax) is { } slice)
        {
            return NotSupported(slice, "A slice");
        }
        var arguments = BindArguments(syntax.ArgumentList);
        if (receiver.HasErrors || arguments.Any(a => a.HasErrors))
        {
            return Bad(syntax, receiver);
        }

        if (receiver.Type is ArrayTypeSymbol array)
        {
            if (arguments.Length != array.Rank)
            {
                Report(DiagnosticDescriptors.IndexCount, syntax.ArgumentList, SymbolDisplay.FormatType(array), array.Rank, arguments.Length);
                return Bad(syntax, receiver);
            }
            if (arguments.FirstOrDefault(a => a.IsFunction) is { } function)
            {
                Report(DiagnosticDescriptors.CannotConvert, function.Syntax.Expression, "func", "int");
                return Bad(syntax, receiver);
            }
            // As in C#, an index can be any of int, uint, long, ulong; the smaller types become int.
            var indices = arguments.Select(a =>
                a.IsLiteral ? BindLiteralOnly(a.Syntax.Expression, _context.Int)
                : a.Value.Type.SpecialType is SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 ? a.Value
                : Convert(a.Value, _context.Int)).ToImmutableArray();
            return new BoundArrayAccess(syntax, receiver, indices, array.ElementType);
        }

        var indexers = LookupMembers(receiver.Type, PropertySymbol.IndexerName).OfType<PropertySymbol>().ToImmutableArray();
        if (indexers.Length == 0)
        {
            Report(DiagnosticDescriptors.NotIndexable, syntax.Expression, SymbolDisplay.FormatType(receiver.Type));
            return Bad(syntax, receiver);
        }
        var resolved = Resolve(syntax, $"{SymbolDisplay.FormatType(receiver.Type)}[]", indexers.CastArray<Symbol>(), arguments);
        if (resolved is not { Member: PropertySymbol indexer } result || !CheckAccessible(indexer, syntax.ArgumentList))
        {
            return Bad(syntax, receiver);
        }
        return new BoundIndexerAccess(syntax, receiver, indexer, result.Arguments);
    }

    // Overload resolution ----------------------------------------------------------------------------------------
    //
    // C#'s rules (the "overload resolution" section of the C# specification), as far as the first slice of M2 needs
    // them: arguments matched by position and by name, optional parameters, implicit conversions, and the better
    // function member by better conversion from each argument. Before them, number literals get a step of their own
    // (ADR-0037). A lambda fits a function type when its body binds with the parameter types (a trial, see
    // BinderContext.Trial), and the better function type is the one whose return type its inferred one matches best.
    // Generic functions and 'params' in expanded form beyond zero arguments come later. Tests compare the choice with
    // Roslyn's (OverloadResolutionTests).

    private sealed record Resolution(Symbol Member, ImmutableArray<BoundArgument> Arguments);

    private sealed class Candidate(Symbol member, ImmutableArray<ParameterSymbol> parameters)
    {
        public Symbol Member => member;

        public ImmutableArray<ParameterSymbol> Parameters => parameters;

        /// <summary>For each argument, the index of its parameter.</summary>
        public int[] ParameterOf { get; set; } = [];

        public bool UsesDefaults { get; set; }

        public TypeSymbol ParameterType(int argument) => parameters[ParameterOf[argument]].Type;
    }

    /// <summary>Which conversions make a candidate applicable in each step of <see cref="Resolve"/> (ADR-0037).</summary>
    private enum ArgumentRule
    {
        /// <summary>Arguments with a type exactly as they are; a number literal in any numeric type that holds it.</summary>
        LiteralsFollow,

        /// <summary>C#'s: implicit conversions, with a literal in its natural type.</summary>
        CSharp,

        /// <summary>C#'s, and a decimal literal also converts to <c>float</c> and <c>decimal</c>.</summary>
        DecimalLiterals,
    }

    private Resolution? Resolve(SyntaxNode syntax, string name, ImmutableArray<Symbol> members, ImmutableArray<PendingArgument> arguments)
    {
        // What trials of the lambdas find holds for this resolution: the code around them stays the same.
        var (fits, returns) = (_lambdaFits, _lambdaReturns);
        (_lambdaFits, _lambdaReturns) = ([], []);
        try
        {
            return ResolveCore(syntax, name, members, arguments);
        }
        finally
        {
            (_lambdaFits, _lambdaReturns) = (fits, returns);
        }
    }

    private Resolution? ResolveCore(SyntaxNode syntax, string name, ImmutableArray<Symbol> members, ImmutableArray<PendingArgument> arguments)
    {
        // A literal follows the arguments that have a type (ADR-0037): first the overload that takes them as they are,
        // so Math.Max(speed, 0.5) with a float speed picks Max(float, float). Without exactly one, the literals keep
        // their natural types and C#'s rules choose, so Math.Max(1, 2.5) picks what C# picks. Only when nothing
        // applies may a decimal literal become a float or decimal parameter, as in MathF.Max(count, 0.5).
        var skippedGeneric = members.Any(m => m is MethodSymbol { IsGeneric: true });
        var candidates = members.Where(m => m is not MethodSymbol { IsGeneric: true }).ToList();
        Candidate? best = null;
        if (arguments.Any(a => a.IsLiteral))
        {
            best = Best(Applicable(candidates, arguments, ArgumentRule.LiteralsFollow), arguments, ArgumentRule.LiteralsFollow);
        }
        if (best is null)
        {
            var rule = ArgumentRule.CSharp;
            var applicable = Applicable(candidates, arguments, rule);
            if (applicable.Count == 0)
            {
                rule = ArgumentRule.DecimalLiterals;
                applicable = Applicable(candidates, arguments, rule);
            }

            if (applicable.Count == 0)
            {
                ReportNotApplicable(syntax, name, members, arguments, skippedGeneric);
                return null;
            }
            best = Best(applicable, arguments, rule);
            if (best is null)
            {
                // Name two that neither is better than, as Roslyn does, not merely the first two that apply.
                var undominated = applicable.Where(c => !applicable.Any(other => Better(other, c, arguments, rule) > 0)).ToList();
                var (first, second) = undominated.Count >= 2 ? (undominated[0], undominated[1]) : (applicable[0], applicable[1]);
                Report(DiagnosticDescriptors.AmbiguousCall, syntax, SymbolDisplay.Format(first.Member), SymbolDisplay.Format(second.Member));
                return null;
            }
        }

        var bound = ImmutableArray.CreateBuilder<BoundArgument>();
        for (var i = 0; i < arguments.Length; i++)
        {
            var parameter = best.Parameters[best.ParameterOf[i]];
            var expression = arguments[i].Syntax.Expression;
            var value = arguments[i] switch
            {
                { IsLiteral: true } => BindLiteralOnly(expression, parameter.Type),
                { Value: BoundUnboundLambda lambda } => BindLambda(lambda.Syntax, parameter.Type),
                { Value: BoundMethodGroup group } => BindFunctionValue(group, parameter.Type, expression),
                var argument => argument.Value,
            };
            bound.Add(new BoundArgument(parameter, Convert(value, parameter.Type, expression), arguments[i].Name));
        }
        return new Resolution(best.Member, bound.ToImmutable());
    }

    private List<Candidate> Applicable(List<Symbol> members, ImmutableArray<PendingArgument> arguments, ArgumentRule rule)
    {
        var applicable = new List<Candidate>();
        foreach (var member in members)
        {
            var candidate = new Candidate(member, ParametersOf(member));
            if (IsApplicable(candidate, arguments, rule))
            {
                applicable.Add(candidate);
            }
        }
        return applicable;
    }

    /// <summary>The candidate better than every other one, if there is one.</summary>
    private Candidate? Best(List<Candidate> applicable, ImmutableArray<PendingArgument> arguments, ArgumentRule rule) =>
        applicable.FirstOrDefault(c => applicable.All(other => ReferenceEquals(other, c) || Better(c, other, arguments, rule) > 0));

    private static ImmutableArray<ParameterSymbol> ParametersOf(Symbol member) => member switch
    {
        MethodSymbol method => method.Parameters,
        PropertySymbol property => property.Parameters,
        SourceEnumCaseSymbol @case => @case.Items,
        _ => [],
    };

    private bool IsApplicable(Candidate candidate, ImmutableArray<PendingArgument> arguments, ArgumentRule rule)
    {
        var parameters = candidate.Parameters;
        var parameterOf = new int[arguments.Length];
        var used = new bool[parameters.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            var index = arguments[i].Name is { } name ? IndexOfParameter(parameters, name) : i;
            if (index < 0 || index >= parameters.Length || used[index])
            {
                return false;
            }
            used[index] = true;
            parameterOf[i] = index;
            var parameter = parameters[index];
            if (parameter.RefKind != RefKind.None || ArgumentConversion(arguments[i], parameter.Type, rule) is null)
            {
                return false;
            }
        }
        // A parameter without an argument must be optional; an unused 'params' one gets an empty array, as in C#.
        for (var p = 0; p < parameters.Length; p++)
        {
            if (!used[p] && !parameters[p].HasDefaultValue && !parameters[p].IsParams)
            {
                return false;
            }
        }
        candidate.ParameterOf = parameterOf;
        candidate.UsesDefaults = used.Any(u => !u);
        return true;
    }

    private static int IndexOfParameter(ImmutableArray<ParameterSymbol> parameters, string name)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].Name == name)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// How an argument converts to a parameter type under <paramref name="rule"/>. With C#'s rules a whole-number
    /// literal converts to any integer type that holds it, as a C# constant does, and with
    /// <see cref="ArgumentRule.DecimalLiterals"/> a decimal literal converts to <c>float</c> and <c>decimal</c> too.
    /// </summary>
    private ConversionKind? ArgumentConversion(PendingArgument argument, TypeSymbol parameterType, ArgumentRule rule)
    {
        switch (argument.Value)
        {
            case BoundUnboundLambda lambda:
                return LambdaFits(lambda.Syntax, parameterType) ? ConversionKind.Identity : null;
            case BoundMethodGroup group:
                return parameterType.NonNullable is { TypeKind: TypeKind.Delegate } functionType && SymbolTable.DelegateInvoke(functionType) is { } invoke
                    && FunctionValueTarget(group, invoke) is not null
                    ? ConversionKind.Identity
                    : null;
        }
        if (rule == ArgumentRule.LiteralsFollow)
        {
            if (!argument.IsLiteral)
            {
                // The arguments with a type go in as they are; null has none and goes into any T?.
                return Conversions.IsSameRuntimeType(argument.Value.Type, parameterType) ? Conversions.ClassifyImplicit(argument.Value.Type, parameterType)
                    : argument.Value.Type is NullTypeSymbol ? Conversions.ClassifyImplicit(argument.Value.Type, parameterType)
                    : null;
            }
            // A literal goes into any numeric type that holds its value, or is boxed in its natural type.
            return IsLiteralTarget(parameterType.SpecialType)
                ? LiteralFits(argument.Value.ConstantValue, parameterType.SpecialType) ? ConversionKind.ImplicitNumeric : null
                : Conversions.ClassifyImplicit(argument.Value.Type, parameterType);
        }

        var decimalLiterals = rule == ArgumentRule.DecimalLiterals;
        if (Conversions.ClassifyImplicit(argument.Value.Type, parameterType) is { } conversion)
        {
            return conversion;
        }
        if (!argument.IsLiteral || !IsLiteralTarget(parameterType.SpecialType))
        {
            return null;
        }
        return argument.Value.ConstantValue switch
        {
            float or double => decimalLiterals && !Conversions.IsIntegral(parameterType.SpecialType) ? ConversionKind.ImplicitNumeric : null,
            { } integer when Conversions.IsIntegral(parameterType.SpecialType) =>
                FitsIntegral(new BigInteger(System.Convert.ToDecimal(integer, System.Globalization.CultureInfo.InvariantCulture)), parameterType.SpecialType)
                    ? ConversionKind.ImplicitNumeric
                    : null,
            _ => ConversionKind.ImplicitNumeric,
        };
    }

    /// <summary>Whether a literal whose value in its natural type is <paramref name="value"/> fits a numeric type.</summary>
    private static bool LiteralFits(object? value, SpecialType type) => value switch
    {
        double number => type switch
        {
            SpecialType.System_Single => !float.IsInfinity((float)number),
            SpecialType.System_Double => true,
            SpecialType.System_Decimal => Math.Abs(number) < (double)decimal.MaxValue,
            _ => false,
        },
        { } integer => !Conversions.IsIntegral(type)
            || FitsIntegral(new BigInteger(System.Convert.ToDecimal(integer, System.Globalization.CultureInfo.InvariantCulture)), type),
        null => false,
    };

    /// <summary>Positive when <paramref name="p"/> is the better function member, negative when <paramref name="q"/> is.</summary>
    private int Better(Candidate p, Candidate q, ImmutableArray<PendingArgument> arguments, ArgumentRule rule)
    {
        var pBetter = false;
        var qBetter = false;
        for (var i = 0; i < arguments.Length; i++)
        {
            var comparison = arguments[i] switch
            {
                { Value: BoundUnboundLambda lambda } => BetterLambdaConversion(lambda.Syntax, p.ParameterType(i), q.ParameterType(i)),
                { Value: BoundMethodGroup } => 0,
                { IsLiteral: true } when rule == ArgumentRule.LiteralsFollow => BetterLiteralConversion(arguments[i].Value.Type, p.ParameterType(i), q.ParameterType(i)),
                _ => BetterConversion(arguments[i].Value.Type, p.ParameterType(i), q.ParameterType(i)),
            };
            pBetter |= comparison > 0;
            qBetter |= comparison < 0;
        }
        if (pBetter != qBetter)
        {
            return pBetter ? 1 : -1;
        }
        if (!pBetter && p.UsesDefaults != q.UsesDefaults)
        {
            // Without a difference in the arguments, the one that needs no default values is better.
            return q.UsesDefaults ? 1 : -1;
        }
        return 0;
    }

    /// <summary>
    /// For a literal when it follows the other arguments (ADR-0037): every numeric type is as good as another, and a
    /// numeric type is better than boxing; between two boxings, C#'s rule for the literal's natural type.
    /// </summary>
    private static int BetterLiteralConversion(TypeSymbol natural, TypeSymbol first, TypeSymbol second)
    {
        var (firstNumeric, secondNumeric) = (IsLiteralTarget(first.SpecialType), IsLiteralTarget(second.SpecialType));
        if (firstNumeric || secondNumeric)
        {
            return firstNumeric == secondNumeric ? 0 : firstNumeric ? 1 : -1;
        }
        return BetterConversion(natural, first, second);
    }

    /// <summary>
    /// C#'s better conversion from a lambda to one of two function types (the C# specification, "better conversion
    /// from expression"): the one whose return type is the lambda's inferred return type exactly; then, with the same
    /// parameters, the one whose return type the inferred one converts to better, or the one that returns a value
    /// over one that returns nothing.
    /// </summary>
    private int BetterLambdaConversion(LambdaExpressionSyntax lambda, TypeSymbol first, TypeSymbol second)
    {
        if (Conversions.IsSameRuntimeType(first, second)
            || SymbolTable.DelegateInvoke(first.NonNullable) is not { } firstInvoke
            || SymbolTable.DelegateInvoke(second.NonNullable) is not { } secondInvoke)
        {
            return 0;
        }
        var firstReturn = InferredReturnType(lambda, firstInvoke);
        var secondReturn = InferredReturnType(lambda, secondInvoke);
        var firstExact = firstReturn is not null && Conversions.IsSameRuntimeType(firstReturn, firstInvoke.ReturnType);
        var secondExact = secondReturn is not null && Conversions.IsSameRuntimeType(secondReturn, secondInvoke.ReturnType);
        if (firstExact != secondExact)
        {
            return firstExact ? 1 : -1;
        }
        var sameParameters = firstInvoke.Parameters.Length == secondInvoke.Parameters.Length
            && firstInvoke.Parameters.Zip(secondInvoke.Parameters).All(pair => ReferenceEquals(pair.First.Type, pair.Second.Type));
        if (!sameParameters)
        {
            return 0;
        }
        if (firstInvoke.ReturnsVoid != secondInvoke.ReturnsVoid)
        {
            return firstInvoke.ReturnsVoid ? -1 : 1;
        }
        return firstReturn is null || firstInvoke.ReturnsVoid ? 0 : BetterConversion(firstReturn, firstInvoke.ReturnType, secondInvoke.ReturnType);
    }

    /// <summary>C#'s better conversion from an argument of type <paramref name="source"/> to one of two parameter types.</summary>
    private static int BetterConversion(TypeSymbol source, TypeSymbol first, TypeSymbol second)
    {
        // C# treats string and string? as one type here.
        if (Conversions.IsSameRuntimeType(first, second))
        {
            return 0;
        }
        if (Conversions.IsSameRuntimeType(source, first))
        {
            return 1;
        }
        if (Conversions.IsSameRuntimeType(source, second))
        {
            return -1;
        }
        var firstToSecond = Conversions.ClassifyImplicit(first, second) is not null;
        var secondToFirst = Conversions.ClassifyImplicit(second, first) is not null;
        if (firstToSecond != secondToFirst)
        {
            return firstToSecond ? 1 : -1;
        }
        if (SignedBetter(first.SpecialType, second.SpecialType))
        {
            return 1;
        }
        return SignedBetter(second.SpecialType, first.SpecialType) ? -1 : 0;

        // A signed integer type is better than an unsigned one at least as wide.
        static bool SignedBetter(SpecialType signed, SpecialType unsigned) => (signed, unsigned) switch
        {
            (SpecialType.System_SByte, SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64) => true,
            (SpecialType.System_Int16, SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64) => true,
            (SpecialType.System_Int32, SpecialType.System_UInt32 or SpecialType.System_UInt64) => true,
            (SpecialType.System_Int64, SpecialType.System_UInt64) => true,
            _ => false,
        };
    }

    private void ReportNotApplicable(SyntaxNode syntax, string name, ImmutableArray<Symbol> members, ImmutableArray<PendingArgument> arguments, bool skippedGeneric)
    {
        if (skippedGeneric && members.All(m => m is MethodSymbol { IsGeneric: true }))
        {
            Report(DiagnosticDescriptors.NotSupportedYet, syntax, "Calling a generic function");
            return;
        }
        // With a single candidate, say which argument is wrong.
        if (members.Length == 1)
        {
            var parameters = ParametersOf(members[0]);
            if (arguments.FirstOrDefault(a => a.Name is { } n && parameters.All(p => p.Name != n)) is { } unknown)
            {
                Report(DiagnosticDescriptors.NoSuchParameter, unknown.Syntax.NameEquals!.Name, SymbolDisplay.Format(members[0]), unknown.Name!);
                return;
            }
            if (arguments.Length <= parameters.Length && arguments.All(a => a.Name is null))
            {
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (ArgumentConversion(arguments[i], parameters[i].Type, ArgumentRule.DecimalLiterals) is not null)
                    {
                        continue;
                    }
                    switch (arguments[i].Value)
                    {
                        // Binding it for real against the parameter says what is wrong: the parameters, or its body.
                        case BoundUnboundLambda lambda:
                            BindLambda(lambda.Syntax, parameters[i].Type);
                            break;
                        case BoundMethodGroup group:
                            BindFunctionValue(group, parameters[i].Type, arguments[i].Syntax.Expression);
                            break;
                        default:
                            Report(DiagnosticDescriptors.CannotConvert, arguments[i].Syntax.Expression,
                                SymbolDisplay.FormatType(arguments[i].Value.Type), SymbolDisplay.FormatType(parameters[i].Type));
                            break;
                    }
                    return;
                }
            }
        }
        Report(DiagnosticDescriptors.NoMatchingOverload, syntax, name, string.Join(", ", arguments.Select(Describe)));

        static string Describe(PendingArgument argument) => argument.Value switch
        {
            BoundUnboundLambda lambda => LambdaDisplay(lambda.Syntax),
            BoundMethodGroup group => group.Name,
            var value => SymbolDisplay.FormatType(value.Type),
        };
    }

    /// <summary>A lambda as a list of arguments shows it: <c>func(e)</c>, <c>func(x: int) -&gt; int</c>.</summary>
    private static string LambdaDisplay(LambdaExpressionSyntax lambda) =>
        $"func({string.Join(", ", lambda.ParameterList.Parameters.OfType<ParameterSyntax>().Select(p => p.Type is { } type ? $"{p.Identifier.Text}: {type}" : p.Identifier.Text))})"
        + (lambda.ReturnType is { } returnType ? $" -> {returnType.Type}" : "");
}
