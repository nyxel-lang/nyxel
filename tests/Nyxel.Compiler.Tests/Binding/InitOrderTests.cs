using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// What an <c>init</c> can do with <c>self</c> before it has set every field (ADR-0056): code that runs right away
/// uses no field that has no value yet. What is allowed runs in Programs/InitOrder.nyxel.
/// </summary>
public class InitOrderTests
{
    private const string Declarations = """
        import System
        import System.Collections.Generic

        class Log {
            public static func Add(item: object) { }
        }
        class Command {
            init(run: Action) { }
        }
        class Base {
            protected var hp: int = 1
            protected property Power: int {
                get = self.hp
            }
            protected func Heal(self) { }
            protected virtual func Setup(self) { }
            protected virtual func Inherited(self) { }
        }
        extension C {
            public func Extended(self) { }
        }
        extension S {
            public func Extended(self) { }
        }

        """;

    private const string ClassStart = "class C : Base {\n    init(n: string, m: string?, other: C) {\n";

    private const string ClassEnd = """

            }
            let a: string
            let b: string
            var count: int = 0
            property Both: string {
                get = self.a + self.b
                set(value) { }
            }
            func Own(self) -> string = self.a
            func Run(self) { }
            static func Make(n: string) -> string = n
            protected override func Setup(self) { }
        }
        """;

    private const string StructStart = "struct S {\n    init(n: string, all: List<S>) {\n";

    private const string StructEnd = """

            }
            let a: string
            let b: string
            func Own(self) -> string = self.a
        }
        """;

    /// <summary>The diagnostics of statements in an init, their lines counted from the first statement.</summary>
    private static string[] InInit(string start, string statements, string end)
    {
        var before = Declarations + start;
        var lines = before.Count(c => c == '\n');
        return [.. Compile(before + statements + end).GetDiagnostics().Select(d =>
            $"{d.Id} {d.Location.LineSpan.Start.Line + 1 - lines}:{d.Location.LineSpan.Start.Character + 1}")];
    }

    private static string[] InClass(string statements) => InInit(ClassStart, statements, ClassEnd + "\nstruct S {\n}\n");

    private static string[] InStruct(string statements) => InInit(StructStart, statements, StructEnd + "\nclass C {\n}\n");

    [Theory]
    [InlineData("self.a = self.b\nself.b = n", "1:10")]
    [InlineData("self.a = self.a\nself.b = n", "1:10")]
    [InlineData("let x = self.a.Length\nself.a = n\nself.b = n", "1:9")]
    [InlineData("self.a = n\nif self.b == n {\n}\nself.b = n", "2:4")]
    [InlineData("while self.a == n {\n}\nself.a = n\nself.b = n", "1:7")]
    [InlineData("for i in 0..<self.a.Length {\n}\nself.a = n\nself.b = n", "1:14")]
    [InlineData("for c in self.a {\n}\nself.a = n\nself.b = n", "1:10")]
    [InlineData("match self.a {\n    case _ -> {}\n}\nself.a = n\nself.b = n", "1:7")]
    [InlineData("match n {\n    case \"\" when self.a == n -> {}\n    case _ -> {}\n}\nself.a = n\nself.b = n", "2:18")]
    [InlineData("self.a = m ?? self.b\nself.b = n", "1:15")]
    [InlineData("self.a = m ?? throw new Exception(self.b)\nself.b = n", "1:35")]
    [InlineData("self.a = match n {\n    case \"\" -> throw new Exception(self.b)\n    case _ -> n\n}\nself.b = n", "2:36")]
    [InlineData("Log.Add(self.a)\nself.a = n\nself.b = n", "1:9")]
    [InlineData("Log.Add($\"{self.a}\")\nself.a = n\nself.b = n", "1:12")]
    // In a lambda too: it may run right away, and setting the field first is always possible.
    [InlineData("let f: Func<string> = func() = self.a\nself.a = n\nself.b = n", "1:32")]
    // Set on some paths only.
    [InlineData("if n == \"\" {\n    self.a = n\n}\nlet x = self.a\nself.a = n\nself.b = n", "4:9")]
    [InlineData("for i in 0..<3 {\n    self.a = n\n}\nlet x = self.a\nself.a = n\nself.b = n", "4:9")]
    [InlineData("let f: Action = func() { let x = self.a }\nself.a = n\nself.b = n", "1:34")]
    // Only where it happens first.
    [InlineData("let x = self.a\nlet y = self.a\nself.a = n\nself.b = n", "1:9")]
    public void AFieldIsSetBeforeItIsUsed(string statements, string expected) =>
        Assert.Equal([$"NYX2155 {expected}"], InClass(statements));

