using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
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
/// Calling extensions (ADR-0014, ADR-0051): C#'s extension methods and the members of C# 14 extension blocks. Each call
/// written in Nyxel and in C# must choose the same function with the same type arguments as Roslyn; a literal that
/// follows a typed argument through a reference conversion is compared with C# that writes the suffix.
/// </summary>
[Collection(nameof(ConsoleCollection))]
public class ExtensionTests
{
    [Theory]
    // LINQ on the value before the dot.
    [InlineData("let list = new List<int>()\nlet w = list.Where(func(x) = x > 1)", "var list = new List<int>(); var w = list.Where(x => x > 1);")]
    [InlineData("let list = new List<int>()\nlet s = list.Select(func(x) = x.ToString())", "var list = new List<int>(); var s = list.Select(x => x.ToString());")]
    [InlineData("let list = new List<int>()\nlet s = list.Where(func(x) = x > 1).Select(func(x) = x * 0.5).ToList()", "var list = new List<int>(); var s = list.Where(x => x > 1).Select(x => x * 0.5).ToList();")]
    [InlineData("let list = new List<int>()\nlet o = list.OrderBy(func(x) = -x)", "var list = new List<int>(); var o = list.OrderBy(x => -x);")]
    [InlineData("let list = new List<int>()\nlet t = list.Aggregate(0, func(sum, x) = sum + x)", "var list = new List<int>(); var t = list.Aggregate(0, (sum, x) => sum + x);")]
    [InlineData("let words = new List<string>()\nlet m = words.Max()", "var words = new List<string>(); var m = words.Max();")]
    [InlineData("let list = new List<int>()\nlet s = list.Sum()", "var list = new List<int>(); var s = list.Sum();")]
    [InlineData("let list = new List<int>()\nlet s = list.Select<int, string>(func(x) = x.ToString())", "var list = new List<int>(); var s = list.Select<int, string>(x => x.ToString());")]
    // The type's own function first; when none of them applies, the extensions (ADR-0051).
    [InlineData("let list = new List<int>()\nlet c = list.Contains(3)", "var list = new List<int>(); var c = list.Contains(3);")]
    [InlineData("let list = new List<int>()\nlet c = list.Contains(3, EqualityComparer<int>.Default)", "var list = new List<int>(); var c = list.Contains(3, EqualityComparer<int>.Default);")]
    [InlineData("let list = new List<int>()\nlet n = list.Count()", "var list = new List<int>(); var n = list.Count();")]
    [InlineData("let b = new Box()\nlet n = b.Add(1)", "var b = new Box(); var n = b.Add(1);")]
    [InlineData("let b = new Box()\nlet n = b.Add(1, 2)", "var b = new Box(); var n = b.Add(1, 2);")]
    // The receiver as it is, as a base type or interface, or boxed; the more specific one is better.
    [InlineData("let d = new Cat().Describe()", "var d = new Cat().Describe();")]
    [InlineData("let a: Animal = new Cat()\nlet d = a.Describe()", "Animal a = new Cat(); var d = a.Describe();")]
    [InlineData("let d = 5.Boxed()", "var d = 5.Boxed();")]
    [InlineData("let d = 5.Twice()", "var d = 5.Twice();")]
    [InlineData("let c = new Cat().Also(func(x) { })", "var c = new Cat().Also(x => { });")]
    // A T? before the dot takes an extension whose first parameter takes null.
    [InlineData("let s: string? = null\nlet n = s.Len()", "string? s = null; var n = s.Len();")]
    [InlineData("let s: string? = null\nlet span = s.AsSpan()", "string? s = null; var span = s.AsSpan();")]
    // By 'in' and 'ref'.
    [InlineData("let c = new Counter()\nlet n = c.Peek()", "var c = new Counter(); var n = c.Peek();")]
    [InlineData("var c = new Counter()\nc.Bump()", "var c = new Counter(); c.Bump();")]
    // The function of a C# 14 extension block, and its static one.
    [InlineData("let list = new List<int>()\nlet n = list.Doubled()", "var list = new List<int>(); var n = list.Doubled();")]
    [InlineData("let made = List<string>.Make()", "var made = List<string>.Make();")]
    public void ChoosesTheSameFunctionAsCSharp(string nyxel, string csharp) =>
        Assert.Equal(RoslynChoice(csharp), NyxelChoice(nyxel));

