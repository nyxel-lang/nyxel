using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Named inits and the inits that call others (ADR-0008, ADR-0013, ADR-0027): <c>init FromPolar(...)</c> declared
/// beside the other members, created with <c>new Point.FromPolar(...)</c> and not inherited; <c>init self(...)</c>,
/// <c>init self.Name(...)</c> and <c>init super.Name(...)</c> as an init's first statement. <c>init super(...)</c>
/// without a name is in InheritanceTests; Programs/NamedInits.nyxel runs them.
/// </summary>
public class InitTests
{
    [Theory]
    // At most one init without a name; the named ones share the other members' names (ADR-0008).
    [InlineData("class C {\n    init() { }\n    init Small() { }\n    init Large() { }\n}", null)]
    [InlineData("class C {\n    init() { }\n    init() { }\n}", "NYX2033 3:5")]
    [InlineData("class C {\n    init Small() { }\n    init Small() { }\n}", "NYX2033 3:10")]
    [InlineData("class C {\n    init Small() { }\n    static func Small() { }\n}", "NYX2033 3:17")]
    [InlineData("class C {\n    var Small: int = 0\n    init Small() { }\n}", "NYX2033 3:10")]
    [InlineData("interface I {\n    init Small() { }\n}", "NYX2134 2:5")]
    [InlineData("extension List<int> {\n    init Small() { }\n}", "NYX2146 2:5")]
    // A named init keeps the implicit init away, so the fields without values are set by each init.
    [InlineData("class C {\n    let x: int\n    init Small() {\n        self.x = 1\n    }\n}", null)]
    [InlineData("class C {\n    let x: int\n    init Small() { }\n}", "NYX2050 3:10")]
    [InlineData("struct S {\n    let x: int\n    init Zero() {\n        self.x = 0\n    }\n}", null)]
    // Not inherited (ADR-0027): a derived class may have its own by the same name, nothing else by it.
    [InlineData("class A {\n    init Make() { }\n}\nclass B : A {\n    init Make() {\n        init super.Make()\n    }\n}", null)]
    [InlineData("class A {\n    init Make() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n    public func Make(self) { }\n}", "NYX2125 8:17")]
    [InlineData("class A {\n    public func Make(self) { }\n}\nclass B : A {\n    init Make() { }\n}", "NYX2125 5:10")]
    [InlineData("class A {\n    private init Make() { }\n    init() { }\n}\nclass B : A {\n    public func Make(self) { }\n}", null)]
    public void Declarations(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // new Type.Name(...) creates the value through the type's own named init.
    [InlineData("struct P {\n    let x: float\n    init Polar(r: float) {\n        self.x = r\n    }\n    static func F() -> P = new P.Polar(r = 2)\n}", null)]
    [InlineData("class Pool<T> {\n    init Sized(n: int) { }\n}\nclass C {\n    static func F() -> Pool<string> = new Pool<string>.Sized(n = 4)\n}", null)]
    [InlineData("class P {\n    init Polar(r: float) { }\n}\nclass C {\n    static func F() -> P = new P.Polar(x = 2)\n}", "NYX2015 5:40")]
    [InlineData("class P {\n    init Polar(r: float) { }\n}\nclass C {\n    static func F() -> P = new P.Cartesian()\n}", "NYX2152 5:34")]
    [InlineData("class P {\n    init Polar(r: float) { }\n    static func Origin() -> P = new P.Polar(r = 0)\n}\nclass C {\n    static func F() -> P = new P.Origin()\n}", "NYX2152 6:34")]
    // Only named inits: no 'new P()'.
    [InlineData("class P {\n    init Polar(r: float) { }\n}\nclass C {\n    static func F() -> P = new P()\n}", "NYX2152 5:32")]
    [InlineData("struct P {\n    init Polar(r: float) { }\n}\nclass C {\n    static func F() -> P = new P()\n}", "NYX2152 5:32")]
    // Not inherited (ADR-0027).
    [InlineData("class A {\n    init Make() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n    static func F() -> A = new B.Make()\n}", "NYX2152 8:34")]
    // Written without 'new': the message says to write it.
    [InlineData("class P {\n    init Polar(r: float) { }\n}\nclass C {\n    static func F() -> P = P.Polar(r = 2)\n}", "NYX2153 5:28")]
    [InlineData("class P {\n    init Polar(r: float) { }\n    static func F() -> P = Polar(r = 2)\n}", "NYX2153 3:28")]
    // Abstract classes aren't created, through a named init either.
    [InlineData("abstract class A {\n    init Make() { }\n}\nclass C {\n    static func F() -> A = new A.Make()\n}", "NYX2041 5:32")]
    // Private inits are for their own type; so are protected ones, for 'new' (C#'s CS0122).
    [InlineData("class A {\n    private init Make() { }\n    init() { }\n}\nclass C {\n    static func F() -> A = new A.Make()\n}", "NYX2044 6:32")]
    [InlineData("class A {\n    private init Make() { }\n    static func F() -> A = new A.Make()\n}", null)]
    [InlineData("class A {\n    protected init Make() { }\n    static func F() -> A = new A.Make()\n}", null)]
    [InlineData("class A {\n    protected init Make() { }\n    init() { }\n}\nclass B : A {\n    static func F() -> A = new A.Make()\n}", "NYX2044 6:32")]
    [InlineData("class A {\n    protected init(x: int) { }\n}\nclass B : A {\n    init() {\n        init super(x = 1)\n    }\n    static func F() -> A = new A(x = 1)\n}", "NYX2044 8:32")]
    public void Creation(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // init self(...) hands the value to another init of the type; the fields are its to set (ADR-0013).
    [InlineData("class C {\n    let x: int\n    init(x: int) {\n        self.x = x\n    }\n    init Small() {\n        init self(x = 1)\n    }\n}", null)]
    [InlineData("class C {\n    let x: int\n    init(x: int) {\n        self.x = x\n    }\n    init Small() {\n        init self(x = 1)\n    }\n    init Tiny() {\n        init self.Small()\n    }\n}", null)]
    [InlineData("struct S {\n    let x: int\n    init(x: int) {\n        self.x = x\n    }\n    init Zero() {\n        init self(x = 0)\n    }\n}", null)]
    [InlineData("class C {\n    let x: int\n    init(x: int) {\n        self.x = x\n    }\n    init Small() {\n        init self(x = 1)\n        self.x = 2\n    }\n}", null)]
    [InlineData("class C {\n    init Small() { }\n    init Tiny() {\n        init self.Little()\n    }\n}", "NYX2152 4:19")]
    [InlineData("class C {\n    init Small() { }\n    init Tiny() {\n        init self()\n    }\n}", "NYX2152 4:14")]
    [InlineData("class C {\n    init(x: int) { }\n    init Small() {\n        init self(y = 1)\n    }\n}", "NYX2015 4:19")]
    [InlineData("class C {\n    var y: int = 1\n    init(x: int) { }\n    init Small() {\n        init self(x = self.y)\n    }\n}", "NYX2137 5:23")]
    [InlineData("class C {\n    init(x: int) { }\n    init Small() {\n        let y = 1\n        init self(x = y)\n    }\n}", "NYX2136 5:9")]
    // An init that starts with 'init self(...)' calls no base init itself.
    [InlineData("class A {\n    init(x: int) { }\n}\nclass B : A {\n    init() {\n        init super(x = 1)\n    }\n    init Small() {\n        init self()\n    }\n}", null)]
    // Inits that hand the value round in a circle never build it (C#'s CS0516, CS0768).
    [InlineData("class C {\n    init() {\n        init self()\n    }\n}", "NYX2154 3:9")]
    [InlineData("class C {\n    init Small() {\n        init self.Small()\n    }\n}", "NYX2154 3:9")]
    public void SelfCalls(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Fact]
    public void ACircleIsReportedAtEachOfItsInits() =>
        Assert.Equal(
            ["NYX2154 3:9", "NYX2154 6:9"],
            DiagnosticsOf(Imported("class C {\n    init() {\n        init self.Small()\n    }\n    init Small() {\n        init self()\n    }\n    init Tiny() {\n        init self()\n    }\n}")).Select(d => Shift(d, -3)));

    [Theory]
    // init super.Name(...) builds the base part with the base class's named init.
    [InlineData("class A {\n    init Make(x: int) { }\n}\nclass B : A {\n    init() {\n        init super.Make(x = 1)\n    }\n}", null)]
    [InlineData("class A<T> {\n    init Make(x: T) { }\n}\nclass B : A<string> {\n    init() {\n        init super.Make(x = \"b\")\n    }\n}", null)]
    [InlineData("class A {\n    protected init Make() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n}", null)]
    [InlineData("class A {\n    private init Make() { }\n    init() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n}", "NYX2044 7:20")]
    [InlineData("class A {\n    init() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n}", "NYX2152 6:20")]
    [InlineData("class A {\n    init Make() { }\n}\nclass B : A {\n    init Make() {\n        init super.Make()\n    }\n}\nclass C : B {\n    init() {\n        init super.Make()\n    }\n}", null)]
    [InlineData("class A {\n    init Make() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n}\nclass C : B {\n    init() {\n        init super.Make()\n    }\n}", "NYX2152 11:20")]
    [InlineData("class A {\n    init Make() { }\n}\nclass B : A {\n    init() {\n        init super()\n    }\n}", "NYX2152 6:14")]
    [InlineData("class A {\n    init Make(x: int) { }\n}\nclass B : A {\n    var y: int = 1\n    init() {\n        init super.Make(x = self.y)\n    }\n}", "NYX2137 7:29")]
    [InlineData("struct S {\n    init() {\n        init super.Make()\n    }\n}", "NYX2138 3:14")]
    // Without 'init super...', the base class needs an init without arguments.
    [InlineData("class A {\n    init Make() { }\n}\nclass B : A {\n}", "NYX2135 4:7")]
    public void SuperCalls(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Fact]
    public void MessagesSayHowToWriteIt()
    {
        Assert.Equal(
            "'B' has no init named 'Make'; named inits aren't inherited (ADR-0027): give 'B' an 'init Make(...)' that starts with 'init super.Make(...)' to create one with 'A.Make'.",
            MessageOf("class A {\n    init Make() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n    static func F() -> A = new B.Make()\n}"));
        Assert.Equal(
            "'P' has no init named 'Origin'; 'P.Origin' is a function: call it without 'new'.",
            MessageOf("class P {\n    init() { }\n    static func Origin() -> P = new P()\n    static func F() -> P = new P.Origin()\n}"));
        Assert.Equal(
            "'P' has no init without a name; its inits have names, as in 'new P.Polar(...)'.",
            MessageOf("class P {\n    init Polar(r: float) { }\n    static func F() -> P = new P()\n}"));
        Assert.Equal(
            "'C' has no init without a name; its inits have names, as in 'init self.Small(...)'.",
            MessageOf("class C {\n    init Small() { }\n    init Tiny() {\n        init self()\n    }\n}"));
        Assert.Equal(
            "'B' has no init named 'Make'; named inits aren't inherited (ADR-0027), so only 'A' has one.",
            MessageOf("class A {\n    init Make() { }\n}\nclass B : A {\n    init() {\n        init super.Make()\n    }\n}\nclass C : B {\n    init() {\n        init super.Make()\n    }\n}"));
        Assert.Equal(
            "'P.Polar' is a named init; create a value with 'new P.Polar(...)'.",
            MessageOf("class P {\n    init Polar(r: float) { }\n    static func F() -> P = P.Polar(r = 2)\n}"));
        Assert.Equal(
            "'init' ends up calling itself through 'init self' (init -> init Small -> init); one of these inits has to build the value without handing it to another.",
            Compile(Imported("class C {\n    init() {\n        init self.Small()\n    }\n    init Small() {\n        init self()\n    }\n}")).GetDiagnostics()[0].Message);
        Assert.Equal(
            "'A' has no init without arguments for 'B' to call; give 'B' an init that starts with 'init super.Make(...)'.",
            MessageOf("class A {\n    init Make() { }\n}\nclass B : A {\n}"));
    }

    [Fact]
    public void CSharpCallsNamedInitsAsStaticMethods()
    {
        // C# sees a named init as a static method by its name (ADR-0008); its constructor is for derived classes.
        var nyxel = NyxelCompilation.Create("Lib",
        [
            NyxelSyntaxTree.Parse("""
                namespace Game

                public struct Point {
                    public let X: float

                    init(x: float) {
                        self.X = x
                    }

                    init Twice(x: float) {
                        init self(x = x * 2)
                    }
                }

                public class Projectile {
                    public let Power: int

                    init Homing(power: int) {
                        self.Power = power
                    }

                    private init Secret() {
                        self.Power = 0
                    }
                }
                """, "lib.nyxel"),
        ], References);
        using var image = new MemoryStream();
        var emitted = nyxel.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));

        var csharp = CSharpCompilation.Create("User",
            [CSharpSyntaxTree.ParseText("""
                using Game;
                static class User
                {
                    static float A() => Point.Twice(1).X;
                    static int B() => Projectile.Homing(3).Power;
                    static Projectile C() => Projectile.Secret();
                    static Projectile D() => new Projectile();
                }
                """, new CSharpParseOptions(LanguageVersion.Preview))],
            [.. References, MetadataReference.CreateFromImage(image.ToArray())],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = csharp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => (d.Id, d.Location.GetLineSpan().StartLinePosition.Line + 1)).ToList();
        // A private named init isn't there for other assemblies; nor is an init without a name, so no 'new Projectile()'.
        Assert.Equal([("CS0117", 6), ("CS1729", 7)], errors);
    }

    private static string Imported(string source) => "import System\nimport System.Collections.Generic\n\n" + source;

    private static string Shift(string diagnostic, int lines)
    {
        var parts = diagnostic.Split(' ');
        if (parts.Length < 2)
        {
            return diagnostic;
        }
        var position = parts[1].Split(':');
        return $"{parts[0]} {int.Parse(position[0], System.Globalization.CultureInfo.InvariantCulture) + lines}:{position[1]}";
    }

    private static string MessageOf(string source) => Assert.Single(Compile(Imported(source)).GetDiagnostics()).Message;
}
