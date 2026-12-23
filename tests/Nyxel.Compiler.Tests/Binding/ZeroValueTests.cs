using System.Data;
using System.Text.Json;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// .NET's default value of a type, all zeros, where it isn't a value the type allows (ADR-0057): in a new array, from
/// a function that found nothing, and in a C# struct. What is allowed runs in Programs/ZeroValues.nyxel.
/// </summary>
public class ZeroValueTests
{
    private const string Imports = """
        import System
        import System.Collections.Generic
        import System.Linq
        import System.Numerics


        """;

    private const string Declarations = """

        class Enemy {
            public let Name: string = "slime"
        }
        class Slime : Enemy {
        }
        enum Element {
            case None
            case Fire
        }
        enum Tier {
            case Low = 1
            case High = 2
        }
        struct enum State {
            case Idle
            case Chasing(target: string)
        }
        struct enum Damage {
            case Burn(amount: int)
            case Heal(amount: int)
        }
        struct Cell {
            public let X: int
            public let Y: int
            init(x: int, y: int) {
                self.X = x
                self.Y = y
            }
        }
        struct Range {
            public var From: int = 0
            public var To: int = 0
        }
        struct Slot {
            public let Name: string
            init(name: string) {
                self.Name = name
            }
        }
        struct Hp {
            public let Value: int
            init(value: int) {
                self.Value = Math.Max(value, 1)
            }
        }
        """;

    /// <summary>The diagnostics of <c>new array&lt;S&gt;(2)</c> with these members of <c>S</c>, and nothing else.</summary>
    private static string[] ArrayOf(string members) =>
        [.. Compile($"{Imports}struct S {{\n{members}\n}}\nclass C {{\n    static func F() {{\n        let a = new array<S>(2)\n    }}\n}}\n{Declarations}")
            .GetDiagnostics().Select(d => $"{d.Id} {d.Message}")];

    [Theory]
    [InlineData("")]
    [InlineData("var x: int = 0\nvar y: float = 0\nvar z: decimal = 0\nvar b: bool = false\nvar c: char = '\\0'")]
    [InlineData("var x: int = 3 - 3\nstatic let Max: int = 5")]
    [InlineData("var e: Element = Element.None\nvar d: DayOfWeek = DayOfWeek.Sunday\nvar s: State = State.Idle")]
    [InlineData("var e: Enemy? = null\nvar n: int? = null\nvar h: Slot? = null")]
    [InlineData("var p: Vector3 = new Vector3()\nvar t: DateTime = new DateTime()")]
    [InlineData("var c: Cell = new Cell(0, 0)\nvar r: Range = new Range()")]
    [InlineData("property X: int = 0 {\n    get\n    set\n}")]
    // An init that stores its parameters makes zeros when it is given zeros.
    [InlineData("let x: int\nlet y: Vector3\ninit(x: int, y: Vector3) {\n    self.x = x\n    self.y = y\n}")]
    [InlineData("let max: int\nvar now: int\ninit(max: int) {\n    self.max = max\n    self.now = max\n}")]
    [InlineData("let max: int\nvar now: int\ninit Empty(max: int) {\n    self.max = max\n    self.now = 0\n}")]
    [InlineData("let e: Enemy?\ninit(e: Enemy?) {\n    self.e = e\n}")]
    [InlineData("let e: Enemy?\ninit(e: Slime?) {\n    self.e = e\n}")]
    [InlineData("let x: long\nlet e: Element\ninit(x: int, e: int) {\n    self.x = x\n    self.e = e as Element\n}")]
    [InlineData("var x: int = 5\ninit(x: int) {\n    self.x = x\n}")]
    [InlineData("property X: int {\n    get\n}\ninit(x: int = 5) {\n    self.X = x\n}")]
    [InlineData("var x: int = 0\ninit() { }")]
    // One such init is enough.
    [InlineData("let x: int\ninit(x: int) {\n    self.x = x\n}\ninit Checked(x: int) {\n    self.x = Math.Max(x, 1)\n}")]
    [InlineData("var all: array<S>? = new array<S>(1)\ninit(all: array<S>?) {\n    self.all = all\n}")]
    public void AStructItsOwnInitCouldMakeOfZerosTakesThem(string members) => Assert.Empty(ArrayOf(members));

