using System.Text.Json;

namespace RigWatch.Core.Sessions;

/// <summary>
/// Finds where downloaded models are on disk. LM Studio's API leaves that out, but it keeps an index of every model it
/// found, on any drive; Ollama has a small manifest per model that names the file with the weights.
/// </summary>
public static class ModelFiles
{
    private static readonly object Lock = new();
    private static (DateTime Written, Dictionary<string, string> Paths)? _index;

    public static List<LibraryModel> Locate(IReadOnlyList<LibraryModel> models)
    {
        var lmStudio = models.Any(m => m.Runtime == Harness.LmStudio) ? LmStudioIndex() : null;
        return models.Select(m => m with
        {
            File = m.Runtime == Harness.LmStudio ? lmStudio?.GetValueOrDefault(m.Id)
                : m.Runtime == Harness.Ollama ? OllamaFile(OllamaFolder(), m.Id)
                : m.File,
        }).ToList();
    }

    private static Dictionary<string, string>? LmStudioIndex()
    {
        // <home>\bin\lms.exe
        if (LlmModelProbe.LmsPath() is not { } lms || Path.GetDirectoryName(Path.GetDirectoryName(lms)) is not { } home)
            return null;
        var file = Path.Combine(home, ".internal", "model-index-cache.json");
        try
        {
            var written = File.GetLastWriteTimeUtc(file);
            lock (Lock)
            {
                if (_index is { } known && known.Written == written)
                    return known.Paths;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                var paths = ParseLmStudioIndex(doc.RootElement);
                _index = (written, paths);
                return paths;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Maps the id used by LM Studio's API to the model's file, or to its folder for models made of many files.</summary>
    internal static Dictionary<string, string> ParseLmStudioIndex(JsonElement root)
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
            return paths;
        foreach (var m in models.EnumerateArray())
        {
            if (Text(m, "defaultIdentifier") is not { } id)
                continue;
            var file = m.TryGetProperty("entryPoint", out var entry) ? Text(entry, "absPath") : null;
            if ((file ?? Text(m, "concreteModelDirAbsolutePath")) is { } path)
                paths.TryAdd(id, path.Replace('/', '\\'));
        }
        return paths;
    }

    private static string OllamaFolder() => Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");

    /// <summary>"qwen3:8b" is described in manifests/registry.ollama.ai/library/qwen3/8b; other sources add their own host or user.</summary>
    internal static string? OllamaFile(string folder, string model)
    {
        try
        {
            var colon = model.LastIndexOf(':');
            var (name, tag) = colon > model.LastIndexOf('/') ? (model[..colon], model[(colon + 1)..]) : (model, "latest");
            var parts = name.Split('/');
            if (parts.Append(tag).Any(p => p.Length == 0 || p.Contains("..") || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                return null;
            var full = parts.Length switch { 1 => $"registry.ollama.ai/library/{name}", 2 => $"registry.ollama.ai/{name}", _ => name };
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifests", full.Replace('/', '\\'), tag)));
            foreach (var layer in doc.RootElement.GetProperty("layers").EnumerateArray())
            {
                if (Text(layer, "mediaType") != "application/vnd.ollama.image.model" || Text(layer, "digest") is not { } digest)
                    continue;
                var blob = Path.Combine(folder, "blobs", Path.GetFileName(digest.Replace(':', '-')));
                return File.Exists(blob) ? blob : null;
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
