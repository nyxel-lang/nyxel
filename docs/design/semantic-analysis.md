# 语义分析（Binder）

编译流水线的第二段（architecture-overview.md）：语法树加引用的程序集 → Binder → 符号和绑定树（含语义诊断）→ 降级（lowering.md）。本文是工程设计，实现时按实际情况更新；语言规则以 language-reference 和 ADR 为准。代码将放在 `src/Nyxel.Compiler/Symbols/` 和 `src/Nyxel.Compiler/Binding/`。

语法分析只知道代码的形状：`self.NearestTo(point = other.Position)` 是在 `self` 上调用一个叫 `NearestTo` 的成员，带一个叫 `point` 的实参。语义分析回答它是什么意思、对不对：`NearestTo` 是哪个方法，有没有叫 `point` 的参数，`other.Position` 是什么类型、能不能传过去，返回值是什么类型。为什么不把这些交给 Roslyn，见 ADR-0004：有些 Nyxel 的规则 C# 没有（`let` 不能重新赋值，翻译成 C# 后 Roslyn 不会报），有些写法翻译之前就要知道类型（`let x: float = 1.5 * 2` 两边都是 `float`，要写成 `1.5f * 2f`），报错也要用 Nyxel 的术语、指向 .nyxel。

## 用法

```csharp
var compilation = NyxelCompilation.Create(
    assemblyName: "Game.Scripts",
    syntaxTrees: [SyntaxTree.Parse(text, "Slime.nyxel"), ...],
    references: [MetadataReference.CreateFromFile(".../System.Runtime.dll"), ...]);

compilation.GetDiagnostics()     // 语法和语义诊断，按文件、位置排序
compilation.GetBoundBody(method) // 函数体的绑定树，给降级和测试用
```

- 引用用 Roslyn 的 `MetadataReference`：程序集的元数据本来就经 Roslyn 读（见“符号”）。
- 叫 `NyxelCompilation`，不叫 `Compilation`：同一个文件里常要同时用到 Roslyn 的 `Microsoft.CodeAnalysis.Compilation`。
- M2 的 CLI 编译时引用运行中的 .NET 自己的程序集（`TRUSTED_PLATFORM_ASSEMBLIES`，同 RoslynLineMappingTests）；`.nyxelproj` 的引用由 MSBuild 解析后传进来（M3 的 Nyxel.Sdk）。
- 以后的语言服务器（M5）要的“这个节点指向哪个符号、是什么类型”，由 `GetSemanticModel(tree)` 提供，接口到 M5 再定。

## 符号

符号（symbol）是一个有名字的东西的完整描述：`Spawner.NearestTo` 是实例方法，参数 `point: Vector3`，返回 `Slime?`，public，声明在 Spawner.nyxel 第 64 行。名字解析就是把代码里的每个名字对应到一个符号。

```
Symbol（Name、Kind、ContainingSymbol、Accessibility、Locations）
├─ NamespaceSymbol
├─ TypeSymbol
│   ├─ NamedTypeSymbol      class、struct、interface、enum、委托；List<int> 这样的构造类型也是它
│   ├─ ArrayTypeSymbol      array<T>、array2d<T>、array3d<T>
│   ├─ NullableTypeSymbol   T?
│   ├─ TypeParameterSymbol
│   ├─ TupleTypeSymbol、FunctionTypeSymbol（func(A) -> R）
│   └─ ErrorTypeSymbol      出过错的地方，见“诊断”
├─ MethodSymbol             func、init、运算符、访问器、lambda
├─ FieldSymbol、PropertySymbol、EventSymbol   不带数据的 enum case 是 enum 的常量字段，同 C#
└─ ParameterSymbol、LocalSymbol
```

- **一套接口，两种来源**：
  - 源码符号：从 Nyxel 的声明建出来（`SourceNamedTypeSymbol` 等）。
  - 元数据符号：包装 Roslyn 从引用的程序集读出的符号（`MetadataNamedTypeSymbol` 包一个 `INamedTypeSymbol`）。成员第一次被问到时才建，每个 Roslyn 符号只包一次。
  - Binder 不关心符号从哪来：`class Slime : Behaviour` 的基类是元数据符号，在 Slime 上查成员时一样沿着继承关系往上找。
- 读元数据用一个只有引用、没有源码的 `CSharpCompilation`（`GlobalNamespace`、`GetTypeByMetadataName`）。后端编译降级出来的 C# 时往同一个对象里加语法树，元数据不用读两遍。
- 内置类型名就是对应的元数据符号：`int` 和 `System.Int32` 是同一个符号。
- 同一个类型只有一个符号对象，比较类型就是比较引用。构造类型（`List<int>`）按类型实参缓存。
- `T?`：值类型的 `T?` 就是 `System.Nullable<T>`；引用类型的 `T?` 是加了“可能是 null”标记的同一个类型。两种都表示成 `NullableTypeSymbol`，Binder 按一种规则处理（ADR-0009）。读元数据时，带可空标注的引用类型、`Nullable<T>` 都转成它；没有标注的程序集，返回值和字段当作 `T?`（ADR-0009）。
- Nyxel 有、C# 没有的概念直接放在源码符号上：字段是 `let` 还是 `var`，函数有没有 `self`、是不是 `var self`，带数据的 enum 的 case，命名 `init`。翻译成什么样的 C# 是降级的事。

## 分几遍

```
1. 声明     所有文件：命名空间和类型的符号（名字、种类、类型参数、修饰符）
2. 导入     每个文件：import、under 别名、同名类型
3. 类型头   基类、接口、类型参数的约束、enum 的底层类型
4. 成员签名 字段、属性、函数、init、事件、enum case 的类型；重写、实现接口、命名检查
5. 函数体   每个函数体、字段初始值、访问器：绑定树，流分析
```

- 第 1 遍先扫完所有文件，后面才能引用别的文件、同一个文件后面才声明的类型。
- 第 3 遍查继承的环（`class A : B`、`class B : A`）。
- 第 4 遍能一次做完，是因为成员的类型都写在签名上：字段、参数、返回类型必须写（ADR-0006），没有哪个成员的类型要从函数体推出来。所以第 5 遍的函数体互相独立，按什么顺序绑定都行，以后也可以并行。
- 每一遍只依赖前面几遍的结果。语言服务器（M5）要按需绑定（只算光标所在的函数），到时把第 3、4 遍改成第一次问到时才算、带环检测；符号建好后不再改，为这一步留了余地。

## 名字查找

规则以 language-reference 为准（ADR-0008、ADR-0012、ADR-0033），这里是实现方式。

- 查名字时从里往外：块（局部变量）→ 函数（参数）→ 文件（导入、别名）→ 命名空间 → 全局。
  - 函数里的作用域是 `MethodBinder` 的一个作用域栈，每个块压一层；同名检查（ADR-0036）就是声明时把整个栈查一遍。
  - 文件那一层是 `ImportScope`：所在命名空间和外层的类型，然后是导入的命名空间、`under` 别名，再是命名空间名；两个导入都有同一个类型时报 NYX2006。
  - 泛型类型和函数里，类型参数在最里面一层（`ImportScope.WithTypeParameters` / `ForMember`）：先找函数的，再找类型的，然后才是命名空间里的类型。`MethodBinder` 和第 4 遍声明成员时都用带类型参数的那个作用域。
- 不带接收者的名字只找局部变量和参数（ADR-0008），成员一律经 `self.` 或类型名。所以类型的 Binder 只提供类型参数和嵌套类型，不提供字段和方法。
- `x.Name` 看 `x` 是什么：命名空间里找类型和子命名空间；类型上找静态成员、enum case、嵌套类型；值上找实例成员，`super.Name` 在基类型上找（见“继承和接口”）。找不到（调用时是找不到能调用的，或者自己的函数一个都不适用）再按层找扩展，类型上找 C# 14 extension 块的静态成员（ADR-0051，见“实现状态”）。
- 同一个名字既可能是类型也可能是值时（`Slime.Killed` 里的 `Slime`），先按值找，找不到再按类型找，同 C#。

## 类型和转换

- **期望的类型往里传**：`BindExpression(语法, 期望的类型)`。这一点贯穿整个 Binder，很多写法的含义要靠它：
  - 数字字面量的类型（ADR-0007、ADR-0013）；
  - lambda 的参数类型（`func(e) = e.HP > 0` 的 `e`）；
  - 集合字面量 `[]`、`null`、按位置写的元组值（ADR-0021）；
  - 当值用的 `if`、`match`、`await any`（各分支的类型）。
- 期望的类型来自赋值目标、声明的类型、参数类型、返回类型、比较运算的另一边，经过算术运算符往里传（ADR-0013）。
- **隐式转换**同 C#：数值的隐式转换（`int` 到 `float`，ADR-0010）、子类到父类和接口、装箱、`null` 到可空类型、C# 类型定义的隐式转换（ADR-0030）。Nyxel 自己不能定义隐式转换。每次转换在绑定树里都是显式的 `BoundConversion` 节点，降级看得到。
- **`as` 转换**按 ADR-0014、ADR-0030 的规则，可能失败的向下转换报错。

## 调用 .NET 的成员：重载决议和类型推断

最难的一块。Nyxel 自己声明的函数不能重载（ADR-0011），要选重载的只有：.NET 的方法、构造函数、索引器，运算符（Nyxel 和 .NET 的），转换。

**做法：Binder 自己实现 C# 的这部分规则，并和 Roslyn 做对照测试**，同字面量的 CSharpLiteralTests：

- 规则按 C# 语言规范的“成员查找”“重载决议”“类型推断”几节实现，不凭记忆。
- 对照测试：同一个调用写成 C# 和 Nyxel，C# 那边用 Roslyn 的 `SemanticModel` 看它选中了哪个方法，Nyxel 那边看 Binder 选的，比较两边方法的 `GetDocumentationCommentId()` 和推出的类型实参。
- 分步做：
  - 第一步（M2 的第一条线）：按名字和实参个数找候选，命名实参、可选参数、隐式转换（上面那些），按“更好的转换”选出一个。没有泛型推断。
  - lambda 和函数名当实参（2026-11-14，见“实现状态”）：lambda 按每个候选的函数类型试绑定，C# 的“更好”规则比较。
  - 泛型推断（2026-11-14，见“实现状态”）：C# 规范“类型推断”一节的两阶段，lambda 的参数类型由先推出的类型实参给出、返回类型参与推断；约束不满足的重载不参与；`World.Spawn<Slime>()` 这样写出类型实参。
  - 扩展（2026-11-15，见“实现状态”）：接收者是第一个实参，只经过同一类型、引用转换、装箱；类型自己的函数都不适用时才找，一层命名空间一层地找。
  - 之后：`params`、C# 定义的隐式转换（含 C# 14 数组到 `Span<T>` 的转换）。
- 字面量实参跟着有类型的实参（ADR-0037），`Resolve` 分三步，每一步是一组“适用”的规则（`ArgumentRule`）加同一套“更好”的比较：
  1. `LiteralsFollow`：有类型的实参不经过数值转换，原样传进去，或者经过引用转换、装箱（`Conversions.KeepsValue`，ADR-0051），字面量放得进任何装得下它的数值类型（或者按默认类型装箱）。比较时字面量变成哪种数值类型都一样好、数值类型比装箱好，其余同 C#。选出唯一一个就用它（`Math.Max(speed, 0.5)` 是 `float` 的那个）。
  2. `CSharp`：字面量按默认类型，完全是 C# 的规则（整数字面量能转成放得下它的整数类型，小数字面量是 `double`）。`Math.Max(1, 2.5)` 是 `double` 的那个，和 C# 一样。
  3. `DecimalLiterals`：第 2 步一个都不适用时，小数字面量也能转成 `float` / `decimal`（`MathF.Max(count, 0.5)`）。
  - 选定以后，字面量按参数的类型重新绑定。
  - 泛型函数在第 1 步里，类型实参由有类型的实参（和 lambda 的返回值）推出，字面量跟着它；一个类型参数别的实参都给不出下界时，才用字面量的默认类型（`Pick(1)` 是 `Pick<int>`），见“实现状态”。第 2、3 步的推断同 C#。
  - 第 1 步选出的、和 C# 不同的调用，对照测试和补上后缀的 C# 比（`0.5f`、`(byte)1`）。
  - 二义性的诊断列出两个谁也不比谁好的重载（同 Roslyn），不是前两个适用的。
