using System.Text.Json;
using VRAMbo.Core.Platform;

namespace VRAMbo.Core.Sessions;

/// <summary>
/// Asks the local LLM runtimes what is loaded and what is downloaded. LM Studio is read through its local API, with
/// its <c>lms</c> CLI as a fallback for when the server is off; Ollama through its local API. Every call is
/// best-effort: a runtime that doesn't answer contributes nothing.
/// </summary>
public static class LlmModelProbe
{
    private const double Gb = 1024.0 * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    public const string DefaultOllamaUrl = "http://127.0.0.1:11434";
    public const string DefaultLmStudioUrl = "http://127.0.0.1:1234";
    public const string LmStudio = "LM Studio";
    public const string Ollama = "Ollama";

    public static bool IsLmStudio(string process) =>
        process.Contains("lm studio", StringComparison.OrdinalIgnoreCase) || process.Contains("lmstudio", StringComparison.OrdinalIgnoreCase)
        || process.Equals("llmster", StringComparison.OrdinalIgnoreCase);

    public static bool IsOllama(string process) => process.StartsWith("ollama", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// False when VRAMbo runs as administrator and can't start <c>lms</c> without admin rights. LM Studio's API still
    /// works then, but its token speed, which only the CLI has, doesn't.
    /// </summary>
    public static bool CanRunLms => UserProgram.IsAvailable;

    /// <summary>In the user's own folder, so only start it through <see cref="UserProgram"/>.</summary>
    public static string? LmsPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Path.Combine(home, ".lmstudio", "bin", "lms.exe"), Path.Combine(home, ".cache", "lm-studio", "bin", "lms.exe") }
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Returns null if LM Studio didn't answer at all, which is different from having nothing loaded.</summary>
    public static (List<LoadedModel> Loaded, List<LibraryModel> Library)? FromLmStudioApi(string baseUrl)
    {
        using var doc = GetJson($"{baseUrl.TrimEnd('/')}/api/v1/models");
        return doc == null ? null : Safe(() => ParseLmStudioApi(doc.RootElement));
    }

    public static List<LoadedModel>? LoadedFromLmsCli()
    {
        using var doc = RunLms("ps --json");
        return doc == null ? null : SafeRef(() => ParseLmsLoaded(doc.RootElement));
    }

    public static List<LibraryModel>? LibraryFromLmsCli()
    {
        using var doc = RunLms("ls --json");
        return doc == null ? null : SafeRef(() => ParseLmsLibrary(doc.RootElement));
    }

    public static List<LoadedModel>? LoadedFromOllama(string baseUrl)
    {
        using var doc = GetJson($"{baseUrl.TrimEnd('/')}/api/ps");
        return doc == null ? null : SafeRef(() => ParseOllamaLoaded(doc.RootElement));
    }

    public static List<LibraryModel>? LibraryFromOllama(string baseUrl)
    {
        using var doc = GetJson($"{baseUrl.TrimEnd('/')}/api/tags");
        return doc == null ? null : SafeRef(() => ParseOllamaLibrary(doc.RootElement));
    }

    internal static (List<LoadedModel>, List<LibraryModel>) ParseLmStudioApi(JsonElement root)
    {
        var loaded = new List<LoadedModel>();
        var library = new List<LibraryModel>();
        foreach (var m in Array(root, "models"))
        {
            if (Str(m, "type") is "embedding" or "embeddings" || Str(m, "key") is not { } key)
                continue;
            var name = Str(m, "display_name") ?? key;
            var quant = QuantOf(m);
            var size = Num(m, "size_bytes") / Gb;
            library.Add(new LibraryModel(LmStudio, key, name, quant, Str(m, "params_string"), size ?? 0, Long(m, "max_context_length")));
            foreach (var instance in Array(m, "loaded_instances"))
            {
                var context = instance.TryGetProperty("config", out var c) && c.ValueKind == JsonValueKind.Object ? Long(c, "context_length") : null;
                loaded.Add(new LoadedModel(LmStudio, key, Str(instance, "id") ?? key, name, quant, context, size, null));
            }
        }
        return (loaded, library);
    }

