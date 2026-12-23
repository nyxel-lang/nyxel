using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Names that are keywords in Nyxel and come from a C# library (ADR-0058): used with <c>@</c>, overridden and
/// implemented with <c>@</c>, and never given to something of the program's own.
/// </summary>
public class EscapedNameTests
{
    // An engine's API in the shapes found in Godot and Unity: _Input(event), AddPoint(position, in, out, index),
    // PanelSettings.match.
    private const string Library = """
        using System;
        namespace Lib
        {
            public class Node
            {
                public string Log = "";
                public virtual void _Input(string @event) => Log += "node:" + @event;
                public virtual bool _Set(string property, object value) => false;
                public virtual int @is(int @out) => @out;
                public virtual int @null => 1;
                public virtual int Skip(int _, int count) => _ + count;
            }
            public interface IPool<T>
            {
                int RemoveAll(Predicate<T> match);
                int then { get; }
            }
            public class Settings
            {
                public float match { get; set; } = 1;
                public int @while = 2;
            }
            public static class Curve
            {
                public static string AddPoint(int position, int @in = 0, int @out = 0, int index = -1) => $"{position} {@in} {@out} {index}";
            }
        }
        """;

    private static readonly Lazy<(MetadataReference Reference, byte[] Image)> LibraryAssembly = new(() =>
    {
        var compilation = CSharpCompilation.Create("EscapedLib", [CSharpSyntaxTree.ParseText(Library, new CSharpParseOptions(LanguageVersion.Preview))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return (MetadataReference.CreateFromImage(stream.ToArray()), stream.ToArray());
    });

    private static NyxelCompilation CompileWithLibrary(string source) =>
        NyxelCompilation.Create("EscapedTest", [NyxelSyntaxTree.Parse("import System\nimport Lib\n\n" + source, "test.nyxel")], [.. References, LibraryAssembly.Value.Reference]);

    /// <summary>What <c>static func Run() -> string</c> of class <c>P</c> returns.</summary>
    private static string Run(string source)
    {
        var compilation = CompileWithLibrary(source);
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + compilation.EmitCSharp());
        pe.Position = 0;
        var context = new AssemblyLoadContext("EscapedTest", isCollectible: true);
        try
        {
            context.LoadFromStream(new MemoryStream(LibraryAssembly.Value.Image));
            return (string)context.LoadFromStream(pe).GetType("P")!.GetMethod("Run")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static string[] MessagesOf(string source) => [.. CompileWithLibrary(source).GetDiagnostics().Select(d => $"{Format(d)}: {d.Message}")];

    [Fact]
    public void AnEnginesNamesAreOverriddenWithoutAt() => Assert.Equal("node:jump;jump True", Run("""
        class Player : Node {
            public override func _Input(self, event: string) {
                super._Input(event)
                self.Log += $";{event}"
            }
            public override func _Set(self, property: string, value: object) -> bool = property == "hp" and value is int
        }
        class P {
            public static func Run() -> string {
                let player = new Player()
                player._Input(event = "jump")
                return $"{player.Log} {player._Set(property = "hp", value = 3)}"
            }
        }
        """));

    [Fact]
    public void KeywordsAreOverriddenImplementedAndUsedWithAt() => Assert.Equal("7 5 1 4 | 0.5 9 | 1 0 3 -1", Run("""
        class Player : Node {
            public override func @is(self, @out: int) -> int = super.@is(@out) + @out + 1
            public override property @null: int { get = super.@null + 4 }
        }
        class Pool : IPool<int> {
            public func RemoveAll(self, @match: Predicate<int>) -> int = if @match(3) then 1 else 0
            public property @then: int { get = 4 }
        }
        class P {
            public static func Run() -> string {
                let player = new Player()
                let pool = new Pool()
                let settings = new Settings()
                settings.@match = 0.5
                settings.@while += 7
                let first = $"{player.@is(@out = 3)} {player.@null} {pool.RemoveAll(@match = func(x) = x > 2)} {pool.@then}"
                return $"{first} | {settings.@match} {settings.@while} | {Curve.AddPoint(1, @out = 3)}"
            }
        }
        """.Replace("if @match(3) then 1 else 0", "match @match(3) {\n        case true -> 1\n        case false -> 0\n    }", StringComparison.Ordinal)));

    [Fact]
    public void AParameterNamedUnderscoreIsWrittenWithAt() => Assert.Equal("12", Run("""
        class Player : Node {
            public override func Skip(self, @_: int, count: int) -> int = super.Skip(@_, count) + @_
        }
        class P {
            public static func Run() -> string = $"{new Player().Skip(@_ = 5, count = 2)}"
        }
        """));

    [Fact]
    public void ABaseClasssFunctionMayImplementTheInterface() => Assert.Empty(MessagesOf("""
        class A {
            public func RemoveAll(self, @match: Predicate<int>) -> int = 0
            public property @then: int { get = 4 }
        }
        class B : A, IPool<int> {
        }
        """));

    [Fact]
    public void ANameOfOnesOwnIsNotEscaped() => Assert.Equal(
        [
            "NYX2160 5:22: '@match' is only for a name the base class or an interface has given, and 'Count' overrides and implements nothing; pick another name.",
            "NYX2160 6:17: '@when' is only for a name the base class or an interface has given, and 'when' overrides and implements nothing; pick another name.",
            "NYX2160 7:21: '@is' is only for a name the base class or an interface has given, and 'is' overrides and implements nothing; pick another name.",
            "NYX2160 10:18: '@match' is only for a name the base class or an interface has given, and 'F' overrides and implements nothing; pick another name.",
        ],
        MessagesOf("""
            class C {
                func Count(self, @match: int) -> int = @match
                static func @when() -> int = 1
                public property @is: int { get = 1 }
            }
            interface I {
                func F(self, @match: int)
            }
            """));

    [Fact]
    public void SuggestedCodeIsEscaped()
    {
        Assert.Equal(
            ["NYX2123 5:36: Write the override as 'Node.is' is written (the parameter is named '@out'): 'public override func @is(self, @out: int) -> int'."],
            MessagesOf("class C : Node {\n    public override func @is(self, x: int) -> int = x\n}\n"));
        Assert.Equal(
            ["NYX2128 4:11: 'C' doesn't implement 'public func RemoveAll(self, @match: func(int) -> bool) -> int', 'public property @then: int { get }' of 'IPool<int>'."],
            MessagesOf("class C : IPool<int> {\n}\n").Select(m => m.Replace("Predicate<int>", "func(int) -> bool", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnImplementationThatDoesNotFitIsReportedOnce()
    {
        // Its '@match' is the interface's name all the same.
        var diagnostics = MessagesOf("class C : IPool<int> {\n    public func RemoveAll(self, @match: Predicate<string>) -> int = 0\n    public property @then: int { get = 4 }\n}\n");
        Assert.StartsWith("NYX2129", Assert.Single(diagnostics), StringComparison.Ordinal);
    }
}
