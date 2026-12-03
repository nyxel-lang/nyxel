# Nyxel

[![CI](https://github.com/nyxel-lang/nyxel/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/nyxel-lang/nyxel/actions/workflows/ci.yml)
[![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)

> Nyxel is pronounced /ˈnɪksəl/ — **NIX-əl**, rhymes with “pixel”.

Nyxel is a game scripting language for .NET. It compiles to ordinary .NET assemblies that a native game engine loads into the CLR it hosts, and it talks to C# code directly. It is meant for the control layer of a game: abilities, AI, state machines, level logic, events, with hot reload.

Nyxel is designed first for **code that AI agents write and humans read**. Where a feature would make code faster to type but harder to read or easier to get subtly wrong, Nyxel picks the readable form.

**Status: pre-alpha, not usable for games yet.** Most of the language design is decided, in the [decision records](docs/decisions/), and summed up in the [language reference](docs/design/language-reference.md); [samples/](samples/) shows it on game code. The compiler parses the whole designed syntax. Type checking and code generation cover part of it so far: classes and interfaces with inheritance, structs, generic types and functions, functions, fields, properties, inits (named ones included), local variables, `if` / `while` / `for`, calls into .NET (generic functions and extension methods such as LINQ included), declaring extensions, null safety, enums (including enums whose cases carry data), constants, `match`, lambdas and function types. `nyxel build` turns a program into a .NET assembly with a PDB and `nyxel run` runs it; breakpoints in VSCode stop on `.nyxel` lines, and exception stack traces point at them. The programs in [tests/Nyxel.Compiler.Tests/Programs/](tests/Nyxel.Compiler.Tests/Programs/) show what compiles today. Not there yet: exception handling, operators, events, coroutines, the runtime and engine hosting, hot reload, a language server and a release. The milestones are in the [roadmap](docs/roadmap.md).

- Name: always the full word *Nyxel* (not Nyx, NXL or Nixel)
- Source files: `.nyxel` · project files: `.nyxelproj` · MIME type: `text/x-nyxel`
- License: [Apache-2.0](LICENSE)

## Building

Requires the .NET 10 SDK.

```powershell
tools\build.cmd --test        # Windows: build, tests and the format check
```

```sh
dotnet build Nyxel.slnx && dotnet test Nyxel.slnx
```

Build outputs go to `build/`.

## Repository layout

```
src/        Nyxel.Compiler, Nyxel.Runtime, Nyxel.Host, Nyxel.Sdk, Nyxel.Cli
tests/      test projects
samples/    example scripts in the designed syntax (they parse; they use an imagined engine API, so they do not compile yet)
tools/      build scripts and the VSCode extension (tools/vscode-nyxel)
docs/       decisions (ADRs), design docs, roadmap, status
```

Design decisions and their reasons are in [docs/decisions/](docs/decisions/); where the project is now is in [docs/STATUS.md](docs/STATUS.md).

## 中文简介

Nyxel，读作“尼克塞尔”，重音在前。

Nyxel 是一门 .NET 上的游戏脚本语言，编译成普通 .NET 程序集，由 native 游戏引擎在它宿主的 CLR 里加载，可直接与 C# 互操作，用于技能、AI、状态机、关卡控制、事件系统等控制层逻辑，支持热重载。设计上优先保证 **AI Agent 写得对、人读得懂**。

项目处于早期（pre-alpha），还不能用在游戏里。语言设计大部分已经定了，记在[设计决策](docs/decisions/)里，汇总在[语言参考](docs/design/language-reference.md)，[samples/](samples/) 是用它写的游戏代码示例。编译器能解析全部语法；类型检查和代码生成目前覆盖了一部分：带继承的 class 和接口、struct、泛型类型和函数、函数、字段、属性、init（含命名 init）、局部变量、`if` / `while` / `for`、调用 .NET（含泛型函数和 LINQ 这样的扩展方法）、声明扩展、空值安全、enum（包括带数据的）、常量、`match`、lambda 和函数类型。`nyxel build` 编出 .NET 程序集和 PDB，`nyxel run` 直接运行；在 VSCode 里断点能停在 `.nyxel` 的行上，异常堆栈也指向这些行。现在能编译的程序见 [tests/Nyxel.Compiler.Tests/Programs/](tests/Nyxel.Compiler.Tests/Programs/)。还没有的：异常处理、运算符、事件、协程，运行时和引擎宿主、热重载、语言服务器和正式发布。里程碑见 [roadmap](docs/roadmap.md)，当前进度见 [docs/STATUS.md](docs/STATUS.md)。

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md); security issues are reported privately as described in [SECURITY.md](SECURITY.md).
