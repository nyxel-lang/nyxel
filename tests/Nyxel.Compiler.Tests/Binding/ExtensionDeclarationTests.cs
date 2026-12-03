using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Nyxel's own extension blocks (ADR-0014, ADR-0031, ADR-0032, ADR-0054): what a block can declare, its names shared
/// with the namespace's other extensions of the type and kept apart from the type's own, <c>var self</c>, what its
/// bodies can do with <c>self</c>, and how callers find its members. Calls to them work as calls to C#'s extensions
/// (ExtensionTests); Programs/ExtensionBlocks.nyxel runs them.
/// </summary>
public class ExtensionDeclarationTests
{
    [Theory]
    // The block: only 'public' on it (ADR-0054 decision 1), for a type other assemblies see.
    [InlineData("static extension List<int> {\n}", "NYX2117 1:1")]
    [InlineData("class Enemy {\n}\npublic extension Enemy {\n}", "NYX2150 3:18")]
    [InlineData("class Enemy {\n}\npublic extension List<Enemy> {\n}", "NYX2150 3:18")]
    [InlineData("public class Enemy {\n}\npublic extension List<Enemy> {\n}\nextension Hidden {\n}\nclass Hidden {\n}", null)]
    [InlineData("public extension<T> List<T> {\n}", null)]
    // A forgotten <T> (ADR-0031): the message says where to declare it.
    [InlineData("extension List<T> {\n}", "NYX2151 1:16")]
    [InlineData("extension Dictionary<string, TValue> {\n}", "NYX2151 1:30")]
    [InlineData("extension T {\n}", "NYX2151 1:11")]
    [InlineData("extension List<Slime> {\n}", "NYX2004 1:16")]
    // Only functions and properties that compute their values.
    [InlineData("extension List<int> {\n    var cache: int = 0\n}", "NYX2146 2:5")]
    [InlineData("extension List<int> {\n    static let Limit: int = 3\n}", "NYX2146 2:5")]
    [InlineData("extension List<int> {\n    init() { }\n}", "NYX2146 2:5")]
    [InlineData("extension List<int> {\n    public property Total: int { get }\n}", "NYX2146 2:21")]
    [InlineData("extension List<int> {\n    public property Total: int {\n        get = 0\n    }\n    public static property Limit: int {\n        get = 3\n    }\n}", null)]
    // Members are private to the block or public; nothing is inherited.
    [InlineData("extension List<int> {\n    protected func F(self) { }\n}", "NYX2117 2:5")]
    [InlineData("extension List<int> {\n    public override func F(self) { }\n}", "NYX2117 2:12")]
    // var self is for a struct (ADR-0032 decision 2).
    [InlineData("class Enemy {\n}\nextension Enemy {\n    func Hit(var self) { }\n}", "NYX2147 4:14")]
    [InlineData("extension IDisposable {\n    func Hit(var self) { }\n}", "NYX2147 2:14")]
    [InlineData("extension<T> T {\n    func Hit(var self) { }\n}", "NYX2147 2:14")]
    [InlineData("extension<T: struct> T {\n    func Hit(var self) { }\n}\nextension int? {\n    func Hit(var self) { }\n}\nextension ConsoleColor {\n    func Hit(var self) { }\n}", null)]
    // A set on a struct isn't supported yet (ADR-0054): C# would set a copy.
    [InlineData("extension DateTime {\n    public property Day2: int {\n        get = 0\n        set(v) { }\n    }\n}", "NYX2001 4:9")]
    [InlineData("extension<T> T {\n    public property Day2: int {\n        get = 0\n        set(v) { }\n    }\n}", "NYX2001 4:9")]
    [InlineData("extension Exception {\n    public property Code: int {\n        get = self.HResult\n        set(v) { }\n    }\n}", null)]
    public void Declarations(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // A namespace's extensions of one type share their names, whatever its type arguments (ADR-0054 decision 2).
    [InlineData("extension List<int> {\n    func F(self) { }\n    func F(self) { }\n}", "NYX2148 3:10")]
    [InlineData("extension List<int> {\n    func F(self) { }\n}\nextension List<int> {\n    func F(self) { }\n}", "NYX2148 5:10")]
    [InlineData("extension<T> List<T> {\n    public func Total(self) -> int = 0\n}\nextension List<int> {\n    public func Total(self) -> int = 0\n}", "NYX2148 5:17")]
    [InlineData("extension List<int> {\n    public func Total(self) -> int = 0\n}\nextension List<string> {\n    public static func Total() -> int = 0\n}", "NYX2148 5:24")]
    [InlineData("extension List<int> {\n    func Total(self) -> int = 0\n    public property Total: int {\n        get = 0\n    }\n}", "NYX2148 3:21")]
    [InlineData("extension int {\n    func F(self) { }\n}\nextension int? {\n    func F(self) { }\n}", "NYX2148 5:10")]
    [InlineData("extension<T> T {\n    func F(self) { }\n}\nextension<U: struct> U {\n    func F(self) { }\n}", "NYX2148 5:10")]
    [InlineData("extension array<int> {\n    func F(self) { }\n}\nextension array<string> {\n    func F(self) { }\n}", "NYX2148 5:10")]
    // Other types are other names.
    [InlineData("extension List<int> {\n    func F(self) { }\n}\nextension Dictionary<int, int> {\n    func F(self) { }\n}\nextension array2d<int> {\n    func F(self) { }\n}\nextension array<int> {\n    func F(self) { }\n}", null)]
    // Not a name the extended type has (ADR-0054 decision 3): its own, inherited, object's, a constraint's, Nullable's.
    [InlineData("extension List<int> {\n    public func Add(self, a: int, b: int) { }\n}", "NYX2125 2:17")]
    [InlineData("extension List<int> {\n    public property Count: int {\n        get = 0\n    }\n}", "NYX2125 2:21")]
    [InlineData("extension List<int> {\n    func GetHashCode(self) -> int = 0\n}", "NYX2125 2:10")]
    [InlineData("extension IDisposable {\n    func ToString(self) -> string = \"\"\n}", "NYX2125 2:10")]
    [InlineData("extension<T: IComparable<T>> T {\n    func CompareTo(self) -> int = 0\n}", "NYX2125 2:10")]
    [InlineData("extension int? {\n    func HasValue(self) -> bool = false\n}", "NYX2125 2:10")]
    [InlineData("extension Math {\n    static func Max() -> int = 0\n}", "NYX2125 2:17")]
    [InlineData("extension ConsoleColor {\n    func Red(self) { }\n}", "NYX2125 2:10")]
    [InlineData("class Enemy {\n    public var Hp: int = 0\n    var armor: int = 0\n}\nextension Enemy {\n    func Hp(self) { }\n    func armor(self) { }\n}", "NYX2125 6:10")]
    // A Nyxel enum's functions go into the same C# class, private ones too.
    [InlineData("enum Element {\n    case Fire\n    func Weak(self) -> int = 0\n}\nextension Element {\n    func Weak(self) -> int = 1\n}", "NYX2125 6:10")]
    // No type takes the name of a class the compiler writes.
    [InlineData("extension List<int> {\n}\nclass ListExtensions {\n}", "NYX2149 3:7")]
    [InlineData("enum Element {\n    case Fire\n    func Weak(self) -> int = 0\n}\nclass ElementExtensions {\n}", "NYX2149 5:7")]
    [InlineData("enum Element {\n    case Fire\n}\nclass ElementExtensions {\n}", null)]
    public void Names(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Fact]
    public void ADuplicateInAnotherFileSaysWhere()
    {
        var compilation = NyxelCompilation.Create("Test",
        [
            NyxelSyntaxTree.Parse("namespace Game\n\nimport System.Numerics\n\nextension Vector3 {\n    func Helper(self) { }\n}\n", "/src/A.nyxel"),
            NyxelSyntaxTree.Parse("namespace Game\n\nimport System.Numerics\n\nextension Vector3 {\n    func Helper(self) { }\n}\n", "/src/B.nyxel"),
        ], References);
        var diagnostic = Assert.Single(compilation.GetDiagnostics());
        Assert.Equal("NYX2148 6:10", Format(diagnostic));
        Assert.Equal("/src/B.nyxel", diagnostic.Location.Text.Path);
        Assert.Contains("(line 6 of A.nyxel)", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("extensions of 'Vector3'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtensionsInOtherNamespacesKeepTheirNames()
    {
        var compilation = NyxelCompilation.Create("Test",
        [
            NyxelSyntaxTree.Parse("namespace Game.A\n\nextension int {\n    public func Twice(self) -> int = self * 2\n}\n", "a.nyxel"),
            NyxelSyntaxTree.Parse("namespace Game.B\n\nextension int {\n    public func Twice(self) -> int = self + self\n}\n", "b.nyxel"),
        ], References);
        Assert.Empty(compilation.GetDiagnostics());
    }

    [Theory]
    // self of a struct changes only in var self (ADR-0032 decision 2), and calls are checked as var self functions'.
    [InlineData("struct Cell {\n    public var X: int = 0\n}\nextension Cell {\n    func F(self) {\n        self.X = 1\n    }\n}", "NYX2081 6:9")]
    [InlineData("struct Cell {\n    public var X: int = 0\n}\nextension Cell {\n    func Set(var self) {\n        self.X = 1\n    }\n    func F(self) {\n        self.Set()\n    }\n}", "NYX2081 9:9")]
    [InlineData("struct Cell {\n    public var X: int = 0\n}\nextension Cell {\n    func Set(var self) {\n        self.X = 1\n        self.Set()\n    }\n}")]
    [InlineData("struct Cell {\n    public var X: int = 0\n}\nextension Cell {\n    public func Set(var self) { }\n}\nclass C {\n    static func F(cells: List<Cell>) {\n        let c = new Cell()\n        c.Set()\n        cells[0].Set()\n    }\n}", "NYX2081 10:9", "NYX2080 11:9")]
    [InlineData("class Enemy {\n    public var Hp: int = 0\n}\nextension Enemy {\n    func F(self) {\n        self.Hp = 1\n    }\n}")]
    // The 'ref' receiver of var self can't go into a lambda (C#'s CS1628); a copy can.
    [InlineData("struct Cell {\n    public var X: int = 0\n}\nextension Cell {\n    func F(var self) {\n        let get = func() = self.X\n    }\n}", "NYX2108 6:28")]
    [InlineData("struct Cell {\n    public var X: int = 0\n}\nextension Cell {\n    func F(self) {\n        let get = func() = self.X\n    }\n}")]
    // Only the type's public members (ADR-0014).
    [InlineData("class Enemy {\n    var hp: int = 0\n}\nextension Enemy {\n    func F(self) -> int = self.hp\n}", "NYX2044 5:32")]
    // A private member is for its own block.
    [InlineData("extension List<int> {\n    func Helper(self) -> int = 1\n    public func F(self) -> int = self.Helper()\n}")]
    [InlineData("extension List<int> {\n    func Helper(self) -> int = 1\n}\nextension List<int> {\n    public func F(self) -> int = 0\n}\nclass C {\n    static func G(list: List<int>) -> int = list.Helper()\n}", "NYX2007 8:50")]
    // self of a T? is checked before its members are used, and narrowed by the check.
    [InlineData("extension string? {\n    func F(self) -> int = self.Length\n}", "NYX2057 2:27")]
    [InlineData("extension string? {\n    func F(self) -> int {\n        if self == null {\n            return 0\n        }\n        return self.Length\n    }\n    func G(self) -> string = self ?? \"\"\n}")]
    [InlineData("extension<T> T {\n    func F(self) -> string = self.ToString()\n}", "NYX2057 2:30")]
    // The block's static members are written after the extended type.
    [InlineData("extension Vector2 {\n    static func Make() -> Vector2 = new Vector2(1, 2)\n    func F(self) -> Vector2 = Make()\n}", "NYX2003 3:31")]
    [InlineData("extension Vector2 {\n    static func Make() -> Vector2 = new Vector2(1, 2)\n    func F(self) -> Vector2 = Vector2.Make()\n}")]
    public void Bodies(string source, params string[] expected) =>
        Assert.Equal(expected, DiagnosticsOf("import System\nimport System.Collections.Generic\nimport System.Numerics\n\n" + source).Select(d => Shift(d, -4)));

    [Fact]
    public void StaticMembersAreWrittenAfterTheType() =>
        Assert.Contains("write 'Vector2.Make'", MessageOf("extension System.Numerics.Vector2 {\n    static func Make() -> System.Numerics.Vector2 = System.Numerics.Vector2.Zero\n    func F(self) -> System.Numerics.Vector2 = Make()\n}"), StringComparison.Ordinal);

    [Fact]
    public void TheForgottenTypeParameterIsWrittenOut() =>
        Assert.Contains("'extension<T> List<T>'", MessageOf("extension List<T> {\n}"), StringComparison.Ordinal);

    [Fact]
    public void AnExtensionInAnotherNamespaceSaysWhichImport()
    {
        var compilation = NyxelCompilation.Create("Test",
        [
            NyxelSyntaxTree.Parse("namespace Game.Util\n\nextension int {\n    public func Twice(self) -> int = self * 2\n    func Hidden(self) -> int = 0\n}\n", "util.nyxel"),
            NyxelSyntaxTree.Parse("namespace Game.Play\n\nclass C {\n    static func F() -> int = 3.Twice() + 3.Hidden()\n}\n", "play.nyxel"),
        ], References);
        Assert.Equal(["NYX2115 4:32", "NYX2007 4:44"], compilation.GetDiagnostics().Select(Format));
        Assert.Contains("add 'import Game.Util'", compilation.GetDiagnostics()[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    // The value converts to the extended type as for a C# extension (ADR-0051): no int to int?.
    [InlineData("extension int? {\n    public func OrZero(self) -> int = self ?? 0\n}\nclass C {\n    static func F(n: int) -> int = n.OrZero()\n}", "NYX2114 5:38")]
    [InlineData("extension int? {\n    public func OrZero(self) -> int = self ?? 0\n}\nclass C {\n    static func F(n: int?) -> int = n.OrZero()\n}", null)]
    // A string? takes an extension of string? without a check; one of string wants it checked.
    [InlineData("extension string {\n    public func Shout(self) -> string = self.ToUpperInvariant()\n}\nclass C {\n    static func F(s: string?) -> string = s.Shout()\n}", "NYX2057 5:43")]
    // The type arguments written are the function's own; the block's come from the value (ADR-0031).
    [InlineData("extension<T> List<T> {\n    public func Map<U>(self, convert: func(T) -> U) -> List<U> = new List<U>()\n}\nclass C {\n    static func F(list: List<int>) -> List<string> = list.Map<string>(func(n) = \"\")\n}", null)]
    [InlineData("extension<T> List<T> {\n    public func Map<U>(self, convert: func(T) -> U) -> List<U> = new List<U>()\n}\nclass C {\n    static func F(list: List<int>) -> List<string> = list.Map<int, string>(func(n) = \"\")\n}", "NYX2113 5:59")]
    // Constraints are the block's: List<Exception> isn't a List of comparable values.
    [InlineData("extension<T: IComparable<T>> List<T> {\n    public func Largest(self) -> T = self[0]\n}\nclass C {\n    static func F(list: List<Exception>) -> Exception = list.Largest()\n}", "NYX2112 5:57")]
    public void Calls(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Fact]
    public void PublicExtensionsAreForOtherAssemblies()
    {
        // A public extension's public members are public to C#; the rest are internal or private (ADR-0054 decision 1).
        var nyxel = NyxelCompilation.Create("Lib",
        [
            NyxelSyntaxTree.Parse("""
                namespace Game

                import System.Numerics

                public extension Vector3 {
                    public func Flat(self) -> Vector3 = new Vector3(self.X, 0, self.Z)
                    func Helper(self) -> float = self.X
                }

                extension Vector3 {
                    public func Up(self) -> Vector3 = new Vector3(0, self.Y, 0)
                }
                """, "lib.nyxel"),
        ], References);
        using var image = new MemoryStream();
        var emitted = nyxel.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));

        var csharp = CSharpCompilation.Create("User",
            [CSharpSyntaxTree.ParseText("""
                using Game;
                using System.Numerics;
                static class User
                {
                    static Vector3 A(Vector3 v) => v.Flat();
                    static Vector3 B(Vector3 v) => v.Up();
                    static float C(Vector3 v) => v.Helper();
                }
                """, new CSharpParseOptions(LanguageVersion.Preview))],
            [.. References, MetadataReference.CreateFromImage(image.ToArray())],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = csharp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => (d.Id, d.Location.GetLineSpan().StartLinePosition.Line + 1)).ToList();
        Assert.Equal([("CS1061", 6), ("CS1061", 7)], errors);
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