    [Theory]
    [InlineData("self.Run()\nself.a = n\nself.b = n", "1:1")]
    // Even one that would only use fields that are set: the compiler doesn't look into the function.
    [InlineData("self.a = n\nself.b = self.Own()", "2:10")]
    [InlineData("self.a = self.Both\nself.b = n", "1:10")]
    [InlineData("self.Both = n\nself.a = n\nself.b = n", "1:1")]
    [InlineData("self.a = n\nLog.Add(self.Own())\nself.b = n", "2:9")]
    [InlineData("(self as C).Run()\nself.a = n\nself.b = n", "1:1")]
    // This class's override of an inherited function is this class's code.
    [InlineData("self.Setup()\nself.a = n\nself.b = n", "1:1")]
    // Every path has to have set the fields.
    [InlineData("self.a = n\nif n == \"\" {\n    self.b = n\n    self.Run()\n}\nself.Run()\nself.b = n", "6:1")]
    public void ItsOwnFunctionsWaitForAllFields(string statements, string expected) =>
        Assert.Equal([$"NYX2156 {expected}"], InClass(statements));

    [Theory]
    [InlineData("self.a = n\nself.b = self.a + n")]
    [InlineData("self.count += 1\nlet x = self.count\nself.a = n\nself.b = n")]
    [InlineData("if n == \"\" {\n    self.a = n\n} else {\n    self.a = \"none\"\n}\nself.b = self.a")]
    [InlineData("self.a = n\nself.b = n\nself.Run()\nself.a = self.Both + self.Own()")]
    // The base part is built already.
    [InlineData("self.hp += self.Power\nself.Heal()\nself.Inherited()\nsuper.Setup()\nlet h = self.GetHashCode()\nself.a = n\nself.b = n")]
    // Another object, and a function that doesn't get this one.
    [InlineData("self.a = other.Own() + other.b\nself.b = C.Make(n)")]
    // Passed on, or used by code that runs later.
    [InlineData("Log.Add(self)\nlet me = self\nself.Extended()\nself.a = n\nself.b = n")]
    [InlineData("let c = new Command(func() { self.Run() })\nlet f: Func<string> = func() = self.Both\nlet g: Action = self.Run\nself.a = n\nself.b = n")]
    // A lambda that sets the field itself.
    [InlineData("let f: Action = func() {\n    self.count = 1\n    let x = self.count\n}\nself.a = n\nself.b = n")]
    // Leaving without having set the fields is no use of them.
    [InlineData("if n == \"\" {\n    throw new Exception(n)\n}\nself.a = m ?? throw new Exception(n)\nself.b = n")]
    public void TheRestIsAllowed(string statements) => Assert.Empty(InClass(statements));

    [Theory]
    // A field the init never sets, or not on every path, is that error, once.
    [InlineData("self.a = n\nself.Run()\nlet x = self.b", new[] { "NYX2050 0:5" })]
    [InlineData("self.A = n\nself.b = n\nself.Run()", new[] { "NYX2050 0:5", "NYX2007 1:6" })]
    [InlineData("self.a = n\nlet x = m ?? return\nself.b = x", new[] { "NYX2050 0:5" })]
    public void AFieldNeverSetIsReportedOnce(string statements, string[] expected) =>
        Assert.Equal(expected.Order(), InClass(statements).Order());

