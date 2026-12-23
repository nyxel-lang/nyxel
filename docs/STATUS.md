# 当前状态

> 每次收工**覆盖**本文件，保持一屏以内。只放在哪、下一步和待决定的问题；语言的待定项在 [design/language-reference.md](design/language-reference.md) 各节末尾，实现的已知限制在各设计文档的“已知限制”，历史在 [progress/](progress/)，计划在 [roadmap.md](roadmap.md)。
> 最后更新：2026-12-23

## 在哪

- 里程碑：**M2 语义分析与代码生成**，日志在 [progress/M2.md](progress/M2.md)。验收已过，Binder 和降级逐步加宽，已做到命名 init 和调用别的 init（design/semantic-analysis.md“实现状态”）。M1 只剩 language-reference 的“待定”逐轮讨论，和 M2 交错进行。
- 命名 init 做完了（2026-12-02）：`init FromPolar(...)`、`new Point.FromPolar(...)`、`init self(...)`、`init self.名字(...)`、`init super.名字(...)`，C# 那边是带标记参数的构造函数加同名静态方法（lowering.md“命名 init”）。没有新的讨论，规则都在 ADR-0008、ADR-0013、ADR-0027。顺带补上：`new` 一个 `protected init` 只有类型自己能写（同 C#），`init self` 成环报错。
- 整体 review 了一遍语言方案（2026-12-22）：修了名字是 C# 上下文关键字时的内部错误，改正了 language-reference 的几处说法和例子；要讨论的几条在下面“待决定”。
- 接口、`object` 的变量收窄成 struct 以后，声明的类型有的函数照旧作用在原来的对象上，改 struct 自己的字段报 NYX2080（2026-12-22，ADR-0055）。原来 `if c is Cooldown { c.Tick() }` 的改动会悄悄丢掉。
- `init` 里字段全部赋值之前，读还没赋值的字段、调用本类自己的函数是错误，class 可以把 `self` 交出去，struct 不行（2026-12-22，ADR-0056，NYX2155 到 NYX2157）。
- struct 的全零合不合法由编译器看字段和 `init` 推断，合法的能直接 `new array<S>(n)`；`FirstOrDefault()`、`GetValueOrDefault(7)` 这类 .NET 函数会给出不合法的全零值时是错误（2026-12-22，ADR-0057，NYX2158、NYX2159）。`TryGetValue` 返回 `false` 时不能读 `out` 的值，规则定了，随 `out` 参数实现。
- .NET 和引擎的名字是 Nyxel 的关键字时也能用了（2026-12-22，ADR-0058）：`event`、`property`、`extension`、`array` 只在一处是关键字，别的写 `@match`；自己起的名字不能是关键字（NYX1243 到 NYX1245、NYX2160）。特性定了用方括号写在声明前面，细节留到 M3，现在写了报 NYX1246。
- flags enum 的值不是几选一（2026-12-23，ADR-0059）：整个值用 `==` 比较，包含用 `HasFlag`，`mask is Layer.Ground` 是错误；`HasFlag` 的参数是 0 或者别的 enum、普通 enum 调 `HasFlag` 也是错误（NYX2161 到 NYX2164），两边是同一个 enum 时编成位运算，不装箱。`match` 不变，比的是整个值。
- 上次整理合并：2026-12-03，main 上 22e589f 到 1a54747（ADR-0052 继承和接口、ADR-0053 泛型、ADR-0054 扩展、命名 init）。
- 最近一次全绿：2026-12-23，build.cmd `--test` 的各项分开并行跑的，11 + 2283 个测试，高亮快照 19 项，格式检查通过。

## 下一步

1. 照原计划：`try`、`using`、`eval`（含 `give` 分支）、`with`（`new X.名字(...) with (...)` 要另想降级：命名 init 在 C# 那边是静态方法，不能接对象初始化器）、当值用的 `if` → 运算符（含 struct 的 `==`，ADR-0030；C# 定义的运算符，samples/Common/VectorExtensions.nyxel 只差 `Vector3` 的 `-`；扩展里的运算符）、索引器、事件 → 协程。
2. 补 Nyxel 自己的检查，免得漏到 Roslyn 按内部错误报出：公开成员用了 `internal` 的类型（CS0051）、带数据 enum 的名字和生成的 C# 成员撞名、lambda 用到 ref struct 的局部变量、成员和所在类型同名（CS0542，见待决定）、struct 经 Nyxel 的泛型 struct 装着自己（CS0523）（semantic-analysis.md“已知限制”）。
3. 让 samples/ 能完整地绑定：给假想的 `Engine` API 写一个只有签名的 C# 桩程序集。
4. 警告：命名、文档注释、多余的 null 检查、名字顺序反了的解构和取 case 数据（roadmap M2）；可以考虑在 `init` 里调用自己的 `virtual` 函数（ADR-0056 后果）。
5. 升级 Roslyn，改用 `LanguageVersion.CSharp15`（ADR-0047）：nuget.org 上已经有 5.13.0，正式支持 C# 15（2026-12-22 用一小段 closed 加 union 的代码试过，能编过；还没拿它跑测试）。

## 待决定

整体 review（2026-12-22）找出的，还剩两条，建议下一轮一起讨论：

- 私有的 `static let` 用 PascalCase 还是 camelCase：命名表按非公开字段是 camelCase，例子和 samples 里两种都有（`DefaultCount`、`Neighbors`、`scale`）。做命名警告之前要定。
- `let x: float = 7 % 2` 报错，`n % 2` 却可以：取余不丢小数，字面量的 `%` 要不要放开（ADR-0038 决策 1）。

之前留下的：

- 成员和所在类型同名（`class Point` 里的 `func Point(self)`、`init Point()`）：C# 不允许（CS0542），现在漏成内部错误。Nyxel 是照 C# 报错，还是降级时改名让它能写？要和用户讨论。
- 同一个命名空间里能不能同时声明 `Pool` 和 `Pool<T>`（C# 可以，`Action` 和 `Action<T>`）：现在报 NYX2032（language-reference“泛型类型里的名字”的待定）。碰到需要时再讨论。
- 做 C# 定义的隐式转换时，要定跟不跟 C# 14 的“数组在点前面转成 Span”（ADR-0051 后果）。
- struct 的扩展属性带 `set` 怎么降级（现在 NYX2001，ADR-0054 后果）：碰到需要时再定。
