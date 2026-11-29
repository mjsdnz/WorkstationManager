using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Manager
{
    private static readonly Color Canvas = Color.FromArgb(238, 242, 248);
    private static readonly Color Ink = Color.FromArgb(22, 36, 58);
    private static readonly Color Muted = Color.FromArgb(77, 93, 115);
    private static readonly Color Accent = Color.FromArgb(30, 87, 195);
    private static readonly Color Rail = Color.FromArgb(22, 35, 58);
    private readonly Panel pageHost = new Panel { Dock = DockStyle.Fill };
    private readonly Label pageTitle = new Label();
    private readonly Label targetLabel = new Label();
    private readonly Button cancelTask = new Button { Text = "取消任务", Visible = false, Enabled = false };
    private readonly Label wslSummary = new Label();
    private readonly Label dependencyState = new Label();
    private readonly Label pluginDetails = new Label();
    private readonly ComboBox pluginFilter = new ComboBox();
    private readonly Button logToggle = new Button();
    private TableLayoutPanel dashboard;
    private Control[] pages;
    private Button[] navigation;
    private Button checkButton;
    private Button projectNext;
    private Button distroTerminal;
    private Button distroStop;
    private Button distroDefault;
    private Button runAllButton;
    private Button browseDependencies;

    private void CreateDashboard()
    {
        Text = "开发工作站管理器";
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(940, 690);
        ClientSize = new Size(1120, 755);
        BackColor = Canvas;
        ForeColor = Ink;

        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var rail = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Rail, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Margin = Padding.Empty, Padding = new Padding(12, 20, 12, 0) };
        rail.Controls.Add(new Label { Width = 157, Height = 55, Margin = Padding.Empty, Text = "开发工作站",
            Font = new Font(Font.FontFamily, 16, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleCenter });
        navigation = new[] { "WSL 管理", "项目工作区", "插件与 AI" }.Select((title, index) =>
        {
            var item = new Button { Text = title, Width = 157, Height = 44, FlatStyle = FlatStyle.Flat,
                Font = new Font(Font, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(13, 0, 0, 0), Margin = new Padding(1, 3, 0, 3) };
            item.FlatAppearance.BorderSize = 0;
            item.FlatAppearance.MouseOverBackColor = Color.FromArgb(49, 70, 106);
            item.UseVisualStyleBackColor = false;
            item.Click += (_, __) => ShowPage(index);
            rail.Controls.Add(item);
            return item;
        }).ToArray();
        shell.Controls.Add(rail, 0, 0);

        dashboard = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(23, 14, 23, 12), Margin = Padding.Empty };
        dashboard.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        dashboard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dashboard.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        dashboard.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        var masthead = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        masthead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        masthead.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        masthead.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        masthead.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pageTitle.Dock = DockStyle.Fill;
        pageTitle.Font = new Font(Font.FontFamily, 22, FontStyle.Bold);
        targetLabel.Dock = DockStyle.Fill;
        targetLabel.ForeColor = Muted;
        masthead.Controls.Add(pageTitle, 0, 0);
        masthead.Controls.Add(targetLabel, 0, 1);
        masthead.SetColumnSpan(targetLabel, 2);
        StyleButton(logToggle, false);
        logToggle.AutoSize = false;
        logToggle.Dock = DockStyle.Fill;
        logToggle.Click += (_, __) => ShowLog(!output.Visible);
        masthead.Controls.Add(logToggle, 1, 0);
        dashboard.Controls.Add(masthead, 0, 0);

        pages = new[] { EnvironmentPage(), ProjectPage(), PluginPanel() };
        foreach (var page in pages) pageHost.Controls.Add(page);
        dashboard.Controls.Add(pageHost, 0, 1);
        output.Dock = DockStyle.Fill;
        output.Multiline = true;
        output.ReadOnly = true;
        output.ScrollBars = ScrollBars.Both;
        output.WordWrap = false;
        output.Font = new Font("Consolas", 10);
        output.BackColor = Color.White;
        output.AccessibleName = "操作日志";
        dashboard.Controls.Add(output, 0, 2);

        status.Text = "就绪";
        TextRow(status);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        footer.Controls.Add(status, 0, 0);
        StyleButton(cancelTask, false);
        cancelTask.Dock = DockStyle.Fill;
        cancelTask.Click += (_, __) => RequestProjectStop();
        footer.Controls.Add(cancelTask, 1, 0);
        dashboard.Controls.Add(footer, 0, 3);
        shell.Controls.Add(dashboard, 1, 0);
        Controls.Add(shell);
        ShowPage(0);
        ShowLog(false);
    }

    private void ShowPage(int index)
    {
        pageTitle.Text = navigation[index].Text;
        for (var i = 0; i < pages.Length; i++)
        {
            pages[i].Visible = i == index;
            navigation[i].BackColor = i == index ? Accent : Rail;
        }
        pages[index].BringToFront();
        AcceptButton = index == 0 ? checkButton : null;
        if (index == 2) RenderPlugins();
    }

    private void ShowLog(bool visible)
    {
        dashboard.RowStyles[2].Height = visible ? 122 : 0;
        output.Visible = visible;
        logToggle.Text = visible ? "收起日志" : "操作日志";
    }

    private TableLayoutPanel Card(params float[] heights)
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = heights.Length,
            BackColor = Color.White, Margin = Padding.Empty, Padding = new Padding(15, 10, 15, 10) };
        foreach (var height in heights) card.RowStyles.Add(height < 0
            ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        return card;
    }

    private static FlowLayoutPanel Toolbar() => new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };

    private static void TextRow(Label label, bool emphasis = false)
    {
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.ForeColor = emphasis ? Ink : Muted;
        label.AutoEllipsis = true;
    }

    private static void SetupList(ListView list, string name, params (string Title, int Width)[] columns)
    {
        list.Dock = DockStyle.Fill;
        list.View = View.Details;
        list.MultiSelect = false;
        list.HideSelection = false;
        list.FullRowSelect = true;
        list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.AccessibleName = name;
        list.ShowItemToolTips = true;
        foreach (var column in columns) list.Columns.Add(column.Title, column.Width);
        list.Resize += (_, __) =>
        {
            var captured = columns.Take(columns.Length - 1).Sum(column => column.Width);
            list.Columns[columns.Length - 1].Width = Math.Max(columns.Last().Width, list.ClientSize.Width - captured - 18);
        };
    }

    private Control EnvironmentPage()
    {
        var card = Card(40, -1, 45, 42, 36, 46);
        var bar = Toolbar();
        Add(bar, "安装发行版…", "安装发行版", Install);
        Add(bar, "刷新列表", "读取发行版", RefreshList);
        Add(bar, "更新 WSL…", "更新 WSL", UpdateWsl);
        card.Controls.Add(bar, 0, 0);

        SetupList(distros, "WSL 发行版", ("发行版", 244), ("运行状态", 140), ("版本", 86));
        card.Controls.Add(distros, 0, 1);
        var manage = Toolbar();
        distroTerminal = Add(manage, "打开终端", "打开终端", () => OpenTerminal(false));
        distroStop = Add(manage, "停止发行版…", "停止发行版", StopDistro);
        distroDefault = Add(manage, "设为默认…", "更新默认发行版", SetDefault);
        card.Controls.Add(manage, 0, 2);
        TextRow(checkStatus, true);
        checkStatus.Font = new Font(Font, FontStyle.Bold);
        card.Controls.Add(checkStatus, 0, 3);
        TextRow(wslSummary);
        card.Controls.Add(wslSummary, 0, 4);
        var checks = Toolbar();
        checkButton = Add(checks, "检查 WSL 环境", "检查 WSL 环境", CheckEnvironment, true);
        toolsButton = Add(checks, "基础工具计划…", "查看基础工具计划", InstallTools);
        projectNext = Add(checks, "进入项目工作区", "打开项目工作区", () => { ShowPage(1); return Task.CompletedTask; });
        card.Controls.Add(checks, 0, 5);
        return card;
    }

    private Control ProjectPage()
    {
        var card = Card(31, 43, 40, 35, 39, 47, -1);
        card.Controls.Add(Heading("项目目录"), 0, 0);
        var picker = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        picker.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        picker.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 117));
        workspace.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        workspace.AccessibleName = "项目目录";
        picker.Controls.Add(workspace, 0, 0);
        Add(picker, "浏览…", "选择项目", PickProject);
        card.Controls.Add(picker, 0, 1);
        var profileBar = Toolbar();
        profileBar.Controls.Add(new Label { Text = "构建预设", AutoSize = true, Margin = new Padding(3, 8, 6, 0) });
        profiles.DropDownStyle = ComboBoxStyle.DropDownList;
        profiles.Width = 242;
        profiles.AccessibleName = "构建预设";
        profileBar.Controls.Add(profiles);
        card.Controls.Add(profileBar, 0, 2);
        TextRow(projectState, true);
        projectState.Font = new Font(Font, FontStyle.Bold);
        card.Controls.Add(projectState, 0, 3);
        TextRow(dependencyState);
        card.Controls.Add(dependencyState, 0, 4);

        SetupList(readiness, "项目就绪报告", ("检查项", 145), ("状态", 110), ("证据", 140));
        readiness.ItemActivate += (_, __) =>
        {
            if (readiness.SelectedItems.Count > 0 && readiness.SelectedItems[0].Tag is ProjectResult result && !result.Passed)
            {
                LogDiagnostics(result);
                if (!string.IsNullOrWhiteSpace(result.message)) Log(result.message);
                foreach (var step in result.steps ?? new ProjectStep[0])
                    if (!string.IsNullOrWhiteSpace(step.stderr)) Log(step.stderr);
                ShowLog(true);
            }
        };
        card.Controls.Add(readiness, 0, 6);
        var bar = Toolbar();
        runAllButton = Add(bar, "构建并测试", "执行项目下一步", RunNextProjectAction, true);
        probeButton = Add(bar, "检查项目", "检查项目环境", () => RunProject("probe"));
        buildButton = Add(bar, "仅构建", "构建项目", () => RunProject("build"));
        testButton = Add(bar, "仅测试", "测试项目", () => RunProject("test"));
        browseDependencies = Add(bar, "处理依赖…", "查看缺少的插件和工具", OpenProjectDependencies);
        exportButton = Add(bar, "导出报告…", "导出项目就绪报告", ExportReport);
        card.Controls.Add(bar, 0, 5);
        return card;
    }

    private Control PluginPanel()
    {
        var card = Card(41, 35, -1, 48, 42, 41);
        var filterBar = Toolbar();
        pluginFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        pluginFilter.Width = 157;
        pluginFilter.AccessibleName = "插件筛选";
        pluginFilter.Items.AddRange(new object[] { "全部插件", "当前项目依赖" });
        pluginFilter.SelectedIndex = 0;
        pluginFilter.SelectedIndexChanged += (_, __) => RenderPlugins();
        filterBar.Controls.Add(pluginFilter);
        Add(filterBar, "检测插件", "检测插件", RefreshPlugins);
        localAiButton = Add(filterBar, "验收本地 AI", "验收本地 AI", CheckLocalAi);
        card.Controls.Add(filterBar, 0, 0);
        TextRow(pluginHint);
        card.Controls.Add(pluginHint, 0, 1);

        SetupList(pluginList, "插件目录", ("插件", 177), ("环境", 132), ("检测状态", 170), ("用途", 110));
        pluginList.SelectedIndexChanged += (_, __) => UpdatePluginActions();
        card.Controls.Add(pluginList, 0, 2);
        TextRow(pluginDetails, true);
        card.Controls.Add(pluginDetails, 0, 3);
        var commands = Toolbar();
        installPlugin = Add(commands, "查看安装计划…", "查看插件安装计划", InstallPlugin, true);
        usePlugin = Add(commands, "使用", "使用插件", UsePlugin, true);
        stopPlugin = Add(commands, "停止服务…", "停止本次启动的 Ollama", StopPlugin);
        modelsPlugin = Add(commands, "模型…", "查看 Ollama 本地模型", ShowOllamaModels);
        togglePlugin = Add(commands, "停用", "修改插件偏好", TogglePlugin);
        sourcePlugin = Add(commands, "官方来源 ↗", "打开官方来源", OpenPluginSource);
        card.Controls.Add(commands, 0, 4);

        var dependencies = Toolbar();
        applyButton = Add(dependencies, "查看项目安装计划…", "查看项目安装计划", ApplyPlan, true);
        Add(dependencies, "返回项目", "打开项目工作区", () => { ShowPage(1); return Task.CompletedTask; });
        card.Controls.Add(dependencies, 0, 5);
        return card;
    }

    private bool ConfirmPackagePlan(PackagePlan plan)
    {
        using (var dialog = new Form { Text = "审阅安装计划", Font = Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(660, 388), MinimumSize = new Size(510, 320), ShowInTaskbar = false, MinimizeBox = false })
        {
            var card = Card(39, -1, 44);
            card.Controls.Add(Heading("目标环境　" + plan.Target), 0, 0);
            var details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
                WordWrap = false, BackColor = Color.White, AccessibleName = "安装计划详情" };
            var lines = new[] { "来源：" + plan.Source, "影响：" + plan.Impact, "",
                "已满足：" + PlanItems(plan.Present), "待安装：" + PlanItems(plan.Install),
                "需手动处理：" + PlanItems(plan.Manual), "", "将运行：", plan.Command ?? "无" };
            details.Text = string.Join(Environment.NewLine, lines);
            card.Controls.Add(details, 0, 1);
            var buttons = Toolbar();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            var cancel = new Button { Text = plan.Command == null ? "关闭" : "取消", DialogResult = DialogResult.Cancel };
            var confirm = new Button { Text = "确认并安装", DialogResult = DialogResult.OK };
            StyleButton(cancel, false);
            StyleButton(confirm, true);
            buttons.Controls.Add(cancel);
            if (plan.Command != null) buttons.Controls.Add(confirm);
            else confirm.Dispose();
            card.Controls.Add(buttons, 0, 2);
            dialog.Controls.Add(card);
            dialog.AcceptButton = cancel;
            dialog.CancelButton = cancel;
            dialog.ActiveControl = cancel;
            return dialog.ShowDialog(this) == DialogResult.OK;
        }
    }

    private static string PlanItems(string[] items) => items.Length == 0 ? "无" : string.Join("、", items);

    private static void StyleButton(Button button, bool primary)
    {
        button.AutoSize = true;
        button.MinimumSize = new Size(64, 34);
        button.Margin = new Padding(2, 3, 5, 3);
        button.Padding = new Padding(6, 0, 6, 0);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.UseVisualStyleBackColor = false;
        button.EnabledChanged += (_, __) => SetButtonColors(button, primary);
        SetButtonColors(button, primary);
    }

    private static void SetButtonColors(Button button, bool primary)
    {
        var highlighted = primary && button.Enabled;
        button.FlatAppearance.BorderColor = highlighted ? Accent : Color.FromArgb(201, 211, 225);
        button.FlatAppearance.MouseOverBackColor = highlighted ? Color.FromArgb(23, 70, 168) : Color.FromArgb(232, 239, 249);
        button.BackColor = highlighted ? Accent : button.Enabled ? Color.White : Color.FromArgb(238, 242, 248);
        button.ForeColor = highlighted ? Color.White : Ink;
    }
}
