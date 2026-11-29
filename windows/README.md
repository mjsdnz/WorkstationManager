# 开发工作站管理器

Windows 桌面应用，用于管理 WSL、接入项目工具链和准备本地 AI 环境。适用于支持 WSL 2 且带有 .NET Framework 4.7 或更新运行时的 Windows 10/11。日常使用复用系统的 `wsl.exe`。编译桌面应用需要 MSBuild 和 .NET Framework 4.7 目标包。

## 安装和使用

1. 解压 `WorkstationManager-Windows.zip` 后启动 `WorkstationManager.exe`。ZIP 内的配置文件和 Python 辅助脚本需要与 EXE 放在同一目录。当前构建未签名。
2. 可以直接使用。需要从开始菜单启动时，点「安装到本机」并确认。管理器会安装到当前用户的 `%LOCALAPPDATA%\ProjectFoundation\WorkstationManager`，并在开始菜单创建「开发工作站管理器」快捷方式。
3. 启动后进入 WSL 管理面板，自动读取已安装的发行版列表。可刷新、打开终端、停止、设为默认、从官方目录安装其他发行版或更新 WSL。安装和更新使用 Windows 权限提示，首次安装可能需要重启和初始化 Linux 用户。
4. 选中要使用的发行版，点击「检查 WSL 环境」，查看 WSL 版本、构建工具、WSLg、GPU 设备和 Ollama。每个发行版需分别检查。Arch、Ubuntu、Debian 和 Fedora 缺少基础工具时，确认后可从「补齐基础工具」使用其系统包管理器安装。新装发行版应先打开终端完成初次初始化。
5. 通过 WSL 2 和 Python 3.11 检查后，打开「项目与 AI 适配」，选择可信项目和构建预设。用「检查项目」「构建」「测试」查看就绪状态和证据。只有选定项目和预设的真实构建、测试通过后，报告才显示项目已就绪。切换项目、发行版或预设会重新开始验收。
6. 「适配计划」会列出检测到的工具、缺少的软件包和需手动处理的项。在 Arch、Debian、Ubuntu 和 Fedora 上，应用已预览的工具计划前会显示命令并征求确认。每一步独立记录退出码，步骤失败后余下步骤标记为跳过，管理器会重新检查待处理的项。Git 子模块等项目文件需按相应项目说明补齐。
7. 「插件管理」统一检测和启用可选组件，包括 Windows Ollama、WSL Ollama、Codex MCP 和 VS Code。Windows Ollama 和 VS Code 可在确认后通过 WinGet 安装，也可打开厂商来源。检测 Windows 插件无需先完成 WSL 检查。WSL Ollama 的使用以及 Codex 接入和 VS Code 打开项目使用所选发行版的检查结果。
8. 「检查本地 AI」分别报告 WSL CUDA 设备和 Ollama 状态。已加载本地模型时发送固定测试提示词，记录首个输出耗时、上下文长度和显存占用。启用两个 Ollama 后端时，优先查看所选 WSL 中可用的模型，必要时检查 Windows 主机的本地服务。参阅 [Ollama 生成接口](https://docs.ollama.com/api/generate) 和 [运行模型列表](https://docs.ollama.com/api/ps)。
9. 「导出报告」保存当前项目与发行版的状态、退出码和包计划回执。本地模型验收的后端、模型标识及可用性能数据也会写入报告。详细日志留在界面中，导出文件使用项目名称和预设标识。

插件启停偏好保存在当前用户的 `%LOCALAPPDATA%\WorkstationManager\plugins-v1.json`。偏好控制管理器的使用入口。选中 Windows Ollama 后可通过「启动服务」启动，仅监听回环地址。「停止服务」针对本次由管理器启动的 Windows 进程。WSL Ollama 使用所选发行版的终端启动。Codex 的已有注册会复用，新增注册由界面确认。

服务可访问时，选择对应的 Windows 或 WSL Ollama 项并点击「模型…」。列表显示已安装的本地模型、体积及对应版本是否已加载。可选择任意已安装模型做固定提示词验收，未加载模型会先确认资源占用。列表和验收只使用选中的本地服务。参阅 [已安装模型接口](https://docs.ollama.com/api/tags) 和 [已运行模型接口](https://docs.ollama.com/api/ps)。

用户可在任意发行版使用自己的工作区。项目需要提供 `workstation.json`、`tools/workstation.py` 和 `tools/workstation_mcp.py`。若从 WSL 文件系统选择工作区，目录的发行版须与左侧所选相同。

选择 `graphics-linux` 后运行「检查项目」，可在就绪报告中分别查看 WSL 与 Windows Vulkan 设备。操作结果还会列出工作区挂载类型、WSLg 套接字和可选图形工具。Windows 枚举通过 WSL 互操作调用可用的 `vulkaninfo.exe`，缺失或不可访问时显示未验证。

选择 `graphics-shaders` 可编译 GLSL 示例，选择 `graphics-spirv-smoke` 可使用 SPIRV-Tools 汇编和验证示例。点击「检查项目」可查看缺失工具，点击「构建」「测试」可查看生成与验证结果。报告保存在该预设的构建目录。

## 从源码构建

在仓库根目录运行 `powershell -NoProfile -File .\windows\Build.ps1`。构建产物在 `build/windows-manager`，压缩包在 `dist/WorkstationManager-Windows.zip`。项目没有外部 NuGet 依赖。

构建后运行 `powershell -NoProfile -File .\windows\Test-Workflow.ps1`，可验证各发行版的包计划和中途失败后的逐步回执。`python -B -m unittest discover -s tools` 可运行 CLI、MCP 和本地 AI 通信测试。测试包计划使用模拟执行器，本地 AI 通信测试使用临时回环服务。

窗口只负责选择、确认、展示。WSL 适配层使用参数数组处理发行版与路径。项目探测和 Codex 工具均复用 `workstation.json` 中的 v1 契约。安装、配置变更和停止操作经界面确认后执行。