    /// <summary>
    /// A literal follows a typed argument that goes in through a reference conversion or boxing (ADR-0051 decision 4),
    /// the value before the dot too; C# needs the suffix to choose the same.
    /// </summary>
    [Theory]
    [InlineData("let w = new array<float>(3)\nlet c = Enumerable.Contains(w, 0.5)", "var w = new float[3]; var c = Enumerable.Contains(w, 0.5f);")]
    [InlineData("let speeds = new List<float>()\nlet more = speeds.Append(1.0)", "var speeds = new List<float>(); var more = speeds.Append(1.0f);")]
    [InlineData("let h = new Cat().Hit(0.5)", "var h = new Cat().Hit(0.5f);")]
    [InlineData("let h = Ext.Hit(new Cat(), 0.5)", "var h = Ext.Hit(new Cat(), 0.5f);")]
    public void ALiteralFollowsThroughAReferenceConversion(string nyxel, string csharp) =>
        Assert.Equal(RoslynChoice(csharp), NyxelChoice(nyxel));

    /// <summary>
    /// C# 14 converts an array before the dot to a span (first-class spans) and chooses MemoryExtensions.Contains;
    /// Nyxel doesn't have that conversion yet (semantic-analysis.md, known limits) and chooses Enumerable.Contains,
    /// as C# 13 does. Both give the same answer.
    /// </summary>
    [Theory]
    [InlineData("let a = new array<int>(3)\nlet c = a.Contains(2)", "var a = new int[3]; var c = a.Contains(2);")]
    [InlineData("let w = new array<float>(3)\nlet c = w.Contains(0.5)", "var w = new float[3]; var c = w.Contains(0.5f);")]
    public void AnArrayIsNoSpanYet(string nyxel, string csharp) =>
        Assert.Equal(RoslynChoice(csharp, LanguageVersion.CSharp13), NyxelChoice(nyxel));