- 还没实现的情况报“这种写法还不支持”（NYX2001，消息写明是哪种写法），不猜。随着实现补全，它出现的地方逐个消失。
- 选错了的兜底：降级出的 C# 交给 Roslyn 时，Roslyn 会按自己的规则再选一遍。两边不一致导致的错误按内部错误报出（ADR-0004），说明对照测试漏了一种情况，要补上。

为什么不直接问 Roslyn，见“备选方案”。

## 流分析

有些规则要沿着执行路径推导。

- **收窄，在绑定时做**：`if other is not Projectile { return }` 之后 `other` 的类型是 `Projectile`，后面绑定 `other.Power` 时马上就要用到。
  - Binder 绑定语句时带着一个“流状态”：哪些局部变量和参数在这一点被收窄成了什么类型。
  - 只有局部变量和参数会收窄（language-reference“空值”“类型检查”两节）。`let` 和参数不能重新赋值，收窄后一直有效；`var` 局部变量被赋值后取消收窄。
  - 被 lambda 捕获的 `var` 局部变量不收窄（ADR-0042）：lambda 可能在检查和使用之间把它改掉。绑定函数体之前先在语法树上扫一遍，记下被 lambda 读或写的 `var`（按名字找就行，一个函数里一个名字只指一个变量，ADR-0036），收窄和赋值后收窄都跳过它们；报 NYX2057 / NYX2058 时说明它被 lambda 捕获了，建议先存进 `let`。
  - 收窄来自 `is`、`!= null`、`?? return` / `?? throw`、提前 `return` 的 `if`。分支汇合时只保留两边都成立的收窄；循环体里赋过值的变量，在循环开头就不算收窄。
- **在绑定树上另走一遍**：
  - 确定赋值：没有初始值的字段在每个 `init` 里都赋过值（ADR-0008、ADR-0027），赋完之前马上执行的代码不用还没有值的字段（ADR-0056）；见“init 里字段的赋值”。局部变量不需要：它们必须在声明处给初始值（ADR-0042，Parser 报 NYX1239）。
  - 可达性：有返回值的函数每条路径都 `return`（ADR-0007），`eval` 块每条路径都 `give` 或 `throw`（ADR-0025）。

## 前几轮留下的检查放在哪一遍

各 ADR 的“后果”里留给 M2 的检查，按要用到的信息分到各遍。完整的清单见各 ADR 的“后果”，还没做到的见本文“已知限制”。

| 哪一遍 | 例子 |
|---|---|
| 2 导入 | 同名类型、`under` 前面是命名空间、别名重名（ADR-0033） |
| 3 类型头 | 带数据的 enum 和 `struct enum` 冒号后面只能是接口（ADR-0029），约束够不够写 `T?`（ADR-0031） |
| 4 成员签名 | 访问器带不带体（ADR-0026、ADR-0029），运算符的参数类型（ADR-0030），实现接口的事件和委托一致（ADR-0029），修饰符能不能用在这种声明上，命名和缩略词（ADR-0006、ADR-0035），文档注释的参数名和链接（ADR-0035） |
| 5 函数体 | 类型检查，`match` 是否穷尽，在副本上调用 `var self` 方法（ADR-0032），`with` 和 `required`（ADR-0027），`await` 只在 `async` 函数里（ADR-0016、ADR-0034），区间和集合字面量的期望类型（ADR-0022） |
| 5 之后的流分析 | `let` 字段的确定赋值，`eval` 的 `give`（ADR-0025） |

## 绑定树

绑定树（bound tree）和语法树的形状差不多，但每个节点都知道自己的符号和类型，隐含的东西都写明了。降级只看绑定树，不再回头查名字。

```
语法树：  调用( 成员访问(self, "NearestTo"), 实参[ point = 成员访问(other, "Position") ] )
绑定树：  调用 Spawner.NearestTo(point: Vector3) -> Slime?
            接收者: self（Spawner）
            实参:   属性 Collider.Position（Vector3）
```

- 节点不可变，每个节点记着对应的语法节点（报错、`#line` 映射用）；表达式节点都有 `Type`。
- 显式写出的东西：
  - 转换（`BoundConversion`），包括字面量按期望类型定下来的类型（`1.5 * 2` 赋给 `float` 时两边都是 `float` 字面量）；
  - 收窄（读 `other` 时节点上带着收窄后的类型，降级据此插入转换）；
  - 选中的重载和推出的类型实参。
- 绑定树不挂在语法树上：语法树是不可变的，语言服务器在编辑之间会复用它。
- 测试和调试用 `BoundTreePrinter` 打印成缩进文本，同 `SyntaxTreePrinter`。

## 诊断

- 语义诊断用 `NYX2xxx`，从 NYX2001 开始，规则同 diagnostics.md：一句话说清问题，能给出正确写法的直接写出来，位置指向问题开始的地方。
- 一处错只报一次：
  - 出过错的表达式的类型是 `ErrorTypeSymbol`，和任何类型都兼容，用到它的地方不再报错。
  - 名字找不到时报一次，这个名字后面的成员访问、调用都不再报。
- 消息里的类型用 Nyxel 的写法：`int` 不写 `Int32`，`array<int>`、`T?`、`func(int) -> bool`。由一个专门的格式化器统一生成。
- 第一批警告（命名检查、文档注释）在这里出现，`Diagnostic` 已经有 `Warning` 级别。
- 诊断会跨文件，`DiagnosticBag` 改成按 `Location` 收集；最后按文件路径、位置排序。

## 测试

- **BinderTests**：小段代码绑定后，检查表达式的类型、名字指向的符号，或者对比 `BoundTreePrinter` 的输出。
- **SemanticErrorTests**：同 ParserErrorTests，一段代码对应期望的错误码和位置（`"NYX2003 4:9"`），消息另有测试。
- **对照测试**（OverloadResolutionTests）：见“调用 .NET 的成员”。
- **端到端**（有了降级和后端之后）：tests/Nyxel.Compiler.Tests/Programs/ 里每个 `.nyxel` 程序配一个期望输出，编译、在进程内运行、比较输出；降级出的 C# 做快照（`--emit-cs`）。
- **样例**：samples/ 用的 `Engine` 是假想的引擎 API。要让样例完整地绑定，给它写一个只有签名的 C# 桩程序集，放在测试里引用。等第一条线做完、开始逐步加宽时再写。

## 第一条线（M2）

roadmap 上 M2 的验收是 hello world 和几个算法小程序能跑、断点能停在 .nyxel 上。所以先做最窄的一条线，从 Binder 到降级、后端、`nyxel run`，全部打通，再逐步加宽。

- **包括**：
  - `namespace`、`import`；
  - `class`（不继承）、`static func` 和带 `self` 的函数、`let` / `var` 字段和初始值、不带名字的 `init`；
  - 局部变量 `let` / `var` 和类型推断；
  - `int`、`long`、`float`、`double`、`bool`、`char`、`string` 的字面量，按期望的类型定型；
  - 算术、比较、`and` / `or` / `not`、赋值和复合赋值；
  - `if` / `else`、`while`、`for i in 0..<n`、遍历数组和 `List<T>`、`break`、`continue`、`return`；
  - 调用自己的函数，调用 .NET 的静态方法、实例方法、构造函数（`Console.WriteLine`、`Math.Max`、`new List<int>()`、`list.Add(x)`），用上面第一步的重载决议；
  - 插值字符串；`array<T>` 的创建和下标。
- **之后逐步加**：属性、struct、enum（带数据的、flags）、`match`、空值和收窄、lambda 和泛型推断、扩展、继承和接口、`try` / `catch`、`using`、`eval`、`with`、运算符、索引器、事件、协程。每加一块，补上对应 ADR 留下的检查。
- **验收的程序**：hello world、FizzBuzz、递归的斐波那契、用 `array<bool>` 的素数筛、对 `List<int>` 排序，放在 tests/…/Programs/。断点在 VSCode 里手动验证（debug-mapping.md“还没验证”）。

## 实现状态

第一条线已经打通（2026-10-31）：tests/…/Programs/ 的五个程序编译、运行、输出正确，异常堆栈指向 .nyxel 的行。代码：

- `Symbols/`：`Symbol` 和各种类型、成员；`SymbolTable` 包装 Roslyn 读出的元数据，管数组类型；源码符号在 `SourceSymbols.cs`；`SymbolDisplay` 用 Nyxel 的写法显示名字。
- `Binding/`：`Declarer`（第 1 到 4 遍）、`ImportScope`、`MethodBinder`（第 5 遍，按语句、表达式、调用分文件）、`Conversions`、`FlowAnalysis`、`InitAnalysis`、绑定树的节点和打印。
- `NyxelCompilation`：`Create`、`GetDiagnostics`、`EmitCSharp`、`Emit`。
- 语义诊断 NYX2001 到 NYX2157（diagnostics.md“语义”）。
- 测试：`BinderTests`、`SemanticErrorTests`、`NullSafetyTests`、`PropertyAndStructTests`、`EnumAndConstantTests`、`DataEnumTests`、`MatchTests`、`LambdaTests`、`GenericTests`、`OverloadResolutionTests`（30 个调用和 Roslyn 对照，`LambdaTests` 另有 16 个带 lambda 的，`GenericTests` 另有 48 个调用泛型函数的，`ExtensionTests` 另有 30 个调用扩展的，比较选中的函数和类型实参）、`InheritanceTests`、`GenericDeclarationTests`、`ExtensionDeclarationTests`、`ProgramTests`。

### 空值和收窄（2026-11-06）

- **`T?`** 是 `NullableTypeSymbol`，每个底层类型一个（`SymbolTable.GetNullableType`）；`null` 字面量的类型是 `NullTypeSymbol`，只能转成 `T?`。`T?` 没有成员、基类、接口：用之前必须检查。
- **读元数据**：`SymbolTable.GetType` 按 C# 的可空标注转换（`string?`、`Nullable<int>` 都成 `T?`）；成员的类型走 `GetMemberType`，没有标注的程序集（Roslyn 的 `NullableAnnotation.None`）的返回值、字段、属性、参数是 `T?`，只管最外层，类型实参和数组元素照程序集写的。.NET 里没约束的 `T?` 代入值类型时是 `T` 本身（`TypeMap.Substitute`，ADR-0031）。重载决议里 `string` 和 `string?` 算同一个类型，同 C#。
- **流状态**：`MethodBinder` 带着一张“局部变量 / 参数 → 此刻收窄成的类型”的不可变表（`_flow`）。读变量时取表里的类型，`BoundLocalAccess` / `BoundParameterAccess` 的 `Type` 就是它。
  - 条件绑定成三样东西：表达式、条件成立时的状态、不成立时的状态（`BindConditionFlow`）。`x != null`、`x is T` 在成立时收窄，`== null`、`is not` 在不成立时；`not` 交换两边；`and` 的右边在左边成立的状态里绑定，`or` 的右边在左边不成立的状态里。当值用的 `and` / `or` / `not` 绑完以后两边汇合。
  - `if`：两个分支分别从成立 / 不成立的状态开始，之后取能走到结尾的分支的交集（`FlowAnalysis.CanComplete` 判断），所以 `if x == null { return }` 之后 `x` 是非空的。
  - 循环：循环体里赋过值的变量（按名字在语法树上找）在进入循环前就取消收窄；`while` 正常结束时条件不成立，有 `break` 时只保留进入循环时的状态。
  - 给局部变量赋值（包括声明时的初始值）先取消它的收窄，值不可能是 null 时再收窄成声明的类型去掉 `?`（`NarrowAfterAssignment`，ADR-0041）；`??=` 同样（ADR-0023）；`let t = x ?? return` 之后 `x` 也收窄。
  - `== null`、`??`、`?.` 读一个声明成 `T?`、此刻已经收窄的变量时，按 `T?` 看它（`AsMaybeNull`）：再检查一次只是多余，降级出的 C# 也是在声明的类型上检查（`n is null`，不是 `((int)n) is null`）。
