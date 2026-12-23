# AGENTS.md

Nyxel：.NET 10 上的游戏脚本语言，编译成普通 .NET 程序集，由 native 引擎宿主的 CLR 加载。设计优先级见 ADR-0003：读者能正确理解 > Agent 能一次写对 > .NET 互操作 > 性能 > 手写省键。

## 协作

- 语法和语义的决定不由 Agent 自行拍板：先和人讨论，一次讨论几项相关的，用代码样例对比方案；定了写 ADR，写进 language-reference。
- 不涉及语言设计的工程细节（项目结构、测试、内部实现）照常自行决定，回复里说明。
- 维护者本人的协作偏好写在 CLAUDE.local.md（不进仓库，没有就跳过）。

## 每次开工的起点

1. 读 docs/STATUS.md（一屏以内）：现在在哪、下一步、待决定的问题。
2. 对照 docs/roadmap.md 当前里程碑未勾选项，确认要做的事。
3. 动某个部分前读对应的 docs/design/*.md；改语言设计前读相关 ADR。要构建、运行、更新快照时读 docs/verification.md。
4. 只有需要查历史时才打开 docs/progress/M<n>.md，且只读当前里程碑那份。

收工前：

- 覆盖 docs/STATUS.md（不是追加），更新"下一步"。STATUS 只放在哪、下一步和待决定的问题。已知限制和待定项写进对应设计文档，不堆在 STATUS：语言的待定项写进 docs/design/language-reference.md 对应一节末尾的“待定”，实现的缺口写进对应设计文档的“已知限制”，长期事项写进 roadmap 或 ADR 的“后果”。
- 在 docs/progress/M<n>.md 末尾追加一条日期日志：做了什么、坑。新里程碑开始时新建文件。
- 仍然有效的坑或约定提升到本文件、docs/verification.md 或设计文档，日志里的内容不指望再被读。
- 勾选 docs/roadmap.md，跑 `tools\build.cmd --test` 确认全绿。

## 必读

- docs/README.md 文档索引
- docs/design/coding-conventions.md 编码规范、文档语言、提交信息
- docs/decisions/0003-design-goals.md 设计优先级和准则
- docs/verification.md 构建、运行、快照、扩展试用的操作手册（要跑东西时读）

## 硬性约定

- 改决定：ADR 保持最新（ADR-0028）。新一轮讨论照常新建 ADR（`pwsh tools/new-adr.ps1 <slug>`），后果里写明改了哪些旧 ADR。被推翻的旧决定直接改写成现在的规则：所有写过它的 ADR 都改（grep 旧写法，例子也算），原来的做法挪进“备选方案”并写明为什么改掉，文末“修订记录”加一行（日期、改了哪条、讨论在哪个 ADR），状态写“已接受（日期 修订）”。路径、文件名、编号这类引用失效时直接改，不算修订。dev 上还没合并的 ADR 不算定案，推翻时直接改，不写修订记录。
- 警告即错误；`dotnet format Nyxel.slnx --verify-no-changes` 要过（CI 会查，`--test` 也跑）。
- 构建产物统一在 build/（`UseArtifactsOutput`），不要在源码树留 bin/obj。
- Nyxel.Runtime 零第三方依赖、保持 AOT 兼容。
- NuGet 版本只写在 Directory.Packages.props。

## 构建与验证

- 一键：`cmd //c 'tools\build.cmd --test'`（Git Bash 里这样调）：构建、全部测试、高亮快照，最后是和 CI 一样的格式检查。格式不过时跑一次 `dotnet format Nyxel.slnx`，看 diff 再提交。
- 单独跑 CLI（检查语法、编译运行、看降级出的 C#）、更新快照、试用 VSCode 扩展、写临时探针：都在 docs/verification.md，做之前先读。
- 最常踩的几条：
  - dotnet 一律用 `"/c/Program Files/dotnet/dotnet.exe"` 全路径：PATH 上的 dotnet 可能是没有 SDK 的纯运行时。
  - 快照（语法树、降级出的 C#、高亮）有意改变后用 `NYXEL_UPDATE_SNAPSHOTS=1` 重新生成，先看 diff 再提交。Programs/ 新加程序时连期望的输出 `.out` 一起写。
  - 临时脚本、补丁、探针、日志、提交消息都放 build/tmp/，不放 build/ 根目录，更不放源码树。
- 提交（参照 EnginePlayground）：开发都在 `dev` 分支上。每轮改动结束就在 dev 上提交一次（`git add -A` + commit，标题 `wip: <这轮做了什么>`，不要求能编过），方便用户逐次看 diff；提交前看一眼 `git status`。main 只在用户说"整理合并"时动：
  1. 先按"收工前"清单更新文档，CHANGELOG.md 的 Unreleased 补上这批用户看得见的变化（新写法、改掉的写法、编译器和命令行能做的事），`tools\build.cmd --test` 全绿，在 dev 上提交（整理时改的东西也要先进 dev，main 只从 dev 搬内容）。
  2. `git fetch origin`；origin/main 有本地没有的提交（比如在网页上改过）就先 `git switch main && git merge --ff-only origin/main`，再在 dev 上 `git merge main`。
  3. 把 dev 的内容搬到 main 上，按仓库格式提交：`git switch main && git restore --source=dev --staged --worktree :/`（dev 删掉的文件也会删），然后 `git commit -F build/tmp/COMMIT_MSG.txt`（`<area>: <summary>` + 正文 + 测试结果；消息用 Write 工具写，别走 Bash heredoc）。
     - 一次迭代含几个独立主题时，restore 之后先 `git reset`，按文件分组 add、分几条提交。
     - 几个主题改的是同一批文件时，按某个 wip 提交的状态切开：先 `--source=<那个 wip>` 提交一条，再 `--source=dev` 提交下一条。切开的每个状态先在 `git worktree` 里跑一遍 `tools\build.cmd --test`（worktree 放 build/tmp/wt/ 下；各自的 build/ 互不干扰，几个状态可以同时跑）。
     - 提交完 `git diff dev main` 必须为空。
  4. `git switch dev && git merge -s ours -m "Merge main <新提交> into dev" main`：两边内容相同，这个合并只是在 dev 上记下这批 wip 压进了 main 的哪几条。
  5. `git push origin main`，推完 CI 会在 GitHub Actions 上跑。
  6. 回复里给出 main 的新提交。

  dev 的历史不重写：所有 wip 提交一直留在 dev 上，`git log --first-parent dev` 按顺序看，中间的 `Merge main ... into dev` 是每次整理合并的分界。main 每条提交都在 dev 的历史里，所以 dev 可以直接 `git merge main`，不用 rebase。

  远端：`origin` = https://github.com/nyxel-lang/nyxel（公开仓库），只推 `main`，dev 不推。已推送的历史不重写、不 force push（main 上有 ruleset 禁止 force push 和删除）。不用 `rebase -i`（工具不支持交互）。

## 工具坑

每次会话都可能碰到的。写 .cmd、单文件探针这类操作上的坑在 docs/verification.md“写脚本时的坑”，各部分自己的坑在对应设计文档。

- Bash heredoc 里的反斜杠会被折叠（连 `<<'EOF'` 也一样），含 `\` 的内容用 Write / Edit 工具写；heredoc 里有不成对的单引号（`C#'s`）时整条命令解析失败。python 补丁脚本用 Write 写成文件（放 build/tmp/）再运行。python 补丁里的 `tools\\vscode` 会变成 `\v`（垂直制表符），断言照样通过、悄悄写坏文件；文档里的路径能写正斜杠就写正斜杠。python 补丁用 `read_bytes` / `write_bytes`，`write_text` 在 Windows 上会把 LF 写成 CRLF。
- Bash 工具里的 `cd` 会保留到后面的调用（工作目录跟着变）：要在子目录里跑命令就用 `(cd dir && ...)` 子 shell，或者用绝对路径。
- 本机 dotnet 和 Roslyn 的输出是中文（跟随 UI 语言）：`dotnet test` 的结果行是“已通过! - 失败: 0，通过: N”，grep 用“通过 / 失败 / 中止”，并看退出码（测试进程崩溃时也显示“已通过!”）。
- 和 C# 相同的语法（字面量、转义等）不凭记忆实现：用 Roslyn（测试项目可以直接引用）做对照测试，见 CSharpLiteralTests。
- 生成 C# 时的 `#line` 规则和包装 Roslyn 诊断消息的写法见 docs/design/debug-mapping.md，不照做列号会错、消息会变成中文。
- 文本里出现“反斜杠 + u + 四位十六进制”这种 Unicode 转义时，生成内容时就会被解码成字符本身。文档里描述这类转义用文字，写完回读确认。C# 代码里要这类字符时写成 `(char)0xFEFF`，不写字符字面量的转义（Write 工具写 Lexer 时真的把 BOM 写进了源码）。

## 环境

本机环境（系统、SDK 版本、参考仓库的位置）写在 CLAUDE.local.md，不进仓库；公开文件里不写本机绝对路径和个人信息。参考仓库 EnginePlayground：C++ 引擎 + C# 脚本经 hostfxr 嵌入，M4 宿主集成的候选验收目标。
