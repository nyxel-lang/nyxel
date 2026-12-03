# 当前状态

> 每次收工**覆盖**本文件，保持一屏以内。只放在哪、下一步和待决定的问题；语言的待定项在 [design/language-reference.md](design/language-reference.md) 各节末尾，实现的已知限制在各设计文档的“已知限制”，历史在 [progress/](progress/)，计划在 [roadmap.md](roadmap.md)。
> 最后更新：2026-11-24

## 在哪

- 里程碑：**M2 语义分析与代码生成**，日志在 [progress/M2.md](progress/M2.md)。验收已过，Binder 和降级逐步加宽，已做到 Nyxel 自己声明的泛型（design/semantic-analysis.md“实现状态”）。M1 只剩 language-reference 的“待定”逐轮讨论，和 M2 交错进行。
- 泛型类型和函数做完了（2026-11-24）：class、struct、接口、函数的类型参数和约束（C# 的规则），写出的泛型类型查约束，T 的值的 `==`、`new T()`、检查 null、`var self`，重写和实现泛型函数。讨论定了 ADR-0053（T 的 `==` 按 `Equals`、`new()` 要能写 `new X()`、静态成员写全 `Pool<T>`、类型参数不能和外层同名、重写照抄类型参数）。
- 上次整理合并：2026-11-15，main 上 12ebcae 到 d6f7a9c。之后的 wip（ADR-0052 继承和接口、ADR-0053 泛型）都还在 dev 上。
- 最近一次全绿：2026-11-24，`tools\build.cmd --test`，11 + 1796 个测试，高亮快照 19 项，格式检查通过。

## 下一步

1. Nyxel 自己声明扩展（`extension` 块，含 `extension<T> List<T>`，降级成 C# 14 extension 块）。然后命名 init 和 `init self(...)`、`init super.名字(...)`（ADR-0008、ADR-0027 已定）。
2. 之后照原计划：`try`、`using`、`eval`（含 `give` 分支）、`with`、当值用的 `if` → 运算符（含 struct 的 `==`，ADR-0030）、索引器、事件 → 协程。
3. 补 Nyxel 自己的检查，免得漏到 Roslyn 按内部错误报出：公开成员用了 `internal` 的类型（CS0051）、带数据 enum 的名字和生成的 C# 成员撞名、lambda 用到 ref struct 的局部变量（semantic-analysis.md“已知限制”）。
4. 让 samples/ 能完整地绑定：给假想的 `Engine` API 写一个只有签名的 C# 桩程序集。
5. 警告：命名、文档注释、多余的 null 检查、名字顺序反了的解构和取 case 数据（roadmap M2）。
6. nuget.org 上有了正式支持 C# 15 的 Roslyn 包就升级，改用 `LanguageVersion.CSharp15`（ADR-0047；2026-11-12 还是 5.9.0）。

## 待决定

- 同一个命名空间里能不能同时声明 `Pool` 和 `Pool<T>`（C# 可以，`Action` 和 `Action<T>`）：现在报 NYX2032（language-reference“泛型类型里的名字”的待定）。碰到需要时再讨论。
- 做 C# 定义的隐式转换时，要定跟不跟 C# 14 的“数组在点前面转成 Span”（ADR-0051 后果）。
