using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class ProjectStep
{
    public ProjectStep() { }
    public string stdout { get; set; }
    public string stderr { get; set; }
}

internal sealed class VulkanDevice
{
    public VulkanDevice() { }
    public string name { get; set; }
    public string driver { get; set; }
    public string api_version { get; set; }
}

internal sealed class VulkanProbe
{
    public VulkanProbe() { }
    public string status { get; set; }
    public VulkanDevice[] devices { get; set; }

    internal string Evidence => devices?.Length > 0 ? string.Join("；", devices.Select(device =>
        "Vulkan " + device.api_version + (string.IsNullOrEmpty(device.driver) ? "" : " · " + device.driver) + " · " + device.name)) : status;
}

internal sealed class GraphicsProbe
{
    public GraphicsProbe() { }
    public Dictionary<string, string> filesystem { get; set; }
    public Dictionary<string, bool> tools { get; set; }
    public Dictionary<string, object> wslg { get; set; }
    public VulkanProbe linux_vulkan { get; set; }
    public VulkanProbe windows_vulkan { get; set; }
}

internal sealed class ProjectResult
{
    public ProjectResult() { }
    public int version { get; set; }
    public string operation { get; set; }
    public string profile { get; set; }
    public string status { get; set; }
    public int? exit_code { get; set; }
    public string build_dir { get; set; }
    public string message { get; set; }
    public Dictionary<string, bool> tools { get; set; }
    public ProjectStep[] steps { get; set; }
    public GraphicsProbe graphics { get; set; }
    public ProjectDiagnostic[] diagnostics { get; set; }
    public string[] capabilities { get; set; }
    internal bool Passed => status == "ok" && (operation == "probe" || exit_code == 0);

    internal static ProjectResult TransportFailure(string operation, string profile, Exception error)
    {
        var issue = error is TimeoutException ? ("timeout", "wsl_timeout", "review_timeout") :
            error is UnauthorizedAccessException ? ("permission_denied", "workspace_access_denied", "check_permissions") :
            error is InvalidDataException ? ("launch_failed", "invalid_runner_result", "check_runner") :
            ("launch_failed", "wsl_invocation_failed", "check_runner");
        return new ProjectResult { operation = operation, profile = profile, status = issue.Item1, message = error.Message,
            diagnostics = new[] { new ProjectDiagnostic { code = issue.Item2, action = issue.Item3, operation = operation } } };
    }
}

internal sealed class ProjectDiagnostic
{
    public ProjectDiagnostic() { }
    public string code { get; set; }
    public string action { get; set; }
    public string operation { get; set; }
    public int? step { get; set; }
    public int? count { get; set; }

    internal string Guidance
    {
        get
        {
            switch (action)
            {
                case "review_dependencies": return "查看缺失工具并审阅依赖计划。";
                case "restore_project_files": return "按项目说明补齐缺失文件或 Git 子模块。";
                case "run_build": return "先用同一发行版和预设构建。";
                case "review_timeout": return "查看最后一个步骤及日志，确认后重试。";
                case "retry_operation": return "任务已取消，可以重新验收项目。";
                case "check_permissions": return "检查当前用户访问工作区与工具的权限。";
                case "check_executable": return "检查可执行文件、PATH 和依赖。";
                case "review_step_log": return "查看失败步骤的退出码和日志。";
                case "check_configuration": return "检查 workstation.json 的版本、预设和路径。";
                case "select_workspace": return "选择含 workstation.json 的项目目录。";
                case "check_runner": return "检查 WSL、Python 和项目运行脚本。";
                default: return "查看操作日志。";
            }
        }
    }
}

internal sealed class ProjectReport
{
    internal ProjectReport(string distro, string workspace, string profile)
    {
        Distro = distro;
        Workspace = workspace;
        Profile = profile;
    }

    internal string Distro { get; }
    internal string Workspace { get; }
    internal string Profile { get; }
    internal ProjectResult Probe { get; private set; }
    internal ProjectResult Build { get; private set; }
    internal ProjectResult Test { get; private set; }
    internal string Codex { get; set; }
    internal string LocalAi { get; set; }
    internal string LocalAiEvidence { get; set; }
    private Dictionary<string, object> localAiDetails;
    internal int? PackageExitCode { get; set; }
    internal string[] AppliedPackages { get; set; }
    internal string[] PendingPackages { get; set; }
    internal PackageStepReceipt[] PackageSteps { get; set; }
    internal bool Ready => Probe?.Passed == true && Build?.Passed == true && Test?.Passed == true;
    internal ProjectResult Blocker => new[] { Probe, Build, Test }.FirstOrDefault(item => item != null && !item.Passed);

