using System.Text.RegularExpressions;
using RigWatch.Core.Model;

namespace RigWatch.Core.Insights;

/// <param name="Model">Name and quant, without the context size.</param>
public sealed record EfficiencyPoint(string Runtime, string Model, double TokensPerSecond, double JoulesPerToken, long Tokens, int Sessions)
{
    /// <summary>Electricity for a million generated tokens.</summary>
    public double KwhPerMillion => JoulesPerToken / 3.6;
}

/// <summary>How fast each model is in each app, and how much energy it takes per token.</summary>
public static partial class Efficiency
{
    /// <summary>Below this a session is mostly start-up and waiting.</summary>
    public const int MinTokens = 100;

    public static IReadOnlyList<EfficiencyPoint> Build(IEnumerable<LlmSessionRecord> sessions) => sessions
        .Select(s => s.Summary)
        // When several models took turns there is no telling which one used what.
        .Where(s => s.Model != null && !s.Model.Contains(", ") && s.OutputTokens >= MinTokens && s.EnergyWh > 0 && s.AvgTokensPerSecond > 0)
        .GroupBy(s => (Runtime: Sessions.Harness.Display(s.Process), Model: ContextSize().Replace(s.Model!, "")))
        .Select(g =>
        {
            var tokens = g.Sum(s => s.OutputTokens);
            return new EfficiencyPoint(g.Key.Runtime, g.Key.Model, tokens / g.Sum(s => s.OutputTokens / s.AvgTokensPerSecond!.Value),
                g.Sum(s => s.EnergyWh) * 3600 / tokens, tokens, g.Count());
        })
        .OrderBy(p => p.JoulesPerToken).ToList();

    [GeneratedRegex(@" · \d+k ctx$")]
    private static partial Regex ContextSize();
}
