using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// Follows an <c>init</c> in the order it runs, with the fields it has set so far (docs/design/semantic-analysis.md,
/// "init 里字段的赋值"). Every path sets each field and auto property without an initial value (ADR-0008, ADR-0044),
/// and until all of them are set, code that runs right away uses none that has no value yet (ADR-0056): not by
/// reading it, not by calling a function of this type, which may read it. A class may pass <c>self</c> on, or use
/// it in a lambda, for later; a struct may not, since what gets it would keep an unfinished copy.
/// </summary>
internal sealed class InitAnalysis
{
    private readonly BinderContext _context;
    private readonly SourceNamedTypeSymbol _type;

    /// <summary>
    /// The members without an initial value that this init sets somewhere. One it never sets is reported as that
    /// (<c>NYX2050</c>), not at everything that uses it.
    /// </summary>
    private readonly List<Symbol> _setHere;

    /// <summary>The members already reported as used too early; each once, where it happens first.</summary>
    private readonly HashSet<Symbol> _reported = [];

    /// <summary>The members set at each way out: a <c>return</c>, and the end of the body.</summary>
    private readonly List<HashSet<Symbol>> _exits = [];

    /// <summary>Inside a lambda, which is taken to run later.</summary>
    private bool _inLambda;

    private InitAnalysis(BinderContext context, SourceNamedTypeSymbol type, List<Symbol> setHere) =>
        (_context, _type, _setHere) = (context, type, setHere);

    public static void Check(BinderContext context, SourceNamedTypeSymbol type, SourceMethodSymbol init, BoundBlock body)
    {
        // An init that starts with 'init self(...)' leaves the fields to the init it calls (ADR-0013).
        if (body.Statements.FirstOrDefault() is BoundInitCall { IsDelegation: true })
        {
            return;
        }
        var unset = type.GetMembers().Where(m => m switch
        {
            SourceFieldSymbol field => !field.IsStatic && field.Syntax.Initializer is null,
            SourcePropertySymbol property => property is { IsAuto: true, IsStatic: false, Syntax.Initializer: null },
            _ => false,
        }).ToList();
        if (unset.Count == 0)
        {
            return;
        }
        var assigned = body.DescendantsAndSelf(intoLambdas: false).OfType<BoundAssignment>().Select(a => StoredMember(a.Target)).ToHashSet();
        var analysis = new InitAnalysis(context, type, [.. unset.Where(assigned.Contains)]);
        if (analysis.Run(body, []) is { } atEnd)
        {
            analysis._exits.Add(atEnd);
        }
        foreach (var member in unset.Where(m => analysis._exits.Any(set => !set.Contains(m))))
        {
            context.Report(DiagnosticDescriptors.FieldNotSetInInit, type.SyntaxTree, init.NameLocation, member.Name);
        }
    }

    /// <summary>The members set when the statement finishes; null when it never finishes normally.</summary>
    private HashSet<Symbol>? Run(BoundStatement statement, HashSet<Symbol> set)
    {
        switch (statement)
        {
            case BoundBlock block:
                HashSet<Symbol>? current = set;
                foreach (var inner in block.Statements)
                {
                    if (current is null)
                    {
                        break;
                    }
                    current = Run(inner, current);
                }
                return current;
            case BoundAssignment assignment:
                var stored = StoredMember(assignment.Target);
                if (stored is null)
                {
                    Visit(assignment.Target, set);
                }
                Visit(assignment.Value, set);
                return stored is null ? set : [.. set, stored];
            case BoundIf ifStatement:
                Visit(ifStatement.Condition, set);
                var then = Run(ifStatement.Then, set);
                var @else = ifStatement.Else is { } elseStatement ? Run(elseStatement, set) : set;
                return then is null ? @else : @else is null ? then : [.. then.Intersect(@else)];
            case BoundWhile loop:
                Visit(loop.Condition, set);
                Run(loop.Body, set);
                return loop.Condition.ConstantValue is true && !FlowAnalysis.ContainsBreak(loop.Body) ? null : set;
            case BoundForRange forRange:
                Visit(forRange.From, set);
                Visit(forRange.To, set);
                Run(forRange.Body, set);
                return set;
            case BoundForEach forEach:
                Visit(forEach.Collection, set);
                Run(forEach.Body, set);
                return set;
            case BoundMatchStatement match:
                Visit(match.Value, set);
                HashSet<Symbol>? afterArms = null;
                foreach (var arm in match.Arms)
                {
                    if (arm.When is { } when)
                    {
                        Visit(when, set);
                    }
                    if (Run(arm.Body!, set) is { } afterArm)
                    {
                        afterArms = afterArms is null ? afterArm : [.. afterArms.Intersect(afterArm)];
                    }
                }
                return afterArms;
            case BoundInitCall:
                // Its arguments can't use 'self' at all (NYX2137).
                return set;
            default:
                VisitChildren(statement, set);
                if (statement is BoundReturn && !_inLambda)
                {
                    _exits.Add(set);
                }
                return statement is BoundReturn or BoundBreak or BoundContinue or BoundThrow ? null : set;
        }
    }