    internal bool Matches(string distro, string workspace, string profile) =>
        string.Equals(Distro, distro, StringComparison.OrdinalIgnoreCase) && Workspace == workspace && Profile == profile;

    internal string NextAction => Ready ? "export_report" : Blocker?.diagnostics?.FirstOrDefault()?.action ??
        (Blocker != null ? "review_step_log" : "verify");

    internal void InvalidateBuild() { Build = Test = null; }

    internal void Record(ProjectResult result)
    {
        switch (result.operation)
        {
            case "probe":
                Probe = result;
                if (!result.Passed) Build = Test = null;
                break;
            case "build": Build = result; Test = null; break;
            case "test": Test = result; break;
        }
    }

    internal void RecordLocalAi(string backend, Dictionary<string, object> result)
    {
        localAiDetails = new Dictionary<string, object> { { "backend", backend } };
        foreach (var key in new[] { "status", "name", "digest", "context_length", "first_output_ms", "size_vram" })
            if (result.TryGetValue(key, out var value)) localAiDetails[key] = value;
    }

    internal string ToJson(string project, string distro, string profile)
    {
        return Workstation.Json.Serialize(new
        {
            version = 1, project, distro, profile, ready = Ready,
            probe = Summary(Probe), build = Summary(Build), test = Summary(Test), graphics = Probe?.graphics,
            codex = Codex, local_ai = LocalAi, local_ai_details = localAiDetails,
            package_plan = new { exit_code = PackageExitCode, started = AppliedPackages, pending = PendingPackages, steps = PackageSteps }
        });
    }

    private static object Summary(ProjectResult result)
    {
        return result == null ? null : new { result.status, result.exit_code, result.diagnostics };
    }
}

internal static class ProjectWorkflow
{
    private static readonly string[] VerificationStages = { "probe", "build", "test" };

    internal static async Task Verify(Func<string, Task<ProjectResult>> execute, Func<bool> stopRequested)
    {
        foreach (var stage in VerificationStages)
            if (stopRequested() || !(await execute(stage)).Passed) return;
    }

    internal static string[] Profiles(string workspace)
    {
        var manifest = Workstation.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(workspace, "workstation.json")));
        if (manifest == null || !manifest.TryGetValue("profiles", out var entries) || !(entries is Dictionary<string, object> profiles))
            throw new InvalidOperationException("workstation.json 中缺少构建预设。");
        return profiles.Keys.Where(name => Regex.IsMatch(name, @"^[a-z0-9][a-z0-9-]{0,47}$"))
            .OrderBy(name => name == "make-gcc" ? 0 : name == "make-clang" ? 1 : 2).ThenBy(name => name, StringComparer.Ordinal).ToArray();
    }

    internal static async Task<ProjectResult> Execute(string distro, string workspace, string profile, string operation,
        CancellationToken stop = default(CancellationToken))
    {
        var arguments = new[] { "python3", "-B", workspace.TrimEnd('/') + "/tools/workstation.py",
            operation, "--workspace", workspace, "--profile", profile, "--timeout", "300" };
        if (stop.CanBeCanceled) arguments = arguments.Concat(new[] { "--cancel-on-stdin-eof" }).ToArray();
        var output = await Wsl.InDistroWithCancellation(distro, 315, stop, arguments);
        ProjectResult result;
        try { result = Workstation.Json.Deserialize<ProjectResult>(output.Output); }
        catch (ArgumentException) { result = null; }
        catch (InvalidOperationException) { result = null; }
        if (result == null || result.version != 1 || result.operation != operation || result.profile != profile || string.IsNullOrEmpty(result.status))
            throw new InvalidDataException("项目工具未返回有效的 v1 结果。\n" + output.Error.Trim());
        return result;
    }

    internal static string DescribeStatus(ProjectResult result)
    {
        if (result == null) return "未验证";
        if (result.Passed) return "已满足";
        if (result.status == "cancelled") return "已取消";
        return result.status == "dependency_missing" || result.status == "precondition_failed" ? "缺少" : "验证失败";
    }
}
