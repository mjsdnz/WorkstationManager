using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Workstation
{
    internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    internal const string Inventory = "if test -r /etc/os-release; then . /etc/os-release; printf 'distro=%s\\n' \"$ID\"; fi; " +
        "uname -r; for tool in python3 git make g++ clang++ cmake gdb vulkaninfo ollama; do " +
        "if command -v \"$tool\" >/dev/null 2>&1; then printf '%s available\\n' \"$tool\"; " +
        "else printf '%s missing\\n' \"$tool\"; fi; done; " +
        "if test -e /dev/dxg; then echo 'GPU device: available'; else echo 'GPU device: absent'; fi; " +
        "if test -d /mnt/wslg; then echo 'WSLg: available'; else echo 'WSLg: absent'; fi";

    internal static string ToolInstallCommand(string id)
    {
        switch (id)
        {
            case "arch": return "sudo pacman -Syu --needed python git gcc make";
            case "ubuntu":
            case "debian": return "sudo apt-get update && sudo apt-get install python3 git g++ make";
            case "fedora": return "sudo dnf install python3 git gcc-c++ make";
            default: return null;
        }
    }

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

    internal static void Install(string source, string directory, string programs, string workspace)
    {
        var files = new[] { "WorkstationManager.exe", "WorkstationManager.exe.config", "register_codex.py" };
        foreach (var file in files)
            if (!File.Exists(Path.Combine(source, file))) throw new FileNotFoundException("安装包缺少 " + file);
        Directory.CreateDirectory(directory);
        foreach (var file in files)
        {
            var from = Path.Combine(source, file);
            var to = Path.Combine(directory, file);
            if (!from.Equals(to, StringComparison.OrdinalIgnoreCase)) File.Copy(from, to, true);
        }
        Directory.CreateDirectory(programs);
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        var link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
            new object[] { Path.Combine(programs, "开发工作站管理器.lnk") });
        var linkType = link.GetType();
        linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { Path.Combine(directory, "WorkstationManager.exe") });
        linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link,
            new object[] { Directory.Exists(workspace) ? Path.GetFullPath(workspace) : directory });
        linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }
}

internal sealed class Manager : Form
{
    private sealed class EnvironmentCheck
    {
        public int Version;
        public string DistroId;
        public bool PythonReady;
        public bool OllamaReady;
        public bool BasicToolsReady;
    }

    private static readonly string AppDirectory = Path.GetDirectoryName(typeof(Manager).Assembly.Location);
    private readonly ListView distros = new ListView();
    private readonly TextBox workspace = new TextBox();
    private readonly TextBox output = new TextBox();
    private readonly Label status = new Label();
    private readonly Label checkStatus = new Label();
    private readonly TabControl stages = new TabControl();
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
    private ProjectReport report = new ProjectReport();
    private PackagePlan packagePlan;
    private readonly Dictionary<string, EnvironmentCheck> checks = new Dictionary<string, EnvironmentCheck>(StringComparer.OrdinalIgnoreCase);
    private Button toolsButton;
    private Button probeButton;
    private Button buildButton;
    private Button testButton;
    private Button planButton;
    private Button applyButton;
    private Button localAiButton;
    private Button exportButton;
    private bool busy;
    private readonly List<Button> actions = new List<Button>();

