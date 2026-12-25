using System.Runtime.InteropServices;
using System.Text;

namespace RigWatch.Core.Platform;

public readonly record struct ProcessEntry(int Pid, int ParentPid, string Name);

/// <summary>Which processes run, who started them, and which local ports they listen on. No admin rights needed.</summary>
internal static class ProcessTable
{
    /// <summary>Every running process. Names come without ".exe".</summary>
    public static List<ProcessEntry> Snapshot()
    {
        var list = new List<ProcessEntry>(400);
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle)
            return list;
        try
        {
            var e = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (var ok = Process32FirstW(snapshot, ref e); ok; ok = Process32NextW(snapshot, ref e))
            {
                var name = e.ExeFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? e.ExeFile[..^4] : e.ExeFile;
                list.Add(new ProcessEntry((int)e.ProcessId, (int)e.ParentProcessId, name));
            }
            return list;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <summary>Full path of a process's program, or null when Windows won't say (it exited or is protected).</summary>
    public static string? PathOf(int pid)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, (uint)pid);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>TCP ports (IPv4) the given processes are listening on.</summary>
    public static List<(int Port, int Pid)> ListeningPorts(IReadOnlySet<int> pids)
    {
        var result = new List<(int, int)>();
        if (pids.Count == 0)
            return result;
        uint size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
        // The table can grow between the two calls.
        size += 4096;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidListener, 0) != 0)
                return result;
            var count = Marshal.ReadInt32(buffer);
            for (var i = 0; i < count; i++)
            {
                // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, pid.
                var row = buffer + 4 + i * 24;
                var pid = Marshal.ReadInt32(row + 20);
                if (!pids.Contains(pid))
                    continue;
                var raw = Marshal.ReadInt32(row + 8);
                result.Add((((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF), pid));
            }
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private const uint SnapProcess = 0x2;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr table, ref uint size, bool order, uint family, int tableClass, uint reserved);
}
