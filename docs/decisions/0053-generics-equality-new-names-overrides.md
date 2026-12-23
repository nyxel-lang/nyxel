# ADR-0053: 泛型里 T 的 `==` 按 `Equals`、`new()` 要能写 `new X()`、泛型类型里的名字、重写泛型函数照抄类型参数

- 状态：已接受（2026-12-22 修订）
- 日期：2026-11-24

## 背景

第四十五轮讨论。M2 开始让 Nyxel 自己声明泛型类型和函数。写法（ADR-0012）、`T?` 和 `notnull`、元素是 T 的数组、不声明协变逆变（ADR-0031）、接口函数的 `var self`（ADR-0052 决策 5）都已经定了；实现时还缺四条：对 T 的值用 `==`、`new()` 约束碰上写了 `init` 的 Nyxel struct、泛型类型里的名字、重写和实现泛型函数时类型参数怎么写。

编译器检查泛型代码时只知道约束，不知道 T 实际是什么。用 Roslyn 5.9（C# 14，开启可空检查）确认了 C# 在这几处的行为：

- 没约束、只有接口约束、只有 `struct` 约束的 T，`a == b` 编译不过（CS0019），`a == null` 可以。`where T : class` 的 `a == b` 比引用：`Same("slime", new string("slime"))` 是 `False`，直接写 `"slime" == 副本` 是 `True`。
- 所有 struct 都满足 `new()`。`where T : new()` 的 `new T()` 对 `struct Hp { public Hp(int v) { ... } }` 得到全零的值，构造函数不跑。
- 在 `class Pool<T>` 里写 `Pool.count` 是 CS0305，要写 `Pool<T>.count`；每个 `Pool<X>` 各有一份静态字段。
- 函数的类型参数和外层类型的同名只警告（CS0693）。
- `override` 的泛型函数不能写约束（CS0460，`class` / `struct` 除外），约束从基类继承；类型参数可以改名。实现接口的泛型函数反过来，约束必须写，而且要和接口的一样（CS0425）。
- 没约束的 T 的值直接调用成员只警告（CS8602）。

四项都按推荐定。

## 决策

1. **对 T 的值用 `==`，意思是 .NET 的“相等”：`EqualityComparer<T>.Default.Equals(a, b)`。** 什么约束的 T 都能用。

   ```nyxel
   static func IndexOf<T>(items: List<T>, target: T) -> int {
       for i in 0..<items.Count {
           if items[i] == target { return i }
       }
       return -1
   }
   ```

   - 适用于类型是类型参数（或它的 `T?`）的值：两边有一边是 T，另一边能隐式转换成它。和 `null` 比照旧是检查 null（ADR-0009）。
   - 结果和不在泛型里直接写 `==`（ADR-0030）一样的：T 是 Nyxel 的 struct、enum（比内容），`string`（比内容），没重写 `Equals` 的 class（比引用）。不一样的只有两种：重写了 `Equals` 的 class（直接写比引用，这里按 `Equals`），float 的 NaN（`Equals` 认为两个 NaN 相等）。
   - `Dictionary`、`HashSet`、`List.Contains` 判断相等用的就是它。.NET 对它有专门优化，值类型实现了 `IEquatable<T>` 时不装箱。
   - `!=` 是它的反面。`<`、`>` 这些照旧要约束（`IComparable<T>`，调 `CompareTo`）。
   - 降级：`global::System.Collections.Generic.EqualityComparer<T>.Default.Equals(a, b)`。

2. **填给 `new()` 约束的类型要在 Nyxel 里能写 `new X()`；只有 `new()` 约束的 T 能写 `new T()`。**

   ```nyxel
   struct Hp {
       let value: int
       init(v: int) { self.value = if v < 1 then 1 else v }
   }
   static func Make<T: new()>() -> T = new T()

   let hp = Make<Hp>()     // 错误：Hp 只能经过 init(v) 创建
   ```

   - 能填的：有不带参数的公开 `init` 的 class（同 C#，参数都有默认值的不算）；C# 的 struct，除非全零对它不合法（`KeyValuePair<int, Enemy>`，ADR-0057 决策 4）；没写 `init` 或者有不带参数的公开 `init` 的 Nyxel struct。
   - 道理同 ADR-0023 决策 1、ADR-0031 决策 2：Nyxel 的 struct 写了带参数的 `init`，就必须经过它创建（`new Hp()` 是 NYX2013），泛型不能绕过去。
   - `T: struct`、`T: unmanaged` 光有它们不能 `new T()`：T 可能是写了 `init` 的 Nyxel struct。
   - 调用 .NET 里带 `new()` 约束的泛型函数（`Activator.CreateInstance<T>()`）也按这条查。

