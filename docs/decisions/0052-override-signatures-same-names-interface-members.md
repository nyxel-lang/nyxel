# ADR-0052: 重写照抄签名、返回值可以去掉 `?`、不能和基类的成员同名、接口里先不写的、接口函数的 `var self`

- 状态：已接受（2026-12-22 修订）
- 日期：2026-11-15

## 背景

第四十四轮讨论。M2 开始实现继承和接口。ADR-0008 定了 `virtual` / `override` / `abstract` / `sealed` 的用词和含义同 C#，ADR-0015 定了重写时可见性和基类一致，ADR-0011 定了自己的函数在同一个类型里不重载。实现时还缺五条：重写的参数名和默认值、重写时类型里的 `?`、子类和基类的成员同名、接口里能写什么、struct 用 `var self` 实现接口函数。

两个概念：变量写的类型是静态类型（`let e: Enemy = new Slime()` 的 `Enemy`），它指向的对象的类型是运行时类型（`Slime`）。重写（基类 `virtual`、子类 `override`）之后，经哪种类型的变量调用，跑的都是运行时类型的版本；隐藏（子类另写一个同名的、不写 `override`）之后是两个不相干的函数，跑哪个看静态类型。

用 Roslyn 5.9（C# 14，开启可空检查）确认了 C# 的行为：

- 重写的函数可以换参数名、换默认值，都按调用处的静态类型取：`b.Hit(damage: 1)` 和 `((A)b).Hit(amount: 2)` 调的是同一个函数；`b.Hit()` 得到子类的默认值 5，`((A)b).Hit()` 得到基类的 1。
- 重写 `object.ToString()`（声明的是 `string?`）时写返回 `string` 没有警告，`new Slime().ToString().Length` 也没有警告，经 `object` 调用时有（CS8602）。参数从 `string` 改成 `string?`、返回值从 `string` 改成 `string?` 都不警告；反方向警告 CS8765、CS8764。
- 子类写和基类同名的函数、字段只警告（CS0108、CS0114），是隐藏。参数不同时是跨两层的重载：基类有 `Add(int)`、子类有 `Add(object)` 时，`new B().Add(1)` 选子类的 `Add(object)`。
- 接口里带体的函数（默认实现）只能经接口类型调用，`s.Log()` 编不过，要 `((IA)s).Log()`。两个接口有同名、签名不同的成员时，要显式实现（`string IC.Value()`）。
- struct 用会改自己的方法实现接口，经接口调用时改的是装箱出来的那个对象。

五项都按推荐定。

## 决策

1. **重写的参数列表照抄基类的：参数名一样，默认值也写得一样；基类没有默认值的不能加**。实现接口的函数照抄接口的，同样。

   ```nyxel
   class Enemy {
       public virtual func TakeDamage(self, amount: int, critical: bool = false) { ... }
   }

   class Slime : Enemy {
       public override func TakeDamage(self, amount: int, critical: bool = false) { ... }   // 照抄

       public override func TakeDamage(self, damage: int, critical: bool = false) { ... }   // 错误：参数名是 amount
       public override func TakeDamage(self, amount: int, critical: bool = true) { ... }    // 错误：默认值是 false
       public override func TakeDamage(self, amount: int, critical: bool) { ... }           // 错误：要写 = false
   }
   ```

   - 所以同一个函数不管经哪种类型的变量调用，带名字的实参和省略的实参都一样。
   - 诊断给出基类那一行的写法。改了基类的默认值，重写的要跟着改。
   - 重写和实现时，参数名不受命名检查（ADR-0006）：是基类定的。
   - 参数的 `out` / `ref` / `in` 也照抄（ADR-0015 决策 2）。
   - 基类的名字是 Nyxel 的关键字时，前面写 `@`（ADR-0058）：`public func RemoveAll(self, @match: Predicate<Item>)`。

