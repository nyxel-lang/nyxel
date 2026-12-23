# 路线图

完成一项就勾选；里程碑内顺序可调，里程碑之间尽量不跳。当前状态看 [STATUS.md](STATUS.md)，历史日志在 [progress/](progress/)。

M3 以后是草案，随 M1 的语法讨论细化。

## M0 仓库骨架（2026-10-02 完成）

- [x] 目录结构、Nyxel.slnx、Directory.Build.props / Directory.Packages.props、global.json（.NET 10）
- [x] 五个产品项目（Compiler / Runtime / Host / Sdk / Cli）可编译，`nyxel --version`
- [x] tools/build.cmd 一键构建 + 测试 + 打包；GitHub Actions CI（ubuntu + windows，含 format 检查）
- [x] LICENSE / NOTICE（Apache-2.0）、README（含发音）、CONTRIBUTING、CHANGELOG、Issue / PR 模板
- [x] 文档体系：CLAUDE.md（2026-10-15 起内容在 AGENTS.md）、STATUS / roadmap / progress / decisions / design；ADR-0001 到 ADR-0003
- [x] tools/vscode-nyxel：.nyxel 文件关联（声明式扩展，语法高亮等语法定了再填）
- [x] git：master + dev 分支（2026-10-05 master 改名 main，推到 GitHub nyxel-lang/nyxel）

## M1 语言基础设计 + 语法分析

每一项设计决定都和用户讨论，定了写 ADR。

- [x] 编译模型：自研前端 + 翻译成 C# 交给 Roslyn（ADR-0004）
- [x] 语法总体风格：现代花括号系（ADR-0005）
- [x] 技术验证（ADR-0004）：手写带 `#line` 的 C# → 进程内 Roslyn → dll + pdb，序列点、异常堆栈、诊断都指向 .nyxel（RoslynLineMappingTests，规则见 design/debug-mapping.md）；真实调试器停断点并入 M2 验收
- [x] 核心语法逐项定稿：声明与类型标注、可变性、函数、控制流与表达式、空值、类型定义（class / struct / 枚举 / 联合）、模式匹配、泛型、命名空间与导入、命名约定、注释与文档注释（ADR-0006 到 0017，十三轮讨论；剩下的细节记在 language-reference 各节的“待定”里）
- [x] docs/design/language-reference.md 初稿 + samples/ 下的示例脚本（八个文件）
- [x] 词法分析（Lexer）、语法分析（Parser）、语法树、诊断（带错误码和位置）：design/syntax-tree.md、design/diagnostics.md；实现时碰到的细节定在 ADR-0019（四项）、ADR-0020（七项）
- [ ] language-reference 各节末尾的“待定”逐轮讨论（写 samples 或实现时碰到再讨论，可以和 M2 交错进行）：元组与遍历（ADR-0021）、区间与集合（ADR-0022）、空值细节（ADR-0023）、枚举（ADR-0024）；用户提议的 `eval` 块和 `->` 分支（ADR-0025）；language-reference 整体 review 收紧的几处（ADR-0026）；类型成员第一批：创建时设置成员 `with`、`init super(...)`（ADR-0027）；第二批：索引器、enum 的成员和接口、不加 `field` 和事件访问器（ADR-0029）；第三批：运算符 `operator +`、struct 的 `==` 比内容、转换 `operator as`（ADR-0030）；泛型的 `T?` 和 `notnull`、元素是 T 的数组、不声明协变逆变、泛型扩展（ADR-0031）；struct 的副本范围、`var self` 扩展、C# 没标 `readonly` 的方法（ADR-0032）；导入：同名类型、命名空间别名 `under`、没有静态导入（ADR-0033）；协程与资源：`await all` / `await any`、句柄 `Coroutine`、`await using` / `await for`、事件处理函数的异常（ADR-0034）；约定：文档注释的参数和链接、缩略词、插值不跨行（ADR-0035）；M2 实现时定的：程序入口和同名（ADR-0036）、调用里的字面量（ADR-0037）；整体 review 第一批：整数字面量相除、`static let` 常量（ADR-0038）；第二批：`static func`、`struct enum` / `class enum` 写明（ADR-0039）；第三批：`init` 默认公开、判断 case 一律 `is`、case 的值不能重复（ADR-0040）；M2 实现空值时定的：赋值后收窄、`int?` 只有 `==` 提升、没有成员、多余的 null 检查是警告、没标注的程序集只管最外层（ADR-0041）；整体 review 第四批：整数相除不隐式变浮点、被 lambda 捕获的 `var` 不收窄、局部变量必须有初始值、`public init` 是错误（ADR-0042）；用户提出的当值用的 `if` 改写成 `if c then a else b`、`try` 去掉第一个箭头（ADR-0043）；实现属性和 struct 时定的：自动属性的值同字段、属性必须有 `get`、struct 上给属性赋值算“改”（ADR-0044）；实现 enum 时定的：case 名写在 `==` 哪边都报错、enum 能比大小不能做算术、enum 里能写 `static let`（ADR-0045）；带数据的 enum 在 C# 那边：`class enum` 是 closed 的 record 层次、`struct enum` 是 union、`ToString` 同创建时的写法、不带数据的 case 不写 `new`、数据项不能写默认值（ADR-0046）；.NET 版本分工具链和脚本两处定，生成的 C# 用 C# 15（ADR-0047）；实现 `match` 时定的：到不了的分支是错误、`bool` 列全就够、case 只写名字、取出的数据是 `let`、当值用时的类型、匹配过 null 的分支之后收窄（ADR-0048）；实现 lambda 时定的：调用 `func(...)` 类型的值只按位置传实参（ADR-0049）；实现泛型推断时定的：lambda 写出的类型和函数类型完全一样，`?` 也算（ADR-0050）；实现扩展方法时定的：`T?` 的接收者、自己的成员和扩展谁先、接收者不做数值转换、字面量第 1 步允许引用转换和装箱（ADR-0051）；实现继承和接口时定的：重写照抄参数名和默认值、返回类型可以去掉 `?`、不能和基类的成员同名、接口里先不写的三种、接口函数的 `var self`（ADR-0052）；实现泛型类型和函数时定的：T 的值的 `==` 按 `Equals`、`new()` 要能写 `new X()`、静态成员写全 `Pool<T>`、类型参数不能和外层同名、重写泛型函数照抄类型参数（ADR-0053）；实现扩展声明时定的：块上的 `public`、块之间不能重名、不能和被扩展类型的成员同名、什么类型都能扩展（ADR-0054）；接口、`object` 的变量收窄成 struct 以后哪些作用在原来的对象上（ADR-0055）；`init` 里字段全部赋值之前能怎么用 `self`（ADR-0056）；全零的值（ADR-0057）
- [x] VSCode 语法高亮（TextMate 语法，覆盖已定的全部关键字；`tools/vscode-dev.cmd` 试用）。关键字表和 Lexer 的一致性有测试
- [x] 高亮的分词快照测试：VSCode 的 TextMate 引擎给 samples 和 tools/vscode-nyxel/test/cases 分词，和 test/snapshots 比对；CI 的 highlighting job 和 `--test` 都会跑
- [x] 验收：samples/ 全部能解析，语法树能打印出来（`nyxel parse --tree`，快照测试）；故意写错的样例给出准确位置和可读的错误（ParserErrorTests）

