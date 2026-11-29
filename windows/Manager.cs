using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Workstation
{
    internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    internal const string Inventory = "if test -r /etc/os-release; then . /etc/os-release; printf 'distro=%s\\n' \"$ID\"; fi; " +
        "uname -r; for tool in python3 git make g++ clang++ cmake gdb vulkaninfo ollama \"$@\"; do " +
        "if command -v \"$tool\" >/dev/null 2>&1; then printf '%s available\\n' \"$tool\"; " +
        "else printf '%s missing\\n' \"$tool\"; fi; done; " +
        "if test -e /dev/dxg; then echo 'GPU device: available'; else echo 'GPU device: absent'; fi; " +
        "if test -d /mnt/wslg; then echo 'WSLg: available'; else echo 'WSLg: absent'; fi";

    internal static bool IsProject(string path)
    {
        return File.Exists(Path.Combine(path, "workstation.json")) &&
               File.Exists(Path.Combine(path, "tools", "workstation.py")) &&
               File.Exists(Path.Combine(path, "tools", "workstation_mcp.py"));
    }

    internal static async Task<string[]> AvailableProfiles(string distro, string windowsPath, string linuxPath, Action<string> log)
    {
        var available = new List<string>();
        foreach (var profile in ProjectWorkflow.Profiles(windowsPath))
        {
            var result = await ProjectWorkflow.Execute(distro, linuxPath, profile, "probe");
            log(profile + "  ·  " + result.status);
            if (result.Passed) available.Add(profile);
        }
        var make = available.Where(p => p == "make-gcc" || p == "make-clang").ToArray();
        return make.Length == 0 ? available.ToArray() : make;
    }

}

internal sealed partial class Manager : Form
{
    private sealed class EnvironmentCheck
    {
        public int Version;
        public string DistroId;
        public bool PythonReady;
        public bool OllamaReady;
        public PackagePlan BasicTools;
        public string Summary;
    }

