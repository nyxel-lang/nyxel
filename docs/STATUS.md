# 当前状态

> 每次收工**覆盖**本文件，保持一屏以内。只放在哪、下一步和待决定的问题；语言的待定项在 [design/language-reference.md](design/language-reference.md) 各节末尾，实现的已知限制在各设计文档的“已知限制”，历史在 [progress/](progress/)，计划在 [roadmap.md](roadmap.md)。
> 最后更新：2026-11-15

## 在哪

- 里程碑：**M2 语义分析与代码生成**，日志在 [progress/M2.md](progress/M2.md)。验收已过，Binder 和降级逐步加宽，已做到 lambda、泛型函数和调用 .NET 的扩展（design/semantic-analysis.md“实现状态”）。M1 只剩 language-reference 的“待定”逐轮讨论，和 M2 交错进行。
- “lambda 和泛型推断”三步都做完了：第三步（2026-11-15）是调用 .NET 的扩展，C# 的扩展方法和 C# 14 extension 块的成员，LINQ 能写成 `list.Where(...)`。讨论定了 ADR-0051（`T?` 的接收者、自己的成员和扩展谁先、接收者不做数值转换），顺带修订了 ADR-0037 第 1 步：有类型的实参可以经过引用转换和装箱，`weights.Contains(0.5)` 是 `Contains<float>`。
- 上次整理合并：2026-11-15，文档和流程的整理、lambda、泛型函数、扩展这三步（ADR-0049 到 0051）进了 main，之后的 wip 都还在 dev 上。
- 最近一次全绿：2026-11-15，`tools\build.cmd --test`，11 + 1567 个测试，高亮快照 19 项，格式检查通过。

## 下一步

1. 继承和接口（含带数据 enum 的接口），Nyxel 自己声明泛型类型和函数一起做；然后 Nyxel 自己声明扩展（`extension` 块，降级成 C# 14 extension 块；调用这边按 ADR-0051 已经有了）。
2. 之后照原计划：`try`、`using`、`eval`（含 `give` 分支）、`with`、当值用的 `if` → 运算符（含 struct 的 `==`，ADR-0030）、索引器、事件 → 协程。
3. 补 Nyxel 自己的检查，免得漏到 Roslyn 按内部错误报出：公开成员用了 `internal` 的类型（CS0051）、带数据 enum 的名字和生成的 C# 成员撞名、lambda 用到 ref struct 的局部变量（semantic-analysis.md“已知限制”）。
4. 让 samples/ 能完整地绑定：给假想的 `Engine` API 写一个只有签名的 C# 桩程序集。
5. 警告：命名、文档注释、多余的 null 检查、名字顺序反了的解构和取 case 数据（roadmap M2）。
6. nuget.org 上有了正式支持 C# 15 的 Roslyn 包就升级，改用 `LanguageVersion.CSharp15`（ADR-0047；2026-11-12 还是 5.9.0）。

## 待决定

- 没有。做 C# 定义的隐式转换时，要定跟不跟 C# 14 的“数组在点前面转成 Span”（ADR-0051 后果）。
