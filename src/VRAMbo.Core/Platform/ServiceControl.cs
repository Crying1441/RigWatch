using System.ComponentModel;
using System.Runtime.InteropServices;

namespace VRAMbo.Core.Platform;

/// <summary>Installs, starts and removes one Windows service.</summary>
internal static class ServiceControl
{
    private const uint ScConnect = 0x1, ScCreate = 0x2;
    private const uint QueryStatus = 0x4, StartRight = 0x10, StopRight = 0x20, Delete = 0x10000, WriteDac = 0x40000, ChangeConfig = 0x2;
    private const uint OwnProcess = 0x10, DemandStart = 3, ErrorNormal = 1, NoChange = 0xFFFFFFFF;
    private const int NotFound = 1060, AlreadyRunning = 1056, NotRunning = 1062;
    private const uint Stopped = 1;

    // What Windows gives a service by default, plus RP for IU: whoever is signed in may start it. Not stop or change it.
    private const string Access = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPLOCRRC;;;IU)";

    /// <summary>Starts it if it isn't running. Returns false if it isn't installed.</summary>
    public static bool Start(string name)
    {
        using var service = Open(name, StartRight, ScConnect);
        if (service == null)
            return false;
        if (!StartServiceW(service, 0, IntPtr.Zero) && Marshal.GetLastPInvokeError() is not AlreadyRunning and var error)
            throw new Win32Exception(error);
        return true;
    }

    /// <summary>Stops it and waits until its program has ended.</summary>
    public static void Stop(string name)
    {
        using var service = Open(name, StopRight | QueryStatus, ScConnect);
        if (service == null)
            return;
        if (!ControlService(service, 1, out _) && Marshal.GetLastPInvokeError() is not NotRunning and var error)
            throw new Win32Exception(error);
        for (var i = 0; i < 100; i++)
        {
            if (!QueryServiceStatus(service, out var status))
                throw new Win32Exception();
            if (status.State == Stopped)
                return;
            Thread.Sleep(200);
        }
        throw new TimeoutException("The service didn't stop.");
    }

    /// <summary>Creates it, or points an existing one at this command. Runs as SYSTEM, only when something starts it.</summary>
    public static void Install(string name, string displayName, string description, string command)
    {
        const uint rights = ChangeConfig | WriteDac;
        using var manager = OpenManager(ScConnect | ScCreate);
        var service = OpenServiceW(manager, name, rights);
        if (service.IsInvalid)
        {
            if (Marshal.GetLastPInvokeError() is not NotFound and var error)
                throw new Win32Exception(error);
            service.Dispose();
            service = CreateServiceW(manager, name, displayName, rights, OwnProcess, DemandStart, ErrorNormal, command, null, IntPtr.Zero, null, null, null);
            if (service.IsInvalid)
                throw new Win32Exception();
        }
        else if (!ChangeServiceConfigW(service, OwnProcess, DemandStart, NoChange, command, null, IntPtr.Zero, null, "LocalSystem", null, displayName))
        {
            throw new Win32Exception();
        }
        using (service)
        {
            var text = Marshal.StringToHGlobalUni(description);
            try
            {
                if (!ChangeServiceConfig2W(service, 1, ref text))
                    throw new Win32Exception();
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(Access, 1, out var descriptor, IntPtr.Zero))
                throw new Win32Exception();
            try
            {
                if (!SetServiceObjectSecurity(service, 4, descriptor))
                    throw new Win32Exception();
            }
            finally
            {
                LocalFree(descriptor);
            }
        }
    }

    public static void Remove(string name)
    {
        using var service = Open(name, Delete, ScConnect);
        if (service != null && !DeleteService(service))
            throw new Win32Exception();
    }

    private static ServiceHandle? Open(string name, uint rights, uint managerRights)
    {
        using var manager = OpenManager(managerRights);
        var service = OpenServiceW(manager, name, rights);
        if (!service.IsInvalid)
            return service;
        var error = Marshal.GetLastPInvokeError();
        service.Dispose();
        return error == NotFound ? null : throw new Win32Exception(error);
    }

    private static ServiceHandle OpenManager(uint rights)
    {
        var manager = OpenSCManagerW(null, null, rights);
        return manager.IsInvalid ? throw new Win32Exception() : manager;
    }

    private sealed class ServiceHandle() : SafeHandle(IntPtr.Zero, ownsHandle: true)
    {
        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type, State, Accepted, ExitCode, SpecificExitCode, CheckPoint, WaitHint;
    }

    private const string Dll = "advapi32.dll";

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenSCManagerW(string? machine, string? database, uint rights);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager, string name, uint rights);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle CreateServiceW(ServiceHandle manager, string name, string displayName, uint rights, uint type, uint start,
        uint errorControl, string command, string? group, IntPtr tag, string? dependencies, string? account, string? password);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(ServiceHandle service, uint type, uint start, uint errorControl, string command, string? group,
        IntPtr tag, string? dependencies, string? account, string? password, string displayName);

    [DllImport(Dll, SetLastError = true)]
    private static extern bool ChangeServiceConfig2W(ServiceHandle service, uint level, ref IntPtr description);

    [DllImport(Dll, SetLastError = true)]
    private static extern bool SetServiceObjectSecurity(ServiceHandle service, uint parts, IntPtr descriptor);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out IntPtr descriptor, IntPtr size);

    [DllImport(Dll, SetLastError = true)]
    private static extern bool StartServiceW(ServiceHandle service, uint count, IntPtr arguments);

    [DllImport(Dll, SetLastError = true)]
    private static extern bool ControlService(ServiceHandle service, uint control, out ServiceStatus status);

    [DllImport(Dll, SetLastError = true)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DllImport(Dll, SetLastError = true)]
    private static extern bool DeleteService(ServiceHandle service);

    [DllImport(Dll)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
