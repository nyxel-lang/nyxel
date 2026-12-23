using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Inheritance and interfaces (ADR-0008, ADR-0013, ADR-0015, ADR-0029, ADR-0052): base lists, the modifiers that say
/// how a member is inherited, overrides written as what they override, no member named like a base type's, abstract
/// members and interfaces implemented, <c>super</c> and <c>init super(...)</c>.
/// </summary>
[Collection(nameof(ConsoleCollection))]
public class InheritanceTests
{
    [Theory]
    // Modifiers on types: abstract and sealed are for classes (ADR-0008).
    [InlineData("abstract struct S {\n}", "NYX2117 1:1")]
    [InlineData("sealed interface I {\n}", "NYX2117 1:1")]
    [InlineData("abstract sealed class C {\n}", "NYX2117 1:10")]
    [InlineData("virtual class C {\n}", "NYX2117 1:1")]
    [InlineData("static class C {\n}", "NYX2001 1:1")]
    // The base list: a class's base class first, then interfaces; the others only interfaces.
    [InlineData("class A {\n}\nstruct S : A {\n}", "NYX2118 3:12")]
    [InlineData("interface I : Exception {\n}", "NYX2118 1:15")]
    [InlineData("sealed class A {\n}\nclass B : A {\n}", "NYX2118 3:11")]
    [InlineData("class C : String {\n}", "NYX2118 1:11")]
    [InlineData("class C : Math {\n}", "NYX2118 1:11")]
    [InlineData("class C : int {\n}", "NYX2118 1:11")]
    [InlineData("class C : Enum {\n}", "NYX2118 1:11")]
    [InlineData("class A {\n}\nclass B : IDisposable, A {\n    public func Dispose(self) { }\n}", "NYX2118 3:24")]
    [InlineData("class A {\n}\nclass B {\n}\nclass C : A, B {\n}", "NYX2118 5:14")]
    [InlineData("public class C : Hidden {\n}\nclass Hidden {\n}", "NYX2118 1:18")]
    [InlineData("class A : B {\n}\nclass B : A {\n}", "NYX2119 1:11")]
    [InlineData("interface I : J {\n}\ninterface J : I {\n}", "NYX2119 1:15")]
    [InlineData("class C : IDisposable, IDisposable {\n    public func Dispose(self) { }\n}", "NYX2120 1:24")]
    // Modifiers on members, as in C#.
    [InlineData("class C {\n    virtual func F(self) { }\n}", "NYX2133 2:5")]
    [InlineData("class C {\n    public abstract func F(self)\n}", "NYX2132 2:12")]
    [InlineData("abstract class C {\n    public abstract func F(self) { }\n}", "NYX2131 2:26")]
    [InlineData("abstract class C {\n    public abstract property P: int = 1 { get }\n}", "NYX2131 2:37")]
    [InlineData("abstract class C {\n    public abstract property P: int { get }\n    protected abstract func F(self) -> int\n}", null)]
    [InlineData("class C {\n    public func F(self)\n}", "NYX2130 2:17")]
    [InlineData("struct S {\n    public virtual func F(self) { }\n}", "NYX2117 2:12")]
    [InlineData("class C {\n    public sealed func F(self) { }\n}", "NYX2117 2:12")]
    [InlineData("class C {\n    public virtual var x: int = 0\n}", "NYX2117 2:12")]
    [InlineData("class C {\n    public static virtual func F() { }\n}", "NYX2117 2:19")]
    [InlineData("sealed class C {\n    public virtual func F(self) { }\n}", "NYX2117 2:12")]
    [InlineData("class C {\n    public virtual override func ToString(self) -> string = \"c\"\n}", "NYX2117 2:12")]
    // An interface's members are public and have no bodies (ADR-0052 decision 4).
    [InlineData("interface I {\n    public func F(self)\n}", "NYX2117 2:5")]
    [InlineData("interface I {\n    func F(self) { }\n}", "NYX2001 2:10")]
    [InlineData("interface I {\n    static func F()\n}", "NYX2001 2:5")]
    [InlineData("interface I {\n    init() { }\n}", "NYX2134 2:5")]
    [InlineData("interface I {\n    property P: int = 0 { get }\n}", "NYX2134 2:21")]
    [InlineData("interface I {\n    property P: int { get }\n    func Tick(var self, dt: float)\n}\ninterface J : I {\n    func Reset(self)\n}", null)]
    public void Declarations(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // An override overrides something overridable, written as it is (ADR-0052 decisions 1 and 2).
    [InlineData("class A {\n    public func F(self) { }\n}\nclass B : A {\n    public override func F(self) { }\n}", "NYX2122 5:26")]
    [InlineData("class A {\n}\nclass B : A {\n    public override func F(self) { }\n}", "NYX2121 4:26")]
    [InlineData("class A {\n    public var F: int = 0\n}\nclass B : A {\n    public override func F(self) { }\n}", "NYX2122 5:26")]
    [InlineData("class A {\n    public virtual func F(self, x: int) { }\n}\nclass B : A {\n    public override func F(self, y: int) { }\n}", "NYX2123 5:34")]
    [InlineData("class A {\n    public virtual func F(self, x: int) { }\n}\nclass B : A {\n    public override func F(self, x: long) { }\n}", "NYX2123 5:26")]
    [InlineData("class A {\n    public virtual func F(self, s: string) { }\n}\nclass B : A {\n    public override func F(self, s: string?) { }\n}", "NYX2123 5:37")]
    [InlineData("class A {\n    public virtual func F(self) -> string? = null\n}\nclass B : A {\n    public override func F(self) -> string = \"b\"\n}", null)]
    [InlineData("class A {\n    public virtual func F(self) -> string = \"a\"\n}\nclass B : A {\n    public override func F(self) -> string? = null\n}", "NYX2123 5:37")]
    [InlineData("class A {\n    public virtual func F(self) -> int? = null\n}\nclass B : A {\n    public override func F(self) -> int = 1\n}", "NYX2123 5:37")]
    [InlineData("class A {\n    public virtual func F(self, critical: bool = false) { }\n}\nclass B : A {\n    public override func F(self, critical: bool) { }\n}", "NYX2123 5:34")]
    [InlineData("class A {\n    public virtual func F(self, critical: bool = false) { }\n}\nclass B : A {\n    public override func F(self, critical: bool = true) { }\n}", "NYX2123 5:49")]
    [InlineData("class A {\n    public virtual func F(self, critical: bool) { }\n}\nclass B : A {\n    public override func F(self, critical: bool = false) { }\n}", "NYX2123 5:49")]
    [InlineData("class A {\n    public virtual func F(self, critical: bool = false) { }\n}\nclass B : A {\n    public override func F(self, critical: bool = false) { }\n}", null)]
    [InlineData("class A {\n    protected virtual func F(self) { }\n}\nclass B : A {\n    public override func F(self) { }\n}", "NYX2124 5:26")]
    [InlineData("class A {\n    public virtual func F(self) { }\n}\nclass B : A {\n    public sealed override func F(self) { }\n}\nclass C : B {\n    public override func F(self) { }\n}", "NYX2122 8:26")]
    [InlineData("class A {\n    public virtual property P: int { get = 1 }\n}\nclass B : A {\n    public override property P: int { get = 2 }\n}", null)]
    [InlineData("class A {\n    public virtual property P: int { get = 1 }\n}\nclass B : A {\n    public override property P: int = 2 { get\n        set }\n}", "NYX2123 5:30")]
    [InlineData("class A {\n    public virtual property P: string? { get = null }\n}\nclass B : A {\n    public override property P: string { get = \"b\" }\n}", null)]
    [InlineData("class C {\n    public override func ToString(self) -> string = \"c\"\n    public override func GetHashCode(self) -> int = 1\n    public override func Equals(self, obj: object?) -> bool = false\n}", null)]
    [InlineData("class C {\n    public override func Equals(self, other: object) -> bool = false\n}", "NYX2123 2:46")]
    // No member takes a name a base type's member has, without 'override' (ADR-0052 decision 3).
    [InlineData("class A {\n    public virtual func F(self) { }\n}\nclass B : A {\n    public func F(self) { }\n}", "NYX2126 5:17")]
    [InlineData("class A {\n    public func F(self) { }\n}\nclass B : A {\n    public func F(self, x: int) { }\n}", "NYX2125 5:17")]
    [InlineData("class A {\n    public var x: int = 0\n}\nclass B : A {\n    var x: int = 0\n}", "NYX2125 5:9")]
    [InlineData("class A {\n    protected static func Make() { }\n}\nclass B : A {\n    static func Make() { }\n}", "NYX2125 5:17")]
    [InlineData("class A {\n    var x: int = 0\n    func F(self) { }\n}\nclass B : A {\n    var x: int = 0\n    func F(self) { }\n}", null)]
    [InlineData("class C {\n    public func ToString(self) -> string = \"c\"\n}", "NYX2126 2:17")]
    [InlineData("class C {\n    public func GetType(self) -> int = 1\n}", "NYX2125 2:17")]
    [InlineData("struct S {\n    var Equals: int = 0\n}", "NYX2125 2:9")]
    [InlineData("interface I {\n    func F(self)\n}\ninterface J : I {\n    func F(self)\n}", "NYX2125 5:10")]
    // Abstract members are overridden (C#'s CS0534).
    [InlineData("abstract class A {\n    public abstract func F(self)\n}\nclass B : A {\n}", "NYX2127 4:7")]
    [InlineData("abstract class A {\n    public abstract func F(self)\n}\nabstract class B : A {\n}\nclass C : B {\n    public override func F(self) { }\n}", null)]
    [InlineData("abstract class A {\n    public abstract property P: int { get }\n}\nclass B : A {\n    public override property P: int = 1 { get }\n}", null)]
    [InlineData("abstract class A {\n    public abstract func F(self)\n}\nclass B : A {\n    public func F(self) { }\n}", "NYX2126 5:17")]
    public void Overrides(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // Every member of the interfaces, public, written as the interface writes it (ADR-0052).
    [InlineData("interface I {\n    func F(self)\n}\nclass C : I {\n}", "NYX2128 4:11")]
    [InlineData("interface I {\n    func F(self)\n}\nclass C : I {\n    func F(self) { }\n}", "NYX2129 5:10")]
    [InlineData("interface I {\n    func F(self, x: int)\n}\nclass C : I {\n    public func F(self, y: int) { }\n}", "NYX2129 5:25")]
    [InlineData("interface I {\n    func F(self, x: int = 1)\n}\nclass C : I {\n    public func F(self, x: int) { }\n}", "NYX2129 5:25")]
    [InlineData("interface I {\n    func F(self) -> string?\n}\nclass C : I {\n    public func F(self) -> string = \"c\"\n}", null)]
    [InlineData("interface I {\n    func F(self)\n}\nstruct S : I {\n    var x: int = 0\n    public func F(var self) {\n        self.x = 1\n    }\n}", "NYX2129 6:17")]
    [InlineData("interface I {\n    func F(var self)\n}\nstruct S : I {\n    var x: int = 0\n    public func F(var self) {\n        self.x = 1\n    }\n}", null)]
    [InlineData("interface I {\n    func F(var self)\n}\nclass C : I {\n    var x: int = 0\n    public func F(self) {\n        self.x = 1\n    }\n}", null)]
    [InlineData("interface I {\n    property P: int {\n        get\n        set\n    }\n}\nclass C : I {\n    public property P: int = 0 { get }\n}", "NYX2129 8:21")]
    [InlineData("interface I {\n    property P: int { get }\n}\nclass C : I {\n    public property P: int = 0 {\n        get\n        private set\n    }\n}", null)]
    [InlineData("interface I {\n    func F(self)\n}\nclass A {\n    public func F(self) { }\n}\nclass B : A, I {\n}", null)]
    [InlineData("interface I {\n    func F(self)\n}\ninterface J : I {\n}\nclass C : J {\n    public func F(self) { }\n}", null)]
    [InlineData("class C : IComparable<C> {\n    public func CompareTo(self, other: C?) -> int = 0\n}", null)]
    [InlineData("class C : IComparable<C> {\n    public func CompareTo(self, other: C) -> int = 0\n}", "NYX2129 2:40")]
    // A function that implements an interface keeps its name beside a base type's (ADR-0011).
    [InlineData("class C : IEquatable<C> {\n    public func Equals(self, other: C?) -> bool = true\n}", null)]
    [InlineData("struct enum E : IDisposable {\n    case A(X: int)\n    case B\n\n    public func Dispose(self) { }\n}", null)]
    [InlineData("class C : IDisposable, INotifyPropertyChanged {\n    public func Dispose(self) { }\n}", "NYX2001 1:24")]
    public void Interfaces(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // init super(...) builds the base part; without it the base type's init without arguments (ADR-0013).
    [InlineData("class A {\n    init(x: int) { }\n}\nclass B : A {\n}", "NYX2135 4:7")]
    [InlineData("class A {\n    init(x: int) { }\n}\nclass B : A {\n    init() { }\n}", "NYX2135 5:5")]
    [InlineData("class A {\n    init(x: int) { }\n}\nclass B : A {\n    init() {\n        init super(x = 1)\n    }\n}", null)]
    [InlineData("class A {\n    init(x: int = 0) { }\n}\nclass B : A {\n}", null)]
    [InlineData("abstract class A {\n    protected init(x: int) { }\n}\nclass B : A {\n    init() {\n        init super(x = 1)\n    }\n}", null)]
    [InlineData("class A {\n    private init() { }\n}\nclass B : A {\n}", "NYX2135 4:7")]
    [InlineData("class A {\n    init(x: int) { }\n}\nclass B : A {\n    init() {\n        let y = 1\n        init super(x = y)\n    }\n}", "NYX2136 7:9")]
    [InlineData("class A {\n    init(x: int) { }\n}\nclass B : A {\n    var y: int = 1\n    init() {\n        init super(x = self.y)\n    }\n}", "NYX2137 7:24")]
    [InlineData("class A {\n    public func G(self) -> int = 1\n    init(x: int) { }\n}\nclass B : A {\n    init() {\n        init super(x = super.G())\n    }\n}", "NYX2137 7:24")]
    [InlineData("class A {\n    init(x: int) { }\n}\nclass B : A {\n    init() {\n        init super(y = 1)\n    }\n}", "NYX2015 6:20")]
    [InlineData("struct S {\n    init() {\n        init super()\n    }\n}", "NYX2138 3:14")]
    [InlineData("class C {\n    func F(self) {\n        init super()\n    }\n}", "NYX2136 3:9")]
    // super. uses the base type's members; not alone, not without self, not an abstract one.
    [InlineData("class C {\n    func F(self) {\n        let s = super\n    }\n}", "NYX2138 3:17")]
    [InlineData("class C {\n    static func F() -> string = super.ToString()\n}", "NYX2138 2:33")]
    [InlineData("abstract class A {\n    public abstract func F(self)\n}\nclass B : A {\n    public override func F(self) {\n        super.F()\n    }\n}", "NYX2139 6:15")]
    [InlineData("class A {\n    public virtual func F(self) -> int = 1\n}\nclass B : A {\n    public override func F(self) -> int = super.F() + 1\n}", null)]
    // C#'s rule for protected instance members (CS1540).
    [InlineData("class A {\n    protected var x: int = 0\n}\nclass B : A {\n    func F(self, a: A) -> int = a.x\n}", "NYX2140 5:35")]
    [InlineData("class A {\n    protected var x: int = 0\n}\nclass B : A {\n    func F(self, b: B) -> int = b.x + self.x + super.x\n}", null)]
    [InlineData("class A {\n    protected func G(self) { }\n}\nclass B : A {\n    func F(self, a: A) {\n        a.G()\n    }\n}", "NYX2140 6:11")]
    // Abstract classes and interfaces aren't created.
    [InlineData("abstract class A {\n}\nclass B {\n    static func F() {\n        let a = new A()\n    }\n}", "NYX2041 5:21")]
    [InlineData("interface I {\n}\nclass B {\n    static func F() {\n        let a = new I()\n    }\n}", "NYX2041 5:21")]
    public void Bodies(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Fact]
    public void MessagesSayHowToWriteIt()
    {
        Assert.Equal(
            "Write the override as 'A.F' is written ('critical' has the default value 'false'): 'public override func F(self, critical: bool = false)'.",
            MessageOf("class A {\n    public virtual func F(self, critical: bool = false) { }\n}\nclass B : A {\n    public override func F(self, critical: bool) { }\n}"));
        Assert.Equal(
            "'A.Update' can be overridden: to override it write 'protected override func Update'; otherwise give this one another name.",
            MessageOf("class A {\n    protected virtual func Update(self) { }\n}\nclass B : A {\n    protected func Update(self) { }\n}"));
        Assert.Equal(
            "'C' doesn't implement 'public func Describe(self) -> string', 'public property Name: string { get }' of 'I'.",
            MessageOf("interface I {\n    func Describe(self) -> string\n    property Name: string { get }\n}\nclass C : I {\n}"));
        Assert.Equal(
            "'B' must override 'public override func F(self, x: int)', or be 'abstract'.",
            MessageOf("abstract class A {\n    public abstract func F(self, x: int)\n}\nclass B : A {\n}"));
        Assert.Equal(
            "'A' has no init without arguments for 'B' to call; start this init with 'init super(...)'.",
            MessageOf("class A {\n    init(x: int) { }\n}\nclass B : A {\n    init() { }\n}"));
    }

    [Theory]
    // .NET's virtual functions: overloads overridden one by one (ADR-0011), the defaults and the 'protected' copied.
    [InlineData("class C : Base {\n    public override func Add(self, x: int) { }\n    public override func Add(self, s: string) { }\n}", null)]
    [InlineData("class C : Base {\n    public override func Add(self, y: int) { }\n}", "NYX2123 2:36")]
    [InlineData("class C : Base {\n    public override func Title(self) -> string = \"c\"\n}", null)]
    [InlineData("class C : Base {\n    public func Plain(self) { }\n}", "NYX2125 2:17")]
    [InlineData("class C : Base {\n    public func Add(self, x: int) { }\n}", "NYX2126 2:17")]
    [InlineData("class C : Shape {\n    public override func Area(self) -> double = 1\n    protected override func OnHit(self, amount: int) { }\n}", "NYX2123 3:41")]
    [InlineData("class C : Shape {\n    public override func Area(self) -> double = 1\n    public override func OnHit(self, amount: int = 1) { }\n}", "NYX2124 3:26")]
    [InlineData("class C : Shape {\n}", "NYX2127 1:7")]
    [InlineData("class C : IHasEvent {\n}", "NYX2001 1:11")]
    public void DotNetBaseTypes(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], LibraryDiagnostics(source));

    /// <summary>
    /// A Nyxel class that derives from a C# one, compiled and run with it: the C# code calls the overrides, which
    /// call back with <c>super</c>.
    /// </summary>
    [Fact]
    public void OverridesRunFromCSharp()
    {
        var output = Run("""
            class Square : Shape {
                let side: double

                init(side: double) {
                    init super(name = "square")
                    self.side = side
                }

                public override property Kind: string {
                    get = $"big {super.Kind}"
                }

                public override func Area(self) -> double = self.side * self.side

                protected override func OnHit(self, amount: int = 1) {
                    Console.WriteLine($"hit {amount}")
                }
            }

            class Program {
                static func Main() {
                    let s = new Square(side = 3)
                    Console.WriteLine(s.Describe())
                    s.Hit()
                    let shapes = new List<Shape>()
                    shapes.Add(s)
                    Console.WriteLine(shapes[0].Area())
                }
            }
            """);
        Assert.Equal("big square square: 9\nhit 1\n9\n", output);
    }

    /// <summary>C# base types and interfaces whose rules the tests above need.</summary>
    private const string Library = """
        #nullable enable
        using System;
        namespace Lib
        {
            public abstract class Shape
            {
                private readonly string name;
                protected Shape() : this("shape") { }
                protected Shape(string name) { this.name = name; }
                public abstract double Area();
                public virtual string Kind => name;
                protected virtual void OnHit(int amount = 1) { }
                public string Describe() => $"{Kind} {name}: {Area()}";
                public void Hit() => OnHit();
            }
            public class Base
            {
                public virtual void Add(int x) { }
                public virtual void Add(string s) { }
                public void Plain() { }
                public virtual string? Title() => null;
            }
            public interface IHasEvent
            {
                event Action Changed;
            }
        }
        """;

    private static readonly Lazy<(MetadataReference Reference, byte[] Image)> LibraryAssembly = new(() =>
    {
        var compilation = CSharpCompilation.Create("InheritanceLib", [CSharpSyntaxTree.ParseText(Library, new CSharpParseOptions(LanguageVersion.Preview))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return (MetadataReference.CreateFromImage(stream.ToArray()), stream.ToArray());
    });

    /// <summary>The source with <c>System</c>, its collections and <c>System.ComponentModel</c> imported: three lines before it.</summary>
    private static string Imported(string source) => "import System\nimport System.ComponentModel\n\n" + source;

    private static string Shift(string diagnostic, int lines)
    {
        var parts = diagnostic.Split(' ', ':');
        return parts.Length < 3 ? diagnostic : $"{parts[0]} {int.Parse(parts[1], CultureInfo.InvariantCulture) + lines}:{parts[2]}";
    }

    private static string MessageOf(string source) => Assert.Single(Compile(Imported(source)).GetDiagnostics()).Message;

    private static string[] LibraryDiagnostics(string source)
    {
        var text = "import System\nimport Lib\n\n" + source;
        var compilation = NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(text, "test.nyxel")], [.. References, LibraryAssembly.Value.Reference]);
        return [.. compilation.GetDiagnostics().Select(Format).Select(d => Shift(d, -3))];
    }

    /// <summary>A program compiled with the library, run in a collectible load context, and what it printed.</summary>
    private static string Run(string source)
    {
        var text = "import System\nimport System.Collections.Generic\nimport Lib\n\n" + source;
        var compilation = NyxelCompilation.Create("InheritanceRun", [NyxelSyntaxTree.Parse(text, "test.nyxel")], [.. References, LibraryAssembly.Value.Reference], OutputKind.ConsoleApplication);
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe, null);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + compilation.EmitCSharp());
        pe.Position = 0;

        var context = new AssemblyLoadContext("InheritanceRun", isCollectible: true);
        var output = new StringWriter();
        var original = Console.Out;
        var culture = CultureInfo.CurrentCulture;
        try
        {
            context.LoadFromStream(new MemoryStream(LibraryAssembly.Value.Image));
            var entryPoint = context.LoadFromStream(pe).EntryPoint!;
            Console.SetOut(output);
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            entryPoint.Invoke(null, entryPoint.GetParameters().Length == 0 ? [] : [Array.Empty<string>()]);
        }
        catch (TargetInvocationException e) when (e.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
        finally
        {
            Console.SetOut(original);
            CultureInfo.CurrentCulture = culture;
            context.Unload();
        }
        return output.ToString().ReplaceLineEndings("\n");
    }
}
