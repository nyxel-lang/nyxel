# 当前状态

> 每次收工**覆盖**本文件，保持一屏以内。只放在哪、下一步和待决定的问题；语言的待定项在 [design/language-reference.md](design/language-reference.md) 各节末尾，实现的已知限制在各设计文档的“已知限制”，历史在 [progress/](progress/)，计划在 [roadmap.md](roadmap.md)。
> 最后更新：2026-11-14

## 在哪

- 里程碑：**M2 语义分析与代码生成**，日志在 [progress/M2.md](progress/M2.md)。验收已过，Binder 和降级逐步加宽，已做到 lambda 和函数类型（design/semantic-analysis.md“实现状态”）。M1 只剩 language-reference 的“待定”逐轮讨论，和 M2 交错进行。
- “lambda 和泛型推断”分三步，第一步 lambda 本身做完了（2026-11-14）：函数类型、lambda 按函数类型绑定、重载里试绑定 lambda、调用函数类型的值、函数名当值、被 lambda 用到的 `var` 不收窄（ADR-0042）。做的时候定了 ADR-0049：调用 `func(...)` 类型的值只按位置传实参。
- 上次整理合并：2026-11-12，main 上 bc00fae 到 93f4c40（ADR-0044 到 0048），CI 通过。之后 dev 上有文档和流程的 wip，加上 lambda 这一步，还没合并。
- 最近一次全绿：2026-11-14，`tools\build.cmd --test`，11 + 1424 个测试，高亮快照 19 项，格式检查通过。

## 下一步

1. 第二步，泛型推断：调用泛型方法（`string.Join<T>`、`Array.Sort<T>`），从实参推出类型实参，lambda 的参数类型由先推出的类型实参给出、返回类型参与推断（C# 规范的两阶段推断）；显式写类型实参的调用 `World.Spawn<Slime>()`。和 Roslyn 对照测试。
2. 第三步，.NET 的扩展方法：经典的 `this` 静态方法和 C# 14 的 extension 块，做到 LINQ 的 `Where` / `Select` / `OrderBy` 能用。
3. 之后照原计划：继承和接口（含带数据 enum 的接口）、扩展 → `try`、`using`、`eval`（含 `give` 分支）、`with`、当值用的 `if` → 运算符（含 struct 的 `==`，ADR-0030）、索引器、事件 → 协程。
4. 补 Nyxel 自己的检查，免得漏到 Roslyn 按内部错误报出：公开成员用了 `internal` 的类型（CS0051）、带数据 enum 的名字和生成的 C# 成员撞名、lambda 用到 ref struct 的局部变量（semantic-analysis.md“已知限制”）。
5. 让 samples/ 能完整地绑定：给假想的 `Engine` API 写一个只有签名的 C# 桩程序集。
6. 警告：命名、文档注释、多余的 null 检查、名字顺序反了的解构和取 case 数据（roadmap M2）。
7. nuget.org 上有了正式支持 C# 15 的 Roslyn 包就升级，改用 `LanguageVersion.CSharp15`（ADR-0047；2026-11-12 还是 5.9.0）。

## 待决定

- 没有。泛型推断做到一半碰到 ADR 没覆盖的语义问题时再停下来讨论。
