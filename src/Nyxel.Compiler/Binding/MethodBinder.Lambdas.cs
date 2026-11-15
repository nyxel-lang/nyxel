using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

// Lambdas and function values (ADR-0012, ADR-0017; docs/design/semantic-analysis.md, "lambda"). A lambda has no type
// of its own: the function type it is converted to gives its parameters and return type, as in C#. Without one, a
// lambda whose parameters all have types gets the func(...) type of what it is.

internal sealed partial class MethodBinder
{
    /// <summary>
    /// The function whose body is being bound: the function itself, or a lambda inside it. <c>return</c> leaves it.
    /// </summary>
    private sealed class FunctionFrame(MethodSymbol? method, TypeSymbol? returnType, NamedTypeSymbol? functionType)
    {
        /// <summary>Null for a field's initial value.</summary>
        public MethodSymbol? Method => method;

        /// <summary>Null while a lambda's return type is inferred from what it returns.</summary>
        public TypeSymbol? ReturnType => returnType;

        /// <summary>For a lambda, the function type it is converted to, when there is one.</summary>
        public NamedTypeSymbol? FunctionType => functionType;

        public bool IsLambda => method is LambdaSymbol;

        /// <summary>While inferring: the values of the <c>return</c>s, null for one without a value.</summary>
        public List<BoundExpression?> Returned { get; } = [];
    }

    private FunctionFrame _function;

    // The 'var' locals a lambda reads or writes (ADR-0042), by name: worked out once per body (see FindCapturedVars).
    private HashSet<string>? _capturedVars;

    // The syntax of the body being bound, where lambdas are looked for.
    private SyntaxNode? _bodySyntax;

    // Lambdas ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A lambda where <paramref name="expected"/> is wanted. A function type (or its <c>T?</c>) gives the lambda its
    /// parameter and return types; otherwise its parameters need written types, and it has the function type of
    /// what they are and what it returns.
    /// </summary>
    private BoundExpression BindLambda(LambdaExpressionSyntax syntax, TypeSymbol? expected)
    {
        if (syntax.AsyncKeyword is { } asyncKeyword)
        {
            return NotSupported(asyncKeyword, "An 'async' lambda");
        }
        if (LambdaParameterProblem(syntax) is { } problem)
        {
            return NotSupported(problem.Node, problem.What);
        }
        if (expected?.NonNullable is NamedTypeSymbol { TypeKind: TypeKind.Delegate } functionType && SymbolTable.DelegateInvoke(functionType) is { } invoke)
        {
            return BindLambdaAs(syntax, functionType, invoke);
        }
        if (syntax.ParameterList.Parameters.OfType<ParameterSyntax>().FirstOrDefault(p => p.Type is null) is { } untyped)
        {
            if (expected is { IsError: false })
            {
                Report(DiagnosticDescriptors.LambdaNotExpected, syntax.FuncKeyword, SymbolDisplay.FormatType(expected));
            }
            else if (expected is null)
            {
                Report(DiagnosticDescriptors.LambdaNeedsParameterTypes, untyped.Identifier, untyped.Identifier.Text);
            }
            return Bad(syntax);
        }
        return BindLambdaWithOwnType(syntax);
    }

    /// <summary>What the binder can't do with a lambda's parameters yet: <c>ref</c> and default values.</summary>
    private static (SyntaxNode Node, string What)? LambdaParameterProblem(LambdaExpressionSyntax syntax)
    {
        foreach (var parameter in syntax.ParameterList.Parameters.OfType<ParameterSyntax>())
        {
            if (parameter.RefKindKeyword is { } refKind)
            {
                return (refKind, $"'{refKind.Text}' parameters of a lambda");
            }
            if (parameter.Default is { } defaultValue)
            {
                return (defaultValue, "A default value for a lambda's parameter");
            }
        }
        return null;
    }

    private static string Parameters(int count) => count == 1 ? "1 parameter" : $"{count} parameters";

