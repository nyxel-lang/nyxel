# ADR-0059: flags enum 的值用 `==` 比较、用 `HasFlag` 问包含，不能用 `is`

- 状态：已接受
- 日期：2026-12-23

## 背景

第五十一轮讨论，2026-12-22 整体 review 找出的一项。普通 enum 的值是几选一，`state is SlimeState.Idle` 问“是不是这一个”。flags enum 的值是一组开关，能同时开几个，于是有三个不同的问题：

```nyxel
flags enum Layer {
    case None = 0
    case Ground = 1
    case Water = 2
    case Air = 4
    case Solid = Layer.Ground | Layer.Water
}

let mask = Layer.Ground | Layer.Air
```

| 问题 | 原来的写法（ADR-0024、ADR-0040） | 结果 |
|---|---|---|
| 正好是 Ground？ | `mask is Layer.Ground` | false |
| 包含 Ground？ | `mask.HasFlag(Layer.Ground)` | true |
| 和 Solid 有重合？ | `(mask & Layer.Solid) is not Layer.None` | true |

- 第一种读起来像第二种，编译器也不报错：看着对，结果错。
- C# 里判断重合的写法 `(mask & Layer.Solid) != Layer.None` 反而是编译错误（NYX2055，`==` 的一边不能直接写 case 名）。
- `HasFlag` 也有两个坑。`mask.HasFlag(Layer.None)` 永远是 true，因为任何值都包含 0。参数的类型是 `Enum`，传了别的 enum 的值能编过，运行时抛 `ArgumentException`。

其他语言表示“包含”都用专门的写法：Python 的 `Layer.Ground in mask`，Swift 的 `mask.contains(.ground)`，Rust 的 bitflags 库的 `contains` / `intersects`，C# 的 `HasFlag`。C# 的 `mask is Layer.Ground` 合法，意思也是整个值相等。

## 决策

1. **flags enum 的 case 不能写在 `is` / `is not` 后面**（NYX2161）；整个值用 `==` / `!=` 比较，一边可以直接写 case 名。
   ```nyxel
   if mask is Layer.Ground { }                   // 错误，诊断给出下面两种
   if mask.HasFlag(Layer.Ground) { }             // 包含
   if mask == Layer.Ground { }                   // 正好是
   if (mask & Layer.Solid) != Layer.None { }     // 有重合，同 C#
   ```
   - `is` 问的是“几选一里的哪一个”，flags enum 的值没有这个问题。ADR-0040 的“判断 case 一律 `is`”照旧，只是不包括 flags enum。
   - 问类型的 `is` 不变：`o is Layer`。`object` 的值先这样检查，再用 `==` 或 `HasFlag`。
   - 值是 `Layer?` 时，`maybe == Layer.Ground` 直接能写；包含写 `maybe?.HasFlag(Layer.Ground) ?? false`。
2. **`match` 不变：`case Ground` 比的是整个值**，和 `==` 一样，必须有 `case _`（ADR-0024）。
3. **“包含”用 .NET 的 `HasFlag`，编译器多查三样**：
   - 参数是常量 0（`mask.HasFlag(Layer.None)`）是编译错误（NYX2162），诊断给出 `mask == Layer.None`。
   - 参数是另一个 enum 的值是编译错误（NYX2163）。
   - Nyxel 的普通 enum 调 `HasFlag` 是编译错误（NYX2164），诊断给出 `e is Element.Fire`，或者把它声明成 `flags enum`。它的值是单个 case，没有“包含”可问；`HasFlag` 就是换了写法的 `&`，而 `&` 本来就不能用（ADR-0024）。.NET 的枚举没标 `[Flags]` 也能调，同 `&`：引擎常忘了标。
   - 静态类型只是 `Enum` 的不查，照旧由 .NET 在运行时判断。
4. **算 flags enum 的是 Nyxel 的 `flags enum` 和 .NET 里标了 `[Flags]` 的**。引擎漏标的当普通 enum：判断 case 用 `is`，`==` 一边不能写 case 名。

## 备选方案

- **`is` 表示整个值相等**（ADR-0040 原来的决定）：所有 enum 一条规则，但在 flags enum 上读起来像“包含”，就是背景里的坑。
- **`is` 表示“包含”**：读起来自然，但 `mask is Layer.None` 永远是 true，`mask is Layer.Ground` 和 `mask is Layer.Water` 能同时成立；同一行代码在 C# 里合法、意思却不同。
- **`match` 里也不能写 flags enum 的 case 名**：`case Ground` 有同样的误读，而且 flags enum 本来就要写 `case _`，换成 `if` / `else if` 不少什么。讨论时的推荐，用户没有采纳：`match` 同 C# 的 `switch`，本来就是比整个值；.NET 里标了 `[Flags]`、却常当几选一用的枚举（`FileAccess`）也还能 `match`。
- **给“包含”加运算符**（Python 的 `in`）：`Layer.Ground in mask` 更短，但是 .NET 的人和 Agent 都认识 `HasFlag`，为一种类型多加一个运算符不值得。
- **普通 enum 也能调 `HasFlag`**（同 C#）：`Level.Error.HasFlag(Level.Warning)` 是 `3 & 2`，得到 true，没有意义。
- **按值猜哪些枚举漏标了 `[Flags]`**：靠不住。Unity 的 `ThreadPriority` 是 0、1、2、4，却是几选一。扫描公开的枚举：.NET 10 有 544 个，标了 165 个；Godot 4.8 有 790 个，标了 40 个，逐个看下来约有 12 个漏标；Unity 2021.3 有 714 个，标了 102 个，漏标的里面有常用的 `CollisionFlags`、`RigidbodyConstraints`。

## 后果

- 改写 ADR-0024 决策 3、5，ADR-0040 决策 2，ADR-0045 决策 1、3 里 flags enum 的部分。
- 漏标 `[Flags]` 的枚举，原来的坑还在：`hit is CollisionFlags.Sides` 是整个值相等。`HasFlag` 照样能用，第 3 条的检查也都有。
- `!=` 能写以后，漏括号的 `mask & Layer.Solid != Layer.None` 报 NYX2068，给出加好括号的写法，同数字（ADR-0042）。
- 实现：`HasFlag` 两边是同一个 enum 时直接编成位运算。照原样调用，每次要把两个值装箱，共分配 48 字节；.NET 优化过调用它的代码以后才不分配，而编译器现在只产出调试版，.NET 从不优化（Release 版见 roadmap 的 M3）。
- 诊断见 design/diagnostics.md。
