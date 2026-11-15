# ADR-0049: 调用 `func(...)` 类型的值只按位置传实参

- 状态：已接受
- 日期：2026-11-14

## 背景

第四十一轮讨论。M2 实现 lambda 和函数类型时碰到：调用函数类型的值（`f(x)`、`self.onScore(points)`）时，能不能写带名字的实参。

- ADR-0011 决策 4 说命名实参写 `名字 = 值`、写不写由调用者决定，当时说的是调用有名字的函数。
- ADR-0012 决策 3 的函数类型 `func(int, int) -> int` 只有参数类型，没有参数名。
- 函数类型翻译成 .NET 的 `Func<>` / `Action<>`，调用值就是调用它的 `Invoke`，参数名是 .NET 起的：`Func<T1, T2, TResult>` 是 `arg1`、`arg2`，只有一个参数时是 `arg`。照 C# 的规则 `f(arg1 = 5, arg2 = 3)` 能编过，实现时先这样做了。

## 决策

**写成 `func(...)` 的函数类型，它的值只能按位置传实参**，带名字的实参是编译错误。

```nyxel
let subtract: func(int, int) -> int = func(a, b) = a - b
subtract(5, 3)                      // 2
subtract(arg1 = 5, arg2 = 3)        // 错误：func(int, int) -> int 的参数没有名字，按位置传
subtract(a = 5, b = 3)              // 错误：lambda 的参数名不是函数类型的一部分
```

- 值从哪来都一样：lambda、函数名当值（ADR-0017）、字段、属性、参数。
- 只管 `func(...)`，也就是 .NET 的 `Func<>` / `Action<>`。C# 里声明的其他委托（`Predicate<T>`、引擎声明的 `delegate void DamageHandler(Enemy target, int amount)`）的参数名是声明它的人起的，调用这些类型的值照旧能带名字，同 C#。
- 调用有名字的函数不受影响，照 ADR-0011 决策 4。

## 备选方案

- **同 C#，能带名字**（实现时先这样做的）：`arg1`、`arg2` 是 .NET 内部起的名字，Nyxel 源码里哪都看不到，读者看不懂，Agent 也猜不到（ADR-0003 的前两条）；而且随类型变，`Predicate<T>` 是 `obj`，`Comparison<T>` 是 `x`、`y`。没有哪种写法需要它。
- **所有函数类型的值都不能带名字**，包括 C# 声明的委托：那些委托的参数名有意义，调用 C# 和引擎的 API 时同 C# 更顺，禁掉没有读者理解上的好处。
- **函数类型带参数名**（`func(attacker: Enemy, amount: int)`，像 Swift 的参数标签）：要给函数类型的写法加东西，还要定相同签名、不同名字算不算同一个类型；目前没有需求，不做。

## 后果

- 补充了 ADR-0011 决策 4（命名实参）和 ADR-0012 决策 3（函数类型）没写到的情况，没有改动原来的规则。
- 错误码 NYX2110，见 design/diagnostics.md：消息说明 `func(...)` 的参数没有名字，要按位置传。
- 实现：`MethodBinder.BindFunctionValueCall` 在重载决议之前查（semantic-analysis.md“lambda 和函数类型”）。language-reference“函数类型与 lambda”的这一条待定改写成规则。
