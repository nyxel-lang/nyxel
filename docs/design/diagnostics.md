# 诊断

依据：ADR-0003（诊断说清在哪、为什么、怎么改；工具输出机器可读）、ADR-0019（错误码格式）。错误码在 `src/Nyxel.Compiler/Diagnostics/DiagnosticDescriptors.cs` 里定义，本文列出全部错误码；新增错误码时两边一起改（DiagnosticCatalogTests 会检查每个错误码都写进了本文）。

## 格式

```
Slime.nyxel(12,21): error NYX1103: '+' can't end a line; move it to the start of the next line.
```

- MSBuild 的标准格式 `路径(行,列): error 错误码: 消息`，编辑器和 CI 的问题匹配器能直接识别。
- 行和列从 1 开始，列按 UTF-16 码元数（和 `#line`、LSP 一致，见 debug-mapping.md）。一个 Tab 算一列。
- 位置是问题开始的地方。“缺了 X”的错误：缺的东西所在行还有别的记号时指向那个记号（“Expected ')', found 'x'”），否则指向上一个记号的末尾，也就是缺东西的那一行行尾。
- 消息用英文。一句话说清问题；能给出正确写法的直接写出来。

## 错误码

`NYX` 加四位数字，一经发布不再改变含义，删掉的也不重用（ADR-0019）。

| 范围 | 阶段 |
|---|---|
| `NYX1xxx` | 词法和语法 |
| `NYX2xxx` | 语义分析 |

- 段内按添加顺序编号：新错误码取这一段当前最大的号加一。号里不带类别，类别看下面分开的表（词法、语法、其他语言的写法）。
- 早期的号按类别分过段（1001 起词法、1101 起语法、1150 起其他语言的写法），留下的空号不再补。

### 词法

| 错误码 | 什么时候 | 例子 |
|---|---|---|
| `NYX1001` | 不认识的字符 | `a # b` |
| `NYX1002` | 字符串、字符字面量、单行原始字符串到行尾还没闭合 | `"abc`、`'a` |
| `NYX1003` | 不合法的转义序列 | `"a\qb"` |
| `NYX1004` | 数字带类型后缀（ADR-0007） | `2.5f`、`10L` |
| `NYX1005` | 数字写法不对 | `1_`、`0x` |
| `NYX1006` | 整数超出 `ulong` | `18446744073709551616` |
| `NYX1007` | 块注释（ADR-0007 没有块注释） | `/* ... */` |
| `NYX1008` | 逐字字符串（ADR-0020：改用原始字符串） | `@"C:\x"` 写成 `"""C:\x"""` |
| `NYX1009` | 字符字面量不是正好一个字符（ADR-0020） | `''`、`'ab'` |
| `NYX1010` | 小数点开头的数字 | `.5` 写成 `0.5` |
| `NYX1011` | 插值字符串的 `{` 没有闭合，后面的行里也没有闭合它的 `}` | `$"a {b` |
| `NYX1012` | 插值字符串里单独的 `}` | `$"a } b"` 写成 `}}` |
| `NYX1013` | 写了 C# 的 `..`（ADR-0010 只有 `..<` 和 `...`）。由 Parser 报，切片到末尾的 `a..` 另见 `NYX1170` | `0..5`、`items[..3]` |
| `NYX1014` | 多行原始字符串到文件末尾还没闭合 | |
| `NYX1015` | 原始字符串里连续的引号不少于开头的引号 | `"""a""""` |
| `NYX1016` | 多行原始字符串的某一行不以结尾 `"""` 前的空白开头 | |
| `NYX1017` | 多行原始字符串没有内容行 | `"""` 换行 `"""`；空字符串写 `""` |
| `NYX1018` | 插值原始字符串的文字里有它容不下的大括号 | `$"""{{x}}"""`；文字里要 `{` 就用 `$$"""` |
| `NYX1019` | 插值原始字符串的插值没在同一行用足大括号闭合 | `$$"""{{x}"""` |
| `NYX1020` | 普通字符串前写了多个 `$` | `$$"x"` |
| `NYX1234` | 插值的 `{ }` 跨行，在后面某一行闭合（C# 11 的写法，ADR-0035）；照 C# 读完这个洞 | 长的表达式先 `let n = ...`，再写 `$"... {n}"` |

### 语法

