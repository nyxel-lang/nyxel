using Nyxel.Compiler.Syntax;
using Nyxel.Compiler.Text;
using static Nyxel.Compiler.Tests.Syntax.SyntaxTestHelpers;

namespace Nyxel.Compiler.Tests.Syntax;

/// <summary>
/// Keywords as names (ADR-0058): words that are keywords only in one place, <c>@</c> before a name that is a keyword,
/// and what is reported when a keyword stands where a name belongs.
/// </summary>
public class KeywordNameTests
{
    public static TheoryData<string> ContextualWords => [.. SyntaxFacts.GetContextualKeywordTexts()];

    // Words that are keywords only in one place ---------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(ContextualWords))]
    public void AContextualKeywordIsANameElsewhere(string word)
    {
        const string source = """
            class C {
                var #: int = 1
                public property P#: int { get = self.# }
                init Named(#: int) {
                    self.# = #
                }
                public func F(self, #: array<int>, other: int = 1) -> int {
                    #[0] = 1
                    #.CopyTo(#, 0)
                    # = #
                    # += 1
                    #(1)
                    let ok = # == other and # > 3 or not #
                    let is = # is int
                    let as = # as float
                    let list = [#, #]
                    let pair = (# = 1, Other = #)
                    let f = func(#) = # + 1
                    let text = $"{#} {#:F2}"
                    F(# = #)
                    self
                        .#(1)
                    for # in xs {
                    }
                    let (#, b) = pair
                    if # {
                    }
                    match # {
                        case 1 -> G(#)
                        case _ -> #.Foo()
                    }
                    return #
                }
                public func Pair(self) -> (#: int, Other: int) = (1, 2)
                static func #(a: int) -> int = a
            }
            enum E {
                case #
            }
            """;
        ParseClean(source.Replace("let is", "let a", StringComparison.Ordinal).Replace("let as", "let c", StringComparison.Ordinal)
            .Replace("#", word, StringComparison.Ordinal));
    }

    [Fact]
    public void PropertyEventAndExtensionStillStartDeclarations()
    {
        var tree = ParseClean("""
            class property {
                public static property event: int { get = 1 }
                property self[extension: int]: int { get = 1 }
                public event property(event: int)
            }
            extension array<int> {
            }
            extension<T> List<T> {
            }
            public extension event {
            }
            """);
        Assert.Equal(
            [SyntaxKind.ClassDeclaration, SyntaxKind.ExtensionDeclaration, SyntaxKind.ExtensionDeclaration, SyntaxKind.ExtensionDeclaration],
            tree.Root.Members.Select(m => m.Kind));
        var members = ((TypeDeclarationSyntax)tree.Root.Members[0]).Members;
        Assert.Equal([SyntaxKind.PropertyDeclaration, SyntaxKind.IndexerDeclaration, SyntaxKind.EventDeclaration], members.Select(m => m.Kind));
        Assert.Equal(SyntaxKind.PropertyKeyword, ((PropertyDeclarationSyntax)members[0]).DescendantTokens().First(t => t.Text == "property").Kind);
        Assert.Equal(SyntaxKind.EventKeyword, ((EventDeclarationSyntax)members[2]).DescendantTokens().First(t => t.Text == "event").Kind);
    }

