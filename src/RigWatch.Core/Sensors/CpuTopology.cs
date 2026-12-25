using System.Runtime.InteropServices;

namespace RigWatch.Core.Sensors;

/// <summary>Logical processor layout, split into performance and efficiency cores on hybrid CPUs.</summary>
public sealed class CpuTopology
{
    public IReadOnlyList<int> PerformanceLogical { get; private init; } = Array.Empty<int>();
    public IReadOnlyList<int> EfficiencyLogical { get; private init; } = Array.Empty<int>();
    public int PerformanceCoreCount { get; private init; }
    public bool IsHybrid => PerformanceLogical.Count > 0 && EfficiencyLogical.Count > 0;

    public static CpuTopology Detect()
    {
        try
        {
            return DetectCore();
        }
        catch
        {
            return new CpuTopology();
        }
    }

    private static CpuTopology DetectCore()
    {
        const int relationProcessorCore = 0;
        uint length = 0;
        GetLogicalProcessorInformationEx(relationProcessorCore, IntPtr.Zero, ref length);
        if (length == 0)
            return new CpuTopology();

        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(relationProcessorCore, buffer, ref length))
                return new CpuTopology();

            var cores = new List<(byte EfficiencyClass, List<int> Logical)>();
            var offset = 0;
            while (offset < length)
            {
                var ptr = buffer + offset;
                var size = Marshal.ReadInt32(ptr, 4);
                // PROCESSOR_RELATIONSHIP starts at +8: Flags, EfficiencyClass, Reserved[20], GroupCount, then GROUP_AFFINITY[] at +32.
                var efficiencyClass = Marshal.ReadByte(ptr, 9);
                var groupCount = (ushort)Marshal.ReadInt16(ptr, 30);
                var logical = new List<int>();
                for (var g = 0; g < groupCount; g++)
                {
                    var affinityPtr = ptr + 32 + g * 16;
                    var mask = (ulong)Marshal.ReadInt64(affinityPtr);
                    var group = (ushort)Marshal.ReadInt16(affinityPtr, 8);
                    for (var bit = 0; bit < 64; bit++)
                        if ((mask & (1UL << bit)) != 0)
                            logical.Add(group * 64 + bit);
                }
                cores.Add((efficiencyClass, logical));
                offset += size;
            }

            var maxClass = cores.Max(c => c.EfficiencyClass);
            var minClass = cores.Min(c => c.EfficiencyClass);
            if (maxClass == minClass)
            {
                return new CpuTopology
                {
                    PerformanceLogical = cores.SelectMany(c => c.Logical).OrderBy(i => i).ToList(),
                    PerformanceCoreCount = cores.Count,
                };
            }

            var pCores = cores.Where(c => c.EfficiencyClass == maxClass).ToList();
            return new CpuTopology
            {
                PerformanceLogical = pCores.SelectMany(c => c.Logical).OrderBy(i => i).ToList(),
                EfficiencyLogical = cores.Where(c => c.EfficiencyClass != maxClass).SelectMany(c => c.Logical).OrderBy(i => i).ToList(),
                PerformanceCoreCount = pCores.Count,
            };
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);
}
