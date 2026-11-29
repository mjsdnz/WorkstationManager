using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

internal sealed class PluginEntry
{
    internal PluginEntry(string id, string name, string scope, string source, string package = null, params string[] commands)
    {
        Id = id;
        Name = name;
        Scope = scope;
        Source = source;
        Package = package;
        Commands = commands;
    }

    internal string Id { get; }
    internal string Name { get; }
    internal string Scope { get; }
    internal string Source { get; }
    internal string Package { get; }
    internal string[] Commands { get; }
    internal bool IsWslTool => Commands.Length > 0;
    internal string Executable { get; set; }
    internal bool Checked { get; set; }
    internal bool Installed { get; set; }
    internal string ServiceVersion { get; set; }

    internal string State => !Checked ? "未检测" : !string.IsNullOrEmpty(ServiceVersion) ? "服务可访问" : Installed ? "已安装" : "未发现";
}

internal sealed class PluginPreferences
{
    private readonly string file;
    private readonly HashSet<string> disabled;
    private readonly bool readable = true;

    internal PluginPreferences(string file)
    {
        this.file = file;
        disabled = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(file)) disabled.UnionWith(Workstation.Json.Deserialize<string[]>(File.ReadAllText(file)) ?? new string[0]);
        }
        catch (IOException) { readable = false; }
        catch (UnauthorizedAccessException) { readable = false; }
        catch (InvalidOperationException) { readable = false; }
        catch (ArgumentException) { readable = false; }
    }

    internal bool Enabled(string id) => !disabled.Contains(id);

    internal void SetEnabled(string id, bool enabled)
    {
        if (!readable) throw new InvalidOperationException("无法读取现有插件偏好，请检查应用的 plugins-v1.json。");
        var updated = new HashSet<string>(disabled, StringComparer.Ordinal);
        if (enabled) updated.Remove(id);
        else updated.Add(id);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, Workstation.Json.Serialize(updated));
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        disabled.Clear();
        disabled.UnionWith(updated);
    }
}

internal sealed class OllamaModel
{
    public OllamaModel() { }
    public string name { get; set; }
    public long size { get; set; }
    public bool loaded { get; set; }
}

internal sealed class OllamaInventory
{
    public OllamaInventory() { }
    public string status { get; set; }
    public OllamaModel[] models { get; set; }
}

internal static class PluginCatalog
{
    internal static PluginEntry[] Create()
    {
        return new[]
        {
            new PluginEntry("ollama-windows", "Ollama", "Windows", "https://docs.ollama.com/windows", "Ollama.Ollama"),
            new PluginEntry("ollama-wsl", "Ollama", "WSL", "https://docs.ollama.com/linux"),
            new PluginEntry("codex", "Codex MCP", "项目", "https://learn.chatgpt.com/docs/extend/mcp?surface=cli"),
            new PluginEntry("vscode", "VS Code", "Windows / WSL", "https://code.visualstudio.com/download", "Microsoft.VisualStudioCode"),
            new PluginEntry("shaderc", "GLSL 编译器", "WSL", "https://github.com/google/shaderc/tree/main/glslc", null, "glslc"),
            new PluginEntry("spirv-tools", "SPIR-V 工具", "WSL", "https://github.com/KhronosGroup/SPIRV-Tools", null, "spirv-as", "spirv-val")
        };
    }

