using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// A variable of an interface, <c>object</c> or a type parameter that a check narrowed to a struct (ADR-0055): what the
/// declared type can do is done on the object, changing anything else would change a copy and is an error. What it
/// does with Nyxel's own structs runs in Programs/NarrowedStructs; the structs of C# are here.
/// </summary>
public class NarrowedStructTests
{
    private const string Declarations = """
        import System
        import System.Collections.Generic

        interface ICooldown {
            property Left: int { get }
            func Tick(var self)
        }
        interface IReset {
            func Reset(var self)
        }
        struct Inner {
            public var x: int = 0
            public func Bump(var self) {
                self.x += 1
            }
        }
        struct Cooldown : ICooldown, IReset {
            public var left: int = 10
            public var inner: Inner = new Inner()
            public property Left: int {
                get = self.left
                set(value) {
                    self.left = value
                }
            }
            public func Tick(var self) {
                self.left -= 1
            }
            public func Reset(var self) {
                self.left = 10
            }
            public func Own(var self) {
                self.left = 0
            }
        }
        extension Cooldown {
            public func Extended(var self) {
                self.left = 0
            }
        }

        """;

    private static string[] InDeclarations(string source) =>
        [.. Compile(Declarations + source).GetDiagnostics().Select(d =>
            $"{d.Id} {d.Location.LineSpan.Start.Line + 1 - Declarations.Count(c => c == '\n')}:{d.Location.LineSpan.Start.Character + 1}")];

    private static string[] InIf(string declared, string statement) =>
        InDeclarations("class C {\n    func F(self, a: " + declared + ") {\n        var c = a\n        if c is Cooldown {\n" + statement + "\n        }\n    }\n}\n");

    [Theory]
    // The struct's own field and property, a struct in its field, a function the interface doesn't have.
    [InlineData("c.left = 3")]
    [InlineData("c.left += 1")]
    [InlineData("c.inner.x = 1")]
    [InlineData("c.inner.Bump()")]
    [InlineData("c.Own()")]
    [InlineData("c.Extended()")]
    // The interface can only read this one, so setting it is the struct's.
    [InlineData("c.Left = 3")]
    // Another interface's function; '(c as IReset).Reset()' is done on the object.
    [InlineData("c.Reset()")]
    public void ChangingTheStructItselfChangesACopy(string statement)
    {
        Assert.Equal(["NYX2080 5:1"], InIf("ICooldown", statement));
        Assert.Equal(["NYX2080 5:1"], InIf("ICooldown?", statement));
        Assert.Equal(["NYX2080 5:1"], InIf("object", statement));
    }

    [Theory]
    [InlineData("c.Tick()")]
    [InlineData("(c as IReset).Reset()")]
    [InlineData("let n = c.left + c.Left + c.inner.x")]
    [InlineData("var copy = c\ncopy.left = 3\ncopy.Own()\nc = copy")]
    public void WhatTheInterfaceHasIsDoneOnTheObject(string statements) =>
        Assert.Empty(InIf("ICooldown", statements));

    [Fact]
    public void AnObjectHasNoneOfItsFunctions()
    {
        Assert.Equal(["NYX2080 5:1"], InIf("object", "c.Tick()"));
        Assert.Empty(InIf("object", "(c as ICooldown).Tick()"));
    }

    [Theory]
    // A T holds the struct itself: its interface's functions change it where a T can change (ADR-0052 decision 5).
    [InlineData("var c = a\nif c is Cooldown {\n    c.Tick()\n}")]
    [InlineData("var c = a\nif c is Cooldown {\n    c.left = 1\n}", "NYX2080 5:5")]
    [InlineData("if a is Cooldown {\n    a.Tick()\n}", "NYX2081 4:5")]
    // An object checked to be a T, which may be a struct.
    [InlineData("if i is T {\n    i.Tick()\n}")]
    [InlineData("if o is T {\n    o.Tick()\n}", "NYX2080 4:5")]
    // A checked S? holds the struct without a box, and no other type to use it as.
    [InlineData("var c = n\nif c != null {\n    c.Tick()\n}", "NYX2080 5:5")]
    public void TypeParametersAndNullables(string statements, params string[] expected) =>
        Assert.Equal(expected, InDeclarations("class C {\n    func F<T: ICooldown>(self, a: T, i: ICooldown, o: object, n: Cooldown?) {\n" + statements + "\n    }\n}\n"));

    [Fact]
    public void TheSelfOfAnExtensionIsAVariableToo()
    {
        Assert.Equal(["NYX2080 4:13"], InDeclarations("extension ICooldown {\n    func F(self) {\n        if self is Cooldown {\n            self.left = 1\n            self.Tick()\n        }\n    }\n}\n"));
        Assert.Equal(["NYX2080 4:13"], InDeclarations("extension Cooldown? {\n    func F(self) {\n        if self != null {\n            self.Tick()\n        }\n    }\n}\n"));
    }

