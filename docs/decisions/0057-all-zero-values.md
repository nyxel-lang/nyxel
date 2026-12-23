# ADR-0057: 全零的值：哪些类型允许由编译器推断，.NET 给出不允许的全零值时报错

- 状态：已接受
- 日期：2026-12-22

## 背景

第四十九轮讨论。.NET 的每个类型都有一个默认值，就是一块全零的内存。class 的全零是 null；struct 的全零是一个看上去正常的值，但没有经过 `init`：

```nyxel
struct Slot {
    public let Name: string
    public var Count: int = 1
    init(name: string) { self.Name = name }
}

let s = slots.GetValueOrDefault(7)   // 没有 7：Name 是 null，Count 是 0
s.Name.Length                        // 运行时空引用
```

enum 也有这个问题，而且不会崩，只是给出错的答案：`struct enum Damage` 的第一个 case 是 `Burn(amount: int)` 时，空列表的 `FirstOrDefault()` 得到 `Burn(0)`；没有值为 0 的 case 的 enum 得到的 0 不是任何一个 case。

ADR-0013（`new Slot()`）、ADR-0023（`new array<Slot>(16)`）、ADR-0053（`new()` 约束）已经挡住了三条路，.NET 函数这条还漏着（ADR-0031 原来定成“同 C#”）。查下来还有第四条：C# 的泛型 struct 里直接存着 T，`new array<KeyValuePair<int, Enemy>>(2)` 能编过，里面的 `Enemy` 是 null。

ADR-0023 又把 Nyxel 的 struct 一律算作“全零不合法”，太严了。EnginePlayground 的 32 个 struct 里，3 个的全零肯定不对（非空引用、非零的初始值），20 个没有带参数的构造函数也没有这些，另外 9 个有带参数的构造函数，其中 `Entity`、`AssetId` 的注释写着全零就是 `Null`。

其他语言：C# 不警告，官方文档把它列为已知的坑；它有过给“全零不合法”的 struct 加标记的提案（csharplang #146，已关闭）。Swift、Rust 查找时返回可空的值；Rust 的 bytemuck 库用 `Zeroable` 标出全零合法的类型，和 `Pod`（能当字节搬）分开。Go 反过来，约定全零必须能用。

## 决策

1. **一个类型的全零合不合法，由编译器推断，不用标记。**

   | 类型 | 全零合法的条件 |
   |---|---|
   | `T?`、数字、`bool`、`char`、.NET 的枚举、flags enum | 总是合法 |
   | 不带数据的 enum | 有值为 0 的 case（ADR-0024） |
   | `struct enum` | 第一个 case 不带数据（ADR-0024） |
   | Nyxel 的 struct | 见下 |
   | C# 的 struct | 合法；里面直接存着类型参数 T 的（`KeyValuePair<K, V>`、元组），填进去的类型也要合法 |
   | class、接口、数组、函数类型、`class enum`、类型参数 T | 不合法 |

   Nyxel 的 struct 合法，要所有字段和自动属性的类型都合法，并且全零是它自己也做得出来的值：

   - 没写 `init`，每个初始值都是零；
   - 或者有一个公开的 `init`（命名的也算）只做一件事：把参数或零原样存进字段，没在里面赋值的字段初始值是零。这时给它的实参全是零，得到的就是全零。

   ```nyxel
   struct Cell {
       public let X: int
       public let Y: int
       init(x: int, y: int) {          // 只存参数：全零就是 new Cell(0, 0)
           self.X = x
           self.Y = y
       }
   }

   struct Hp {
       public let Value: int
       init(value: int) {              // 做了别的事：全零会跳过它
           self.Value = Math.Max(value, 1)
       }
   }

   new array<Cell>(100)     // 能
   new array<Hp>(100)       // 错误：给出每个元素，func(i) = new Hp(100)
   ```

   - 只看公开的 `init`：私有的往往由工厂函数检查过参数再调用，它本身只存参数说明不了什么。
   - “零”是编译器不用执行代码就看得出来的：值为零的常量、`null`、不带数据的第一个 case、C# struct 的 `new Vector3()`、只存参数的 `init` 得到的零（`new Cell(0, 0)`）。`Vector3.Zero` 是一个普通的属性，看不出来，写成 `new Vector3()`，诊断会提示。给 `int?` 一个 `int` 不算，它就不是 null 了。
   - 推断的结果只用在下面几处和 ADR-0023 的数组。`new Cell()` 照旧是错误（ADR-0013），`Cell` 也照旧不能填给 `new()` 约束（ADR-0053）。

