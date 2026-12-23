# 文档索引

| 位置 | 内容 | 什么时候看 |
|---|---|---|
| [STATUS.md](STATUS.md) | 当前状态：在哪、下一步、待决定的问题，一屏以内，每次覆盖。语言的待定项在 language-reference 各节末尾，已知限制在各设计文档 | 每次开工第一件事 |
| [verification.md](verification.md) | 操作手册：构建和测试、命令行编译运行 .nyxel、更新快照、试用 VSCode 扩展、临时探针、写脚本时的坑 | 要构建、运行、更新快照时 |
| [roadmap.md](roadmap.md) | 里程碑，每项可勾选 | 决定下一步做什么 |
| [progress/](progress/) | 每个里程碑一个文件的开发日志，按日期追加 | 查历史、查某个坑的细节 |
| [decisions/](decisions/) | ADR，一个决策一个文件；保持最新，被推翻的决定改写原文并在文末记修订（ADR-0028） | 想改设计之前先看为什么当初这么定 |
| [design/](design/) | 设计文档，描述当前状态 | 动某个部分之前 |
| [brand.md](brand.md) | 名字的发音细节、联想与风险，商标 / 域名 / 包名检索记录，要占位的名字，品牌与社区设想 | 注册、占位、对外发布、写宣传材料时 |

## 设计文档

- [language-reference.md](design/language-reference.md) 语言参考（草稿）：已定的语法和语义，随讨论补全
- [architecture-overview.md](design/architecture-overview.md) 编译流水线、各组件职责与依赖方向
- [semantic-analysis.md](design/semantic-analysis.md) 语义分析（Binder，M2）：符号、分几遍、名字查找、期望的类型、重载决议和对照测试、流分析、绑定树、第一条线的范围、实现状态和已知限制
- [lowering.md](design/lowering.md) 降级与后端（M2）：绑定树翻译成带 `#line` 的 C#、每种写法翻译成什么、Roslyn 编译和兜底的内部错误、`nyxel build` / `run`、程序和 C# 快照的测试、已知限制
- [syntax-tree.md](design/syntax-tree.md) Lexer、Parser 和语法树：无损的树、trivia 归属、行规则怎么实现、优先级和泛型歧义、错误恢复、测试与快照
- [diagnostics.md](design/diagnostics.md) 诊断的格式和全部错误码（`NYX` 加四位数字）
- [debug-mapping.md](design/debug-mapping.md) 生成的 C# 怎么用 `#line` 把断点、堆栈、诊断映射回 .nyxel：指令形式、生成规则、实测行为
- [coding-conventions.md](design/coding-conventions.md) 编码规范、文档与提交流程

## 决策记录

