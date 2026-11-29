using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class RunResult
{
    public int ExitCode;
    public string Output;
    public string Error;

    public string RequireSuccess()
    {
        if (ExitCode != 0)
            throw new InvalidOperationException((Error + "\n" + Output).Trim() + "\n退出码 " + ExitCode);
        return Output;
    }
}

internal sealed class Distro
{
    public string Name;
    public string State;
    public int Version;
    public bool Default;
}

internal static class Wsl
{
    internal static readonly string Exe = Path.Combine(Environment.SystemDirectory, "wsl.exe");

    internal static string Quote(string value)
    {
        if (value.Length > 0 && !value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        return "\"" + Regex.Replace(value, "(\\\\*)(\"|$)", match =>
            new string('\\', match.Groups[1].Length * 2 + (match.Groups[2].Value == "\"" ? 1 : 0))
            + match.Groups[2].Value) + "\"";
    }

    internal static ProcessStartInfo StartInfo(string exe, IEnumerable<string> args)
    {
        return new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote))) { UseShellExecute = false };
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 255 && bytes[1] == 254)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).Trim('\0');
        int zeros = 0;
        for (int i = 1; i < bytes.Length; i += 2) if (bytes[i] == 0) zeros++;
        if (bytes.Length >= 4 && zeros >= bytes.Length / 6)
            return Encoding.Unicode.GetString(bytes).Trim('\0');
        return Encoding.UTF8.GetString(bytes).Trim('\uFEFF', '\0');
    }

    internal static Task<RunResult> Run(params string[] args)
    {
        return RunWithTimeout(45, args);
    }

    private static async Task<RunResult> RunWithTimeout(int seconds, string[] args, CancellationToken stop = default(CancellationToken))
    {
        var start = StartInfo(Exe, args);
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = stop.CanBeCanceled;
        using (var process = Process.Start(start))
        using (var output = new MemoryStream())
        using (var error = new MemoryStream())
        using (stop.Register(() =>
        {
            try
            {
                process.StandardInput.WriteLine("cancel");
                process.StandardInput.Flush();
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        }))
        using (var watchdog = new CancellationTokenSource())
        {
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.Exited += (_, __) => exited.TrySetResult(true);
            process.EnableRaisingEvents = true;
            var readOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
            var readError = process.StandardError.BaseStream.CopyToAsync(error);
            var limit = Task.Delay(TimeSpan.FromSeconds(seconds), watchdog.Token);
            if (await Task.WhenAny(exited.Task, limit) == limit && !process.HasExited)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                throw new TimeoutException("WSL 在 " + seconds + " 秒内没有完成。");
            }
            watchdog.Cancel();
            await Task.WhenAll(readOutput, readError);
            return new RunResult { ExitCode = process.ExitCode, Output = Decode(output.ToArray()), Error = Decode(error.ToArray()) };
        }
    }

    internal static Task<RunResult> InDistro(string distro, params string[] args)
    {
        return InDistroWithTimeout(distro, 45, args);
    }

    internal static Task<RunResult> InDistroWithTimeout(string distro, int seconds, params string[] args)
    {
        return RunWithTimeout(seconds, new[] { "-d", distro, "--cd", "/", "--exec" }.Concat(args).ToArray());
    }

    internal static Task<RunResult> InDistroWithCancellation(string distro, int seconds, CancellationToken stop, string[] args)
    {
        return RunWithTimeout(seconds, new[] { "-d", distro, "--cd", "/", "--exec" }.Concat(args).ToArray(), stop);
    }

    internal static Distro[] ParseList(string listing)
    {
        var entries = new List<Distro>();
        foreach (var line in listing.Split('\n'))
        {
            var match = Regex.Match(line.TrimEnd(), @"^\s*(\*)?\s*(.*?)\s{2,}(\S.*?)\s{2,}([12])$");
            if (match.Success && match.Groups[2].Length > 0)
                entries.Add(new Distro { Default = match.Groups[1].Success, Name = match.Groups[2].Value,
                    State = match.Groups[3].Value, Version = int.Parse(match.Groups[4].Value) });
        }
        return entries.ToArray();
    }

    internal static async Task<string> LinuxPath(string distro, string windowsPath)
    {
        var unc = Regex.Match(windowsPath, @"^\\\\(?:wsl\.localhost|wsl\$)\\([^\\]+)(?:\\(.*))?$", RegexOptions.IgnoreCase);
        if (unc.Success)
        {
            if (!distro.Equals(unc.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("工作区属于另一个 WSL 发行版。");
            return "/" + unc.Groups[2].Value.Replace('\\', '/');
        }
        return (await InDistro(distro, "wslpath", "-a", "-u", windowsPath)).RequireSuccess().Trim();
    }

    internal static async Task<int> Elevated(params string[] args)
    {
        var start = StartInfo(Exe, args);
        start.UseShellExecute = true;
        start.Verb = "runas";
        using (var process = Process.Start(start))
        {
            await Task.Run(() => process.WaitForExit());
            return process.ExitCode;
        }
    }
}