| 错误码 | 什么时候 | 例子 |
|---|---|---|
| `NYX1101` | 缺了某个记号、表达式、类型或声明 | `F(a, b` 换行后没有 `)` |
| `NYX1102` | 不该出现的记号 | lambda 参数里的 `self`、前面没有 `if` 的 `else` |
| `NYX1103` | 运算符（含 `.`、`?.`、`with`）写在行尾，括号里也一样（ADR-0019、ADR-0027）；当值用的 `if` 的 `then`、`else` 写在行尾（ADR-0043） | `a +` 换行 `b`；`if c then` 换行 `a` |
| `NYX1104` | `{` 不在前面内容的同一行（ADR-0013） | `if a` 换行 `{` |
| `NYX1105` | `{ }` 形式的 `else` / `catch` / `finally` 不在 `}` 的同一行（当值用的 `if` / `try` 可以写在下一行开头，ADR-0025） | `}` 换行 `else {` |
| `NYX1106` | 一行写了两条语句、两个成员、两个分支或两个访问器 | `let a = 1 let b = 2` |
| `NYX1107` | 一行以不能续行的记号开头（ADR-0013 的续行规则） | `let a` 换行 `= 1` |
| `NYX1108` | 修饰符顺序不对，消息给出正确顺序（ADR-0019） | `static public` |
| `NYX1109` | 同一个修饰符写了两次 | `public public` |
| `NYX1110` | `namespace` 不在文件开头（ADR-0012） | `import` 之后的 `namespace` |
| `NYX1111` | 一个文件有两个 `namespace` | |
| `NYX1112` | `import` 写在声明之后 | |
| `NYX1113` | 文件顶层写了类型以外的成员 | 顶层的 `func` |
| `NYX1114` | 类型里声明类型（ADR-0020） | `class` 里的 `enum` |
| `NYX1115` | 字段没写类型（ADR-0006） | `var hp = 100` 写成 `var hp: int = 100` |
| `NYX1116` | 函数、事件、enum case 的参数没写类型 | `func F(a)` |
| `NYX1117` | `self` 不是第一个参数 | `func F(a: int, self)` |
| `NYX1118` | 参数写了 `var` / `let`（ADR-0014，只有 `var self`） | `func F(var a: int)` |
| `NYX1119` | `self` 写了类型 | `func F(self: C)` |
| `NYX1120` | `try` 后面没有 `catch` 也没有 `finally`（ADR-0014） | |
| `NYX1121` | 区间连写（ADR-0019） | `0..<1..<2` |
| `NYX1122` | 在要值的地方赋值（ADR-0011） | `if a = b`、`a = b = c` |
| `NYX1123` | `match` 分支或 `await all` / `await any` 一项的 `->` 右边直接写 `let`、`using`、`await using`、循环、`if` / `try` 语句（ADR-0025：当语句用时简单语句和块可以直接写），或当值用时写了 `emit` 等语句；消息按用法说明 | `case 1 -> let a = 2` |
| `NYX1124` | 元组类型的元素没有名字（ADR-0021），每个元组报一次 | `(int, int)` 写成 `(Min: int, Max: int)` |
| `NYX1125` | 元组、解构只有一个元素 | `(A: int)`、`let (a) = x` |
| `NYX1126` | 解构里写了类型或嵌套的括号（ADR-0021 只接受名字） | `let (a: int, b) = x`、`let ((a, b), c) = x` |
| `NYX1127` | 区间写在 `for`、`case`、切片以外的地方（ADR-0022：区间不是值） | `let r = 0..<10`、`F(1...3)` |
| `NYX1128` | `for` 里的区间后面接了 `Reversed()` / `StepBy(n)` 以外的成员 | `(0..<n).Reverse()` |
| `NYX1129` | 切片以外的区间省略了一边，或切片两边都省略 | `for i in 2...`、`case ..<10`、`items[...]` |
| `NYX1175` | enum 的底层类型不是一个整数类型（ADR-0024） | `enum E : float`、`enum E : byte, int` |
| `NYX1176` | `struct enum`、`class enum` 写了底层类型、case 的值或 `flags`（ADR-0029：它们冒号后面是接口） | `enum E : int { case A(X: int) }`、`struct enum E : IFoo { case A = 1 }` |
| `NYX1177` | 有的 case 写了值、有的没写，每个没写的报一次 | `case A = 1` 之后的 `case B` |
| `NYX1178` | flags enum 的 case 没写值，每个报一次 | `flags enum E { case A }` |
| `NYX1179` | `struct enum` 既没有带数据的 case，也没写接口（ADR-0029） | `struct enum E { case A }` 写成 `enum E` |
| `NYX1182` | `eval` 块单独当语句（ADR-0025） | `eval { ... }` 写成 `let x = eval { ... }` |
| `NYX1183` | `eval` 外面的 `give`，包括 `eval` 里的 lambda 里的 | 顶层的 `give 1`、`b ?? give 0` |
| `NYX1184` | `eval` 块里的 `return`（lambda 里的不算） | 让块给出 `null`，在块后面写 `?? return` |
| `NYX1185` | `eval` 块里的 `break` / `continue` 要离开块（块里自己的循环不算） | `for` 里的 `eval { if a { break } ... }` |
| `NYX1186` | `eval` 块是空的，或者最后一句是没有 `give` 的表达式（其他走到末尾的路径在语义分析查） | `eval { ...; r * 2 }` 写成 `give r * 2` |
| `NYX1188` | 当值用的 `if` / `try`（`if c then a else b`、`try a catch e: E -> b`）单独当语句 | `if a then F() else G()` 写成 `if a { F() } else { G() }` |
| `NYX1189` | 同一个 `if` / `try` 的分支两种形式混用 | `if a { } else 1`、`if b then 1 else { 2 }` |
| `NYX1190` | 当值用的 `match`、`await all` / `await any` 有 `{ }` 块分支 | `case 1 -> { ... }` 写成 `case 1 -> eval { ... give 值 }` |
| `NYX1191` | 当值用的 `if` / `try` 当运算数，或直接写在另一个 `if` / `try` 的分支里（`else if` 不算） | `1 + if b then 1 else 2`、`if a then if b then 1 else 2 else 3`，加括号 |
| `NYX1192` | 当值用的 `if` 没有 `else` | `if b then 1` |
| `NYX1194` | `_` 用作名字（ADR-0026：它是保留记号） | `let _ = 1`、`for _ in xs` |
| `NYX1195` | `_` 用作值 | `let a = _`、`F(_)`；只有 `out _` 可以 |
| `NYX1196` | 成员上写了 `private`（ADR-0026：默认就是私有，只有访问器写 `private set`；`init` 默认公开，可以写 `private init`，ADR-0040） | `private var x: int = 0` |
| `NYX1197` | setter 写了表达式体（ADR-0026：只有 getter 能写 `get = 表达式`） | `set(value) = x` |
| `NYX1198` | `with (...)` 不在 `new 类型(...)` 后面（ADR-0027：复制已有的值再改几个成员还是待定） | `self.pos with (Y = 0)` |
| `NYX1199` | `with (...)` 里的一项没写成员名 | `new Spin() with (2)` 写成 `with (Speed = 2)` |
| `NYX1201` | 索引器没有参数（ADR-0029） | `property self[]: int` |
| `NYX1202` | 索引器写了初始值、`static`，或写在扩展里（C# 14 的 extension 块不支持） | `property self[i: int]: int = 0 { get }`、`static property self[...]` |
| `NYX1203` | 事件、索引器或运算符的参数写了默认值，索引器或运算符的参数是 `out` / `ref` | `event Died(slime: Slime = null)`、`property self[i: out int]`、`operator %(a: S, b: S = 1)` |
| `NYX1205` | enum 的 case 写在成员后面（ADR-0029：先写全部 case） | `func F(self) { }` 之后的 `case A` |
| `NYX1206` | enum 里写了实例字段、`static var`、`init`、事件、索引器或自动属性（`static let` 可以，ADR-0045） | case 后面的 `var x: int = 0` |
| `NYX1207` | enum 的成员写了 `protected`、`virtual`、`abstract`、`sealed`、`override` | `public override func ToString(self)` |
| `NYX1208` | enum 的函数写了 `var self` | `func F(var self)` 写成 `func F(self)` |
| `NYX1209` | 不带数据的 `enum` 写了接口（C# 的 enum 不能实现接口） | `enum E : IFoo { case A }` 写成 `struct enum E : IFoo` |
| `NYX1210` | 运算符没写 `public`（ADR-0030：运算符总是公开的，不写读起来像私有） | `operator +(a: S, b: S) -> S` 写成 `public operator +` |
| `NYX1211` | 运算符写了 `public` 以外的修饰符；`static` 的消息说明它没有 `self`，本来就是静态的 | `public static operator -(a: S) -> S` |
| `NYX1212` | 声明 `==` 或 `!=`（ADR-0030：struct 和 enum 比内容，class 比引用） | `public operator ==(a: S, b: S) -> bool` |
| `NYX1213` | 声明 `>`、`<=` 或 `>=`（ADR-0030：只写 `<`，另外三个由它生成） | `public operator >=(a: S, b: S) -> bool` |
| `NYX1214` | 声明不能定义的运算符：`and`、`or`、`not`、`??`、`is`、区间、复合赋值、`++` 等 | `public operator and(a: S, b: S) -> S` |
| `NYX1215` | 运算符的参数个数不对：`~` 和转换一个，`+` `-` 一个或两个，其余两个 | `public operator *(a: S) -> S` |
| `NYX1216` | 运算符写了 `self`（ADR-0030：没有 `self`，操作数都是参数） | `public operator +(self, b: S) -> S` |
| `NYX1217` | 运算符没写返回类型 | `public operator /(a: S, b: S) = a` |
| `NYX1218` | 运算符写在接口或 enum 里，转换写在扩展里（C# 14 的 extension 块不支持转换） | `interface I { public operator +(...) }`、`extension V { public operator as(...) }` |
| `NYX1219` | struct 或 enum 声明 `Equals`、`GetHashCode`（ADR-0030：编译器生成，比内容） | `public override func Equals(self, obj: object?) -> bool` |
| `NYX1220` | 声明了 `operator <` 的类型又写 `CompareTo`（ADR-0030：`CompareTo` 由 `<` 生成） | `func CompareTo(self, other: S) -> int` |
| `NYX1223` | 类型参数前写了 `in` / `out`（ADR-0031：暂不声明协变逆变），按没写读下去 | `interface ISource<out T>` 写成 `interface ISource<T>` |
| `NYX1224` | `extension` 后面的类型参数没出现在被扩展的类型里（ADR-0031，C# 的 CS9295） | `extension<T, U> List<T>`：`U` 写在用它的方法上 |
| `NYX1227` | 同一个文件里两个导入用了同一个别名（ADR-0033） | `import A under X` 和 `import B under X` |
| `NYX1228` | `await all` / `await any` 的一行不以 `case` 开头（ADR-0034）；调用、`let` 这类行照 `case` 读，别的跳过 | `self.FadeIn()` 写成 `case self.FadeIn()` |
| `NYX1229` | `await all` / `await any` 的一项写了 `await`，包括套在里面的 `await all` | `case await self.Load()` 写成 `case self.Load()` |
| `NYX1230` | 一项给已有的变量或成员赋值（各项谁先完成不确定）；右边照常读成这一项 | `case self.texture = Load()` 写成 `case let t = Load() -> self.texture = t` |
| `NYX1231` | `await all` / `await any` 不到两项 | 只等一样东西就写 `await` |
| `NYX1232` | 一项起了名字但没有 `->` 分支（名字只在自己的分支里可见） | `case let tex = Load()`；要在块后面用，写 `let (a, b) = await all { ... }` |
| `NYX1239` | 局部变量没写初始值（ADR-0042：局部变量在声明的地方给值；字段可以留给 `init`）。这一行另有错误时只报那个错误 | `let label: string` 之后各分支赋值，写成 `let label = if c then "a" else "b"` |
| `NYX1240` | `init` 上写了 `public`（ADR-0042：`init` 默认公开，只写 `private init`、`protected init`） | `public init() { }` 写成 `init() { }` |
| `NYX1242` | 语句形式的 `if` 写了 `then`（ADR-0043：`then` 只用在当值用的 `if`，语句的 `{` 已经标出条件结束）；`then` 跳过后照语句读 | `if c then { ... }` 写成 `if c { ... }` |
| `NYX1243` | 关键字当成了名字（ADR-0058）。自己起的名字要换一个；别的代码里的名字（`.` 后面、命名实参、照抄的参数名）写 `@`。一个名字只在起名的地方报，后面用它的地方不再报；类型叫 `array` 也报这个 | `let match = ...` 写成 `let found = ...`；`FindIndex(match = f)` 写成 `FindIndex(@match = f)` |
| `NYX1244` | 自己起的名字带了 `@`（ADR-0058 决策 3） | `let @match = ...` 写成 `let found = ...` |
| `NYX1245` | `@` 后面的词本来就能当名字（ADR-0058 决策 3） | `@event`、`@hp` 去掉 `@` |
| `NYX1246` | 写了特性，编译器还不支持（roadmap M3）；写成 `@Export` 的提示以后用方括号（ADR-0058 决策 4） | `[Export]`、`@Export` |

