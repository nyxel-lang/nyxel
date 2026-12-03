using Microsoft.CodeAnalysis;
using Nyxel.Compiler.Binding;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Nyxel's own generic types and functions (ADR-0012, ADR-0031, ADR-0053): type parameters and their constraints
/// with C#'s rules, <c>T?</c> only with <c>class</c> or <c>struct</c>, the constraints of the types written, overrides
/// and implementations that copy the type parameters, and what the body of generic code can do with a <c>T</c>.
/// </summary>
public class GenericDeclarationTests
{
    [Theory]
    // Names: once in a list, not the owner's, not one of an outer list (ADR-0053 decision 3), not a parameter's (ADR-0035).
    [InlineData("class Box<T, T> {\n}", "NYX2142 1:14")]
    [InlineData("class Box<Box> {\n}", "NYX2142 1:11")]
    [InlineData("class Box<T> {\n    func Put<T>(self, item: T) { }\n}", "NYX2142 2:14")]
    [InlineData("class C {\n    static func F<T>(T: int) { }\n}", "NYX2142 2:22")]
    [InlineData("class C {\n    static func F<F>() { }\n}", "NYX2142 2:19")]
    [InlineData("class Box<T> {\n}\nclass Box {\n}", "NYX2032 3:7")]
    // Constraints, as in C#: one of class, struct, unmanaged, notnull or a base class first; new() last.
    [InlineData("class C<T: struct and new()> {\n}", "NYX2144 1:23")]
    [InlineData("class C<T: IDisposable and class> {\n}", "NYX2144 1:28")]
    [InlineData("class C<T: IDisposable and Exception> {\n}", "NYX2144 1:28")]
    [InlineData("class C<T: class and notnull> {\n}", "NYX2144 1:22")]
    [InlineData("class C<T: new() and IDisposable> {\n}", "NYX2144 1:12")]
    [InlineData("class C<T: Exception and Exception> {\n}", "NYX2144 1:26")]
    [InlineData("class C<T: T> {\n}", "NYX2144 1:12")]
    [InlineData("class C<T: U, U: T> {\n}", "NYX2144 1:12")]
    [InlineData("class C<T: struct, U: T> {\n}", "NYX2144 1:23")]
    [InlineData("class C<T: class, U: struct and T> {\n}", "NYX2144 1:19")]
    [InlineData("class C<T: int> {\n}", "NYX2144 1:12")]
    [InlineData("class C<T: String> {\n}", "NYX2144 1:12")]
    [InlineData("class C<T: object> {\n}", "NYX2144 1:12")]
    [InlineData("class C<T: IDisposable?> {\n}", "NYX2144 1:12")]
    [InlineData("public class C<T: Hidden> {\n}\nclass Hidden {\n}", "NYX2144 1:19")]
    [InlineData("class C<T: class and IDisposable and new(), U: notnull, V: unmanaged, W: Exception and IComparable<W>, X: T> {\n}", null)]
    [InlineData("class C {\n    static func F<T: struct, U: IComparable<T>>() { }\n}", null)]
    // T? says what null is (ADR-0031 decision 1).
    [InlineData("class C<T> {\n    func F(self, x: T?) { }\n}", "NYX2143 2:21")]
    [InlineData("class C<T: notnull> {\n    func F(self, x: T?) { }\n}", "NYX2143 2:21")]
    [InlineData("class C<T: IDisposable> {\n    func F(self, x: T?) { }\n}", "NYX2143 2:21")]
    [InlineData("class C {\n    static func F<T>() -> T? {\n    }\n}", "NYX2143 2:27")]
    [InlineData("class C<T: class> {\n    func F(self, x: T?) { }\n}", null)]
    [InlineData("class C<T: struct> {\n    func F(self, x: T?) { }\n}", null)]
    [InlineData("class C<T: Exception> {\n    func F(self, x: T?) { }\n}", null)]
    [InlineData("class C<T: class, U: T> {\n    func F(self, x: U?) { }\n}", null)]
    // The base list.
    [InlineData("class Box<T> : T {\n}", "NYX2118 1:16")]
    [InlineData("class Box<T> : IComparable<Box<T>> {\n    public func CompareTo(self, other: Box<T>?) -> int = 0\n}", null)]
    [InlineData("struct S<T> {\n    let inner: S<int>? = null\n}", "NYX2079 2:9")]
    public void Declarations(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // A generic type written with its arguments satisfies its constraints, wherever it is written.
    [InlineData("class Pool<T: class> {\n}\nclass C {\n    let p: Pool<int>? = null\n}", "NYX2112 4:12")]
    [InlineData("class Pool<T: class> {\n}\nclass C : List<Pool<int>> {\n}", "NYX2112 3:16")]
    // U: Pool<U> makes U a class, as in C#.
    [InlineData("class Pool<T: class> {\n}\nclass C<U: Pool<U>> {\n}", null)]
    [InlineData("class Pool<T: class> {\n}\nclass C<U> {\n    let p: Pool<U>? = null\n}", "NYX2112 4:12")]
    [InlineData("class Pool<T: class> {\n}\nclass C<U: class> {\n    let p: Pool<U>? = null\n}", null)]
    [InlineData("class Pool<T: class> {\n}\nclass C {\n    static func F<U>(p: Pool<U>) { }\n}", "NYX2112 4:25")]
    [InlineData("class Node<T: IComparable<T>> {\n}\nclass C {\n    let n: Node<int>? = null\n    let m: Node<Exception>? = null\n}", "NYX2112 5:12")]
    // notnull, and a T that may be null (ADR-0031).
    [InlineData("class Keyed<K: notnull> {\n}\nclass C<U> {\n    let p: Keyed<U>? = null\n}", "NYX2112 4:12")]
    [InlineData("class Keyed<K: notnull> {\n}\nclass C {\n    let p: Keyed<string?>? = null\n}", "NYX2112 4:12")]
    [InlineData("class Keyed<K: notnull> {\n}\nclass C<U: notnull> {\n    let p: Keyed<U>? = null\n    let d: Dictionary<U, int>? = null\n}", null)]
    [InlineData("class C<U> {\n    let d: Dictionary<U, int>? = null\n}", "NYX2112 2:12")]
    // new() takes the types Nyxel can write new X() for (ADR-0053 decision 2).
    [InlineData("class Made<T: new()> {\n}\nstruct Hp {\n    let v: int\n    init(v: int) {\n        self.v = v\n    }\n}\nclass C {\n    let m: Made<Hp>? = null\n}", "NYX2112 10:12")]
    [InlineData("class Made<T: new()> {\n}\nstruct Cell {\n    var x: int = 0\n}\nclass C {\n    let m: Made<Cell>? = null\n    let n: Made<Made<int>>? = null\n    let o: Made<List<int>>? = null\n}", null)]
    [InlineData("class Made<T: new()> {\n}\nclass C {\n    let m: Made<ConsoleColor>? = null\n}", "NYX2112 4:12")]
    [InlineData("class Made<T: new()> {\n}\nclass C {\n    let m: Made<Exception?>? = null\n}", "NYX2112 4:12")]
    [InlineData("class Made<T: new()> {\n}\nclass Wrap<U: struct> {\n    let m: Made<U>? = null\n}", "NYX2112 4:12")]
    [InlineData("class Made<T: new()> {\n}\nclass Wrap<U: new()> {\n    let m: Made<U>? = null\n}", null)]
    [InlineData("class Made<T: new()> {\n}\nclass Hp {\n    init(v: int) { }\n}\nclass C {\n    let m: Made<Hp>? = null\n}", "NYX2112 7:12")]
    // The number of type arguments (ADR-0053 decision 3: Pool<T> inside Pool<T> too).
    [InlineData("class Pool<T> {\n}\nclass C {\n    let p: Pool? = null\n}", "NYX2141 4:12")]
    [InlineData("class C {\n    let p: List? = null\n}", "NYX2141 2:12")]
    [InlineData("class C {\n    let p: Exception<int>? = null\n}", "NYX2141 2:12")]
    public void WrittenTypes(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(source)).Select(d => Shift(d, -3)));