3. **泛型类型里的名字：静态成员写全类型实参，类型参数不能和外层的同名。**

   ```nyxel
   class Pool<T: class> {
       static var created: int = 0
       func Make(self) -> T {
           Pool<T>.created += 1          // 不能写 Pool.created
           ...
       }
       func Put<T>(self, item: T) { }        // 错误：T 已经是 Pool 的类型参数
   }
   ```

   - 静态成员同 C#、同 ADR-0008：经类型名，泛型类型的名字包括类型实参。.NET 里每个 `Pool<X>` 各有一份静态字段，写全 `Pool<T>` 让读者看得出这是“这个 T 的那一份”，不会以为所有 Pool 共用一个计数。
   - 类型参数和外层类型的类型参数同名是错误，是 ADR-0036“一个名字只指一个东西”的延伸；类型参数和普通参数不能同名（ADR-0035）同样是错误。

4. **重写和实现泛型函数时，类型参数照抄：名字和约束都和基类或接口的一样**（补充 ADR-0052 决策 1）。

   ```nyxel
   abstract class Picker {
       public abstract func Pick<T: IComparable<T>>(a: T, b: T) -> T
   }
   class MaxPicker : Picker {
       public override func Pick<T: IComparable<T>>(a: T, b: T) -> T =
           if a.CompareTo(b) >= 0 then a else b
   }
   ```

   - 个数、名字、每个约束都一样；约束里提到别的类型参数时按位置对应（基类的 `T` 对这里的 `T`）。参数和返回类型按对应好的类型参数比，规则同 ADR-0052。
   - 读重写的函数就能看到约束，知道 `a.CompareTo` 从哪来；重写和实现接口是同一种写法。
   - 降级：`override` 去掉 C# 不让写的约束，只留 T? 需要的 `class` / `struct`；实现接口的照写。

## 备选方案

- 决策 1：
  - **同 C#，没约束、接口约束、struct 约束的 T 不能 `==`，`T: class` 比引用**：Agent 熟，但 `T: class` 的 `string` 突然比引用，泛型里外同一个 `==` 结果不同，正是读者会读错的地方。
  - **都不能 `==`，写 `EqualityComparer<T>.Default.Equals(a, b)` 或 `ReferenceEquals(a, b)`**：最严，没有一处和非泛型不同，但最常见的写法要写一长串，Agent 第一次写 `==` 必然报错。
- 决策 2：**同 C#，所有 struct 满足 `new()`**：调用 .NET 的泛型函数没有额外限制，但 `new T()` 得到全零的 `Hp`，绕过了它的 `init`，正是 ADR-0023 要挡的。
- 决策 3：
  - **在 `Pool<T>` 里面 `Pool` 就是 `Pool<T>`**（Swift 是这样）：短，但读到 `Pool.created` 像是所有 Pool 共用一个。
  - **类型参数和外层同名只是遮蔽**（同 C# 的警告 CS0693）：里面的 `T` 和外面的 `T` 是两个类型，同一个类型里一个名字两种意思。
- 决策 4：**同 C#，重写不写约束、实现接口要写**：Agent 熟，但重写的函数里看不到约束，`a.CompareTo` 从哪来要去翻基类；两种情况写法相反。

## 后果

- 补充 ADR-0030 决策 3（`==` 扩大到类型参数的值）、ADR-0012 决策 7（`new()` 的含义）、ADR-0008 和 ADR-0036（名字）、ADR-0052 决策 1（照抄扩大到类型参数），没有改动原来的规则。
- 都是语义规则，Parser 不用改。语义分析：T 的 `==` 绑定成单独的节点，降级成 `EqualityComparer<T>.Default.Equals`；`new()` 约束对 Nyxel 的类型看它的 `init`；`new T()`；类型参数和外层同名；重写、实现泛型函数时比较类型参数。
- 别的程序集里 Nyxel 编出的 struct 被当作 C# 的 struct，满足 `new()`（读 Nyxel 程序集随 M3 一起做）。

## 修订记录

- 2026-12-22：C# 的 struct 里存着全零不合法的类型时，不能填给 `new()`（决策 2，原来 C# 的 struct 都能填），见 ADR-0057。