### 其他语言的写法

这些写法在 C# 等语言里合法，Agent 和 C# 程序员最容易写出来。每条都给出 Nyxel 的写法，Parser 按正确写法继续往下读，不连带报别的错。

| 错误码 | 写法 | 应该写成 |
|---|---|---|
| `NYX1150` | `&&`、`\|\|`、`!x` | `and`、`or`、`not x`（ADR-0010） |
| `NYX1151` | `i++`、`--i` | `i += 1`、`i -= 1`（ADR-0010） |
| `NYX1152` | `=>` | `match` 分支用 `->`，lambda 写 `func(x) = 表达式`（ADR-0009、0012） |
| `NYX1153` | 行尾的 `;` | 删掉（ADR-0005） |
| `NYX1154` | `(int)x` | `x as int`（ADR-0014） |
| `NYX1155` | `F(count: 3)`、`(Min: 1, Max: 2)` | `F(count = 3)`、`(Min = 1, Max = 2)`（ADR-0011、0021） |
| `NYX1156` | `x is Enemy e` | `x is Enemy`，`x` 自己被收窄（ADR-0010） |
| `NYX1157` | `a ? b : c` | `if a then b else c`（ADR-0007、0043） |
| `NYX1158` | `x!` | `x ?? throw new 异常("原因")`（ADR-0009） |
| `NYX1159` | `using var r = ...`、`await using var r = ...` | `using r = ...`（ADR-0015）、`await using r = ...`（ADR-0034） |
| `NYX1160` | `using (...) { }` | `using r = ...`，在所在块结束时释放（ADR-0015） |
| `NYX1161` | 文件开头的 `using System` | `import System`（ADR-0012） |
| `NYX1162` | `for (var i = 0; ...; ...)`、`for (x in xs)` | `for i in 0..<n`、`for x in xs`（ADR-0010） |
| `NYX1163` | `case 1, 2` | `case 1 or 2`（ADR-0010） |
| `NYX1164` | `int[]`、`int[,]` | `array<int>`、`array2d<int>`（ADR-0020、0022） |
| `NYX1165` | `new Enemy[10]`、`new Tile[w, h]` | `new array<Enemy>(10)`、`new array2d<Tile>(w, h)`（ADR-0020、0022） |
| `NYX1166` | 语句位置单独的 `{ ... }` | 算一个值用 `let x = eval { ... give 值 }`（ADR-0025），否则拆成函数（ADR-0020） |
| `NYX1167` | `new T { X = 1 }`、`new List<int> { 1, 2 }`、`new int[] { 1, 2 }` 这类初始化器 | 设成员写 `new T() with (X = 1)`（ADR-0027），带元素创建用集合字面量 `[1, 2]`（ADR-0022）；消息按花括号里的内容给出其中一种 |
| `NYX1168` | 元组类型 `(int Min, int Max)` | `(Min: int, Max: int)`（ADR-0021） |
| `NYX1169` | 循环标签 `outer: for`、`break outer`、`continue outer` | 拆成函数，用 `return` 跳出（ADR-0021） |
| `NYX1170` | 切片到末尾 `name[1..]`（也报 `name[1..<]`） | `name[1...]`（ADR-0022） |
| `NYX1171` | 从末尾数 `items[^1]` | `items[items.Count - 1]`，数组和字符串用 `Length`（ADR-0022） |
| `NYX1172` | 集合字面量里的展开 `[..a, ..b]`、`[...a]`，每个字面量报一次 | 先创建，再 `AddRange`（ADR-0022） |
| `NYX1173` | 字典字面量 `["a": 1]`、`["a" = 1]`，每个字面量报一次 | 先创建，再 `d[key] = value`（ADR-0022） |
| `NYX1174` | 超过三维的数组 `int[,,,]`、`new int[1, 2, 3, 4]` | 最多 `array3d<T>`（ADR-0022） |
| `NYX1180` | `x is Damage.Burn(var a, var s)` | `x is Damage.Burn` 只判断；取数据写 `match`（ADR-0024） |
| `NYX1181` | enum 上面的 `[Flags]` | `flags enum`（ADR-0024） |
| `NYX1187` | 当值用的 `if` / `try` 写 `{ }` 分支（Rust、Kotlin），或 `then`、`->` 后面写 `{ }` | `if c then a else b`、`try a catch e: E -> b`；要先执行语句用 `eval`（ADR-0025、0043） |
| `NYX1241` | 当值用的 `if` / `try` 写了 ADR-0043 之前的箭头：`if c -> a else -> b`、`try -> a catch ...`。每个箭头报一次，跳过后照新写法读 | `if c then a else b`、`try a catch e: E -> b`；`->` 只跟在 `case`、`catch` 后面（ADR-0043） |
| `NYX1193` | `match` 的默认分支写 `else`（Kotlin） | `case _ -> ...`（ADR-0026） |
| `NYX1200` | `super.init(...)`、`self.init(...)`（Swift，也是 ADR-0013 的旧写法），包括 `super.init.Name(...)` | `init super(...)`、`init self(...)`、`init super.Name(...)`（ADR-0027） |
| `NYX1204` | 事件的访问器 `event Clicked() { add(h) { ... } remove(h) { ... } }`，整个 `{ }` 跳过 | 订阅要转发的事件，在处理函数里 `emit` 自己的事件（ADR-0029） |
| `NYX1221` | C# 的运算符 `public static Cell operator +(Cell a, Cell b) => ...`，整个声明跳过；`==` 这类不能声明的报 `NYX1212`–`NYX1214` | `public operator +(a: Cell, b: Cell) -> Cell = ...`（ADR-0030），消息按原来的参数和返回类型写出 |
| `NYX1225` | 别名写成 `using Pb = ep.protocol`（C#）、`import Pb = ep.protocol`、`import ep.protocol as Pb`（Python、Kotlin）；`=` 的整行跳过，`as` 的按 `under` 读 | `import ep.protocol under Pb`，类型写成 `Pb.LogLevel`（ADR-0033） |
| `NYX1226` | 静态导入 `using static System.MathF`（C#）、`import static`（Java），整行跳过 | 成员前面写类型名：`MathF.Sqrt(x)`（ADR-0033） |
| `NYX1222` | C# 的转换 `public static explicit operator float(Fixed f)`、`implicit operator`，整个声明跳过 | `public operator as(f: Fixed) -> float = ...`，用 `x as float` 转换；`implicit` 的消息说明 Nyxel 没有隐式转换（ADR-0030） |
| `NYX1233` | `for await e in xs`（JS / TS、Swift），按 `await for` 读 | `await for e in xs`（ADR-0034） |
| `NYX1235` | 带数据的 enum 没写明放在哪（ADR-0039） | `enum E { case A(X: int) }` 写成 `struct enum E`（值类型）或 `class enum E`（堆上，可递归） |
| `NYX1236` | 不带数据的 enum 写了 `class enum`（ADR-0039） | `class enum E { case A }` 写成 `enum E` |
| `NYX1237` | 有 `self` 的函数写了 `static`（ADR-0039） | 去掉 `static` |
| `NYX1238` | 没有 `self` 的函数没写 `static`（ADR-0039） | `func F()` 写成 `static func F()`，或者加 `self` |