- **`?.`**：`a?.B.C()` 先绑定 `a`，再把整条链（成员访问、调用、下标，括号截断）在“`a` 换成一个占位的非空接收者”的情况下重新绑定，结果类型是 `T?`（`BindConditionalAccess`）。链后面的收窄不带出来（链可能没执行）。
- **`??`**：右边的数字跟着左边的类型（ADR-0013）；结果类型按 C# 的三条规则。
- **`int?` 的 `==` / `!=`**（ADR-0041）：两边去掉 `?` 以后按 C# 的规则定出比较的类型（数字的提升、`bool`），两边都转成它的 `T?` 再比，降级成 C# 的提升运算符。别的运算符碰到 `T?` 报 NYX2057。和 `int?` 比较的数字字面量取它去掉 `?` 的类型（`f == 0.5` 比 `float`）。
- **多余的检查**（ADR-0041）：`CheckCanBeNull` 只对不可空的值类型报 NYX2063；不可空的引用类型照 C# 处理，等编译器有了警告在这里加。右边是 `return` / `break` / `continue` 时只能出现在整条语句的值上（`IsStatementValue`，降级见 lowering.md），`throw` 哪都行。
- **新的写法**：`throw` 语句（类型要是 `Exception`）、`is` / `is not`（两个类型没关系时报 NYX2061）、`new array<T>(n)` 的元素类型检查（ADR-0023，NYX2064）。
- 实现时先按最严的方式处理、2026-11-09 和用户定下的五处细节见 ADR-0041：赋值后收窄、`int?` 只有 `==` / `!=` 提升、`T?` 没有成员、多余的检查是警告、没标注的程序集只管最外层。字符串拼接 `"a" + s` 照 C# 可以（它是 `string + object`）。
- `x == 3` 成立时 `x` 不收窄（Kotlin 会），收窄只来自 ADR 列的写法。

### 整数相除、优先级的诊断、推断出的 `var`（2026-11-10，ADR-0042）

- **整数相除的结果不隐式变浮点**（NYX2066）：查在 `MethodBinder.Convert` 里，所有隐式转换都从这里过。目标是 `float` / `double` / `decimal`（或它们的 `T?`）、值是整数时，`IntegerDivisionIn` 沿着绑定树往里找：整数的 `+ - * %`、取负、整数之间的隐式转换都穿过去，碰到两边是整数的 `/` 就报；调用、`as`、移位、别的节点都停。括号在绑定树里没有节点，自然穿过。重载照旧先选（OverloadResolution 不知道这条规则），选完做转换时才报。只有字面量的式子绑定时就折叠成一个 `BoundLiteral`，走不到这里，由 NYX2054 管（ADR-0038）。那里只查 `/`；两边都是整数字面量的 `%` 在按浮点折叠时仍用整数算（`FoldInteger`），再转成浮点（ADR-0060）：`float` 装不下 16777217。
- **`not` 后面的比较**（NYX2067）：`ResolveUnary` 发现 `not` 的操作数不是 `bool` 时，看语法树上的父节点：`not` 是比较、`==` / `!=` 或 `is` 的左边，就换成这条诊断，给出反过来的比较（`hp <= 0`、`x is not T`）和加括号的写法。操作数是 `bool` 时（`not a == b`）照常通过。
- **位运算和比较混写**（NYX2068）：`ResolveBinary` 里 `& ^ |` 的两边既不都是 `bool` 也不都是整数时，看语法上哪一边是没加括号的比较（加了括号的是 `ParenthesizedExpressionSyntax`），另一边不是 `bool` 就报（一边是 enum 时在 `ResolveEnumBinary` 里查，ADR-0059），消息里拼出它被读成的样子和该加的括号。
- **推断出类型的 `var` 赋了可能是 null 的值**（NYX2069）：`BindAssignment` 在做转换之前查：目标是没写类型的 `var` 局部变量（标识符的父节点是 `TypeAnnotation` 为空的声明）、类型不可空，值是 `null` 或去掉 `?` 以后能转成它的 `T?`。别的情况照旧是 NYX2058 / NYX2059。
- **局部变量没有初始值**：Parser 报 NYX1239；Binder 不再报，把它当 `var` 声明出来（类型取写的类型，没写是错误类型），后面给它赋值的语句不连带报错。

### 属性和 struct（2026-11-11，ADR-0044）

- **属性**：`SourcePropertySymbol` 带着两个访问器，访问器是 `MethodKind` 为 `PropertyGet` / `PropertySet` 的 `SourceMethodSymbol`（语法是 `AccessorDeclarationSyntax`，名字取属性名，消息里好认）；`set(v)` 的新值是它唯一的参数，同名检查和别的参数一样。
  - 第 4 遍（`Declarer.DeclareProperty`）查 NYX2070 到 2076：访问器有的带体有的不带、计算属性写了初始值、没有 `get`、重复的 `get` / `set`、`set` 的参数、访问器上的可见性（同 C#）。
  - 自动属性的值同字段：没有初始值时按字段的规则报 NYX2049 / 2050（`InitAnalysis` 把 `self.P = ...` 也算进去）；只有 `get` 的在本类型的 `init` 里经 `self.` 能赋值，别处报 NYX2029。
  - 访问器上窄一些的可见性：`PropertySymbol.GetterAccessibility` / `SetterAccessibility`，读的时候和赋值的时候分别查（`IsAccessibleHere`），用不了时报 NYX2030 / 2029。元数据的属性照旧只看 public / protected 的访问器。
  - 计算属性的访问器在第 5 遍和函数一样绑定（`NyxelCompilation.MethodsWithBodies`），getter 要每条路径都 `return`；自动属性的初始值和字段的一起绑定（`BoundProgram.Initializers` 按符号存）。
- **struct**：第 1 遍和 class 一起声明。第 4 遍查 `protected`（NYX2077）、class 的 `var self`（NYX2078）、struct 直接或经别的 struct 包含自己（NYX2079，`S?`、`KeyValuePair<int, S>` 也算）。`new S()` 只对 C# 的 struct 是全零；Nyxel 的 struct 声明了带参数的 `init` 就要经过它，没有不带参数的重载时报 NYX2013。
- **能不能改**（ADR-0032 决策 1 的表，`MethodBinder.Structs.cs`）：`WhyCantChange` 把一个 struct 的值分成存储、只读的存储、副本，并找出决定它的那一段（`let` 局部变量、参数、`for` 的变量、`self`、`let` 字段，或者给出副本的属性、索引器、调用）。
  - 给字段或属性赋值（含复合赋值、`??=`）、调用 Nyxel 的 `var self` 函数时，接收者是 struct 就查它；只读的报 NYX2081，副本报 NYX2080，消息说明是哪一段、为什么、怎么改。class 的值不查：改的是对象。
  - 字段访问沿着接收者往外找：class 的字段是存储，struct 的字段跟着所在的 struct。数组元素是存储；返回 `ref` 的索引器和函数（`Span<T>`）是存储，`ref readonly` 是只读（读元数据的 `ReturnRefKind`）。
  - struct 的 `self` 函数和 `get` 里的 `self` 是只读的，`var self` 函数、`set`、`init` 里能改（`SourceMethodSymbol.IsReadOnly`，降级成 C# 的 `readonly` 也用它）。
  - 收窄过的变量（局部变量、参数、扩展的 `self`）读成 struct 是副本，改它报 NYX2080：检查过的 `S?` 是 `Nullable<S>` 里那个值的副本，检查成 struct 的接口、`object`、T 是拆箱出来的副本。
- **接口、`object`、T 的变量检查成 struct**（ADR-0055，`MethodBinder.Structs.cs` 的 `AsDeclared`）：能用声明的类型做的，绑定成对声明的类型的操作，不拆箱。
  - 成员：先照常在收窄后的 struct 上查找、选重载，选中以后 `OnDeclaredType` 在声明的类型里找它实现（或重写）的那个成员，找到就换成“变量读作声明的类型”加这个成员，实参换成它的参数（C# 的实现可以给参数起别的名字）。`BoundCall` 的类型仍是 struct 的函数的返回类型：接口写 `string?`、实现写 `string` 时，`c.Name()` 还是 `string`。
  - 怎么算“实现”（`IsImplementedBy`）：同一个函数、重写链上的，或者 public、参数和返回类型在 .NET 里相同的同名函数。元数据里的 struct 再问 Roslyn 的 `FindImplementationForInterfaceMember`：显式实现旁边的同名公开函数不算。属性还要接口的 `get` / `set` 不比 struct 的少，否则赋值时用的是 struct 自己的。
  - 声明的类型是 T 时，接收者读作 T，不读作接口：转成接口会装箱出另一个对象。
  - 转换：`MakeConversion` 遇到装箱转换、操作数又是这样的变量时，改成把变量直接读作目标类型（引用转换）。
  - C# 里没标 `readonly` 的 struct 方法（`MethodSymbol.IsReadOnly` 读 Roslyn 的同名属性）只在单独成一条语句、值没用上时查（`BindExpressionStatement` 里的 `CheckUnusedCall`，ADR-0032 决策 3）。

### enum 和常量（2026-11-12，ADR-0024、ADR-0029、ADR-0038、ADR-0040、ADR-0045）

- **不带数据的 enum**：第 1 遍和 class 一起声明（`SourceNamedTypeSymbol` 的语法也可以是 `EnumDeclarationSyntax`），`TypeKind.Enum`，基类是 `System.Enum`（`HasFlag`、`ToString` 由此而来）；第 3 遍定底层类型，冒号后面的整数类型，没写是 `int`。`struct enum` / `class enum` 见下一节。
  - case 是 enum 类型的常量字段（`SourceEnumCaseSymbol`），和 Roslyn 读出的 .NET 枚举成员一个样子：`Element.Fire`、`ConsoleColor.Red` 都绑定成 `BoundFieldAccess`，`ConstantValue` 是底层类型的值。
  - case 的值第一次被问到时才算（见下面的 `ConstantEvaluator`）：写了值的，按底层类型作期望的类型绑定那个表达式，结果是整数常量或者本 enum 的常量（`Layer.Ground | Layer.Water`），值放得进底层类型就行。这同 C#：`byte` 的 enum 里 `case A = 1 << 3` 可以，虽然 `1 << 3` 是 `int`。没写值的按位置从 0 数。第 4 遍之后（所有成员的签名都有了）`Declarer.CheckCaseValues` 把每个 case 的值算一遍，同时查 NYX2056。
  - 成员：函数、静态函数、计算属性同 class，`self` 的类型是 enum 本身。带 `set` 的属性还报 NYX2001（C# 那边是 extension 属性，给它赋值要另外降级）。enum 里的 `Main` 不算程序入口：extension 成员当不了入口。
  - `static let`（ADR-0045）同 class 里的，别的字段 Parser 已经报了（NYX1206）。类型是这个 enum、值是常量的是**别名**（`IsCaseName`）：和 case 一样能写在 `is` 后面、写在 `==` 一边报 NYX2055；它不是 case（`Cases` 里没有它），不参与 NYX2056。值不是常量的写在 `is` 后面报 NYX2082。
- **运算**（`MethodBinder.Constants.cs` 的 `ResolveEnumBinary`）：同一个 enum 的两个值 `==` / `!=`，`E?` 同 `int?` 提升（ADR-0041）；`<` `>` `<=` `>=` 按底层的值比，`E?` 不能比（ADR-0045）；`&`、`|`、`^`、`~` 只给 flags enum 和 .NET 的枚举，Nyxel 的普通 enum 报 NYX2084。enum 和整数或 enum 之间的算术、移位报 NYX2087（`ReportEnumArithmetic`，.NET 的枚举也算），消息给出 `as int` 的写法。`"e: " + e` 是字符串拼接，在 enum 的分支之前处理。
- **`x is 类型.Case`**：`BindIs` 先看 `is` 后面的限定名，左边是 enum、右边是它的常量时（`CaseNamedBy`），绑定成 `BoundIsCase`，降级成 C# 的常量模式。它不收窄（ADR-0024）。`==` / `!=` 的一边在语法上是成员访问、绑定出来是 case 或别名时报 NYX2055（`ReportCaseComparedWithEquals`，ADR-0045 起两边都查）。
- **flags enum**（ADR-0059，`FlagsEnums`）：`IsFlagsEnum` 认 Nyxel 的 `flags enum` 和 .NET 带 `[Flags]` 的枚举。它的 case 写在 `is` 后面报 NYX2161（`ReportIsOnFlagsEnum`，消息按值的类型拼：`E`、`E?`、只知道是 `object` 的），写在 `==` 的一边不报 NYX2055。`HasFlag` 照常选重载，选好以后 `CheckHasFlag` 看接收者和装箱之前的实参：常量 0 报 NYX2162，不是同一个 enum 报 NYX2163；有一边的静态类型只是 `Enum` 时不查。接收者是 Nyxel 的普通 enum（`IsPlainNyxelEnum`，和 NYX2084 用同一个判断）时先报 NYX2164，`e.HasFlag` 当函数值用时在 `BindFunctionValue` 里报。
- **`as`**：enum 和整数类型（不含 `char`）之间是 `ExplicitEnum` 转换，两边都是 `T?` 时也行（ADR-0014）。
- **数组**：Nyxel 的非 flags enum 没有值为 0 的 case 时，`new array<E>(n)` 报 NYX2085；有 case 的值本身出了错时不报，免得连带。
- **常量折叠**（ADR-0038）：`BoundExpression.ConstantValue` 同 Roslyn，字面量、常量字段、enum case，以及它们的一元、二元运算和数值 / enum 转换都有值。`MakeUnary`、`MakeBinary`、`MakeConversion` 建节点时调 `ConstantFolder`：
  - 规则同 C# 的常量表达式，默认 checked：整数溢出（含 `int.MinValue / -1`、`-int.MinValue`）、`decimal` 溢出、显式转换放不下（`300 as byte`、`1e20 as int`、NaN）报 NYX2024；整数和 `decimal` 除以常量零报 NYX2025，左边不是常量也报（C# 的 CS0020）。移位的位数按宽度取低 5 / 6 位，左移溢出不报；浮点按 IEEE 算，得到无穷不报。
  - 只有 `string + string` 和字符串的 `==` / `!=` 是常量，`"a" + 1` 不是；`T?`、装箱、引用转换不是常量。都同 C#。
  - `EnumAndConstantTests.ConstantsFoldAsInCSharp` 把同一个表达式写成 Nyxel 和 C#，和 Roslyn 的 `GetConstantValue`、有没有错误逐个对照。
  - 降级仍然写原来的表达式，C# 自己再折叠一遍，结果相同。只有 enum case 的值写成算好的数。