    [Theory]
    [InlineData("let n: string = \"\"", "'n' would be null")]
    [InlineData("let a: array<int>\ninit(a: array<int>) {\n    self.a = a\n}", "'a' would be null")]
    [InlineData("let f: Action\ninit(f: Action) {\n    self.f = f\n}", "'f' would be null")]
    [InlineData("var s: Slot = new Slot(\"\")", "'s.Name' would be null")]
    [InlineData("var t: Tier = Tier.Low", "'t' would be 0, which isn't a case of 'Tier'")]
    [InlineData("var d: Damage = new Damage.Heal(0)", "'d' would be the case 'Damage.Burn', with data that nobody gave it")]
    [InlineData("var p: KeyValuePair<int, Enemy> = new KeyValuePair<int, Enemy>(1, new Enemy())", "the 'Enemy' in 'p' would be null")]
    [InlineData("var x: int = 0\nvar y: int = 1", "'y' doesn't start as zero")]
    [InlineData("var x: float = -0.0", "'x' doesn't start as zero")]
    [InlineData("var n: int? = 0", "'n' doesn't start as zero")]
    [InlineData("var e: Element = Element.Fire", "'e' doesn't start as zero")]
    [InlineData("var c: Cell = new Cell(0, 1)", "'c' doesn't start as zero")]
    [InlineData("var p: Vector3 = Vector3.Zero", "'p' starts as 'Vector3.Zero', and the compiler can't tell whether that is all zeros ('new Vector3()' is)")]
    [InlineData("var h: Hp = new Hp(0)", "zeros would skip the 'init' of 'h', which does more than store its parameters")]
    [InlineData("let x: int\ninit(x: int) {\n    self.x = x + 1\n}", "zeros would skip its 'init', which does more than store its parameters")]
    [InlineData("let x: int\ninit(x: int) {\n    if x < 1 {\n        throw new Exception()\n    }\n    self.x = x\n}", "zeros would skip its 'init', which does more than store its parameters")]
    [InlineData("var x: int = 0\nvar y: int = 1\ninit(x: int) {\n    self.x = x\n}", "zeros would skip its 'init', which does more than store its parameters")]
    [InlineData("let x: int\nprivate init(x: int) {\n    self.x = x\n}\nstatic func Make(x: int) -> S = new S(x)", "zeros would skip its 'init', which isn't public")]
    [InlineData("let x: int\ninit A(x: int) {\n    self.x = x + 1\n}\ninit B(x: int) {\n    self.x = x + 2\n}", "zeros would skip its 'init', which does more than store its parameters, whichever is called")]
    // Given a value, a T? isn't null.
    [InlineData("let n: int?\ninit(n: int) {\n    self.n = n\n}", "zeros would skip its 'init', which does more than store its parameters")]
    [InlineData("let e: Enemy?\ninit(e: Enemy) {\n    self.e = e\n}", "zeros would skip its 'init', which does more than store its parameters")]
    public void AnyOtherStructDoesNot(string members, string problem) =>
        Assert.Equal([$"NYX2064 'new array<S>(...)' would start every element as all zeros, which isn't a valid 'S': {problem}; give each one with 'element = func(i) = ...'."], ArrayOf(members));

    [Theory]
    // Asked about while its own init or initial value is bound, which makes an array of it.
    [InlineData("init() {\n    let a = new array<S>(1)\n}", 2)]
    [InlineData("var all: array<S>? = new array<S>(1)", 2)]
    // A mistake in the init is reported there, not at everything that uses the struct.
    [InlineData("let x: int\ninit(x: int) {\n    self.x = y\n}", 1)]
    public void EachMistakeIsReportedOnce(string members, int count) => Assert.Equal(count, ArrayOf(members).Length);

    [Theory]
    [InlineData("var s: S = new S()")]
    [InlineData("var s: S\ninit() {\n    self.s = new S()\n}")]
    [InlineData("let s: S\nlet x: int\ninit(x: int) {\n    self.s = new S(0)\n    self.x = x\n}")]
    [InlineData("var t: T = new T()\n}\nstruct T {\n    var s: S = new S()")]
    [InlineData("var s: KeyValuePair<int, S> = new KeyValuePair<int, S>()")]
    public void AStructThatContainsItselfIsReportedAsThat(string members) =>
        Assert.Contains(ArrayOf(members), d => d.StartsWith("NYX2079", StringComparison.Ordinal));

