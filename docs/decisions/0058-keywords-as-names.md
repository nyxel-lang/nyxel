# ADR-0058: 关键字当名字：`event`、`array` 等只在一处是关键字，别的用 `@` 转义；特性写 `[...]`

- 状态：已接受
- 日期：2026-12-22

## 背景

第五十轮讨论。.NET 和引擎的 API 里，有些参数和成员的名字正好是 Nyxel 的关键字。重写函数要照抄参数名（ADR-0052），所以这样的函数没法重写：Godot 处理输入的 `_Input(InputEvent @event)`，`ICollection.CopyTo(array, index)`。

数了公开 API 里参数名是 Nyxel 关键字的函数：

| 库 | 公开函数 | 参数名撞上 | 其中能重写或要实现的 |
|---|---|---|---|
| .NET 10 | 38353 | 400 | 84（`array` 66、`match` 11、`property` 6、`async` 1） |
| Godot 4.8 | 28954 | 322 | 32（`string` 9、`property` 7、`event` 6、`object` 6、`char` 3、`override` 1） |
| Unity 2021.3 | 21087 | 259 | 9（`property`） |
| MonoGame 3.8 | 1698 | 4 | 0 |

- 调用不受影响：`FindIndex(match = f)` 可以按位置传。要跳过前面的可选参数、只能写名字的有 3 个函数，都在 Godot（`Curve2D.AddPoint(position, in, out, index)`）。
- 成员名撞上的很少：Unity 有 5 个（`PanelSettings.match`），.NET 和 Godot 没有。类型和命名空间一个都没有。

其他语言有两种办法。一种是转义，给名字加记号表示“这是名字”：C# 的 `@event`，Swift、Kotlin 的反引号，Rust 的 `r#type`。另一种是上下文关键字，只在特定位置是关键字：C# 后来加的 `record`、`when`，Python 3.10 的 `match`。Nyxel 已经有 `flags`、`under`、`all`、`any`、`get`、`set`。

转义用什么符号，取决于特性（attribute）的写法用不用 `@`，所以这一轮把特性的写法也定了一半。

## 决策

1. **`event`、`property`、`extension`、`array` 改成上下文关键字**，别处照样当名字用。

   ```nyxel
   public override func _Input(self, event: InputEvent) {
       if event.IsActionPressed("jump") { self.Jump() }
   }

   public func CopyTo(self, array: array<Item>, index: int) {
       array[index] = self.first
   }
   ```

   - `event`、`property`、`extension` 只在声明的开头（修饰符后面）是关键字。声明只出现在文件顶层和类型里，那里不会以普通的名字开头，没有歧义。
   - `array`、`array2d`、`array3d` 只在写类型时是关键字，也就是后面跟着 `<`。类型、类型参数、命名空间别名不能叫 `array`。
   - 能重写或要实现的 125 个函数里，这样解决了 94 个。剩下的 Godot 函数都属于扩展引擎本身的类（`TextServerExtension` 等）。

2. **别的关键字当名字用时，前面写 `@`**，同 C#。`@` 不算名字的一部分。

   ```nyxel
   settings.@match = 0.5
   curve.AddPoint(p, @out = handle)

   public func RemoveAll(self, @match: Predicate<Item>) -> IImmutableList<Item> {
       return new Bag(self.items.Where(func(x) = not @match(x)))
   }
   ```

   - `_` 也可以这样写：.NET 的参数叫 `_` 时写 `@_`。
   - 命名实参也要写 `@`，不直接写关键字：`AddPoint(p, out = handle)` 看起来像 `out` 参数。

3. **`@` 只用来写别人起好的名字**。自己起的名字不能是关键字，报错并建议换名。

   ```nyxel
   let match = regex.Match(text)     // 错误：match 是关键字，换个名字
   let @match = regex.Match(text)    // 错误：同上
   let found = regex.Match(text)     // 这样写

   let @hp = 100                     // 错误：hp 不是关键字，不用写 @
   ```

   - 能带 `@` 的声明只有重写或实现时照抄来的：函数、属性的名字和函数的参数名。
   - 不需要的 `@` 也报错，包括 `@event`、`@array`：同一个名字只有一种写法。
   - 以后有需要，这两条都可以放开，不影响已有的代码。