- **`static let` 常量**：`SourceFieldSymbol.IsConst` 是静态、`let`、有初始值、类型能 `const`（数字、`bool`、`char`、`string`、`decimal`、enum），而且初始值折叠出了值。`ConstantEvaluator`（`BinderContext.Constants`）第一次被问到时绑定这个初始值并留下，第 5 遍直接用留下的结果，诊断只报一次。
  - 被问到的时机：读这个字段的 `BoundFieldAccess.ConstantValue`，也就是别的常量运算、case 的值、默认参数值用到它的时候。符号经 `IConstantValues` 接口问，`Symbols/` 不依赖 `Binding/`。
  - 初始值经过别的常量又用到自己时，再次进入的那一次得到“不是常量”，整个环于是都是 `static readonly`，按 C# 的规则依次初始化，不报错（C# 的 `static readonly` 同样允许）。只有 enum case 成环报 NYX2083：case 的值必须是常量。
- **默认参数值**：第 4 遍只查顺序（NYX2086），值在第 5 遍和函数体一起绑定（`BindDefaultValue`，存进 `BoundProgram.DefaultValues`）。同 C#，可以是常量、`T?` 的 `null`、放进 `T?` 的常量、C# struct 的全零 `new S()`；最后一种要选中的构造函数是 Roslyn 给元数据里的 struct 补的那个（`IsImplicitlyDeclared`），struct 自己声明的无参构造函数会执行代码，当不了默认值。其余报 NYX2082，引用了不是常量的 `static let` 时说出是哪一个。

### 带数据的 enum（2026-11-12，ADR-0024、ADR-0039、ADR-0046）

- **类型**：`struct enum` 的 `TypeKind` 是 `Struct`，`class enum` 的是 `Class`，同它们在 C# 里的样子，值类型、引用类型的规则（赋值复制、`T?`、null 检查）因此照常适用；`SourceNamedTypeSymbol.IsDataEnum` 标出它们，`IsDeclaredEnum` 标出四种 enum。基类同 Nyxel 的 struct 和 class，冒号后面的接口同它们（见“继承和接口”）；不能被继承（`IsSealed`）。
- **case**：同不带数据的 enum，是 `SourceEnumCaseSymbol`，类型是 enum 本身；不是常量（`IsConst` 只对 `TypeKind.Enum`）。带数据的 case 的数据项（`Items`）是参数符号，第 4 遍声明，规则同元组类型的元素：写默认值、`ref` 报 NYX2001，重名报 NYX2031。`struct enum` 的数据项放在值里，`CheckStructLayout` 一并查“包含自己”（NYX2079）。
- **值**：
  - `AiState.Idle`：成员访问找到不带数据的 case，绑定成 `BoundEnumCase`（没有实参）；带数据的报 NYX2089，消息列出数据项。
  - `new Damage.Burn(12, 3)`：`BindObjectCreation` 先看限定名（`BindCreated`），左边是 `struct enum` / `class enum`、右边是带数据的 case 时，把数据项当参数走一遍重载决议（只有一个候选，`ParametersOf` 认 case），按位置或带名字，规则同调用的实参，绑定成 `BoundEnumCase`。`new 某个 enum.不带数据的 case()` 报 NYX2088，普通 enum 和 .NET 的枚举也一样。`new AiState()` 报 NYX2041。
  - `hit.Amount`：找不到成员时，名字是某个 case 的数据项就报 NYX2090，给出 `match` 的写法（数据项名转成 camelCase 当局部变量名，`Naming.CamelCase`）。
- **`is`**：`CaseNamedBy` 认 `struct enum` / `class enum` 的 case，绑定成 `BoundIsCase`，同普通 enum。`static let` 的值不是常量，写在 `is` 后面照旧报 NYX2082。
- **`==`**：`class enum` 是引用类型，走引用类型的 `==`（降级出的 record 比内容）；`struct enum` 由 `ResolveStructEnumEquality` 处理，`E?` 同 `int?` 提升。一边是不带数据的 case 名时报 NYX2055（`IsEnumCase` 认 `BoundEnumCase`）。`<` 这类运算符报 NYX2021。
- **数组**：`struct enum` 的第一个 case 不带数据时全零就是它，`new array<E>(n)` 可以；否则、以及 `class enum`，报 NYX2064（`ZeroValues`，见“全零的值”）。
- **成员**：同不带数据的 enum（ADR-0029）。`self` 的类型是 enum 本身；`struct enum` 的函数同 struct 的 `self` 函数，不能改值。enum 里的 `Main` 不算程序入口，四种 enum 都一样。
- 还没做：`struct enum` 当参数的默认值（ADR-0029 留下的）；别的程序集里 Nyxel 编出的带数据 enum（读元数据时按 C# 的 union / closed 类认出来，M3）。

### match（2026-11-12，ADR-0009、ADR-0010、ADR-0024、ADR-0025、ADR-0040、ADR-0048）

- **两种用法**：语句开头的 `match` 由 Parser 按语句解析（分支可以是块、简单语句、离开语句），`BindExpressionStatement` 交给 `BindMatchStatement`；别处是值（`BindMatchExpression`）。每个分支一个作用域，从绑完被匹配的值的流状态开始；分支结束后取能走到结尾的分支的交集，同 `if`。
- **分支的值**：`return` / `break` / `continue` 只在 `match` 是整条语句的值时可以（`IsStatementValue`，同 `?? return`），`throw` 哪都行，`give` 等 `eval` 一起做。类型：有期望的类型、而且每个分支都能转成它时就是它；否则取各分支的共同类型（其余分支都能隐式转成的那一个），有 `null` 分支时是它的 `T?`，没有就报 NYX2097。只有数字的分支（`IsLiteralOnly`）最后绑定，跟着这个类型（ADR-0013 的“字面量跟着旁边有类型的值”）；全是数字时按期望的类型或者它们自己的默认类型，同字面量算式。
- **模式**（`BindPattern`）：
  - `case _`；`case null`、`case not null` 要值可能是 null（`T?` 或引用类型），否则 NYX2063。
  - 常量：按被匹配的类型（去掉 `?`）作期望的类型绑定，所以数字跟着它；必须是常量（ADR-0038，`static let` 的常量也行，NYX2082），再转换成那个类型。被匹配的 enum 自己的 case 写成 `case Element.Fire` 报 NYX2096：只写名字。
  - `case Fire` / `case Burn(amount, _)`（`CasePatternSyntax`）：被匹配的类型（去掉 `?`）必须是四种 enum 之一或 .NET 的枚举，名字在它的 case 和别名里找（NYX2093）。取数据时名字的个数要和数据项一样（NYX2094），不带数据的 case 不能写括号（NYX2095）；每个名字声明成分支作用域里的 `let` 局部变量，类型是数据项的类型，`_` 不声明；给它赋值报 NYX2098（`CheckAssignable` 看名字的父节点是不是 `CaseFieldListSyntax`）。出错时照样按位置声明这些名字，分支不连带报错。
  - 比较 `case < 10` 和区间 `case 1...3`：数字和 `char`，值是常量；enum 上的比较还报 NYX2001。区间一个值都没有时（`5..<5`）报 NYX2092。
  - `case is T`：只能是整个模式，规则同 `x is T`（NYX2061、`is T?` 报错）。`and`、`or`、`not` 里的 `is T` 和取数据还报 NYX2001。
- **收窄**：`case is T` 在分支里（含 `when`）把被匹配的局部变量 / 参数收窄成 `T`（`NarrowedByIs`），`case not null` 收窄成去掉 `?` 的类型。case 不收窄，同 `is`（ADR-0024）。一个没有 `when` 的分支的模式匹配了 null（`case null`，或 C# 看得见的 `or` 的一边），后面的分支就从去掉 `?` 的状态开始（`AfterArm`，ADR-0048）；`match` 之后取能走到结尾的分支的交集，所以 `case null -> return` 加 `case _ -> {}` 之后也是非空。只管 null。
- **覆盖**（`CheckArms`）：按顺序走一遍分支，记下没有 `when` 的分支覆盖了哪些值：`null`、“所有非 null 的值”、常量（按类型和值，所以别名就是它的 case）、类型。
  - 一个分支的值全都被前面覆盖了，就报 NYX2092，消息说是哪一行。`or` 的各边在同一个分支里重复（`case Fire or Fire`、.NET 枚举的两个别名）也报。C# 对被覆盖的分支报错误（CS8510、CS8120），这里必须先报，不然会变成内部错误；所以只算 C# 也看得见的模式（常量、case、`null`、类型、`or`），比较、区间、`and`、其余的 `not` 不算覆盖，降级时放进 `when`（lowering.md“match”）。
  - `bool` 列出 `true`、`false`，`struct enum` / `class enum` 列全 case，就是覆盖了所有非 null 的值，之后的 `case _` 到不了。不带数据的 enum 列全 case 不算：还可能有不是任何 case 的值（`5 as Element`），后面的 `case _` 能到。引用类型的值照 C# 算可能是 null（C# 代码可能传进来），声明成不可空的也一样，所以 `class enum` 列全 case 后的 `case _` 能到。
  - 最后要覆盖所有值（NYX2091）：不带数据的 enum（不含 flags）每个不同的值都有 case，.NET 的别名算一个；`bool`、带数据的 enum 每个 case；其余（flags enum、数字、字符串、类）要 `case _` 或 `case not null`；`T?` 还要 `case null`。消息列出缺的 case。

### lambda 和函数类型（2026-11-14，ADR-0012、ADR-0017、ADR-0042）

- **函数类型**：`func(A, B) -> R` 就是 .NET 的 `Func<A, B, R>`，`func(A)` 是 `Action<A>`（`SymbolTable.GetFunctionType`）。没有另建一种类型符号：`Predicate<T>`、`Comparison<T>` 这类 C# 的委托同样是函数类型，规则同 C#：委托按名字区分，`func(int) -> bool` 不能当 `Predicate<int>` 用，lambda 两种都能转。消息里 `Func` / `Action` 显示成 `func(...)`（`SymbolDisplay`）。
  - 读元数据时委托的 `Invoke` 也包装进来（`MethodKind.DelegateInvoke`），它给出函数类型的参数和返回类型（`SymbolTable.DelegateInvoke`）。