| ADR | 决策 |
|---|---|
| [0001](decisions/0001-project-identity.md) | 名称 Nyxel、发音 /ˈnɪksəl/、`.nyxel` / `.nyxelproj`、Apache-2.0 |
| [0002](decisions/0002-build-and-repo-layout.md) | 工具链和脚本的最低要求都是 .NET 10（ADR-0047）；src / tests / samples / tools / docs 并列；slnx、产物进 build/、NuGet 版本集中管理 |
| [0003](decisions/0003-design-goals.md) | 设计优先级：读者能正确理解 > Agent 能一次写对 > .NET 互操作 > 性能 > 手写省键 |
| [0004](decisions/0004-compile-to-csharp-via-roslyn.md) | 编译模型：自研前端，降级成 C# 交给进程内 Roslyn 出 dll + pdb，`#line` 映射回 .nyxel |
| [0005](decisions/0005-syntax-family.md) | 语法风格：现代花括号系（关键字开头的声明、类型后置、无分号、条件无括号但必须有花括号） |
| [0006](decisions/0006-declarations.md) | 声明：`let` / `var`、字段和签名必须写类型、局部变量必须有初始值、`func ... -> R`、默认私有 + `public`、.NET 命名约定由编译器检查、关键字用完整单词或通用缩写 |
| [0007](decisions/0007-comments-literals-expressions.md) | 只有 `//` 和 `///`（Markdown）；C# 内置类型名；数值字面量随上下文定型、无后缀；`if` / `match` 是表达式、无 `?:`、函数必须 `return`；`$"..."` 插值同 C# |
| [0008](decisions/0008-type-definitions.md) | 类型：class / struct / interface 同 C#；`enum` + `case`（可带数据）；`init` 最多一个不带名字、其余命名；创建一律 `new`；成员一律 `self.` / `类型名.`；参数里有 `self` 是实例方法，struct 改自己写 `var self`，`let` 的 struct 整个不可变 |
| [0009](decisions/0009-null-safety-and-match.md) | 空值：`T` / `T?`，违反是编译错误，无标注 .NET API 当 `T?`；局部变量流分析收窄；`??` 可接 `return` / `throw` / `continue` / `break`；没有强制解包。match：`case 模式 -> 值`、默认分支 `case _`、按位置取 case 的数据、必须穷尽 |
| [0010](decisions/0010-loops-operators-patterns.md) | `for x in`、`while`，无 C 风格 for；区间 `..<` / `...`；`and` / `or` / `not`；没有 `++` / `--`；模式：常量、比较、区间、`or`、`is` 类型（局部变量自动收窄）、`when` |
| [0011](decisions/0011-properties-assignment-arguments.md) | 冒号后是类型、等号后是值；`property` 声明属性（计算 / 自动，`set(value)`、`private set`）；赋值是语句；命名实参 `name = value`（可选）；不能重载，用默认参数 |
| [0012](decisions/0012-namespaces-lambdas-generics.md) | 文件结构 `namespace` → `import` → 声明；每个文件显式 `import`，无全局 / 隐式导入；函数类型 `func(A) -> R` / `func(A)`；lambda `func(e) = 表达式` / `func(e) { }`；函数可用 `= 表达式` 体；泛型 `<T: 约束 and 约束>` |
| [0013](decisions/0013-default-init-literals-line-continuation.md) | 没写 `init` 自动有公开无参 `init`；`init super(...)` 是第一句，`init self(...)` 委托，`super.方法`；混合运算期望类型往里传但不改变整数运算；续行：括号里、下一行以 `.` / 二元运算符开头、行尾 `=` / `->` |
| [0014](decisions/0014-conversions-parameters-extensions-exceptions.md) | 显式转换 `x as T`（只做不会因类型不对而失败的转换，向下转换用 `is`）；参数不能重新赋值；`extension 类型 { }` 块（对应 C# 14）；.NET 异常：`try` / `catch e: 类型` / `when` / `finally`，`try` 可当表达式（`try a catch e: E -> b`），`catch _: T` |
| [0015](decisions/0015-ref-out-using-protected.md) | 调用处写 `out let x` / `out 目标` / `out _` / `ref 目标`；自己的函数只在 override / 实现接口时声明 `out` / `ref`；`using x = ...` 释放资源（无块形式、无 `defer`，异步的写 `await using`）；加 `protected`，不加 `internal` |
| [0016](decisions/0016-async-await-launch.md) | 协程：`async func` + `await`（能等任何 .NET 可等待对象，恢复在主线程）；调用必须写 `await` 或 `launch`；`launch obj.M()` 绑定 `obj`，销毁后自动停止（`finally` 照常执行，`catch` 接不住）；热重载停止所有协程；句柄 `Coroutine`，等待函数 `Wait.Seconds` 等 |
| [0017](decisions/0017-events-and-state-machines.md) | 事件 `event Died(slime: Slime)` + `emit`；`+=` / `-=` 订阅，绑定“执行谁的代码”，销毁或热重载时自动移除；处理函数抛异常时记日志、接着通知下一个；方法可当函数值；实现接口、重写的事件用对方的委托类型；状态机不加语法（enum + match + 协程） |
| [0018](decisions/0018-npm-scope.md) | npm scope 用 `@nyxel-lang`（`@nyxel` 被别人注册了），改了 ADR-0001 的这一项 |
| [0019](decisions/0019-syntax-details-for-parser.md) | 运算符一律放行首（括号里也一样）；修饰符顺序固定；区间优先级比算术低、比比较高；错误码 `NYX` 加四位数字 |
| [0020](decisions/0020-literals-arrays-blocks.md) | 字符字面量 `'a'`；`0.5` 不省 0；原始字符串 `"""`（没有 `@"..."`）；数组类型 `array<T>`；不能嵌套类型；没有单独的块；赋值运算符可以写在行尾 |
| [0021](decisions/0021-tuples-deconstruction-loops.md) | 元组 `(Min: int, Max: int)`（元素必须有名字）；按位置解构 `let (a, b) = ...`；`for (key, value) in dict`、`for (i, item) in list.Index()`；没有循环标签 |
| [0022](decisions/0022-ranges-slices-collection-literals.md) | `(0..<n).Reversed()`、`.StepBy(2)`；区间不是值；切片 `name[0..<3]`、`name[1...]`（没有 `^1`）；集合字面量 `[1, 2, 3]`（没有展开和字典字面量）；多维数组 `array2d<T>` |
| [0023](decisions/0023-array-elements-null-checks-coalesce-assignment.md) | 只有全零合法的元素类型能直接 `new array<T>(n)`，其余用 `element` 给出每个元素；和 `null` 比较只看引用（不调用重载的 `==`）；`??=` |
| [0024](decisions/0024-enums-flags-struct-enum-case-data.md) | 简单枚举写值（要写就都写）、`enum Tile : byte`、`flags enum`；`x is 类型.Case`；带数据枚举的值类型版本 `struct enum`（不带数据的要实现接口时也写它）、`==` 比内容；case 的数据同元组（PascalCase、按位置取出） |
| [0025](decisions/0025-eval-blocks-arrow-branches.md) | `{ }` 块本身没有值；`eval { ... give 值 }` 在自己的作用域里算一个值（块里不能 `return`）；`if` / `try` 当值用时不写块（写法见 ADR-0043），当语句用时写 `{ }`；分支是一个表达式或一条离开语句，`match` 当语句用时是一条简单语句或块；改了 ADR-0007、0009、0014 里“最后一个表达式是值” |
| [0026](decisions/0026-case-underscore-discard-private-getter-body.md) | language-reference 整体 review：`match` 默认分支写 `case _`（`else` 只属于 `if`）；`_` 是保留记号（解构、`out _`、case 数据、`case _`、`catch _`），不能当名字和值；成员上不写 `private`（只有 `private set`）；getter 可以 `get = 表达式` |
| [0027](decisions/0027-with-members-and-init-calls.md) | 创建时设置成员 `new T(...) with (X = 1)`（C# 的对象初始化器，也用来设 `init` 访问器和 `required` 成员）；Nyxel 暂不声明只能在创建时设置的成员；调用其他 init 写 `init super(...)`、`init super.名字(...)`、`init self(...)`、`init self.名字(...)`，改了 ADR-0013 的 `super.init(...)` |
| [0028](decisions/0028-keep-adrs-current.md) | ADR 保持最新：被推翻的决定直接改写原文（例子也改），原来的做法挪进备选方案，文末“修订记录”记日期和讨论在哪；历史看 git；已有的都改成了最新 |
| [0029](decisions/0029-indexers-enum-members-event-accessors.md) | 索引器 `property self[x: int]: T { get ... }`；enum 的 case 后面写方法和计算属性；带数据的 enum 和 `struct enum` 实现接口，不带数据的要实现接口就写 `struct enum`；不加 `field` 关键字和事件访问器 |
| [0030](decisions/0030-operators-equality-conversions.md) | `public operator +(a: T, b: T) -> T` 定义运算符（静态、按操作数类型可写几个）；比较只写 `<`，另外三个和 `IComparable<T>` 生成；struct 和 enum 的 `==` 比内容、class 比引用，`==` 不能定义；C# 的隐式转换照用，Nyxel 只能定义显式转换 `operator as` |
| [0031](decisions/0031-generics-nullability-variance-extensions.md) | 写 `T?` 时约束要看得出 T 是 class 还是 struct，加 `notnull` 约束；元素是 T 的数组写 `element`，`array<T?>` 可以直接创建；暂不声明协变 / 逆变，用 .NET 的同 C#；泛型扩展 `extension<T> List<T>` |
| [0032](decisions/0032-struct-copies-var-self-extensions-unmarked-methods.md) | 副本同 C#：数组元素、`Span` 元素、`ref` 返回值能直接改，属性、`List` 的 `[]`、函数返回值是副本；扩展里能写 `var self`；C# 没标 `readonly` 的方法在只读的值或副本上调用、又不用返回值时报错 |
| [0033](decisions/0033-namespace-aliases-name-clashes-no-static-imports.md) | 同名类型同 C#（两个导入都有、用到时报错；自己命名空间里的优先）；只能给命名空间起别名，写 `import ep.protocol under Pb`；没有静态导入 |
| [0034](decisions/0034-await-all-any-coroutine-await-using-event-errors.md) | 同时等多个：`await all { case ... }` / `await any { case ... }`（`case let x = 调用 -> 分支`，名字只在分支里，当值用同 `match`，`all` 的值按位置解构）；句柄 `Coroutine`，`Wait.Seconds` 按游戏时间、加 `Wait.Frames`；`await using`、`await for`；事件处理函数的异常记日志、接着通知（修订 ADR-0017） |
| [0035](decisions/0035-doc-comments-acronyms-interpolation-lines.md) | 文档注释写 `- Parameter 名字:`、`- Returns:`、`- Throws 类型:`，链接写 `` [`类型.成员`] ``；缩略词同 .NET（`UI`、`HP`、`Xml`、`Id`）；插值的 `{ }` 在开始的那一行闭合 |
| [0036](decisions/0036-entry-point-main-no-shadowing.md) | 程序入口是任意类型里没有 `self` 的 `Main`（只在输出可执行程序时找，`async` 的暂不支持）；一个函数里一个名字只指一个变量，内层块和 lambda 都不能和外层的局部变量、参数同名 |
| [0037](decisions/0037-literal-arguments-follow-typed-arguments.md) | 调用里的数值字面量跟着有类型的实参选重载（`Math.Max(speed, 0.5)` 选 `float` 的那个）；选不出唯一一个时按 C# |
| [0038](decisions/0038-literal-integer-division-static-let-const.md) | 整数字面量相除永远是整数除法，放在按浮点算的位置是编译错误（`let x: float = 1 / 2` 写 `1.0 / 2`）；初始值是常量表达式的 `static let` 自动成为编译期常量（C# `const`），能当默认参数值和 `case` 标签 |
| [0039](decisions/0039-static-func-enum-storage-explicit.md) | 没有 `self` 的函数必须写 `static func`（有 `self` 又写 `static` 是错误）；带数据的 enum 必须写明 `struct enum`（值类型）或 `class enum`（堆上、可递归），光写 `enum` 是错误 |
| [0040](decisions/0040-init-public-enum-case-is-no-alias.md) | `init` 默认公开，要藏起来写 `private init`；判断 enum case 一律 `is`，`x == 类型.Case` 是错误；两个 case 不能同一个值；`case` 三用、当值用的 `if` 最后一个分支延伸、没标注的程序集当 `T?`、收窄改名四项不改 |
| [0041](decisions/0041-null-details-assignment-equality-members.md) | 空值的五处细节：赋了不可能是 null 的值之后当作非空；`int?` 只有 `==` / `!=` 像 C# 那样提升；`T?` 没有成员（`.Value` 也不行）；对不会是 null 的引用类型做 null 检查是警告；没标注的程序集只管最外层 |
| [0042](decisions/0042-integer-division-captured-var-local-initial-value-precedence-hints.md) | 整体 review 第四批：整数相除的结果不能隐式变成浮点（写 `a as float / b` 或 `(a / b) as float`）；被 lambda 捕获的 `var` 局部变量不收窄；局部变量必须在声明处给初始值；`not` 和位运算的优先级不动、加专门的诊断；`init` 上写 `public` 是错误；推断出类型的 `var` 赋 null 时诊断指到声明；`typeof` / `nameof` 记入待定 |
| [0043](decisions/0043-if-then-else-try-value-form.md) | 当值用的 `if` 写 `if c then a else b`（`then` 是保留字，`then` / `else` 可以放下一行行首、不能放行尾）；当值用的 `try` 写 `try a catch e: T -> b`；`->` 在分支里只跟在 `case`、`catch` 后面；原来的 `if c -> a else -> b` 是错误；不加不带值的 `match`；语句形式的 `if` 不写 `then` |
| [0044](decisions/0044-auto-property-values-no-setter-only-struct-setters.md) | 实现属性和 struct 时补的三条：自动属性的值同字段（只有 `get` 的同 `let` 字段，能在 `init` 里赋值；初始值可以不写，规则同字段）；属性必须有 `get`；struct 上给属性赋值算“改”（setter 同 `var self` 方法，`let` 的 struct 和副本上不行）；改了 ADR-0008、0011、0032 |
| [0045](decisions/0045-enum-case-either-side-ordering-static-let.md) | 实现不带数据的 enum 时补的三条：case 名写在 `==` 哪一边都报错（NYX2055），别名也算；同一个 enum 的两个值能比大小、不能做算术（要算先 `as int`）；enum 里能写 `static let`（case 的别名能写在 `is` 后面，和 enum 有关的常量）；改了 ADR-0029、0040 |
| [0046](decisions/0046-data-enum-csharp-shape.md) | 带数据的 enum 在 C# 那边：`class enum` 是 C# 15 closed 的 record 层次，`struct enum` 是自己写的 union struct（每个 case 一个嵌套的 record struct，`TryGetValue` 不装箱），C# 的 `switch` 能查出漏掉的 case；case 的数据是 case 类型上的属性；`ToString` 同创建时的写法（`Burn(Amount = 12, Seconds = 3)`）；不带数据的 case 不写 `new`，数据项不能写默认值；改了 ADR-0024、0029 |
| [0047](decisions/0047-dotnet-versions-tools-scripts-csharp.md) | .NET 版本分两处定：工具链 .NET 10（下次在 .NET 12 评估），编出的脚本最低要求 .NET 10（以后由项目选）；生成的 C# 用 C# 15，缺的特性类型自己声明，Roslyn 正式支持前用 Preview；改了 ADR-0002 |
| [0048](decisions/0048-match-details.md) | `match` 的细节：到不了的分支是错误（同 C#）；`bool` 列出 `true`、`false` 就够；enum 的 case 只写名字；取出的数据是 `let`；当值用时的类型（期望的类型，否则共同类型，数字跟着它）；`case not null` 收窄，匹配过 null 的分支之后也收窄；改了 ADR-0009 |
| [0049](decisions/0049-function-values-positional-arguments.md) | 调用 `func(...)` 类型的值只按位置传实参：它的参数没有名字（.NET 起的 `arg1`、`arg2` 和 lambda 的参数名都不算）；C# 声明的委托照旧能带名字 |
| [0050](decisions/0050-lambda-written-types-exact.md) | lambda 写出的参数类型、返回类型和函数类型完全一样，`?` 也算（`func(s: string)` 不能当 `func(string?)` 用）；不写就取函数类型的 |
| [0051](decisions/0051-extension-calls-receivers-literal-conversions.md) | 调用扩展：`T?` 的值能调第一个参数接受 null 的扩展；类型自己的函数都不适用才找扩展、按命名空间分层找，同 C#；接收者不做数值转换，点前面的字面量用默认类型；字面量第 1 步里有类型的实参可以经过引用转换和装箱（修订 ADR-0037） |
| [0052](decisions/0052-override-signatures-same-names-interface-members.md) | 重写和接口：重写照抄基类的参数名和默认值；返回类型可以去掉最外层的 `?`，其余完全一样；子类不能和基类看得见的成员同名，`override` 除外；接口先不支持默认实现、静态成员、显式实现；接口函数写 `var self` 表示 struct 的实现可以改自己 |
| [0053](decisions/0053-generics-equality-new-names-overrides.md) | 泛型：对 T 的值用 `==` 是 .NET 的 `Equals`（`EqualityComparer<T>.Default`），什么约束都能用；填给 `new()` 的类型要在 Nyxel 里能写 `new X()`，写了带参数 `init` 的 Nyxel struct 不行；静态成员写全 `Pool<T>.created`；类型参数不能和外层的同名；重写和实现泛型函数照抄类型参数的名字和约束 |
| [0054](decisions/0054-extension-visibility-names-types.md) | 扩展块：块默认只在本程序集可见，给别的程序集用写 `public extension`；同一个命名空间里扩展同一个类型（不看类型实参）的块之间名字不能重复；不能和被扩展类型看得见的成员同名；什么类型都能扩展（`T?`、数组、函数类型、类型参数、自己的类型） |
| [0055](decisions/0055-narrowed-structs-in-boxes.md) | 接口、`object` 的变量用 `is` 收窄成 struct 以后：声明的类型有的成员照旧在原来的对象上用，转回接口还是原来的对象，只有需要这个 struct 的值时才复制；改 struct 自己的字段是错误 |
| [0056](decisions/0056-self-before-fields-are-set.md) | `init` 里字段全部赋值之前：读还没赋值的字段、调用本类自己的函数是错误；用基类的成员可以；class 可以把 `self` 交给别人或在 lambda 里用，struct 不行（交出去的是副本） |
| [0057](decisions/0057-all-zero-values.md) | 全零的值：struct 的全零合不合法由编译器看字段和 `init` 推断，合法的能直接建数组；`FirstOrDefault()` 这类 .NET 函数会给出不合法的全零值时是错误；`TryGetValue` 返回 `false` 时不能读 `out` 的值；`KeyValuePair` 这类按里面装的类型算 |
| [0058](decisions/0058-keywords-as-names.md) | 关键字当名字：`event`、`property`、`extension` 只在声明开头、`array` 只在写类型时是关键字；别人起的名字是别的关键字时写 `@match`，自己起的名字不能是关键字；特性用方括号写在声明前面（细节留到 M3） |
| [0059](decisions/0059-flags-enum-equality-and-hasflag.md) | flags enum 的值不是几选一：整个值用 `==` 比较，包含用 `HasFlag`，`is` 是错误；`HasFlag` 的参数是 0 或者别的 enum、Nyxel 的普通 enum 调 `HasFlag` 也是错误；.NET 的枚举看有没有标 `[Flags]` |
| [0060](decisions/0060-static-let-names-literal-remainder.md) | `static let` 不管公开不公开都用 PascalCase，非公开的 `static var` 和实例字段照旧 camelCase；整数字面量的 `%` 能用在浮点位置（`let x: float = 7 % 2`），只有 `/` 报错 |

新建决策：`./tools/new-adr.ps1 <slug>`。
