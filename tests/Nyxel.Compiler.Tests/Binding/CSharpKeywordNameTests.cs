using Microsoft.CodeAnalysis.CSharp;
using NyxelSyntaxFacts = Nyxel.Compiler.Syntax.SyntaxFacts;

namespace Nyxel.Compiler.Tests.Binding;

/// <summary>
/// Names that mean nothing special in Nyxel but are keywords in C#, everywhere (<c>base</c>) or only in some places
/// (<c>field</c> in an accessor, <c>file</c> before a type). The generated C# has to compile with all of them. The
/// words come from Roslyn, so that a new C# brings its new keywords here.
/// </summary>
public class CSharpKeywordNameTests
{
    private static readonly string[] Words =
    [
        .. SyntaxFacts.GetReservedKeywordKinds().Concat(SyntaxFacts.GetContextualKeywordKinds())
            .Select(SyntaxFacts.GetText)
            .Where(word => word.All(char.IsLetter))
            .Except(NyxelSyntaxFacts.GetKeywordTexts())
            .Distinct(),
    ];

    [Theory]
    [InlineData("a local and a parameter of a function", """
        class C# {
            static func F(@: int) -> int = @ + 1
            static func G(q: int) -> int {
                var @ = C#.F(@ = q)
                @ = @ + 1
                return (@) + 1
            }
        }
        """)]
    [InlineData("a local in a getter", """
        class C# {
            property P: int {
                get {
                    let @ = 1
                    return @ + 1
                }
            }
        }
        """)]
    [InlineData("the new value and a lambda's parameter in a setter", """
        class C# {
            var x: int = 0
            property P: int {
                get = self.x
                set(@) {
                    self.x = @
                }
            }
            property Q: int {
                get = self.x
                set(v) {
                    let f: func(int) -> int = func(@) = @ + v
                    self.x = f(1)
                }
            }
        }
        """)]
    [InlineData("a field, a property and a function", """
        class C# {
            var @: int = 0
            property P: int { get = self.@ }
        }
        class D# {
            property @: int { get = 1 }
            property P: int { get = self.@ }
        }
        class E# {
            static func @(a: int) -> int = a
            property P: int { get = E#.@(1) }
        }
        """)]
    [InlineData("a class", """
        class @ {
            init(a: int) { }
            static func G() -> @ = new @(1)
        }
        class D# : @ {
            init() {
                init super(1)
            }
        }
        """)]
    [InlineData("an enum", """
        enum @ {
            case A
            func G(self) -> @ = @.A
        }
        """)]
    [InlineData("a case and its data", """
        struct enum S# {
            case @(A: int)
            case Other(@: int)
            func G(self) -> int = match self {
                case @(a) -> a
                case Other(@) -> @
            }
            static func Make() -> S# = new S#.@(1)
        }
        class enum T# {
            case @(A: int)
            static func Make() -> T# = new T#.@(1)
        }
        """)]
    [InlineData("a type parameter", """
        class C#<@> {
            var x: @
            init(x: @) { self.x = x }
        }
        class D# {
            static func F<@: class>(a: @) -> @ = a
        }
        """)]
    public void ACSharpKeywordCanName(string what, string template)
    {
        // '@' stands for the word and '#' for its number, so that one compilation has them all.
        var source = string.Join("\n", Words.Select((word, i) => template.Replace("@", word, StringComparison.Ordinal).Replace("#", $"{i}", StringComparison.Ordinal)));
        using var image = new MemoryStream();
        var result = BindingTestHelpers.Compile(source).Emit(image);
        Assert.True(result.Success, $"{what}:\n" + string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void TheWordsIncludeBothKindsOfKeyword()
    {
        Assert.Contains("base", Words);
        Assert.Contains("field", Words);
        Assert.DoesNotContain("class", Words);
    }
}