- **lambda 的类型从外面来**（`MethodBinder.Lambdas.cs`）：
  - 期望的类型是函数类型（或它的 `T?`）时按它的 `Invoke` 绑定（`BindLambdaAs`）：参数个数要一样（NYX2101），写了的参数类型、返回类型要和它的完全一样（NYX2102、NYX2103），`?` 也算、各层都算，引用相等（ADR-0050；C# 不看 `?`，只警告 CS8622）；没写的取它的。
  - 没有函数类型时，参数都写了类型的 lambda 有自己的类型（C# 的 natural type，`BindLambdaWithOwnType`）。返回类型照写；没写就先试绑定一遍推出来（`InferLambdaReturnType`：表达式体的类型；块里各 `return` 的值都能隐式转换成的那一个，有 `return null` 时取它的 `T?`；没有带值的 `return` 时没有返回值），再按它真正绑定，值转换成它。推不出报 NYX2104，参数没写类型报 NYX2100，期望的类型不是函数类型、参数又没写类型报 NYX2099。
  - 函数体在函数的作用域栈上再压一层（`BindLambdaBody`）：看得见外面的局部变量和参数，名字不能和它们重（ADR-0036）。`FunctionFrame` 记着正在绑定的是函数还是 lambda、返回类型是什么，`return` 离开 lambda；`break` / `continue` 不能离开 lambda，`?? return` 只看 lambda 自己的语句。绑完恢复外面的流状态，lambda 里的收窄不带出来；外面在这一点的收窄在 lambda 里照样成立，这时只剩 `let` 和参数（不会变），被 lambda 用到的 `var` 本来就不收窄。
  - 表达式体 `func(e) = 值`：函数类型有返回值时是 `return 值`，没有时是语句（不是调用的报 NYX2038）。块体有返回值时每条路径都要 `return`（NYX2105），`return` 和返回值对不上报 NYX2106、2107。
  - struct 的函数里的 lambda 不能用 `self`（NYX2108，同 C# 的 CS1673）。
- **当实参传给重载**（`MethodBinder.Calls.cs`）：
  - `BindArguments` 先不绑定 lambda（`BoundUnboundLambda`），函数名也留成方法组（`BoundMethodGroup`）：`PendingArgument.IsFunction`。
  - 是否适用：按这个参数的函数类型试绑定一遍 lambda（`LambdaFits`），没有错误才算，同 C#。`Take(func(s) = s.Length)` 在 `Func<string, int>` 和 `Func<int, int>` 之间只有前一个绑得过。
  - 哪个更好：C# 规范的 better conversion from expression（`BetterLambdaConversion`）。lambda 推出的返回类型和函数类型的返回类型完全一样的更好；参数一样时，推出的类型转换得更好的那个更好，有返回值的比没有的好：`Act(func() = Math.Abs(1))` 选 `Func<int>`，不选 `Action`。
  - 选定以后按那个参数的类型真正绑定 lambda。只有一个候选、又不适用时也按它真正绑定一遍，报出 lambda 自己的错（参数个数、函数体里的错），不笼统地报“没有合适的重载”。
  - **试绑定**（`BinderContext.Trial`）：期间报的诊断只计数、不报出，看有没有错误。一次重载决议里，同一个 lambda 对同一个函数类型只试一次（`_lambdaFits`、`_lambdaReturns`，每次 `Resolve` 新开一份：外面的代码在这次决议里不变）。常量的值算出来就留下、诊断只报一次，所以 `ConstantEvaluator` 在试绑定里照样真的绑定（`BinderContext.NotTrial`）。
  - 对照测试（`LambdaTests`）在测试里编译一个 C# 库，放上只有 lambda 的函数体或返回类型能区分的重载，和 Roslyn 的选择比较。
- **调用函数类型的值**：`f(x)`、`self.onScore(points)` 经它的 `Invoke` 走一遍重载决议，绑定成接收者是这个值的 `BoundCall`。值是 `T?` 时要先检查（NYX2057）。`func(...)`（`SymbolTable.IsFunctionType`）的值带名字的实参报 NYX2110（ADR-0049），C# 声明的委托照 C#。
- **函数名当值**（ADR-0017，`BindFunctionValue`）：期望的类型是函数类型时，`self.OnHit`、`Math.Abs` 选出参数接得住函数类型的参数、返回值能当函数类型的返回值（相同或引用转换）的那个重载（`FunctionValueTarget`），几个都行时选参数更接近的；没有报 NYX2109。不要函数类型的地方照旧报 NYX2012。当实参时同 lambda，只是不比较哪个更好。
- **被 lambda 用到的 `var` 不收窄**（ADR-0042）：第一次问到时在函数体的语法树上找所有 lambda，记下它们用到、又不是自己声明的名字（`FindCapturedVars`；`x.name` 的 `name`、带名字的实参不算）。这些名字的 `var` 局部变量在整个函数里都不收窄（`Narrow`、`NarrowAfterAssignment` 跳过），报 NYX2057 / 2058 时说明是 lambda 用了它，建议先存进 `let`。按名字找，所以 lambda 看不见的块里同名的 `var` 也不收窄，只是保守。

### 泛型函数（2026-11-14，ADR-0012、ADR-0031、ADR-0037）

调用 .NET 的泛型函数，类型实参推出来或者写出来。Nyxel 自己声明的泛型函数走同一套推断和重载决议，见下一节“Nyxel 自己声明的泛型”。

- **符号**：类型参数带着约束（`class`、`struct`、`unmanaged`、`new()`、`notnull`，基类、接口和别的类型参数）和协变 / 逆变，从 Roslyn 读（`MetadataTypeParameterSymbol`）。填好类型实参的泛型函数是 `ConstructedMethodSymbol`（`MethodSymbol.Construct`），参数和返回类型换成类型实参；`NeedsTypeArguments` 是还没填的。`List<int>` 上的 `ConvertAll<TOutput>` 先由类型换掉 `T`，再由调用填 `TOutput`。
- **推断**：C# 规范“类型推断”一节（取自 csharpstandard 的 expressions.md，加上 C# 10 lambda 显式返回类型的那条）。上下界和固定在 `TypeInferrer`，两个阶段在 `MethodBinder.Inference.cs`：
  - 第一阶段：有类型的实参给参数类型一个下界；参数都写了类型的 lambda，写的类型给精确界，写了返回类型的也给。
  - 第二阶段按 Roslyn 的顺序（和规范的文字略有不同）：先对输入类型（lambda 没写的参数类型、函数名的参数类型）都已固定、输出类型（返回类型）还有没固定的实参做输出类型推断，lambda 用已知的参数类型试绑定（`InferredReturnType`），函数名按这些参数类型选出重载，返回类型给下界；然后固定不依赖别人、有界的类型参数，没有就固定被别人依赖、有界的；一个都固定不了就失败。`Chain("1:15:30", func(s) = TimeSpan.Parse(s), func(t) = t.TotalHours)` 依次推出 `string`、`TimeSpan`、`double`。
  - 固定：候选是所有的界，去掉精确界不同的、下界转换不过去的、转换不到上界的，剩下的里面其余候选都能隐式转换过去的那一个。界带着 `?`，所以 `string` 和 `string?` 两个实参推出 `string?`，同 C# 可空分析的结果。
  - `T?` 在 Nyxel 里一种写法（ADR-0009），C# 里分两种：`Nullable<T>` 只从 `Nullable<U>` 推；引用类型的 `?` 是标注，比较结构时看过去（`TypeInferrer.WithoutAnnotation`）。
  - 字面量（ADR-0037）：第 1 步推断时字面量先不给界；推到固定不了时，参数类型里有“别的实参都没给界”的类型参数的字面量，才按默认类型给下界，再接着推。所以 `Both(speed, 0.5)` 是 `float`，`Later(func() = speed, 0.5)` 等 lambda 推出 `float`，`Mixed(speed, 1, 0.5)` 是 `<float, int>`，`Pick(1)` 是 `Pick<int>`（不选装箱的 `Pick(object)`）。
  - 一个函数名转换成函数类型（`let toList: func(array<int>) -> List<int> = Enumerable.ToList`）：函数类型的参数类型给下界，每个类型参数都要有界，再全部固定（规范的“方法组转换的类型推断”，`FunctionValueTarget`）。
- **约束**（`ConstraintProblem`）：推出或写出的类型实参不满足 C# 会报错的约束，这个重载不参与，同 C#。`T?` 代入约束排除了 null 的类型参数（`notnull`、不带 `?` 的 `class`、基类、接口；没有可空标注的程序集不算），C# 只警告，不影响选哪个重载；选定以后按 ADR-0031 报 NYX2112（`CheckNullableTypeArguments`）。`unmanaged` 对 Nyxel 的 struct 看它存的成员（`Declarer.StoredMembers`），对 .NET 的 struct 问 Roslyn。
- **更好的函数**：两个候选在实参上的参数类型相同时（`Conversions.IsSameRuntimeType`，忽略各层引用类型的 `?`，同 C#），不是泛型的更好，然后声明的参数类型更具体的更好（`MoreSpecific`：类型参数不如具体类型具体）。`string.Join(", ", words)` 在 `IEnumerable<string>` 上选不是泛型的那个，在 `List<int>` 上选 `Join<int>`。
- **写出类型实参**：`BindMember` 只留下类型参数个数对得上的泛型函数，填好类型实参；没有报 NYX2113。
- **转换的协变 / 逆变**（ADR-0031）：`Conversions.IsVarianceConvertible`，.NET 标了 `out` / `in` 的接口和委托，变化的类型实参要是引用类型。推断时 `Concat(words, objects)` 靠它固定成 `object`。
- **报错**：只有一个候选，或者按实参个数、名字、lambda 的参数个数只有一个说得通的候选（`CouldBeMeant`）时，具体说哪里错：推不出来时先看 lambda 的体在已知的参数类型下有没有错，有就报那个错，没有报 NYX2111；约束不满足报 NYX2112。说得通的几个泛型函数都不满足约束时（`Enum.Parse<string>`）也报 NYX2112。
- **降级**写出类型实参，见 lowering.md。

### 扩展（2026-11-15，ADR-0014、ADR-0051）

调用 .NET 的扩展：C# 的扩展方法（第一个参数带 `this` 的静态方法），和 C# 14 extension 块的成员。Nyxel 自己声明的扩展走同一套，见“Nyxel 自己声明的扩展”。代码在 `MethodBinder.Extensions.cs`。

- **读元数据**：`MethodSymbol.IsExtensionMethod` 读 Roslyn 的同名属性。extension 块是静态类里的嵌套类型（Roslyn 的 `IsExtension`），不当作类型（`SymbolTable.GetMember` 跳过）。块的实例函数，C# 在类上生成一个扩展方法实现它，就当作扩展方法；属性和静态函数由 `MetadataNamedTypeSymbol.GetBlockMembers` 给出（`ExtensionBlockMember`），带着块扩展的类型，写在实现它的静态方法的类型参数里（块的类型参数在前）。Roslyn 的 `AssociatedExtensionImplementation` 给的是用块的类型参数构造过的方法，要取它的 `OriginalDefinition`。属性是 `ExtensionPropertySymbol`，访问器是 C# 生成的静态方法 `get_X(接收者)`，这些方法不当作类的成员（`IsUsable`），同普通属性的访问器。
- **在哪找**：`ImportScope.ExtensionLayers` 一层层给出命名空间：文件所在的命名空间往外到全局，最后是 `import` 的（算一层，`under` 的别名不算）。每层取 `NamespaceSymbol.ExtensionClasses`（C# 标了可能有扩展方法、或者有 extension 块的公开静态类，`SymbolTable.IsExtensionClass`）。
- **什么时候找**（`BindMember`）：值上没有这个名字的成员；调用时同名的都不能调用（字段、属性的类型不是函数类型，`IsInvocable`），`list.Count()`。`T?` 的值：`T` 自己和 `Nullable<T>` 都没有这个名字的成员时（ADR-0041 的“没有成员”不变）。找到扩展方法时是一个 `BoundMethodGroup`，`Methods` 为空，`MayBeExtension`；值的类型自己有同名函数时 `Methods` 是它们，同样 `MayBeExtension`。
- **调用**（`BindCall` → `BindExtensionCall`）：先在自己的函数里重载决议（`Resolve` 的 `quiet`：一个都不适用时不报，`noneApplies`），都不适用才一层层试扩展：接收者作为第一个实参（`PendingArgument.IsReceiver`）加在前面，同一套三步重载决议。接收者只能经过 `ReceiverConversion`：`Conversions.KeepsValue`（同一类型、引用转换、装箱，`string` 到 `string?`），`ref` / `in` 时要同一类型，所以 `int` 不会变成 `long` 或 `int?`，`T?` 只进得了接受 null 的参数。哪层先选出一个就是它，选不出（二义）照常报。都不适用时，有自己的函数就按它们报错，同 Roslyn。绑成 `BoundCall(接收者 null, 静态方法, 实参)`。
- **报错**（`ReportNoExtensionApplies`）：只看接收者（`ReceiverFits`：只由它推类型实参，还开着的类型参数看值能不能是那个泛型类型）。没有一个接得住、但值去掉 `?` 就接得住时报 NYX2057；没有一个接得住报 NYX2114，要 `as` 才转得过去时给出写法；接得住的里面按 `ReportNotApplicable` 说哪个实参不对，最后一句是 NYX2116。找不到成员时，在所有引用的命名空间里找接得住这个值的同名扩展（`SymbolTable.NamespacesWithExtension`，第一次问到时读一遍），有就报 NYX2115，给出该加的 `import`。
- **`this ref` / `this in`**：接收者可以按 `ref` / `in` 传（只有接收者，别的 `ref` 实参还不支持）。`ref` 的同 `var self` 函数，`CheckRefReceiver` 用 `CheckCanChange`（NYX2080、NYX2081）。
- **extension 块的属性**：不调用时，一层层找块的实例属性，由接收者推出块的类型实参（`ReceiverTypeArguments`），约束不满足的不算；几个都接得住时按接收者的“更好的转换”选。绑成 `BoundPropertyAccess`。赋值同 struct 的属性（ADR-0044）；复合赋值和 `??=` 报 NYX2001。
- **静态扩展成员**（`BindStaticExtensionMember`）：`Vector3.FromAngle(...)`、`List<int>.Make()`、`List<int>.Answer`。类型上找不到这个名字时，一层层找块的静态成员，类型按接收者的规则转换成块扩展的类型（C# 14 也是：`List<int>` 找得到 `extension(IEnumerable<int>)` 的），由它推出块的类型实参。
- **字面量第 1 步**（ADR-0051 决策 4）：`ArgumentConversion` 的 `LiteralsFollow` 里有类型的实参也走 `KeepsValue`，所以 `weights.Contains(0.5)`、`Enumerable.Contains(weights, 0.5)` 是 `Contains<float>`。
- 对照测试（`ExtensionTests`）在测试里编译一个 C# 库，有经典的扩展方法和 C# 14 的 extension 块；Roslyn 那边把化简成接收者形式的方法还原成静态方法（`GetConstructedReducedFrom`），块的函数换成实现它的方法比较。另有一个测试把用到块的属性、setter、静态成员、`this ref`、`?.` 的程序编译、和这个库一起在进程里运行。