    [Theory]
    [InlineData("array<KeyValuePair<int, int>>", null)]
    [InlineData("array<KeyValuePair<int, Enemy?>>", null)]
    [InlineData("array<KeyValuePair<int, Cell>>", null)]
    [InlineData("array<ArraySegment<Enemy>>", null)]
    [InlineData("array<KeyValuePair<int, Enemy>>", "the 'Enemy' in it would be null")]
    [InlineData("array<KeyValuePair<string, int>>", "the 'string' in it would be null")]
    [InlineData("array<KeyValuePair<int, Slot>>", "'Name' of the 'Slot' in it would be null")]
    [InlineData("array<KeyValuePair<int, KeyValuePair<int, Enemy>>>", "the 'Enemy' in the 'KeyValuePair<int, Enemy>' in it would be null")]
    [InlineData("array<ValueTuple<int, Tier>>", "the 'Tier' in it would be 0, which isn't a case of 'Tier'")]
    public void ACSharpStructIsAsWhatItHolds(string type, string? problem)
    {
        var diagnostics = Compile($"{Imports}class C {{\n    static func F() {{\n        let a = new {type}(2)\n    }}\n}}\n{Declarations}").GetDiagnostics();
        if (problem is null)
        {
            Assert.Empty(diagnostics);
            return;
        }
        Assert.Contains($"which isn't a valid '{type[6..^1]}': {problem};", Assert.Single(diagnostics).Message, StringComparison.Ordinal);
    }

    /// <summary>The diagnostics of statements in a function, their lines counted from the first statement.</summary>
    private static string[] In(string statements, string typeParameters = "", string parameters = "")
    {
        var before = $"{Imports}class C {{\n    static func F{typeParameters}({parameters}) {{\n"
            + "        let list = new List<Slot>()\n        let map = new Dictionary<int, Slot>()\n        let ids = new List<int>()\n";
        var lines = before.Count(c => c == '\n');
        return [.. Compile($"{before}{statements}\n    }}\n}}\n{Declarations}").GetDiagnostics().Select(d =>
            $"{d.Id} {d.Location.LineSpan.Start.Line + 1 - lines}:{d.Location.LineSpan.Start.Character + 1}")];
    }

    [Theory]
    [InlineData("let s = map.GetValueOrDefault(7)", "1:13")]
    [InlineData("let s = list.FirstOrDefault()", "1:14")]
    [InlineData("let s = list.LastOrDefault(func(s) = s.Name == \"x\")", "1:14")]
    [InlineData("let s = Enumerable.SingleOrDefault(list)", "1:20")]
    [InlineData("let s = list.ElementAtOrDefault(3)", "1:14")]
    [InlineData("let s = list.Find(func(s) = s.Name == \"x\")", "1:14")]
    [InlineData("list.Find(func(s) = s.Name == \"x\")", "1:6")]
    [InlineData("let n = map.GetValueOrDefault(7).Name", "1:13")]
    [InlineData("let s = new SortedSet<Slot>().Max", "1:31")]
    [InlineData("let t = new List<Tier>().FirstOrDefault()", "1:26")]
    [InlineData("let d = new List<Damage>().FirstOrDefault()", "1:28")]
    [InlineData("let p = new Dictionary<int, Enemy>().FirstOrDefault()", "1:38")]
    // Inside the type that is returned, and given to a lambda.
    [InlineData("let s = list.DefaultIfEmpty()", "1:14")]
    [InlineData("let s = ids.LeftJoin(list, func(i) = i, func(s) = s.Name.Length, func(i, s) = s.Name)", "1:13")]
    // As a value, and in a lambda.
    [InlineData("let f: func(Predicate<Slot>) -> Slot = list.Find", "1:45")]
    [InlineData("let names = ids.Select(func(i) = map.GetValueOrDefault(i))", "1:38")]
    public void AFunctionThatFindsNothingGivesInvalidZeros(string statements, string expected) =>
        Assert.Equal([$"NYX2158 {expected}"], In(statements));