2. **.NET 的函数找不到时会给出全零的值，而那个类型的全零不合法，就是编译错误（NYX2158）。**

   ```nyxel
   slots.GetValueOrDefault(7)               // 错误
   slots.GetValueOrDefault(7, empty)        // 能：自己给找不到时的值
   list.Where(func(s) = s.Name == "x").Cast<Slot?>().FirstOrDefault()    // 能：找不到时是 null
   ```

   - 看签名：返回类型里有没约束的 `T?`（ADR-0031 里“是 T 本身”的那种），包在别的类型里也算（`DefaultIfEmpty()` 的 `IEnumerable<T?>`、`FirstOrDefaultAsync` 的 `ValueTask<T?>`）；交给 lambda 的参数也算（`LeftJoin`）。属性和索引器同样，函数当值用时也查。
   - 填进去的类型是 class、`T?`、全零合法的类型时照旧。在泛型代码里填的是不知道是不是 class 的类型参数，也是错误，理由同“元素是 T 的数组”（ADR-0031 决策 2）：全零的 `Slot` 能通过 `x != null` 的检查。
   - `Max`、`Min`、`MaxBy`、`MinBy`、`JsonSerializer.Deserialize` 这几个的签名一样，但没有东西可给时对值类型是抛异常，编译器按名字放行。

3. **`out` 参数得到的这种值，只有函数返回 `true` 的路径上能读**（补充 ADR-0015 决策 1）。适用于返回 `bool`、`out` 参数的类型就是类型参数的函数（`TryGetValue`、`TryDequeue`，引擎的 `World.TryGet<T>`），填进去的类型全零不合法时：

   ```nyxel
   if slots.TryGetValue(7, out let s) {
       Use(s)       // 能
   }
   Use(s)           // 错误：返回 false 时 s 没有值
   ```

   class 本来就是这样（`s` 是 `Slot?`，返回 `true` 的分支里收窄）；全零合法的类型（`int.TryParse` 的结果）照旧随处能读。调用 `out` 参数还没实现，做的时候一起做。

4. **`new` 一个 C# 的 struct 得到全零，而它里面存着全零不合法的类型，也是错误（NYX2159）**：`new KeyValuePair<int, Slot>()`。填给 `new()` 约束同样。C# 的 struct 自己声明了不带参数的构造函数时不受影响。

## 备选方案

- 决策 1：
  - **不放宽，Nyxel 的 struct 一律不合法**（ADR-0023 原来的规则）：最简单，但误伤太多：EnginePlayground 的 32 个 struct 里，按现在的规则有 24 个合法，原来它们的数组都要写一个循环。
  - **加 `zeroable struct` 标记**：作者写明，读者看得见；但多一个关键字，用户不想让类型声明这一行越来越长，而且推断已经能认出大多数。
  - **只看字段，不看 `init`**：规则更短，但 `Hp` 会得到 0，正是 ADR-0023 和 ADR-0053 要挡的。
  - **照 C# 当作全都合法，不合法的加标记**：漏标的不会报错。
  - **规定 struct 的全零必须合法**（Go 的思路）：堵得最彻底，但 struct 里不能放 `string`、`Weapon` 这样的非空字段，也不能写 `Count: int = 1`。
- 决策 2：
  - **同 C#，不管**（ADR-0031 原来的规则）：类型说 `Name` 一定有值，实际却是 null。
  - **让 `FirstOrDefault()` 在 struct 上返回 `Slot?`**：用起来最顺，但 .NET 的函数做不到，要逐个特殊处理（.NET 10 里有 57 个这样的名字）；`int` 也得变成 `int?`，否则规则不一致，而 `scores.GetValueOrDefault(player) + points` 这种常见写法就编不过了。

## 后果

- 改 `init` 会影响别处：给 `Cell` 的 `init` 加一句检查，用到 `new array<Cell>(n)` 的地方会编译报错。报错可能在别的文件，但不会悄悄出错。C# 的 `unmanaged` 也是推断的，加一个引用字段同样会让别处编不过。
- 会漏认一些：samples 的 `Fixed` 只有 `private init`，写 `new array<Fixed>(100, func(i) = 0 as Fixed)`。以后可以用特性标明，随特性一起讨论（roadmap M3），不加关键字。
- 编译器仍管不到的：返回数组的函数（`ArrayPool<Slot>.Shared.Rent(4)`、`GC.AllocateArray`、`Array.Resize`）、反射和反序列化、C# 代码自己写的 `default`。签名上看不出来，class 的数组现在也是这样（ADR-0023 后果）。
- 别的程序集里 Nyxel 编出的 struct 暂时当 C# 的 struct，全零算合法；读 Nyxel 程序集时（M3）要把推断的结果写进程序集。
- 修订了 ADR-0023 决策 1、ADR-0031 决策 1、ADR-0053 决策 2，补充了 ADR-0015 决策 1、ADR-0024 决策 6，见它们的修订记录。
- 语言参考“全零的值”一节；实现见 semantic-analysis.md“全零的值”。
