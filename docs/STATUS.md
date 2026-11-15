# 当前状态

> 每次收工**覆盖**本文件，保持一屏以内。只放在哪、下一步和待决定的问题；语言的待定项在 [design/language-reference.md](design/language-reference.md) 各节末尾，实现的已知限制在各设计文档的“已知限制”，历史在 [progress/](progress/)，计划在 [roadmap.md](roadmap.md)。
> 最后更新：2026-11-14

## 在哪

- 里程碑：**M2 语义分析与代码生成**，日志在 [progress/M2.md](progress/M2.md)。验收已过，Binder 和降级逐步加宽，已做到 `match`（design/semantic-analysis.md“实现状态”）。M1 只剩 language-reference 的“待定”逐轮讨论，和 M2 交错进行。
- 上次整理合并：2026-11-12，main 上 bc00fae 到 93f4c40（ADR-0044 到 0048），CI 通过。之后 dev 上只有文档和流程的 wip（含 2026-11-14 的整理），还没合并。
- 最近一次全绿：2026-11-14，`tools\build.cmd --test`，11 + 1366 个测试，高亮快照 19 项，格式检查通过（现在是 `--test` 的最后一步）。

## 下一步

1. 等用户定先做哪一块（见“待决定”）。原计划接着加宽 Binder：lambda 和泛型推断（LINQ；带上 ADR-0042 的“被捕获的 `var` 不收窄”）→ 继承和接口（含带数据 enum 的接口）、扩展 → `try`、`using`、`eval`（含 `give` 分支）、`with`、当值用的 `if` → 运算符（含 struct 的 `==`，ADR-0030）、索引器、事件 → 协程。
2. 补 Nyxel 自己的检查，免得漏到 Roslyn 按内部错误报出：公开成员用了 `internal` 的类型（CS0051）、带数据 enum 的名字和生成的 C# 成员撞名（semantic-analysis.md“已知限制”）。
3. 让 samples/ 能完整地绑定：给假想的 `Engine` API 写一个只有签名的 C# 桩程序集。
4. 警告：命名、文档注释、多余的 null 检查、名字顺序反了的解构和取 case 数据（roadmap M2）。
5. nuget.org 上有了正式支持 C# 15 的 Roslyn 包就升级，改用 `LanguageVersion.CSharp15`（ADR-0047；2026-11-12 还是 5.9.0）。

## 待决定

- `match` 之后先做哪一块：用户说 `match` 收尾后先停一下，lambda 和泛型推断等用户定。