    [Theory]
    [InlineData("let s = map.GetValueOrDefault(7, new Slot(\"\"))\nlet t = list.FirstOrDefault(s)\nlet u = list.DefaultIfEmpty(s)")]
    [InlineData("let s = list.Where(func(s) = s.Name == \"x\").Cast<Slot?>().FirstOrDefault() ?? return")]
    [InlineData("let s = new List<Slot?>().Find(func(s) = s == null)")]
    // Zeros are a value of these, or null.
    [InlineData("let i = ids.FirstOrDefault()\nlet v = new List<Vector3>().Find(func(v) = v.X > 1)")]
    [InlineData("let c = new List<Cell>().FirstOrDefault()\nlet s = new List<State>().FirstOrDefault()\nlet p = new Dictionary<int, int>().FirstOrDefault()")]
    [InlineData("let e = new List<Enemy>().FirstOrDefault()?.Name")]
    // These throw instead when there is nothing.
    [InlineData("let a = list.MaxBy(func(s) = s.Name.Length)\nlet b = list.MinBy(func(s) = s.Name)\nlet u = list.Max()\nlet v = list.First()")]
    // The comparer is given the values of its caller.
    [InlineData("let c = EqualityComparer<Slot>.Create(func(a, b) = a.Name == b.Name)")]
    public void OtherFunctionsAreAllowed(string statements) => Assert.Empty(In(statements));

    [Theory]
    [InlineData("<T: class>", "let x = items.FirstOrDefault()\nif x == null { return }\nlet y: T = x", null)]
    [InlineData("<T: Enemy>", "let x = items.FirstOrDefault()?.Name", null)]
    [InlineData("<T: struct>", "let x = items.Cast<T?>().FirstOrDefault()", null)]
    [InlineData("<T: struct>", "let x = items.FirstOrDefault()", "1:15")]
    [InlineData("<T: unmanaged>", "let x = items.FirstOrDefault()", "1:15")]
    [InlineData("<T>", "let x = items.FirstOrDefault()", "1:15")]
    [InlineData("<T: notnull>", "let x = items.FirstOrDefault()", "1:15")]
    [InlineData("<T: IComparable>", "let x = items.FirstOrDefault()", "1:15")]
    public void ATypeParameterMayBeSuchAType(string typeParameters, string statements, string? expected) =>
        Assert.Equal(expected is null ? [] : [$"NYX2158 {expected}"], In(statements, typeParameters, "items: List<T>"));

    [Theory]
    [InlineData("map.GetValueOrDefault(7)", "'GetValueOrDefault' gives all zeros when there is nothing to give, and that isn't a valid 'Slot': 'Name' would be null; "
        + "pass the 'Slot' to give instead as one more argument, or look among 'Slot?' values, where finding nothing gives null ('.Cast<Slot?>()' on a sequence).")]
    [InlineData("list.Find(func(s) = true)", "'Find' gives all zeros when there is nothing to give, and that isn't a valid 'Slot': 'Name' would be null; "
        + "look among 'Slot?' values, where finding nothing gives null ('.Cast<Slot?>()' on a sequence).")]
    [InlineData("ids.LeftJoin(list, func(i) = i, func(s) = 1, func(i, s) = 1)", "'LeftJoin' gives the function passed to it all zeros when there is nothing to give, and that isn't a valid 'Slot': 'Name' would be null; "
        + "look among 'Slot?' values, where finding nothing gives null ('.Cast<Slot?>()' on a sequence).")]
    [InlineData("items.ElementAtOrDefault(1)", "'ElementAtOrDefault' gives all zeros when there is nothing to give, and that may not be a valid 'T': zeros aren't a value of every type that 'T' can be; "
        + "constrain 'T' with 'class', so that finding nothing gives null.")]
    [InlineData("new KeyValuePair<int, Slot>()", "'new KeyValuePair<int, Slot>()' is all zeros, and that isn't a valid 'KeyValuePair<int, Slot>': 'Name' of the 'Slot' in it would be null; give it its values.")]
    [InlineData("new array<T>(2)", "'new array<T>(...)' would start every element as null or all zeros, which may not be a valid 'T': zeros aren't a value of every type that 'T' can be; give each one with 'element = func(i) = ...'.")]
    [InlineData("new array<Enemy>(2)", "'new array<Enemy>(...)' would start every element as null, which 'Enemy' doesn't allow; make the elements 'Enemy?', or give each one with 'element = func(i) = ...'.")]
    public void TheMessageSaysWhyAndWhatToDo(string expression, string message)
    {
        var source = $"{Imports}class C {{\n    static func F<T>(list: List<Slot>, map: Dictionary<int, Slot>, ids: List<int>, items: List<T>) {{\n        let x = {expression}\n    }}\n}}\n{Declarations}";
        Assert.Equal(message, Assert.Single(Compile(source).GetDiagnostics()).Message);
    }