    [Theory]
    [InlineData("self.a = self.b\nself.b = n", "NYX2155 1:10")]
    [InlineData("self.a = n\nself.b = self.Own()", "NYX2156 2:10")]
    // Its own fields are all a struct has: what 'object' gives it reads them.
    [InlineData("let h = self.GetHashCode()\nself.a = n\nself.b = n", "NYX2156 1:9")]
    // The struct would be copied without the rest of its fields.
    [InlineData("all.Add(self)\nself.a = n\nself.b = n", "NYX2157 1:9")]
    [InlineData("self.a = n\nlet copy = self\nself.b = n", "NYX2157 2:12")]
    [InlineData("Log.Add(self as object)\nself.a = n\nself.b = n", "NYX2157 1:9")]
    [InlineData("self.Extended()\nself.a = n\nself.b = n", "NYX2157 1:1")]
    [InlineData("self.a = n\nself.b = self.a\nall.Add(self)\nself.Extended()\nlet x = self.Own()", null)]
    public void AStructIsFinishedBeforeItIsCopied(string statements, string? expected) =>
        Assert.Equal(expected is null ? [] : [expected], InStruct(statements));

    [Theory]
    // Auto properties hold a value like fields (ADR-0044).
    [InlineData("class P {\n    property A: int { get }\n    property B: int = 1 { get }\n    init() {\n        let x = self.B\n        let y = self.A\n        self.A = 1\n    }\n}", "NYX2155 6:17")]
    [InlineData("class P {\n    property A: int { get }\n    init(x: int) {\n        self.A = x\n        let y = self.A\n    }\n}", null)]
    [InlineData("class Box<T> {\n    let item: T\n    let text: string\n    init(item: T) {\n        self.text = self.Show()\n        self.item = item\n    }\n    func Show(self) -> string = \"\"\n}", "NYX2156 5:21")]
    [InlineData("class Box<T> {\n    let item: T\n    let other: T\n    init(item: T) {\n        self.other = self.item\n        self.item = item\n    }\n}", "NYX2155 5:22")]
    // A named init, and one that hands the value to another: everything is set when 'init self(...)' returns.
    [InlineData("class P {\n    let x: int\n    init(x: int) {\n        self.x = x\n    }\n    init Twice(x: int) {\n        init self(x = x)\n        self.Show()\n        self.x = self.x * 2\n    }\n    func Show(self) { }\n}", null)]
    [InlineData("class P {\n    let x: int\n    init Twice(x: int) {\n        self.Show()\n        self.x = x\n    }\n    func Show(self) { }\n}", "NYX2156 4:9")]
    // Nothing to set.
    [InlineData("struct P {\n    var x: int = 1\n    init(all: List<P>) {\n        all.Add(self)\n        self.Show()\n    }\n    func Show(self) { }\n}", null)]
    public void WhateverHoldsTheFields(string source, string? expected) =>
        Assert.Equal(
            expected is null ? [] : [expected],
            Compile("import System.Collections.Generic\n" + source).GetDiagnostics().Select(d =>
                $"{d.Id} {d.Location.LineSpan.Start.Line}:{d.Location.LineSpan.Start.Character + 1}"));

    [Fact]
    public void MessagesSayWhatIsMissing()
    {
        Assert.Equal(
            "'x' is used before this 'init' sets it; set it first.",
            MessageOf("class P {\n    let x: int\n    init() {\n        let y = self.x\n        self.x = 1\n    }\n}"));
        Assert.Equal(
            "'Show' may use fields that have no value yet: this 'init' still has to set 'y' and 'z'. Use it after that, or write a 'static func' that takes the values it needs.",
            MessageOf("class P {\n    let x: int\n    let y: int\n    let z: int\n    init() {\n        self.x = 1\n        self.Show()\n        self.z = 1\n        self.y = 1\n    }\n    func Show(self) { }\n}"));
        Assert.Equal(
            "'self' can't be used as a value while this 'init' still has to set 'x': 'P' is a struct, so this is a copy, and what is set later wouldn't be in it.",
            MessageOf("struct P {\n    let x: int\n    init() {\n        let p = self\n        self.x = 1\n    }\n}"));
    }

    private static string MessageOf(string source) => Assert.Single(Compile(source).GetDiagnostics()).Message;
}
