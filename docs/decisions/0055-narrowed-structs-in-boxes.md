# ADR-0055: 接口、`object` 的变量收窄成 struct 以后：声明的类型能做的，照旧作用在原来的对象上

- 状态：已接受
- 日期：2026-12-22

## 背景

第四十七轮讨论。整体 review 时发现，接口类型的变量用 `is` 检查成 struct 以后，在它上面的改动会丢，编译器不报错：

```nyxel
interface ICooldown { func Tick(var self) }

struct Cooldown : ICooldown {
    public var Left: int = 10
    public func Tick(var self) { self.Left -= 1 }
}

var c: ICooldown = new Cooldown()
c.Tick()                            // Left 是 9
if c is Cooldown {
    c.Tick()                        // 改的是副本：Left 还是 9
}
```

原因是装箱。struct 的值当接口或 `object` 用时，.NET 把它放进堆上的一个对象（箱子），变量里存的是对这个对象的引用。要当 `Cooldown` 用，就要从箱子里取出来（拆箱），取出来的是一份副本。收窄（ADR-0010 决策 7）只改变变量的类型，`if` 里的 `c` 当作 `Cooldown`，编译器在每个用到 `c` 的地方都写成 `((Cooldown)c)`，所以 `c.Tick()` 改的是一份马上丢掉的副本。`c.Left = 3` 在 C# 那边编不过（CS0445）。

同一行 `c.Tick()`，在 `if` 外面改的是箱子里的值，在 `if` 里面改的是副本，读者看不出来（ADR-0003）。用户问：既然检查之前就能调用 `Tick`，为什么检查之后要在副本上执行？想先检查类型、再在原来的对象上执行，怎么写？当时的规则下只能在检查之前先存一个别的名字，在 `if` 里 `(c as ICooldown).Tick()`、`let again: ICooldown = c` 都已经晚了，拿到的是副本重新装箱出来的另一个对象。

C# 没有这个问题：`if (c is Cooldown cd)` 另起一个名字，`cd` 是副本，`c` 还是原来的接口。Nyxel 收窄时不另起名字（ADR-0009、ADR-0010），所以要自己定规则。

## 决策

**只有真的需要一个 `Cooldown` 值时才从箱子里取，其余都用原来的对象。**

```nyxel
if c is Cooldown {
    c.Tick()                        // 声明的类型 ICooldown 里有：在原来的对象上调用，和 if 外面一样
    let again: ICooldown = c        // 转回接口或 object：还是原来的对象
    Console.WriteLine(c.Left)       // Cooldown 自己的成员：读
    c.Left = 3                      // 错误：改的是副本（NYX2080）
    var copy = c                    // 要的是一个 Cooldown：复制一份
}
```

1. **声明的类型有的成员，在原来的对象上用。** 函数、属性（读和写）、索引器、把函数当值（`let show = c.Describe`）都算；声明的类型继承的接口里的、`object` 的（`c.ToString()`）也算。选哪个函数、参数和返回值的类型仍然按收窄后的 struct 来定，结果和直接在 struct 上调用一样，只是改动不会丢。
2. **转换成接口或 `object` 时，还是原来的对象**，不取出来重新装箱：赋给写了类型的变量、当实参、`as`、扩展的接收者（`extension ICooldown`）都一样。因此声明成 `object` 的变量可以写 `(o as ICooldown).Tick()`。
3. **其余的按副本算**（ADR-0032 决策 1 的表）：给 `Cooldown` 自己的字段、属性赋值，调用声明的类型里没有的 `var self` 函数，都是 NYX2080。接口里的属性只有 `get`、`Cooldown` 的有 `set` 时，赋值用的是 `Cooldown` 自己的 `set`，也算。要改就存进另一个 `var`，改完写回去。

适用于所有收窄成 struct 的局部变量、参数和扩展里的 `self`，不管是 `if`、提前 `return` 还是 `match` 的 `case is Cooldown`。声明的类型是类型参数时也一样：`T: ICooldown` 的变量检查成 `Cooldown` 以后，`Tick` 照旧在这个变量上调用，能不能调同没检查过的 T（ADR-0052 决策 5）。

`Health?` 检查过 null 不受影响：它没有箱子，也没有别的类型可以当，读出来是 `Nullable<Health>` 里那个值的副本，改它照旧是 NYX2080。

## 备选方案

- **收窄成 struct 以后，改它一律是 NYX2080**（最先提的）：规则最简单，和 `Health?` 一样。但检查之前能写的 `c.Tick()`，检查之后反而不能写，要先存一个别的名字；这种写法没有歧义，没有理由禁掉。
- **保持原样，在副本上执行**：改动悄悄丢掉。
- **另起名字**（C# 的 `c is Cooldown cd`）：两个名字各有各的含义，但推翻 ADR-0009、ADR-0010 的“收窄不另起名字”，空值检查也得跟着改。
- **直接改箱子里的值**（.NET 的 `Unsafe.Unbox<Cooldown>(c)` 返回指向箱子里的 `ref`）：`c.Left = 3` 也能写，规则最宽。但它是不安全的 API，.NET 的文档只允许用它改可变的 struct 的字段和属性：`int` 这类数值类型不行，把整个值换掉也不行，规则里要多出这些例外；几个变量指向同一个箱子时，看起来像在改自己的 struct，改的却是大家共用的那个。现在报错，以后要放开不影响已有的代码。
- **struct 实现的任何接口里的函数都在原来的对象上调用**：`object` 的变量检查成 `Cooldown` 以后也能直接写 `o.Tick()`。检查之前没有这个写法，读者没法用“和 `if` 外面一样”去理解；先按副本报错，需要时写 `(o as ICooldown).Tick()`。以后要放开同样不影响已有的代码。

## 后果

- 补充 ADR-0010 决策 7（收窄）和 ADR-0032 决策 1 的表（收窄以后读到的是副本），两篇都加了一句，见它们的修订记录。ADR-0052 决策 5 的“接口类型的值是引用，`let` 也能调”在收窄以后仍然成立：原来 `let c: ICooldown` 检查成 `Cooldown` 以后，`c.Tick()` 会报“`let` 不能改”。
- NYX2080 的消息说明副本是怎么来的：`'c', which gives a copy of the struct when it is used as a 'Cooldown'`。
- C# 的 struct 自己的、没标 `readonly` 的方法同 ADR-0032 决策 3：不用返回值是 NYX2080，用了返回值就在副本上调用。
- 语言参考“类型检查与收窄”一节、“函数与方法”的副本表按本 ADR 更新；实现见 semantic-analysis.md，降级见 lowering.md。