    /// <summary>A lambda converted to a function type: its parameters and return type must be the function type's.</summary>
    private BoundExpression BindLambdaAs(LambdaExpressionSyntax syntax, NamedTypeSymbol functionType, MethodSymbol invoke)
    {
        if (invoke.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            return NotSupported(syntax.FuncKeyword, $"A lambda for '{SymbolDisplay.FormatType(functionType)}', which has 'ref' or 'out' parameters,");
        }
        var parameters = syntax.ParameterList.Parameters.OfType<ParameterSyntax>().ToImmutableArray();
        if (parameters.Length != invoke.Parameters.Length)
        {
            Report(DiagnosticDescriptors.LambdaParameterCount, syntax.ParameterList, SymbolDisplay.FormatType(functionType), Parameters(invoke.Parameters.Length), parameters.Length);
            return Bad(syntax);
        }
        var types = ImmutableArray.CreateBuilder<TypeSymbol>();
        var hasErrors = false;
        for (var i = 0; i < parameters.Length; i++)
        {
            var wanted = invoke.Parameters[i].Type;
            if (parameters[i].Type is not { } written)
            {
                types.Add(wanted);
                continue;
            }
            var type = _scope.BindType(written);
            if (!type.IsError && !Conversions.IsSameRuntimeType(type, wanted))
            {
                Report(DiagnosticDescriptors.LambdaParameterType, written, parameters[i].Identifier.Text, SymbolDisplay.FormatType(wanted), SymbolDisplay.FormatType(functionType));
                hasErrors = true;
            }
            types.Add(type);
        }
        if (syntax.ReturnType is { } returnClause)
        {
            var written = _scope.BindType(returnClause.Type);
            if (!written.IsError && !Conversions.IsSameRuntimeType(written, invoke.ReturnType))
            {
                var wanted = invoke.ReturnsVoid ? "nothing" : $"'{SymbolDisplay.FormatType(invoke.ReturnType)}'";
                Report(DiagnosticDescriptors.LambdaReturnType, returnClause.Type, SymbolDisplay.FormatType(written), SymbolDisplay.FormatType(functionType), wanted);
                hasErrors = true;
            }
        }
        if (hasErrors)
        {
            return Bad(syntax);
        }
        var (lambda, body) = BindLambdaBody(syntax, types.ToImmutable(), invoke.ReturnType, functionType);
        return new BoundLambda(syntax, lambda, body, functionType);
    }

    /// <summary>
    /// A lambda with nothing to convert it to, whose parameters all have types (<c>let f = func(x: int) = x * 2</c>):
    /// its type is <c>func(int) -&gt; int</c>, the return type as written or inferred from what it returns (C#'s
    /// natural function type).
    /// </summary>
    private BoundExpression BindLambdaWithOwnType(LambdaExpressionSyntax syntax)
    {
        var types = syntax.ParameterList.Parameters.OfType<ParameterSyntax>().Select(p => _scope.BindType(p.Type!)).ToImmutableArray();
        if (types.Any(t => t.IsError))
        {
            return Bad(syntax);
        }
        TypeSymbol returnType;
        if (syntax.ReturnType is { } returnClause)
        {
            returnType = _scope.BindType(returnClause.Type);
            if (returnType.IsError)
            {
                return Bad(syntax);
            }
        }
        else
        {
            // Inferred on a trial, then bound for real with the type, so that the values convert to it.
            var (inferred, hasErrors) = _context.Trial(() => InferLambdaReturnType(syntax, types));
            if (inferred is null)
            {
                if (!hasErrors)
                {
                    var returned = _context.Trial(() => ReturnedTypes(syntax, types)).Result;
                    Report(DiagnosticDescriptors.LambdaNoCommonReturnType, syntax.FuncKeyword, string.Join(", ", returned.Select(SymbolDisplay.FormatType)));
                }
                // The real binding reports what the trial found.
                returnType = ErrorTypeSymbol.Instance;
            }
            else
            {
                returnType = inferred;
            }
        }
        var functionType = returnType.IsError ? null : _context.Table.GetFunctionType(types, returnType);
        if (functionType is null && !returnType.IsError)
        {
            return NotSupported(syntax.ParameterList, "A lambda with more than 16 parameters");
        }
        var (lambda, body) = BindLambdaBody(syntax, types, returnType, functionType);
        return functionType is null ? Bad(syntax) : new BoundLambda(syntax, lambda, body, functionType);
    }

