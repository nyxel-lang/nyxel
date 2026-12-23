# 构建、运行与验证

怎么构建、跑测试、用命令行编译运行 .nyxel、更新快照、试用 VSCode 扩展、写临时探针。流程规则（什么时候提交、收工前做什么、整理合并）在仓库根的 AGENTS.md，这里只讲操作。脚本清单见 [tools/README.md](../tools/README.md)。

命令按 Git Bash 写，从仓库根目录运行。

## 构建和测试

- 一键：`cmd //c 'tools\build.cmd --test'`。构建 Nyxel.slnx、跑全部测试，再跑高亮快照（tools/vscode-nyxel 的 `npm test`，要 node；没装 npm 时跳过并提示），最后是格式检查。`--release` 走 Release，`--pack` 把 NuGet 包输出到 build/packages。
- dotnet 一律用 `"/c/Program Files/dotnet/dotnet.exe"` 全路径：PATH 上的 dotnet 可能是没有 SDK 的纯运行时。build.cmd 自己也是这样找的。
- 格式检查：`"/c/Program Files/dotnet/dotnet.exe" format Nyxel.slnx --verify-no-changes`，和 CI 的一样，`--test` 最后会跑（放在最后，格式不过时测试结果照样先打印出来）。不过时会列出文件和行（`error WHITESPACE` 之类），去掉 `--verify-no-changes` 跑一次就改好，看 diff 再提交。单独跑这一条大约 12 秒。
- 警告即错误（Directory.Build.props 的 `TreatWarningsAsErrors`）。
- 只跑一部分测试（xUnit，按类名或方法名过滤）：`"/c/Program Files/dotnet/dotnet.exe" test tests/Nyxel.Compiler.Tests --filter "FullyQualifiedName~MatchTests"`。
- 本机 dotnet 的输出是中文（跟随 UI 语言）：`dotnet test` 的结果行是“已通过! - 失败: 0，通过: N”，grep 用“通过 / 失败 / 中止”，并看退出码：测试进程崩溃（比如栈溢出）时，结果行照样是“已通过! - 失败: 0”，只是数目少了，另有一行“测试运行已中止”。`--test` 的测试数是 Nyxel.Cli.Tests 加 Nyxel.Compiler.Tests 两个数。
- 构建产物都在 build/（`UseArtifactsOutput`）：build/dotnet/bin/<项目>/debug/（Release 是 release/），NuGet 包在 build/packages。不要在源码树留 bin/obj。
- 临时文件放 build/tmp/：探针、补丁脚本、日志、提交消息（build/tmp/COMMIT_MSG.txt）、整理合并时切状态用的 worktree（build/tmp/wt/）。build/ 根目录只放构建产物。

## 命令行

构建后 CLI 是 build/dotnet/bin/Nyxel.Cli/debug/nyxel.dll，用 `"/c/Program Files/dotnet/dotnet.exe" build/dotnet/bin/Nyxel.Cli/debug/nyxel.dll <命令>` 调：

| 要做的事 | 命令 |
|---|---|
| 冒烟 | `--version` |
| 检查语法 | `parse [--tree] samples/*/*.nyxel`：打印诊断，`--tree` 再打印语法树 |
| 编译并运行 | `run tests/Nyxel.Compiler.Tests/Programs/Fibonacci.nyxel`（程序从 `Main` 开始） |
| 看降级出的 C# | `build --exe --emit-cs <文件>`：打印到标准输出，不写文件 |
| 编译出 dll + pdb | `build [--exe] -o build/tmp/<名字>/<文件>.dll <文件>` |

`build` 不写 `-o` 时 dll 和 pdb 写在第一个源文件旁边，会落进源码树：试验时输出放 build/tmp/ 下。

## 快照

三类快照，有意改变后都用 `NYXEL_UPDATE_SNAPSHOTS=1` 重新生成，看 diff 再提交。

- **语法树**：tests/Nyxel.Compiler.Tests/Syntax/Snapshots，samples/ 里每个文件的语法树（`<目录>.<文件>.nyxel.tree`）。
- **降级出的 C#**：tests/Nyxel.Compiler.Tests/Programs/。每个程序 `X.nyxel` 配期望的输出 `X.out` 和降级出的 C# `X.g.cs`。新加程序时 `.out` 手写（或者用 `nyxel run` 重定向出来，核对每一行，再用 `sed -i 's/\r$//'` 转成 LF：Windows 上输出是 CRLF），`.g.cs` 由更新快照生成。`#line` 里本机的绝对路径换成了文件名；这个目录不参与测试项目的编译。
- 这两类一起重新生成：`NYXEL_UPDATE_SNAPSHOTS=1 "/c/Program Files/dotnet/dotnet.exe" test tests/Nyxel.Compiler.Tests`。
- **高亮**：tools/vscode-nyxel/test/snapshots。VSCode 自己的 TextMate 引擎（vscode-textmate、vscode-oniguruma）给 samples/ 和 tools/vscode-nyxel/test/cases/ 里的每个文件分词，记下每个记号的作用域。改了语法文件或样例后：`(cd tools/vscode-nyxel && NYXEL_UPDATE_SNAPSHOTS=1 npm test)`，第一次先 `npm ci`。样例覆盖不到的写法加进 test/cases/Literals.nyxel。

## VSCode 扩展

- `cmd //c 'tools\vscode-dev.cmd'`：开一个加载了 tools/vscode-nyxel 的新窗口（Extension Development Host）并打开 samples/。会在用户屏幕上弹窗。末尾加 `.` 打开仓库根目录，也可以传别的文件或文件夹。
- 扩展直接从 tools/vscode-nyxel 读取，不安装。改了语法文件后，在那个窗口里运行 “Developer: Reload Window”（Ctrl+R）。
- 在 .nyxel 上打断点调试：步骤见 [design/debug-mapping.md](design/debug-mapping.md)“在调试器里”。

## 临时探针

要确认 C#、Roslyn、.NET 的某个行为时，写一个 .NET 10 的单文件程序跑一下：

- 放在 build/tmp/<名字>/probe.cs，每个探针一个目录：同一目录放两个 .cs 时可能跑成另一个文件。几个探针要同时跑时文件名也要不同：编译产物按文件名放在同一处，同名会互相占用。
- 运行：`"/c/Program Files/dotnet/dotnet.exe" run build/tmp/<名字>/probe.cs`。依赖写 `#:package <包名>` 或 `#:project <路径>`。`#:package` 不写版本：仓库用中央包管理，版本从 Directory.Packages.props 取，写了版本报 NU1008。
- 加一行 `#:property PublishAot=false`：单文件程序默认按 NativeAOT 发布，会拉 ILCompiler 包并因为它的安全公告报 NU1903（警告即错误）。
- 要长期留着的对照（和 C# 相同的语法），写进测试项目，测试项目可以直接引用 Roslyn（见 CSharpLiteralTests）。

## 写脚本时的坑

- .cmd 必须是 CRLF（.gitattributes 已固定），Write 工具写出来是 LF：写完用 `sed -i 's/$/\r/' <file>` 转换，`file <file>` 确认。
- Bash heredoc、python 补丁、`cd` 会留到下一次调用：这几条每次会话都可能碰到，写在 AGENTS.md“工具坑”。
- 各部分自己的坑在对应设计文档：生成 `#line` 的规则、Roslyn 消息跟随 UI 语言在 [design/debug-mapping.md](design/debug-mapping.md)，降级的已知限制在 [design/lowering.md](design/lowering.md)。