    private static readonly string[] BasicTools = { "python3", "git", "make", "g++" };
    private static readonly string AppDirectory = Path.GetDirectoryName(typeof(Manager).Assembly.Location);
    private readonly ListView distros = new ListView();
    private readonly TextBox workspace = new TextBox();
    private readonly TextBox output = new TextBox();
    private readonly Label status = new Label();
    private readonly Label checkStatus = new Label();
    private readonly ComboBox profiles = new ComboBox();
    private readonly ListView readiness = new ListView();
    private readonly Label projectState = new Label();
    private readonly PluginEntry[] plugins = PluginCatalog.Create();
    private readonly ListView pluginList = new ListView();
    private readonly Label pluginHint = new Label();
    private readonly PluginPreferences pluginPreferences = new PluginPreferences(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkstationManager", "plugins-v1.json"));
    private Process ownedOllama;
    private Button usePlugin;
    private Button togglePlugin;
    private Button installPlugin;
    private Button sourcePlugin;
    private Button stopPlugin;
    private Button modelsPlugin;
    private readonly Dictionary<string, bool> wslPluginTools = new Dictionary<string, bool>(StringComparer.Ordinal);
    private ProjectReport report = new ProjectReport(null, null, null);
    private string profileLoadError;
    private PackagePlan packagePlan;
    private readonly Dictionary<string, EnvironmentCheck> checks = new Dictionary<string, EnvironmentCheck>(StringComparer.OrdinalIgnoreCase);
    private Button toolsButton;
    private Button probeButton;
    private Button buildButton;
    private Button testButton;
    private Button applyButton;
    private Button localAiButton;
    private Button exportButton;
    private bool busy;
    private CancellationTokenSource projectStop;
    private bool projectCancellationRequested;
    private bool closeAfterRun;
    private bool refreshingDistros;
    private bool renderingPlugins;
    private readonly List<Button> actions = new List<Button>();

    internal Manager()
    {
        CreateDashboard();
        workspace.Text = FindProject();
        LoadProfiles();
        workspace.TextChanged += (_, __) => { LoadProfiles(); ResetReport(); };
        profiles.SelectedIndexChanged += (_, __) => ResetReport();
        distros.SelectedIndexChanged += (_, __) =>
        {
            if (refreshingDistros) return;
            ResetWslPlugins();
            ResetReport();
        };
        ResetReport();
        Shown += async (_, __) => await Run("读取发行版", RefreshList);
        FormClosing += (_, e) =>
        {
            if (!busy || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            if (projectStop != null)
            {
                if (closeAfterRun || !Confirm("取消当前项目操作，等待子进程停止后关闭？")) return;
                closeAfterRun = true;
                RequestProjectStop();
            }
            else
            {
                closeAfterRun = true;
                status.Text = "当前操作结束后关闭窗口。";
            }
        };
    }

    private PluginEntry SelectedPlugin() => pluginList.SelectedItems.Count == 0 ? null : (PluginEntry)pluginList.SelectedItems[0].Tag;
    private PluginEntry Plugin(string id) => plugins.First(plugin => plugin.Id == id);

    private void RenderPlugins()
    {
        var selected = SelectedPlugin()?.Id;
        var distro = distros.SelectedItems.Count == 0 ? "未选发行版" : Current().Name;
        var projectOnly = pluginFilter.SelectedIndex == 1;
        var projectTools = report.Probe?.tools;
        ListViewItem selectedRow = null;
        pluginHint.Text = projectOnly
            ? projectTools?.Count > 0 ? "按当前构建预设显示匹配的插件。其他工具可通过下方的软件包计划处理。"
                : "请先在项目工作区运行检查，查看预设所需的依赖。"
            : "选择插件查看安装、使用或官方来源。";
        pluginList.BeginUpdate();
        renderingPlugins = true;
        try
        {
            pluginList.Items.Clear();
            foreach (var plugin in plugins)
            {
                if (projectOnly && (projectTools == null || !plugin.Commands.Any(projectTools.ContainsKey))) continue;
                var state = plugin.Id == "codex" && plugin.Installed && (report.Codex == "registered" || report.Codex == "already_registered")
                    ? "项目已接入" : plugin.IsWslTool && plugin.Checked && plugin.Commands.Any(name => wslPluginTools[name]) && !plugin.Installed
                    ? "部分工具缺失" : plugin.State;
                if (plugin.Checked && plugin.ServiceVersion != null) state += " · " + plugin.ServiceVersion;
                var scope = plugin.Id == "ollama-wsl" || plugin.IsWslTool ? distro : plugin.Scope;
                var label = plugin.IsWslTool ? plugin.Commands.Any(tool => projectTools?.ContainsKey(tool) == true)
                    ? "当前预设依赖" : "项目工具" : pluginPreferences.Enabled(plugin.Id) ? "已启用" : "已停用";
                var row = new ListViewItem(new[] { plugin.Name, scope, state, label }) { Tag = plugin };
                row.ToolTipText = plugin.Name + " · " + scope + " · " + state;
                pluginList.Items.Add(row);
                if (plugin.Id == selected) selectedRow = row;
            }
            if (selectedRow == null && pluginList.Items.Count > 0)
            {
                selectedRow = pluginList.Items.Cast<ListViewItem>().FirstOrDefault(row =>
                    projectOnly && ((PluginEntry)row.Tag).Commands.Any(tool => projectTools.TryGetValue(tool, out var found) && !found));
                if (selectedRow == null) selectedRow = pluginList.Items[0];
            }
            if (selectedRow != null) selectedRow.Focused = selectedRow.Selected = true;
        }
        finally
        {
            pluginList.EndUpdate();
            renderingPlugins = false;
        }
        UpdatePluginActions((PluginEntry)selectedRow?.Tag);
    }

    private void ResetWslPlugins()
    {
        wslPluginTools.Clear();
        foreach (var plugin in plugins.Where(item => item.Id == "ollama-wsl" || item.IsWslTool))
        {
            plugin.Checked = plugin.Installed = false;
            plugin.ServiceVersion = null;
        }
    }

    private void UpdateWslToolPlugins(Dictionary<string, bool> tools)
    {
        if (tools == null) return;
        foreach (var plugin in plugins.Where(item => item.IsWslTool))
        {
            foreach (var name in plugin.Commands)
                if (tools.TryGetValue(name, out var found)) wslPluginTools[name] = found;
            plugin.Checked = plugin.Commands.All(wslPluginTools.ContainsKey);
            plugin.Installed = plugin.Checked && plugin.Commands.All(name => wslPluginTools[name]);
        }
    }

    private async Task DetectWslToolPlugins(string distro)
    {
        var names = plugins.SelectMany(plugin => plugin.Commands).ToArray();
        const string scan = "for tool do if command -v \"$tool\" >/dev/null 2>&1; then printf '%s\\n' \"$tool\"; fi; done";
        var detected = (await Wsl.InDistroWithTimeout(distro, 8,
            new[] { "sh", "-c", scan, "check-tools" }.Concat(names).ToArray())).RequireSuccess();
        var present = new HashSet<string>(detected.Split('\n').Select(line => line.Trim()), StringComparer.Ordinal);
        UpdateWslToolPlugins(names.ToDictionary(name => name, present.Contains, StringComparer.Ordinal));
    }

    private static bool IsActive(Process process) => process != null && !process.HasExited;

    private void UpdatePluginActions(PluginEntry selection = null)
    {
        if (usePlugin == null || renderingPlugins) return;
        var plugin = selection ?? SelectedPlugin();
        var id = plugin?.Id;
        var tool = plugin?.IsWslTool == true;
        var enabled = plugin != null && (tool || pluginPreferences.Enabled(plugin.Id));
        var service = id == "ollama-windows" || id == "ollama-wsl";
        var distro = distros.SelectedItems.Count == 0 ? null : Current();
        var check = distro == null ? null : Verified(distro);
        var plan = tool && check != null && plugin.Checked ? PackagePlan.ForWsl(distro?.Name, check?.DistroId,
            plugin.Commands.ToDictionary(name => name, name => wslPluginTools[name], StringComparer.Ordinal)) : null;

        usePlugin.Text = id == "codex" ? "接入项目…" : id == "vscode" ? "打开项目…" :
            service ? (plugin.ServiceVersion == null ? "启动服务" : "检查服务") : "使用";
        usePlugin.Visible = plugin != null && !tool && enabled && (plugin.Installed || plugin.ServiceVersion != null);
        usePlugin.Enabled = !busy && (id == "ollama-windows" || CanAdapt() && (service || profiles.SelectedItem != null));
        togglePlugin.Text = enabled ? "停用" : "启用";
        togglePlugin.Visible = plugin != null && !tool;
        togglePlugin.Enabled = !busy;
        sourcePlugin.Visible = plugin != null;
        sourcePlugin.Enabled = !busy;
        var matchesBatch = pluginFilter.SelectedIndex == 1 && plan?.Command != null && plan.Command == packagePlan?.Command;
        installPlugin.Text = "查看安装计划…";
        installPlugin.Visible = enabled && (tool ? plan?.Command != null && !matchesBatch : plugin?.Package != null && plugin.Checked && !plugin.Installed && plugin.ServiceVersion == null);
        installPlugin.Enabled = !busy;
        stopPlugin.Visible = id == "ollama-windows" && IsActive(ownedOllama);
        stopPlugin.Enabled = !busy;
        modelsPlugin.Visible = service && enabled && plugin.ServiceVersion != null;
        modelsPlugin.Enabled = !busy && (id == "ollama-windows" || CanAdapt());
        applyButton.Visible = pluginFilter.SelectedIndex == 1 && packagePlan?.HasMissing == true;
        applyButton.Enabled = !busy && CanAdapt() && packagePlan?.HasMissing == true;
        applyButton.Text = packagePlan?.Install.Length == 1 ? "查看 " + packagePlan.Install[0] + " 安装计划…" : "查看项目安装计划…";
        if (plugin == null) pluginDetails.Text = pluginList.Items.Count > 0 ? "请选择插件查看详情。" :
            pluginFilter.SelectedIndex == 1 && packagePlan?.Manual.Length > 0 ? "需要手动处理：" + string.Join("、", packagePlan.Manual) :
            pluginFilter.SelectedIndex == 1 && packagePlan?.Command != null ? "当前预设可通过下方的软件包计划补齐依赖。" : "此筛选下没有插件。";
        else if (tool)
        {
            pluginDetails.Text = check == null ? "先检查所选 WSL，再检测或安装此工具。" :
                !plugin.Checked ? "待检测命令：" + string.Join("、", plugin.Commands) :
                plugin.Installed ? "已在 WSL PATH 找到：" + string.Join("、", plugin.Commands) :
                plan?.Install.Length > 0 ? "可安装：" + string.Join("、", plan.Install) : "请按官方来源补齐所缺工具。";
        }
        else pluginDetails.Text = plugin.Name + " · " + plugin.State + (enabled ? "" : " · 已在管理器停用");
    }

    private async Task RefreshPlugins()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Plugin("ollama-windows");
        windows.Executable = PluginCatalog.WindowsExecutable("ollama.exe", Path.Combine(local, "Programs", "Ollama", "ollama.exe"));
        windows.Installed = windows.Executable != null;
        windows.ServiceVersion = await PluginCatalog.WindowsOllamaVersion();
        windows.Checked = true;
        var codex = Plugin("codex");
        codex.Installed = PluginCatalog.HasCodex(local);
        codex.Checked = true;
        var editor = Plugin("vscode");
        editor.Installed = PluginCatalog.WindowsExecutable("Code.exe",
            Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe")) != null;
        editor.Checked = true;
        var linux = Plugin("ollama-wsl");
        linux.Checked = false;
        linux.Installed = false;
        linux.ServiceVersion = null;
        if (distros.SelectedItems.Count > 0 && Verified(Current()) != null)
        {
            try { await DetectWslToolPlugins(Current().Name); }
            catch (Exception error)
            {
                foreach (var plugin in plugins.Where(item => item.IsWslTool))
                {
                    foreach (var name in plugin.Commands) wslPluginTools.Remove(name);
                    plugin.Checked = plugin.Installed = false;
                }
                Log("WSL 工具检测未完成 · " + error.Message);
            }
        }
        if (distros.SelectedItems.Count > 0 && CanAdapt())
        {
            var distro = Current().Name;
            try
            {
                var executable = await Wsl.InDistroWithTimeout(distro, 8, "sh", "-c", "command -v ollama");
                linux.Installed = executable.ExitCode == 0;
                var version = await Wsl.InDistroWithTimeout(distro, 8, "python3", "-B", "-c",
                    LocalAiScript(), "--version");
                if (version.ExitCode == 0)
                {
                    var fields = Workstation.Json.Deserialize<Dictionary<string, string>>(version.Output);
                    if (fields != null && fields.TryGetValue("version", out var text) && !string.IsNullOrWhiteSpace(text))
                        linux.ServiceVersion = text.Trim();
                }
                linux.Checked = true;
            }
            catch (TimeoutException) { Log("WSL 插件检测超时。"); }
        }
        else Log("完成所选发行版的初始检查后可检测 WSL 插件。");
        Log("Ollama · Windows · " + windows.State + (windows.Installed && windows.ServiceVersion == null ? "，默认服务未响应" : ""));
        if (linux.Checked) Log("Ollama · " + Current().Name + " · " + linux.State);
        RenderPlugins();
    }

    private Task TogglePlugin()
    {
        var plugin = SelectedPlugin();
        if (plugin == null) return Task.CompletedTask;
        pluginPreferences.SetEnabled(plugin.Id, !pluginPreferences.Enabled(plugin.Id));
        Log(plugin.Name + " · " + (pluginPreferences.Enabled(plugin.Id) ? "已在管理器启用" : "已在管理器停用"));
        RenderPlugins();
        return Task.CompletedTask;
    }

    private async Task UsePlugin()
    {
        var plugin = SelectedPlugin();
        if (plugin == null || !pluginPreferences.Enabled(plugin.Id)) return;
        switch (plugin.Id)
        {
            case "ollama-windows":
                var detected = await PluginCatalog.WindowsOllamaVersion();
                if (detected != null) { Log("Windows Ollama 服务可访问 · " + detected); break; }
                if (plugin.Executable == null) throw new InvalidOperationException("请先安装并检测 Ollama。");
                if (IsActive(ownedOllama)) { Log("Ollama 正在启动，请稍后检测。"); break; }
                ownedOllama?.Dispose();
                ownedOllama = PluginCatalog.StartWindowsOllama(plugin.Executable);
                Log("已启动 Windows Ollama · 回环地址 127.0.0.1:11434");
                await Task.Delay(500);
                await RefreshPlugins();
                break;
            case "ollama-wsl":
                if (plugin.ServiceVersion != null) { Log("WSL 可访问 Ollama 服务 · " + plugin.ServiceVersion); break; }
                await OpenTerminal(true);
                break;
            case "codex": await Adapt(); RenderPlugins(); break;
            case "vscode": await OpenEditor(); break;
        }
    }

    private async Task StopPlugin()
    {
        if (!IsActive(ownedOllama) || !Confirm("停止本次由管理器启动的 Windows Ollama？运行中的请求会中断。")) return;
        ownedOllama.Kill();
        await Task.Run(() => ownedOllama.WaitForExit(5000));
        if (ownedOllama.HasExited) { ownedOllama.Dispose(); ownedOllama = null; }
        await RefreshPlugins();
    }

    private async Task ShowOllamaModels()
    {
        var plugin = SelectedPlugin();
        if (plugin == null || !pluginPreferences.Enabled(plugin.Id) || plugin.ServiceVersion == null) return;
        var windows = plugin.Id == "ollama-windows";
        if (!windows && (plugin.Id != "ollama-wsl" || !CanAdapt())) return;
        var target = windows ? "Windows" : Current().Name;
        var inventory = windows ? await PluginCatalog.ListWindowsOllama() :
            Workstation.Json.Deserialize<OllamaInventory>((await Wsl.InDistroWithTimeout(target, 65,
                "python3", "-B", "-c", LocalAiScript(), "--models")).RequireSuccess());
        if (inventory?.status != "ok")
        {
            Log("Ollama · " + target + " · 无法读取模型列表（" + (inventory?.status ?? "invalid_response") + "）");
            return;
        }
        OllamaModel model;
        using (var dialog = new OllamaModelsDialog(target, inventory.models ?? new OllamaModel[0], Font))
            model = dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedModel : null;
        if (model == null) return;
        if (!model.loaded && !Confirm("加载并测试 " + target + " 已安装的模型「" + model.name + "」？此操作会使用本机内存或显存。")) return;
        output.Clear();
        Log("Ollama · " + target + " · " + model.name);
        var result = windows ? await PluginCatalog.CheckWindowsOllamaModel(model.name) :
            Workstation.Json.Deserialize<Dictionary<string, object>>((await Wsl.InDistroWithTimeout(target, 100,
                "python3", "-B", "-c", LocalAiScript(), "--model", model.name)).RequireSuccess());
        var status = (string)result["status"];
        report.LocalAi = status == "ok" ? "已满足" : status == "service_unavailable" || status == "model_not_installed" ? "缺少" : "验证失败";
        report.LocalAiEvidence = target + " · " + model.name + " · " + status;
        report.RecordLocalAi(target, result);
        Log(report.LocalAiEvidence);
        LogLocalAiMetrics(result);
        RenderReport();
    }

    private async Task InstallPlugin()
    {
        var plugin = SelectedPlugin();
        if (plugin == null) return;
        if (plugin.IsWslTool)
        {
            var distro = Current();
            var check = Verified(distro);
            if (check == null) throw new InvalidOperationException("请先检查所选 WSL。");
            var affectsProject = CanAdapt() && report.Probe?.tools != null;
            await ReviewPackages(null, async () =>
            {
                await DetectEnvironment(distro);
                return PackagePlan.ForWsl(distro.Name, Verified(distro).DistroId,
                    plugin.Commands.ToDictionary(name => name, name => wslPluginTools[name], StringComparer.Ordinal));
            }, RunWslPackage, affectsProject, affectsProject ? RefreshCurrentProjectPlan : (Func<Task>)null);
            return;
        }

        if (plugin.Package == null || !pluginPreferences.Enabled(plugin.Id)) return;
        await ReviewPackages(null, async () =>
        {
            await RefreshPlugins();
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var winget = PluginCatalog.WindowsExecutable("winget.exe", Path.Combine(local, "Microsoft", "WindowsApps", "winget.exe"));
            return PackagePlan.ForWindows("Windows · " + plugin.Name, plugin.Package, plugin.Installed || plugin.ServiceVersion != null, winget);
        }, (plan, arguments) => RunPackageProcess(plan.Executable, arguments.Skip(1)), false);
    }

    private Task OpenPluginSource()
    {
        var plugin = SelectedPlugin();
        if (plugin != null) Process.Start(new ProcessStartInfo(plugin.Source) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    }

    private Label Heading(string text)
    {
        return new Label { Text = text, Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold),
            ForeColor = Color.FromArgb(24, 41, 66), TextAlign = ContentAlignment.MiddleLeft };
    }

    private Button Add(Control parent, string text, string description, Func<Task> action, bool primary = false)
    {
        var button = new Button { Text = text };
        StyleButton(button, primary);
        button.Click += async (_, __) => await Run(description, action);
        actions.Add(button);
        parent.Controls.Add(button);
        return button;
    }

    private async Task Run(string description, Func<Task> action)
    {
        if (busy) return;
        busy = true;
        distros.Enabled = workspace.Enabled = profiles.Enabled = pluginList.Enabled = pluginFilter.Enabled = false;
        foreach (var button in actions) button.Enabled = false;
        var pendingStatus = description + "…";
        status.Text = pendingStatus;
        try
        {
            await action();
            if (status.Text == pendingStatus) status.Text = description + "结束";
        }
        catch (Exception error)
        {
            var result = ProjectResult.TransportFailure("desktop", null, error);
            LogDiagnostics(result);
            Log(error.Message);
            status.Text = description + "未完成";
            ShowLog(true);
        }
        finally
        {
            busy = false;
            distros.Enabled = workspace.Enabled = profiles.Enabled = pluginList.Enabled = pluginFilter.Enabled = true;
            foreach (var button in actions) button.Enabled = true;
            UpdateStage();
            if (closeAfterRun)
            {
                closeAfterRun = false;
                BeginInvoke(new Action(Close));
            }
        }
    }

    private void RequestProjectStop()
    {
        if (projectStop == null || projectStop.IsCancellationRequested) return;
        cancelTask.Enabled = false;
        status.Text = "正在取消 · 等待项目进程退出";
        projectCancellationRequested = true;
        projectStop.Cancel();
    }

    private void Log(string line)
    {
        var normalized = line.TrimEnd().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        output.AppendText(normalized + Environment.NewLine);
    }

    private void LoadProfiles()
    {
        profileLoadError = null;
        profiles.Items.Clear();
        try
        {
            var path = workspace.Text.Trim();
            if (path.Length == 0) return;
            if (!Workstation.IsProject(path))
            {
                profileLoadError = "缺少 workstation.json 或项目运行脚本。";
                return;
            }
            profiles.Items.AddRange(ProjectWorkflow.Profiles(path));
            if (profiles.Items.Count > 0) profiles.SelectedIndex = 0;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
            error is ArgumentException || error is InvalidOperationException)
        {
            profileLoadError = "读取项目配置失败 · " + error.Message;
        }
    }

    private void ResetReport()
    {
        report = new ProjectReport(distros.SelectedItems.Count == 0 ? null : Current().Name,
            workspace.Text.Trim(), profiles.SelectedItem as string);
        packagePlan = null;
        UpdateStage();
        RenderPlugins();
    }

    private void RenderReport()
    {
        projectState.Text = !CanAdapt() ? "请先在「WSL 管理」完成 WSL 2 和 Python 检查。" :
            profiles.SelectedItem == null ? "请选择包含 workstation.json 的项目目录与构建预设。" :
            report.Ready ? "项目已就绪 · 构建和测试均已通过" : "项目待验收";
        var missing = report.Probe?.tools?.Where(tool => !tool.Value).Select(tool => tool.Key).ToArray();
        var guidance = report.Blocker?.diagnostics?.FirstOrDefault()?.Guidance;
        dependencyState.Text = profileLoadError ?? (missing?.Length > 0 ? "缺少工具：" + string.Join("、", missing) :
            guidance != null ? "下一步 · " + guidance :
            report.Probe == null ? "选择「构建并测试」可依次运行检查、构建和测试。" :
            report.Probe.Passed ? "项目所需工具已就绪。" : "项目检查未通过，请查看下方结果和操作日志。");
        if (packagePlan?.Manual.Length > 0) dependencyState.Text += "  ·  需手动处理：" + string.Join("、", packagePlan.Manual);
        readiness.BeginUpdate();
        try
        {
            readiness.Items.Clear();
            AddResultRow("工具链", report.Probe);
            AddResultRow("构建", report.Build);
            AddResultRow("测试", report.Test);
            var codex = report.Codex;
            var state = codex == null ? "未验证" : codex == "disabled" ? "已停用" : codex == "already_registered" || codex == "registered" ? "已满足" :
                codex == "needs_registration" || codex == "no_profiles" ? "缺少" : "验证失败";
            var evidence = codex == "no_profiles" ? "缺少可注册的构建预设" : codex == "needs_registration" ? "可在插件管理中接入" :
                codex == "disabled" ? "可在插件管理中启用" : codex;
            readiness.Items.Add(new ListViewItem(new[] { "Codex 接入", state, evidence ?? "等待项目检查" }));
            readiness.Items.Add(new ListViewItem(new[] { "本地 AI", report.LocalAi ?? "未验证", report.LocalAiEvidence ?? "等待推理检查" }));
            var graphics = report.Probe?.graphics;
            if (graphics != null)
            {
                AddVulkanRow("WSL Vulkan", graphics.linux_vulkan);
                AddVulkanRow("宿主 Vulkan", graphics.windows_vulkan);
            }
        }
        finally { readiness.EndUpdate(); }
    }

    private void AddVulkanRow(string name, VulkanProbe result)
    {
        var state = result?.status == "ok" ? "已枚举" : result?.status == "no_devices" ? "无设备" : "未验证";
        readiness.Items.Add(new ListViewItem(new[] { name, state, result?.Evidence ?? "没有检查结果" }));
    }

    private void AddResultRow(string name, ProjectResult result)
    {
        var evidence = "尚未运行";
        if (result != null)
        {
            evidence = result.status;
            var diagnostics = result.diagnostics ?? new ProjectDiagnostic[0];
            if (diagnostics.Length > 0) evidence += " · " + string.Join("、", diagnostics.Select(issue => issue.code));
            if (result.exit_code.HasValue) evidence += " · 退出码 " + result.exit_code.Value;
            if (!string.IsNullOrWhiteSpace(result.message)) evidence += " · " + result.message.Replace('\n', ' ');
            else if (result.operation == "probe" && result.tools != null) evidence += " · " + string.Join(", ", result.tools.Keys);
        }
        var guidance = result?.diagnostics?.Select(issue => issue.Guidance) ?? Enumerable.Empty<string>();
        var row = new ListViewItem(new[] { name, ProjectWorkflow.DescribeStatus(result), evidence })
        { ToolTipText = string.Join(Environment.NewLine, new[] { evidence }.Concat(guidance)), Tag = result };
        if (result != null) row.ForeColor = result.Passed ? Color.FromArgb(15, 103, 71) : Color.FromArgb(144, 67, 14);
        readiness.Items.Add(row);
    }

    private static string LocalAiScript()
    {
        using (var stream = typeof(Manager).Assembly.GetManifestResourceStream("local_ai_check.py"))
        using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
    }

    private async Task CheckLocalAi()
    {
        if (!CanAdapt()) throw new InvalidOperationException("请先检查 WSL 环境。");
        var distro = Current().Name;
        output.Clear();
        Log("本地 AI 检查 · " + distro);
        try
        {
            var execution = new List<string> { "python3", "-B", "-c", LocalAiScript() };
            if (!pluginPreferences.Enabled("ollama-wsl")) execution.Add("--cuda-only");
            var raw = (await Wsl.InDistroWithTimeout(distro, 75, execution.ToArray())).RequireSuccess();
            var info = Workstation.Json.Deserialize<Dictionary<string, object>>(raw);
            var status = (string)info["status"];
            Log("WSL CUDA 设备 · " + (info["cuda_devices"] ?? "驱动库不可用"));
            var backend = "WSL";
            if ((status == "service_unavailable" || status == "no_local_model_loaded" || status == "disabled") && pluginPreferences.Enabled("ollama-windows"))
            {
                var windows = await PluginCatalog.CheckWindowsOllama();
                if ((string)windows["status"] != "service_unavailable" || status == "disabled")
                {
                    info = windows;
                    status = (string)info["status"];
                    backend = "Windows";
                }
            }
            report.LocalAi = status == "ok" ? "已满足" : status == "disabled" ? "已停用" :
                status == "service_unavailable" || status == "no_local_model_loaded" ? "缺少" : "验证失败";
            report.LocalAiEvidence = status == "service_unavailable" ? "已启用的 Ollama 本地服务未响应，可在插件管理中启动" :
                status == "no_local_model_loaded" ? backend + " 没有已加载的本地模型" :
                status == "disabled" ? "两项 Ollama 插件均已停用" : backend + " · " + status;
            Log(report.LocalAiEvidence);
            report.RecordLocalAi(backend, info);
            LogLocalAiMetrics(info);
        }
        catch (Exception error)
        {
            report.LocalAi = "验证失败";
            report.LocalAiEvidence = error.Message;
            report.RecordLocalAi("WSL", new Dictionary<string, object> { { "status", "launch_failed" } });
            Log(error.Message);
        }
        RenderReport();
    }

    private void LogLocalAiMetrics(Dictionary<string, object> info)
    {
        foreach (var item in new[] { "name", "digest", "context_length", "first_output_ms", "size_vram" })
            if (info.TryGetValue(item, out var metric)) Log(item + " · " + metric);
    }

    private Task BuildAndTest() => RunProject("all");

    private Task RunNextProjectAction()
    {
        switch (report.NextAction)
        {
            case "review_dependencies": return OpenProjectDependencies();
            case "export_report": return ExportReport();
            case "restore_project_files":
            case "check_configuration":
            case "select_workspace":
            case "check_runner":
            case "review_timeout":
            case "check_permissions":
            case "check_executable":
            case "review_step_log":
                ShowLog(true);
                status.Text = "已展开故障日志";
                return Task.CompletedTask;
            default: return BuildAndTest();
        }
    }

    private async Task RunProject(string operation)
    {
        projectCancellationRequested = false;
        var distro = Current();
        var path = ProjectPath();
        if (!(profiles.SelectedItem is string profile)) throw new InvalidOperationException("请选择构建预设。");
        if (!report.Matches(distro.Name, path, profile))
            report = new ProjectReport(distro.Name, path, profile);
        output.Clear();
        var linuxPath = await Wsl.LinuxPath(distro.Name, path);
        Log(distro.Name + " · " + linuxPath + " · " + profile);

        if (operation == "all")
        {
            await ProjectWorkflow.Verify(async stage =>
            {
                if (stage != "probe") return await RecordProjectOperation(report, distro.Name, linuxPath, profile, stage);
                await RefreshPlan(distro.Name, linuxPath, profile);
                return report.Probe;
            }, () => closeAfterRun || projectCancellationRequested);
            if (closeAfterRun) return;
            status.Text = report.Blocker?.status == "cancelled" ? "项目操作已取消" : report.Ready ? "项目验收通过" :
                projectCancellationRequested ? "当前步骤已结束，未启动后续阶段" : report.Probe?.Passed != true
                ? (report.Probe?.status == "dependency_missing" ? "项目依赖待处理" : "项目检查未通过") : report.Build?.Passed != true
                ? "构建失败，测试已跳过" : "项目测试失败";
            if (!report.Ready && report.Probe?.status != "dependency_missing") ShowLog(true);
            return;
        }

        if (operation == "probe" || report.Probe?.Passed != true)
        {
            await RefreshPlan(distro.Name, linuxPath, profile);
            if (operation == "probe")
            {
                try { report.Codex = await CheckCodex(distro.Name, path, linuxPath, false); }
                catch (Exception error) { report.Codex = "check_failed"; Log(error.Message); }
                RenderReport();
                return;
            }
            if (report.Probe?.Passed != true)
            {
                status.Text = report.Probe?.status == "dependency_missing" ? "项目依赖待处理" : "项目检查未通过";
                if (report.Probe?.status != "dependency_missing") ShowLog(true);
                return;
            }
        }

        if (closeAfterRun) return;
        var outcome = await RecordProjectOperation(report, distro.Name, linuxPath, profile, operation);
        status.Text = outcome.status == "cancelled" ? "项目操作已取消" : (operation == "build" ? "构建" : "测试") + (outcome.Passed ? "通过" : "未通过");
        if (!outcome.Passed) ShowLog(true);
    }

    private async Task RefreshPlan(string distro, string linuxPath, string profile)
    {
        packagePlan = null;
        await RecordProjectOperation(report, distro, linuxPath, profile, "probe");
        if (report.Probe.tools?.Count > 0)
        {
            packagePlan = PackagePlan.ForWsl(distro, Verified(Current())?.DistroId, report.Probe.tools);
            UpdateWslToolPlugins(report.Probe.graphics?.tools);
            UpdateWslToolPlugins(report.Probe.tools);
        }
        RenderReport();
        RenderPlugins();
    }

    private async Task OpenProjectDependencies()
    {
        pluginFilter.SelectedIndex = 1;
        ShowPage(2);
        if (report.Probe == null) await RunProject("probe");
    }

    private async Task ApplyPlan()
    {
        var previous = packagePlan;
        if (previous?.HasMissing != true) return;
        await ReviewPackages(previous, async () =>
        {
            await DetectEnvironment(Current());
            await RefreshCurrentProjectPlan();
            return packagePlan;
        }, RunWslPackage, true);
    }

    private async Task RefreshCurrentProjectPlan()
    {
        var distro = Current().Name;
        var path = ProjectPath();
        if (!(profiles.SelectedItem is string profile)) throw new InvalidOperationException("请选择构建预设。");
        var linuxPath = await Wsl.LinuxPath(distro, path);
        await RefreshPlan(distro, linuxPath, profile);
        if (report.Probe.status != "ok" && report.Probe.status != "dependency_missing")
            throw new InvalidOperationException("项目复检未完成，请查看操作日志。");
    }

    private async Task ReviewPackages(PackagePlan previous, Func<Task<PackagePlan>> inspect,
        Func<PackagePlan, string[], Task<int>> run, bool affectsProject, Func<Task> refreshProject = null)
    {
        var result = await PackageWorkflow.Apply(previous, inspect, ConfirmPackagePlan, run);
        switch (result.Status)
        {
            case "changed":
                Log("环境有变化，已更新安装计划。请重新查看后确认。");
                break;
            case "no_changes":
                if (result.After?.HasMissing == true) ConfirmPackagePlan(result.After);
                Log(result.After?.Manual.Length > 0
                    ? "需手动处理 · " + string.Join("、", result.After.Manual) : "当前没有待安装的软件包。");
                break;
            case "cancelled":
                Log("已取消安装。");
                return;
            case "executed":
                if (affectsProject)
                {
                    report.InvalidateBuild();
                    report.AppliedPackages = result.Packages;
                    report.PackageSteps = result.Steps;
                    report.PackageExitCode = result.Steps.LastOrDefault(step => step.status != "skipped")?.exit_code;
                    report.PendingPackages = null;
                }
                foreach (var step in result.Steps)
                    Log(step.step + " · " + (step.code ?? step.status) + (step.exit_code.HasValue ? " · 退出码 " + step.exit_code.Value : ""));
                if (result.RecheckError != null) Log("复检未完成 · " + result.RecheckError);
                else Log(result.After?.Install.Length > 0
                    ? "复检后仍缺少 · " + string.Join("、", result.After.Install) : "软件包复检已完成。");
                var projectRechecked = refreshProject == null && result.RecheckError == null;
                if (refreshProject != null)
                {
                    try { await refreshProject(); projectRechecked = true; }
                    catch (Exception error) { Log("项目复检未完成 · " + error.Message); }
                }
                if (affectsProject)
                {
                    if (projectRechecked) report.PendingPackages = packagePlan?.Install;
                    else
                    {
                        packagePlan = null;
                        report.Record(new ProjectResult { operation = "probe", status = "launch_failed", message = "安装后尚未完成项目复检。",
                            diagnostics = new[] { new ProjectDiagnostic { code = "package_recheck_failed", action = "check_runner", operation = "probe" } } });
                    }
                }
                break;
        }
        ShowLog(true);
    }

    private Task ExportReport()
    {
        var path = ProjectPath();
        if (!(profiles.SelectedItem is string profile)) throw new InvalidOperationException("请选择构建预设。");
        using (var dialog = new SaveFileDialog { FileName = "workstation-report.json", Filter = "JSON 报告 (*.json)|*.json", DefaultExt = "json" })
        {
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                File.WriteAllText(dialog.FileName, report.ToJson(new DirectoryInfo(path).Name, Current().Name, profile));
                Log("已导出项目就绪报告。");
            }
        }
        return Task.CompletedTask;
    }

    private async Task<ProjectResult> RecordProjectOperation(ProjectReport current, string distro, string path, string profile, string operation)
    {
        var stageName = operation == "probe" ? "检查" : operation == "build" ? "构建" : "测试";
        status.Text = "正在" + stageName + " · " + profile;
        var timer = Stopwatch.StartNew();
        ProjectResult result;
        var canStop = (operation == "build" || operation == "test") &&
            current.Probe?.capabilities?.Contains("cancel_on_stdin_eof") == true;
        using (var stop = canStop ? new CancellationTokenSource() : null)
        {
            projectStop = stop;
            cancelTask.Visible = cancelTask.Enabled = canStop;
            try { result = await ProjectWorkflow.Execute(distro, path, profile, operation, stop?.Token ?? CancellationToken.None); }
            catch (Exception error) { result = ProjectResult.TransportFailure(operation, profile, error); }
            finally
            {
                projectStop = null;
                cancelTask.Visible = cancelTask.Enabled = false;
            }
        }
        current.Record(result);
        Log(operation + " · " + result.status + (result.exit_code.HasValue ? " · 退出码 " + result.exit_code.Value : "") +
            " · " + timer.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
        LogDiagnostics(result);
        if (!string.IsNullOrWhiteSpace(result.message)) Log(result.message);
        if (!string.IsNullOrWhiteSpace(result.build_dir)) Log("构建目录 · " + result.build_dir);
        if (result.graphics != null) LogGraphics(result.graphics);
        foreach (var step in result.steps ?? new ProjectStep[0])
        {
            if (!string.IsNullOrWhiteSpace(step.stdout)) Log(step.stdout);
            if (!string.IsNullOrWhiteSpace(step.stderr)) Log(step.stderr);
        }
        RenderReport();
        status.Text = stageName + (result.status == "cancelled" ? "已取消" : result.Passed ? "通过" : "未通过");
        return result;
    }

    private void LogDiagnostics(ProjectResult result)
    {
        foreach (var issue in result.diagnostics ?? new ProjectDiagnostic[0])
            Log(issue.code + (issue.step.HasValue ? " · 步骤 " + issue.step : "") + " · " + issue.Guidance);
    }

    private void LogGraphics(GraphicsProbe graphics)
    {
        if (graphics.filesystem != null && graphics.filesystem.TryGetValue("type", out var mount) && mount != null)
        {
            Log("工作区文件系统 · " + mount);
            if (graphics.filesystem.TryGetValue("kind", out var kind) && kind == "windows_mount")
                Log("当前使用 Windows 挂载盘。大型 WSL 构建可考虑放在 Linux 文件系统。");
        }
        if (graphics.wslg != null && graphics.wslg.TryGetValue("status", out var wslg)) Log("WSLg 套接字检查 · " + wslg);
        if (graphics.tools != null)
            Log("可选图形工具 · " + string.Join("；", graphics.tools.Select(tool => tool.Key + (tool.Value ? " 可用" : " 未在 PATH 发现"))));
        if (graphics.linux_vulkan != null) Log("WSL Vulkan 设备 · " + graphics.linux_vulkan.Evidence);
        if (graphics.windows_vulkan != null) Log("Windows Vulkan 设备 · " + graphics.windows_vulkan.Evidence);
    }

    private Distro Current()
    {
        if (distros.SelectedItems.Count == 0) throw new InvalidOperationException("请先选择一个已安装的发行版。");
        return (Distro)distros.SelectedItems[0].Tag;
    }

    private EnvironmentCheck Verified(Distro distro)
    {
        return checks.TryGetValue(distro.Name, out var check) && check.Version == distro.Version ? check : null;
    }

    private bool CanAdapt()
    {
        if (distros.SelectedItems.Count == 0) return false;
        var check = Verified(Current());
        return check != null && check.Version == 2 && check.PythonReady;
    }

    private void UpdateStage()
    {
        var selected = distros.SelectedItems.Count == 0 ? null : Current();
        var check = selected == null ? null : Verified(selected);
        var ready = CanAdapt();
        var project = !busy && ready && profiles.SelectedItem != null;
        targetLabel.Text = selected == null ? "目标环境  ·  未选择 WSL 发行版" :
            "目标环境  ·  " + selected.Name + "  ·  WSL " + selected.Version + "  ·  " + (ready ? "环境已检查" : "待完成检查");
        distroTerminal.Enabled = distroStop.Enabled = !busy && selected != null;
        distroDefault.Enabled = !busy && selected != null && !selected.Default;
        projectNext.Enabled = !busy && ready;
        probeButton.Enabled = buildButton.Enabled = testButton.Enabled = runAllButton.Enabled = project;
        runAllButton.Text = report.NextAction == "review_dependencies" ? "处理依赖…" :
            report.NextAction == "export_report" ? "导出报告…" : report.NextAction == "run_build" || report.NextAction == "verify" || report.NextAction == "retry_operation"
            ? "构建并测试" : "查看故障…";
        browseDependencies.Enabled = project && report.Probe?.tools?.Any(tool => !tool.Value) == true;
        browseDependencies.Visible = report.NextAction != "review_dependencies";
        localAiButton.Enabled = !busy && ready;
        exportButton.Enabled = project && (report.Probe != null || report.LocalAi != null || report.Codex != null);
        exportButton.Visible = report.NextAction != "export_report";
        toolsButton.Enabled = !busy && check?.BasicTools?.HasMissing == true;
        if (selected == null) checkStatus.Text = "选择一个发行版开始，或从上方安装新发行版。";
        else if (check == null) checkStatus.Text = "检查 " + selected.Name + " 的版本、Python 和开发工具。";
        else if (check.Version != 2) checkStatus.Text = selected.Name + " 使用 WSL 1。项目操作需要 WSL 2。";
        else if (!check.PythonReady) checkStatus.Text = "项目操作需要 Python 3.11 或更新版本。";
        else checkStatus.Text = "环境已检查，可打开项目工作区。";
        wslSummary.Text = check?.Summary ?? "检查完成后在这里查看摘要，详细输出可在操作日志中展开。";
        RenderReport();
        UpdatePluginActions();
    }

    private async Task CheckEnvironment()
    {
        ResetReport();
        output.Clear();
        var distro = distros.SelectedItems.Count == 0 ? null : Current();
        if (distro != null) checks.Remove(distro.Name);
        var version = await Wsl.Run("--version");
        if (version.ExitCode == 0) Log(version.Output);
        var host = await Wsl.Run("--status");
        var statusText = (host.Output + host.Error).Trim();
        if (statusText.Length > 0) Log(statusText);
        if (distro == null)
        {
            Log("选择一个已安装的发行版继续。也可以从列表上方安装新发行版。");
            ShowLog(true);
            return;
        }
        await DetectEnvironment(distro);
    }

    private async Task<PackagePlan> DetectEnvironment(Distro distro)
    {
        checks.Remove(distro.Name);
        Log(distro.Name + "  ·  WSL " + distro.Version);
        var names = plugins.SelectMany(plugin => plugin.Commands).ToArray();
        var inventory = (await Wsl.InDistro(distro.Name,
            new[] { "sh", "-c", Workstation.Inventory, "check-environment" }.Concat(names).ToArray())).RequireSuccess();
        Log(inventory);
        var lines = inventory.Split('\n').Select(line => line.Trim()).ToArray();
        UpdateWslToolPlugins(names.ToDictionary(name => name, name => lines.Contains(name + " available"), StringComparer.Ordinal));
        RenderPlugins();
        var python = await Wsl.InDistro(distro.Name, "python3", "-c", "import sys; sys.exit(sys.version_info < (3, 11))");
        var distroId = lines.FirstOrDefault(line => line.StartsWith("distro=", StringComparison.Ordinal))?.Substring(7);
        var basic = PackagePlan.ForWsl(distro.Name, distroId, BasicTools.ToDictionary(tool => tool,
            tool => lines.Contains(tool + " available") && (tool != "python3" || python.ExitCode == 0), StringComparer.Ordinal));
        var complete = basic.Install.Length == 0 && basic.Manual.Length == 0;
        checks[distro.Name] = new EnvironmentCheck { Version = distro.Version, DistroId = distroId,
            PythonReady = python.ExitCode == 0, OllamaReady = lines.Contains("ollama available"),
            BasicTools = basic, Summary = "基础工具：" + (complete ? "齐全" : "有缺项") +
                (basic.Manual.Length > 0 ? "（手动补齐 " + string.Join("、", basic.Manual) + "）" : "") +
                "　·　WSLg：" + (lines.Contains("WSLg: available") ? "已检测" : "未发现") +
                "　·　GPU：" + (lines.Contains("GPU device: available") ? "已检测" : "未发现") };
        return basic;
    }

    private Task InstallTools()
    {
        var distro = Current();
        var previous = Verified(distro)?.BasicTools;
        if (previous == null) return Task.CompletedTask;
        var affectsProject = report.Probe != null;
        return ReviewPackages(previous, () => DetectEnvironment(distro), RunWslPackage, affectsProject,
            affectsProject ? RefreshCurrentProjectPlan : (Func<Task>)null);
    }

    private static Task<int> RunWslPackage(PackagePlan plan, string[] arguments) =>
        RunPackageProcess(Wsl.Exe, new[] { "-d", plan.Target, "--cd", "~", "--exec" }.Concat(arguments));

    private static async Task<int> RunPackageProcess(string executable, IEnumerable<string> arguments)
    {
        var start = Wsl.StartInfo(executable, arguments);
        start.UseShellExecute = true;
        using (var process = Process.Start(start))
        {
            if (process == null) throw new InvalidOperationException("无法启动软件包命令。");
            await Task.Run(() => process.WaitForExit());
            return process.ExitCode;
        }
    }

    private async Task RefreshList()
    {
        var selected = distros.SelectedItems.Count == 0 ? null : Current().Name;
        var listing = await Wsl.Run("--list", "--verbose");
        if (listing.ExitCode != 0)
        {
            distros.Items.Clear();
            Log("无法列出发行版。如尚未安装，可使用「安装发行版」。");
            listing.RequireSuccess();
        }
        var entries = Wsl.ParseList(listing.Output);
        var installed = new HashSet<string>(entries.Select(distro => distro.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var name in checks.Keys.Where(name => !installed.Contains(name)).ToArray()) checks.Remove(name);
        refreshingDistros = true;
        distros.BeginUpdate();
        try
        {
            distros.Items.Clear();
            foreach (var distro in entries)
            {
                var row = new ListViewItem(new[] { distro.Name + (distro.Default ? "  ★" : ""),
                    distro.State == "Running" ? "运行中" : distro.State == "Stopped" ? "已停止" : distro.State,
                    "WSL " + distro.Version }) { Tag = distro };
                distros.Items.Add(row);
                if (selected == null ? distro.Default : selected == distro.Name) row.Selected = true;
            }
            if (distros.SelectedItems.Count == 0 && distros.Items.Count > 0) distros.Items[0].Selected = true;
        }
        finally
        {
            distros.EndUpdate();
            refreshingDistros = false;
        }
        if (selected == null || distros.SelectedItems.Count == 0 || Current().Name != selected || Verified(Current()) == null)
        {
            ResetWslPlugins();
            ResetReport();
        }
        Log("已发现 " + entries.Length + " 个发行版。\n");
    }

    private Task OpenTerminal(bool ollama)
    {
        var name = Current().Name;
        var arguments = new List<string> { "-d", name, "--cd", "~" };
        if (ollama)
        {
            if (!Plugin("ollama-wsl").Installed && Verified(Current())?.OllamaReady != true)
                throw new InvalidOperationException("请先检查所选发行版，确认已安装 Ollama。");
            arguments.AddRange(new[] { "--exec", "env", "OLLAMA_HOST=127.0.0.1:11434", "OLLAMA_NO_CLOUD=1", "ollama", "serve" });
        }
        var start = Wsl.StartInfo(Wsl.Exe, arguments);
        start.UseShellExecute = true;
        Process.Start(start)?.Dispose();
        return Task.CompletedTask;
    }

    private bool Confirm(string text)
    {
        return MessageBox.Show(this, text, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.OK;
    }

    private async Task StopDistro()
    {
        var distro = Current();
        if (!Confirm("停止 " + distro.Name + " 会中断其中的进程。确认停止？")) return;
        (await Wsl.Run("--terminate", distro.Name)).RequireSuccess();
        await RefreshList();
    }

    private async Task SetDefault()
    {
        var distro = Current();
        if (distro.Default || !Confirm("将 " + distro.Name + " 设为 WSL 默认发行版？")) return;
        (await Wsl.Run("--set-default", distro.Name)).RequireSuccess();
        await RefreshList();
    }

    private async Task Install()
    {
        var listing = await Wsl.Run("--list", "--online");
        var names = Regex.Matches(listing.Output, @"(?m)^\s*([A-Za-z0-9][A-Za-z0-9_.-]*)[ \t]{2,}\S")
            .Cast<Match>().Select(m => m.Groups[1].Value).Where(n => n != "NAME").Distinct().ToArray();
        using (var dialog = new Form { Text = "安装 WSL 发行版", ClientSize = new Size(410, 135), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, Font = Font })
        {
            var select = new ComboBox { Left = 16, Top = 43, Width = 376 };
            select.Items.AddRange(names);
            if (names.Length > 0) select.SelectedIndex = 0;
            var label = new Label { Left = 16, Top = 14, AutoSize = true, Text = "选择或输入发行版 ID（例如 Ubuntu 或 Debian）" };
            var ok = new Button { Left = 215, Top = 92, Width = 85, Text = "继续", DialogResult = DialogResult.OK };
            var cancel = new Button { Left = 307, Top = 92, Width = 85, Text = "取消", DialogResult = DialogResult.Cancel };
            dialog.Controls.AddRange(new Control[] { label, select, ok, cancel });
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var distro = select.Text.Trim();
            if (!Regex.IsMatch(distro, @"^[A-Za-z0-9][A-Za-z0-9_.-]*$")) throw new InvalidOperationException("发行版 ID 无效。");
            if (distros.Items.Cast<ListViewItem>().Any(row => ((Distro)row.Tag).Name.Equals(distro, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("该发行版已经安装。");
            if (!Confirm("安装 " + distro + " 会下载发行版并可能启用 Windows 功能。确认继续？")) return;
            checks.Remove(distro);
            await CompleteSetup(await Wsl.Elevated("--install", "--distribution", distro, "--no-launch"), distro);
        }
    }

    private async Task UpdateWsl()
    {
        if (Confirm("通过 Windows 更新渠道安装 WSL 更新？"))
            await CompleteSetup(await Wsl.Elevated("--update"), null);
    }

    private async Task CompleteSetup(int code, string installed)
    {
        if (installed == null && (code == 0 || code == 3010)) checks.Clear();
        if (code == 3010) { Log("操作已完成。Windows 要求重新启动。"); return; }
        if (code != 0) throw new InvalidOperationException("安装命令退出码 " + code + "，请查看打开的 WSL 窗口。");
        Log(installed != null ? "安装命令已完成。若刚启用 WSL，请先重启 Windows；随后打开新发行版的终端完成初始化，再检查环境。" : "更新完成，请重新检查发行版环境。");
        await RefreshList();
        if (installed != null)
        {
            var row = distros.Items.Cast<ListViewItem>().FirstOrDefault(item => ((Distro)item.Tag).Name.Equals(installed, StringComparison.OrdinalIgnoreCase));
            if (row != null) { row.Selected = true; row.EnsureVisible(); }
            ShowPage(0);
        }
    }

    private async Task Adapt()
    {
        var distro = Current();
        var path = ProjectPath();
        output.Clear();
        var linuxPath = await Wsl.LinuxPath(distro.Name, path);
        Log("项目路径  ·  " + linuxPath);
        report.Codex = await CheckCodex(distro.Name, path, linuxPath, true);
        var result = report.Codex;
        if (result == "already_registered") Log("Codex 已适配当前工作区和预设。");
        else if (result == "registered") Log("Codex 接入已保存。重启 Codex 后在项目会话中使用。");
        else if (result == "registration_conflict") Log("Codex 中已有不同的工作站注册，已保留该配置。请检查现有注册。");
        else if (result == "no_profiles") Log("没有可用的项目构建预设。");
        else if (result != "needs_registration") throw new InvalidOperationException("Codex 适配返回未知结果。");
        RenderReport();
    }

    private string ProjectPath()
    {
        if (!CanAdapt()) throw new InvalidOperationException("请先完成所选发行版的初始检查。项目适配需要 WSL 2 和 Python 3.11。");
        var path = Path.GetFullPath(workspace.Text.Trim());
        if (!Workstation.IsProject(path)) throw new InvalidOperationException("请选择包含 workstation.json 和工具脚本的项目根目录。");
        return path;
    }

    private async Task<string> CheckCodex(string distro, string path, string linuxPath, bool register)
    {
        if (!pluginPreferences.Enabled("codex")) return "disabled";
        var available = await Workstation.AvailableProfiles(distro, path, linuxPath, register ? (Action<string>)Log : _ => { });
        if (available.Length == 0) return "no_profiles";
        var helper = await Wsl.LinuxPath(distro, Path.Combine(AppDirectory, "register_codex.py"));
        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home)) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var config = await Wsl.LinuxPath(distro, Path.GetFullPath(Path.Combine(home, "config.toml")));
        var prefix = new[] { "python3", "-B", helper };
        var args = new[] { config, distro, linuxPath }.Concat(available);
        var result = (await Wsl.InDistro(distro, prefix.Concat(new[] { "--check" }).Concat(args).ToArray())).RequireSuccess().Trim();
        if (register && result == "needs_registration" && Confirm("将可用预设 " + string.Join("、", available) + " 注册到当前 Windows 用户的 Codex？已有配置会保留。"))
        {
            result = (await Wsl.InDistro(distro, prefix.Concat(args).ToArray())).RequireSuccess().Trim();
        }
        return result;
    }

    private Task PickProject()
    {
        using (var picker = new FolderBrowserDialog { Description = "选择可信项目的根目录", ShowNewFolderButton = false })
        {
            if (Directory.Exists(workspace.Text)) picker.SelectedPath = workspace.Text;
            if (picker.ShowDialog(this) == DialogResult.OK) workspace.Text = picker.SelectedPath;
        }
        return Task.CompletedTask;
    }

    private async Task OpenEditor()
    {
        if (!CanAdapt()) throw new InvalidOperationException("请先完成初始环境检查。");
        var distro = Current();
        var path = Path.GetFullPath(workspace.Text.Trim());
        if (!Workstation.IsProject(path)) throw new InvalidOperationException("请先选择项目根目录。");
        if (!Confirm("用 VS Code 的 WSL 窗口打开项目？首次连接可能会安装 VS Code Server。")) return;
        var linux = await Wsl.LinuxPath(distro.Name, path);
        (await Wsl.Run("-d", distro.Name, "--cd", linux, "--exec", "code", ".")).RequireSuccess();
        Log("已请求 VS Code 打开 WSL 项目。");
    }

    private static string FindProject()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppDirectory })
            for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
                if (Workstation.IsProject(folder.FullName)) return folder.FullName;
        return "";
    }

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Manager());
    }
}
