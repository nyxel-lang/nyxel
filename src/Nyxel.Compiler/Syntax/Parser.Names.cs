using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Text;

namespace Nyxel.Compiler.Syntax;

// Keywords and names (ADR-0058): words that are keywords only in one place, '@' before a name that is a keyword, and
// what to say when a keyword stands where a name belongs.
internal sealed partial class Parser
{
    /// <summary>Keywords that name something declared in this file so far, rightly (<c>@match: Predicate&lt;T&gt;</c> of an override) or not.</summary>
    private readonly HashSet<string> _keywordNames = new(StringComparer.Ordinal);

    /// <summary>Those of <see cref="_keywordNames"/> reported where they are declared: their uses aren't reported again.</summary>
    private readonly HashSet<string> _reportedKeywordNames = new(StringComparer.Ordinal);

    /// <summary>Who chose the name being read, which decides whether it can be a keyword written with <c>@</c>.</summary>
    private enum NameUse
    {
        /// <summary>A name this code gives: it can't be a keyword.</summary>
        Declared,

        /// <summary>
        /// The name of a function, a property or a parameter of a function: this code gives it, unless it overrides or
        /// implements one that is written that way, which the binder checks.
        /// </summary>
        MaybeInherited,

        /// <summary>The name of something that exists elsewhere: a member after '.', a named argument.</summary>
        Reference,

        /// <summary>A name on its own in an expression: a parameter or a local of this file.</summary>
        Value,
    }

    /// <summary>The next token as the keyword it is here: <c>event</c> at the start of a declaration.</summary>
    private SyntaxToken NextKeyword(SyntaxKind kind) => NextToken().WithKind(kind);

    /// <summary>What the current token starts a declaration as: its own kind, or the keyword <c>property</c>, <c>event</c> or <c>extension</c> is there.</summary>
    private SyntaxKind DeclarationKeywordKind =>
        Current is { Kind: SyntaxKind.IdentifierToken, IsEscaped: false } && SyntaxFacts.GetContextualKeywordKind(Current.Text) is var kind && !SyntaxFacts.IsArrayKeyword(kind)
            ? kind
            : Current.Kind;

    /// <summary>
    /// <c>property Name</c>, <c>event Name</c> or <c>extension Type</c> where a declaration doesn't belong, most likely
    /// after a missing bracket. As names these words are followed by an operator, a '.' or a bracket.
    /// </summary>
    private bool IsContextualDeclarationAhead()
    {
        var next = Peek(1);
        return !next.HasLeadingLineBreak && DeclarationKeywordKind switch
        {
            SyntaxKind.PropertyKeyword => next.Kind is SyntaxKind.IdentifierToken or SyntaxKind.SelfKeyword,
            SyntaxKind.EventKeyword => next.Kind == SyntaxKind.IdentifierToken,
            SyntaxKind.ExtensionKeyword => CanStartTypeName(next.Kind),
            _ => false,
        };
    }

    /// <summary><c>array</c> without the <c>&lt;</c> that makes it a keyword, where only a type can be: the missing <c>&lt;</c> is the mistake.</summary>
    private bool AtArrayWithoutElementType =>
        Current is { Kind: SyntaxKind.IdentifierToken, IsEscaped: false } && SyntaxFacts.IsArrayKeyword(SyntaxFacts.GetContextualKeywordKind(Current.Text));

    /// <summary>Takes an identifier; one written with <c>@</c> can't be a name this code gives.</summary>
    private SyntaxToken NextIdentifier(NameUse use)
    {
        if (use is NameUse.Declared or NameUse.MaybeInherited && Current.IsEscaped && SyntaxFacts.NeedsEscape(Current.Text))
        {
            _keywordNames.Add(Current.Text);
            if (use == NameUse.Declared)
            {
                Report(DiagnosticDescriptors.EscapedDeclaration, Current.Span, Current.Text);
                _reportedKeywordNames.Add(Current.Text);
            }
        }
        return NextToken();
    }

    /// <summary>
    /// The name of a type, a type parameter or a namespace alias. It can't be <c>array</c> either: where a type is
    /// written that is always the built-in one.
    /// </summary>
    private SyntaxToken ExpectTypeName()
    {
        if (!AtLineBreak && (SyntaxFacts.IsArrayKeyword(Current.Kind) || AtArrayWithoutElementType))
        {
            Report(DiagnosticDescriptors.KeywordAsName, Current.Span, Current.Text, " where a type is written, so a type can't have that name; pick another");
            return NextToken().WithKind(SyntaxKind.IdentifierToken);
        }
        return ExpectIdentifier();
    }

