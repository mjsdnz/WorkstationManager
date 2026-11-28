# 开发工作站管理器方向调研

2026-11-28（香港时间）

## 建议定位

把项目做成 **Windows / WSL 项目环境管理器**。开发者选定仓库和发行版后，可以检查当前环境与项目要求的差异，审阅需要执行的变更，并用实际构建、测试或模型推理确认环境已经就绪。项目的构建预设可随 Git 共享，Windows 窗口、命令行和 Codex 使用同一套操作结果。

第一批用户是已有 WSL 和编辑器、需要在多个 C/C++ 项目或发行版间切换的人。第一版以 Windows 和 WSL2 为实际支持目标，个人机器的 Arch、NVIDIA 和模型选择只作为本机配置和回归样本。

## 现有工具与边界

| 现有工具 | 已覆盖的工作 | 对本项目的启示 |
| --- | --- | --- |
| Microsoft WSL | 官方 CLI 已提供安装、启动、停止、导入和导出。Windows 的 WSL Settings 提供全局配置界面。 | 继续调用官方接口。优先展示操作目标、影响范围和运行结果。 [WSL 命令](https://learn.microsoft.com/en-us/windows/wsl/basic-commands) · [WSL 配置](https://learn.microsoft.com/en-us/windows/wsl/wsl-config) |
| Bostrot WSL Manager | 已有发行版备份、迁移、模板和远程管理，公开文档也介绍了 AI 助手及 MCP。 | 用项目级环境验收来区分产品。执行范围保持在选定工作区和批准的操作。 [项目说明](https://github.com/bostrot/wslmanager) |
| Microsoft Windows Developer Config / WinGet Configuration | 提供可重复应用的 Windows 配置、语言工作负载和 AI 工具设置。 | 借鉴前置检查、按需应用和复验的工作流。宿主批量安装以后可接官方 WinGet 配置机制。 [Windows Developer Config](https://github.com/microsoft/WindowsDeveloperConfig) · [WinGet Configuration](https://learn.microsoft.com/en-us/windows/package-manager/configuration/) |
| VS Code WSL / Dev Containers | 编辑器可直接在 WSL 中运行，容器式开发已有 `devcontainer.json` 规范。 | 复用 VS Code 打开项目。遇到实际容器需求时读取项目现有的 Dev Container 配置，避免维护第二份容器描述。 [VS Code WSL](https://code.visualstudio.com/docs/remote/wsl) · [Dev Container 规范](https://containers.dev/overview) |

## 实施顺序

| 优先级 | 功能 | 验收 |
| --- | --- | --- |
| 1 | **项目就绪报告。** 明确展示发行版、项目、工具链和 Codex 状态，按「已满足」「缺少」「未验证」「验证失败」区分。每个问题显示证据和一个对应操作。在界面加实际构建和测试入口。 | 用现有 Arch 与 ProjectFoundation 跑通同一个预设的探测、构建和测试。失败时界面和 CLI 显示相同状态与退出码。切换到其他发行版时结果按发行版和项目隔离。 |
| 2 | **按项目生成适配计划。** 从现有 `workstation.json` 扩展可选的能力声明，让系统适配器将能力解析为具体包。预览每项改动、目标发行版、预期权限和需要重启的步骤。只有经确认的动作才执行。每步完成后重新检测。 | 选 Arch 与一台独立测试用的 Ubuntu 或 Debian。两个发行版使用同一项目描述，输出不同包管理计划。重复执行时已满足的项显示为跳过。模拟中途失败时可见已执行动作和待处理项。 |
| 3 | **本地 AI 就绪检查。** 先确认 Ollama 服务可访问、模型已加载，再发送固定的无项目内容请求验证推理。显示模型标识、上下文长度、首个输出耗时和显存占用。WSLg、CUDA 和推理分别验收。 | 同一小请求在 CPU 或 GPU 环境返回可核对输出。没有 Ollama 的机器正常完成 C++ 验收。允许配置不同本地模型，适配界面记录本机实测结果。 [Ollama 生成接口](https://docs.ollama.com/api/generate) · [Ollama 运行模型](https://docs.ollama.com/api/ps) · [NVIDIA CUDA on WSL](https://docs.nvidia.com/cuda/wsl-user-guide/) |
| 4 | **配置分享与维护。** 支持导出项目需求、环境报告和适配记录。独立验证后再考虑发行版备份与迁移、团队模板、其他 IDE 或云端模型后端。 | 报告可在另一台设备读取，只携带用户允许分享的字段。回退仅覆盖工具自己维护的配置内容。发行版备份功能需先验证导出后能正确恢复。 |

当前便携版已接入项目就绪报告、适配计划预览和复检、本地 AI 检查、JSON 报告导出及可选插件目录。插件目录统一显示 Windows Ollama、WSL Ollama、Codex MCP 和 VS Code 的状态及用户偏好。Ollama 模型面板区分已安装与已加载版本，并允许按所选本地服务验证特定模型。自动化测试覆盖包管理回执和 Ollama 模型筛选、加载及流式验收。现场仍需在第二个真实发行版验证项目复检与包管理流程，并在有本地模型的环境完成一次真实推理验收。发行版备份恢复、团队模板及云端后端列入后续工作。本机安装器、升级和卸载程序留到核心流程稳定后再设计，开发期使用便携构建。

## 扩展方式

- 继续沿用 ProjectFoundation 的端口和组装思路。项目操作保持现有 `probe`、`build`、`test` v1 语义。环境检查、适配计划和执行回执可独立扩展，避免迫使旧调用方改变参数。
- 对 Windows、Arch、Debian 系和 Fedora 使用独立的环境适配器。能力名表达项目需求，具体包名及包管理规则由适配器解释。配置预览只呈现已知动作，运行项目预设则使用用户选定的可信项目。
- 将 `Manager.cs` 中的检查和适配流程逐步移到可单独测试的服务。窗体负责选择目标、展示检查结果、确认变更和查看回执。现有 CLI 和 MCP 的共同入口 `tools/workstation.py` 继续承载构建和测试，MCP 保持项目预设范围。 [Codex MCP 文档](https://learn.chatgpt.com/docs/extend/mcp?surface=cli)
- 报告可携带项目、发行版、操作状态和工具版本。凭据由系统凭据存储或已配置的客户端持有。云端后端晚于本地验收，沿用额外模型费用每月 50 元人民币上限和发送项目内容前的确认规则。
- 公开发布前由权利人确定项目许可证，并核对打包依赖和第三方代码的条款。