    /// <summary><c>new()</c> asks for a type's inits, and what a C# struct holds, once all of them are declared.</summary>
    [Theory]
    [InlineData("class P : Pool<Item> {\n}", null)]
    [InlineData("class P {\n    let pool: Pool<Item> = new Pool<Item>()\n    func Take(self, from: Pool<KeyValuePair<int, Item?>>) { }\n}", null)]
    [InlineData("class P : Pool<Named> {\n}", "'Named' can't be the type argument 'T' of 'Pool<T>': it must have a public 'init' without parameters, and not be abstract.")]
    [InlineData("class P : Pool<KeyValuePair<int, Item>> {\n}",
        "'KeyValuePair<int, Item>' can't be the type argument 'T' of 'Pool<T>': 'new()' makes it all zeros, and the 'Item' in it would be null (ADR-0057).")]
    public void TheNewConstraintCountsZeros(string type, string? message)
    {
        var diagnostics = Compile($"{Imports}{type}\nclass Pool<T: new()> {{\n    func Make(self) -> T = new T()\n}}\nclass Item {{\n}}\nclass Named {{\n    init(name: string) {{ }}\n}}\n").GetDiagnostics();
        Assert.Equal(message is null ? [] : [message], diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void TheUnmanagedConstraintSeesFieldsDeclaredLater()
    {
        const string Source = "class P {\n    let a: Store<Later>\n    init(a: Store<Later>) {\n        self.a = a\n    }\n}\nclass Store<T: unmanaged> {\n}\nstruct Later {\n    var n: string = \"\"\n}\n";
        Assert.Contains("NYX2112 2:12", DiagnosticsOf(Source));
    }

    private readonly record struct Item(string Name, int Count) : IComparable<Item>
    {
        public int CompareTo(Item other) => Count.CompareTo(other.Count);
    }

    /// <summary>The functions left out by name (MethodBinder.Zeros.cs) do throw when there is nothing, rather than give zeros.</summary>
    [Fact]
    public async Task TheFunctionsLeftOutThrow()
    {
        var none = new List<Item>();
        Assert.Throws<InvalidOperationException>(() => none.Max());
        Assert.Throws<InvalidOperationException>(() => none.Min());
        Assert.Throws<InvalidOperationException>(() => none.MaxBy(i => i.Count));
        Assert.Throws<InvalidOperationException>(() => none.MinBy(i => i.Count));
        Assert.Throws<InvalidOperationException>(() => none.AsQueryable().Max());
        Assert.Throws<InvalidOperationException>(() => none.AsQueryable().Min());
        Assert.Throws<InvalidOperationException>(() => none.AsQueryable().MaxBy(i => i.Count));
        Assert.Throws<InvalidOperationException>(() => none.AsQueryable().MinBy(i => i.Count));
        Assert.Throws<InvalidOperationException>(() => none.AsParallel().Max());
        Assert.Throws<InvalidOperationException>(() => none.AsParallel().Min());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await none.ToAsyncEnumerable().MaxAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await none.ToAsyncEnumerable().MinByAsync(i => i.Count));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Item>("null"));
        using var table = new DataTable();
        table.Columns.Add("count", typeof(int));
        table.Rows.Add(DBNull.Value);
        Assert.Throws<InvalidCastException>(() => table.Rows[0].Field<int>("count"));
    }
}