## M2 语义分析与代码生成

架构见 [design/architecture-overview.md](design/architecture-overview.md)。

- [ ] Binder：名字解析、类型检查；.NET 类型信息经 Roslyn 符号模型读取（设计见 design/semantic-analysis.md）。第一条线已打通（2026-10-31），接着逐步加宽
- [ ] 警告：命名检查（ADR-0006，含缩略词，ADR-0035）、文档注释的检查（参数名、链接、`- Throws` 的类型，ADR-0035）、对不会是 null 的引用类型做 null 检查（ADR-0041）、解构和取 case 数据时名字顺序反了（ADR-0021、ADR-0024）
- [ ] 降级：绑定树 → C#，`#line` 跨度映射（design/lowering.md）。第一条线的写法都有了，随 Binder 加宽
- [x] 后端：进程内 Roslyn 编译出 dll + pdb（嵌入 .nyxel）；Roslyn 诊断映射回 .nyxel 并按内部错误报出（NYX2053）
- [x] CLI：`nyxel build [--exe] [--emit-cs]` / `nyxel run`
- [x] 快照测试：.nyxel → 生成的 C# 逐字比较（tests/Nyxel.Compiler.Tests/Programs/*.g.cs）
- [x] 验收：hello world 和几个算法小程序能跑（Programs/ 的五个）、断点能停在 .nyxel 源码行上（2026-11-02 在 VSCode 里验证，design/debug-mapping.md“在调试器里”）

## M3 类型系统与 .NET 互操作（草案）

