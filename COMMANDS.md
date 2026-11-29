# WorkstationManager 指令与报错契约

项目操作以可信工作区和构建预设为输入。Windows 界面先由用户主动检查所选 WSL，再运行项目操作。CLI 在当前执行环境工作，必要时用 `--workspace` 指定路径。MCP 由启动参数固定工作区及预设。

## 命令和入口

| 操作 | CLI | Windows 界面 | MCP |
| --- | --- | --- | --- |
| 显示用法 | `--help` | 可从便携包的 README 查阅 | `tools/list` 返回当前会话允许的工具 |
| 列出预设 | `profiles` | 项目预设下拉列表 | 从工具参数的枚举读取当前会话已允许的预设 |
| 检查项目 | `probe --profile <name>` | 检查项目 | `probe` |
| 构建 | `build --profile <name>` | 仅构建 | `build` |
| 测试已有产物 | `test --profile <name>` | 仅测试 | `test` |
| 连续验收 | `verify --profile <name>` | 构建并测试 | `verify`，启动服务器时显式加 `--enable-verify` |
| WSL 发行版管理 | Windows 的 `wsl.exe` | WSL 管理 | 由 Windows 用户操作 |
| 依赖计划和插件安装 | 由 Windows 管理器生成和审阅 | WSL 管理、处理依赖、插件与 AI | 由 Windows 用户审阅和确认 |
| 本地 AI、导出报告 | 项目接口保留独立证据 | 插件与 AI、项目工作区 | 项目操作通过现有工具调用 |

在项目目录运行。

```sh
python3 -B tools/workstation.py profiles
python3 -B tools/workstation.py probe --profile make-gcc
python3 -B tools/workstation.py verify --profile graphics-shaders --timeout 120
```

在 Windows PowerShell 指定已存在的 Arch WSL 目标时，可直接使用 WSL 参数传入工作区。其他机器请替换发行版和路径。

```powershell
wsl.exe -d ArchLinux --cd /mnt/d/GPTWorkSpace/WorkstationManager --exec python3 -B tools/workstation.py verify --profile graphics-shaders
```

`profiles` 仅列出配置中可识别的预设名称。逐个验证配置和依赖请用 `probe`。所有项目运行命令都需要 `--profile`。正整数 `--timeout` 默认 300 秒，`verify` 的三个阶段分别使用该上限。它依次运行 `probe`、`build`、`test`，遇首个失败停止。单独运行 `test` 需要先有同一环境和预设的构建目录。

MCP 默认保留原来的 `probe`、`build`、`test`。如需连续验收，在已有的服务启动参数末尾加 `--enable-verify`；若同时指定 `--probe-only`，仅公开 `probe`。每个工具只接受 `{"profile":"预先允许的预设"}`。使用可信项目，其配置包含可执行的构建和测试步骤。Windows 窗口保留逐步调用 v1 执行器，方便接入已有只提供三种操作的项目脚本。

### 构建与测试的取消

Windows 界面在项目的 `probe` 报告 `cancel_on_stdin_eof` 能力后，为 WSL 构建和测试显示「取消任务」。POSIX 控制器可对 `build` 和 `test` 传入 `--cancel-on-stdin-eof`，启动时保持标准输入管道打开，写入取消信号或关闭管道即请求取消。运行器终止当前步骤的进程组并等待直接子进程退出，然后报告取消。主动创建新会话或进程组的任务需要项目自行清理。WSL 内构建或测试超时也会终止当前命令的进程组。

取消构建后，连续验收跳过测试。取消测试时保留已通过的构建记录。关闭窗口时可确认取消支持取消的项目操作，随后等待进程结束再关闭。正在提交的软件包操作会完成当前工作流，包括复检，然后关闭窗口。已有旧版项目脚本仍能运行原有指令。

## 机器可读的结果

项目操作及参数错误向 stdout 写一条 JSON，`--help` 输出帮助文本。Shell 返回码为 `0`（通过）、`1`（操作失败）或 `2`（命令参数错误）。JSON 继续使用 `version: 1` 并保留原有字段。

- `operation`、`profile`、`system` 定位操作。参数解析失败时前两项可能为空。
- `status` 是稳定的操作状态。JSON 的 `exit_code` 是命令结果，成功构建或测试时为 0，超时、依赖缺失等情况下可为 null。Shell 和子进程的退出码各有用途。
- `build_dir`、`tools`、`steps`、`message` 是执行证据。CLI 单步 stdout/stderr 保留末尾 8192 字节；旧调用仍可读取原有字段。
- `diagnostics` 包含稳定的 `code`、建议动作 `action`、失败的 `operation`，可选 `step`（从 1 开始）和 `count`。成功时为空数组。
- `profiles` 命令附加 `profiles` 列表。`verify` 附加已执行的 `stages` 和未执行的 `skipped`，顶层状态取最后执行的阶段。

MCP 工具执行失败时用 `isError` 和同样的诊断字段。MCP 只返回受限摘要，诊断字段不带本地错误原文、命令参数、stdout 或 stderr。无效 JSON、未初始化会话和未允许的工具等继续使用 JSON-RPC 错误。Windows 日志、构建输出和项目文件可能包含本地路径或项目数据，分享前请复核内容。

## 诊断字典

| 稳定错误码 | 状态 | 动作 ID | 使用者下一步 |
| --- | --- | --- | --- |
| `invalid_arguments` | `invalid_request` | `check_arguments` | 查帮助，补齐预设或修正参数。 |
| `manifest_missing` | `invalid_request` | `select_workspace` | 选含 `workstation.json` 的工作区。 |
| `invalid_configuration` / `invalid_workspace_path` | `invalid_request` | `check_configuration` | 修正文件版本、预设或项目内路径。 |
| `required_tools_missing` | `dependency_missing` | `review_dependencies` | 查 PATH 或在界面审阅安装计划。 |
| `required_files_missing` | `dependency_missing` | `restore_project_files` | 按项目说明恢复缺少的文件或子模块。 |
| `build_required` | `precondition_failed` | `run_build` | 使用同一环境和预设构建。 |
| `command_nonzero` | `command_failed` | `review_step_log` | 查看失败步骤和实际退出码。 |
| `command_timeout` / `wsl_timeout` | `timeout` | `review_timeout` | 查看最后一步及日志，确认后重试。 |
| `command_cancelled` | `cancelled` | `retry_operation` | 确认当前项目和预设后重新运行，子进程退出码为空。 |
| `workspace_access_denied` / `command_access_denied` | `permission_denied` | `check_permissions` | 检查当前用户对工作区或工具的权限。 |
| `command_launch_failed` | `launch_failed` | `check_executable` | 核对命令、PATH 和依赖。 |
| `wsl_invocation_failed` / `invalid_runner_result` / `package_recheck_failed` | `launch_failed` | `check_runner` | Windows 管理器中检查 WSL、Python、项目脚本和复检日志。 |

包管理回执继续提供 `step`、`status`、`exit_code`，并增加 `package_command_failed`、`package_launch_failed`、`package_permission_denied` 或 `package_step_skipped` 等步骤错误码。成功步骤的错误码为空。包管理、系统配置、真实安装和发行版级操作沿用桌面确认流程。

## 扩展

新增项目命令时，先明确输入、目标、是否写入以及授权范围。CLI 先定义命令输出，Windows 界面映射稳定诊断码和动作，MCP 只为已定义且可限定目标的操作提供入口。诊断可按需增加可选字段，现有状态和退出码保持兼容。为新错误覆盖触发条件、阶段、退出码、界面建议及 MCP 摘要。