### 语义

语义分析（design/semantic-analysis.md）报的错误。

| 错误码 | 什么时候 | 例子 |
|---|---|---|
| `NYX2001` | 第一条线（semantic-analysis.md）还没实现的写法；消息写明是哪种 | `try`、lambda、泛型函数的调用 |
| `NYX2002` | 名字不是局部变量或参数（不带接收者的名字只能是它们，ADR-0008） | `count` 拼错 |
| `NYX2003` | 名字是所在类型的成员，但没写接收者 | `hp` 写成 `self.hp`，`Helper()` 写成 `Program.Helper()` |
| `NYX2004` | 类型名找不到 | `Lsit<int>`；没写 `import System.Collections.Generic` |
| `NYX2005` | 命名空间找不到 | `import System.Colections` |
| `NYX2006` | 导入的两个命名空间都有这个类型（ADR-0033） | 写全名，或者给一个命名空间起别名 |
| `NYX2007` | 类型、命名空间里没有这个成员 | `list.Lenght` |
| `NYX2008` | 值的类型不能用在要求的类型上（没有隐式转换） | `let n: int = "3"` |
| `NYX2009` | 用了没有返回值的函数的值 | `let x = Console.WriteLine("a")` |
| `NYX2010` | 类型名用在要值的地方 | `let t = Console` |
| `NYX2011` | 命名空间用在要值的地方 | `let s = System` |
| `NYX2012` | 函数没调用就当值用 | `let f = self.Update` 写成 `self.Update()` |
| `NYX2013` | 没有一个重载能接受这些实参 | `Math.Max(1, 2, 3)` |
| `NYX2014` | 两个重载一样好，选不出来 | 用 `as` 转换一个实参 |
| `NYX2015` | 命名实参的名字不是参数 | `self.Spawn(cout = 3)` |
| `NYX2016` | 在值上用静态成员 | `text.Join(...)` 写成 `string.Join(...)` |
| `NYX2017` | 在类型名上用实例成员 | `string.Length` 写在一个字符串值后面 |
| `NYX2018` | 像调用函数一样写类型名（创建值要写 `new`，ADR-0008） | `Slime()` 写成 `new Slime()` |
| `NYX2019` | 调用的不是函数 | `self.hp()` |
| `NYX2020` | 没有 `self` 的函数里用了 `self` | 静态函数里写 `self.hp` |
| `NYX2021` | 二元运算符不能用在这两个类型上 | `true + 1`、`"a" < "b"` |
| `NYX2022` | 一元运算符不能用在这个类型上 | `-"a"`、`not 1` |
| `NYX2023` | 要整数的地方写了小数字面量（ADR-0013） | `let b: int = self.wave * 1.5` |
| `NYX2024` | 常量超出类型的范围（ADR-0014）：字面量、常量的运算溢出（同 C#，ADR-0038）、enum case 的值放不进底层类型 | `let b: byte = 300`、`int.MaxValue + 1`、`enum E : byte { case A = 256 }` |
| `NYX2025` | 整数或 `decimal` 除以常量零（同 C#，左边不是常量也算） | `let x = 1 / 0`、`count / 0` |
| `NYX2026` | 给 `let` 重新赋值（ADR-0006）；`let` 字段只能在声明处和 `init` 里赋值 | 改成 `var` |
| `NYX2027` | 给参数赋值（ADR-0014） | 先 `var x = 参数` |
| `NYX2028` | 赋值的左边不能赋值 | `1 = x`、`self.Name() = x` |
| `NYX2029` | 属性、索引器没有能用的 setter：没有 `set`、`private set` 在外面用、只有 `get` 的自动属性在 `init` 外面赋值（ADR-0044） | `text.Length = 3` |
| `NYX2030` | 属性、索引器没有能用的 getter |  |
| `NYX2031` | 局部变量、参数和看得见的同名（ADR-0036） | 内层块里再 `let speed`；lambda 参数和外层同名 |
| `NYX2032` | 同一个命名空间里两个同名的类型 |  |
| `NYX2033` | 同一个类型里两个同名的成员（函数不能重载，ADR-0011） |  |
| `NYX2034` | 有返回值的函数不是每条路径都 `return`（ADR-0007） |  |
| `NYX2035` | 没有返回值的函数 `return` 了一个值 |  |
| `NYX2036` | 有返回值的函数写了不带值的 `return` |  |
| `NYX2037` | 循环外面写了 `break` / `continue` |  |
| `NYX2038` | 单独一行的表达式不是调用或 `new`，值没有用上 | `a + b` 单独一行 |
| `NYX2039` | `for ... in` 后面的值不能遍历 | `for c in 3` |
| `NYX2040` | `for` 的区间不是整数 | `for x in 0.5..<2` |
| `NYX2041` | 不能创建这个类型的值：静态类、抽象类、接口；类型参数没有 `new()` 约束，或者 `new T(...)` 带了实参（ADR-0053 决策 2） | `new Console()`、`T: struct` 时 `new T()` |
| `NYX2042` | `as` 不能做这种转换（ADR-0014） | `"3" as int` |
| `NYX2043` | 可能失败的向下转换写了 `as`（ADR-0014） | `other as Projectile` 写成 `if other is Projectile` |
| `NYX2044` | 成员是私有或受保护的。`protected init` 只有类型自己能 `new`，子类用 `init super(...)`（同 C# 的 CS0122） | 子类里的 `new Projectile.Spent()`，`Spent` 是 `protected init` |
| `NYX2045` | 输出可执行程序，但没有 `Main`（ADR-0036） | 加 `static func Main()` |
| `NYX2046` | 有两个以上 `Main`（ADR-0036） |  |
| `NYX2047` | `Main` 的参数或返回类型不对（ADR-0036） | `static func Main(args: array<string>) -> int` |
| `NYX2048` | `async func Main`（ADR-0036） |  |
| `NYX2049` | 没有初始值的字段或自动属性，类型却没有 `init`（ADR-0013、ADR-0044）；静态的总要初始值 | 给初始值，或者写 `init` |
| `NYX2050` | `init` 不是每条路径都给没有初始值的字段或自动属性赋了值（ADR-0044）。赋值之前就用了它见 NYX2155 到 NYX2157 | 只在 `if` 的一个分支里给 `self.a` 赋值 |
| `NYX2051` | 数组下标、创建时的长度个数和维数不一致 | `grid[1]` 写成 `grid[x, y]` |
| `NYX2052` | 不能用 `[...]` 取元素的值 | `count[0]` |
| `NYX2053` | 编译器内部错误：降级出的 C# 编译不过（ADR-0004 的兜底）。出现一次说明前端漏了一项检查 | 报告这个问题 |
| `NYX2054` | 整数字面量相除放在按浮点算的字面量表达式里（ADR-0038）：整数除法会截断。`%` 不算（ADR-0060） | `let x: float = 1 / 2` 写成 `1.0 / 2` |
| `NYX2055` | `==` / `!=` 的一边直接写 enum case（ADR-0040、ADR-0045），.NET 的枚举和 enum 里的别名也算；flags enum 不算（ADR-0059） | `state == SlimeState.Idle`、`SlimeState.Idle == state` 写成 `state is SlimeState.Idle` |
| `NYX2056` | Nyxel 声明的 enum 里两个 case 同一个值（ADR-0040），报在后一个上 | `case Old = 1` 和 `case New = 1`：后一个写成 `static let Old: E = E.New` |
| `NYX2057` | 没检查就用了 `T?` 的值（ADR-0009、ADR-0041），或者可能是 null 的类型参数的值（约束里没有排除 null 的，ADR-0031）：成员（`int?` 的 `.Value`、`.HasValue` 也算）、下标、`for ... in`、`==` / `!=` 以外的运算符 | 局部变量 `if x != null { ... }`；字段、调用结果 `let x = self.target ?? return`；或者 `?.`、`??` |
| `NYX2058` | `T?` 的值用在要 `T` 的地方（ADR-0009） | `let t: string = Console.ReadLine()` 写成 `... ?? return` 或 `... ?? ""` |
| `NYX2059` | `null` 给了不能为 null 的类型（ADR-0009） | `let t: string = null` 写成 `string?` |
| `NYX2060` | 局部变量的类型推不出来：初始值是 `null` | `let t = null` 写成 `let t: Enemy? = null` |
| `NYX2061` | `x is T` 永远不成立：两个类型没有继承或接口关系 | `"a" is int` |
| `NYX2062` | `is` 后面写了 `T?`：`is` 本来就只在不是 null 时成立 | `x is Enemy?` 写成 `x is Enemy` |
| `NYX2063` | 对不会是 null 的值类型用 `??`、`?.`、`??=`、`== null`（不可空的引用类型上是多余，以后给警告，ADR-0041） | `count ?? 0`（`count: int`） |
| `NYX2064` | 数组直接 `new`，而元素一开始的 null 或全零不是元素类型允许的值（ADR-0023、ADR-0057）：class、接口、数组，不知道是什么的 T，有非空字段、非零初始值、`init` 不只是存参数的 struct。消息说明是哪个字段、为什么 | `new array<Enemy>(16)` 写成 `array<Enemy?>`，或者用 `element` 给出每个元素 |
| `NYX2065` | `throw` 的不是异常 | `throw "oops"` 写成 `throw new InvalidOperationException("oops")` |
| `NYX2066` | 整数相除的结果没写 `as` 就当浮点或 `decimal` 用（ADR-0042）：小数部分已经丢了。相除之后再做整数的加减乘、取余、取负也算；中间隔着调用、`as`、移位的不算。只有字面量的是 `NYX2054` | `let ratio: float = kills / total` 写成 `kills as float / total`；确实要整除写 `(kills / total) as float` |
| `NYX2067` | `not` 后面跟着比较或 `is`，而它只管到紧跟着的那个值（优先级同 C# 的 `!`，ADR-0010、ADR-0042），那个值又不是 `bool` | `not hp > 0` 写成 `hp <= 0` 或 `not (hp > 0)`；`not x is T` 写成 `x is not T` |
| `NYX2068` | `&`、`^`、`\|` 和比较混写，比较先算（优先级同 C#，ADR-0010、ADR-0042），得到的 `bool` 和数字、enum 没法做位运算 | `mask & 4 != 0` 写成 `(mask & 4) != 0`；`mask & Layer.Solid != Layer.None` |
| `NYX2069` | 类型由初始值推断出来的 `var`，后来赋了 `null` 或 `T?` 的值（ADR-0041、ADR-0042） | `var current = node` 写成 `var current: Node? = node` |
| `NYX2070` | 属性的访问器有的带函数体、有的不带（ADR-0011：都带是计算属性，都不带是自动属性） | `get = self.x` 和不带体的 `set` 写在一起 |
| `NYX2071` | 属性没有 `get`（ADR-0044：只能写的操作写成函数） | `property Volume: float { set(v) { ... } }` 写成 `func SetVolume(self, v: float)` |
| `NYX2072` | 计算属性写了初始值（只有自动属性存值） | `property P: int = 1 { get = 2 }` |
| `NYX2073` | 带函数体的 `set` 没写新值的名字 | `set { ... }` 写成 `set(value) { ... }` |
| `NYX2074` | 自动属性的 `set` 写了参数（它没有函数体，用不到） | `set(v)` 写成 `set` |
| `NYX2075` | 属性写了两个 `get` 或两个 `set` |  |
| `NYX2076` | 访问器上的可见性不合规则（同 C#）：只能写 `private` / `protected`，只能写在一个访问器上，属性要有 `get` 和 `set`，要比属性本身更严 | `property P: int = 0 { get private set }`（P 本身就是私有的）写成 `public property` |
| `NYX2077` | struct 的成员或访问器写了 `protected`（struct 不能被继承） |  |
| `NYX2078` | class 的函数写了 `var self`（ADR-0008：只有 struct 的函数能写） | `func F(var self)` 写成 `func F(self)` |
| `NYX2079` | struct 直接或经别的 struct 包含自己（`S?`、`KeyValuePair<int, S>` 也算） | `struct Node { var next: Node? = null }`：把它改成 class |
| `NYX2080` | 在 struct 的副本上改（ADR-0032、ADR-0044）：属性、普通索引器、函数返回的 struct 上给字段或属性赋值、调用 `var self` 函数。检查以后收窄成 struct 的变量也算（ADR-0055）：`Health?` 检查过 null，接口、`object` 检查过 `is Cooldown`；声明的类型有的函数除外。消息说明副本是怎么来的 | `self.healths[0].Damage(5)`：先 `var h = self.healths[0]`，改完写回 |
| `NYX2081` | 改只读的 struct（ADR-0008、ADR-0032、ADR-0044）：`let` 局部变量和字段、参数、`for` 的变量、`self` 函数和 `get` 里的 `self`；也包括在这些值上调用没标 `readonly`、又不用返回值的 C# 方法。可能是 struct 的类型参数的值也算（ADR-0052 决策 5）：调用接口里 `var self` 的函数，不用返回值地调用 .NET 接口的函数 | `let h = new Health()` 后 `h.Damage(5)`：写成 `var h` |
| `NYX2082` | 要编译期常量的地方不是常量（ADR-0038）：enum case 的值、参数的默认值、`is` 后面 enum 里的 `static let`（ADR-0045）。引用了初始值不是常量表达式的 `static let` 时说明是哪一个 | `case A = Config.Seed`（`static let Seed: int = Environment.TickCount`）；`func F(n: int = Math.Max(1, 2))` |
| `NYX2083` | enum case 的值经过别的 case 又用到自己 | `case A = E.B as int` 和 `case B = E.A as int` |
| `NYX2084` | 不是 flags enum 的 Nyxel enum 用了 `&`、`\|`、`^`、`~`（ADR-0024：结果不是任何一个 case）。.NET 的枚举照 C# 都能用 | 声明成 `flags enum` |
| `NYX2085` | 没有值为 0 的 case 的 enum 的数组直接 `new`（ADR-0024：全零不是任何一个 case）。flags enum 和 .NET 的枚举可以 | `new array<CookedType>(8)` 写成用 `element` 给出每个元素 |
| `NYX2086` | 没有默认值的参数写在有默认值的后面（同 C#） | `func F(a: int = 1, b: int)` 把 `b` 挪到前面 |
| `NYX2087` | enum 的值做算术（`+ - * / %`、移位，ADR-0045：结果可能不是任何一个 case），.NET 的枚举也算 | `level + 1` 写成 `(level as int + 1) as Level` |
| `NYX2088` | 不带数据的 case 写了 `new`（它本身就是值），四种 enum 和 .NET 的枚举都算 | `new AiState.Idle()` 写成 `AiState.Idle` |
| `NYX2089` | 带数据的 case 没写 `new` 就当值用（ADR-0024）；消息列出数据项 | `AiState.Chasing` 写成 `new AiState.Chasing(Target = ...)` |
| `NYX2090` | 把 case 的数据当成员读（ADR-0024：数据用 `match` 取出）；消息给出 `match` 的写法 | `hit.Seconds` 写成 `match hit { case Burn(_, seconds) -> ... }` |
| `NYX2091` | `match` 没有覆盖所有值（ADR-0009、ADR-0048）：enum 缺了 case，`T?` 缺了 `case null`，flags enum 和别的类型没有 `case _`；消息列出缺的 | 只写了 `case Fire` |
| `NYX2092` | 这个 `case` 永远到不了（ADR-0048）：前面的分支已经覆盖了它的值（C# 同样报错），`case _` 后面还有分支，同一个值写了两次（含别名，ADR-0040、ADR-0045），区间是空的；消息说是哪一行 | `case Spark` 跟在 `case Lightning` 后面；`case 5..<5` |
| `NYX2093` | `case` 后面单独的名字不是被匹配的 enum 的 case，或者被匹配的不是 enum；消息列出 case | `case Fier` |
| `NYX2094` | 取 case 的数据时名字的个数不对（ADR-0024：每一项一个名字或 `_`）；消息给出写法 | `case Burn(x)`，`Burn` 有两项 |
| `NYX2095` | 不带数据的 case 后面写了括号 | `case Fire(x)` |
| `NYX2096` | 被匹配的 enum 自己的 case 写了类型名：`match` 里 case 只写名字（ADR-0048） | `case Element.Fire` 写成 `case Fire` |
| `NYX2097` | 当值用的 `match` 各分支没有共同的类型，也没有期望的类型（ADR-0048） | 一个分支是 `1`、另一个是 `"x"` |
| `NYX2098` | 给 `match` 取出的 case 数据赋值（ADR-0048：它是 `let`，模式里没有写 `var` 的地方）；消息建议先存进 `var` | `case Burn(amount, _) -> amount = 1` |
| `NYX2099` | lambda 用在要的不是函数类型的地方，参数又没写类型（ADR-0012）。参数都写了类型时 lambda 有自己的类型，照常报 NYX2008 | `let n: int = func(x) = 1` |
| `NYX2100` | lambda 没有可以转换成的函数类型，参数又没写类型：推不出参数的类型 | `let f = func(x) = x` |
| `NYX2101` | lambda 的参数个数和要转换成的函数类型不同 | `let f: func(int) -> int = func(a, b) = a` |
| `NYX2102` | lambda 参数写的类型和函数类型的不同（要完全一样，`?` 也算，ADR-0050；C# 不看 `?`） | `let f: func(int) -> int = func(x: string) = 1` |
| `NYX2103` | lambda 写的返回类型和函数类型的不同（`?` 也算，ADR-0050） | `let f: func(int) -> int = func(x) -> long = x` |
| `NYX2104` | 没有函数类型、也没写返回类型的 lambda，各个 `return` 的值没有共同的类型 | 一个 `return 1`、一个 `return "x"` |
| `NYX2105` | 有返回值的 lambda 不是每条路径都 `return`（函数的是 NYX2034） | `func(x) { if x > 0 { return 1 } }` 给 `func(int) -> int` |
| `NYX2106` | 函数类型没有返回值，lambda 却 `return` 了值 | `let f: func(int) = func(x) { return x }` |
| `NYX2107` | 函数类型有返回值，lambda 的 `return` 却没写值 | `let f: func(int) -> int = func(x) { return }` |
| `NYX2108` | struct 的函数里的 lambda 用了 `self`（同 C# 的 CS1673：lambda 可能在 struct 的值没了以后才执行）；消息建议先存进 `let` | `return func() = self.x` |
| `NYX2109` | 函数名当值用（ADR-0017）时，没有一个重载的参数和返回类型合得上函数类型 | `let f: func(int) -> int = Math.Max` |
| `NYX2110` | 调用 `func(...)` 类型的值时写了带名字的实参（ADR-0049：它的参数没有名字，按位置传）；C# 声明的委托不报 | `subtract(arg1 = 5, arg2 = 3)` |
| `NYX2111` | 泛型函数的类型实参从实参推不出来（同 C# 的 CS0411）；消息给出写类型实参的写法。lambda 的体用已经推出的参数类型绑定有错时，报的是那个错 | `Array.Empty()` |
| `NYX2112` | 类型实参不满足约束（`class`、`struct`、`unmanaged`、`new()`、基类和接口，同 C# 的 CS0452、CS0453、CS0310、CS0311 等），调用的泛型函数和写出的泛型类型（`Pool<int>`）都查；或者是 `T?`、可能是 null 的类型参数，而约束排除了 null（ADR-0031，C# 只警告 CS8631、CS8714）。`new()` 只接受 Nyxel 能写 `new X()` 的类型（ADR-0053 决策 2）：写了带参数 `init` 的 Nyxel struct、enum、`T?`、只有 `struct` 约束的类型参数、全零不合法的 C# struct（`KeyValuePair<int, Enemy>`，ADR-0057）都不行 | `Enum.Parse<string>("a")`、`Make<Hp>()`（`Hp` 只有 `init(v: int)`） |
| `NYX2113` | 名字后面写的类型实参个数，没有一个同名的泛型函数对得上（同 C# 的 CS0305），或者写在了不是函数的成员上 | `Array.Empty<int, int>()` |
| `NYX2114` | 看得见的同名扩展都不是给点前面这个值的类型的（ADR-0051，同 C# 的 CS1929）：接收者只原样、当基类或接口、装箱传进去，不转成别的数值类型，也不包装成 `T?`；要 `as` 才转得过去时，消息给出写法 | `let n: long = 5` 后 `n.Twice()`（`Twice(this int)`）：写 `(n as int).Twice()` |
| `NYX2115` | 类型没有这个成员，没导入的命名空间里有接得住这个值的同名扩展（ADR-0051）；消息给出该加的 `import` | 没写 `import System.Linq` 就用 `list.Where(...)` |
| `NYX2116` | 有给这个类型的同名扩展，但没有一个接受这些实参（同 NYX2013，消息里点前面的值单独说） | `list.Where(5)` |
| `NYX2117` | 修饰符不能用在这里，消息说明原因（同 C# 的 CS0106、CS0112、CS0113、CS0238、CS0418、CS0549）：`abstract` / `sealed` 只给 class；继承相关的修饰符只给函数和属性，不给 `static` 的、不给 struct 的（`override` 除外）；`sealed` 要和 `override` 一起；接口成员不写可见性和继承相关的修饰符（ADR-0052）；`extension` 块上只能写 `public`，扩展的成员没有 `protected` 和继承相关的修饰符（ADR-0054） | `abstract struct S`、`public sealed func F(self)`、接口里的 `public func F(self)`、`static extension V` |
| `NYX2118` | 冒号后面的类型不能在这里（同 C# 的 CS0509、CS0527、CS0709、CS1721、CS1722、CS0644、CS0060）：class 的基类写在最前面、只有一个，不能是 sealed、static、struct、enum、函数类型或 .NET 特有的基类；struct、接口、带数据的 enum 只能写接口；`public` 类型的基类型也要是 `public` 的 | `class C : String`、`struct S : A`、`class B : IDisposable, A` |
| `NYX2119` | 类继承自己、接口继承自己（经过别的类型也算，同 C# 的 CS0146、CS0529），报在闭合这个环的冒号后面 | `class A : B`、`class B : A` |
| `NYX2120` | 冒号后面同一个接口写了两次（同 C# 的 CS0528） | `class C : IDisposable, IDisposable` |
| `NYX2121` | 写了 `override`，基类型里却没有这个名字（有几个重载时：没有这些参数类型）的函数或属性（同 C# 的 CS0115） | 基类没有 `F` 时 `public override func F(self)` |
| `NYX2122` | 要重写的成员不能重写：不是 `virtual` / `abstract` / `override`、是 `sealed` 或 `static` 的，或者不是同一种成员（同 C# 的 CS0506、CS0239、CS0505） | 重写基类的普通函数 |
| `NYX2123` | 重写写得和被重写的不一样（ADR-0052 决策 1、2，ADR-0053 决策 4）：类型参数的个数、名字和约束，参数名、参数类型（`?` 也算）、默认值（有没有、值是多少）、返回类型（只能去掉最外层引用类型的 `?`）、属性的类型和访问器；消息给出基类那一行的写法 | 基类 `F(self, amount: int)`，重写写 `F(self, damage: int)` |
| `NYX2124` | 重写的可见性和基类不一样（ADR-0015，同 C# 的 CS0507）；消息给出应写的修饰 | 基类 `protected virtual`，重写写 `public override` |
| `NYX2125` | 和基类型看得见（`public`、`protected`）的成员同名、又不是重写（ADR-0052 决策 3）：Nyxel 不隐藏也不跨层重载；实现接口的函数除外。扩展的成员和被扩展类型的 `public` 成员同名（ADR-0054 决策 3），或者和放进同一个 C# 类的 Nyxel enum 的函数同名，也是它 | 基类有 `Destroy()` 时声明 `Destroy(self, delay: float)`；`extension List<int> { func Add(self, a: int, b: int) }` |
| `NYX2126` | 和基类型能重写的同名函数或属性同名、却没写 `override`（ADR-0052 决策 3；C# 只警告 CS0114，结果是隐藏）；消息给出 `override` 的写法 | `public func ToString(self) -> string` |
| `NYX2127` | 不是 `abstract` 的类没有重写基类型的全部 abstract 成员（同 C# 的 CS0534）；消息列出缺的，写法照抄 | 继承 `abstract func F(self)` 却没写 `override func F` |
| `NYX2128` | 没实现冒号后面的接口（和它继承的接口）的全部函数和属性（同 C# 的 CS0535）；消息列出缺的 | `class C : IDisposable` 没有 `Dispose` |
| `NYX2129` | 实现接口的成员写得和接口的不一样（ADR-0052、ADR-0053）：不是 `public`、是 `static`、类型参数、参数名和类型、默认值、返回类型、属性的类型和访问器，或者接口写的是 `self`、struct 却用 `var self` 实现 | 接口 `F(self, x: int)`，实现写 `F(self, y: int)` |
| `NYX2130` | 函数没有函数体，又不是 `abstract`、不在接口里（同 C# 的 CS0501） | class 里的 `public func F(self)` |
| `NYX2131` | `abstract` 的函数或属性写了函数体或初始值（同 C# 的 CS0500） | `public abstract func F(self) { }` |
| `NYX2132` | 不是 `abstract` 的类里有 `abstract` 成员（同 C# 的 CS0513）；消息给出 `abstract class` 的写法 | `class C` 里的 `public abstract func F(self)` |
| `NYX2133` | `virtual` / `abstract` 的成员是私有的（Nyxel 的成员默认私有，同 C# 的 CS0621）；消息给出 `public` / `protected` 的写法 | `virtual func F(self) { }` |
| `NYX2134` | 接口里写了字段、`init` 或者有初始值的属性（ADR-0052 决策 4） | `interface I { let x: int = 0 }` |
| `NYX2135` | 类的 `init` 没以 `init super(...)` 开头（或者类没写 `init`），基类型却没有能不带实参调用的 `init`（ADR-0013，同 C# 的 CS7036） | 基类只有 `init(x: int)`，子类的 `init() { }` |
| `NYX2136` | `init super(...)` / `init self(...)` 不是 `init` 的第一句（ADR-0013） | `init` 里先写了 `let y = 1` |
| `NYX2137` | `init super(...)` 的实参里用了 `self` 或 `super`（同 C# 的 CS0027：对象还没建好） | `init super(x = self.y)` |
| `NYX2138` | `super` 不能用在这里：只能写在 `.` 前面，在类或 struct 有 `self` 的函数和 `init` 里；`init super(...)` 只给 class | `let s = super`、struct 里的 `init super()` |
| `NYX2139` | `super.` 后面是 abstract 的成员（同 C# 的 CS0205） | 重写 `abstract func F` 时写 `super.F()` |
| `NYX2140` | 经别的值用基类的 `protected` 实例成员（同 C# 的 CS1540）：只能经 `self`、`super`，或者本类型（和它的子类）的值 | 在 `B : A` 里写 `a.x`，`a` 是 `A` |
| `NYX2141` | 类型名后面的类型实参个数不对（同 C# 的 CS0305、CS0308）：泛型类型没写类型实参，在它自己里面也要写全（ADR-0053 决策 3），或者给不是泛型的类型写了；消息给出写法 | `Pool<T>` 里的 `Pool.created`、`let p: List` |
| `NYX2142` | 类型参数的名字已经用了（ADR-0053 决策 3、ADR-0035，同 C# 的 CS0692、CS0694，CS0693 在 C# 只是警告）：同一个列表里重复、和外层类型的类型参数同名、和所属的类型或函数同名；函数的参数和它的类型参数同名 | `class Box<T>` 里的 `func Put<T>(self, item: T)` |
| `NYX2143` | 写了 `T?`，T 的约束却看不出它是 class 还是 struct（ADR-0031 决策 1）：没约束、只有 `notnull` 或只有接口约束；消息说明加 `class` / 基类或 `struct` | `static func Find<T>(...) -> T?` |
| `NYX2144` | 约束写得不对（同 C# 的 CS0401、CS0405、CS0406、CS0449、CS0450、CS0451、CS0454、CS0455、CS0456、CS0701、CS0702、CS0703）：`class`、`struct`、`unmanaged`、`notnull`、基类只能有一个而且写在最前，`new()` 写在最后、不和 struct 一起；同一个写两次；约束成环；不能当约束的类型（struct、sealed 的类、`object`）；约束写了 `?`；公开声明的约束用了只在本程序集可见的类型 | `<T: IDisposable and class>`、`<T: int>`、`<T: U, U: T>` |
| `NYX2145` | 程序入口 `Main` 在泛型类型里或者自己有类型参数（同 C# 的 CS0402） | `class P<T> { static func Main() { } }` |
| `NYX2146` | 扩展里写了只有类型才有的成员（ADR-0014，同 C# 的 CS9282）：字段（包括 `static let`）、`init`、事件、存值的属性（访问器都没有体） | `extension Vector3 { var cache: float = 0 }`、`public property Up: Vector3 { get }` |
| `NYX2147` | 扩展的 `var self` 函数，被扩展的类型不是 struct（ADR-0032 决策 2，同 C# 的 CS9300）：class、接口，或者没有 `struct` 约束的类型参数 | `extension Enemy { func Hit(var self) { } }` |
| `NYX2148` | 同一个命名空间里扩展同一个类型（不看类型实参）的块之间成员同名（ADR-0054 决策 2）：私有的、属性、静态的都算；消息指出另一个在哪 | 两个文件里各有 `extension Vector3 { func Helper(self) ... }`；`extension<T> List<T>` 和 `extension List<int>` 都有 `Total` |
| `NYX2149` | Nyxel 的类型和生成的 C# 类同名：放扩展的 `Vector3Extensions`（ADR-0054），或者放 enum 函数的 `ElementExtensions`（ADR-0029） | 同一个命名空间里有 `extension Vector3` 又声明了 `class Vector3Extensions` |
| `NYX2150` | `public extension` 扩展的类型（或者它的类型实参）不是 `public` 的（ADR-0054 决策 1，同 C# 的 CS0051） | `public extension Enemy`，`Enemy` 没写 `public` |
| `NYX2151` | `extension` 后面的类型里有像类型参数的名字（`T`、`TKey`），又没有这个类型：多半是漏写了 `extension<T>`（ADR-0031），消息给出写法 | `extension List<T> { ... }` 写成 `extension<T> List<T>` |
| `NYX2152` | 没有这个 init（ADR-0008、ADR-0027）：`new 类型.名字(...)`、`init self.名字(...)`、`init super.名字(...)` 的类型没有这个名字的 init，命名 init 不继承，只有基类有时消息说明（`new` 的还给出声明的写法），是个函数时提示去掉 `new`；或者类型的 init 都有名字，却写了 `new 类型(...)`、`init self(...)`、`init super(...)`，消息给出命名 init 的写法 | 只有 `Projectile` 有 `init Homing` 时的 `new Fireball.Homing(...)`；`struct Point` 只有 `init FromPolar` 时的 `new Point()` |
| `NYX2153` | 命名 init 没写 `new`，当成函数调用（ADR-0008） | `Point.FromPolar(radius = 1, angle = 0)` |
| `NYX2154` | `init self(...)` 绕了一圈回到自己（同 C# 的 CS0516、CS0768）：这些 init 谁也不构造这个值。圈上的每个 init 都在它的 `init self` 上报，消息列出这一圈 | `init() { init self.Small() }` 和 `init Small() { init self() }` |
| `NYX2155` | `init` 里读了还没赋值的字段或自动属性，在 lambda 里读也算（ADR-0056）。一个字段只在最先用到的地方报一次；`init` 从头到尾没给它赋值的只报 NYX2050 | `self.label = self.weapon.Name` 写在 `self.weapon = weapon` 前面 |
| `NYX2156` | `init` 里字段还没全部赋值，就调用了本类自己的函数、计算属性（ADR-0056）；struct 从 `object` 得到的函数也算。消息列出还差哪些字段，建议挪到赋值之后，或者写成 `static func` | `self.label = self.Describe()`，`label` 或别的字段还没赋值 |
| `NYX2157` | struct 的 `init` 里字段还没全部赋值，就把 `self` 当值用（ADR-0056）：得到的是副本，以后赋的值不在里面。调用扩展函数也算 | `all.Add(self)` 写在 `self.Name = name` 前面 |
| `NYX2158` | .NET 的函数、属性没有东西可给时给出全零的值，而那个类型的全零不合法（ADR-0057 决策 2）；交给 lambda 参数的也算。消息说明为什么不合法、怎么改 | `slots.GetValueOrDefault(7)`（`Slot` 有 `string` 字段）写成 `slots.GetValueOrDefault(7, empty)` |
| `NYX2159` | `new` 一个 C# 的 struct 得到全零，而它里面存着全零不合法的类型（ADR-0057 决策 4） | `new KeyValuePair<int, Enemy>()` 写成 `new KeyValuePair<int, Enemy>(1, enemy)` |
| `NYX2160` | 函数、属性或函数的参数名字带了 `@`，但它没有重写或实现什么（ADR-0058 决策 3）：名字是自己起的 | `func Count(self, @match: int)` 换个参数名 |
| `NYX2161` | flags enum（包括 .NET 标了 `[Flags]` 的）的 case 写在 `is` 后面（ADR-0059）：它的值不是几选一。消息给出包含和整个值相等的写法 | `mask is Layer.Ground` 写成 `mask.HasFlag(Layer.Ground)` 或 `mask == Layer.Ground` |
| `NYX2162` | `HasFlag` 的参数是常量 0（ADR-0059）：永远是 true | `mask.HasFlag(Layer.None)` 写成 `mask == Layer.None` |
| `NYX2163` | `HasFlag` 的参数是另一个 enum 的值（ADR-0059）：.NET 运行时会抛异常 | `mask.HasFlag(Element.Ice)` |
| `NYX2164` | Nyxel 的普通 enum 调 `HasFlag`，当函数值用也算（ADR-0059）：它的值是单个 case。.NET 的枚举都能调 | `element.HasFlag(Element.Ice)` 写成 `element is Element.Ice`，或者声明成 `flags enum` |

