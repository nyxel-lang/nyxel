using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nyxel.Compiler.Binding;
using Nyxel.Compiler.Symbols;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;
using SymbolDisplay = Nyxel.Compiler.Symbols.SymbolDisplay;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Lambdas and function types (ADR-0012, ADR-0017): the function type gives a lambda its types, a lambda without one
/// has the type of what it is, overloads that take function types are chosen as C# chooses them, and a <c>var</c> a
/// lambda uses isn't narrowed (ADR-0042).
/// </summary>
public class LambdaTests
{
    [Theory]
    [InlineData("let f: func(int) -> bool = func(x) = x > 0", "f", "func(int) -> bool")]
    [InlineData("let f = func(a: int, b: int) = a + b", "f", "func(int, int) -> int")]
    [InlineData("let f = func(s: string) = Console.WriteLine(s)", "f", "func(string)")]
    [InlineData("let f = func() { }", "f", "func()")]
    [InlineData("let f = func(x: int) -> long = x", "f", "func(int) -> long")]
    // The values returned meet in one type: int converts to long.
    [InlineData("let f = func(x: int) {\nif x > 0 { return x }\nlet big: long = 1\nreturn big\n}", "f", "func(int) -> long")]
    [InlineData("let f = func(s: string) {\nif s == \"\" { return null }\nreturn s\n}", "f", "func(string) -> string?")]
    [InlineData("let p: Predicate<int> = func(x) = x > 0", "p", "Predicate<int>")]
    [InlineData("let f: func(int) -> int = Math.Abs", "f", "func(int) -> int")]
    public void TheFunctionTypeGivesTheLambdaItsTypes(string statements, string name, string type) =>
        Assert.Equal(type, TypeOf(BindClean(statements), name));

    [Fact]
    public void ALiteralReturnedTakesTheReturnType()
    {
        var lambda = Assert.IsType<BoundLambda>(ValueOf(BindClean("let f: func() -> float = func() = 1"), "f"));
        var returned = Assert.IsType<BoundReturn>(Assert.Single(lambda.Body.Statements));
        Assert.Equal("float", SymbolDisplay.FormatType(returned.Value!.Type));
    }

    [Theory]
    [InlineData("let f = func(x) = x", "NYX2100 6:14")]
    [InlineData("let f: func(int) -> int = func(a, b) = a", "NYX2101 6:31")]
    [InlineData("let f: func(int) -> int = func(x: string) = 1", "NYX2102 6:35")]
    [InlineData("let f: func(int) -> int = func(x) -> long = x", "NYX2103 6:38")]
    [InlineData("let f: func(int) = func(x) { return x }", "NYX2106 6:37")]
    [InlineData("let f: func(int) -> int = func(x) { return }", "NYX2107 6:37")]
    [InlineData("let f: func(int) -> int = func(x) { if x > 0 { return 1 } }", "NYX2105 6:27")]
    [InlineData("let f = func(x: int) {\nif x > 0 { return 1 }\nreturn \"x\"\n}", "NYX2104 6:9")]
    [InlineData("let n: int = func() = 1", "NYX2008 6:14")]
    [InlineData("let n: int = func(x) = 1", "NYX2099 6:14")]
    [InlineData("let f: func(int) = func(x) = x + 1", "NYX2038 6:30")]
    // The body is bound with the parameter's type: a string has no Length here.
    [InlineData("let list = new List<int>()\nlist.RemoveAll(func(x) = x.Length > 2)", "NYX2007 7:28")]
    // break and continue don't leave a lambda; return leaves the lambda, not the function.
    [InlineData("for i in 0..<3 {\nlet f = func() { break }\n}", "NYX2037 7:18")]
    // A lambda's parameters and locals take no name visible around it (ADR-0036).
    [InlineData("let x = 1\nlet f = func(x: int) = x", "NYX2031 7:14")]
    [InlineData("let f = func(a: int) {\nlet a = 2\n}", "NYX2031 7:5")]
    [InlineData("let f: func(int) -> int = Math.Max", "NYX2109 6:27")]
    [InlineData("let f = Math.Abs", "NYX2012 6:9")]
    [InlineData("let f: func(int) -> int = func(x) = x\nlet n: int = f(\"a\")", "NYX2008 7:16")]
    [InlineData("let f: func(int)? = null\nf(1)", "NYX2057 7:1")]
    public void ReportsAMistake(string statements, string expected) =>
        Assert.Equal([expected], DiagnosticsOf(InFunction(statements)));