    /// <summary>The file's own namespace is a layer before the imports (ADR-0051, as types are found, ADR-0033).</summary>
    [Fact]
    public void TheFilesOwnNamespaceComesBeforeTheImports()
    {
        var source = "namespace Game\n\nimport Lib\n\nclass C {\n    func F(self) {\n        let d = 5.Twice()\n    }\n}\n";
        var compilation = NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(source, "test.nyxel")], [.. References, LibraryReference.Value]);
        Assert.Empty(compilation.GetDiagnostics());
        var call = Body(compilation, "F").DescendantsAndSelf().OfType<BoundCall>().Single();
        Assert.Equal("Game.GameExt", Lowerer.TypeName(call.Method.ContainingType).Replace("global::", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("let list = new List<int>()\nlet s = list.Second", "s", "int")]
    [InlineData("let words = new List<string>()\nlet s = words.Second", "s", "string?")]
    [InlineData("let c = new Counter()\nlet t = c.Tripled", "t", "int")]
    [InlineData("let a = List<int>.Answer", "a", "int")]
    [InlineData("let list = new List<int>()\nlet w = list.Where(func(x) = x > 1)", "w", "IEnumerable<int>")]
    [InlineData("let words: List<string>? = null\nlet n = words?.Count()", "n", "int?")]
    public void ExtensionsGiveTheirTypes(string statements, string name, string type) =>
        Assert.Equal(type, TypeOf(Bind(statements), name));

    [Theory]
    // The value before the dot isn't converted to another number type, nor wrapped into a T?.
    [InlineData("let n: long = 5\nlet d = n.Twice()", "NYX2114 10:11")]
    [InlineData("let d = \"a\".Twice()", "NYX2114 9:13")]
    [InlineData("let d = 2.Halve()", "NYX2114 9:11")]
    [InlineData("let list = new List<int>()\nlet w = 5.Where(func(x) = x > 1)", "NYX2114 10:11")]
    // A T? needs an extension that takes null.
    [InlineData("let s: string? = null\nlet n = s.LenNotNull()", "NYX2057 10:9")]
    [InlineData("let words: List<string>? = null\nlet n = words.Count()", "NYX2057 10:9")]
    [InlineData("let n: int? = null\nlet v = n.GetValueOrDefault()", "NYX2057 10:9")]
    [InlineData("let words: List<string>? = null\nlet s = words.Second", "NYX2057 10:9")]
    // By 'ref', the struct must be one that can change (ADR-0032).
    [InlineData("let c = new Counter()\nc.Bump()", "NYX2081 10:1")]
    [InlineData("Ext.Make().Bump()", "NYX2080 9:1")]
    [InlineData("let c = new Counter()\nc.Stored = 3", "NYX2081 10:1")]
    // Arguments that no extension takes.
    [InlineData("let list = new List<int>()\nlet w = list.Where(5)", "NYX2116 10:9")]
    [InlineData("let list = new List<int>()\nlet w = list.Wher(func(x) = x > 1)", "NYX2007 10:14")]
    [InlineData("let list = new List<int>()\nlist.Second = 3", "NYX2029 10:1")]
    [InlineData("let list = new List<int>()\nlet f = list.Any", "NYX2012 10:9")]
    [InlineData("let list = new List<int>()\nlet f: func() -> bool = list.Any", "NYX2001 10:25")]
    [InlineData("var c = new Counter()\nc.Stored += 1", "NYX2001 10:10")]
    public void ReportsAMistake(string statements, string expected) =>
        Assert.Equal([expected], [.. Compile(statements).GetDiagnostics().Select(Format)]);

    [Fact]
    public void AMissingImportIsNamed()
    {
        var source = "import System.Collections.Generic\n\nclass C {\n    func F(self) {\n        let list = new List<int>()\n        let w = list.Where(func(x) = x > 1)\n    }\n}\n";
        var diagnostic = Assert.Single(NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(source, "test.nyxel")], References).GetDiagnostics());
        Assert.Equal("NYX2115 6:22", Format(diagnostic));
        Assert.Equal("'List<int>' has no member named 'Where'; there is an extension 'Where' in 'System.Linq': add 'import System.Linq'.", diagnostic.Message);
    }

    [Fact]
    public void ANamespaceImportedUnderAnAliasBringsNoExtensions()
    {
        var source = "import System.Collections.Generic\nimport System.Linq under L\n\nclass C {\n    func F(self) {\n        let list = new List<int>()\n        let w = list.Where(func(x) = x > 1)\n    }\n}\n";
        Assert.Equal(["NYX2115 7:22"], [.. NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(source, "test.nyxel")], References).GetDiagnostics().Select(Format)]);
    }

    [Fact]
    public void TheMessageSaysHowToConvertTheValue()
    {
        var diagnostic = Assert.Single(Compile("let n: long = 5\nlet d = n.Twice()").GetDiagnostics());
        Assert.Equal("'Twice' is an extension of 'int', not of 'long'; the value before '.' isn't converted to another type: write '(n as int).Twice'.", diagnostic.Message);
    }

    /// <summary>
    /// Extensions lowered to the static calls they are (lowering.md), and run: a C# 14 block's property, setter and
    /// static member, a struct by 'ref', and <c>?.</c> before an extension, which C#'s <c>?.</c> can't write.
    /// </summary>
    [Fact]
    public void ExtensionsRun()
    {
        var output = Run("""
            var list = new List<int>()
            list.Add(4)
            list.Add(7)
            Console.WriteLine(list.Second)
            Console.WriteLine(list.Doubled())
            Console.WriteLine(List<int>.Make().Count)
            Console.WriteLine(List<int>.Answer)
            var c = new Counter()
            c.Bump()
            c.Bump()
            c.Stored = c.Stored + 10
            Console.WriteLine($"{c.Value} {c.Tripled} {c.Peek()}")
            let maybe: List<int>? = list
            Console.WriteLine(maybe?.Count())
            Console.WriteLine(maybe?.Where(func(x) = x > 5).Count())
            let none: List<int>? = null
            Console.WriteLine(none?.Second == null)
            let box: Box? = new Box()
            box?.Reset()
            let text: string? = null
            Console.WriteLine(text.Len())
            """);
        Assert.Equal("7\n4\n0\n42\n12 36 12\n2\n1\nTrue\nreset\n0\n", output);
    }

    /// <summary>C# extensions whose choice the rules of ADR-0051 tell apart, in a library both sides reference.</summary>
    private const string Library = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        namespace Lib
        {
            public class Animal { }
            public class Cat : Animal { }
            public struct Counter { public int Value; }
            public class Box
            {
                public int Add(int x) => 1;
            }
            public static class Ext
            {
                public static int Twice(this int x) => x * 2;
                public static float Halve(this float x) => x / 2;
                public static string Describe(this Animal a) => "animal";
                public static string Describe(this Cat c) => "cat";
                public static string Boxed(this object o) => "object";
                public static T Also<T>(this T x, Action<T> action) { action(x); return x; }
                public static int Len(this string? s) => s?.Length ?? 0;
                public static int LenNotNull(this string s) => s.Length;
                public static int Add(this Box b, int x, int y) => 2;
                public static void Reset(this Box b) => Console.WriteLine("reset");
                public static void Bump(this ref Counter c) => c.Value++;
                public static int Peek(this in Counter c) => c.Value;
                public static Counter Make() => default;
                public static string Hit(this Animal a, float x) => "float";
                public static string Hit(this object a, double x) => "double";
                extension<T>(List<T> list)
                {
                    public T? Second => list.Count > 1 ? list[1] : default;
                    public int Doubled() => list.Count * 2;
                    public static List<T> Make() => new();
                }
                extension(Counter c)
                {
                    public int Tripled => c.Value * 3;
                }
                extension(ref Counter c)
                {
                    public int Stored { get => c.Value; set => c.Value = value; }
                }
                extension(IEnumerable<int>)
                {
                    public static int Answer => 42;
                }
            }
        }
        namespace Game
        {
            public static class GameExt
            {
                public static string Twice(this int x) => "game";
            }
        }
        """;

    private static readonly Lazy<(MetadataReference Reference, byte[] Image)> LibraryAssembly = new(() =>
    {
        var compilation = CSharpCompilation.Create("ExtensionLib", [CSharpSyntaxTree.ParseText(Library, new CSharpParseOptions(LanguageVersion.Preview))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return (MetadataReference.CreateFromImage(stream.ToArray()), stream.ToArray());
    });

    private static readonly Lazy<MetadataReference> LibraryReference = new(() => LibraryAssembly.Value.Reference);

    private static NyxelCompilation Compile(string statements, OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
    {
        var source = "import System\nimport System.Collections.Generic\nimport System.Linq\nimport Lib\n\nclass C {\n    static func Main() { }\n    func F(self) {\n" + statements + "\n    }\n}\n";
        return NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(source, "test.nyxel")], [.. References, LibraryReference.Value], outputKind);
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

    /// <summary>
    /// Roslyn's choice for the same call, as the static method it is: an extension method reduced to its receiver is
    /// taken back to the method, and a function of an extension block to the method C# implements it with, whose type
    /// arguments are the block's and then its own.
    /// </summary>
    private static string RoslynChoice(string statements, LanguageVersion version = LanguageVersion.Preview)
    {
        var tree = CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using System.Collections.Generic; using System.Linq; using Lib; class C { void F() { " + statements + " } }",
            new CSharpParseOptions(version));
        var compilation = CSharpCompilation.Create("Probe", [tree], [.. References, LibraryReference.Value], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var model = compilation.GetSemanticModel(tree);
        var statement = tree.GetRoot().DescendantNodes().OfType<BlockSyntax>().First().Statements[^1];
        var call = statement.DescendantNodes().OfType<InvocationExpressionSyntax>().First();
        var method = (IMethodSymbol?)model.GetSymbolInfo(call).Symbol;
        Assert.NotNull(method);
        IEnumerable<ITypeSymbol> typeArguments = method.TypeArguments;
        if (method.ReducedFrom is not null)
        {
            method = method.GetConstructedReducedFrom()!;
            typeArguments = method.TypeArguments;
        }
        else if (method.ContainingType.IsExtension)
        {
            typeArguments = method.ContainingType.TypeArguments.Concat(method.TypeArguments);
            method = method.OriginalDefinition.AssociatedExtensionImplementation!;
        }
        return $"{method.OriginalDefinition.GetDocumentationCommentId()} <{string.Join(", ", typeArguments.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))}>";
    }

    /// <summary>Statements in a program's <c>Main</c>, compiled, run in a collectible load context with the library, and what they printed.</summary>
    private static string Run(string statements)
    {
        var indented = string.Join("\n", statements.Split('\n').Select(line => "        " + line));
        var source = "import System\nimport System.Collections.Generic\nimport System.Linq\nimport Lib\n\nclass Program {\n    static func Main() {\n" + indented + "\n    }\n}\n";
        var compilation = NyxelCompilation.Create("ExtensionsRun", [NyxelSyntaxTree.Parse(source, "test.nyxel")], [.. References, LibraryReference.Value], OutputKind.ConsoleApplication);
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe, null);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + compilation.EmitCSharp());
        pe.Position = 0;

        var context = new AssemblyLoadContext("ExtensionsRun", isCollectible: true);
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