    [Theory]
    // An override of a generic function copies its type parameters, names and constraints (ADR-0053 decision 4).
    [InlineData("class P : Picker {\n    public override func Pick<T: IComparable<T>>(self, a: T, b: T) -> T = a\n}", null)]
    [InlineData("class P : Picker {\n    public override func Pick<U: IComparable<U>>(self, a: U, b: U) -> U = a\n}", "NYX2123 2:31")]
    [InlineData("class P : Picker {\n    public override func Pick<T>(self, a: T, b: T) -> T = a\n}", "NYX2123 2:31")]
    [InlineData("class P : Picker {\n    public override func Pick<T: IComparable<T>>(self, a: T, b: T) -> int = 0\n}", "NYX2123 2:71")]
    [InlineData("class P : Picker {\n    public override func Pick(self, a: int, b: int) -> int = a\n}", "NYX2123 2:26")]
    [InlineData("class P : Pairer {\n    public override func Two<T, U>(self, a: T, b: U) { }\n}", null)]
    [InlineData("class P : Pairer {\n    public override func Two<T, U: class>(self, a: T, b: U) { }\n}", "NYX2123 2:33")]
    // An implementation of a generic interface function too.
    [InlineData("class M : IMaker {\n    public func Make<T: new()>(self) -> T = new T()\n}", null)]
    [InlineData("class M : IMaker {\n    public func Make<T: class and new()>(self) -> T = new T()\n}", "NYX2129 2:22")]
    // Members of a generic base type, with its type arguments in place.
    [InlineData("class A<T> {\n    public virtual func Get(self, x: T) -> T = x\n}\nclass B : A<int> {\n    public override func Get(self, x: int) -> int = x + 1\n}", null)]
    [InlineData("class A<T> {\n    public virtual func Get(self, x: T) -> T = x\n}\nclass B : A<int> {\n    public override func Get(self, x: long) -> long = x\n}", "NYX2123 5:26")]
    [InlineData("class A<T> {\n    public virtual func Get(self, x: T) -> T = x\n}\nclass B<U> : A<U> {\n    public override func Get(self, x: U) -> U = x\n}", null)]
    [InlineData("abstract class A<T> {\n    public abstract func Get(self) -> T\n}\nclass B : A<int> {\n}", "NYX2127 4:7")]
    [InlineData("class A<T> {\n    public func Get(self) -> T? = null\n}", "NYX2143 2:30")]
    [InlineData("interface ISource<T> {\n    func Next(self) -> T\n}\nclass C : ISource<string> {\n    public func Next(self) -> string = \"\"\n}", null)]
    [InlineData("interface ISource<T> {\n    func Next(self) -> T\n}\nclass C : ISource<string> {\n    public func Next(self) -> int = 0\n}", "NYX2129 5:31")]
    [InlineData("interface ISource<T> {\n    func Next(self) -> T\n}\nclass C<U> : ISource<List<U>> {\n    public func Next(self) -> List<U> = new List<U>()\n}", null)]
    [InlineData("interface ITick {\n    func Tick(self)\n}\nstruct S : ITick {\n    public func Tick(var self) { }\n}", "NYX2129 5:17")]
    public void OverridesAndImplementations(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(Bases + source)).Select(d => Shift(d, -3 - BasesLines)));

    [Theory]
    // Static members are Pool<T>'s, also inside it (ADR-0053 decision 3).
    [InlineData("class Pool<T> {\n    static var created: int = 0\n    func F(self) {\n        Pool<T>.created += 1\n    }\n}", null)]
    [InlineData("class Pool<T> {\n    static var created: int = 0\n    func F(self) {\n        Pool.created += 1\n    }\n}", "NYX2141 4:9")]
    [InlineData("class Pool<T> {\n    static var created: int = 0\n    func F(self) {\n        created += 1\n    }\n}", "NYX2003 4:9")]
    // A T that may be null is checked before its members are used (ADR-0031).
    [InlineData("class C {\n    static func F<T>(x: T) -> int = x.GetHashCode()\n}", "NYX2057 2:37")]
    [InlineData("class C {\n    static func F<T>(x: T) -> int {\n        if x != null {\n            return x.GetHashCode()\n        }\n        return 0\n    }\n}", null)]
    [InlineData("class C {\n    static func F<T>(x: T) -> int {\n        if x == null {\n            return 0\n        }\n        return x.GetHashCode()\n    }\n}", null)]
    [InlineData("class C {\n    static func F<T>(x: T) -> int? = x?.GetHashCode()\n}", null)]
    [InlineData("class C {\n    static func F<T: notnull>(x: T) -> int = x.GetHashCode()\n}", null)]
    [InlineData("class C {\n    static func F<T: IComparable<T>>(x: T, y: T) -> int = x.CompareTo(y)\n}", null)]
    [InlineData("class C {\n    static func F<T: struct>(x: T) -> bool = x == null\n}", "NYX2063 2:46")]
    [InlineData("class C<T> {\n    var item: T\n    init(item: T) {\n        self.item = item\n    }\n    func F(self) -> int = self.item.GetHashCode()\n}", "NYX2057 6:27")]
    // == on T values is .NET's equality (ADR-0053 decision 1); other operators need what the constraints give.
    [InlineData("class C {\n    static func F<T>(x: T, y: T) -> bool = x == y or x != y\n}", null)]
    [InlineData("class C {\n    static func F<T: class>(x: T, y: T?) -> bool = x == y\n}", null)]
    [InlineData("class C {\n    static func F<T>(x: T) -> bool = x == 1\n}", "NYX2021 2:40")]
    [InlineData("class C {\n    static func F<T: IComparable<T>>(x: T, y: T) -> bool = x > y\n}", "NYX2021 2:62")]
    // new T() with new() (ADR-0053 decision 2).
    [InlineData("class C {\n    static func F<T: new()>() -> T = new T()\n}", null)]
    [InlineData("class C {\n    static func F<T: struct>() -> T = new T()\n}", "NYX2041 2:43")]
    [InlineData("class C {\n    static func F<T: new()>() -> T = new T(1)\n}", "NYX2041 2:42")]
    // array<T> isn't made with zeros (ADR-0031 decision 2).
    [InlineData("class C {\n    static func F<T>(n: int) -> array<T> = new array<T>(n)\n}", "NYX2064 2:48")]
    [InlineData("class C {\n    static func F<T: class>(n: int) -> array<T?> = new array<T?>(n)\n}", null)]
    // A T that may be a struct can't change where a struct can't (ADR-0052 decision 5).
    [InlineData("class C {\n    static func F<T: ICooldown>(item: T) {\n        item.Tick(0.5)\n    }\n}", "NYX2081 3:9")]
    [InlineData("class C {\n    static func F<T: class and ICooldown>(item: T) {\n        item.Tick(0.5)\n    }\n}", null)]
    [InlineData("class C {\n    static func F<T: ICooldown>(item: T) {\n        var copy = item\n        copy.Tick(0.5)\n    }\n}", null)]
    [InlineData("class C {\n    static func F<T: ICooldown>(item: T) -> bool = item.Ready()\n}", null)]
    [InlineData("class C {\n    static func F<T: IDisposable>(item: T) {\n        item.Dispose()\n    }\n}", "NYX2081 3:9")]
    [InlineData("class C {\n    static func F<T: class and IDisposable>(item: T) {\n        item.Dispose()\n    }\n}", null)]
    // Static members of a type parameter are C# 11's static abstract members: not yet.
    [InlineData("class C {\n    static func F<T>() -> bool = T.ReferenceEquals(null, null)\n}", "NYX2001 2:34")]
    public void Bodies(string source, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], DiagnosticsOf(Imported(Interfaces + source)).Select(d => Shift(d, -3 - InterfacesLines)));

    [Fact]
    public void MainCantBeInAGenericType() =>
        Assert.Equal(["NYX2145 2:17"], DiagnosticsOf("class P<T> {\n    static func Main() { }\n}", OutputKind.ConsoleApplication));

    [Fact]
    public void MessagesSayHowToWriteIt()
    {
        Assert.Equal("'Pool' takes 1 type argument; write 'Pool<T>'.",
            MessageOf("class Pool<T> {\n    static var created: int = 0\n    func F(self) {\n        Pool.created += 1\n    }\n}"));
        Assert.Equal("'List' takes 1 type argument; write 'List<...>'.", MessageOf("class C {\n    let p: List? = null\n}"));
        Assert.Equal("'T' is already a type parameter of 'Box<T>'; give it another name.", MessageOf("class Box<T> {\n    func Put<T>(self, item: T) { }\n}"));
        Assert.Equal(
            "Write the override as 'Picker.Pick' is written (its type parameters are <T: IComparable<T>>): 'public override func Pick<T: IComparable<T>>(self, a: T, b: T) -> T'.",
            MessageOf(Bases + "class P : Picker {\n    public override func Pick<T>(self, a: T, b: T) -> T = a\n}"));
        Assert.Equal("'Hp' can't be the type argument 'T' of 'Made<T>': a Nyxel struct with an 'init' that takes parameters can only be made through it, so it needs a public 'init' without parameters (ADR-0053).",
            MessageOf("class Made<T: new()> {\n}\nstruct Hp {\n    let v: int\n    init(v: int) {\n        self.v = v\n    }\n}\nclass C {\n    let m: Made<Hp>? = null\n}"));
        Assert.StartsWith("'x' may be null; 'T' could be a type with '?', as nothing in its constraints rules null out; check it first",
            MessageOf("class C {\n    static func F<T>(x: T) -> int = x.GetHashCode()\n}"));
    }

    [Fact]
    public void EqualityOfTValuesIsDotNetsEquality()
    {
        var compilation = Compile(Imported("class C {\n    static func F<T: class>(x: T, y: T) -> bool = x == y\n}"));
        Assert.Empty(compilation.GetDiagnostics());
        var equality = Body(compilation, "F").DescendantsAndSelf().OfType<BoundTypeParameterEquality>().Single();
        Assert.Equal("T", equality.ComparedType.Name);
        Assert.Contains("global::System.Collections.Generic.EqualityComparer<T>.Default.Equals(x, y)", compilation.EmitCSharp(), StringComparison.Ordinal);
    }

    [Fact]
    public void OverridesDontWriteConstraintsInCSharp()
    {
        var csharp = Compile(Imported(Bases + "class P : Picker {\n    public override func Pick<T: IComparable<T>>(self, a: T, b: T) -> T = a\n}")).EmitCSharp();
        Assert.NotNull(csharp);
        Assert.Contains("public abstract T Pick<T>(T a, T b) where T : global::System.IComparable<T>;", csharp, StringComparison.Ordinal);
        Assert.Contains("public override T Pick<T>(T a, T b)\n", csharp.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    private const string Bases = """
        abstract class Picker {
            public abstract func Pick<T: IComparable<T>>(self, a: T, b: T) -> T
        }
        abstract class Pairer {
            public abstract func Two<T, U>(self, a: T, b: U)
        }
        interface IMaker {
            func Make<T: new()>(self) -> T
        }

        """;

    private static readonly int BasesLines = Bases.Split('\n').Length - 1;

    private const string Interfaces = """
        interface ICooldown {
            func Ready(self) -> bool
            func Tick(var self, dt: float)
        }

        """;

    private static readonly int InterfacesLines = Interfaces.Split('\n').Length - 1;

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
