# 开发工作站管理器

Windows 桌面应用，用于管理 WSL、接入项目工具链和准备本地 AI 环境。适用于支持 WSL 2 且带有 .NET Framework 4.7 或更新运行时的 Windows 10/11。日常使用复用系统的 `wsl.exe`。编译桌面应用需要 MSBuild 和 .NET Framework 4.7 目标包。

## 使用便携版

项目工作区会根据验收结果显示下一步。缺工具时进入依赖处理，构建或测试失败时可打开故障日志。双击失败的证据行可重看诊断。完整操作和错误码见便携包附带的 `COMMANDS.md`。

使用支持取消的新项目运行器时，WSL 构建与测试期间会显示「取消任务」。界面等待运行器确认退出，再显示「已取消」并恢复重试入口。运行安装计划期间关闭窗口时，管理器会等待包管理流程和复检结束。

1. 解压 `WorkstationManager-Windows.zip` 后启动 `WorkstationManager.exe`。ZIP 内的配置文件和 Python 辅助脚本需要与 EXE 放在同一目录。当前构建未签名。
2. 启动后进入「WSL 管理」，读取已安装的发行版列表。选中目标后点「检查 WSL 环境」，查看版本、基础工具、WSLg 和 GPU 摘要。详细输出可在右上角「操作日志」展开。新发行版可在此安装，安装完成后先打开终端初始化 Linux 用户，再执行检查。
3. 通过 WSL 2 和 Python 3.11 检查后，进入「项目工作区」并选择可信项目与构建预设。点击「构建并测试」会依次检查依赖、构建、测试。也可以分别运行其中一步。切换项目、发行版或预设会重新开始验收。
4. 缺少项目工具时，点「处理依赖」进入「插件与 AI」的当前项目筛选。项目、基础工具和可安装插件共用「审阅安装计划」。窗口显示目标、来源、权限与升级影响、已满足及待处理项、完整命令。确认后才会运行软件包步骤，结束后复检并记录退出码。未知工具和 Git 子模块等项目文件按页面提示与项目说明处理。
5. 「插件与 AI」统一检测 GLSL 编译器、SPIR-V 工具、Windows Ollama、WSL Ollama、Codex MCP 和 VS Code。Windows Ollama 和 VS Code 可在确认后通过 WinGet 安装。WSL 工具按当前发行版检测，已安装的命令直接复用。页面提供官方来源，WSL Ollama、Codex MCP 和 VS Code 项目接入使用所选发行版的检查结果。
6. 「验收本地 AI」报告 WSL CUDA 设备和 Ollama 状态。已加载本地模型时发送固定测试提示词，记录首个输出耗时、上下文长度和显存占用。启用两个 Ollama 后端时，优先查看所选 WSL 中可用的模型，必要时检查 Windows 主机的本地服务。参阅 [Ollama 生成接口](https://docs.ollama.com/api/generate) 和 [运行模型列表](https://docs.ollama.com/api/ps)。
7. 项目页的「导出报告」保存当前项目与发行版的状态、退出码和包计划回执。本地模型验收的后端、模型标识及可用性能数据也会写入报告。

插件启停偏好保存在当前用户的 `%LOCALAPPDATA%\WorkstationManager\plugins-v1.json`。偏好控制管理器的使用入口。选中 Windows Ollama 后可通过「启动服务」启动，仅监听回环地址。「停止服务」针对本次由管理器启动的 Windows 进程。WSL Ollama 使用所选发行版的终端启动。Codex 的已有注册会复用，新增注册由界面确认。

服务可访问时，选择对应的 Windows 或 WSL Ollama 项并点击「模型…」。列表显示已安装的本地模型、体积及对应版本是否已加载。可选择任意已安装模型做固定提示词验收，未加载模型会先确认资源占用。列表和验收只使用选中的本地服务。参阅 [已安装模型接口](https://docs.ollama.com/api/tags) 和 [已运行模型接口](https://docs.ollama.com/api/ps)。

用户可在任意发行版使用自己的工作区。项目需要提供 `workstation.json`、`tools/workstation.py` 和 `tools/workstation_mcp.py`。若从 WSL 文件系统选择工作区，目录的发行版须与左侧所选相同。

选择 `graphics-linux` 后运行「检查项目」，可在就绪报告中分别查看 WSL 与 Windows Vulkan 设备。操作结果还会列出工作区挂载类型、WSLg 套接字和可选图形工具。Windows 枚举通过 WSL 互操作调用可用的 `vulkaninfo.exe`，缺失或不可访问时显示未验证。

选择 `graphics-shaders` 可编译 GLSL 示例，选择 `graphics-spirv-smoke` 可使用 SPIRV-Tools 汇编和验证示例。点击「检查项目」可查看缺失工具，点击「构建」「测试」可查看生成与验证结果。报告保存在该预设的构建目录。

## 从源码构建

在仓库根目录运行 `powershell -NoProfile -File .\windows\Build.ps1`。构建产物在 `build/windows-manager`，压缩包在 `dist/WorkstationManager-Windows.zip`。项目没有外部 NuGet 依赖。

构建后运行 `powershell -NoProfile -File .\windows\Test-Workflow.ps1`，可验证各发行版的包计划、取消、计划变化、执行失败与复检。`python -B -m unittest discover -s tools` 可运行 CLI、MCP 和本地 AI 通信测试。测试包计划使用模拟执行器，本地 AI 通信测试使用临时回环服务。

窗口只负责选择、确认、展示。WSL 适配层使用参数数组处理发行版与路径。项目探测和 Codex 工具均复用 `workstation.json` 中的 v1 契约。安装、配置变更和停止操作经界面确认后执行。