    internal static string WindowsExecutable(string name, params string[] knownPaths)
    {
        foreach (var path in knownPaths)
            if (File.Exists(path)) return path;
        foreach (var path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var directory = path.Trim().Trim('"');
            if (directory.Length == 0 || !Path.IsPathRooted(directory)) continue;
            try
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    internal static bool HasCodex(string local)
    {
        if (WindowsExecutable("codex.exe") != null) return true;
        try { return Directory.GetDirectories(Path.Combine(local, "Packages"), "OpenAI.Codex_*").Length > 0; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static Task<string> WindowsOllamaVersion()
    {
        return Task.Run(() =>
        {
            try
            {
                using (var reader = WindowsOllamaRequest("/api/version", 2000))
                {
                    var chars = new char[1024];
                    var count = reader.ReadBlock(chars, 0, chars.Length);
                    var fields = Workstation.Json.Deserialize<Dictionary<string, string>>(new string(chars, 0, count));
                    return fields != null && fields.TryGetValue("version", out var version) ? version : null;
                }
            }
            catch (WebException error) { error.Response?.Dispose(); return null; }
            catch (IOException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        });
    }

    private static StreamReader WindowsOllamaRequest(string path, int timeout, object body = null, int port = 11434)
    {
        var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Timeout = timeout;
        request.ReadWriteTimeout = timeout;
        if (body != null)
        {
            var data = Encoding.UTF8.GetBytes(Workstation.Json.Serialize(body));
            request.Method = "POST";
            request.ContentType = "application/json";
            request.ContentLength = data.Length;
            using (var stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
        }
        var response = (HttpWebResponse)request.GetResponse();
        if (response.StatusCode == HttpStatusCode.OK) return new StreamReader(response.GetResponseStream());
        response.Dispose();
        throw new IOException("Ollama API returned an unexpected response.");
    }

    private static bool IsLocalModel(Dictionary<string, object> model)
    {
        return model.TryGetValue("name", out var name) && name is string label &&
                label.Length > 0 && !label.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase) &&
                !label.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) &&
                (!model.TryGetValue("remote_host", out var host) || string.IsNullOrEmpty(Convert.ToString(host))) &&
                (!model.TryGetValue("remote_model", out var remote) || string.IsNullOrEmpty(Convert.ToString(remote))) &&
                model.TryGetValue("digest", out var digest) && digest is string hash && hash.Length > 0 &&
                model.TryGetValue("size", out var size) && long.TryParse(Convert.ToString(size), out var bytes) && bytes > 0;
    }

    internal static string LoadedLocalModel(IEnumerable<Dictionary<string, object>> models)
    {
        return models.Where(IsLocalModel)
            .Select(model => (string)model["name"]).OrderBy(name => name, StringComparer.Ordinal).FirstOrDefault();
    }

    internal static Task<Dictionary<string, object>> CheckWindowsOllama(int port = 11434)
    {
        return CheckWindowsOllamaModel(null, port);
    }

    private static Dictionary<string, Dictionary<string, object>> ReadLocalModels(string path, int port)
    {
        Dictionary<string, object> inventory;
        using (var reader = WindowsOllamaRequest(path, 2500, port: port))
            inventory = Workstation.Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
        if (inventory == null || !inventory.TryGetValue("models", out var records) || !(records is System.Collections.IEnumerable items) || records is string)
            throw new InvalidDataException("Expected a model list.");
        var result = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        foreach (var model in items.OfType<Dictionary<string, object>>().Where(IsLocalModel)) result[(string)model["name"]] = model;
        return result;
    }

    internal static Task<OllamaInventory> ListWindowsOllama(int port = 11434)
    {
        return Task.Run(() =>
        {
            var result = new OllamaInventory { status = "service_unavailable", models = new OllamaModel[0] };
            try
            {
                var installed = ReadLocalModels("/api/tags", port);
                var loaded = ReadLocalModels("/api/ps", port);
                result.models = installed.OrderBy(model => model.Key, StringComparer.Ordinal).Select(model => new OllamaModel
                {
                    name = model.Key, size = Convert.ToInt64(model.Value["size"]),
                    loaded = loaded.TryGetValue(model.Key, out var active) && Equals(active["digest"], model.Value["digest"])
                }).ToArray();
                result.status = "ok";
            }
            catch (WebException error) { error.Response?.Dispose(); }
            catch (InvalidDataException) { result.status = "invalid_response"; }
            catch (IOException) { }
            catch (ArgumentException) { result.status = "invalid_response"; }
            catch (InvalidOperationException) { result.status = "invalid_response"; }
            return result;
        });
    }

    internal static Task<Dictionary<string, object>> CheckWindowsOllamaModel(string selected, int port = 11434)
    {
        return Task.Run(() =>
        {
            var result = new Dictionary<string, object> { { "status", "service_unavailable" } };
            try
            {
                var loaded = ReadLocalModels("/api/ps", port);
                var candidates = selected == null ? loaded : ReadLocalModels("/api/tags", port);
                result["status"] = selected == null ? "no_local_model_loaded" : "model_not_installed";
                var name = selected ?? LoadedLocalModel(candidates.Values);
                if (name == null) return result;
                if (!candidates.TryGetValue(name, out var model)) return result;
                result["name"] = name;
                result["digest"] = model["digest"];
                var alreadyLoaded = loaded.TryGetValue(name, out var active) && Equals(active["digest"], model["digest"]);
                if (alreadyLoaded) AddRunningMetrics(result, active);
                result["status"] = "inference_failed";
                var payload = new { model = name, prompt = "Reply with the JSON object {\"status\":\"ready\"}.", stream = true,
                    options = new { temperature = 0, num_predict = 32 }, format = "json" };
                var watch = Stopwatch.StartNew();
                using (var reader = WindowsOllamaRequest("/api/generate", 30000, payload, port))
                {
                    string line;
                    var message = new StringBuilder();
                    while ((line = reader.ReadLine()) != null && watch.ElapsedMilliseconds < 60000)
                    {
                        var chunk = Workstation.Json.Deserialize<Dictionary<string, object>>(line);
                        if (chunk == null || chunk.ContainsKey("error")) break;
                        if (chunk.TryGetValue("response", out var part) && part is string value && value.Length > 0)
                        {
                            if (message.Length == 0) result["first_output_ms"] = watch.ElapsedMilliseconds;
                            message.Append(value);
                        }
                        if (message.Length > 4096) break;
                        if (chunk.TryGetValue("done", out var done) && Equals(done, true))
                        {
                            var answer = Workstation.Json.Deserialize<Dictionary<string, string>>(message.ToString());
                            if (answer != null && answer.Count == 1 && answer.TryGetValue("status", out var status) && status == "ready") result["status"] = "ok";
                            break;
                        }
                    }
                }
                if (selected != null && (string)result["status"] == "ok" && !alreadyLoaded &&
                    ReadLocalModels("/api/ps", port).TryGetValue(name, out var after) &&
                    Equals(after["digest"], model["digest"])) AddRunningMetrics(result, after);
            }
            catch (WebException error) { error.Response?.Dispose(); }
            catch (IOException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return result;
        });
    }

    private static void AddRunningMetrics(Dictionary<string, object> result, Dictionary<string, object> model)
    {
        foreach (var key in new[] { "context_length", "size_vram" })
            if (model.TryGetValue(key, out var metric)) result[key] = metric;
    }

    internal static Process StartWindowsOllama(string executable)
    {
        var start = Wsl.StartInfo(executable, new[] { "serve" });
        start.CreateNoWindow = true;
        start.EnvironmentVariables["OLLAMA_HOST"] = "127.0.0.1:11434";
        start.EnvironmentVariables["OLLAMA_NO_CLOUD"] = "1";
        return Process.Start(start);
    }
}