    internal Manager()
    {
        Text = "开发工作站管理器";
        Font = new Font("Microsoft YaHei UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(960, 690);
        ClientSize = new Size(1080, 720);
        BackColor = Color.FromArgb(241, 245, 249);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(18) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(17, 29, 49), Padding = new Padding(18, 10, 12, 6) };
        var subtitle = new Label { Text = "WSL 环境管理  ·  项目工具链  ·  本地 AI 接入", Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(191, 209, 235), TextAlign = ContentAlignment.TopLeft };
        var title = new Label { Text = "开发工作站", Dock = DockStyle.Top, Height = 42,
            Font = new Font(Font.FontFamily, 20, FontStyle.Bold), ForeColor = Color.White };
        header.Controls.Add(subtitle);
        header.Controls.Add(title);
        layout.Controls.Add(header, 0, 0);

        var body = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 0) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 365));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(body, 0, 1);
        body.Controls.Add(DistroPanel(), 0, 0);
        body.Controls.Add(WorkspacePanel(), 1, 0);
        status.Text = "就绪";
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.ForeColor = Color.FromArgb(51, 65, 85);
        layout.Controls.Add(status, 0, 2);
        Controls.Add(layout);
        workspace.Text = FindProject();
        LoadProfiles();
        workspace.TextChanged += (_, __) => { LoadProfiles(); ResetReport(); };
        profiles.SelectedIndexChanged += (_, __) => ResetReport();
        distros.SelectedIndexChanged += (_, __) => { Plugin("ollama-wsl").Checked = false; ResetReport(); RenderPlugins(); };
        RenderPlugins();
        UpdateStage();
        Shown += async (_, __) => await Run("读取发行版", RefreshList);
    }

    private Control DistroPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, BackColor = Color.White, Padding = new Padding(12) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 105));
        panel.Controls.Add(Heading("WSL 发行版"), 0, 0);
        distros.Dock = DockStyle.Fill;
        distros.View = View.Details;
        distros.MultiSelect = false;
        distros.HideSelection = false;
        distros.FullRowSelect = true;
        distros.Columns.Add("名称", 149);
        distros.Columns.Add("状态", 82);
        distros.Columns.Add("版本", 55);
        panel.Controls.Add(distros, 0, 1);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0) };
        Add(bar, "刷新", "读取发行版", RefreshList);
        Add(bar, "打开终端", "打开终端", () => OpenTerminal(false));
        Add(bar, "停止", "停止发行版", StopDistro);
        Add(bar, "设为默认", "更新默认发行版", SetDefault);
        Add(bar, "安装发行版", "安装 WSL", Install);
        Add(bar, "更新 WSL", "更新 WSL", UpdateWsl);
        panel.Controls.Add(bar, 0, 2);
        return panel;
    }

    private Control WorkspacePanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, BackColor = Color.White, Padding = new Padding(12) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 175));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stages.Dock = DockStyle.Fill;
        var initial = new TabPage("初始环境检查") { BackColor = Color.White };
        var adaptPage = new TabPage("项目与 AI 适配") { BackColor = Color.White };
        var pluginPage = new TabPage("插件管理") { BackColor = Color.White };
        stages.TabPages.Add(initial);
        stages.TabPages.Add(adaptPage);
        stages.TabPages.Add(pluginPage);
        stages.Selecting += (_, e) =>
        {
            if (e.TabPage == adaptPage && !CanAdapt()) e.Cancel = true;
        };
        stages.SelectedIndexChanged += (_, __) =>
            panel.RowStyles[0].Height = stages.SelectedTab == adaptPage ? 405 : stages.SelectedTab == pluginPage ? 325 : 175;
        pluginPage.Controls.Add(PluginPanel());
        var setup = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, Padding = new Padding(10) };
        setup.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        setup.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        checkStatus.Dock = DockStyle.Fill;
        checkStatus.ForeColor = Color.FromArgb(24, 41, 66);
        checkStatus.TextAlign = ContentAlignment.MiddleLeft;
        setup.Controls.Add(checkStatus, 0, 0);
        var setupActions = new FlowLayoutPanel { Dock = DockStyle.Fill };
        Add(setupActions, "检查 WSL 环境", "检查初始环境", CheckEnvironment);
        toolsButton = Add(setupActions, "补齐基础工具", "安装基础工具", InstallTools);
        Add(setupActions, "安装到本机", "安装管理器", InstallManager);
        setup.Controls.Add(setupActions, 0, 1);
        initial.Controls.Add(setup);

        var projectPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, Padding = new Padding(10) };
        projectPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        projectPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        projectPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        projectPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        projectPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        projectState.Dock = DockStyle.Fill;
        projectState.TextAlign = ContentAlignment.MiddleLeft;
        projectPanel.Controls.Add(projectState, 0, 0);
        var picker = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        picker.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        picker.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
        workspace.Dock = DockStyle.Fill;
        workspace.AccessibleName = "项目工作区路径";
        picker.Controls.Add(workspace, 0, 0);
        Add(picker, "选择项目…", "选择项目", PickProject);
        projectPanel.Controls.Add(picker, 0, 1);
        var profileBar = new FlowLayoutPanel { Dock = DockStyle.Fill };
        profileBar.Controls.Add(new Label { Text = "构建预设", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        profiles.DropDownStyle = ComboBoxStyle.DropDownList;
        profiles.Width = 210;
        profiles.AccessibleName = "构建预设";
        profileBar.Controls.Add(profiles);
        projectPanel.Controls.Add(profileBar, 0, 2);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 3, 0, 0) };
        probeButton = Add(bar, "检查项目", "检查项目环境", () => RunProject("probe"));
        buildButton = Add(bar, "构建", "构建项目", () => RunProject("build"));
        testButton = Add(bar, "测试", "测试项目", () => RunProject("test"));
        planButton = Add(bar, "适配计划", "生成适配计划", PreviewPlan);
        applyButton = Add(bar, "应用工具计划", "应用工具适配", ApplyPlan);
        localAiButton = Add(bar, "检查本地 AI", "验证本地 AI", CheckLocalAi);
        exportButton = Add(bar, "导出报告", "导出项目就绪报告", ExportReport);
        projectPanel.Controls.Add(bar, 0, 3);
        readiness.Dock = DockStyle.Fill;
        readiness.View = View.Details;
        readiness.FullRowSelect = true;
        readiness.AccessibleName = "项目就绪报告";
        readiness.Columns.Add("检查项", 105);
        readiness.Columns.Add("状态", 100);
        readiness.Columns.Add("证据", 400);
        projectPanel.Controls.Add(readiness, 0, 4);
        adaptPage.Controls.Add(projectPanel);
        panel.Controls.Add(stages, 0, 0);
        panel.Controls.Add(Heading("操作结果"), 0, 1);
        output.Dock = DockStyle.Fill;
        output.Multiline = true;
        output.ReadOnly = true;
        output.ScrollBars = ScrollBars.Vertical;
        output.Font = new Font("Consolas", 10);
        output.BackColor = Color.FromArgb(248, 250, 252);
        output.AccessibleName = "操作结果";
        panel.Controls.Add(output, 0, 2);
        return panel;
    }

    private Control PluginPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 3 };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        pluginHint.Dock = DockStyle.Fill;
        pluginHint.TextAlign = ContentAlignment.MiddleLeft;
        panel.Controls.Add(pluginHint, 0, 0);
        pluginList.Dock = DockStyle.Fill;
        pluginList.View = View.Details;
        pluginList.FullRowSelect = true;
        pluginList.MultiSelect = false;
        pluginList.HideSelection = false;
        pluginList.AccessibleName = "可选插件";
        pluginList.Columns.Add("插件", 140);
        pluginList.Columns.Add("环境", 132);
        pluginList.Columns.Add("检测状态", 145);
        pluginList.Columns.Add("偏好", 80);
        pluginList.SelectedIndexChanged += (_, __) => UpdatePluginActions();
        panel.Controls.Add(pluginList, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0) };
        Add(actions, "检测插件", "检测可选插件", RefreshPlugins);
        usePlugin = Add(actions, "使用", "使用插件", UsePlugin);
        stopPlugin = Add(actions, "停止服务", "停止本次启动的 Ollama", StopPlugin);
        modelsPlugin = Add(actions, "模型…", "查看 Ollama 本地模型", ShowOllamaModels);
        togglePlugin = Add(actions, "停用", "修改插件偏好", TogglePlugin);
        installPlugin = Add(actions, "WinGet 安装", "安装可选插件", InstallPlugin);
        sourcePlugin = Add(actions, "官方来源", "打开官方来源", OpenPluginSource);
        panel.Controls.Add(actions, 0, 2);
        return panel;
    }

    private PluginEntry SelectedPlugin() => pluginList.SelectedItems.Count == 0 ? null : (PluginEntry)pluginList.SelectedItems[0].Tag;
    private PluginEntry Plugin(string id) => plugins.First(plugin => plugin.Id == id);

    private void RenderPlugins()
    {
        var selected = SelectedPlugin()?.Id;
        var distro = distros.SelectedItems.Count == 0 ? "未选发行版" : Current().Name;
        pluginHint.Text = "可选能力 · 检测主机和所选 WSL。停用偏好仅影响本管理器。";
        pluginList.BeginUpdate();
        try
        {
            pluginList.Items.Clear();
            foreach (var plugin in plugins)
            {
                var state = plugin.Id == "codex" && plugin.Installed && (report.Codex == "registered" || report.Codex == "already_registered")
                    ? "项目已接入" : plugin.State;
                if (plugin.Checked && plugin.ServiceVersion != null) state += " · " + plugin.ServiceVersion;
                var scope = plugin.Id == "ollama-wsl" ? distro : plugin.Scope;
                var row = new ListViewItem(new[] { plugin.Name, scope, state, pluginPreferences.Enabled(plugin.Id) ? "启用" : "停用" }) { Tag = plugin };
                pluginList.Items.Add(row);
                if (plugin.Id == selected) row.Selected = true;
            }
            if (pluginList.SelectedItems.Count == 0) pluginList.Items[0].Selected = true;
        }
        finally { pluginList.EndUpdate(); }
        UpdatePluginActions();
    }

    private static bool IsActive(Process process) => process != null && !process.HasExited;

    private void UpdatePluginActions()
    {
        if (usePlugin == null) return;
        var plugin = SelectedPlugin();
        var enabled = plugin != null && pluginPreferences.Enabled(plugin.Id);
        var id = plugin?.Id;
        usePlugin.Text = id == "codex" ? "接入项目" : id == "vscode" ? "打开项目" :
            id == "ollama-windows" || id == "ollama-wsl" ? (plugin.ServiceVersion == null ? "启动服务" : "检查服务") : "使用";
        togglePlugin.Text = enabled ? "停用" : "启用";
        togglePlugin.Enabled = !busy && plugin != null;
        sourcePlugin.Enabled = !busy && plugin != null;
        installPlugin.Enabled = !busy && enabled && plugin?.Package != null && plugin.Checked && !plugin.Installed && plugin.ServiceVersion == null;
        usePlugin.Enabled = !busy && enabled && (plugin?.Installed == true || plugin?.ServiceVersion != null) &&
            (plugin.Id == "ollama-windows" || CanAdapt());
        stopPlugin.Enabled = !busy && plugin?.Id == "ollama-windows" && IsActive(ownedOllama);
        modelsPlugin.Enabled = !busy && enabled && plugin?.ServiceVersion != null &&
            (plugin.Id == "ollama-windows" || plugin.Id == "ollama-wsl" && CanAdapt());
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
        if (plugin?.Package == null || plugin.Installed || !pluginPreferences.Enabled(plugin.Id)) return;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winget = PluginCatalog.WindowsExecutable("winget.exe", Path.Combine(local, "Microsoft", "WindowsApps", "winget.exe"));
        if (winget == null) { Log("WinGet 不可用。可使用「官方来源」。"); return; }
        if (!Confirm("从 WinGet 安装 " + plugin.Name + "？\n\nwinget install --id " + plugin.Package + " --exact --source winget")) return;
        var start = Wsl.StartInfo(winget, new[] { "install", "--id", plugin.Package, "--exact", "--source", "winget" });
        start.UseShellExecute = true;
        using (var process = Process.Start(start))
        {
            await Task.Run(() => process.WaitForExit());
            Log("WinGet · 退出码 " + process.ExitCode);
        }
        await RefreshPlugins();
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

    private Button Add(Control parent, string text, string description, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(76, 34), Margin = new Padding(3) };
        button.Click += async (_, __) => await Run(description, action);
        actions.Add(button);
        parent.Controls.Add(button);
        return button;
    }

    private async Task Run(string description, Func<Task> action)
    {
        if (busy) return;
        busy = true;
        distros.Enabled = workspace.Enabled = profiles.Enabled = false;
        foreach (var button in actions) button.Enabled = false;
        status.Text = description + "…";
        try { await action(); status.Text = "就绪"; }
        catch (Exception error) { Log(error.Message); status.Text = description + "未完成"; }
        finally
        {
            busy = false;
            distros.Enabled = workspace.Enabled = profiles.Enabled = true;
            foreach (var button in actions) button.Enabled = true;
            UpdateStage();
        }
    }

    private void Log(string line)
    {
        var normalized = line.TrimEnd().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        output.AppendText(normalized + Environment.NewLine);
    }

    private void LoadProfiles()
    {
        profiles.Items.Clear();
        try
        {
            var path = workspace.Text.Trim();
            if (path.Length == 0 || !Workstation.IsProject(path)) return;
            profiles.Items.AddRange(ProjectWorkflow.Profiles(path));
            if (profiles.Items.Count > 0) profiles.SelectedIndex = 0;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }

    private void ResetReport()
    {
        report = new ProjectReport();
        packagePlan = null;
        UpdateStage();
    }

    private void RenderReport()
    {
        var distro = distros.SelectedItems.Count == 0 ? "未选择发行版" : Current().Name;
        projectState.Text = distro + "  ·  " + (profiles.SelectedItem ?? "未选择预设") + "  ·  " + (report.Ready ? "项目已就绪" : "项目待验收");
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
        if (readiness.ClientSize.Width > 220) readiness.Columns[2].Width = readiness.ClientSize.Width - 220;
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
            if (result.exit_code.HasValue) evidence += " · 退出码 " + result.exit_code.Value;
            if (!string.IsNullOrWhiteSpace(result.message)) evidence += " · " + result.message.Replace('\n', ' ');
            else if (result.operation == "probe" && result.tools != null) evidence += " · " + string.Join(", ", result.tools.Keys);
        }
        readiness.Items.Add(new ListViewItem(new[] { name, ProjectWorkflow.DescribeStatus(result), evidence }));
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

    private async Task RunProject(string operation)
    {
        var distro = Current();
        var path = ProjectPath();
        if (!(profiles.SelectedItem is string profile)) throw new InvalidOperationException("请选择构建预设。");
        var current = report;
        output.Clear();
        var linuxPath = await Wsl.LinuxPath(distro.Name, path);
        Log(distro.Name + " · " + linuxPath + " · " + profile);

        if (operation != "probe" && current.Probe?.Passed != true)
        {
            await RecordProjectOperation(current, distro.Name, linuxPath, profile, "probe");
            if (current.Probe?.Passed != true) return;
        }
        await RecordProjectOperation(current, distro.Name, linuxPath, profile, operation);
        if (operation == "probe")
        {
            packagePlan = null;
            try { current.Codex = await CheckCodex(distro.Name, path, linuxPath, false); }
            catch (Exception error) { current.Codex = "check_failed"; Log(error.Message); }
            RenderReport();
        }
    }

    private async Task RefreshPlan(string distro, string path, string profile)
    {
        packagePlan = null;
        var linux = await Wsl.LinuxPath(distro, path);
        await RecordProjectOperation(report, distro, linux, profile, "probe");
        if (report.Probe.tools == null || report.Probe.tools.Count == 0) return;
        packagePlan = PackagePlan.From(Verified(Current())?.DistroId, report.Probe.tools);
    }

    private async Task PreviewPlan()
    {
        var distro = Current().Name;
        var path = ProjectPath();
        if (!(profiles.SelectedItem is string profile)) throw new InvalidOperationException("请选择构建预设。");
        output.Clear();
        Log("适配计划 · " + distro + " · " + profile);
        await RefreshPlan(distro, path, profile);
        if (packagePlan == null) return;
        if (packagePlan.Present.Length > 0) Log("已满足，跳过 · " + string.Join("、", packagePlan.Present));
        if (packagePlan.Manual.Length > 0) Log("请手动补齐 · " + string.Join("、", packagePlan.Manual));
        if (packagePlan.Command == null) Log("没有可应用的包管理变更。");
        else
        {
            Log("目标发行版 · " + distro + " · 需要 sudo");
            Log("准备执行 · " + packagePlan.Command);
        }
    }

    private async Task ApplyPlan()
    {
        var approved = packagePlan?.Command;
        var distro = Current().Name;
        var path = ProjectPath();
        if (approved == null || !(profiles.SelectedItem is string profile)) throw new InvalidOperationException("请先生成适配计划。");
        await RefreshPlan(distro, path, profile);
        if (packagePlan?.Command != approved)
        {
            packagePlan = null;
            Log("环境已变化，请重新生成适配计划。");
            return;
        }
        if (!Confirm("在 " + distro + " 中执行以下命令？\n\n" + approved)) return;
        var approvedPlan = packagePlan;
        report = new ProjectReport { AppliedPackages = packagePlan.Install };
        packagePlan = null;
        report.PackageSteps = await approvedPlan.Execute(arguments => RunPackageProcess(distro, arguments));
        report.PackageExitCode = report.PackageSteps.LastOrDefault(step => step.status != "skipped")?.exit_code;
        foreach (var step in report.PackageSteps)
            Log(step.step + " · " + step.status + (step.exit_code.HasValue ? " · 退出码 " + step.exit_code.Value : ""));
        await RefreshPlan(distro, path, profile);
        report.PendingPackages = packagePlan?.Install;
        Log(packagePlan == null ? "复检未取得软件包状态。" :
            packagePlan.Command == null ? "已完成复检。" : "仍有待处理的软件包，请重新查看适配计划。");
        packagePlan = null;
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

    private async Task RecordProjectOperation(ProjectReport current, string distro, string path, string profile, string operation)
    {
        ProjectResult result;
        try { result = await ProjectWorkflow.Execute(distro, path, profile, operation); }
        catch (Exception error)
        {
            result = new ProjectResult { operation = operation, status = "launch_failed", message = error.Message };
        }
        current.Record(result);
        Log(operation + " · " + result.status + (result.exit_code.HasValue ? " · 退出码 " + result.exit_code.Value : ""));
        if (!string.IsNullOrWhiteSpace(result.message)) Log(result.message);
        if (!string.IsNullOrWhiteSpace(result.build_dir)) Log("构建目录 · " + result.build_dir);
        if (result.graphics != null) LogGraphics(result.graphics);
        foreach (var step in result.steps ?? new ProjectStep[0])
        {
            if (!string.IsNullOrWhiteSpace(step.stdout)) Log(step.stdout);
            if (!string.IsNullOrWhiteSpace(step.stderr)) Log(step.stderr);
        }
        RenderReport();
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
        if (!ready && stages.SelectedIndex == 1) stages.SelectedIndex = 0;
        probeButton.Enabled = buildButton.Enabled = testButton.Enabled = !busy && ready && profiles.SelectedItem != null;
        planButton.Enabled = probeButton.Enabled;
        applyButton.Enabled = planButton.Enabled && packagePlan?.Command != null;
        localAiButton.Enabled = !busy && ready;
        exportButton.Enabled = probeButton.Enabled;
        toolsButton.Enabled = !busy && check != null && !check.BasicToolsReady && Workstation.ToolInstallCommand(check.DistroId) != null;
        if (selected == null) checkStatus.Text = "先检查 Windows 的 WSL 状态。需要新系统时，在左侧选择「安装发行版」。";
        else if (check == null) checkStatus.Text = "当前选中 " + selected.Name + "。先检查 WSL 版本及发行版内的工具。";
        else if (check.Version != 2) checkStatus.Text = selected.Name + " 使用 WSL 1。项目适配需要 WSL 2。";
        else if (!check.PythonReady) checkStatus.Text = selected.Name + " 的 Codex 适配需要 Python 3.11 或更新版本。";
        else if (!check.BasicToolsReady) checkStatus.Text = selected.Name + " 已检查。可补齐基础工具，或使用项目已有的工具链。";
        else checkStatus.Text = selected.Name + " 已完成初始检查。可前往「项目与 AI 适配」。";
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
            Log("选择一个已安装的发行版继续。也可以从左侧安装新发行版。");
            return;
        }
        Log(distro.Name + "  ·  WSL " + distro.Version);
        var inventory = (await Wsl.InDistro(distro.Name, "sh", "-c", Workstation.Inventory)).RequireSuccess();
        Log(inventory);
        var lines = inventory.Split('\n').Select(line => line.Trim()).ToArray();
        var python = await Wsl.InDistro(distro.Name, "python3", "-c", "import sys; sys.exit(sys.version_info < (3, 11))");
        checks[distro.Name] = new EnvironmentCheck { Version = distro.Version,
            DistroId = lines.FirstOrDefault(line => line.StartsWith("distro=", StringComparison.Ordinal))?.Substring(7),
            PythonReady = python.ExitCode == 0, OllamaReady = lines.Contains("ollama available"),
            BasicToolsReady = new[] { "python3", "git", "make", "g++" }.All(tool => lines.Contains(tool + " available")) };
    }

    private async Task InstallTools()
    {
        var distro = Current();
        var check = Verified(distro);
        var command = Workstation.ToolInstallCommand(check?.DistroId);
        if (command == null) throw new InvalidOperationException("请先检查该发行版。此发行版可使用其原有的包管理工具。");
        if (!Confirm("在 " + distro.Name + " 中运行以下包管理命令？\n\n" + command + "\n\n命令在终端中运行，可在那里输入 sudo 密码。")) return;
        checks.Remove(distro.Name);
        var exit = await RunPackageProcess(distro.Name, new[] { "sh", "-c", command });
        if (exit != 0) throw new InvalidOperationException("包管理命令退出码 " + exit + "。请查看终端或重新检查环境。");
        if (distros.SelectedItems.Count > 0 && Current().Name == distro.Name) await CheckEnvironment();
        else Log("基础工具安装完成。请重新选择并检查 " + distro.Name + "。");
    }

    private static async Task<int> RunPackageProcess(string distro, string[] arguments)
    {
        var start = Wsl.StartInfo(Wsl.Exe, new[] { "-d", distro, "--cd", "~", "--exec" }.Concat(arguments));
        start.UseShellExecute = true;
        using (var process = Process.Start(start))
        {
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
        distros.Items.Clear();
        foreach (var distro in entries)
        {
            var row = new ListViewItem(new[] { distro.Name + (distro.Default ? "  ★" : ""), distro.State, "WSL " + distro.Version }) { Tag = distro };
            distros.Items.Add(row);
            if (selected == null ? distro.Default : selected == distro.Name) row.Selected = true;
        }
        if (distros.SelectedItems.Count == 0 && distros.Items.Count > 0) distros.Items[0].Selected = true;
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
            stages.SelectedIndex = 0;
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

    private Task InstallManager()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProjectFoundation", "WorkstationManager");
        if (!Confirm("将管理器安装到当前用户，并创建开始菜单快捷方式？\n" + directory)) return Task.CompletedTask;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        Workstation.Install(AppDirectory, directory, programs, workspace.Text);
        Log("已安装，可以从开始菜单打开「开发工作站管理器」。");
        return Task.CompletedTask;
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