### 继承和接口（2026-11-15，ADR-0008、ADR-0013、ADR-0015、ADR-0029、ADR-0052）

类、struct、接口、`struct enum` / `class enum` 冒号后面的类型，`virtual` / `override` / `abstract` / `sealed`，`super.` 和 `init super(...)`。泛型基类和接口的成员是代进了类型实参的（`SubstitutedMethodSymbol` 等），按它们比；重写泛型函数见“Nyxel 自己声明的泛型”。代码在 `Declarer.Inheritance.cs`、`MethodBinder.Inheritance.cs`。

- **符号**：`SourceNamedTypeSymbol` 有 `Interfaces`（`DeclaredInterfaces`）、`IsAbstract`（`abstract class` 和接口）、`IsSealed`（`sealed class`，struct 和四种 enum 也是）。struct 的基类型是 `ValueType`，同 .NET（原来是 `object`）；接口没有基类型，成员查找按接口和它继承的接口找（`LookupMembers` 原来就这样）。函数和属性的 `IsVirtual`、`IsOverride`、`IsAbstract`、`IsSealed` 读修饰符，访问器读所在属性的；接口里的实例成员是 abstract 的、公开的（不写可见性）。`OverriddenMethod` / `OverriddenProperty` 由声明那一遍找到后填上（`DeclaredOverriddenMethod`）。元数据的属性也读这几项和访问器各自的可见性。`IsAuto` 不再包括 abstract 和接口的属性：访问器没有体不等于编译器存值。
- **第 3 遍**（`DeclareBaseList`）：绑定冒号后面的类型，查 NYX2118（class 的基类写最前、只有一个、能被继承；struct、接口、带数据的 enum 只写接口；`public` 类型的基类型也 `public`）和 NYX2120。之后 `BreakInheritanceCycles` 查环（NYX2119），在闭合环的那个类型上断开，后面沿基类型走的代码（成员查找、`AllInterfaces`、转换）才走得完。类型上的修饰符在第 1 遍查（`CheckTypeModifiers`，NYX2117）。
- **第 4 遍**：成员的修饰符（`CheckMemberModifiers`，NYX2117、2132、2133；接口成员 NYX2117、静态成员 NYX2001），函数要不要体（`CheckBody`，NYX2130、2131），abstract 属性（NYX2131、2134）。几个 `override` 可以同名（`CheckOverrideName`），是给 .NET 基类重载了的 virtual 方法的（ADR-0011）；重写到同一个的报 NYX2033。
- **成员都声明完以后**（`CheckInheritance`）：按基类型在前的顺序（`Depth`），每个类型：
  - 重写（`ResolveOverride`）：沿基类型往上找第一个参数类型相同（按 .NET 看，`string` 和 `string?` 算一个，`IsSameRuntimeType`）、看得见的同名函数，同 C#；属性找同名属性。找不到 NYX2121 / 2122，不能重写 NYX2122，写法不同 NYX2123（`SignatureProblem`：参数类型完全一样、参数名一样、返回类型只能去掉引用类型最外层的 `?`），可见性不同 NYX2124。
  - 接口（`CheckInterfacesImplemented`）：冒号后面的接口和它们继承的，去掉基类已经实现的；每个 abstract 的实例函数和属性在类型和基类型里找同名的实现，要公开、不是静态的，写法同上，struct 的 `var self` 只对接口里的 `var self`（ADR-0052 决策 5）。没有 NYX2128，写错 NYX2129（自己的成员报在写错的地方，基类的报在冒号后面的接口上）。找到的记在 `Implementations`。.NET 接口有事件、静态抽象成员、索引器的报 NYX2001。
  - 同名（`CheckNameAgainstBaseTypes`）：不是重写、不是接口实现的成员，基类型（接口是它继承的接口）里有看得见的同名成员就报：同种的可重写成员 NYX2126（给出 `override` 的写法），其余 NYX2125。
  - 不是 abstract 的类：基类型的 abstract 成员每个都要在下面某一层被重写（`OverriddenBelow` 沿 `OverriddenMethod` 往上比定义），没有 NYX2127。类自己有同名成员时不报，那个成员的错已经报了。
- **带 `@` 的名字**（ADR-0058）：不是 `override` 的函数、属性，名字或参数名带 `@` 时，要实现了某个接口的成员（`CheckEscapedNames`，NYX2160）。基类的函数可以替子类的接口实现，所以等全部类型查完再看。照抄得对不对由上面两条管。诊断里建议的签名用 `SyntaxFacts.EscapeName` 写名字，能直接抄。
- **默认值**（ADR-0052 决策 1）在第 5 遍之后比（`Declarer.CheckDefaultValues`，由 `NyxelCompilation.Bind` 调）：要绑定出来才知道值。重写和实现的每个参数，和对方的比有没有默认值、值是否相等（常量；`null` 和 struct 的全零都算 null，同 .NET 元数据存的）。不同报 NYX2123 / 2129。
- **函数体**：abstract 和接口的函数没有体，不绑定（默认值照绑）。
  - `super.Name`（`BindSuper`）：只能在 `.` 前面，在有 `self` 的函数和 `init` 里；绑成类型是基类型的 `BoundSuper`，之后同普通的接收者，成员按基类型查。abstract 的成员报 NYX2139。
  - `init super(...)`、`init super.名字(...)`（`BindInitStatement`）：只能是 `init` 的第一句（NYX2136），只给 class（NYX2138）；按实参在基类型的 `init` 里做重载决议，绑成 `BoundInitCall`。绑定实参时 `_initCallInProgress` 不让用 `self` 和 `super`（NYX2137）。命名的和 `init self(...)` 见“命名 init 和调用别的 init”。
  - 没写 `init super(...)` 的 `init`、类自动有的 `init`（`CheckBaseInit`）：基类型要有能不带实参调用、这里看得见的 `init`（参数都有默认值也行），没有 NYX2135；基类的 init 都有名字时提示写 `init super.名字(...)`。
  - `protected` 的实例成员经别的值用（`CheckProtectedReceiver`）：值的类型要是本类型或它的子类，同 C# 的 CS1540，否则 NYX2140。
- **降级**见 lowering.md“继承和接口”。
- 对照 C# 的行为用 Roslyn 确认过（重写换参数名和默认值时按静态类型取、隐藏只警告、跨层重载选子类的 `Add(object)`、`ToString` 去掉 `?`），见 ADR-0052 背景。`InheritanceTests` 在测试里编译一个 C# 库，有 abstract 基类、重载的 virtual 方法、带事件的接口；一个测试把继承它的 Nyxel 类和库一起运行，C# 调到 Nyxel 的重写。

### Nyxel 自己声明的泛型（2026-11-24，ADR-0012、ADR-0031、ADR-0052、ADR-0053）

泛型的 class、struct、接口和函数。代码在 `Declarer.Generics.cs`、`Constraints.cs`，函数体里的在 `MethodBinder` 各处。

- **符号**：`SourceTypeParameterSymbol` 属于一个类型或函数，带着约束（`SpecialConstraints` 的 `class`、`struct`、`unmanaged`、`notnull`、`new()` 和约束的类型）。`TypeParameterSymbol` 上的几个推导出来的属性给 Binder 用，.NET 的类型参数也一样：
  - `IsValueType` / `IsReferenceType`：有 `struct` / `unmanaged` 约束是值类型；有 `class`、基类约束、或者约束到这样的类型参数是引用类型（C# 的 known to be a reference type）。都没有的两个都不是。
  - `BaseType`：C# 的 effective base class，基类约束、约束到的类型参数的基类，否则 `ValueType`（struct）或 `object`。`Interfaces` 是接口约束和约束到的类型参数的接口。所以成员查找、转换、`AllInterfaces` 不用为类型参数另写一套。
  - `AllowsNullableArgument`（源码的：没有排除 null 的约束）和 `MayBeNull`（源码的类型参数才有：值可能是 null）。
- **泛型类型**：第 1 遍和类型一起声明类型参数（`DeclareTypeParameters`，查 NYX2142），第 3 遍先绑定所有类型的约束（`DeclareConstraints`，C# 的规则，NYX2144，环在 `BreakConstraintCycles` 断开），再绑定冒号后面的类型。`Pool<Slime>` 是 `ConstructedNamedTypeSymbol`，成员是代进了类型实参的，同 .NET 的泛型类型。泛型函数的类型参数在第 4 遍和签名一起声明，约束绑完才绑参数和返回类型。
- **写出的类型满足约束**：`ImportScope` 构造泛型类型时交给 `BinderContext.CheckConstraints`，查 `Constraints.Problem` 和 `NullableArgumentProblem`（NYX2112）。声明里写出的类型（冒号后面、约束里、成员的签名）先排队，第 4 遍声明完全部成员再查（`MembersDeclared`）：`new()` 要看类型实参的 `init`，`unmanaged` 要看它的字段。函数体里的当场查。
- **`T?`**（ADR-0031 决策 1）：`ImportScope.BindType` 碰到既不是值类型也不是引用类型的类型参数的 `T?` 报 NYX2143。
- **名字**（ADR-0053 决策 3）：只有别的元数的同名类型时（`Pool` 只有 `Pool<T>`），类型位置和 `BindName` 都报 NYX2141，在类型自己里面建议 `Pool<T>`。`T.Name`（C# 11 的静态抽象成员）报 NYX2001。
- **函数体里 T 的值**：
  - 成员按 `BaseType` 和 `Interfaces` 找（`LookupMembers` 对类型参数也加上接口）。
  - 可能是 null 的 T（`MayBeNull`）的值用成员前要检查（ADR-0031）：`BindMemberAccess` 报 NYX2057，除非是检查过的局部变量或参数、`?.` 前面的值或 `new T()`（`IsCheckedNotNull`）。检查不改变类型，所以流状态里记下“这个变量对应它自己的类型”表示检查过（`Narrow`：别的变量和声明的类型一样时是删掉）。汇合、循环、赋值照旧处理这一项。
  - `==` / `!=`（ADR-0053 决策 1）：一边是类型参数（或它的 `T?`）、另一边能隐式转换过去时，绑成 `BoundTypeParameterEquality`（`ResolveTypeParameterEquality`），比较的类型是那一边的类型，另一边可能是 null 时取 `T?`。放在引用类型的 `==` 之前，所以 `T: class` 也是 .NET 的相等。
  - `new T()`（ADR-0053 决策 2）：有 `new()` 约束、不带实参时绑成 `BoundTypeParameterCreation`，否则 NYX2041。`Constraints.CanCreateWithoutArguments` 对类型实参按“Nyxel 能写 `new X()`”查：类型参数要有 `new()`，Nyxel 的 struct 要有不带参数的公开 `init`（自动有的也算），enum 和 `T?` 不行。
  - 转换：T 转成它的基类、接口、`object` 和约束到的类型参数；知道是引用类型时是引用转换，否则是装箱（同 Roslyn 的分类）。
  - 能不能改（ADR-0052 决策 5）：不知道是引用类型的 T 按 struct 查（`MayBeStruct`）。`var self` 的接口函数在任何类型实参下都查（`MethodSymbol.ChangesSelf` 看定义，代进了类型实参的成员也认），.NET 接口的函数在不用返回值时查（`CheckUnusedCall`）。