    /// <summary>
    /// What a lambda returns when its parameters have these types: the type of its expression body, or the one type
    /// every value its <c>return</c>s give converts to (C#'s inferred return type); void when it returns nothing.
    /// Null when there is no such type. Run as a trial.
    /// </summary>
    private TypeSymbol? InferLambdaReturnType(LambdaExpressionSyntax syntax, ImmutableArray<TypeSymbol> parameterTypes)
    {
        var types = ReturnedTypes(syntax, parameterTypes);
        if (types.Count == 0)
        {
            return _context.Void;
        }
        var candidates = types.Where(t => t is not NullTypeSymbol).Distinct().ToList();
        var common = candidates.FirstOrDefault(c => types.All(t => Conversions.ClassifyImplicit(t, c) is not null));
        if (common is null && candidates.Count > 0 && types.Any(t => t is NullTypeSymbol))
        {
            // return null and return value: a T? when the others meet in a T.
            common = candidates.Select(c => _context.Table.GetNullableType(c)).FirstOrDefault(c => types.All(t => Conversions.ClassifyImplicit(t, c) is not null));
        }
        return common;
    }

    /// <summary>The types of the values a lambda's <c>return</c>s give (or its expression body), bound without a return type.</summary>
    private List<TypeSymbol> ReturnedTypes(LambdaExpressionSyntax syntax, ImmutableArray<TypeSymbol> parameterTypes)
    {
        var lambda = NewLambda(syntax, parameterTypes);
        var frame = new FunctionFrame(lambda, null, null);
        BindLambdaBody(syntax, lambda, frame);
        return [.. frame.Returned.OfType<BoundExpression>().Select(r => r.Type)];
    }

    private LambdaSymbol NewLambda(LambdaExpressionSyntax syntax, ImmutableArray<TypeSymbol> parameterTypes)
    {
        var lambda = new LambdaSymbol(_containingType, syntax, isStatic: !HasSelf);
        var parameters = syntax.ParameterList.Parameters.OfType<ParameterSyntax>().ToImmutableArray();
        lambda.DeclaredParameters = [.. parameters.Select((p, i) => (ParameterSymbol)new SourceParameterSymbol(lambda, p, parameterTypes[i], i))];
        return lambda;
    }

    private (LambdaSymbol Lambda, BoundBlock Body) BindLambdaBody(LambdaExpressionSyntax syntax, ImmutableArray<TypeSymbol> parameterTypes, TypeSymbol returnType, NamedTypeSymbol? functionType)
    {
        var lambda = NewLambda(syntax, parameterTypes);
        lambda.DeclaredReturnType = returnType;
        var body = BindLambdaBody(syntax, lambda, new FunctionFrame(lambda, returnType, functionType));
        if (syntax.Body is not null && returnType is { IsVoid: false, IsError: false } && FlowAnalysis.CanComplete(body))
        {
            Report(DiagnosticDescriptors.LambdaNotAllPathsReturn, syntax.FuncKeyword);
        }
        return (lambda, body);
    }

    /// <summary>
    /// The body of a lambda, in a scope of its own inside the function's: the lambda sees the function's locals and
    /// parameters, and declares no name visible there (ADR-0036). <c>break</c> and <c>continue</c> can't leave it.
    /// The narrowing known where the lambda is written holds inside it: only <c>let</c> locals and parameters, which
    /// can't change, and <c>var</c> locals a lambda uses are never narrowed (ADR-0042).
    /// </summary>
    private BoundBlock BindLambdaBody(LambdaExpressionSyntax syntax, LambdaSymbol lambda, FunctionFrame frame)
    {
        var (flow, loopDepth, statementValue, function) = (_flow, _loopDepth, _statementValue, _function);
        (_loopDepth, _statementValue, _function) = (0, null, frame);
        PushScope();
        foreach (var parameter in lambda.Parameters.OfType<SourceParameterSymbol>())
        {
            DeclareName(parameter.Identifier, parameter);
        }
        BoundBlock body;
        if (syntax.Body is { } block)
        {
            body = BindBlock(block);
        }
        else if (syntax.ExpressionBody is { Expression: var expression } expressionBody)
        {
            body = new BoundBlock(expressionBody, [BindLambdaExpressionBody(expressionBody, expression, frame)]);
        }
        else
        {
            body = new BoundBlock(syntax, []);
        }
        PopScope();
        (_flow, _loopDepth, _statementValue, _function) = (flow, loopDepth, statementValue, function);
        return body;
    }