    [Theory]
    [InlineData("array: array<int>", SyntaxKind.IdentifierToken, SyntaxKind.ColonToken, SyntaxKind.ArrayKeyword, SyntaxKind.LessThanToken, SyntaxKind.IntKeyword, SyntaxKind.GreaterThanToken)]
    [InlineData("array2d <T", SyntaxKind.Array2DKeyword, SyntaxKind.LessThanToken, SyntaxKind.IdentifierToken)]
    // A name follows '.' and 'func', whatever comes after it; '@' always makes a name.
    [InlineData("x.array<int", SyntaxKind.IdentifierToken, SyntaxKind.DotToken, SyntaxKind.IdentifierToken, SyntaxKind.LessThanToken, SyntaxKind.IntKeyword)]
    [InlineData("func array<T", SyntaxKind.FuncKeyword, SyntaxKind.IdentifierToken, SyntaxKind.LessThanToken, SyntaxKind.IdentifierToken)]
    [InlineData("array\n< b", SyntaxKind.IdentifierToken, SyntaxKind.LessThanToken, SyntaxKind.IdentifierToken)]
    [InlineData("array <= b", SyntaxKind.IdentifierToken, SyntaxKind.LessThanEqualsToken, SyntaxKind.IdentifierToken)]
    public void ArrayIsAKeywordBeforeAnOpenAngleBracket(string text, params SyntaxKind[] expected)
    {
        var tokens = SyntaxTree.ParseTokens(SourceText.From(text), out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal(expected, tokens.SkipLast(1).Select(t => t.Kind));
    }

    [Theory]
    // Where only a type can be, 'array' without '<' forgot its element type.
    [InlineData("let x: array = y", "NYX1101 3:14: Expected '<', found '='.")]
    [InlineData("let x = new array(3)", "NYX1101 3:18: Expected '<', found '('.")]
    public void ArrayWithoutAnElementType(string statement, string expected) =>
        Assert.Equal(expected, MessagesOf(InMethod(statement))[0]);

    [Theory]
    [InlineData("class array {\n}")]
    [InlineData("class array<T> {\n}")]
    [InlineData("struct array2d {\n}")]
    [InlineData("enum array {\n    case A\n}")]
    [InlineData("class C<array> {\n}")]
    [InlineData("import System.Text under array")]
    public void ATypeCannotBeNamedArray(string source) => Assert.Equal("NYX1243", Assert.Single(DiagnosticsOf(source))[..7]);

    [Fact]
    public void ADeclarationAfterAMissingBraceIsStillRecognized()
    {
        // The '}' of F is missing: 'property' and 'event' start declarations, they aren't names in F.
        Assert.Equal(
            ["NYX1107 3:5", "NYX1107 4:5"],
            DiagnosticsOf("class C {\n    func F(self) {\n    property P: int { get }\n    event Died(a: int)\n    }\n}\n"));
        Assert.Equal(["NYX1101 3:11"], DiagnosticsOf("class C {\n    func F(self) {\n    G(a, b\n    }\n    property P: int { get }\n}\n"));
        Assert.Equal(["NYX1101 2:24"], DiagnosticsOf("class C {\n    func F(self, a: int\n    property P: int { get }\n}\n").Take(1));
    }

    // '@' ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AnEscapedNameIsTheNameWithoutTheAt()
    {
        const string source = "settings.@match = @is + $\"{@out}\"";
        var tokens = SyntaxTree.ParseTokens(SourceText.From(source), out var diagnostics);
        Assert.Empty(diagnostics);
        var match = tokens[2];
        Assert.Equal((SyntaxKind.IdentifierToken, "match", true), (match.Kind, match.Text, match.IsEscaped));
        Assert.Equal(new TextSpan(9, 6), match.Span);
        Assert.Equal(["match", "is", "out"], tokens.Where(t => t.IsEscaped).Select(t => t.Text));
        Assert.Contains("IdentifierToken \"@match\"", SyntaxTreePrinter.Print(ParseClean(InMethod(source)).Root, SourceText.From(InMethod(source))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("settings.@match = 0.5")]
    [InlineData("settings?.@match.@is(1)")]
    [InlineData("list.FindIndex(@match = f)")]
    [InlineData("curve.AddPoint(p, @out = handle, @in = @in)")]
    [InlineData("let spin = new Spin() with (@match = 1)")]
    [InlineData("let x = @match[0] + @match.Length")]
    [InlineData("let y = e == E.@null")]
    [InlineData("match e {\n    case @null -> 1\n    case _ -> 2\n}")]
    public void EscapedNamesOfOtherCode(string statement) => ParseClean(InMethod(statement));

    [Fact]
    public void EscapedNamesMayBeInheritedByFunctionsAndProperties()
    {
        // Whether they are is known when the base types are (NYX2160).
        ParseClean("import Lib.@in.Sub\n\nclass C {\n    public override func @is(self, @match: int, @_: int) -> int = @match\n    public override property @null: int { get }\n}\n");
    }

    [Theory]
    [InlineData("let @match = 1", "3:5")]
    [InlineData("var @match: int = 1", "3:5")]
    [InlineData("let (a, @match) = t", "3:9")]
    [InlineData("for @match in xs {\n}", "3:5")]
    [InlineData("using @match = F()", "3:7")]
    [InlineData("F(out let @match)", "3:11")]
    [InlineData("let f = func(@match) = 1", "3:14")]
    [InlineData("let t = (@match = 1, b = 2)", "3:10")]
    [InlineData("let t: (@match: int, b: int) = x", "3:9")]
    [InlineData("try {\n} catch @match: E {\n}", "4:9")]
    [InlineData("match e {\n    case Burn(@match) -> 1\n}", "4:15")]
    public void ANameGivenHereCannotBeEscaped(string statement, string position)
    {
        var text = InMethod(statement);
        Assert.Equal([$"NYX1244 {position}"], DiagnosticsOf(text));
    }

    [Theory]
    [InlineData("class @match {\n}", "1:7")]
    [InlineData("class C<@match> {\n}", "1:9")]
    [InlineData("enum E {\n    case @match\n}", "2:10")]
    [InlineData("struct enum E {\n    case A(@match: int)\n}", "2:12")]
    [InlineData("class C {\n    var @match: int = 1\n}", "2:9")]
    [InlineData("class C {\n    init(@match: int) {\n    }\n}", "2:10")]
    [InlineData("class C {\n    init @match() {\n    }\n}", "2:10")]
    [InlineData("class C {\n    event @match()\n}", "2:11")]
    [InlineData("class C {\n    event Died(@match: int)\n}", "2:16")]
    [InlineData("class C {\n    property P: int {\n        set(@match) {\n        }\n    }\n}", "3:13")]
    [InlineData("namespace @match", "1:11")]
    [InlineData("import System under @match", "1:21")]
    public void ADeclarationCannotBeEscaped(string source, string position) => Assert.Equal([$"NYX1244 {position}"], DiagnosticsOf(source));

    [Theory]
    [InlineData("let x = @event", "NYX1245 3:9")]
    [InlineData("let @hp = 1", "NYX1245 3:5")]
    [InlineData("F(@array = 1)", "NYX1245 3:3")]
    [InlineData("x.@Length", "NYX1245 3:3")]
    public void AnAtThatIsNotNeeded(string statement, string expected) => AssertStatementErrors(statement, expected);

    [Fact]
    public void AnAtWithoutANameIsABadCharacter() => AssertStatementErrors("let x = @ name", "NYX1001 3:9");

    // Keywords where a name belongs ----------------------------------------------------------------------------------

    [Theory]
    // Reported once, where the name is given.
    [InlineData("let match = R.Match(s)\nlet ok = match.Success\nF(match)\nmatch = x\nreturn match", "NYX1243 3:5")]
    [InlineData("let match = 1\nlet n = match + 1\nlet m = match\nlet o = match * 2 > 3", "NYX1243 3:5")]
    [InlineData("for in in xs {\n    F(in)\n}", "NYX1243 3:5")]
    [InlineData("let (then, b) = t", "NYX1243 3:6")]
    [InlineData("let f = func(match) = match.Length", "NYX1243 3:14")]
    [InlineData("let object = 1", "NYX1243 3:5")]
    // The names of other code are written with '@'.
    [InlineData("list.FindIndex(match = f)", "NYX1243 3:16")]
    [InlineData("list.FindIndex(match: f)", "NYX1243 3:16")]
    [InlineData("curve.AddPoint(p, out = h)", "NYX1243 3:19")]
    [InlineData("settings.match = 0.5", "NYX1243 3:10")]
    [InlineData("let x = settings.match", "NYX1243 3:18")]
    [InlineData("let x = new S() with (is = 1)", "NYX1243 3:23")]
    public void AKeywordAsAName(string statements, string expected) => AssertStatementErrors(statements, expected);

    [Fact]
    public void AKeywordAsANameSaysWhatToDo()
    {
        Assert.Equal(["NYX1243 3:5: 'match' is a keyword, so it can't be a name here; pick another."], MessagesOf(InMethod("let match = 1")));
        Assert.Equal(["NYX1243 3:16: 'match' is a keyword; to use it as the name of something, write '@match'."], MessagesOf(InMethod("list.FindIndex(match = f)")));
        Assert.Equal(
            ["NYX1243 2:25: 'match' is a keyword, so it can't be a name here; pick another, or write '@match' if the base class or the interface has that name."],
            MessagesOf("class C {\n    public func F(self, match: int) { }\n}\n"));
        // The parameter is written with '@', its use isn't.
        Assert.Equal(
            ["NYX1243 3:16: 'match' is a keyword; to use it as the name of something, write '@match'."],
            MessagesOf("class C {\n    public override func F(self, @match: int) -> int {\n        return match + 1\n    }\n}\n"));
    }

    [Theory]
    // Not meant as names: what is missing is the name.
    [InlineData("class C {\n    var static a: int = 1\n}", "NYX1101 2:9: Expected a name, found 'static'.")]
    [InlineData("class C {\n    abstract func F(self, int)\n}", "NYX1101 2:27: Expected a name, found 'int'.")]
    public void AKeywordInPlaceOfAName(string source, string expected) => Assert.Equal(expected, MessagesOf(source)[0]);

    [Theory]
    [InlineData("let x = a ?? return")]
    [InlineData("return -1")]
    [InlineData("match -x {\n    case 1 -> F()\n    case _ -> G()\n}")]
    [InlineData("let x = match (a) {\n    case 1 -> 1\n    case _ -> 2\n}")]
    [InlineData("while true {\n    break\n}")]
    public void KeywordsThatStayKeywords(string statement) => ParseClean(InMethod(statement));

    // Attributes, which come in M3 (roadmap) -------------------------------------------------------------------------

    [Theory]
    [InlineData("[Export]\nclass C {\n}", "NYX1246 1:1")]
    [InlineData("class C {\n    [Range(0, 10), Export]\n    public var a: int = 1\n}", "NYX1246 2:5")]
    [InlineData("class C {\n    [Export] public var a: int = 1\n}", "NYX1246 2:5")]
    [InlineData("class C {\n    @Export\n    var a: int = 1\n}", "NYX1246 2:5")]
    [InlineData("class C {\n    @Range(0, 10) var a: int = 1\n}", "NYX1246 2:5")]
    [InlineData("class C {\n    func F(self, [Range(0, 10)] a: int) { }\n}", "NYX1246 2:18")]
    [InlineData("class C {\n    func F(self, @Range(0, 10) a: int) { }\n}", "NYX1246 2:18")]
    [InlineData("enum E {\n    [Obsolete]\n    case A\n}", "NYX1246 2:5")]
    // 'flags enum' is written without one (ADR-0024).
    [InlineData("[Flags]\nenum E {\n    case A = 1\n}", "NYX1181 1:1")]
    public void AttributesAreNotSupportedYet(string source, string expected) => Assert.Equal([expected], DiagnosticsOf(source));

    [Fact]
    public void AnAttributeWithAnAtSaysItWillHaveBrackets() => Assert.Equal(
        "NYX1246 2:5: Attributes are not supported by the compiler yet; they will be written in brackets, as in '[Export]'.",
        Assert.Single(MessagesOf("class C {\n    @Export var a: int = 1\n}")));

    private static void AssertStatementErrors(string statements, params string[] expected) =>
        Assert.Equal(expected, DiagnosticsOf(InMethod(statements)));

    private static string[] MessagesOf(string source) =>
        [.. SyntaxTree.Parse(source, "test.nyxel").Diagnostics.Select(d => $"{Format(d)}: {d.Message}")];
}