    /// <summary>What an expression, evaluated with these members set, uses of <c>self</c>. No expression sets a member.</summary>
    private void Visit(BoundNode node, HashSet<Symbol> set)
    {
        switch (node)
        {
            // The way out in 'x ?? return', or an arm of a match that leaves.
            case BoundStatement jump:
                Run(jump, set);
                return;
            case BoundLambda lambda:
                var outer = _inLambda;
                _inLambda = true;
                Run(lambda.Body, set);
                _inLambda = outer;
                return;
            case BoundFieldAccess { Receiver: { } receiver } field when IsSelf(receiver):
                CheckRead(field, field.Field.OriginalDefinition, set);
                return;
            case BoundPropertyAccess { Receiver: { } receiver, Property: not ExtensionPropertySymbol } property when IsSelf(receiver):
                if (property.Property.OriginalDefinition is SourcePropertySymbol { IsAuto: true } auto)
                {
                    CheckRead(property, auto, set);
                }
                else
                {
                    CheckUse(property.Syntax, property.Property.Name, property.Property.ContainingType, set);
                }
                return;
            case BoundIndexerAccess indexer when IsSelf(indexer.Receiver):
                CheckUse(indexer.Syntax, "self[...]", indexer.Indexer.ContainingType, set);
                VisitArguments(indexer.Arguments, set);
                return;
            case BoundCall { Receiver: { } receiver } call when IsSelf(receiver):
                CheckUse((call.Syntax as InvocationExpressionSyntax)?.Expression ?? call.Syntax, call.Method.Name, call.Method.ContainingType, set);
                VisitArguments(call.Arguments, set);
                return;
            case BoundSelf when _type.TypeKind == TypeKind.Struct && Missing(set) is { Count: > 0 } missing:
                Report(DiagnosticDescriptors.StructSelfBeforeFieldsSet, node.Syntax, Quoted(missing), _type.Name);
                return;
            default:
                VisitChildren(node, set);
                return;
        }
    }

    private void VisitChildren(BoundNode node, HashSet<Symbol> set)
    {
        foreach (var child in node.GetChildren().OfType<BoundNode>())
        {
            Visit(child, set);
        }
    }

    private void VisitArguments(IEnumerable<BoundArgument> arguments, HashSet<Symbol> set)
    {
        foreach (var argument in arguments)
        {
            Visit(argument.Value, set);
        }
    }

    /// <summary>Reading a field or auto property of <c>self</c>, in a lambda too: setting it first is always possible.</summary>
    private void CheckRead(BoundExpression access, Symbol member, HashSet<Symbol> set)
    {
        if (_setHere.Contains(member) && !set.Contains(member) && _reported.Add(member))
        {
            Report(DiagnosticDescriptors.FieldUsedBeforeSet, access.Syntax, member.Name);
        }
    }

    /// <summary>
    /// Running code of this type on <c>self</c>. What a class inherits runs on its base part, which is built already;
    /// a struct has no base part, and what it has from <c>object</c> reads its fields.
    /// </summary>
    private void CheckUse(SyntaxNode syntax, string name, NamedTypeSymbol containingType, HashSet<Symbol> set)
    {
        var ownCode = _type.TypeKind == TypeKind.Struct || ReferenceEquals(containingType.OriginalDefinition, _type);
        if (ownCode && !_inLambda && Missing(set) is { Count: > 0 } missing)
        {
            Report(DiagnosticDescriptors.FunctionUsedBeforeFieldsSet, syntax, name, Quoted(missing));
        }
    }

    private List<Symbol> Missing(HashSet<Symbol> set) => [.. _setHere.Where(m => !set.Contains(m))];

    private void Report(DiagnosticDescriptor descriptor, SyntaxNode syntax, params object[] args) =>
        _context.Report(descriptor, _type.SyntaxTree, syntax, args);

    /// <summary><c>'a', 'b' and 'c'</c>.</summary>
    private static string Quoted(List<Symbol> members)
    {
        var names = members.ConvertAll(m => $"'{m.Name}'");
        return names.Count == 1 ? names[0] : $"{string.Join(", ", names[..^1])} and {names[^1]}";
    }

    /// <summary>The field or auto property that <c>self.member = value</c> sets; null for any other target.</summary>
    internal static Symbol? StoredMember(BoundExpression target) => target switch
    {
        BoundFieldAccess { Receiver: { } receiver } field when IsSelf(receiver) => field.Field.OriginalDefinition,
        BoundPropertyAccess { Receiver: { } receiver } property when IsSelf(receiver) =>
            property.Property.OriginalDefinition as SourcePropertySymbol is { IsAuto: true } auto ? auto : null,
        _ => null,
    };

    /// <summary><c>self</c>, also written <c>self as Slime</c> in a <c>Slime</c>.</summary>
    private static bool IsSelf(BoundExpression expression) => expression switch
    {
        BoundSelf => true,
        BoundConversion { ConversionKind: ConversionKind.Identity } conversion => IsSelf(conversion.Operand),
        _ => false,
    };
}
