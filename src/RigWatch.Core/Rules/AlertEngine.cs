using RigWatch.Core.Model;

namespace RigWatch.Core.Rules;

/// <summary>
/// Evaluates alert rules against each sample. A rule becomes active once its condition has held for the
/// sustain time; it fires an event on activation unless it fired within its cooldown.
/// </summary>
public sealed class AlertEngine
{
    private readonly object _lock = new();
    private List<(AlertRule Rule, RuleState State)> _rules = new();

    public AlertEngine(IEnumerable<AlertRule> rules) => SetRules(rules);

    public void SetRules(IEnumerable<AlertRule> rules)
    {
        lock (_lock)
        {
            var previous = _rules.ToDictionary(r => r.Rule.Id, r => r.State);
            _rules = rules.Select(r => (r.Clone(), previous.GetValueOrDefault(r.Id) ?? new RuleState())).ToList();
        }
    }

    public IReadOnlyList<EventRecord> Evaluate(Sample sample)
    {
        var fired = new List<EventRecord>();
        lock (_lock)
        {
            foreach (var (rule, state) in _rules)
            {
                if (!rule.Enabled)
                {
                    state.Reset();
                    continue;
                }

                var (condition, value) = Check(rule, state, sample);
                if (!condition)
                {
                    state.ConditionSinceMs = null;
                    state.Active = false;
                    continue;
                }

                state.ConditionSinceMs ??= sample.TimestampMs;
                if (state.Active || sample.TimestampMs - state.ConditionSinceMs.Value < rule.SustainSeconds * 1000L)
                    continue;

                state.Active = true;
                if (state.LastFiredMs is { } last && sample.TimestampMs - last < rule.CooldownSeconds * 1000L)
                    continue;

                state.LastFiredMs = sample.TimestampMs;
                fired.Add(new EventRecord(0, sample.TimestampMs, KindFor(rule), rule.Severity, rule.DisplayKey, value, Describe(rule, value)));
            }
        }
        return fired;
    }

    private static (bool Condition, double? Value) Check(AlertRule rule, RuleState state, Sample sample)
    {
        var value = sample.Get(rule.SensorKey);
        if (rule.Kind != AlertKind.FanLosingGround)
            return (value is { } v && v >= rule.Threshold, value);

        var temp = rule.SecondaryKey != null ? sample.Get(rule.SecondaryKey) : null;
        if (temp is { } t)
        {
            state.TrendHistory.Enqueue((sample.TimestampMs, t));
            while (state.TrendHistory.Count > 0 && sample.TimestampMs - state.TrendHistory.Peek().Ms > rule.WindowSeconds * 1000L)
                state.TrendHistory.Dequeue();
        }

        if (value is not { } fan || fan < rule.Threshold || temp is null || state.TrendHistory.Count < 2)
            return (false, temp);

        var oldest = state.TrendHistory.Peek();
        var covered = sample.TimestampMs - oldest.Ms >= rule.WindowSeconds * 1000L * 0.9;
        return (covered && temp.Value - oldest.Value >= 1.0, temp);
    }

    private static string KindFor(AlertRule rule) => rule.Kind switch
    {
        AlertKind.Flag => EventKinds.Throttle,
        AlertKind.FanLosingGround => EventKinds.Trend,
        _ => EventKinds.Threshold,
    };

    private static string Describe(AlertRule rule, double? value) => rule.Id switch
    {
        "vram-spill" => $"{rule.Name}: VRAM is full and {value:0.0} GB of the model is running from system RAM, so replies will be slow. Try a shorter context or a smaller quant.",
        "model-idle" => $"A model has been loaded but unused for {value:0} min. Unload it to free its VRAM.",
        _ => DescribeByKind(rule, value),
    };

    private static string DescribeByKind(AlertRule rule, double? value) => rule.Kind switch
    {
        AlertKind.Flag => $"{rule.Name}: the GPU reported a slowdown flag",
        AlertKind.FanLosingGround => $"{rule.Name}: fans at {rule.Threshold:0}%+ and temperature still rising ({value:0.#})",
        _ when rule.SustainSeconds > 0 => $"{rule.Name}: {value:0.#} (at or above {rule.Threshold:0.#} for {rule.SustainSeconds}s)",
        _ => $"{rule.Name}: {value:0.#} (at or above {rule.Threshold:0.#})",
    };

    /// <summary>Highest active severity per sensor key, for tile and tray colors.</summary>
    public IReadOnlyDictionary<string, Severity> ActiveLevels()
    {
        lock (_lock)
        {
            var levels = new Dictionary<string, Severity>();
            foreach (var (rule, state) in _rules)
            {
                if (!state.Active)
                    continue;
                var key = rule.DisplayKey;
                if (!levels.TryGetValue(key, out var existing) || rule.Severity > existing)
                    levels[key] = rule.Severity;
            }
            return levels;
        }
    }

    public IReadOnlyList<AlertRule> Rules
    {
        get { lock (_lock) return _rules.Select(r => r.Rule.Clone()).ToList(); }
    }

    private sealed class RuleState
    {
        public long? ConditionSinceMs;
        public bool Active;
        public long? LastFiredMs;
        public readonly Queue<(long Ms, double Value)> TrendHistory = new();

        public void Reset()
        {
            ConditionSinceMs = null;
            Active = false;
            TrendHistory.Clear();
        }
    }
}
