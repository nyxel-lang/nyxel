namespace Nyxel.Compiler.Binding;

/// <summary>
/// Questions about the paths through a bound body (docs/design/semantic-analysis.md, "流分析"): whether its end can
/// be reached, and what leaves it. The fields an <c>init</c> sets are in <see cref="InitAnalysis"/>.
/// </summary>
internal static class FlowAnalysis
{
    /// <summary>Whether running the statement can finish normally, rather than always leaving by a jump.</summary>
    public static bool CanComplete(BoundStatement statement) => statement switch
    {
        BoundBlock block => block.Statements.All(CanComplete),
        BoundReturn or BoundBreak or BoundContinue or BoundThrow => false,
        BoundIf ifStatement => ifStatement.Else is null || CanComplete(ifStatement.Then) || CanComplete(ifStatement.Else),
        BoundWhile loop => loop.Condition.ConstantValue is not true || ContainsBreak(loop.Body),
        // Its arms cover every value (checked when binding).
        BoundMatchStatement match => match.Arms.Any(a => CanComplete(a.Body!)),
        _ => true,
    };

    /// <summary>Whether a <c>break</c> leaves the loop this is the body of (not one of a loop inside it).</summary>
    public static bool ContainsBreak(BoundStatement statement) => statement switch
    {
        BoundBreak => true,
        BoundBlock block => block.Statements.Any(ContainsBreak),
        BoundIf ifStatement => ContainsBreak(ifStatement.Then) || (ifStatement.Else is { } @else && ContainsBreak(@else)),
        BoundWhile or BoundForRange or BoundForEach => false,
        BoundMatchStatement match => match.Arms.Any(a => ContainsBreak(a.Body!)),
        _ => ValueJumps(statement).Any(j => j is BoundBreak),
    };

    /// <summary>
    /// The statements that leave from inside a statement's value: on the right of <c>??</c> (<c>let t = x ?? return</c>)
    /// and the arms of a match that leave (<c>let t = match x { case _ -&gt; return }</c>). Not those inside a lambda
    /// in the value, which leave the lambda.
    /// </summary>
    public static IEnumerable<BoundStatement> ValueJumps(BoundStatement statement) => statement switch
    {
        BoundBlock or BoundIf or BoundWhile or BoundForRange or BoundForEach or BoundMatchStatement => [],
        _ => statement.GetChildren().OfType<BoundExpression>()
            .SelectMany(e => e.DescendantsAndSelf(intoLambdas: false))
            .SelectMany(node => node switch
            {
                BoundCoalesce { Jump: { } jump } => [jump],
                BoundMatchExpression match => match.Arms.Select(a => a.Body).OfType<BoundStatement>(),
                _ => Enumerable.Empty<BoundStatement>(),
            }),
    };
}
