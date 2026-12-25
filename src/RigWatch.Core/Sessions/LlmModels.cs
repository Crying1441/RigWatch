using RigWatch.Core.Model;

namespace RigWatch.Core.Sessions;

/// <summary>A model that a runtime currently has in memory.</summary>
/// <param name="Id">The runtime's identifier for the model, the same one its library uses.</param>
/// <param name="InstanceId">Identifier of this loaded copy, which users can rename; speed reports carry this one.</param>
/// <param name="FileGb">Size of the weights on disk.</param>
/// <param name="GpuFraction">Share of the model on the GPU (0 to 1) when the runtime reports it; Ollama does, LM Studio doesn't.</param>
public sealed record LoadedModel(string Runtime, string Id, string InstanceId, string Name, string? Quant, long? Context, double? FileGb, double? GpuFraction)
{
    /// <summary>For example "Qwen3.5 9B · Q4_K_M · 32k ctx".</summary>
    public string Description
    {
        get
        {
            var parts = new List<string> { Name };
            if (!string.IsNullOrWhiteSpace(Quant) && !Name.Contains(Quant, StringComparison.OrdinalIgnoreCase))
                parts.Add(Quant);
            if (Context is > 0)
                parts.Add($"{Context.Value / 1024}k ctx");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>A downloaded model. <c>File</c> is its file or folder on this PC, when the app says where that is.</summary>
public sealed record LibraryModel(string Runtime, string Id, string Name, string? Quant, string? Params, double FileGb, long? MaxContext,
    string? File = null);

/// <summary>
/// What one finished reply reported about itself. Never contains prompt or reply text. <c>ContextTokens</c> is the whole
/// conversation including the reply; some apps only report the part of the prompt they hadn't read before.
/// </summary>
public sealed record GenerationStat(long TimestampMs, string Runtime, string ModelId, int PromptTokens, int OutputTokens,
    double TokensPerSecond, double? FirstTokenSeconds, double? TotalSeconds, int? ContextTokens = null);

/// <summary>Speed totals for one model, across every stored reply.</summary>
public sealed record ModelSpeed(string ModelId, int Replies, long PromptTokens, long OutputTokens, double? TokensPerSecond,
    double? FirstTokenSeconds, long LastUsedMs);

/// <summary>VRAM a model really took on this PC at a given context length.</summary>
public sealed record ModelFootprint(string ModelId, long Context, double VramGb, long TimestampMs);

public enum FitVerdict
{
    Loaded,
    Fits,
    Tight,
    NeedsRoom,
    TooBig,
}

public sealed record FitResult(FitVerdict Verdict, double NeedGb, bool Measured, double OverflowGb);

/// <summary>Judges whether a downloaded model would fit in VRAM, preferring what it really used last time over an estimate.</summary>
public static class ModelFit
{
    /// <summary>
    /// Context, compute buffers and the CUDA runtime on top of the weights. Real overhead depends on architecture and
    /// context length, so estimates also get a "tight" zone of the same size.
    /// </summary>
    public const double EstimatedOverheadGb = 1.5;

    /// <summary>What the Windows desktop itself keeps, even with every app closed.</summary>
    public const double DesktopReserveGb = 0.8;

    /// <param name="availableGb">Free VRAM plus whatever the currently loaded model would give back.</param>
    public static FitResult Evaluate(double fileGb, double? measuredGb, double availableGb, double totalGb)
    {
        var need = measuredGb ?? fileGb + EstimatedOverheadGb;
        var margin = measuredGb != null ? 0.3 : EstimatedOverheadGb;
        var best = totalGb - DesktopReserveGb;
        var verdict = need + margin <= availableGb ? FitVerdict.Fits
            : need <= availableGb ? FitVerdict.Tight
            : need <= best ? FitVerdict.NeedsRoom
            : FitVerdict.TooBig;
        return new FitResult(verdict, need, measuredGb != null, Math.Max(0, need - best));
    }
}