2. **重写的返回类型可以去掉最外层的 `?`，其余的类型和基类的完全一样**。实现接口同样。

   ```nyxel
   public class Slime : Enemy {
       public override func ToString(self) -> string = $"Slime({self.hp})"   // object.ToString 是 string?
   }

   let text = slime.ToString()       // string：按 Slime 写的
   let o: object = slime
   let t = o.ToString()              // string?：object 写的
   ```

   - 去掉 `?` 是重写的函数承诺得比基类多（一定不是 null），经基类调用照旧按基类的 `T?` 处理，不会出错。经子类调用按子类写的类型。
   - 只是引用类型的 `?`：值类型的 `int?` 在 .NET 里是另一个类型 `Nullable<int>`，返回 `int?` 的不能重写成返回 `int`（C# 也不行）。
   - 属性同样：没有 `set` 的重写可以去掉类型的 `?`；有 `set` 时 `set` 收的值也是这个类型，要完全一样。
   - 参数不放宽：写成基类的类型，`?` 也算。里层的 `?`（`List<string?>`）也要完全一样。
   - 没有可空标注的程序集里的基类和接口，参数按 ADR-0009 读成 `T?`，重写时写 `other: Collider?`；整个程序集当作非空的项目开关见 ADR-0040 决策 4（M4）。
   - 返回类型换成子类（C# 9 的协变返回，`Clone() -> Cat`）先不支持，写了是编译错误。

3. **子类不能声明和基类成员同名的成员，`override` 除外**（补充 ADR-0011 决策 5）。

   ```nyxel
   public class Slime : Behaviour {
       public func Update(self, dt: float) { ... }        // 错误：Behaviour.Update 是 virtual，要重写写 override
       public func ToString(self) -> string = "slime"     // 错误：同上
       public func Destroy(self, delay: float) { ... }    // 错误：Behaviour 已经有 Destroy，函数不重载，换个名字
       var Tint: Color = Color.Green                      // 错误：Behaviour 已经有 Tint
   }
   ```

   - 只算子类看得见的：基类的 `public` 和 `protected` 成员（.NET 的基类还有别的程序集看不见的 `internal`，不算）。基类的私有成员子类看不见，同名没关系。
   - 函数、字段、属性、事件之间都算，静态的和实例的也算。基类是 virtual 的同名函数，诊断提示写 `override`；其余提示换个名字。
   - .NET 基类里本来就重载了的 virtual 方法，子类可以各自 `override`（ADR-0011 决策 5 的例外）。
   - 实现接口的函数可以和基类的成员同名，名字是接口定的（ADR-0011 决策 5 的另一个例外）：`class Slime : IEquatable<Slime>` 的 `Equals(self, other: Slime?)` 和 `object` 的 `Equals(obj: object?)`。
   - 引擎升级后基类新加了同名的成员，子类会编译错误，不会悄悄变成隐藏。

4. **接口里先能写不带体的实例函数和属性；带体的函数、静态成员、显式实现先不支持**，写了是编译错误，以后再定。

   ```nyxel
   public interface IDescribable {
       func Describe(self) -> string
       property Name: string { get }
   }

   public interface ILabel : IDescribable {          // 接口可以继承接口
       property Color: Color {
           get
           set
       }
   }
   ```

   - 带体的函数（C# 8 的默认实现）：C# 里只能经接口类型调用，和“看得见的成员就能调用”不一致。
   - 静态成员，包括 C# 11 给泛型数学用的 `static abstract`。
   - 显式实现（C# 的 `string IC.Value()`）：所以两个接口有同名、签名不同的成员时，一个类型没法同时实现。`IEnumerable<T>` 要两个返回类型不同的 `GetEnumerator`，暂时实现不了；自己的容器用 .NET 现成的（ADR-0031 决策 2）。
   - 签名一样的同名成员，一个函数同时实现几个接口的，同 C#。
   - 事件随事件一起做（ADR-0029 决策 3）。

