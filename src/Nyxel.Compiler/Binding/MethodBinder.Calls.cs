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
    /// lambda or a function name (<see cref="IsFunction"/>): the parameter's function type gives it its meaning. The
    /// value before the dot of an extension call is the first argument (<see cref="IsReceiver"/>, ADR-0051).
    /// </summary>
    private sealed record PendingArgument(ExpressionSyntax Expression, NameEqualsSyntax? NameEquals, string? Name, BoundExpression Value, bool IsLiteral, bool IsReceiver = false)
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
                arguments.Add(new PendingArgument(argument.Expression, argument.NameEquals, null, NotSupported(refKind, $"'{refKind.Text}' arguments"), false));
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
            arguments.Add(new PendingArgument(argument.Expression, argument.NameEquals, name, value, isLiteral));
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
            Report(DiagnosticDescriptors.NamedArgumentToFunctionValue, named.NameEquals!, SymbolDisplay.FormatType(function.Type.NonNullable), named.Name!);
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

    /// <summary>
    /// A call of a function by name. On a value, the type's own functions come first; when none of them applies, the
    /// extensions are tried, as in C# (ADR-0051), and when none of those does either, what is wrong is said about the
    /// type's own.
    /// </summary>
    private BoundExpression BindCall(InvocationExpressionSyntax syntax, BoundMethodGroup group, ImmutableArray<PendingArgument> arguments)
    {
        if (arguments.Any(a => a.HasErrors))
        {
            return Bad(syntax);
        }
        if (group.Methods.IsEmpty)
        {
            return BindExtensionCall(syntax, group, arguments, reportIfNone: true) ?? Bad(syntax);
        }
        var resolved = Resolve(syntax, group.Name, group.Methods.CastArray<Symbol>(), arguments, quiet: group.MayBeExtension, out var noneApplies);
        if (resolved is null && noneApplies && group.MayBeExtension)
        {
            if (BindExtensionCall(syntax, group, arguments, reportIfNone: false) is { } extension)
            {
                return extension;
            }
            Resolve(syntax, group.Name, group.Methods.CastArray<Symbol>(), arguments);
            return Bad(syntax);
        }
        if (resolved is not { Member: MethodSymbol method } result)
        {
            return Bad(syntax);
        }
        var name = (syntax.Expression as MemberAccessExpressionSyntax)?.Name ?? (SyntaxNode)syntax.Expression;
        if (!CheckAccessible(method, name) || (!method.IsStatic
            && (!CheckProtectedReceiver(method, group.Receiver, name) || !CheckNotAbstractThroughSuper(method, group.Receiver, name))))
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
        var call = OnDeclaredType(instance, method) is var (variable, declared)
            ? new BoundCall(syntax, variable, declared, ForParameters(result.Arguments, declared.Parameters), method.ReturnType)
            : new BoundCall(syntax, instance, method, result.Arguments);
        return CheckVarSelfCall(call) ? call : Bad(syntax, call);
    }

    private BoundExpression BindObjectCreation(ObjectCreationExpressionSyntax syntax)
    {
        if (syntax.WithClause is { } with)
        {
            return NotSupported(with.WithKeyword, "'with'");
        }
        var (type, @case, namedInit) = BindCreated(syntax.Type);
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
                return NotSupported(function.Expression, "A function for the elements of an array");
            }
            var lengths = arguments.Select(a => Convert(a.IsLiteral ? BindLiteralOnly(a.Expression, _context.Int) : a.Value, _context.Int)).ToImmutableArray();
            return new BoundArrayCreation(syntax, array, lengths);
        }

        if (type is TypeParameterSymbol typeParameter)
        {
            // Only with the constraint new(), and without arguments (ADR-0012, ADR-0053): T may be a Nyxel struct whose
            // init can't be skipped, so 'struct' alone isn't enough.
            var problem = arguments.Length > 0 ? $"a type parameter is created without arguments, 'new {typeParameter.Name}()'"
                : !typeParameter.HasConstructorConstraint ? $"add the constraint 'new()' to '{typeParameter.Name}' (ADR-0053)"
                : null;
            if (problem is not null)
            {
                Report(DiagnosticDescriptors.CannotCreate, syntax.Type, typeParameter.Name, problem);
                return Bad(syntax);
            }
            return new BoundTypeParameterCreation(syntax, typeParameter);
        }
        if (type is not NamedTypeSymbol named)
        {
            Report(DiagnosticDescriptors.CannotCreate, syntax.Type, SymbolDisplay.FormatType(type), "it isn't a class or struct");
            return Bad(syntax);
        }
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
        var constructors = namedInit is not null
            ? [namedInit]
            : named.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>().Where(c => !c.IsStatic).ToImmutableArray();
        // new S() of a C# struct is all zeros. A Nyxel struct that declares an init can only be made through it
        // (ADR-0013): zeros would skip it, as for arrays (ADR-0023).
        if (named.IsValueType && !Constraints.IsNyxelType(named) && arguments.Length == 0 && !constructors.Any(c => c.Parameters.Length == 0))
        {
            return new BoundObjectCreation(syntax, named, null, []);
        }
        if (constructors.IsEmpty && NamedInitsOf(named).FirstOrDefault() is { } first)
        {
            // Only named inits: there is no 'new Point(...)' (ADR-0008).
            Report(DiagnosticDescriptors.NoSuchInit, syntax.Type, SymbolDisplay.FormatType(named), "init without a name",
                $"; its inits have names, as in 'new {SymbolDisplay.FormatType(named)}.{first.Name}(...)'");
            return Bad(syntax);
        }
        var label = namedInit is null ? $"init {SymbolDisplay.FormatType(named)}" : $"init {SymbolDisplay.FormatType(named)}.{namedInit.Name}";
        var resolved = Resolve(syntax, label, constructors.CastArray<Symbol>(), arguments);
        if (resolved is not { Member: MethodSymbol constructor } result || !CheckCreatable(constructor, syntax.Type))
        {
            return Bad(syntax);
        }
        return new BoundObjectCreation(syntax, named, constructor, result.Arguments);
    }

    /// <summary>
    /// Whether <c>new</c> can use an init here. A private one is for its own type, and so is a protected one: derived
    /// types build their base part with <c>init super(...)</c>, and C# doesn't let them create a whole value with a
    /// protected constructor (CS0122).
    /// </summary>
    private bool CheckCreatable(MethodSymbol constructor, SyntaxNode location)
    {
        if (constructor.Accessibility != Accessibility.Protected || ReferenceEquals(constructor.ContainingType.OriginalDefinition, _containingType))
        {
            return CheckAccessible(constructor, location);
        }
        Report(DiagnosticDescriptors.Inaccessible, location, SymbolDisplay.Format(constructor), "protected");
        return false;
    }

    /// <summary>The named inits of a type (ADR-0008), in the order they are declared.</summary>
    private static IEnumerable<MethodSymbol> NamedInitsOf(NamedTypeSymbol type) =>
        type.GetMembers().OfType<MethodSymbol>().Where(m => m.IsNamedInit);

    /// <summary>
    /// What <c>new</c> creates: a type, the case of a <c>struct enum</c> or <c>class enum</c> in
    /// <c>new Damage.Burn(...)</c> (ADR-0024), or a type through its named init in <c>new Point.FromPolar(...)</c>
    /// (ADR-0008). A case without data, of any enum, is reported: it is a value already.
    /// </summary>
    private (TypeSymbol Type, SourceEnumCaseSymbol? Case, MethodSymbol? NamedInit) BindCreated(TypeSyntax syntax)
    {
        if (syntax is not QualifiedNameSyntax { Right: IdentifierNameSyntax { Identifier.IsMissing: false } name } qualified)
        {
            return (_scope.BindType(syntax), null, null);
        }
        var left = _scope.BindNamespaceOrType(qualified.Left);
        var text = name.Identifier.Text;
        if (left is NamedTypeSymbol enumType && (enumType.TypeKind == TypeKind.Enum || enumType is SourceNamedTypeSymbol { IsDataEnum: true })
            && enumType.GetMembers(text).OfType<FieldSymbol>().FirstOrDefault(f => ReferenceEquals(f.Type, enumType)) is { } field)
        {
            if (field is SourceEnumCaseSymbol { HasData: true } dataCase)
            {
                return (enumType, dataCase, null);
            }
            Report(DiagnosticDescriptors.CaseWithoutDataIsValue, syntax, $"{qualified.Left}.{text}");
            return (ErrorTypeSymbol.Instance, null, null);
        }
        if (left is NamedTypeSymbol type && !type.GetMembers(text).Any(m => m is NamedTypeSymbol))
        {
            if (NamedInit(type, text, inherited: false) is { } namedInit)
            {
                return (type, null, namedInit);
            }
            // Not a nested type either: say what 'new Type.Name(...)' would have created.
            var shown = SymbolDisplay.FormatType(type);
            var hint = NamedInit(type, text, inherited: true) is { } baseInit
                ? $"; named inits aren't inherited (ADR-0027): give '{shown}' an 'init {text}(...)' that starts with 'init super.{text}(...)' to create one with '{SymbolDisplay.FormatType(baseInit.ContainingType)}.{text}'"
                : LookupMembers(type, text).Any(m => m is MethodSymbol { IsStatic: true })
                    ? $"; '{shown}.{text}' is a function: call it without 'new'"
                    : "";
            Report(DiagnosticDescriptors.NoSuchInit, name, shown, $"init named '{text}'", hint);
            return (ErrorTypeSymbol.Instance, null, null);
        }
        return (_scope.BindMember(left, qualified), null, null);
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
        || (element.TypeKind == TypeKind.Struct && !Constraints.IsNyxelType(element))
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
                Report(DiagnosticDescriptors.CannotConvert, function.Expression, "func", "int");
                return Bad(syntax, receiver);
            }
            // As in C#, an index can be any of int, uint, long, ulong; the smaller types become int.
            var indices = arguments.Select(a =>
                a.IsLiteral ? BindLiteralOnly(a.Expression, _context.Int)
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
        return OnDeclaredType(receiver, indexer) is var (variable, declared)
            ? new BoundIndexerAccess(syntax, variable, declared, ForParameters(result.Arguments, declared.Parameters))
            : new BoundIndexerAccess(syntax, receiver, indexer, result.Arguments);
    }

    // Overload resolution ----------------------------------------------------------------------------------------
    //
    // C#'s rules (the "overload resolution" section of the C# specification): arguments matched by position and by
    // name, optional parameters, implicit conversions, and the better function member by better conversion from each
    // argument. Before them, number literals get a step of their own (ADR-0037). A lambda fits a function type when its
    // body binds with the parameter types (a trial, see BinderContext.Trial), and the better function type is the one
    // whose return type its inferred one matches best. A generic function takes part with the type arguments written
    // on the call or inferred from the arguments (MethodBinder.Inference.cs), when they satisfy its constraints.
    // 'params' in expanded form beyond zero arguments comes later. Tests compare the choice with Roslyn's
    // (OverloadResolutionTests, LambdaTests, GenericTests).

    private sealed record Resolution(Symbol Member, ImmutableArray<BoundArgument> Arguments);

    /// <summary>A member that applies to the arguments; a generic method with its type arguments in place.</summary>
    private sealed class Candidate(Symbol member, ImmutableArray<ParameterSymbol> parameters, int[] parameterOf, bool usesDefaults)
    {
        public Symbol Member => member;

        public ImmutableArray<ParameterSymbol> Parameters => parameters;

        /// <summary>For each argument, the index of its parameter.</summary>
        public int[] ParameterOf => parameterOf;

        public bool UsesDefaults => usesDefaults;

        public bool IsGenericMethod => member is MethodSymbol { IsGeneric: true };

        public TypeSymbol ParameterType(int argument) => parameters[parameterOf[argument]].Type;

        /// <summary>
        /// The parameter type as declared, before type arguments are put in: <c>T</c> for <c>Repeat&lt;T&gt;</c>'s
        /// <c>element</c>, and for a member of <c>List&lt;int&gt;</c> the one of <c>List&lt;T&gt;</c>.
        /// </summary>
        public TypeSymbol DeclaredParameterType(int argument) => member switch
        {
            MethodSymbol method => method.OriginalDefinition.Parameters[parameterOf[argument]].Type,
            PropertySymbol property => property.OriginalDefinition.Parameters[parameterOf[argument]].Type,
            _ => ParameterType(argument),
        };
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

    private Resolution? Resolve(SyntaxNode syntax, string name, ImmutableArray<Symbol> members, ImmutableArray<PendingArgument> arguments) =>
        Resolve(syntax, name, members, arguments, quiet: false, out _);

    /// <summary>
    /// Overload resolution. With <paramref name="quiet"/>, nothing is reported when no member applies, which
    /// <paramref name="noneApplies"/> then says: the caller looks further, for extensions (ADR-0051). Two that apply
    /// equally well are reported either way.
    /// </summary>
    private Resolution? Resolve(SyntaxNode syntax, string name, ImmutableArray<Symbol> members, ImmutableArray<PendingArgument> arguments, bool quiet, out bool noneApplies)
    {
        // What trials of the lambdas find holds for this resolution: the code around them stays the same.
        var (fits, returns) = (_lambdaFits, _lambdaReturns);
        (_lambdaFits, _lambdaReturns) = ([], []);
        try
        {
            return ResolveCore(syntax, name, members, arguments, quiet, out noneApplies);
        }
        finally
        {
            (_lambdaFits, _lambdaReturns) = (fits, returns);
        }
    }

    private Resolution? ResolveCore(SyntaxNode syntax, string name, ImmutableArray<Symbol> members, ImmutableArray<PendingArgument> arguments, bool quiet, out bool noneApplies)
    {
        noneApplies = false;
        // A literal follows the arguments that have a type (ADR-0037): first the overload that takes them as they are,
        // so Math.Max(speed, 0.5) with a float speed picks Max(float, float). Without exactly one, the literals keep
        // their natural types and C#'s rules choose, so Math.Max(1, 2.5) picks what C# picks. Only when nothing
        // applies may a decimal literal become a float or decimal parameter, as in MathF.Max(count, 0.5).
        var candidates = members.ToList();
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
                noneApplies = true;
                if (!quiet)
                {
                    ReportNotApplicable(syntax, name, members, arguments);
                }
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
        if (best.Member is MethodSymbol { IsGeneric: true } generic && !CheckNullableTypeArguments(generic, syntax))
        {
            return null;
        }

        var bound = ImmutableArray.CreateBuilder<BoundArgument>();
        for (var i = 0; i < arguments.Length; i++)
        {
            var parameter = best.Parameters[best.ParameterOf[i]];
            var expression = arguments[i].Expression;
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
            if (TryCandidate(member, arguments, rule) is { } candidate)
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

    /// <summary>
    /// The member as a candidate that applies to the arguments under <paramref name="rule"/>, or null. A generic
    /// method gets its type arguments inferred first; it applies only when they satisfy its constraints, as in C#.
    /// </summary>
    private Candidate? TryCandidate(Symbol member, ImmutableArray<PendingArgument> arguments, ArgumentRule rule)
    {
        var parameters = ParametersOf(member);
        if (MapArguments(parameters, arguments) is not var (parameterOf, usesDefaults))
        {
            return null;
        }
        if (member is MethodSymbol { NeedsTypeArguments: true } generic)
        {
            if (InferTypeArguments(generic, parameterOf, arguments, literalsFollow: rule == ArgumentRule.LiteralsFollow) is not { } typeArguments)
            {
                return null;
            }
            member = generic.Construct(typeArguments);
            parameters = ParametersOf(member);
        }
        if (member is MethodSymbol { IsGeneric: true } constructed && ConstraintProblem(constructed) is not null)
        {
            return null;
        }
        for (var i = 0; i < arguments.Length; i++)
        {
            var parameter = parameters[parameterOf[i]];
            // Only the value before the dot of an extension may go by 'ref' or 'in' (C#'s 'this ref', ADR-0051).
            if ((parameter.RefKind != RefKind.None && !arguments[i].IsReceiver) || ArgumentConversion(arguments[i], parameter, rule) is null)
            {
                return null;
            }
        }
        return new Candidate(member, parameters, parameterOf, usesDefaults);
    }

    /// <summary>
    /// Each argument's parameter, by position or by name: null when an argument has none or shares one, or a parameter
    /// without an argument isn't optional. An unused 'params' parameter gets an empty array, as in C#.
    /// </summary>
    private static (int[] ParameterOf, bool UsesDefaults)? MapArguments(ImmutableArray<ParameterSymbol> parameters, ImmutableArray<PendingArgument> arguments)
    {
        var parameterOf = new int[arguments.Length];
        var used = new bool[parameters.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            var index = arguments[i].Name is { } name ? IndexOfParameter(parameters, name) : i;
            if (index < 0 || index >= parameters.Length || used[index])
            {
                return null;
            }
            used[index] = true;
            parameterOf[i] = index;
        }
        for (var p = 0; p < parameters.Length; p++)
        {
            if (!used[p] && !parameters[p].HasDefaultValue && !parameters[p].IsParams)
            {
                return null;
            }
        }
        return (parameterOf, used.Any(u => !u));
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

    private ConversionKind? ArgumentConversion(PendingArgument argument, ParameterSymbol parameter, ArgumentRule rule) =>
        argument.IsReceiver ? ReceiverConversion(argument.Value.Type, parameter.Type, parameter.RefKind) : ArgumentConversion(argument, parameter.Type, rule);

    /// <summary>
    /// How an argument converts to a parameter type under <paramref name="rule"/>. With C#'s rules a whole-number
    /// literal converts to any integer type that holds it, as a C# constant does, and with
    /// <see cref="ArgumentRule.DecimalLiterals"/> a decimal literal converts to <c>float</c> and <c>decimal</c> too.
    /// </summary>
    private ConversionKind? ArgumentConversion(PendingArgument argument, TypeSymbol parameterType, ArgumentRule rule)
    {
        if (argument.IsReceiver)
        {
            return ReceiverConversion(argument.Value.Type, parameterType, RefKind.None);
        }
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
                // The arguments with a type go in without a numeric conversion: as they are, seen as a base type or
                // interface, or boxed (ADR-0037, ADR-0051). null has no type and goes into any T?.
                var typed = Conversions.ClassifyImplicit(argument.Value.Type, parameterType);
                return Conversions.KeepsValue(typed, parameterType) || argument.Value.Type is NullTypeSymbol ? typed : null;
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
        if (pBetter)
        {
            return 0;
        }
        // The same parameter types for the arguments (a generic one's with its type arguments in place): one that
        // isn't generic is better than one that is, then the one whose declared parameter types are more specific.
        if (Enumerable.Range(0, arguments.Length).All(i => Conversions.IsSameRuntimeType(p.ParameterType(i), q.ParameterType(i))))
        {
            if (p.IsGenericMethod != q.IsGenericMethod)
            {
                return p.IsGenericMethod ? -1 : 1;
            }
            var specific = Enumerable.Range(0, arguments.Length).Select(i => MoreSpecific(p.DeclaredParameterType(i), q.DeclaredParameterType(i))).ToList();
            if (specific.Any(s => s > 0) != specific.Any(s => s < 0))
            {
                return specific.Any(s => s > 0) ? 1 : -1;
            }
        }
        if (p.UsesDefaults != q.UsesDefaults)
        {
            // Without a difference in the arguments, the one that needs no default values is better.
            return q.UsesDefaults ? 1 : -1;
        }
        return 0;
    }

    /// <summary>
    /// C#'s "more specific" between two declared parameter types: a type parameter is less specific than any other
    /// type; arrays compare their elements, and two types made from the same generic type their type arguments.
    /// </summary>
    private static int MoreSpecific(TypeSymbol first, TypeSymbol second)
    {
        var (firstOpen, secondOpen) = (first is TypeParameterSymbol, second is TypeParameterSymbol);
        if (firstOpen || secondOpen)
        {
            return firstOpen == secondOpen ? 0 : firstOpen ? -1 : 1;
        }
        switch (first, second)
        {
            case (ArrayTypeSymbol a, ArrayTypeSymbol b) when a.Rank == b.Rank:
                return MoreSpecific(a.ElementType, b.ElementType);
            case (NullableTypeSymbol a, NullableTypeSymbol b):
                return MoreSpecific(a.UnderlyingType, b.UnderlyingType);
            case (NamedTypeSymbol a, NamedTypeSymbol b) when a.AllTypeArguments.Length > 0 && ReferenceEquals(a.OriginalDefinition, b.OriginalDefinition):
                var each = a.AllTypeArguments.Zip(b.AllTypeArguments, MoreSpecific).ToList();
                return each.Any(s => s > 0) == each.Any(s => s < 0) ? 0 : each.Any(s => s > 0) ? 1 : -1;
            default:
                return 0;
        }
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

    private void ReportNotApplicable(SyntaxNode syntax, string name, ImmutableArray<Symbol> members, ImmutableArray<PendingArgument> arguments)
    {
        // With a single candidate, or a single one the arguments can be meant for, say which argument is wrong.
        var meant = members.Where(m => CouldBeMeant(m, arguments)).ToList();
        if (members.Length == 1 || meant.Count == 1)
        {
            var member = members.Length == 1 ? members[0] : meant[0];
            var parameters = ParametersOf(member);
            if (arguments.FirstOrDefault(a => a.Name is { } n && parameters.All(p => p.Name != n)) is { } unknown)
            {
                Report(DiagnosticDescriptors.NoSuchParameter, unknown.NameEquals!.Name, SymbolDisplay.Format(member), unknown.Name!);
                return;
            }
            if (member is MethodSymbol { NeedsTypeArguments: true } generic && MapArguments(parameters, arguments) is var (parameterOf, _))
            {
                // The type arguments as C# infers them, so that the arguments are checked against the parameters with them.
                if (InferTypeArguments(generic, parameterOf, arguments, literalsFollow: false) is not { } typeArguments)
                {
                    ReportNotInferred(syntax, generic, parameterOf, arguments);
                    return;
                }
                member = generic.Construct(typeArguments);
                parameters = ParametersOf(member);
            }
            if (member is MethodSymbol { IsGeneric: true } constructed && ConstraintProblem(constructed) is { } problem)
            {
                ReportConstraintProblem(constructed, syntax, problem);
                return;
            }
            if (member is not MethodSymbol { NeedsTypeArguments: true } && arguments.Length <= parameters.Length && arguments.All(a => a.Name is null))
            {
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (ArgumentConversion(arguments[i], parameters[i], ArgumentRule.DecimalLiterals) is not null)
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
                            BindFunctionValue(group, parameters[i].Type, arguments[i].Expression);
                            break;
                        default:
                            Report(DiagnosticDescriptors.CannotConvert, arguments[i].Expression,
                                SymbolDisplay.FormatType(arguments[i].Value.Type), SymbolDisplay.FormatType(parameters[i].Type));
                            break;
                    }
                    return;
                }
            }
        }
        // Generic functions the arguments are meant for, that all break the constraints (Enum.Parse<string>): say how.
        else if (meant.Count > 1 && meant.All(m => m is MethodSymbol { IsGeneric: true }))
        {
            var problems = meant.Cast<MethodSymbol>().Select(m => (Method: m, Problem: ConstraintProblemOf(m, arguments))).ToList();
            if (problems.All(p => p.Problem is not null))
            {
                ReportConstraintProblem(problems[0].Method, syntax, problems[0].Problem!.Value);
                return;
            }
        }
        if (arguments.FirstOrDefault() is { IsReceiver: true } receiver)
        {
            Report(DiagnosticDescriptors.NoMatchingExtension, syntax, name, SymbolDisplay.FormatType(receiver.Value.Type), string.Join(", ", arguments.Skip(1).Select(Describe)));
            return;
        }
        Report(DiagnosticDescriptors.NoMatchingOverload, syntax, name, string.Join(", ", arguments.Select(Describe)));

        static string Describe(PendingArgument argument) => argument.Value switch
        {
            BoundUnboundLambda lambda => LambdaDisplay(lambda.Syntax),
            BoundMethodGroup group => group.Name,
            var value => SymbolDisplay.FormatType(value.Type),
        };
    }

    /// <summary>
    /// Whether the arguments can be meant for a member, for saying what is wrong when nothing applies: each argument
    /// has a parameter (by position or name), the parameters without one are optional, and a lambda has as many
    /// parameters as the function type of its parameter.
    /// </summary>
    private static bool CouldBeMeant(Symbol member, ImmutableArray<PendingArgument> arguments)
    {
        var parameters = ParametersOf(member);
        if (MapArguments(parameters, arguments) is not var (parameterOf, _))
        {
            return false;
        }
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i].Value is BoundUnboundLambda lambda
                && FunctionInvoke(parameters[parameterOf[i]].Type) is { } invoke
                && invoke.Parameters.Length != lambda.Syntax.ParameterList.Parameters.OfType<ParameterSyntax>().Count())
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The constraint a generic method's type arguments (written, or inferred as C# does) break; null when they keep them or can't be inferred.</summary>
    private (TypeParameterSymbol Parameter, TypeSymbol Argument, string Reason)? ConstraintProblemOf(MethodSymbol method, ImmutableArray<PendingArgument> arguments)
    {
        if (method.NeedsTypeArguments)
        {
            if (MapArguments(ParametersOf(method), arguments) is not var (parameterOf, _)
                || InferTypeArguments(method, parameterOf, arguments, literalsFollow: false) is not { } typeArguments)
            {
                return null;
            }
            method = method.Construct(typeArguments);
        }
        return ConstraintProblem(method);
    }

    /// <summary>
    /// The type arguments of a generic method can't be inferred. When a lambda's body has errors with the parameter
    /// types known by then, those are what is wrong: they are reported. Otherwise the type arguments are missing, and
    /// the call has to write them.
    /// </summary>
    private void ReportNotInferred(SyntaxNode syntax, MethodSymbol method, int[] parameterOf, ImmutableArray<PendingArgument> arguments)
    {
        var known = InferKnownTypes(method, parameterOf, arguments);
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i].Value is BoundUnboundLambda lambda && FunctionInvoke(known(method.Parameters[parameterOf[i]].Type)) is { } invoke
                && invoke.Parameters.Length == lambda.Syntax.ParameterList.Parameters.OfType<ParameterSyntax>().Count())
            {
                var types = invoke.Parameters.Select(p => p.Type).ToImmutableArray();
                if (!types.Any(ContainsTypeParameter) && _context.Trial(() => InferLambdaReturnType(lambda.Syntax, types)).HasErrors)
                {
                    // Bound for real, without a return type, to report what the trial found.
                    ReturnedTypes(lambda.Syntax, types);
                    return;
                }
            }
        }
        var written = syntax is InvocationExpressionSyntax invocation ? invocation.Expression.ToString() : method.Name;
        Report(DiagnosticDescriptors.TypeArgumentsNotInferred, syntax, SymbolDisplay.Format(method), written, string.Join(", ", method.TypeParameters.Select(p => p.Name)));

        static bool ContainsTypeParameter(TypeSymbol type) => type switch
        {
            TypeParameterSymbol => true,
            ArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
            NullableTypeSymbol nullable => ContainsTypeParameter(nullable.UnderlyingType),
            NamedTypeSymbol named => named.AllTypeArguments.Any(ContainsTypeParameter),
            _ => false,
        };
    }

    /// <summary>A lambda as a list of arguments shows it: <c>func(e)</c>, <c>func(x: int) -&gt; int</c>.</summary>
    private static string LambdaDisplay(LambdaExpressionSyntax lambda) =>
        $"func({string.Join(", ", lambda.ParameterList.Parameters.OfType<ParameterSyntax>().Select(p => p.Type is { } type ? $"{p.Identifier.Text}: {type}" : p.Identifier.Text))})"
        + (lambda.ReturnType is { } returnType ? $" -> {returnType.Type}" : "");
}
