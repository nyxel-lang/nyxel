# ADR-0060: `static let` 一律用 PascalCase、整数字面量的 `%` 能用在浮点位置

- 状态：已接受
- 日期：2026-12-23

## 背景

第五十二轮讨论，2026-12-22 整体 review 找出的最后两项。

1. **私有的 `static let` 用哪种大小写说法不一**。命名表（ADR-0006）只看公开不公开，非公开的字段都是 camelCase；可是 language-reference、ADR-0038 和测试里的私有 `static let` 几乎都写成 PascalCase（`DefaultCount`、`Neighbors`、`Origin`、`Prefix`），只有 samples 的 `Fixed.scale` 照了命名表。命名检查（警告）还没做，做之前要定下来。
2. **`let x: float = 7 % 2` 报错，`n % 2` 却可以**。ADR-0038 不许整数字面量的 `/` 和 `%` 出现在按浮点算的式子里，因为 `7 / 2` 悄悄得 3，写的人多半想要 3.5。`%` 没有这个问题：按整数算是 1，按小数算也是 1.0，没有丢东西。变量的 `%` 一直是放开的（ADR-0042）。报错的消息还说它会截断，不对。

两项都按推荐定了。

## 决策

1. **`static let` 不管公开不公开，一律用 PascalCase**（修改 ADR-0006 决策 5）。
   ```nyxel
   class Spawner {
       static let DefaultCount: int = 3    // 固定的值：PascalCase
       static var created: int = 0         // 会变的状态，非公开：camelCase
       let owner: Player                   // 实例字段，非公开：camelCase
   }
   ```
   - 静态成员总是带着类型名用（ADR-0008），所以用的地方就能看出会不会变：`Spawner.DefaultCount` 和 `Vector3.Zero`、`Element.Fire` 一个样子，`Spawner.created` 是会变的状态。
   - 只看写的是不是 `static let`，不看它是不是编译期常量：那由编译器判断（ADR-0038），读者从声明上看不出来。
   - enum 里的别名（ADR-0045）本来就要和 case 一样用 PascalCase，现在不用另说。
   - `static var` 照旧：公开的 PascalCase，非公开的 camelCase。
2. **整数字面量之间的 `%` 能用在按浮点（或 `decimal`）算的式子里**：按整数算，再转成那个类型，结果同 C#（修改 ADR-0038 决策 1、ADR-0013 决策 3 的规则 3）。
   ```nyxel
   let a: float = 7 % 2          // 1
   let b = 7 % 4 * 0.5           // 1.5
   let c: float = 7 / 2 % 3      // 错误：有整数相除，小数丢了
   ```
   - 只有 `/` 会丢小数，所以只管 `/`，字面量（NYX2054）和变量（NYX2066）一致。
   - 除以零照旧报错（NYX2025）：`let x: float = 7 % 0` 是整数的取余。

## 备选方案

- 第 1 项：
  - **照命名表，私有的 `static let` 用 camelCase**（原来的规则）：只看公开不公开，规则最少。但 `Spawner.defaultCount` 和 `Spawner.created` 看上去一样，分不出哪个会变；从私有改成公开要改名；和 C# 的 `const` 习惯不同，Agent 会一直写成 PascalCase。EnginePlayground 里非公开的 `static readonly` 有 23 个用 PascalCase，5 个用 `s_` 前缀。
  - **只有编译期常量用 PascalCase**：`DefaultCount` 是，数组 `neighbors` 不是，可是声明上看不出来；初始值从 `3` 改成函数调用时还得改名。
- 第 2 项：
  - **照旧报错**（原来的规则）：多一条说不出理由的限制，和变量的 `%` 不一致。
  - **按浮点算**：结果几乎总是一样，但 `float` 装不下的整数会算错：`16777217 % 2` 按 `float` 算得 0，C# 得 1。

## 后果

- 代价：命名表多一个例外，私有的 `let` 字段是 camelCase，私有的 `static let` 是 PascalCase。
- samples 的 `Fixed.scale` 改成 `Scale`，测试程序里公开的 `static var created` 改成 `Created`。
- 命名检查做的时候照新表查（roadmap M2 的警告）。