    // ADR-0050: a type written on a lambda is the function type's exactly, ? included, at any depth.
    [Theory]
    [InlineData("let f: func(string?) -> int = func(s: string) = s.Length", "NYX2102 6:39")]
    [InlineData("let g: func(string) -> int = func(s: string?) = 0", "NYX2102 6:38")]
    [InlineData("let h: func() -> string = func() -> string? = null", "NYX2103 6:37")]
    [InlineData("let k: func(List<string?>) = func(xs: List<string>) { }", "NYX2102 6:39")]
    // The only overload: what is wrong with the lambda is reported.
    [InlineData("let list = new List<string?>()\nlet n = list.RemoveAll(func(s: string) = s.Length > 2)", "NYX2102 7:32")]
    public void AWrittenTypeIsTheFunctionTypesExactly(string statements, string expected) =>
        Assert.Equal([expected], DiagnosticsOf(InFunction(statements)));

    [Theory]
    [InlineData("let f: func(string?) -> int = func(s) = s?.Length ?? 0")]
    [InlineData("let f: func(string?) -> int = func(s: string?) -> int = s?.Length ?? 0")]
    [InlineData("let list = new List<string?>()\nlet n = list.RemoveAll(func(s: string?) = s == null)")]
    public void AWrittenTypeThatIsTheFunctionTypesBinds(string statements) => BindClean(statements);

    // A func(...) has no parameter names: its value takes arguments by position (ADR-0049).
    [Theory]
    [InlineData("let n = f(arg1 = 5, arg2 = 3)", "NYX2110 7:11")]
    [InlineData("let n = f(5, arg2 = 3)", "NYX2110 7:14")]
    // The lambda's names aren't the function type's.
    [InlineData("let n = f(a = 5, b = 3)", "NYX2110 7:11")]
    public void AFunctionValueTakesArgumentsByPosition(string call, string expected) =>
        Assert.Equal([expected], DiagnosticsOf(InFunction("let f: func(int, int) -> int = func(a, b) = a - b\n" + call)));

    [Fact]
    public void ADelegateDeclaredInCSharpKeepsItsParameterNames()
    {
        var body = BindClean("let f: func(int, int) -> int = func(a, b) = a - b\nlet n = f(5, 3)\nlet p: Predicate<int> = func(x) = x > 0\nlet b = p(obj = 3)");
        Assert.Equal("obj", body.DescendantsAndSelf().OfType<BoundCall>().Last().Arguments.Single().Name);
    }

    [Fact]
    public void ALambdaInAStructCantUseSelf()
    {
        var source = "struct S {\n    var x: int = 0\n    func F(self) -> func() -> int {\n        return func() = self.x\n    }\n}\n";
        Assert.Equal(["NYX2108 4:25"], DiagnosticsOf(source));
    }

    // ADR-0042 ---------------------------------------------------------------------------------------------------

