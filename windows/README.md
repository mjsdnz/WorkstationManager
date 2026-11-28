# 开发工作站管理器

Windows 桌面应用，用于管理 WSL、接入项目工具链和准备本地 AI 环境。适用于支持 WSL 2 且带有 .NET Framework 4.7 或更新运行时的 Windows 10/11。日常使用复用系统的 `wsl.exe`。编译桌面应用需要 MSBuild 和 .NET Framework 4.7 目标包。

## 安装和使用

1. 解压 `WorkstationManager-Windows.zip` 后启动 `WorkstationManager.exe`。ZIP 内的配置文件和 Python 辅助脚本需要与 EXE 放在同一目录。当前构建未签名。
2. 可以直接使用。需要从开始菜单启动时，点「安装到本机」并确认。管理器会安装到当前用户的 `%LOCALAPPDATA%\ProjectFoundation\WorkstationManager`，并在开始菜单创建「开发工作站管理器」快捷方式。
3. 启动后进入 WSL 管理面板，自动读取已安装的发行版列表。可刷新、打开终端、停止、设为默认、从官方目录安装其他发行版或更新 WSL。安装和更新使用 Windows 权限提示，首次安装可能需要重启和初始化 Linux 用户。
4. 选中要使用的发行版，点击「检查 WSL 环境」，查看 WSL 版本、构建工具、WSLg、GPU 设备和 Ollama。每个发行版需分别检查。Arch、Ubuntu、Debian 和 Fedora 缺少基础工具时，确认后可从「补齐基础工具」使用其系统包管理器安装。新装发行版应先打开终端完成初次初始化。
5. 通过 WSL 2 和 Python 3.11 检查后，打开「项目与 AI 适配」，选择可信项目，点击「一键适配」。管理器执行项目探测脚本并检查 `workstation.json` 中的可用预设。有效的 Codex MCP 注册会直接复用，缺少时需确认后追加。Codex 重新加载后可使用 `probe`、`build`、`test`。
6. 「打开 VS Code」使用选定发行版打开项目。「启动 Ollama」用于已有 Ollama 的发行版，以本机回环地址启动服务。本地模型和付费云端模型由用户分别选择和配置。

用户可在任意发行版使用自己的工作区。项目需要提供 `workstation.json`、`tools/workstation.py` 和 `tools/workstation_mcp.py`。若从 WSL 文件系统选择工作区，目录的发行版须与左侧所选相同。

## 从源码构建

在仓库根目录运行 `powershell -NoProfile -File .\windows\Build.ps1`。构建产物在 `build/windows-manager`，压缩包在 `dist/WorkstationManager-Windows.zip`。项目没有外部 NuGet 依赖。

窗口只负责选择、确认、展示。WSL 适配层使用参数数组处理发行版与路径。项目探测和 Codex 工具均复用 `workstation.json` 中的 v1 契约。安装、配置变更和停止操作经界面确认后执行。
