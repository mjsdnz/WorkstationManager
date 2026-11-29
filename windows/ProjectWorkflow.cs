using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
    internal bool Passed => status == "ok" && (operation == "probe" || exit_code == 0);
}

internal sealed class ProjectReport
{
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
        return result == null ? null : new { result.status, result.exit_code };
    }
}

internal static class ProjectWorkflow
{
    internal static string[] Profiles(string workspace)
    {
        var manifest = Workstation.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(workspace, "workstation.json")));
        if (manifest == null || !manifest.TryGetValue("profiles", out var entries) || !(entries is Dictionary<string, object> profiles))
            throw new InvalidOperationException("workstation.json 中缺少构建预设。");
        return profiles.Keys.Where(name => Regex.IsMatch(name, @"^[a-z0-9][a-z0-9-]{0,47}$"))
            .OrderBy(name => name == "make-gcc" ? 0 : name == "make-clang" ? 1 : 2).ThenBy(name => name, StringComparer.Ordinal).ToArray();
    }

    internal static async Task<ProjectResult> Execute(string distro, string workspace, string profile, string operation)
    {
        var output = await Wsl.InDistroWithTimeout(distro, 315, "python3", "-B", workspace.TrimEnd('/') + "/tools/workstation.py",
            operation, "--workspace", workspace, "--profile", profile, "--timeout", "300");
        ProjectResult result;
        try { result = Workstation.Json.Deserialize<ProjectResult>(output.Output); }
        catch (ArgumentException) { result = null; }
        catch (InvalidOperationException) { result = null; }
        if (result == null || result.version != 1 || result.operation != operation || result.profile != profile || string.IsNullOrEmpty(result.status))
            throw new InvalidOperationException("项目工具未返回有效的 v1 结果。\n" + output.Error.Trim());
        return result;
    }

    internal static string DescribeStatus(ProjectResult result)
    {
        if (result == null) return "未验证";
        if (result.Passed) return "已满足";
        return result.status == "dependency_missing" || result.status == "precondition_failed" ? "缺少" : "验证失败";
    }
}