    [Fact]
    public void AVarALambdaUsesIsNotNarrowed()
    {
        var statements = "var target: string? = \"a\"\nlet clear = func() { target = null }\nif target != null {\nlet n = target.Length\n}";
        var diagnostic = Assert.Single(Compile(InFunction(statements)).GetDiagnostics());
        Assert.Equal("NYX2057 9:9", Format(diagnostic));
        Assert.Contains("a lambda uses 'target'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    // A let can't change: checked once, it stays checked, in the lambda too.
    [InlineData("let target: string? = \"a\"\nif target != null {\nlet f = func() = target.Length\n}")]
    // A var no lambda uses is narrowed as before.
    [InlineData("var target: string? = \"a\"\nlet f = func(x: int) = x\nif target != null {\nlet n = target.Length\n}")]
    // The lambda's own names don't count: its 'target' is its parameter.
    [InlineData("let f = func(target: string) = target.Length\nvar other: string? = \"a\"\nif other != null {\nlet n = other.Length\n}")]
    // Member names in the lambda are not the local.
    [InlineData("var count: int? = 1\nlet f = func(s: string) = s.Length\nif count != null {\nlet n = count + 1\n}")]
    public void NarrowingStillHolds(string statements) => BindClean(statements);

    // Overloads that take function types ----------------------------------------------------------------------

    [Theory]
    [InlineData("let list = new List<int>()\nlet n = list.RemoveAll(func(x) = x > 3)", "var list = new System.Collections.Generic.List<int>(); var n = list.RemoveAll(x => x > 3);")]
    [InlineData("let list = new List<int>()\nlist.Sort(func(a, b) = a - b)", "var list = new System.Collections.Generic.List<int>(); list.Sort((a, b) => a - b);")]
    [InlineData("let list = new List<int>()\nlet i = list.FindIndex(func(x) = x > 3)", "var list = new System.Collections.Generic.List<int>(); var i = list.FindIndex(x => x > 3);")]
    [InlineData("let t = new System.Threading.Thread(func() { })", "var t = new System.Threading.Thread(() => { });")]
    [InlineData("let t = new System.Threading.Thread(func(o) { })", "var t = new System.Threading.Thread(o => { });")]
    [InlineData("let n = Overloads.Run(func() = 1)", "var n = Overloads.Run(() => 1);")]
    [InlineData("let n = Overloads.Run(func() = 1.5)", "var n = Overloads.Run(() => 1.5);")]
    [InlineData("let n = Overloads.Take(func(s) = s.Length)", "var n = Overloads.Take(s => s.Length);")]
    [InlineData("let n = Overloads.Take(func(n) = n + 1)", "var n = Overloads.Take(n => n + 1);")]
    [InlineData("let n = Overloads.Act(func() = Console.Beep())", "var n = Overloads.Act(() => System.Console.Beep());")]
    [InlineData("let n = Overloads.Act(func() = Math.Abs(1))", "var n = Overloads.Act(() => System.Math.Abs(1));")]
    [InlineData("let n = Overloads.Act(func() = Environment.TickCount)", "var n = Overloads.Act(() => System.Environment.TickCount);")]
    [InlineData("let n = Overloads.Count(func(x) = x > 0)", "var n = Overloads.Count(x => x > 0);")]
    [InlineData("let n = Overloads.Count(func(x, y) = x > y)", "var n = Overloads.Count((x, y) => x > y);")]
    [InlineData("let n = Overloads.Widen(func() = 1)", "var n = Overloads.Widen(() => 1);")]
    [InlineData("let n = Overloads.Named(Overloads.Half)", "var n = Overloads.Named(Overloads.Half);")]
    public void ChoosesTheSameOverloadAsCSharp(string nyxel, string csharp) => Assert.Equal(RoslynChoice(csharp), NyxelChoice(nyxel));

    /// <summary>C# overloads that only the lambda's body or return type tells apart, in a library both sides reference.</summary>
    private const string Library = """
        using System;
        namespace Lib;
        public static class Overloads
        {
            public static int Run(Func<int> f) => 1;
            public static int Run(Func<double> f) => 2;
            public static int Take(Func<string, int> f) => 1;
            public static int Take(Func<int, int> f) => 2;
            public static int Act(Action a) => 1;
            public static int Act(Func<int> f) => 2;
            public static int Count(Func<int, bool> f) => 1;
            public static int Count(Func<int, int, bool> f) => 2;
            public static int Widen(Func<long> f) => 1;
            public static int Widen(Func<double> f) => 2;
            public static int Named(Func<int, int> f) => 1;
            public static int Named(Func<string, int> f) => 2;
            public static int Half(int x) => x / 2;
        }
        """;

    private static readonly Lazy<MetadataReference> LibraryReference = new(() =>
    {
        var compilation = CSharpCompilation.Create("Lib", [CSharpSyntaxTree.ParseText(Library)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        Assert.True(compilation.Emit(stream).Success);
        return MetadataReference.CreateFromImage(stream.ToArray());
    });

    /// <summary>The function the outermost call in the last statement chose.</summary>
    private static string? NyxelChoice(string statements)
    {
        var source = "import System\nimport System.Collections.Generic\nimport Lib\n\nclass C {\n    func F(self) {\n" + statements + "\n    }\n}\n";
        var compilation = NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(source, "test.nyxel")], [.. References, LibraryReference.Value]);
        Assert.True(compilation.GetDiagnostics().IsEmpty, "Unexpected diagnostics:\n" + string.Join("\n", compilation.GetDiagnostics()));
        var last = Body(compilation, "F").Statements[^1];
        var method = last.DescendantsAndSelf().Select(n => n switch
        {
            BoundCall call => call.Method,
            BoundObjectCreation creation => creation.Constructor,
            _ => null,
        }).First(m => m is not null)!;
        return ((MetadataMethodSymbol)method.OriginalDefinition).RoslynSymbol.GetDocumentationCommentId();
    }

    private static string? RoslynChoice(string statements)
    {
        var tree = CSharpSyntaxTree.ParseText("using System; using Lib; class C { void F() { " + statements + " } }");
        var compilation = CSharpCompilation.Create("Probe", [tree], [.. References, LibraryReference.Value], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var model = compilation.GetSemanticModel(tree);
        var statement = tree.GetRoot().DescendantNodes().OfType<BlockSyntax>().First().Statements[^1];
        var call = statement.DescendantNodes().First(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax);
        var method = (IMethodSymbol?)model.GetSymbolInfo(call).Symbol;
        Assert.NotNull(method);
        return method.OriginalDefinition.GetDocumentationCommentId();
    }
}
