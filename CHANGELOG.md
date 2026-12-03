# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Repository skeleton: solution, projects, build script, CI.
- `nyxel --version` and `nyxel --help`.
- First draft of the language design: decision records ADR-0005 to ADR-0017, the language reference and sample scripts.
- VSCode extension: `.nyxel` file association and syntax highlighting for the designed syntax.
- Lexer, parser and a lossless syntax tree for the whole designed syntax, with diagnostics that carry stable `NYX` error codes and suggest the Nyxel spelling for common C# habits (ADR-0019).
- `nyxel parse [--tree] <file>...` checks the syntax of `.nyxel` files and can print the syntax tree.
- Character literals, raw string literals (`"""`, `$"""`, `$$"""`, as in C# 11) and the array type `array<T>` (ADR-0020). A line may now end with any assignment operator, not only `=`.
- Tuples with named elements (`(Min: int, Max: int)`), deconstruction by position (`let (min, max) = ...`, `(a, b) = (b, a)`) and in loops (`for (key, value) in dict`, `for (i, item) in list.Index()`) (ADR-0021).
- Reverse and step through a range in `for` with `(0..<n).Reversed()` and `.StepBy(2)`; slices such as `name[0..<3]` and `name[1...]`; collection literals `[1, 2, 3]` typed by where they are used, as in C# 12; multidimensional arrays `array2d<T>` and `array3d<T>` (ADR-0022). A range is not a value: it stands only in `for`, `case` and slices.
- `x ??= value` as a statement (ADR-0023). Designed for the semantic checks to come: comparisons with `null` look only at the reference, never at an overloaded `==`, and `new array<T>(n)` is only for element types whose all-zero value is valid; others give each element with `new array<T>(n, func(i) = ...)`.
- Enums (ADR-0024): case values (all or none) and an underlying type, `enum Tile : byte`; `flags enum`, the only Nyxel enums that take `|` and `&`; `struct enum`, a value-type enum whose cases carry data. A case's data is named like tuple elements, `case Burn(Amount: int, Seconds: float)`, and `match` takes it out by position, `case Burn(_, seconds)`. Errors for C#'s `[Flags]` and `x is Damage.Burn(var a, var s)`; `x is Damage.Burn` itself already parses, and semantic analysis will check it.
- `eval { ... give value }` computes a value in its own scope; `{ }` blocks have no value of their own, and a branch that gives a value is one expression or one leaving statement (ADR-0025).
- `_` is a reserved token for a value you don't want: `let (_, max) = ...`, `out _`, `case Burn(_, seconds)`, `case _`, `catch _: T`. A getter can be `get = expression` (ADR-0026).
- Setting members at creation with `new Enemy() with (HP = 10)`, which also sets C#'s `init` accessors and `required` members (ADR-0027).
- Indexers `property self[index: int]: T { get ... }`; methods and computed properties on enums; enums with data implement interfaces (ADR-0029); `static let` inside an enum for aliases and related constants (ADR-0045).
- Operators: `public operator +(a: Vector, b: Vector) -> Vector`, where writing `<` also gives `>`, `<=`, `>=` and `IComparable<T>`; explicit conversions `operator as`. `==` compares contents for structs and enums and references for classes, and cannot be defined (ADR-0030).
- Generics: `T?` needs a constraint that tells whether `T` is a class or a struct, a `notnull` constraint, generic extensions `extension<T> List<T>` (ADR-0031).
- Struct copies as in C#: array elements, `Span<T>` elements and `ref` returns change in place, while properties, `List` indexers and return values are copies; `var self` in extensions; calling an unmarked C# struct method on a read-only value without using its result is an error (ADR-0032).
- Imports: name clashes as in C#, namespace aliases `import ep.protocol under Pb`, no static imports (ADR-0033).
- Coroutines: `await all { case ... }` and `await any { case ... }`, the handles `Coroutine` and `Coroutine<T>`, `Wait.Seconds` in game time and `Wait.Frames`, `await using` and `await for` (ADR-0034).
- Doc comments with `- Parameter name:`, `- Returns:`, `- Throws Type:` and links ``[`Type.Member`]``; acronyms as in .NET (`UI`, `Id`, `Xml`); an interpolation hole closes on the line it opens (ADR-0035).
- A program starts at a `static func Main` in any type. Inside a function one name means one variable: inner blocks and lambdas cannot reuse the name of a local or a parameter (ADR-0036).
- Number literals in a call follow the typed arguments when an overload is picked: `Math.Max(speed, 0.5)` calls the `float` one (ADR-0037). A typed argument may go in as a base type or interface or boxed, so `weights.Contains(0.5)` on a `float` array is `Contains<float>` (ADR-0051).
- A `static let` with a constant initializer is a compile-time constant (C#'s `const`), usable as a default parameter value and a `case` label (ADR-0038).
- Null details: assigning a value that cannot be null narrows a local; `int?` lifts only `==` and `!=`; `T?` has no members, not even `.Value`; for assemblies without nullable annotations only the outermost type counts as `T?`; a `var` captured by a lambda is not narrowed (ADR-0041, ADR-0042).
- Properties: an auto-property without `set` is like a `let` field and can be assigned in `init`; a property must have `get`; setting a property of a struct counts as changing the struct (ADR-0044).
- Two values of the same enum compare with `<` but take no arithmetic; convert with `as int` first (ADR-0045).
- Enums with data on the C# side: a `class enum` is a closed record hierarchy and a `struct enum` a union struct whose data is read without boxing; `ToString` prints the creation syntax, `Burn(Amount = 12, Seconds = 3)` (ADR-0046).
- `match`: an arm that can never match is an error, data taken out of a case is read-only, and the arms after a `case null` see the value as non-null (ADR-0048).
- A value of a `func(...)` type takes its arguments by position, since the type has no parameter names: `subtract(5, 3)`, not `subtract(arg1 = 5, arg2 = 3)`. Delegates declared in C# keep their parameter names (ADR-0049).
- A type written on a lambda's parameter or return must be the function type's exactly, `?` included: `func(s: string)` is no `func(string?)`, since `s` may be null there. Leave the type out and it comes from the function type (ADR-0050).
- Semantic analysis: names, types, overload resolution against .NET assemblies, null safety with flow narrowing, exhaustive `match`, and the checks the decision records call for, with errors `NYX2001` to `NYX2140`. It covers classes and interfaces with inheritance, structs, functions, fields, properties, local variables, `if` / `while` / `for`, calls into .NET (generic functions and extensions included), enums of all four kinds, constants, `match`, lambdas and function types. Everything else parses but is reported as not supported yet (`NYX2001`).
- Lambdas and function types compile: `func(int) -> bool` is .NET's `Func<int, bool>` and `func(int)` its `Action<int>`; a lambda takes its parameter types from the function type it is passed as (`list.RemoveAll(func(x) = x > 3)`), or has the type of what it is when its parameters have types (`let add = func(a: int, b: int) = a + b`). Overloads that take function types are chosen as C# chooses them, trying the lambda's body with each one. A value of a function type is called as `f(x)`, and a function written without a call is a value where a function type is expected (`let onHit: func(int) = self.TakeDamage`).
- .NET's generic functions can be called. Their type arguments are inferred from the arguments as C# infers them, a lambda taking its parameter types from the ones inferred before it (`Enumerable.Select(enemies, func(e) = e.HP)`), or written after the name (`Array.Empty<string>()`, `World.Spawn<Slime>()`). A number literal follows the type the other arguments give (`Array.IndexOf(weights, 0.5)` with a `float` array is `IndexOf<float>`), and a type argument only literals give is their default type (ADR-0037). Type arguments must satisfy the constraints, and a `T?` can't stand for a type parameter whose constraints rule null out (ADR-0031).
- .NET's extensions can be called on a value: C#'s extension methods, so LINQ reads `enemies.Where(func(e) = e.HP > 0).Select(...)`, and the members of C# 14 extension blocks, properties and static members included. As in C#, the type's own functions come first and the extensions only when none of them applies (`list.Count()` is `Enumerable.Count()`), extensions are looked for in the file's namespace before the imported ones, and the value before the dot is never converted to another number type. A `T?` value can call an extension whose first parameter takes null (`name.AsSpan()`); for the others it must be checked first. A member that is an extension in a namespace the file doesn't import says which `import` to add (ADR-0051).
- Inheritance and interfaces compile: `class Slime : Enemy, IDescribable`, from Nyxel or .NET base classes, with `virtual`, `override`, `abstract` and `sealed` as in C#, `super.Update(dt = dt)` and `init super(...)` as an init's first statement; structs, `struct enum` and `class enum` implement interfaces. An override is written as what it overrides, parameter names and default values included, so a call reads the same through any type, and may only drop the `?` of its return type (`override func ToString(self) -> string`). A member named like a visible member of a base type is an error rather than C#'s silent hiding: a forgotten `override` on `Update` is caught. An interface function says `var self` when a struct's implementation may change the value (ADR-0052). Interfaces can't have bodies, static members or explicit implementations yet.
- .NET's covariant and contravariant interfaces and function types convert as in C#: a `List<Slime>` is an `IEnumerable<Enemy>`, a `func(Enemy)` is a `func(Slime)` (ADR-0031).
- Code generation: a program is lowered to C# 15 with `#line` directives and compiled in-process by Roslyn into a .NET assembly and a PDB that embeds the `.nyxel` source. Breakpoints in VSCode stop on `.nyxel` lines, and exception stack traces point at them. An error in the generated C# is reported as an internal compiler error (`NYX2053`).
- `nyxel build [--exe] [--emit-cs] [-o <file.dll>] <file>...` compiles to an assembly (`--exe` for a program that starts at `Main`, `--emit-cs` prints the generated C#); `nyxel run <file>... [-- <args>]` compiles and runs a program.
- The tools and the compiled scripts both need .NET 10 (ADR-0047).
- VSCode: highlighting for the keywords added since the first draft (`eval`, `give`, `then`, `under`, `operator`, …).

### Changed

- A block's last expression is no longer its value. A value `if` is `if c then a else b` and a value `try` is `try a catch e: T -> b`; `eval` covers the rest (ADR-0025, ADR-0043).
- The default branch of `match` is `case _`, not `else` (ADR-0026).
- Calling another `init` is `init super(...)` or `init self(...)`, not `super.init(...)` (ADR-0027).
- Members never write `private`, which is the default. `init` is public by default: `private init` hides it, and `public init` is an error (ADR-0026, ADR-0040, ADR-0042).
- A function without `self` must be declared `static func` (ADR-0039).
- An enum whose cases carry data must say `struct enum` (a value type) or `class enum` (on the heap, can be recursive); a plain `enum` with data is an error (ADR-0039).
- An enum case is tested with `is`: `x == Damage.Heal` is an error (ADR-0040, ADR-0045).
- Integer literals divide as integers, so `let x: float = 1 / 2` is an error (write `1.0 / 2`), and the result of an integer division does not silently become a float (ADR-0038, ADR-0042).
- A `match` on a `bool` is complete with `true` and `false`, without `case _` (ADR-0048).
- The coroutine handle is named `Coroutine`. An exception in an event handler is logged and the next handler still runs, instead of reaching the code that called `emit` (ADR-0034).