- **重写和实现泛型函数**（ADR-0053 决策 4）：`SameParameterTypes` 按位置把对方的类型参数换成自己的再比；`SignatureProblem` 先查 `TypeParameterProblem`（个数、名字、约束的词和类型，约束的类型同样换过再比），再比参数和返回类型。消息里的写法由 `TypeParameterListText` 写出类型参数和约束。
- **程序入口**：泛型类型里的、自己有类型参数的 `Main` 报 NYX2145。
- **降级**见 lowering.md“Nyxel 自己声明的泛型”。
- 测试：`GenericDeclarationTests`（声明、写出的类型、重写和实现、函数体）；新程序 Programs/GenericTypes.nyxel。

### Nyxel 自己声明的扩展（2026-12-01，ADR-0014、ADR-0031、ADR-0032、ADR-0054）

`extension` 块。代码在 `Declarer.Extensions.cs`、`Symbols/ExtensionSymbols.cs`，调用复用“扩展”一节的 `MethodBinder.Extensions.cs`。

- **块当作类型声明**：块是一个 `SourceNamedTypeSymbol`（`IsExtension`，语法是 `ExtensionDeclarationSyntax`），不进命名空间的类型表（Nyxel 里没有名字），记在 `NamespaceSymbol.SourceExtensions` 和 `DeclaredProgram.Extensions` 里。这样成员的声明（`DeclareMembers`、`DeclareFunction`、`DeclareProperty`）、函数体的绑定（`MethodBinder`）、降级（`LowerMethod`、`LowerProperty`）都照类型的走，只在几处看 `IsExtension`：
  - 第 1 遍声明块和类型参数；块上只能写 `public`（NYX2117）。
  - 第 3 遍和类型的约束一起绑定块的约束，再绑定 `extension` 后面的类型（`ExtendedType`，`self` 的类型，`SelfType`）。没写 `<T>`、类型里又有像类型参数的名字（`T`、`TKey`）而且找不到时报 NYX2151，给出 `extension<T> List<T>` 的写法（ADR-0031 后果）。`public extension` 的类型（含类型实参）要 `public`（NYX2150，`IsVisibleEverywhere`）。由类型定出 C# 的类名（`ExtensionClassName`），也是块的 `Name`。
  - 第 4 遍：字段、`init`、事件、存值的属性报 NYX2146；`protected` 和继承相关的修饰符报 NYX2117；`var self` 要被扩展的类型是值类型（`IsValueType`，含 `T: struct`、`int?`、enum），否则 NYX2147；struct（或可能是 struct 的 T）的实例属性带 `set` 报 NYX2001。不加自动的 `init`；名字在块里不查，交给下一步。
- **名字**（`CheckExtensions`，第 4 遍之后）：按（命名空间，C# 类名）分组，也就是 ADR-0054 决策 2 的“同一个类型”。组里按声明顺序走所有块的函数和属性：同名报 NYX2148（另一个在别的文件时消息写文件名）；和被扩展类型看得见的成员同名报 NYX2125（`MemberOfExtended`：类型、基类型、接口、接口的 `object`、值类型 `T?` 的 `Nullable<T>`，`public` 的、不是嵌套类型的）；类名是某个 Nyxel enum 放函数的那个类时，和这个 enum 的成员同名（私有的也算，C# 那边撞名）也报 NYX2125。Nyxel 的类型和这些类同名报 NYX2149，enum 的类也查。
- **调用方看到的成员**：每个通过检查的成员，按 C# 为它生成的静态方法再建一个符号（`SourceExtensionMethodSymbol`）：名字同函数（访问器是 `get_X` / `set_X`），`ContainingType` 是块，类型参数是块的加函数自己的，有 `self` 的第一个参数是接收者（`ExtensionReceiverParameterSymbol`，`var self` 是 `ref`）。实例函数就是扩展方法（`IsExtensionMethod`），属性和静态函数是 `ExtensionBlockMember`（属性是 `ExtensionPropertySymbol`，可见性取 Nyxel 声明的）。这正是读元数据时 C# 14 块的样子，所以按层找、重载决议、推断、接收者的转换、`?.`、`ref` 接收者的检查、降级全都照旧。
  - `ExtensionMethodLayers` / `BlockMemberLayers` 每层再加上命名空间里 Nyxel 的块的成员，看不见的（别的块的私有成员，`IsAccessibleHere` 看块）不算。
  - 名字后面写出的类型实参（`list.Map<string>(f)`）只是函数自己的，块的由接收者推出（`WithTypeArguments`），同 C# 14；连块的一起写报 NYX2113。
  - `ref` 接收者的诊断说“`var self` 函数”（`CheckRefReceiver`）。找不到成员时，别的命名空间里有接得住这个值的 `public` 成员就报 NYX2115，给出 `import`（`BinderContext.SourceExtensions`）。
- **函数体**：`self` 绑成 `BoundSelf`，类型是被扩展的类型，带着块（`Extension`）：流状态里块代表 `self`，`if self == null { return }` 之后收窄，同参数（`Narrowable`）。`self` 函数和 `get` 的 `IsReadOnly` 在块里也成立，所以 struct 的 `self` 不能改（NYX2081）；`var self` 的 `self` 是 `ref`，不能进 lambda（NYX2108，C# 的 CS1628），只写 `self` 的可以（C# 那边是按值传的参数）。块不是被扩展的类型，所以私有、`protected` 成员照常报 NYX2044（ADR-0014“只能访问公开成员”）。不带接收者写了块的成员时，NYX2003 给出 `self.F` 或 `Vector3.F`。
- **降级**见 lowering.md“Nyxel 自己声明的扩展”。
- 测试：`ExtensionDeclarationTests`（块和成员的声明、名字、函数体、调用，另有一个测试把 `public extension` 编成程序集、让 C# 代码调用）；新程序 Programs/ExtensionBlocks.nyxel。

### 命名 init 和调用别的 init（2026-12-02，ADR-0008、ADR-0013、ADR-0027）

`init FromPolar(...)`、`new Point.FromPolar(...)`、`init self(...)`、`init self.名字(...)`、`init super.名字(...)`。代码在 `Declarer.DeclareMembers`、`MethodBinder.Calls.cs`（`BindCreated`、`BindObjectCreation`）、`MethodBinder.Inheritance.cs`（`BindInitStatement`）、`NyxelCompilation.CheckInitCycles`。

- **符号**：命名 init 是 `MethodKind.Constructor` 的 `SourceMethodSymbol`，名字是它自己的（不是 `.ctor`），`MethodSymbol.IsNamedInit` 认它。所以按 `.ctor` 找构造函数的地方（`new 类型(...)`、`init super(...)`、`CheckBaseInit`、`new()` 约束的 `CanCreateWithoutArguments`）都不会碰到它；按 `Constructor` 判断“在 init 里”的地方（给 `let` 字段和只读属性赋值、struct 的 `self` 能改、确定赋值）对它照样成立。
- **声明**（第 4 遍）：命名 init 和别的成员共用名字（`CheckName`，重名 NYX2033），C# 那边它是同名的静态方法。不带名字的最多一个（NYX2033）。声明了任何 init 就没有自动的 `init`，没有初始值的字段要每个 init 都赋值，命名的也算。
- **不继承**（ADR-0027）：`LookupMembers` 不返回命名 init，`new 类型.名字(...)` 只在这个类型自己的成员里找（`NamedInit(type, name, inherited: false)`）。子类可以有和基类同名的命名 init；别的成员和基类的命名 init 同名、命名 init 和基类的别的成员同名报 NYX2125（`CheckNameAgainstBaseTypes` 现在也查命名 init，跳过基类的命名 init）。
- **`new 类型.名字(...)`**（`BindCreated`）：`.` 左边是类型、右边不是嵌套类型时，找这个类型的命名 init；没有报 NYX2152，只有基类有时说明不继承并给出声明的写法，是静态函数时提示去掉 `new`。之后同 `new 类型(...)`：abstract 的类报 NYX2041，按实参只在这一个 init 上做决议。类型的 init 都有名字时 `new 类型(...)` 报 NYX2152，给出命名的写法。
- **没写 `new`**：`Point.FromPolar(...)` 和类型里不带接收者的 `FromPolar(...)` 找不到成员时，看有没有这个名字的命名 init（含基类的），有就报 NYX2153。
- **`new` 和可见性**（`CheckCreatable`）：`private init` 只有类型自己能 `new`，`protected init` 也是：子类用 `init super(...)` 构造基类部分，C# 不让子类拿 protected 的构造函数 `new` 一个完整的值（CS0122）。命名的、不带名字的都按这条。`init super...` 照旧按 `CheckAccessible`，protected 的子类能用。
- **`init self(...)`、`init self.名字(...)`**（`BindInitStatement`）：同 `init super`，只能是第一句（NYX2136）、实参里不能用 `self` 和 `super`（NYX2137）；在本类型的不带名字的 init 或这个名字的命名 init 里决议，class 和 struct 都能写。找不到报 NYX2152（类型的 init 都有名字时给出 `init self.名字(...)`）。`init super.名字(...)` 在基类型的命名 init 里找，只有更上层的基类有时说明不继承。绑成 `BoundInitCall`，`IsDelegation` 区分 `self` 和 `super`。
- **委托了的 init**：不再调用基类的 init（`CheckBaseInit` 看到 `init` 语句就不查），字段的赋值也不查（`InitAnalysis.Check`）：字段由被委托的 init 赋值。之后照样能给 `let` 字段赋值，同 C#。
- **成环**（`CheckInitCycles`，绑完所有函数体以后）：沿 `init self` 走，回到自己的 init 报 NYX2154，圈上每个 init 各报一次，消息列出这一圈；自己调自己也算。只是走进别的圈的不报。同 C# 的 CS0516、CS0768。
- **降级**见 lowering.md“命名 init”。
- 测试：`InitTests`（声明、创建、`init self`、`init super.名字`、消息，另有一个测试让 C# 代码调用编出的程序集里的命名 init）；新程序 Programs/NamedInits.nyxel。

### init 里字段的赋值（2026-12-22，ADR-0008、ADR-0044、ADR-0056）

`InitAnalysis.Check`，绑完一个 `init` 的函数体以后调用。按执行顺序走一遍绑定树，带着“到这里赋过值的成员”的集合，一趟查两件事：每条路径都给没有初始值的字段和自动属性赋过值（NYX2050），赋完之前怎么用 `self`（NYX2155 到 NYX2157）。

- **集合怎么变**：Nyxel 的赋值是语句，表达式不会改变集合，所以 `Run`（语句）返回执行完以后的集合，走不到结尾时是 null；`Visit`（表达式）只查不改。`if`、`match` 的分支取交集；循环体可能一次都不执行，循环之后用进入时的集合。`return`（含 `x ?? return`、`match` 分支里的）记下那一刻的集合，和函数体结尾的一起查 NYX2050。
- **`self.名字`**：字段、自动属性看在不在集合里；别的函数、属性、索引器看是不是本类声明的（`ContainingType`），继承来的不查。本类重写的函数，绑定得到的就是本类的那个。`self as 本类型` 是恒等转换，当 `self` 看。
- **单独的 `self`**：class 不查，struct 报 NYX2157。扩展函数、扩展属性的接收者是一个普通的值，也落在这里。
- **lambda**：用创建它时的集合走函数体，里面赋的值不带出来；调用自己的函数不查（`_inLambda`）。struct 的 lambda 不能用 `self`（NYX2108）。
- **一个原因只报一次**：`init` 从头到尾没赋过值的成员只报 NYX2050，不参与后面的检查，字段名拼错时也就不会在每个 `self.Run()` 上再报；同一个成员的 NYX2155 只报最先的一处。
- `init super(...)`、`init self(...)` 的实参不走：里面用 `self` 已经报了 NYX2137。
- 事件（还没做）：没人订阅的事件不是没赋值的字段，`self.Died += ...` 不用等；`emit self.Died()` 会马上执行别人的代码，但那是交出去的 `self`，同样不查。
- 测试：`InitOrderTests`；新程序 Programs/InitOrder.nyxel（赋完之前能写的几种，和基类的 `init` 调用重写的函数时看到的值）。

