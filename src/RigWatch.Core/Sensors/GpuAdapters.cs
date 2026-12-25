using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace RigWatch.Core.Sensors;

public enum GpuVendor
{
    Other,
    Nvidia,
    Amd,
    Intel,
}

/// <summary>A graphics adapter as Windows lists it.</summary>
/// <param name="DedicatedGb">Memory only the GPU can use.</param>
/// <param name="SharedGb">System RAM the GPU may borrow.</param>
/// <param name="Luid">The adapter's id as written in performance counter names, so counters of two GPUs aren't mixed.</param>
public sealed partial record GpuAdapter(string Name, GpuVendor Vendor, double DedicatedGb, double SharedGb, string Luid)
{
    /// <summary>
    /// Built into the CPU and running from system RAM. Chips that set aside a large block for themselves (AMD's Ryzen
    /// AI Max) behave like a card with that much VRAM, so they don't count.
    /// </summary>
    public bool IsIntegrated => DedicatedGb < 1 || (DedicatedGb < 8 && IntegratedName().IsMatch(Name));

    /// <summary>What a model can use: VRAM, or for an integrated GPU its own memory plus the RAM it may borrow.</summary>
    public double UsableGb => IsIntegrated ? DedicatedGb + SharedGb : DedicatedGb;

    [GeneratedRegex(@"Radeon(\(TM\))? Graphics|Radeon(\(TM\))? \d{3}M\b|\bUHD\b|\bIris\b|Intel(\(R\))? Graphics|Arc(\(TM\))? (\d{3}[A-Z]\b|Graphics)", RegexOptions.IgnoreCase)]
    private static partial Regex IntegratedName();
}

/// <summary>A GPU RigWatch reports, and the key prefix its sensors use. "gpu0" is the one the app is built around.</summary>
public sealed record GpuSlot(string Prefix, GpuAdapter Adapter);

public static unsafe class GpuAdapters
{
    private const double Gb = 1024.0 * 1024 * 1024;

    /// <summary>
    /// Decides which adapters to report besides the ones NVIDIA's library already covers. An integrated GPU is only
    /// used when there is no graphics card, because next to one it just draws the desktop.
    /// </summary>
    public static IReadOnlyList<GpuSlot> Choose(IReadOnlyList<GpuAdapter> all, int nvmlCount)
    {
        var rest = all.Where(a => a.Vendor != GpuVendor.Other && (nvmlCount == 0 || a.Vendor != GpuVendor.Nvidia))
            .OrderByDescending(a => a.DedicatedGb).ToList();
        var cards = rest.Where(a => !a.IsIntegrated).ToList();
        if (cards.Count == 0 && nvmlCount == 0)
            cards = rest.OrderByDescending(a => a.UsableGb).Take(1).ToList();
        return cards.Select((a, i) => new GpuSlot($"gpu{nvmlCount + i}", a)).ToList();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);

    /// <summary>Every hardware adapter, or an empty list if Windows can't say.</summary>
    public static IReadOnlyList<GpuAdapter> Detect()
    {
        const uint software = 2;
        var result = new List<GpuAdapter>();
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(in iid, out var factory) != 0)
                return result;
            try
            {
                for (uint i = 0; ; i++)
                {
                    IntPtr adapter;
                    var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Method(factory, 12);
                    if (enumAdapters1(factory, i, &adapter) != 0)
                        return result;
                    try
                    {
                        AdapterDesc1 desc;
                        var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)Method(adapter, 10);
                        if (getDesc1(adapter, &desc) != 0 || (desc.Flags & software) != 0)
                            continue;
                        var luid = $"luid_0x{desc.LuidHigh:X8}_0x{desc.LuidLow:X8}";
                        if (result.All(a => a.Luid != luid))
                            result.Add(new GpuAdapter(new string(desc.Description).Trim(), VendorOf(desc.VendorId),
                                desc.DedicatedVideoMemory / Gb, desc.SharedSystemMemory / Gb, luid));
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return result;
        }
    }

    private static GpuVendor VendorOf(uint id) => id switch
    {
        0x10DE => GpuVendor.Nvidia,
        0x1002 or 0x1022 => GpuVendor.Amd,
        0x8086 => GpuVendor.Intel,
        _ => GpuVendor.Other,
    };

    private static void* Method(IntPtr comObject, int slot) => (*(void***)comObject)[slot];
}
