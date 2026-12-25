using System.Text.RegularExpressions;

namespace RigWatch.Core.Sessions;

/// <summary>
/// The apps people run local models with. Several share the same engine program (LM Studio, Unsloth and Jan all start
/// a "llama-server"), so an engine is matched to its app by where it is installed and what started it.
/// </summary>
public static class Harness
{
    public const string LmStudio = LlmModelProbe.LmStudio;
    public const string Ollama = LlmModelProbe.Ollama;
    public const string Unsloth = "Unsloth";
    public const string Strata = "Strata";
    public const string Basalt = "Basalt";
    public const string Jan = "Jan";
    public const string KoboldCpp = "KoboldCpp";
    public const string LlamaCpp = "llama.cpp";

    /// <summary>
    /// These engines are built to run models larger than VRAM and keep part of every model in RAM on purpose, so
    /// memory shared with the GPU is normal for them and not an overflow.
    /// </summary>
    public static bool KeepsModelInRam(string? harness) => harness is Strata or Basalt;

    /// <summary>Programs whose name doesn't say which app they belong to.</summary>
    public static bool IsShared(string process) =>
        process.StartsWith("llama-server", StringComparison.OrdinalIgnoreCase) || IsPython(process);

    public static bool IsPython(string process) => process.StartsWith("python", StringComparison.OrdinalIgnoreCase);

    /// <summary>The app a program belongs to, or null if neither its name nor its folder says.</summary>
    public static string? Identify(string process, string? path)
    {
        bool Name(string start) => process.StartsWith(start, StringComparison.OrdinalIgnoreCase);
        bool Folder(string part) => path?.Contains(part, StringComparison.OrdinalIgnoreCase) == true;

        if (LlmModelProbe.IsLmStudio(process) || (IsShared(process) && (Folder(@"\.lmstudio\") || Folder(@"\lm-studio\"))))
            return LmStudio;
        if (LlmModelProbe.IsOllama(process) || (IsShared(process) && Folder(@"\ollama\")))
            return Ollama;
        if (Name("unsloth") || (IsShared(process) && Folder(@"\.unsloth\")))
            return Unsloth;
        if (Name("strata") || (IsShared(process) && Folder(@"\Strata\")))
            return Strata;
        if (Name("basalt"))
            return Basalt;
        if (process.Equals("jan", StringComparison.OrdinalIgnoreCase) || (IsShared(process) && Folder(@"\jan\")))
            return Jan;
        return Name("koboldcpp") ? KoboldCpp : null;
    }

    /// <summary>Name to show for a session; older ones were stored under the program's name.</summary>
    public static string Display(string stored) =>
        Identify(stored, null) ?? (stored.StartsWith("llama-server", StringComparison.OrdinalIgnoreCase) ? LlamaCpp : stored);
}

/// <summary>Turns model file names and ids into a name and a quantization.</summary>
public static partial class ModelNames
{
    public static (string Name, string? Quant) Split(string raw)
    {
        var name = raw.Trim();
        var slash = name.LastIndexOfAny(new[] { '/', '\\' });
        if (slash >= 0 && slash < name.Length - 1)
            name = name[(slash + 1)..];
        name = Extension().Replace(name, "");
        name = Shard().Replace(name, "");
        var m = Quantization().Match(name);
        return m.Success && m.Index > 0 ? (name[..m.Index], m.Groups[1].Value.ToUpperInvariant()) : (name, null);
    }

    [GeneratedRegex(@"\.(gguf|basalt|safetensors)$", RegexOptions.IgnoreCase)]
    private static partial Regex Extension();

    [GeneratedRegex(@"-\d{5}-of-\d{5}$")]
    private static partial Regex Shard();

    [GeneratedRegex(@"[-_.:]((?:UD-)?(?:I?Q\d+(?:_[A-Z0-9]+)*|NVFP4(?:-DQ\d+)?|BF16|FP?16|FP?8|INT[48]))$", RegexOptions.IgnoreCase)]
    private static partial Regex Quantization();
}
