using System.Diagnostics;
using System.Text.Json;
using VRAMbo.Core.Platform;

namespace VRAMbo.Core.Sessions;

/// <summary>
/// Listens to LM Studio's own log stream (<c>lms log stream --stats</c>) for the speed of each finished reply, so
/// token rates work without routing chats through a proxy. The stream also carries the reply text; only the numbers
/// are read from each line and the rest is dropped immediately, never stored, logged or sent.
/// </summary>
public sealed class LmStudioSpeedReader : IDisposable
{
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(30);

    private readonly object _lock = new();
    private UserProgram? _lms;
    private ChildProcessJob? _job;
    private long _retryAtMs;
    private bool _disposed;

    /// <summary>Raised on a background thread.</summary>
    public event Action<GenerationStat>? Received;

    /// <summary>Starts or stops listening. Safe to call repeatedly; a stream that died is retried after a pause.</summary>
    public void SetActive(bool active)
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            if (!active)
            {
                Stop();
                return;
            }
            if (_lms is { Process.HasExited: false } || Environment.TickCount64 < _retryAtMs || LlmModelProbe.LmsPath() is not { } exe)
                return;
            Stop();
            _retryAtMs = Environment.TickCount64 + (long)RestartDelay.TotalMilliseconds;
            Start(exe);
        }
    }

    private void Start(string exe)
    {
        try
        {
            _lms = UserProgram.Start(exe, "log stream --source model --filter output --stats --json");
            if (_lms == null)
                return;
            // Tied to a job so the helper can't outlive VRAMbo, even if VRAMbo is killed.
            _job = ChildProcessJob.TryAttach(_lms.Process);
            _ = ReadLines(_lms.Output, line =>
            {
                if (Parse(line) is { } stat)
                    Received?.Invoke(stat);
            });
            _ = ReadLines(_lms.Error, _ => { });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LM Studio speed stream unavailable: {ex.Message}");
            Stop();
        }
    }

    /// <summary>Runs until the program ends or is stopped.</summary>
    private static async Task ReadLines(StreamReader reader, Action<string> onLine)
    {
        try
        {
            using (reader)
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                    onLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // Stopped while reading.
        }
    }

    internal static GenerationStat? Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("stats", out var stats)
                || stats.ValueKind != JsonValueKind.Object || Number(stats, "tokensPerSecond") is not > 0)
                return null;
            var id = data.TryGetProperty("modelIdentifier", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "unknown";
            var ts = root.TryGetProperty("timestamp", out var t) && t.TryGetInt64(out var ms) ? ms : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var (prompt, output) = ((int?)Number(stats, "promptTokensCount"), (int)(Number(stats, "predictedTokensCount") ?? 0));
            return new GenerationStat(ts, LlmModelProbe.LmStudio, id, prompt ?? 0, output,
                Number(stats, "tokensPerSecond")!.Value, Number(stats, "timeToFirstTokenSec"), Number(stats, "totalTimeSec"), prompt + output);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static double? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private void Stop()
    {
        var lms = _lms;
        _lms = null;
        if (lms != null)
        {
            try
            {
                if (!lms.Process.HasExited)
                    lms.Process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone.
            }
            lms.Dispose();
        }
        _job?.Dispose();
        _job = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            Stop();
        }
    }
}