    internal static List<LoadedModel> ParseLmsLoaded(JsonElement root) => root.EnumerateArray()
        .Where(m => Str(m, "type") is not ("embedding" or "embeddings"))
        .Select(m => (Json: m, Id: Str(m, "modelKey") ?? Str(m, "identifier")))
        .Where(m => m.Id != null)
        .Select(m => new LoadedModel(LmStudio, m.Id!, Str(m.Json, "identifier") ?? m.Id!, Str(m.Json, "displayName") ?? m.Id!, QuantOf(m.Json),
            Long(m.Json, "contextLength"), Num(m.Json, "sizeBytes") / Gb, null))
        .ToList();

    internal static List<LibraryModel> ParseLmsLibrary(JsonElement root) => root.EnumerateArray()
        .Where(m => Str(m, "type") is not ("embedding" or "embeddings") && Str(m, "modelKey") != null)
        .Select(m => new LibraryModel(LmStudio, Str(m, "modelKey")!, Str(m, "displayName") ?? Str(m, "modelKey")!, QuantOf(m),
            Str(m, "paramsString"), Num(m, "sizeBytes") / Gb ?? 0, Long(m, "maxContextLength")))
        .ToList();

    internal static List<LoadedModel> ParseOllamaLoaded(JsonElement root) => Array(root, "models")
        .Where(m => Str(m, "name") != null)
        .Select(m =>
        {
            var size = Num(m, "size");
            var fraction = size is > 0 && Num(m, "size_vram") is { } vram ? Math.Clamp(vram / size.Value, 0, 1) : (double?)null;
            return new LoadedModel(Ollama, Str(m, "name")!, Str(m, "name")!, Str(m, "name")!, QuantOf(m), Long(m, "context_length"), size / Gb, fraction);
        })
        .ToList();

    internal static List<LibraryModel> ParseOllamaLibrary(JsonElement root) => Array(root, "models")
        .Where(m => Str(m, "name") != null)
        .Select(m => new LibraryModel(Ollama, Str(m, "name")!, Str(m, "name")!, QuantOf(m),
            m.TryGetProperty("details", out var d) ? Str(d, "parameter_size") : null, Num(m, "size") / Gb ?? 0, null))
        .ToList();

    /// <summary>LM Studio nests the name in an object (or gives a string); Ollama keeps it under "details".</summary>
    private static string? QuantOf(JsonElement m)
    {
        if (m.TryGetProperty("quantization", out var q))
            return q.ValueKind == JsonValueKind.Object ? Str(q, "name") : q.ValueKind == JsonValueKind.String ? q.GetString() : null;
        return m.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object ? Str(d, "quantization_level") : null;
    }

    private static JsonDocument? RunLms(string arguments)
    {
        if (LmsPath() is not { } exe)
            return null;
        try
        {
            using var lms = UserProgram.Start(exe, arguments);
            if (lms == null)
                return null;
            var output = lms.Output.ReadToEndAsync();
            _ = lms.Error.ReadToEndAsync();
            if (!lms.Process.WaitForExit(10_000))
            {
                lms.Process.Kill(entireProcessTree: true);
                return null;
            }
            var json = output.Result;
            var start = json.IndexOf('[');
            return start < 0 ? null : JsonDocument.Parse(json[start..]);
        }
        catch
        {
            return null;
        }
    }

    private static JsonDocument? GetJson(string url)
    {
        try
        {
            return JsonDocument.Parse(Http.GetStringAsync(url).GetAwaiter().GetResult());
        }
        catch
        {
            return null;
        }
    }

    // Runtimes change their JSON between versions; an unexpected shape counts as "no answer".
    private static T? Safe<T>(Func<T> parse) where T : struct
    {
        try { return parse(); }
        catch (InvalidOperationException) { return null; }
    }

    private static T? SafeRef<T>(Func<T> parse) where T : class
    {
        try { return parse(); }
        catch (InvalidOperationException) { return null; }
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