## 不在语法阶段报的

语法分析只管“写法对不对”。下面这些要知道上下文或类型，留给语义分析（M2）：修饰符能不能用在某种声明上（`async` 只能用在函数上、struct 成员不能 `protected`）、访问器有的带函数体有的不带、接口成员带了函数体、表达式能不能当语句、`match` 是否穷尽、集合字面量有没有期望的类型、数组元素类型全零是否合法（ADR-0023）、enum case 的值是不是常量、位运算是不是用在 flags enum 上、`is` 后面是类型还是 case、取 case 数据时名字的个数（ADR-0024）、`eval` 块的每条路径是否都以 `give` / `throw` 结束（ADR-0025）、`init super` / `init self` 是不是 `init` 的第一句、`with` 里的成员能不能设、`required` 成员是否都设了、命名 init 不继承（ADR-0027）、索引器的访问器带不带体、一个类型最多一个索引器、带数据的 enum 和 `struct enum` 冒号后面是不是接口、实现接口的事件参数和委托是否一致（ADR-0029）、运算符的参数至少一个是所在的类型、转换的源和目标有一个是所在的类型且不是基类或接口、`<` 返回 bool、同一个运算符按操作数类型有没有重复（ADR-0030）、写 `T?` 的约束够不够、没约束的 T 的值用成员前有没有检查、可空类型能不能代入有约束的 T、元素是 T 的数组能不能直接创建（ADR-0031）、表达式是存储还是副本（在副本和只读的值上赋值、调用 `var self` 方法）、没标 `readonly` 的 C# 方法的返回值有没有用上、`var self` 扩展的被扩展类型是不是 struct（ADR-0032）、同名类型的查找和冲突、`under` 前面是不是命名空间、别名和看得见的名字重名（ADR-0033）、`await all` / `await any` / `await using` / `await for` 写在 `async` 函数里、每一项能等待、当值用时每一项都有值且 `any` 各项类型一致、`all` 的元组被解构或有期望的类型、`await using` 的类型实现 `IAsyncDisposable`（只实现了它的写成 `using` 时提示 `await using`）、`await for` 的集合能异步遍历、`+= async func` 的类型不匹配（ADR-0034）等。命名检查（ADR-0006，含缩略词的规则）和文档注释的检查（参数名、链接、`- Throws` 的类型，ADR-0035）是警告，也在语义分析里。区间能写在哪里（`NYX1127`–`NYX1129`）、`give` / `return` / `break` / `continue` 和 `eval` 块的关系（`NYX1183`–`NYX1186`）虽然要看所在的位置，但只看语法树，在整棵树建好以后由 Parser 检查。
