using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nyxel.Compiler.Binding;
using Nyxel.Compiler.Lowering;
using Nyxel.Compiler.Symbols;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Calling generic functions (ADR-0012: type arguments inferred as in C#; ADR-0031, ADR-0037): each call written in
/// Nyxel and in C# must choose the same function with the same type arguments as Roslyn. Literals follow the typed
/// arguments in inference too (ADR-0037), compared with C# that writes the suffix.
/// </summary>
public class GenericTests
{
    [Theory]
    // Inferred from the arguments, and the better function member with generic ones among the candidates.
    [InlineData("let n = Generics.Pick(1)", "var n = Generics.Pick(1);")]
    [InlineData("let n = Generics.Pick(\"a\")", "var n = Generics.Pick(\"a\");")]
    [InlineData("let n = Generics.Spec(new List<int>())", "var n = Generics.Spec(new List<int>());")]
    [InlineData("let n = Generics.Optional(1)", "var n = Generics.Optional(1);")]
    [InlineData("let x: long = 1\nlet n = Generics.Both(1, x)", "long x = 1; var n = Generics.Both(1, x);")]
    [InlineData("let c = Generics.First(new List<Cat>())", "var c = Generics.First(new List<Cat>());")]
    [InlineData("let n = Generics.Merge(new List<Cat>(), new List<Animal>())", "var n = Generics.Merge(new List<Cat>(), new List<Animal>());")]
    // Constraints: a candidate whose type arguments don't satisfy them doesn't apply.
    [InlineData("let n = Generics.Bound(\"a\")", "var n = Generics.Bound(\"a\");")]
    [InlineData("let n = Generics.Bound(1)", "var n = Generics.Bound(1);")]
    [InlineData("let n = Generics.Value(1)", "var n = Generics.Value(1);")]
    [InlineData("let n = Generics.Value(\"a\")", "var n = Generics.Value(\"a\");")]
    // Lambdas: their parameter types come from type arguments inferred before them, and what they return infers more.
    [InlineData("let h = Generics.Chain(\"1:15:30\", func(s) = TimeSpan.Parse(s), func(t) = t.TotalHours)", "var h = Generics.Chain(\"1:15:30\", s => TimeSpan.Parse(s), t => t.TotalHours);")]
    [InlineData("let n = Generics.Feed(func(a: Animal) { }, new Cat())", "var n = Generics.Feed((Animal a) => { }, new Cat());")]
    [InlineData("let n = Generics.Typed(func(x) = x, 1)", "var n = Generics.Typed(x => x, 1);")]
    [InlineData("let n = Generics.Call(func() = 1.5)", "var n = Generics.Call(() => 1.5);")]
    [InlineData("let n = Generics.Call(func() -> long = 1)", "var n = Generics.Call(long () => 1);")]
    [InlineData("let n = Generics.Call(Generics.Seven)", "var n = Generics.Call(Generics.Seven);")]
    // .NET's own.
    [InlineData("let s = string.Join(\", \", new List<int>())", "var s = string.Join(\", \", new List<int>());")]
    [InlineData("let s = string.Join(\", \", new List<string>())", "var s = string.Join(\", \", new List<string>());")]
    [InlineData("let a = new array<int>(3)\nlet i = Array.IndexOf(a, 2)", "var a = new int[3]; var i = Array.IndexOf(a, 2);")]
    [InlineData("let e = Array.Empty<string>()", "var e = Array.Empty<string>();")]
    [InlineData("let r = Enumerable.Repeat(\"a\", 3)", "var r = Enumerable.Repeat(\"a\", 3);")]
    [InlineData("let r = Enumerable.Repeat(1.5, 3)", "var r = Enumerable.Repeat(1.5, 3);")]
    [InlineData("let e = Enumerable.Empty<int>()", "var e = Enumerable.Empty<int>();")]
    [InlineData("let list = new List<int>()\nlet w = Enumerable.Where(list, func(x) = x > 1)", "var list = new List<int>(); var w = Enumerable.Where(list, x => x > 1);")]
    [InlineData("let list = new List<int>()\nlet w = Enumerable.Where(list, func(x, i) = x > i)", "var list = new List<int>(); var w = Enumerable.Where(list, (x, i) => x > i);")]
    [InlineData("let list = new List<int>()\nlet s = Enumerable.Select(list, func(x) = x.ToString())", "var list = new List<int>(); var s = Enumerable.Select(list, x => x.ToString());")]
    [InlineData("let list = new List<int>()\nlet s = Enumerable.Sum(list, func(x) = x * 0.5)", "var list = new List<int>(); var s = Enumerable.Sum(list, x => x * 0.5);")]
    [InlineData("let list = new List<int>()\nlet s = Enumerable.Sum(list, func(x) = x)", "var list = new List<int>(); var s = Enumerable.Sum(list, x => x);")]
    [InlineData("let list = new List<int>()\nlet m = Enumerable.Max(list)", "var list = new List<int>(); var m = Enumerable.Max(list);")]
    [InlineData("let words = new List<string>()\nlet m = Enumerable.Max(words)", "var words = new List<string>(); var m = Enumerable.Max(words);")]
    [InlineData("let list = new List<int>()\nlet t = Enumerable.Aggregate(list, 0, func(sum, x) = sum + x)", "var list = new List<int>(); var t = Enumerable.Aggregate(list, 0, (sum, x) => sum + x);")]
    [InlineData("let list = new List<int>()\nlet d = Enumerable.ToDictionary(list, func(x) = x, func(x) = x.ToString())", "var list = new List<int>(); var d = Enumerable.ToDictionary(list, x => x, x => x.ToString());")]
    [InlineData("let words = new List<string>()\nlet all = Enumerable.Concat(words, new List<object>())", "var words = new List<string>(); var all = Enumerable.Concat(words, new List<object>());")]
    [InlineData("let list = new List<object>()\nlet c = Enumerable.Cast<int>(list)", "var list = new List<object>(); var c = Enumerable.Cast<int>(list);")]
    [InlineData("let a = new array<int>(3)\nlet t = Array.ConvertAll(a, func(x) = x.ToString())", "var a = new int[3]; var t = Array.ConvertAll(a, x => x.ToString());")]
    [InlineData("let a = new array<int>(3)\nArray.Sort(a, func(x, y) = y - x)", "var a = new int[3]; Array.Sort(a, (x, y) => y - x);")]
    [InlineData("let a = new array<int>(3)\nlet f = Array.Find(a, func(x) = x > 2)", "var a = new int[3]; var f = Array.Find(a, x => x > 2);")]
    [InlineData("let list = new List<int>()\nlet d = list.ConvertAll(func(x) = x * 2.5)", "var list = new List<int>(); var d = list.ConvertAll(x => x * 2.5);")]
    [InlineData("let t = Tuple.Create(1, \"a\")", "var t = Tuple.Create(1, \"a\");")]
    [InlineData("let d = Enum.Parse<DayOfWeek>(\"Monday\")", "var d = Enum.Parse<DayOfWeek>(\"Monday\");")]
    [InlineData("let r = Generics.Make<Random>()", "var r = Generics.Make<Random>();")]
    public void ChoosesTheSameFunctionAndTypeArgumentsAsCSharp(string nyxel, string csharp) =>
        Assert.Equal(RoslynChoice(csharp), NyxelChoice(nyxel));

    /// <summary>A literal follows the typed arguments in inference too (ADR-0037); C# needs the suffix to infer the same.</summary>
    [Theory]
    [InlineData("let w = new array<float>(3)\nlet i = Array.IndexOf(w, 0.5)", "var w = new float[3]; var i = Array.IndexOf(w, 0.5f);")]
    [InlineData("let x: float = 1\nlet m = Generics.Both(x, 0.5)", "float x = 1; var m = Generics.Both(x, 0.5f);")]
    [InlineData("let b: byte = 1\nlet m = Generics.Both(b, 1)", "byte b = 1; var m = Generics.Both(b, (byte)1);")]
    [InlineData("let r = Enumerable.Repeat<long>(1, 3)", "var r = Enumerable.Repeat<long>(1L, 3);")]
    // T follows x; U has only the literal, which gives it its default type.
    [InlineData("let x: float = 1\nlet m = Generics.Mixed(x, 1, 0.5)", "float x = 1; var m = Generics.Mixed(x, 1, 0.5f);")]
    // The literal waits for what the lambda returns.
    [InlineData("let x: float = 1\nlet m = Generics.Later(func() = x, 0.5)", "float x = 1; var m = Generics.Later(() => x, 0.5f);")]
    public void ALiteralFollowsTheInferredType(string nyxel, string csharp) =>
        Assert.Equal(RoslynChoice(csharp), NyxelChoice(nyxel));

    [Theory]
    [InlineData("let s: string? = null\nlet r = Enumerable.Repeat(s, 2)", "r", "IEnumerable<string?>")]
    [InlineData("let s: string? = null\nlet r = Generics.Both(\"a\", s)", "r", "string?")]
    [InlineData("let n: int? = null\nlet r = Generics.Both(1, n)", "r", "int?")]
    [InlineData("let list = new List<int>()\nlet r = Enumerable.Select(list, func(x) = x > 1)", "r", "IEnumerable<bool>")]
    [InlineData("let f: func(int) -> int = Generics.Identity", "f", "func(int) -> int")]
    [InlineData("let f: func(array<int>) -> List<int> = Enumerable.ToList", "f", "func(array<int>) -> List<int>")]
    public void TheTypeArgumentsGiveTheTypes(string statements, string name, string type) =>
        Assert.Equal(type, TypeOf(Bind(statements), name));

    [Theory]
    [InlineData("let e = Array.Empty()", "NYX2111 8:9")]
    // The lambda's body has an error with the parameter type inferred so far: that is what is reported.
    [InlineData("let list = new List<int>()\nlet s = Enumerable.Select(list, func(x) = x.Foo)", "NYX2007 9:45")]
    [InlineData("let d = Enum.Parse<string>(\"a\")", "NYX2112 8:9")]
    [InlineData("let e = Array.Empty<int, int>()", "NYX2113 8:15")]
    [InlineData("let list = new List<int>()\nlet n = list.Count<int>", "NYX2113 9:14")]
    [InlineData("let f: func() -> int = Array.Empty", "NYX2109 8:24")]
    public void ReportsAMistake(string statements, string expected) =>
        Assert.Equal([expected], [.. Compile(statements).GetDiagnostics().Select(Format)]);

    [Theory]
    // ADR-0031: a T? can't be the type argument of a type parameter whose constraints rule null out (C# warns).
    [InlineData("let s: string? = null\nlet n = Generics.NotNull(s)", "NYX2112 9:9")]
    [InlineData("let s: string? = null\nlet n = Generics.Bound(s)", "NYX2112 9:9")]
    [InlineData("let r = Generics.Make<Animal>()", "")]
    [InlineData("let r = Generics.Make<Shape>()", "NYX2112 8:9")]
    [InlineData("let r = Generics.Make<Uri>()", "NYX2112 8:9")]
    public void ChecksTheConstraints(string statements, string expected) =>
        Assert.Equal(expected == "" ? [] : [expected], [.. Compile(statements).GetDiagnostics().Select(Format)]);

    [Fact]
    public void TheMessageSaysWhichTypeArgumentsToWrite()
    {
        var diagnostic = Assert.Single(Compile("let e = Array.Empty()").GetDiagnostics());
        Assert.Equal("Can't work out the type arguments of 'Array.Empty<T>() -> array<T>' from the arguments; write them: 'Array.Empty<T>(...)'.", diagnostic.Message);
    }

    [Fact]
    public void TheMessageSaysWhichConstraint()
    {
        var diagnostic = Assert.Single(Compile("let d = Enum.Parse<string>(\"a\")").GetDiagnostics());
        Assert.Equal("'string' can't be the type argument 'TEnum' of 'Enum.Parse<TEnum>(value: string) -> TEnum': it must be a struct or an enum, without '?'.", diagnostic.Message);
    }

    [Theory]
    // ADR-0031: .NET's covariant and contravariant interfaces and function types convert as in C#.
    [InlineData("let cats = new List<Cat>()\nlet all: IEnumerable<Animal> = cats")]
    [InlineData("let any: func(Animal) = func(a) { }\nlet one: func(Cat) = any")]
    [InlineData("let make: func() -> Cat = func() = new Cat()\nlet some: func() -> Animal = make")]
    public void VarianceConvertsAsInCSharp(string statements) => Bind(statements);

    [Theory]
    [InlineData("let cats = new List<Cat>()\nlet all: List<Animal> = cats", "NYX2008 9:25")]
    [InlineData("let numbers = new List<int>()\nlet all: IEnumerable<object> = numbers", "NYX2008 9:32")]
    [InlineData("let one: func(Cat) = func(c) { }\nlet any: func(Animal) = one", "NYX2008 9:25")]
    public void VarianceHasItsLimits(string statements, string expected) =>
        Assert.Equal([expected], [.. Compile(statements).GetDiagnostics().Select(Format)]);

    /// <summary>C# functions whose overloads only generic rules tell apart, in a library both sides reference.</summary>
    private const string Library = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        namespace Lib;
        public class Animal { }
        public class Cat : Animal { }
        public abstract class Shape { }
        public static class Generics
        {
            public static int Pick(object o) => 1;
            public static int Pick<T>(T x) => 2;
            public static int Pick(string s) => 3;
            public static int Spec<T>(T x) => 1;
            public static int Spec<T>(List<T> x) => 2;
            public static int Optional<T>(T x, int y = 0) => 1;
            public static int Optional(int x) => 2;
            public static T Both<T>(T a, T b) => a;
            public static int Bound<T>(T a) where T : class => 1;
            public static int Bound(object a) => 2;
            public static int Value<T>(T a) where T : struct => 1;
            public static int Value(object a) => 2;
            public static int NotNull<T>(T a) where T : notnull => 1;
            public static T Make<T>() where T : new() => new T();
            public static T First<T>(IEnumerable<T> items) => default!;
            public static int Merge<T>(IEnumerable<T> a, IEnumerable<T> b) => 1;
            public static TOut Chain<TIn, TMid, TOut>(TIn value, Func<TIn, TMid> first, Func<TMid, TOut> second) => second(first(value));
            public static int Feed<T>(Action<T> action, T value) => 1;
            public static int Typed<T>(Func<T, T> f, T x) => 1;
            public static T Call<T>(Func<T> f) => f();
            public static int Seven() => 7;
            public static T Identity<T>(T x) => x;
            public static T Mixed<T, U>(T a, U b, T c) => a;
            public static T Later<T>(Func<T> f, T x) => x;
        }
        """;

    private static readonly Lazy<MetadataReference> LibraryReference = new(() =>
    {
        var compilation = CSharpCompilation.Create("Lib", [CSharpSyntaxTree.ParseText(Library)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    });

    private static NyxelCompilation Compile(string statements)
    {
        var source = "import System\nimport System.Collections.Generic\nimport System.Linq\nimport Lib\n\nclass C {\n    func F(self) {\n" + statements + "\n    }\n}\n";
        return NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(source, "test.nyxel")], [.. References, LibraryReference.Value]);
    }

    private static BoundBlock Bind(string statements)
    {
        var compilation = Compile(statements);
        Assert.True(compilation.GetDiagnostics().IsEmpty, "Unexpected diagnostics:\n" + string.Join("\n", compilation.GetDiagnostics()));
        return Body(compilation, "F");
    }

    /// <summary>The function the outermost call in the last statement chose, with its type arguments as C# writes them.</summary>
    private static string NyxelChoice(string statements)
    {
        var last = Bind(statements).Statements[^1];
        var method = last.DescendantsAndSelf().OfType<BoundCall>().First().Method;
        var id = ((MetadataMethodSymbol)method.OriginalDefinition).RoslynSymbol.GetDocumentationCommentId();
        return $"{id} <{string.Join(", ", method.TypeArguments.Select(Lowerer.TypeName))}>";
    }

    private static string RoslynChoice(string statements)
    {
        var tree = CSharpSyntaxTree.ParseText("using System; using System.Collections.Generic; using System.Linq; using Lib; class C { void F() { " + statements + " } }");
        var compilation = CSharpCompilation.Create("Probe", [tree], [.. References, LibraryReference.Value], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var model = compilation.GetSemanticModel(tree);
        var statement = tree.GetRoot().DescendantNodes().OfType<BlockSyntax>().First().Statements[^1];
        var call = statement.DescendantNodes().OfType<InvocationExpressionSyntax>().First();
        var method = (IMethodSymbol?)model.GetSymbolInfo(call).Symbol;
        Assert.NotNull(method);
        return $"{method.OriginalDefinition.GetDocumentationCommentId()} <{string.Join(", ", method.TypeArguments.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))}>";
    }
}