- [ ] class / struct / 接口 / 泛型 / 空值安全 / 模式匹配完整
- [ ] 调用任意 C# 库；C# 调用 Nyxel 编出的程序集，文档注释转成 XML 文档文件（ADR-0035）
- [ ] Nyxel.Sdk：`.nyxelproj` 用 `dotnet build` 构建
- [ ] Release 版：现在只产出调试版，.NET 不优化这样的程序集。CLI 加选项（怎么写到时候定），默认还是调试版；Nyxel.Sdk 跟着 `dotnet build -c Release`。要确认 Release 版的 pdb 和异常堆栈还指得到 .nyxel，以后量性能用 Release 版
- 待定（启动时列出的问题）：特性（attribute）的细节（写在声明前面、用方括号已定，ADR-0058；能写在哪、目标、参数、要不要单独占一行、怎么声明自己的，含用特性标明 struct 的全零合法，ADR-0057），取类型对象和成员名字的写法（C# 的 `typeof` / `nameof`，ADR-0042 决策 7）；实现返回 `Task` / `ValueTask` 的 .NET 成员（language-reference“协程”的待定）；源生成器能否作用于 Nyxel 代码；反射、动态调用；是否允许 `unsafe` / P/Invoke

## M4 游戏脚本特性与宿主（草案）

- [ ] 游戏控制层的语言特性（协程 / 等待、状态机、事件等，具体哪些在 M1 讨论）。已定：协程（ADR-0016、ADR-0034）、事件（ADR-0017、ADR-0034），状态机不加语法。要实现 Nyxel.Runtime 的调度器、`Coroutine`、`Wait`、`await all` / `await any` 的子协程、生命周期接口、事件订阅的自动移除、处理函数异常的日志和热重载清理
- [ ] Nyxel.Host：可卸载 AssemblyLoadContext 加载、热重载、进程内编译
- [ ] 项目文件 `.nyxelproj` 的格式；里面要有按程序集的“当作非空”开关，给没有可空标注的老库和引擎绑定用（ADR-0040 决策 4，不改 ADR-0009 的规则）；脚本面向的 .NET 版本由项目选，编译时引用那个版本的引用程序集，不再拿编译器自己运行的 .NET（ADR-0047）
- [ ] 验收：在一个 native 引擎里跑 Nyxel 脚本（候选：EnginePlayground）
- [ ] 用户文档 host-integration.md：引擎怎么嵌入 Nyxel（加载、调度器、生命周期接口、热重载）
- 待定（启动时列出的问题）：支持哪些运行时（CoreCLR 之外的 Mono、NativeAOT，脚本能否 AOT 编译）；热重载的状态迁移、和引擎主循环的同步；和组件系统 / ECS 怎么配合；序列化；确定性；沙箱与安全；性能预算

## M5 工具链（草案）

- [ ] nyxelfmt 格式化器
- [ ] nyxel-lsp：诊断、补全、跳转、悬停
- [ ] 调试：VSCode 里断点、单步、看变量；热重载时的调试体验
- [ ] VSCode 扩展：TypeScript 客户端接 nyxel-lsp；常见脚本模式的代码片段（snippets）
- 待定：`nyxelc` 是独立可执行文件还是 `nyxel build` 的别名（ADR-0001 后果）

## M6 发布（草案）

- [ ] NuGet 包、dotnet tool、VSCode Marketplace / Open VSX
- [ ] 发布流水线：打 tag 时发布 NuGet 包的 release.yml，CLI 作为 dotnet tool 发布。包只从 CI 打（`ContinuousIntegrationBuild` 去掉本机路径），版本号要高于 0.0.1（已被占位包用掉）
- [ ] 文档站（`nyxel-lang.dev`）：getting-started、语言参考对外版、host-integration

## 公开仓库前

名字、域名、包名的占位和品牌设想见 [brand.md](brand.md)。没勾的几项都要用户本人去做，什么时候做由用户定。

- [x] CODE_OF_CONDUCT.md（Contributor Covenant 2.1 原文）、SECURITY.md，联系邮箱 nyxel@nyxel-lang.dev（Cloudflare Email Routing 转发到项目的 hotmail 邮箱）
- [ ] 正式商标检索：中国第 9 / 41 / 42 类，USPTO / EUIPO / WIPO（brand.md“检索记录”）
- [ ] 商标使用政策；CLA 可选
- [ ] Nyxel 命名与发音 RFC
- [x] README 徽章：CI（GitHub Actions 自带）、License、.NET（shields.io 静态徽章）
- [x] 仓库描述和 Topics（GitHub 仓库主页 About 栏，用户自己填的）
- [x] 删掉 GitHub 仓库重建再推 main（2026-10-05）：旧仓库的 Activity 记着 force push，旧提交按哈希还能打开。重建后 Activity 只有一条 branch_creation，旧提交查不到；描述和 Topics 重新填了
- [x] 2026-10-05 转 Public；Settings → Advanced Security 打开了 Private vulnerability reporting（只有公开仓库才显示这一项）；main 加了 ruleset，禁止 force push 和删除
- [ ] README 快速开始、最小示例、官方发音音频
- [x] GitHub Discussions、Reported content（允许举报不当内容）已打开（2026-10-05）
- [ ] 其他社区渠道（Discord 等）
