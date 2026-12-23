using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Nyxel.Compiler.Tests.Binding.BindingTestHelpers;
using NyxelSyntaxTree = Nyxel.Compiler.Syntax.SyntaxTree;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Values of flags enums (ADR-0059): the whole value is compared with <c>==</c>, a case is looked for with
/// <c>HasFlag</c>, and <c>is</c> doesn't apply. Programs/FlagsEnums.nyxel runs them.
/// </summary>
public class FlagsEnumTests
{
    // Hits is marked, as most engine enums are; Sides is one that the engine forgot to mark (Unity's CollisionFlags).
    private const string Library = """
        using System;
        namespace Lib
        {
            [Flags] public enum Hits { None = 0, Left = 1, Right = 2, Both = 3 }
            public enum Sides { None = 0, Left = 1, Above = 2 }
        }
        """;

    private static readonly Lazy<MetadataReference> LibraryReference = new(() =>
    {
        var compilation = CSharpCompilation.Create("FlagsLib", [CSharpSyntaxTree.ParseText(Library, new CSharpParseOptions(LanguageVersion.Preview))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        Assert.True(compilation.Emit(stream).Success);
        return MetadataReference.CreateFromImage(stream.ToArray());
    });

    private const string Header = """
        import System
        import Lib

        flags enum Layer {
            case None = 0
            case Ground = 1
            case Water = 2
            case Solid = Layer.Ground | Layer.Water

            public static let Wet: Layer = Layer.Water
        }

        enum Element {
            case Fire
            case Ice
        }

        class C {
            static func F(mask: Layer, maybe: Layer?, o: object, e: Element, n: Element?, hits: Hits, sides: Sides) {

        """;

    private static string[] Messages(string statement)
    {
        var compilation = NyxelCompilation.Create("Test", [NyxelSyntaxTree.Parse(Header + statement + "\n    }\n}\n", "test.nyxel")], [.. References, LibraryReference.Value]);
        return [.. compilation.GetDiagnostics().Select(d => $"{d.Id} {d.Location.LineSpan.Start.Character + 1}: {d.Message}")];
    }

    [Theory]
    // The whole value, on either side, also an alias, a Layer? and .NET's.
    [InlineData("let a = mask == Layer.Ground or Layer.Solid != mask")]
    [InlineData("let a = mask == Layer.Wet or maybe == Layer.Ground or maybe != Layer.None")]
    [InlineData("let a = hits == Hits.Left or hits != Hits.None")]
    [InlineData("let a = (mask & Layer.Solid) != Layer.None")]
    // A case it contains.
    [InlineData("let a = mask.HasFlag(Layer.Ground) and mask.HasFlag(Layer.Wet) and mask.HasFlag(flag = mask)")]
    [InlineData("let a = maybe?.HasFlag(Layer.Ground) ?? false")]
    [InlineData("let a = o is Layer and (o == Layer.Ground or o.HasFlag(Layer.Ground))")]
    [InlineData("let ask: func(Enum) -> bool = mask.HasFlag\nlet a = ask(Layer.Ground)")]
    // An enum known only as Enum: nothing to check here.
    [InlineData("let any: Enum = mask\nlet a = any.HasFlag(Layer.None) or mask.HasFlag(any)")]
    // A match compares the whole value (ADR-0024); 'is' with the type is about the type.
    [InlineData("match mask {\n    case Ground -> {}\n    case Wet or Solid -> {}\n    case _ -> {}\n}")]
    [InlineData("let a = o is Layer")]
    // An enum that isn't marked is one like the others.
    [InlineData("let a = sides is Sides.Left or (sides & Sides.Above) is not Sides.None or sides.HasFlag(Sides.Left)")]
    public void ValuesOfFlagsEnums(string statement) => Assert.Empty(Messages(statement));

    [Theory]
    [InlineData("let a = mask is Layer.Ground", "NYX2161 9: A value of the flags enum 'Layer' can hold several cases at once, so 'is' doesn't check it; write 'mask.HasFlag(Layer.Ground)' to check whether it contains 'Ground', or 'mask == Layer.Ground' to compare the whole value.")]
    [InlineData("let a = mask is not Layer.Wet", "NYX2161 9: A value of the flags enum 'Layer' can hold several cases at once, so 'is' doesn't check it; write 'not mask.HasFlag(Layer.Wet)' to check whether it contains 'Wet', or 'mask != Layer.Wet' to compare the whole value.")]
    [InlineData("let a = (mask & Layer.Solid) is not Layer.None", "NYX2161 9: A value of the flags enum 'Layer' can hold several cases at once, so 'is' doesn't check it; write '(mask & Layer.Solid) != Layer.None'.")]
    [InlineData("let a = maybe is Layer.Ground", "NYX2161 9: A value of the flags enum 'Layer' can hold several cases at once, so 'is' doesn't check it; write 'maybe?.HasFlag(Layer.Ground) ?? false' to check whether it contains 'Ground', or 'maybe == Layer.Ground' to compare the whole value.")]
    [InlineData("let a = maybe is not Layer.Ground", "NYX2161 9: A value of the flags enum 'Layer' can hold several cases at once, so 'is' doesn't check it; write 'not (maybe?.HasFlag(Layer.Ground) ?? false)' to check whether it contains 'Ground', or 'maybe != Layer.Ground' to compare the whole value.")]
    [InlineData("let a = o is Layer.Ground", "NYX2161 9: A value of the flags enum 'Layer' can hold several cases at once, so 'is' doesn't check it; write 'o is Layer' first, then compare it with '==' or call 'HasFlag' on it.")]
    [InlineData("let a = hits is Hits.Left", "NYX2161 9: A value of the flags enum 'Hits' can hold several cases at once, so 'is' doesn't check it; write 'hits.HasFlag(Hits.Left)' to check whether it contains 'Left', or 'hits == Hits.Left' to compare the whole value.")]
    [InlineData("let a = 1 as Layer is Layer.Ground", "NYX2161 9: A value of the flags enum 'Layer' can hold several cases at once, so 'is' doesn't check it; write '(1 as Layer).HasFlag(Layer.Ground)' to check whether it contains 'Ground', or '(1 as Layer) == Layer.Ground' to compare the whole value.")]
    [InlineData("let a = e is Layer.Ground", "NYX2061 9: A value of type 'Element' is never a 'Layer.Ground'.")]
    // Every value contains 0.
    [InlineData("let a = mask.HasFlag(Layer.None)", "NYX2162 9: 'mask.HasFlag(Layer.None)' is always true, because 'Layer.None' is 0. To check for exactly that value, write 'mask == Layer.None'.")]
    [InlineData("let a = maybe?.HasFlag(Layer.None)", "NYX2162 9: 'maybe?.HasFlag(Layer.None)' is always true, because 'Layer.None' is 0. To check for exactly that value, write 'maybe == Layer.None'.")]
    [InlineData("let a = mask.HasFlag(Layer.Ground & Layer.Water)", "NYX2162 9: 'mask.HasFlag(Layer.Ground & Layer.Water)' is always true, because 'Layer.Ground & Layer.Water' is 0. To check for exactly that value, write 'mask == (Layer.Ground & Layer.Water)'.")]
    [InlineData("let a = sides.HasFlag(Sides.None)", "NYX2162 9: 'sides.HasFlag(Sides.None)' is always true, because 'Sides.None' is 0. To check for exactly that value, write 'sides is Sides.None'.")]
    // Another enum: .NET would throw.
    [InlineData("let a = mask.HasFlag(Hits.Left)", "NYX2163 22: 'Hits.Left' is a value of 'Hits', but 'HasFlag' is called on a value of 'Layer', and takes a value of the same enum.")]
    [InlineData("let a = maybe?.HasFlag(e)", "NYX2163 24: 'e' is a value of 'Element', but 'HasFlag' is called on a value of 'Layer', and takes a value of the same enum.")]
    // A Nyxel enum that isn't a flags enum: its value is one case, so there is nothing to look for in it.
    [InlineData("let a = e.HasFlag(Element.Ice)", "NYX2164 9: 'HasFlag' is for flags enums, but 'Element' isn't one: its value is a single case; write 'e is Element.Ice'. If its values are meant to combine, declare it as 'flags enum Element'.")]
    [InlineData("let a = e.HasFlag(Element.Fire)", "NYX2164 9: 'HasFlag' is for flags enums, but 'Element' isn't one: its value is a single case; write 'e is Element.Fire'. If its values are meant to combine, declare it as 'flags enum Element'.")]
    [InlineData("let a = e.HasFlag(e)", "NYX2164 9: 'HasFlag' is for flags enums, but 'Element' isn't one: its value is a single case; write 'e == e'. If its values are meant to combine, declare it as 'flags enum Element'.")]
    [InlineData("let a = e.HasFlag(Layer.Ground)", "NYX2164 9: 'HasFlag' is for flags enums, but 'Element' isn't one: its value is a single case. If its values are meant to combine, declare it as 'flags enum Element'.")]
    [InlineData("let any: Enum = e\nlet a = e.HasFlag(any)", "NYX2164 9: 'HasFlag' is for flags enums, but 'Element' isn't one: its value is a single case. If its values are meant to combine, declare it as 'flags enum Element'.")]
    [InlineData("let a = n?.HasFlag(Element.Ice)", "NYX2164 9: 'HasFlag' is for flags enums, but 'Element' isn't one: its value is a single case; write 'n is Element.Ice'. If its values are meant to combine, declare it as 'flags enum Element'.")]
    [InlineData("let ask: func(Enum) -> bool = e.HasFlag", "NYX2164 31: 'HasFlag' is for flags enums, but 'Element' isn't one: its value is a single case. If its values are meant to combine, declare it as 'flags enum Element'.")]
    // The parentheses '&' needs beside a comparison (ADR-0042), as for numbers.
    [InlineData("let a = mask & Layer.Solid != Layer.None", "NYX2068 14: '&' is applied after '!=', so this reads as 'mask & (Layer.Solid != Layer.None)'. Write '(mask & Layer.Solid) != Layer.None'.")]
    // An enum that isn't a flags enum still has its cases checked with 'is'.
    [InlineData("let a = sides == Sides.Left", "NYX2055 15: 'Sides.Left' is a case of 'Sides'; whether a value is a case is checked with 'is': write 'sides is Sides.Left'.")]
    public void Mistakes(string statement, string expected) => Assert.Equal([expected], Messages(statement));

    /// <summary>
    /// <c>HasFlag</c> written with bit operations answers as .NET's own does, for every underlying type: the call on
    /// a value known only as <c>Enum</c> is .NET's.
    /// </summary>
    [Theory]
    [InlineData("byte", "128")]
    [InlineData("sbyte", "sbyte.MinValue")]
    [InlineData("short", "short.MinValue")]
    [InlineData("ushort", "32768")]
    [InlineData("int", "int.MinValue")]
    [InlineData("uint", "2147483648")]
    [InlineData("long", "long.MinValue")]
    [InlineData("ulong", "9223372036854775808")]
    public void HasFlagAnswersAsDotNets(string underlying, string top)
    {
        var compilation = Compile($$"""
            import System
            import System.Collections.Generic

            public flags enum Bits : {{underlying}} {
                case None = 0
                case A = 1
                case B = 2
                case Top = {{top}}
            }

            public class P {
                public static func Run() -> string {
                    let values = new List<Bits>()
                    values.Add(Bits.None)
                    values.Add(Bits.A)
                    values.Add(Bits.B)
                    values.Add(Bits.Top)
                    values.Add(Bits.A | Bits.B)
                    values.Add(Bits.A | Bits.Top)
                    values.Add(~Bits.None)
                    values.Add(~Bits.B)
                    var asked = 0
                    var wrong = 0
                    for value in values {
                        for flag in values {
                            let any: Enum = flag
                            asked += 1
                            if value.HasFlag(flag) != value.HasFlag(any) { wrong += 1 }
                        }
                        let a: Enum = Bits.A
                        let top: Enum = Bits.Top
                        if value.HasFlag(Bits.A) != value.HasFlag(a) { wrong += 1 }
                        if value.HasFlag(Bits.Top) != value.HasFlag(top) { wrong += 1 }
                    }
                    return $"{asked} {wrong}"
                }
            }
            """);
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + compilation.EmitCSharp());
        pe.Position = 0;
        var context = new AssemblyLoadContext("Flags", isCollectible: true);
        try
        {
            Assert.Equal("64 0", context.LoadFromStream(pe).GetType("P")!.GetMethod("Run")!.Invoke(null, null));
        }
        finally
        {
            context.Unload();
        }
    }
}
