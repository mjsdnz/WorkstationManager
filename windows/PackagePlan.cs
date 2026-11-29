using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

internal sealed class PackageStep
{
    internal PackageStep(string name, params string[] arguments)
    {
        Name = name;
        Arguments = arguments;
    }

    internal string Name { get; }
    internal string[] Arguments { get; }
    internal string Command => string.Join(" ", Arguments);
}

internal sealed class PackageStepReceipt
{
    public string step { get; set; }
    public string status { get; set; }
    public int? exit_code { get; set; }
    public string code { get; set; }
}

internal sealed class PackagePlan
{
    private static readonly Dictionary<string, string[]> Packages = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // Each row uses the order Arch, Debian/Ubuntu, Fedora.
        { "python3", new[] { "python", "python3", "python3" } },
        { "git", new[] { "git", "git", "git" } },
        { "make", new[] { "make", "make", "make" } },
        { "g++", new[] { "gcc", "g++", "gcc-c++" } },
        { "gcc", new[] { "gcc", "gcc", "gcc" } },
        { "clang++", new[] { "clang", "clang", "clang" } },
        { "cmake", new[] { "cmake", "cmake", "cmake" } },
        { "ctest", new[] { "cmake", "cmake", "cmake" } },
        { "ninja", new[] { "ninja", "ninja-build", "ninja-build" } },
        { "glslc", new[] { "shaderc", "glslc", "glslc" } },
        { "spirv-as", new[] { "spirv-tools", "spirv-tools", "spirv-tools" } },
        { "spirv-val", new[] { "spirv-tools", "spirv-tools", "spirv-tools" } }
    };

    internal string[] Present;
    internal string[] Manual;
    internal string[] Install;
    internal PackageStep[] Steps = new PackageStep[0];
    internal string Target { get; private set; }
    internal string Source { get; private set; }
    internal string Impact { get; private set; }
    internal string Executable { get; private set; }
    internal string Command => Steps.Length == 0 ? null : string.Join(Environment.NewLine, Steps.Select(step => step.Command));
    internal bool HasMissing => Install.Length > 0 || Manual.Length > 0;

    internal static PackagePlan ForWsl(string target, string distroId, Dictionary<string, bool> tools)
    {
        var plan = From(distroId, tools);
        plan.Target = target;
        return plan;
    }

    internal static PackagePlan ForWindows(string target, string package, bool installed, string winget)
    {
        return new PackagePlan
        {
            Target = target, Source = "WinGet / winget", Impact = "安装程序可能请求管理员权限。", Executable = winget,
            Present = installed ? new[] { package } : new string[0],
            Manual = !installed && winget == null ? new[] { package } : new string[0],
            Install = !installed && winget != null ? new[] { package } : new string[0],
            Steps = !installed && winget != null
                ? new[] { new PackageStep("install", "winget", "install", "--id", package, "--exact", "--source", "winget") }
                : new PackageStep[0]
        };
    }

    internal static PackagePlan From(string distroId, Dictionary<string, bool> tools)
    {
        int adapter;
        switch (distroId)
        {
            case "arch": adapter = 0; break;
            case "debian":
            case "ubuntu": adapter = 1; break;
            case "fedora": adapter = 2; break;
            default: adapter = -1; break;
        }
        var plan = new PackagePlan();
        plan.Source = adapter == 0 ? "pacman" : adapter == 1 ? "APT" : adapter == 2 ? "DNF" : "手动处理";
        plan.Impact = adapter < 0 ? "此发行版需手动补齐缺项。" : adapter == 0
            ? "需要 sudo。pacman -Syu 会升级发行版中已有的软件包。" : "安装步骤需要 sudo。";
        var manual = new List<string>();
        var install = new SortedSet<string>(StringComparer.Ordinal);
        plan.Present = tools.Where(tool => tool.Value).Select(tool => tool.Key).OrderBy(tool => tool, StringComparer.Ordinal).ToArray();
        foreach (var tool in tools.Where(tool => !tool.Value).Select(tool => tool.Key))
        {
            if (adapter < 0 || !Packages.TryGetValue(tool, out var packages)) manual.Add(tool);
            else install.Add(packages[adapter]);
        }
        plan.Manual = manual.OrderBy(tool => tool, StringComparer.Ordinal).ToArray();
        plan.Install = install.ToArray();
        if (plan.Install.Length > 0)
        {
            var command = adapter == 0 ? new[] { "sudo", "pacman", "-Syu", "--needed" } :
                adapter == 1 ? new[] { "sudo", "apt-get", "install" } : new[] { "sudo", "dnf", "install" };
            var installStep = new PackageStep(adapter == 0 ? "upgrade_and_install" : "install", command.Concat(plan.Install).ToArray());
            plan.Steps = adapter == 1
                ? new[] { new PackageStep("refresh_index", "sudo", "apt-get", "update"), installStep }
                : new[] { installStep };
        }
        return plan;
    }

    internal bool Matches(PackagePlan other)
    {
        return other != null && Target == other.Target && Source == other.Source && Executable == other.Executable &&
            Present.SequenceEqual(other.Present) && Manual.SequenceEqual(other.Manual) && Install.SequenceEqual(other.Install) &&
            Command == other.Command;
    }

    internal async Task<PackageStepReceipt[]> Execute(Func<string[], Task<int>> run)
    {
        var receipts = new List<PackageStepReceipt>();
        bool proceed = true;
        foreach (var step in Steps)
        {
            var receipt = new PackageStepReceipt { step = step.Name, status = "skipped", code = "package_step_skipped" };
            if (proceed)
            {
                try
                {
                    receipt.exit_code = await run(step.Arguments);
                    receipt.status = receipt.exit_code == 0 ? "ok" : "command_failed";
                }
                catch (System.ComponentModel.Win32Exception) { receipt.status = "launch_failed"; }
                catch (InvalidOperationException) { receipt.status = "launch_failed"; }
                catch (UnauthorizedAccessException) { receipt.status = "permission_denied"; }
                receipt.code = receipt.status == "ok" ? null : "package_" + receipt.status;
                proceed = receipt.status == "ok";
            }
            receipts.Add(receipt);
        }
        return receipts.ToArray();
    }
}

internal sealed class PackageWorkflowResult
{
    internal string Status { get; set; }
    internal PackagePlan After { get; set; }
    internal PackageStepReceipt[] Steps { get; set; }
    internal string[] Packages { get; set; }
    internal string RecheckError { get; set; }
}

internal static class PackageWorkflow
{
    internal static async Task<PackageWorkflowResult> Apply(PackagePlan previous, Func<Task<PackagePlan>> inspect,
        Func<PackagePlan, bool> confirm, Func<PackagePlan, string[], Task<int>> run)
    {
        var current = await inspect();
        if (previous != null && !previous.Matches(current))
            return new PackageWorkflowResult { Status = "changed", After = current };
        if (current?.Command == null)
            return new PackageWorkflowResult { Status = "no_changes", After = current };
        if (!confirm(current))
            return new PackageWorkflowResult { Status = "cancelled", After = current };

        var result = new PackageWorkflowResult { Status = "executed", Packages = current.Install,
            Steps = await current.Execute(args => run(current, args)) };
        try { result.After = await inspect(); }
        catch (Exception error) { result.RecheckError = error.Message; }
        return result;
    }
}