    /// <summary><c>func(e) = value</c>: returns the value, or with a function type that returns nothing, is a statement.</summary>
    private BoundStatement BindLambdaExpressionBody(ExpressionBodySyntax syntax, ExpressionSyntax expression, FunctionFrame frame)
    {
        switch (frame.ReturnType)
        {
            case { IsVoid: true }:
                return BindExpressionStatement(syntax, expression);
            case { } returnType:
                return new BoundReturn(syntax, Convert(BindValue(expression, returnType), returnType, expression));
            default:
                var value = BindValue(expression, null, allowVoid: true);
                if (value.Type.IsVoid)
                {
                    return new BoundExpressionStatement(syntax, value);
                }
                frame.Returned.Add(value);
                return new BoundReturn(syntax, value);
        }
    }

    /// <summary>
    /// Whether a lambda fits a function type: the same number of parameters, the types written for them and for the
    /// return are the function type's, and the body binds without errors with them (C#'s rule). A trial.
    /// </summary>
    private bool LambdaFits(LambdaExpressionSyntax syntax, TypeSymbol parameterType)
    {
        if (parameterType.NonNullable is not NamedTypeSymbol { TypeKind: TypeKind.Delegate } functionType
            || SymbolTable.DelegateInvoke(functionType) is not { } invoke
            || invoke.Parameters.Length != syntax.ParameterList.Parameters.OfType<ParameterSyntax>().Count()
            || syntax.AsyncKeyword is not null
            || LambdaParameterProblem(syntax) is not null)
        {
            return false;
        }
        var key = (syntax, (TypeSymbol)functionType);
        if (!_lambdaFits.TryGetValue(key, out var fits))
        {
            var (bound, hasErrors) = _context.Trial(() => BindLambdaAs(syntax, functionType, invoke));
            fits = !hasErrors && !bound.HasErrors;
            _lambdaFits[key] = fits;
        }
        return fits;
    }

    /// <summary>A lambda's inferred return type with a function type's parameters (C#'s), for comparing overloads. A trial.</summary>
    private TypeSymbol? InferredReturnType(LambdaExpressionSyntax syntax, MethodSymbol invoke)
    {
        var parameterTypes = invoke.Parameters.Select(p => p.Type).ToImmutableArray();
        var key = (syntax, invoke.ContainingType as TypeSymbol);
        if (!_lambdaReturns.TryGetValue(key, out var inferred))
        {
            var (type, hasErrors) = _context.Trial(() => InferLambdaReturnType(syntax, parameterTypes));
            inferred = hasErrors || type is null || type.IsVoid ? null : type;
            _lambdaReturns[key] = inferred;
        }
        return inferred;
    }

    // What trials found during one overload resolution, by lambda and function type (see Resolve).
    private Dictionary<(LambdaExpressionSyntax, TypeSymbol), bool> _lambdaFits = [];
    private Dictionary<(LambdaExpressionSyntax, TypeSymbol), TypeSymbol?> _lambdaReturns = [];

    // Function values -----------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>self.OnHit</c>, <c>Slime.Describe</c> written without a call where a function type is wanted (ADR-0017): the
    /// overload whose parameters take the function type's, and whose return type gives its.
    /// </summary>
    private BoundExpression BindFunctionValue(BoundMethodGroup group, TypeSymbol target, SyntaxNode syntax)
    {
        if (target.NonNullable is not NamedTypeSymbol { TypeKind: TypeKind.Delegate } functionType || SymbolTable.DelegateInvoke(functionType) is not { } invoke)
        {
            Report(DiagnosticDescriptors.FunctionIsNotValue, syntax, group.Name);
            return Bad(syntax);
        }
        if (FunctionValueTarget(group, invoke) is not { } method)
        {
            Report(DiagnosticDescriptors.NoOverloadForFunctionType, syntax, group.Name, SymbolDisplay.FormatType(functionType));
            return Bad(syntax);
        }
        var name = (syntax as MemberAccessExpressionSyntax)?.Name ?? syntax;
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
        if (method.ContainingType is SourceNamedTypeSymbol { TypeKind: TypeKind.Enum } or SourceNamedTypeSymbol { IsDataEnum: true })
        {
            return NotSupported(syntax, "A function of an enum as a value");
        }
        if (method is SourceMethodSymbol { HasVarSelf: true })
        {
            return NotSupported(syntax, "A 'var self' function as a value");
        }
        return new BoundFunctionValue(syntax, method.IsStatic ? null : group.Receiver, method, functionType);
    }

