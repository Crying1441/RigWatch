using System.Diagnostics;
using System.Text.Json;

namespace RigWatch.Core.Sessions;

/// <summary>
/// Asks the local LLM runtimes which models are loaded. LM Studio is read through its <c>lms</c> CLI (works
/// without its server enabled) with the REST API as a fallback; Ollama through its local API.
/// Every call is best-effort: a runtime that isn't running simply contributes nothing.
/// </summary>
public static class LlmModelProbe
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(1.5) };

    public const string DefaultOllamaUrl = "http://127.0.0.1:11434";
    public const string DefaultLmStudioUrl = "http://127.0.0.1:1234";

    public static IReadOnlyList<string> LoadedModels(string? process, string ollamaUrl, string lmStudioUrl)
    {
        var p = process?.ToLowerInvariant() ?? "";
        var models = new List<string>();
        var lmStudio = p.Contains("lm studio") || p.Contains("lmstudio") || p.Contains("llama-server");
        var ollama = p.Contains("ollama");

        if (lmStudio || !ollama)
        {
            var fromCli = FromLmsCli();
            models.AddRange(fromCli.Count > 0 ? fromCli : FromLmStudioApi(lmStudioUrl));
        }
        if (ollama || models.Count == 0)
            models.AddRange(FromOllama(ollamaUrl));
        return models.Distinct().ToList();
    }

    private static string Describe(string name, string? quant, long? context)
    {
        var parts = new List<string> { name };
        if (!string.IsNullOrWhiteSpace(quant) && !name.Contains(quant, StringComparison.OrdinalIgnoreCase))
            parts.Add(quant);
        if (context is > 0)
            parts.Add($"{context.Value / 1024}k ctx");
        return string.Join(" · ", parts);
    }

    private static IReadOnlyList<string> FromLmsCli()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var exe = new[] { Path.Combine(home, ".lmstudio", "bin", "lms.exe"), Path.Combine(home, ".cache", "lm-studio", "bin", "lms.exe") }
            .FirstOrDefault(File.Exists);
        if (exe == null)
            return Array.Empty<string>();
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(exe, "ps --json")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (proc == null)
                return Array.Empty<string>();
            var output = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(10_000))
            {
                proc.Kill(entireProcessTree: true);
                return Array.Empty<string>();
            }
            var json = output.Result.Trim();
            var start = json.IndexOf('[');
            if (start < 0)
                return Array.Empty<string>();
            using var doc = JsonDocument.Parse(json[start..]);
            var list = new List<string>();
            foreach (var m in doc.RootElement.EnumerateArray())
            {
                if (Str(m, "type") is "embedding" or "embeddings")
                    continue;
                var name = Str(m, "displayName") ?? Str(m, "identifier") ?? Str(m, "modelKey");
                if (name == null)
                    continue;
                var quant = m.TryGetProperty("quantization", out var q) ? q.ValueKind == JsonValueKind.Object ? Str(q, "name") : q.GetString() : null;
                list.Add(Describe(name, quant, Long(m, "contextLength")));
            }
            return list;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyList<string> FromLmStudioApi(string baseUrl)
    {
        using var doc = GetJson($"{baseUrl.TrimEnd('/')}/api/v0/models");
        if (doc == null || !doc.RootElement.TryGetProperty("data", out var data))
            return Array.Empty<string>();
        return data.EnumerateArray()
            .Where(m => Str(m, "state") == "loaded" && Str(m, "type") is not ("embeddings" or "embedding"))
            .Select(m => Describe(Str(m, "id") ?? "?", Str(m, "quantization"), Long(m, "loaded_context_length")))
            .ToList();
    }

    private static IReadOnlyList<string> FromOllama(string baseUrl)
    {
        using var doc = GetJson($"{baseUrl.TrimEnd('/')}/api/ps");
        if (doc == null || !doc.RootElement.TryGetProperty("models", out var models))
            return Array.Empty<string>();
        return models.EnumerateArray()
            .Select(m =>
            {
                var quant = m.TryGetProperty("details", out var d) ? Str(d, "quantization_level") : null;
                return Describe(Str(m, "name") ?? "?", quant, Long(m, "context_length"));
            })
            .ToList();
    }

    private static JsonDocument? GetJson(string url)
    {
        try
        {
            var text = Http.GetStringAsync(url).GetAwaiter().GetResult();
            return JsonDocument.Parse(text);
        }
        catch
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;
}