### 全零的值（2026-12-22，ADR-0057）

`ZeroValues`（`BinderContext.Zeros`）：一个类型的全零是不是它允许的值。`Problem(type)` 合法时是 null，不合法时是写进消息的理由，指出是哪个字段（`'s.Name' would be null`）。

- **Nyxel 的 struct**：先看存的每个成员（`Declarer.StoredMembers`，代进类型实参），再看全零会跳过什么（`Skipped`，和类型实参无关，每个 struct 算一次）。`init` 的函数体用试绑定得到（`BinderContext.Trial`，诊断不报；正式绑定可能在后面），每条语句都是把参数或零存进成员的 `BoundAssignment` 才算“只存参数”（`StoresItsParameters`）。初始值取 `ConstantEvaluator.Initializer`。
  - 转换只认零还是零的：数字之间、数字和 enum、`Slime?` 到 `Enemy?`。`int` 到 `int?`、`Enemy` 到 `Enemy?` 得到的不是 null，不算。`-0.0` 的位不是全零，不算。
  - 问到一半又问自己（`init` 或初始值里 `new array<S>(1)`）：答不合法，这样的 `init` 本来就不只是存参数。`init` 里有错误时当合法，错误在那里报过了。
- **C# 的 struct**：`MetadataNamedTypeSymbol.StoredTypeArguments` 列出字段里直接存着的 T（`KeyValuePair` 的 `key`、`value`），私有的也算：Roslyn 读元数据时总是读 struct 的私有字段。`T[]`、`ref T` 是引用，不算。
- **用在哪**：`new array<T>(n)`（NYX2064、NYX2085）、`new S()`（NYX2159）、`new()` 约束（`Constraints.CanCreateWithoutArguments`）、.NET 的函数和属性（NYX2158，`MethodBinder.Zeros.cs`）。
- **NYX2158** 看原始定义的签名：返回类型里没约束的 `T?`（`DefaultsIn`，包在别的泛型类型、数组里也算，函数类型除外），函数类型的参数里的也算。T 的实参是值类型或不知道是不是 class 的类型参数时问 `Problem`。Nyxel 自己的签名写不出没约束的 `T?`，不用查。`_noZerosFrom` 按名字列出签名一样、但对值类型抛异常的函数，`ZeroValueTests` 真的调用它们来核对。
- 测试：`ZeroValueTests`；新程序 Programs/ZeroValues.nyxel。

## 已知限制

和设计不同、或者还没做到的，随实现逐条消失：

- 继承和接口：
  - 实现 .NET 接口里重载了的函数（一个类型里两个同名、不写 `override` 的函数，ADR-0011 的例外）还报 NYX2033；接口的事件、索引器、静态抽象成员报 NYX2001。带 `out` / `ref` 参数的重写和实现随 `ref` 参数一起做。
  - 函数当值（`a.G` 不加括号）时不查 `protected` 经别的值用（CS1540）。
  - 接口函数的 `var self` 编进别的程序集要靠特性，随 M3 读 Nyxel 程序集一起做（ADR-0052 后果）。
  - 重写 `object.Finalize` 到 Roslyn 报 CS0249，按 NYX2053 内部错误出来。

- `match` 取数据时名字和数据项名是同一组、顺序却不同的警告（ADR-0024）：编译器还没有警告。
- 比较和区间之间的覆盖关系不算（`case < 10` 之后的 `case 5` 不报到不了），见上面“覆盖”。
- 元数据的类型只看 public 的；嵌套类型、事件、`params` 的展开形式还不支持。
- 成员和所在的类型同名（`class Point` 里的 `func Point(self)`、`init Point()`）没有查，到 Roslyn 报 CS0542，按 NYX2053 内部错误出来。要报错还是降级时改名，见 STATUS“待决定”。
- C# 那边的类型（M3 之前也包括别的程序集里的 Nyxel 类型）没有命名 init：`init super.名字(...)` 只认本次编译的 Nyxel 基类。
- 扩展：
  - Nyxel 自己的扩展：struct（或可能是 struct 的 T）的扩展属性带 `set` 报 NYX2001（ADR-0054 后果）；扩展里的运算符随运算符一步做；别的块的私有成员按找不到报 NYX2007，不说是私有的；查和被扩展类型同名时看不到 .NET 类型的事件（读元数据时还不读事件）。
  - C# 14 起数组在点前面能转成 `Span<T>` / `ReadOnlySpan<T>`（first-class span），`weights.Contains(0.5)` 选 `MemoryExtensions.Contains`；Nyxel 还没有这种转换，选 `Enumerable.Contains`，同 C# 13，结果一样。随 C# 定义的隐式转换一起做。
  - 扩展函数当值（`let f: func() -> bool = list.Any`，C# 对引用类型的接收者可以）报 NYX2001。
  - C# 14 extension 块：实例函数按 C# 实现它的扩展方法处理，块的类型参数和函数自己的一起推断（C# 14 先由接收者推块的），只在少见的情况下不同；写出类型实参时要连块的一起写（`list.Map<int, string>(f)`，C# 只写函数自己的），只写函数自己的报 NYX2113。泛型块里的泛型静态函数报 NYX2001。块里的运算符、索引器不读。
  - 扩展属性的复合赋值、`??=` 报 NYX2001。
- Nyxel 自己声明的泛型：
  - 实现或重写 .NET 成员时签名里没约束的 `T?`（ADR-0031 决策 1 的例外）还没做，报 NYX2143：泛型类型实现不了 `IComparer<T>` 这样的接口。
  - 类型参数的静态成员（C# 11 的静态抽象成员，`T.Zero`）报 NYX2001，随接口的静态成员一起做（ADR-0052 决策 4）。
  - 接口的实现在泛型基类里时（`class B : A<int>`，`A<T>` 里的函数实现了 `B` 的接口），按 .NET 基类的函数只查可见性和参数类型，不查照抄的写法和默认值。
  - 检查过的 T 的值赋给别的变量后，那个变量不算检查过，要再查一次。
  - struct 经 Nyxel 的泛型 struct 装着自己（`struct S { let p: Pair<S, int> }`）没查出来，到 Roslyn 报 CS0523，按 NYX2053 内部错误出来：`CheckStructLayout` 看泛型 struct 的定义，没有代进类型实参。
- 泛型推断：lambda 传给类型就是类型参数的参数（`M<T>(x: T)`，不是函数类型）时，C# 10 起用 lambda 自己的类型推断，这里推不出（NYX2111）。固定时的隐式转换还不含 C# 定义的隐式转换（随它们一起做）。元组字面量的推断随元组做。
- `unmanaged` 约束对 .NET 的泛型 struct（`KeyValuePair<int, int>`）只看类型实参是不是 unmanaged，不看它的字段。
- `async` lambda、`async func(...)` 类型、带 `ref` / `out` 参数的函数类型、lambda 参数上的 `ref` 和默认值报 NYX2001。enum 的函数、struct 的 `var self` 函数当值也报 NYX2001。
- lambda 用到 `Span<T>` 这类 ref struct 的局部变量：C# 不允许（CS8175），还没有 Nyxel 自己的检查，按 NYX2053 内部错误出来。
- 接口、`object` 的变量收窄成 C# 的 struct 以后（ADR-0055），它没标 `readonly` 的方法和接口的函数对不上时（默认值不同；接口是经协变转换来的，返回类型不同），当作 struct 自己的方法：不用返回值报 NYX2080，用了返回值就在副本上调用（ADR-0032 决策 3）。
- `init` 里交出去的 `self` 在构造期间就被用到、基类的 `init` 调用子类重写的函数，仍会读到没赋值的字段，不报（ADR-0056 后果）。
- 全零的值（ADR-0057）：
  - 决策 3（`TryGetValue` 返回 `false` 时不能读 `out` 的值）随 `out` 参数一起做。
  - .NET 的 `[MaybeNull] T`（`AsyncLocal<T>.Value`、`ThreadLocal<T>.Value`）没当成 `T?`，T 是 class 时也一样，见下一条。
  - 别的程序集里的 Nyxel struct 当 C# 的 struct，全零算合法，随 M3 读 Nyxel 程序集一起做。
- C# 的 `[NotNullWhen]` 这类特性不读：`if string.IsNullOrEmpty(s) { return }` 之后 `s` 仍是 `string?`。收窄只来自 ADR 列的几种写法。
- 带数据的 enum 里，case 名和它自己的数据项同名（`case Score(Score: int)`）、和 union 的成员同名（`Value`、`HasValue`、`TryGetValue`），或者 enum 自己的成员叫这些名字时，生成的 C# 编不过（C# 的成员不能和所在类型同名），按 NYX2053 内部错误出来。要么改名规则，要么补一条 Nyxel 自己的检查，碰到再定。
- 公开的成员用了 `internal` 的类型（`public func F(e: Element)`，`Element` 没写 `public`）还没有检查，到 Roslyn 报 CS0051，按 NYX2053 内部错误出来。
- struct 的 `==` 还不能用（NYX2021）：ADR-0030 的“struct 比内容”要编译器生成 `Equals` / `GetHashCode` / `==`，随运算符一步做。`self = 新值`（在 `var self` 函数里整个换掉）照旧报 NYX2028。

## 写设计时定下的语言规则

第一条线会碰到、前几轮还没定的两条，和用户讨论后定在 ADR-0036：

- **程序入口**：输出可执行程序时，从任意一个类型里的 `static func Main` 开始执行，同 C#（定这条时写成“没有 `self` 的 `Main`”，ADR-0039 后要写 `static`）。在第 4 遍找：没有、两个以上、签名不对都报错。
- **同名**：一个函数里一个名字只指一个变量，lambda 也不例外。块的 Binder 声明名字时，沿着作用域链查到函数为止（包括外层函数，lambda 嵌在里面时），看得见的局部变量和参数里有同名的就报错。局部变量从声明处开始可见。

以后实现时再碰到 ADR 没覆盖的语义问题，同样先停下来讨论。

## 备选方案

- **不做类型检查，翻译成 C# 后交给 Roslyn 查**：ADR-0004 已经不选。C# 没有的规则查不出来，字面量按期望的类型定型这种写法翻译之前就要知道类型，报错是 C# 的术语。
- **调用 .NET 的成员时，把问题翻译成一小段 C# 去问 Roslyn**（Roslyn 的试探性绑定 `GetSpeculativeSymbolInfo`）：省掉自己实现重载决议和类型推断。不选的理由：
  - Roslyn 要在一段 C# 代码的上下文里回答，这段代码里要能看到 Nyxel 声明的类型，等于先给所有 Nyxel 声明生成 C# 的签名。
  - lambda 的推断和函数体的绑定交织在一起：要推 `Where(func(s) = ...)` 的类型，Roslyn 得绑定 lambda 的体，可体是 Nyxel 代码。
  - Nyxel 的字面量定型、收窄和 C# 不同，传给 Roslyn 的问题要先换成 C# 的说法，答案再换回来；失败时的报错是 C# 的消息，要翻译。
  - Roslyn 仍然用作对照测试的标准答案。
- **先给 Nyxel 的声明生成 C# 的签名，所有符号都用 Roslyn 的**：一套符号，重载决议和类型推断都能交给 Roslyn。不选的理由：Nyxel 有、C# 没有的概念（带数据的 enum、`let` 字段、`var self`、命名 `init`）在 Roslyn 的符号上看不出来，要另配一张对照表；生成签名本身就要先解析类型名，而解析规则（ADR-0033）和 C# 不同；每次编辑都要重新生成。
- **一开始就按需绑定**（Roslyn 的做法，适合语言服务器）：分遍更容易理解和测试，第一条线也用不到；符号建好后不可变，以后改成按需算不用推翻（见“分几遍”）。
- **把类型和符号直接记在语法树的节点上**，不另建绑定树：少一套类，但语法树要变成可变的，语言服务器没法在编辑之间复用；隐含的转换、收窄也没有地方写明。