5. **接口函数写 `self` 表示实现不会改自己，写 `var self` 表示 struct 的实现可以改自己**（同 Swift 的 `mutating`）。

   ```nyxel
   interface ICooldown {
       func Ready(self) -> bool
       func Tick(var self, dt: float)
   }

   struct Cooldown : ICooldown {
       var left: float = 0
       public func Ready(self) -> bool = self.left <= 0        // 接口写 self：只能用 self 实现
       public func Tick(var self, dt: float) { self.left -= dt }
   }

   class Timer : ICooldown {
       var left: float = 0
       public func Ready(self) -> bool = self.left <= 0
       public func Tick(self, dt: float) { self.left -= dt }   // class 照常写 self（ADR-0008）
   }
   ```

   - struct 只有对着接口里的 `var self` 才能用 `var self` 实现；接口写 `var self` 时 struct 用 `self` 实现也行（不改自己）。
   - 接口类型的值是引用：`let c: ICooldown = cooldown` 是装箱出来的对象，`c.Tick(dt)` 改的是它，`let` 也能调，同 class。
   - 泛型代码对 T 的值调用接口函数时，按签名上的 `self` / `var self` 判断能不能调，规则同 struct 的函数（ADR-0032），在泛型那一步实现。
   - .NET 的接口没有这个标记：struct 用 `self` 还是 `var self` 实现都行，同 C#（`IEnumerator<T>.MoveNext` 用 struct 实现就要改自己）。对 T 的值调用 .NET 接口的函数，同 C# 里没标 `readonly` 的 struct 方法（ADR-0032 决策 3）。

## 备选方案

- 决策 1：
  - **同 C#，名字、默认值各写各的**：Agent 熟，但同一个对象的同一个函数，经不同类型的变量调用，带名字的实参和省略时的值都不一样。C++ 的书专门有一条“别在重写时改默认值”。
  - **同 Kotlin，名字要一样，重写时不写默认值、沿用基类的**：一致性同样有了，但读子类的人看到 `critical: bool` 没有默认值，其实能省略；Agent 和 IDE 照抄基类签名时反而报错。
- 决策 2：
  - **完全一样，同 ADR-0050 对 lambda 的规则**：最简单，但 `override func ToString(self) -> string?` 之后 `slime.ToString()` 是 `string?`，用之前要检查一个不会出现的 null。ADR-0050 不放宽的理由是“这个方向没有非写不可的场景，不写类型就行”；重写的类型必须写，`ToString`、`Name: string? { get }` 这类 .NET 签名子类确实能保证非空。
  - **参数也可以加 `?`**（同 C# 不警告的两个方向）：同样安全，但没想到要用的场景，读者要多记一个方向。
- 决策 3：
  - **同 C#，同名只是隐藏**：Nyxel 还没有警告，一开始等于完全不报。忘写 `override` 的 `Update` 永远不会被引擎调用，C# 里很常见。
  - **同 Kotlin / Swift，参数一样的必须 `override`，参数不同的算重载**：堵上了忘写 `override`，但 Nyxel 自己的函数在一个类型里不重载（ADR-0011），跨两层却能重载，读 `self.Destroy(...)` 的人分不清是哪个；还有 `Add(object)` 抢走 `Add(1)` 的坑。
- 决策 4：**现在就照 C# 做这三种**：互操作更全，`IEnumerable<T>` 能实现。不选：默认实现的调用规则和别处不一样；静态抽象成员要和泛型一起设计；显式实现要新的写法，用处少。以后放开不会让已有代码失效。
- 决策 5：**同 C#，接口函数只写 `self`，struct 用 `var self` 实现也行**：规则少一条，但泛型代码对 T 的值调用接口函数时不知道会不会改它，只能都按 ADR-0032 决策 3 处理（在不能改的值上调用、又不用返回值就报错），`class` 实现的也一样被挡。

## 后果

- 补充 ADR-0008 决策 1（继承）、ADR-0011 决策 5（不重载扩大到基类看得见的成员）、ADR-0015 决策 2（`out` / `ref` 照抄），没有改动原来的规则。
- 事件的参数照 ADR-0029 决策 3，名字自己起：`emit` 只在声明事件的类型里写，处理函数按位置接收，不受决策 1 影响。
- language-reference“class、struct、interface”一节加重写和接口的规则，“函数与方法”的不重载一条补上基类；semantic-analysis.md 写进实现，lowering.md 写进降级。
- 别的程序集用 Nyxel 编出的接口时，`var self` 要编进元数据（特性）才看得见，随 M3 读 Nyxel 程序集一起做；读不到时按 .NET 的接口处理。
- 待定：接口的默认实现、静态成员、显式实现；协变返回类型。

## 修订记录

- 2026-12-22：补上基类的名字是关键字时怎么写（决策 1），见 ADR-0058。