    /// <summary>
    /// Where a name is expected: whether the current token is a keyword meant as that name, going by what follows it.
    /// In <c>var static Count: int</c> it isn't.
    /// </summary>
    private bool IsKeywordAsNameAhead(NameUse use)
    {
        if (!SyntaxFacts.IsKeyword(Current.Kind) || Current.HasLeadingLineBreak)
        {
            return false;
        }
        if (use == NameUse.Reference)
        {
            return true;
        }
        var next = Peek(1);
        if (SyntaxFacts.IsPredefinedType(Current.Kind))
        {
            // 'func F(self, int)' forgot the name; 'object: Node' has one.
            return !next.HasLeadingLineBreak && next.Kind is SyntaxKind.ColonToken or SyntaxKind.EqualsToken or SyntaxKind.OpenParenToken or SyntaxKind.InKeyword;
        }
        return next.HasLeadingLineBreak || next.Kind is SyntaxKind.ColonToken or SyntaxKind.EqualsToken or SyntaxKind.OpenParenToken
            or SyntaxKind.InKeyword or SyntaxKind.CommaToken or SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken
            or SyntaxKind.LessThanToken or SyntaxKind.OpenBraceToken or SyntaxKind.EndOfFileToken;
    }

    /// <summary>
    /// Where an expression starts: whether the keyword there is meant as a name, as in <c>match.Success</c> after
    /// <c>let match = ...</c>. None of these keywords is followed by such a token. When the file has something of that
    /// name, an operator or the end of the line after it says so too: <c>return match + 1</c>.
    /// </summary>
    private bool IsKeywordAsValueAhead()
    {
        var kind = Current.Kind;
        if (!SyntaxFacts.IsKeyword(kind) || SyntaxFacts.IsPredefinedType(kind) || SyntaxFacts.IsArrayKeyword(kind)
            || kind is SyntaxKind.SelfKeyword or SyntaxKind.SuperKeyword or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword)
        {
            return false;
        }
        var isKnown = _keywordNames.Contains(Current.Text);
        if (kind is SyntaxKind.LetKeyword or SyntaxKind.VarKeyword && !isKnown)
        {
            return false;    // 'let = 1' forgot the name
        }
        // 'x ?? return)' ends a value with a statement, and 'break' is one on its own.
        var isJump = kind is SyntaxKind.ReturnKeyword or SyntaxKind.BreakKeyword or SyntaxKind.ContinueKeyword or SyntaxKind.ThrowKeyword;
        var next = Peek(1);
        if (next.HasLeadingLineBreak)
        {
            return isKnown && !isJump;
        }
        return next.Kind switch
        {
            SyntaxKind.DotToken or SyntaxKind.QuestionDotToken or SyntaxKind.EqualsToken or SyntaxKind.EqualsEqualsToken
                or SyntaxKind.ExclamationEqualsToken => true,
            SyntaxKind.CommaToken or SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken => !isJump,
            SyntaxKind.MinusToken => false,    // may be the sign of an operand: 'match -x { ... }'
            _ => isKnown && !isJump && SyntaxFacts.GetBinaryPrecedence(next.Kind) > 0,
        };
    }

    /// <summary>Reports a keyword that stands for a name and takes it as the name.</summary>
    private SyntaxToken NextKeywordAsName(NameUse use)
    {
        var text = Current.Text;
        if (use != NameUse.Value || !_reportedKeywordNames.Contains(text))
        {
            Report(DiagnosticDescriptors.KeywordAsName, Current.Span, text, use switch
            {
                NameUse.Declared => ", so it can't be a name here; pick another",
                NameUse.MaybeInherited => $", so it can't be a name here; pick another, or write '@{text}' if the base class or the interface has that name",
                _ => $"; to use it as the name of something, write '@{text}'",
            });
        }
        if (use is NameUse.Declared or NameUse.MaybeInherited)
        {
            _keywordNames.Add(text);
            _reportedKeywordNames.Add(text);
        }
        return NextToken().WithKind(SyntaxKind.IdentifierToken);
    }

    /// <summary>
    /// Attributes (roadmap M3) before a declaration or a parameter: <c>[Export]</c>, or <c>@Export</c> as other languages
    /// write it. They are reported and skipped.
    /// </summary>
    private void SkipAttributes()
    {
        while (Current.Kind == SyntaxKind.OpenBracketToken || AtForeignAttribute)
        {
            if (Current.Kind == SyntaxKind.OpenBracketToken)
            {
                Report(DiagnosticDescriptors.AttributeNotSupported, Current.Span, "");
                SkipBalanced();
            }
            else
            {
                Report(DiagnosticDescriptors.AttributeNotSupported, Current.Span, $"; they will be written in brackets, as in '[{Current.Text}]'");
                SkipCurrentToken();
                if (Current.Kind == SyntaxKind.OpenParenToken && !Current.HasLeadingLineBreak)
                {
                    SkipBalanced();
                }
            }
        }
    }

    private bool AtForeignAttribute => Current.IsEscaped && !SyntaxFacts.NeedsEscape(Current.Text)
        && Peek(1).Kind is not (SyntaxKind.ColonToken or SyntaxKind.EqualsToken or SyntaxKind.CommaToken or SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken);
}
