# 当前状态

> 每次收工**覆盖**本文件，保持一屏以内。只放在哪、下一步和待决定的问题；语言的待定项在 [design/language-reference.md](design/language-reference.md) 各节末尾，实现的已知限制在各设计文档的“已知限制”，历史在 [progress/](progress/)，计划在 [roadmap.md](roadmap.md)。
> 最后更新：2026-11-15

## 在哪

- 里程碑：**M2 语义分析与代码生成**，日志在 [progress/M2.md](progress/M2.md)。验收已过，Binder 和降级逐步加宽，已做到继承和接口（design/semantic-analysis.md“实现状态”）。M1 只剩 language-reference 的“待定”逐轮讨论，和 M2 交错进行。
- 继承和接口做完了（2026-11-15）：基类和接口、`virtual` / `override` / `abstract` / `sealed`、`super.`、`init super(...)`，struct 和带数据的 enum 实现接口，能继承 .NET 的类、实现 .NET 的接口。讨论定了 ADR-0052（重写照抄参数名和默认值、返回类型可以去掉 `?`、不能和基类的成员同名、接口里先不写的三种、接口函数的 `var self`）。
- 上次整理合并：2026-11-15，main 上 12ebcae 到 d6f7a9c。之后的 wip（ADR-0052 和继承、接口）都还在 dev 上。
- 最近一次全绿：2026-11-15，`tools\build.cmd --test`，11 + 1690 个测试，高亮快照 19 项，格式检查通过。

## 下一步

1. Nyxel 自己声明泛型类型和函数（含泛型接口；对 T 的值调用接口函数按 ADR-0052 决策 5 看 `self` / `var self`）。命名 init 和 `init self(...)`、`init super.名字(...)`（ADR-0008、ADR-0027 已定）可以一起或紧接着做。然后 Nyxel 自己声明扩展（`extension` 块，降级成 C# 14 extension 块）。
2. 之后照原计划：`try`、`using`、`eval`（含 `give` 分支）、`with`、当值用的 `if` → 运算符（含 struct 的 `==`，ADR-0030）、索引器、事件 → 协程。
3. 补 Nyxel 自己的检查，免得漏到 Roslyn 按内部错误报出：公开成员用了 `internal` 的类型（CS0051）、带数据 enum 的名字和生成的 C# 成员撞名、lambda 用到 ref struct 的局部变量（semantic-analysis.md“已知限制”）。
4. 让 samples/ 能完整地绑定：给假想的 `Engine` API 写一个只有签名的 C# 桩程序集。
5. 警告：命名、文档注释、多余的 null 检查、名字顺序反了的解构和取 case 数据（roadmap M2）。
6. nuget.org 上有了正式支持 C# 15 的 Roslyn 包就升级，改用 `LanguageVersion.CSharp15`（ADR-0047；2026-11-12 还是 5.9.0）。

## 待决定

- 没有。做 C# 定义的隐式转换时，要定跟不跟 C# 14 的“数组在点前面转成 Span”（ADR-0051 后果）。