4. **特性写在声明或参数的前面，用方括号**，同 C#。

   ```nyxel
   [Component]
   public class Enemy {
       [Export]
       public var Tags: List<string> = ["elite", "flying"]

       public func Hit(self, [Range(0, 10)] amount: float) { ... }
   }
   ```

   - 这里只定位置和括号。能写在哪些声明上、`[field: ...]` 这类目标、参数怎么写、要不要强制单独占一行、怎么写自己的特性，都留到 M3；在那之前写了是编译错误。

## 备选方案

- **决策 1：**
  - **只加转义，不改关键字**：规则最少，但 Godot 的每个输入函数里，每次用到 `event` 都要带记号。
  - **`match` 也改成上下文关键字**（Python）：`match (x) {` 开头像函数调用，要读到后面的 `{` 才分得清。
  - **都是保留字**（原来的决定，ADR-0020、ADR-0022 对 `array`）：`array` 和 `int` 一致，读者看到就知道是类型。但它是最常撞上的名字，现在 `let array = new array<int>(3)` 里同一个词有两个意思，靠后面有没有 `<` 区分。
- **决策 2 的符号：**
  - **反引号**（Swift、Kotlin）：用户不喜欢；在 Markdown 的行内代码里也要多包一层。
  - **`\match`**：没有主流语言这样用，反斜杠经过 Bash 等工具容易丢。
  - **`r#match`**（Rust）：不查文档看不懂。
  - **`match_`**（Python 的习惯）：是改名，会和真叫 `match_` 的名字混淆。
- **重写时名字是关键字就允许换参数名**：同一个函数经基类和子类调用时参数名不一样，ADR-0052 就是为了避免这个；也解决不了成员名。
- **命名实参直接写关键字**（Swift）：语法上没有歧义，但 `out = handle` 会被看成 `out` 参数。
- **决策 3：哪里都能用 `@`**（C#）：规则少一条，但从 C# 搬代码时会到处写 `@match`，而不是换个好名字。
- **决策 4：**
  - **`@Export`**（Kotlin、Swift、Java、GDScript）：一眼看出是标注，不用和下标、集合字面量共用 `[`。没选是因为特性是 .NET 的概念，名字和参数都来自 C# 的库，.NET、Unity、Godot C# 的文档都写 `[Export]`；选了它，`@` 就不能用来转义。
  - **`#[Export]`**（Rust、PHP 8）：符号更多，读者和 Agent 都没有更熟。
  - **写在声明后面**（GraphQL、Prisma）：`public var Speed: float @Export = 5`，先看到声明的是什么，和“类型写在名字后面”一个思路。但函数那行会很长，`[Component]`、`[Test]` 这类决定“这是什么”的标注反而最后才看到；写在初始值后面的 `5 [Export]` 会读成下标，所以只能用 `@`。
  - **写在关键字和名字之间**（C++ 的类型）：`public class [Component] Enemy`，搜 `class Enemy` 搜不到。

## 后果

- 改写 ADR-0020 决策 4、ADR-0022 决策 8 里“`array` 是保留字、不能当名字”。补充 ADR-0052 决策 1：照抄的参数名是关键字时写 `@`。
- ADR-0022“后果”里留的“特性要不要也用方括号”定了：用。集合字面量只出现在表达式里，特性只出现在声明和参数前面，行首的 `[` 也不会接到上一行（ADR-0013），没有歧义。
- 诊断：关键字当名字用原来报的是“match 的分支没有共同类型”这类不相干的错误，现在只报一条，说明它是关键字、怎么改（NYX1243）。`@` 用错的是 NYX1244、NYX1245、NYX2160，特性是 NYX1246；写成 `@Export` 时提示以后写 `[Export]`。
- 以后加新的关键字，会让用它当名字的代码编不过；别的库里的名字可以加 `@`，自己起的要改名。加之前先看能不能做成上下文关键字。
- 用 GodotSharp 4.8 试过，重写 `_Input`、`_Get(property)` 和 `AddPoint(p, @out = handle)` 都能编过。它没有可空标注，现在参数要写成 `event: InputEvent?` 再检查 null（ADR-0009）；把整个程序集当作非空的开关排在 M4（ADR-0040 决策 4），之后才能像上面的例子那样写。
- 编辑器的高亮跟着改：`event`、`property`、`extension` 只在声明开头上色，`array` 只在 `<` 前面上色。