    [Fact]
    public void MessagesSayWhereTheCopyComesFrom()
    {
        static string Message(string declared, string condition) =>
            Compile(Declarations + "class C {\n    func F(self, c: " + declared + ") {\n        if " + condition + " { c.left = 1 }\n    }\n}\n").GetDiagnostics().Single().Message;

        Assert.Equal("Setting 'left' changes 'c', which gives a copy of the struct when it is used as a 'Cooldown', so the change would be lost. "
            + "Store it in a 'var', change that, and assign it back.", Message("ICooldown", "c is Cooldown"));
        Assert.Equal("Setting 'left' changes 'c', which gives a copy of the struct once it is checked, so the change would be lost. "
            + "Store it in a 'var', change that, and assign it back.", Message("Cooldown?", "c != null"));
    }

    // Structs of C#, which don't say whether a function changes them and can implement an interface in more ways -----

    private const string Library = """
        #nullable enable
        namespace Lib
        {
            public interface ICounter
            {
                int Count { get; set; }
                int this[int offset] { get; set; }
                int Next();
                int Add(int amount = 1);
                void Set(int to);
                string? Name();
                T Keep<T>(T value);
                void Hidden();
                int Step(int by = 1);
            }

            public struct Counter : ICounter
            {
                public int Value;
                public int Count { get => Value; set => Value = value; }
                public int this[int offset] { get => Value + offset; set => Value = value + offset; }
                public int Next() => ++Value;
                public int Add(int amount = 1) => Value += amount;
                public void Set(int value) => Value = value;
                public string Name() => $"counter {++Value}";
                public T Keep<T>(T value) { Value++; return value; }
                public void Hidden() => Value = -1;
                void ICounter.Hidden() => Value = 100;
                public int Step(int by = 5) => Value += by;
                public override string ToString() => $"#{Value++}";
            }
        }
        """;

    private static readonly Lazy<(MetadataReference Reference, byte[] Image)> LibraryAssembly = new(() =>
    {
        var compilation = CSharpCompilation.Create("NarrowedStructLib", [CSharpSyntaxTree.ParseText(Library)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return (MetadataReference.CreateFromImage(stream.ToArray()), stream.ToArray());
    });

    private static NyxelCompilation WithCounter(string declared, string statements) =>
        NyxelCompilation.Create("NarrowedStructs", [NyxelSyntaxTree.Parse(
            "import Lib\n\npublic class C {\n    public static func F(c: " + declared + ") {\n        if c is Counter {\n" + statements + "\n        }\n    }\n}\n", "test.nyxel")],
            [.. References, LibraryAssembly.Value.Reference]);

    /// <summary>The value of a counter, 10 to begin with, after the statements ran with it checked to be a <c>Counter</c>.</summary>
    private static int CountAfter(string declared, string statements)
    {
        var compilation = WithCounter(declared, statements);
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe, null);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + compilation.EmitCSharp());
        pe.Position = 0;
        var context = new AssemblyLoadContext("NarrowedStructs", isCollectible: true);
        try
        {
            var counter = context.LoadFromStream(new MemoryStream(LibraryAssembly.Value.Image)).GetType("Lib.Counter")!;
            var boxed = Activator.CreateInstance(counter)!;
            var count = counter.GetProperty("Count")!;
            count.SetValue(boxed, 10);
            context.LoadFromStream(pe).GetType("C")!.GetMethod("F")!.Invoke(null, [boxed]);
            return (int)count.GetValue(boxed)!;
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("c.Count = 3", 3)]
    [InlineData("c.Count += 3", 13)]
    [InlineData("c[2] = 5", 7)]
    // Not 'readonly', with and without its value used.
    [InlineData("c.Next()", 11)]
    [InlineData("let n = c.Next()", 11)]
    [InlineData("let next: func() -> int = c.Next\nlet n = next() + next()", 12)]
    [InlineData("c.Add()", 11)]
    // The interface has another name for the parameter.
    [InlineData("c.Set(value = 4)", 4)]
    // The struct's function never gives null, the interface's may.
    [InlineData("let name: string = c.Name()", 11)]
    [InlineData("let kept: int = c.Keep(1)", 11)]
    // What object has.
    [InlineData("let text = c.ToString()", 11)]
    // The struct's own function on a copy, for its value (ADR-0032 decision 3): its default value isn't the interface's.
    [InlineData("let n = c.Step()", 10)]
    public void CSharpStructsChangeThroughTheirInterface(string statements, int expected) =>
        Assert.Equal(expected, CountAfter("ICounter", statements));

    [Fact]
    public void AnObjectIsStillTheCounterItHolds()
    {
        Assert.Equal(11, CountAfter("object", "let text = c.ToString()"));
        Assert.Equal(11, CountAfter("object", "(c as ICounter).Next()"));
        Assert.Equal(10, CountAfter("object", "let n = c.Next()"));
    }

    [Theory]
    // The interface runs another function, written 'void ICounter.Hidden()'.
    [InlineData("c.Hidden()")]
    [InlineData("c.Step()")]
    [InlineData("c.Value = 3")]
    public void CSharpFunctionsOfTheStructItselfAreNotCalledOnTheObject(string statement) =>
        Assert.Equal(["NYX2080 6:1"], WithCounter("ICounter", statement).GetDiagnostics().Select(Format));
}
