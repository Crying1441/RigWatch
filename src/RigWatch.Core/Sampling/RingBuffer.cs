namespace RigWatch.Core.Sampling;

/// <summary>
/// Fixed-capacity in-memory history of raw samples, stored column-wise per sensor for fast chart extraction.
/// Thread-safe: the sampler writes, the UI reads.
/// </summary>
public sealed class RingBuffer
{
    private readonly object _lock = new();
    private readonly long[] _times;
    private readonly Dictionary<string, double[]> _columns = new();
    private int _head;
    private int _count;

    public RingBuffer(int capacity)
    {
        Capacity = capacity;
        _times = new long[capacity];
    }

    public int Capacity { get; }

    public int Count
    {
        get { lock (_lock) return _count; }
    }

    public void Add(long timestampMs, IReadOnlyDictionary<string, double> values)
    {
        lock (_lock)
        {
            var slot = _head;
            _times[slot] = timestampMs;
            foreach (var column in _columns.Values)
                column[slot] = double.NaN;
            foreach (var (key, value) in values)
            {
                if (!_columns.TryGetValue(key, out var column))
                {
                    column = new double[Capacity];
                    Array.Fill(column, double.NaN);
                    _columns[key] = column;
                }
                column[slot] = value;
            }
            _head = (_head + 1) % Capacity;
            if (_count < Capacity)
                _count++;
        }
    }

    public long? OldestTimestamp
    {
        get
        {
            lock (_lock)
                return _count == 0 ? null : _times[(_head - _count + Capacity) % Capacity];
        }
    }

    /// <summary>Returns samples for <paramref name="key"/> with timestamp in [fromMs, toMs], oldest first.</summary>
    public (long[] Times, double[] Values) Snapshot(string key, long fromMs, long toMs = long.MaxValue)
    {
        lock (_lock)
        {
            if (!_columns.TryGetValue(key, out var column) || _count == 0)
                return (Array.Empty<long>(), Array.Empty<double>());

            var times = new List<long>(_count);
            var values = new List<double>(_count);
            var start = (_head - _count + Capacity) % Capacity;
            for (var i = 0; i < _count; i++)
            {
                var idx = (start + i) % Capacity;
                var t = _times[idx];
                if (t < fromMs || t > toMs)
                    continue;
                times.Add(t);
                values.Add(column[idx]);
            }
            return (times.ToArray(), values.ToArray());
        }
    }

    public double? Latest(string key)
    {
        lock (_lock)
        {
            if (_count == 0 || !_columns.TryGetValue(key, out var column))
                return null;
            var v = column[(_head - 1 + Capacity) % Capacity];
            return double.IsNaN(v) ? null : v;
        }
    }
}