    /// <summary>
    /// The function of a group a function type can refer to, as C# chooses it: the function type's parameters go into
    /// the function's, and its return value comes out as the function type's, unchanged or as a base type.
    /// </summary>
    private static MethodSymbol? FunctionValueTarget(BoundMethodGroup group, MethodSymbol invoke)
    {
        var candidates = group.Methods.Where(m => !m.IsGeneric && m.Parameters.Length == invoke.Parameters.Length
            && m.Parameters.All(p => p.RefKind == RefKind.None)
            && m.Parameters.Zip(invoke.Parameters).All(pair => ReferenceOrIdentity(pair.Second.Type, pair.First.Type))
            && (m.ReturnsVoid ? invoke.ReturnsVoid : !invoke.ReturnsVoid && ReferenceOrIdentity(m.ReturnType, invoke.ReturnType))).ToList();
        // The one whose parameters are closest to the function type's, as for a call with arguments of those types.
        return candidates.FirstOrDefault(c => candidates.All(other => ReferenceEquals(c, other)
            || invoke.Parameters.Select((p, i) => BetterConversion(p.Type, c.Parameters[i].Type, other.Parameters[i].Type)).All(b => b >= 0)
            && invoke.Parameters.Select((p, i) => BetterConversion(p.Type, c.Parameters[i].Type, other.Parameters[i].Type)).Any(b => b > 0)));

        static bool ReferenceOrIdentity(TypeSymbol from, TypeSymbol to) =>
            Conversions.ClassifyImplicit(from, to) is ConversionKind.Identity or ConversionKind.ImplicitReference;
    }

    // Lambdas and 'var' (ADR-0042) -----------------------------------------------------------------------------------

    /// <summary>Whether a variable is a <c>var</c> local a lambda reads or writes, which is never narrowed (ADR-0042).</summary>
    private bool IsCapturedVar(Symbol variable) =>
        variable is LocalSymbol { IsReadOnly: false } local && (_capturedVars ??= FindCapturedVars(_bodySyntax)).Contains(local.Name);

    /// <summary>The <c>var</c> local a read refers to, when it is one a lambda uses.</summary>
    private LocalSymbol? CapturedVarRead(BoundExpression expression) =>
        expression is BoundLocalAccess { Local: var local } && IsCapturedVar(local) ? local : null;

    private static string CapturedVarAdvice(LocalSymbol local) =>
        $"a lambda uses '{local.Name}', so a check doesn't hold for it (the lambda may change it in between); copy it into a 'let' and check that ('let value = {local.Name} ?? return')";

    /// <summary>
    /// The names a lambda in the body uses without declaring them itself: the locals around it that it captures. One
    /// name means one variable in a function (ADR-0036), so names are enough; a <c>var</c> with the same name in a
    /// block the lambda can't see is counted too, which only leaves it unnarrowed.
    /// </summary>
    private static HashSet<string> FindCapturedVars(SyntaxNode? body)
    {
        var names = new HashSet<string>();
        if (body is null)
        {
            return names;
        }
        foreach (var lambda in body.DescendantNodesAndSelf().OfType<LambdaExpressionSyntax>())
        {
            var declared = lambda.DescendantNodesAndSelf().SelectMany(DeclaredNames).ToHashSet();
            foreach (var name in lambda.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                if (IsVariableReference(name) && !declared.Contains(name.Identifier.Text))
                {
                    names.Add(name.Identifier.Text);
                }
            }
        }
        return names;

        static IEnumerable<string> DeclaredNames(SyntaxNode node) => node switch
        {
            ParameterSyntax parameter => [parameter.Identifier.Text],
            LocalDeclarationStatementSyntax local => [local.Identifier.Text],
            ForStatementSyntax { Identifier: { } identifier } => [identifier.Text],
            IdentifierNameSyntax { Parent: CaseFieldListSyntax } data => [data.Identifier.Text],
            _ => [],
        };

        // A name that may be a local: not the member in 'x.name' or the name of a named argument.
        static bool IsVariableReference(IdentifierNameSyntax name) => name.Parent switch
        {
            MemberAccessExpressionSyntax access => !ReferenceEquals(access.Name, name),
            NameEqualsSyntax or CaseFieldListSyntax => false,
            _ => true,
        };
    }
}
