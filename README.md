# WorkstationManager

适用于 Windows 和 WSL2 的项目环境管理器。Windows 界面负责发行版管理、环境检查与适配，CLI 和本地 MCP 共用项目的 `probe`、`build`、`test` 操作。开发期从便携构建运行桌面应用。

## 底层项目

`external/ProjectFoundation` 是固定版本的 Git 子模块。默认 Make 和 CMake 预设使用它的 C++17 契约测试，验证当前工作区的工具链。查看 [ProjectFoundation](https://github.com/mjsdnz/ProjectFoundation)。

克隆时初始化子模块。访问权限需要同时覆盖管理器和底层仓库。

```sh
git clone --recurse-submodules https://github.com/mjsdnz/WorkstationManager.git
cd WorkstationManager
```

已克隆的工作区可运行 `git submodule update --init --recursive` 初始化依赖。GUI 与 Python 接口的独立测试可在未拉取子模块时运行。

## Windows 界面

```powershell
powershell -NoProfile -File .\windows\Build.ps1
```

编译需要 MSBuild 与 .NET Framework 4.7 目标包。运行 `build/windows-manager/WorkstationManager.exe`，检查所选 WSL 发行版后进入项目和 AI 适配。「插件管理」提供 Windows Ollama、WSL Ollama、Codex MCP 和 VS Code 的检测、使用入口和启停偏好。参阅 [Windows 使用和构建说明](windows/README.md)。

## 命令行与 MCP

完整用法、退出码与故障处理见 [指令与报错契约](COMMANDS.md)。CLI 支持 `profiles` 和 `verify`，后者依次检查、构建和测试。

`tools/workstation.py` 需要 Python 3.9 或更新版本，使用项目根目录 `workstation.json` 声明的预设。构建和测试使用同一个预设。WSL 可使用 `make-gcc`、`make-clang` 或 `cmake`，Windows 可在初始化工具链后使用 `cmake`。

预设可声明 `required_paths`，例如子模块内的构建入口。探测会报告缺少的工作区文件。WSL 构建输出按发行版和预设分开，旧版共用目录中的产物需要在新版重新构建一次。

图形项目可为预设设置 `"graphics": true`，让 `probe` 附带挂载类型、可选工具、WSLg 套接字和 Linux／Windows Vulkan 设备枚举结果。可以用 `graphics-linux` 预设试跑。可选工具缺失不影响 CPU 构建和测试，设备枚举结果与渲染测试分开记录。

`graphics-shaders` 使用 `glslc` 编译示例 GLSL，并用 `spirv-val` 按 Vulkan 1.3 验证产物。若仅有 SPIRV-Tools，可通过 `graphics-spirv-smoke` 汇编并验证同类最小计算着色器。两种预设都可通过现有 `build` 和 `test` 调用，证据写入构建目录的 `shader-report.json`，其中包括编译工具版本、目标 Vulkan、产物文件名和 SHA-256。示例按单文件输入记录证据。包含多个源文件或需要渲染验收的项目，可以在自己的构建与测试目标中声明相应步骤。 [Shaderc 文档](https://github.com/google/shaderc/tree/main/glslc) · [SPIRV-Tools](https://github.com/KhronosGroup/SPIRV-Tools)

```sh
python3 tools/workstation.py probe --profile make-gcc
python3 tools/workstation.py build --profile make-gcc
python3 tools/workstation.py test --profile make-gcc
python3 -B -m unittest discover -s tools
```

命令以 JSON 返回状态、退出码和本地诊断。MCP 基于同一套操作，启用时固定可信项目路径及可用预设，返回结构化摘要。以下是同一执行环境内的 Codex 配置示例，将占位路径替换为实际绝对路径。

```toml
[mcp_servers.workstation_manager]
command = "python3"
args = ["-B", "<项目目录>/tools/workstation_mcp.py", "--workspace", "<项目目录>", "--profile", "make-gcc"]
tool_timeout_sec = 330
default_tools_approval_mode = "writes"
```

需要在 MCP 中运行图形探测时，向服务器启动参数添加 `--profile graphics-linux`。

## 开发方向

Windows 桌面界面从 WSL 管理页启动。项目工作区可连续检查、构建和测试，缺少工具时可跳转到插件页确认安装计划。插件页也提供本地 Ollama 验收。使用方法见 [Windows 便携版说明](windows/README.md)。产品目标、当前完成度、实施优先级和验收标准见 [TODO.md](TODO.md)，图形扩展的技术背景见 [路线图](ROADMAP.md)。公开发布和商业分发的许可证待权利人确定。
