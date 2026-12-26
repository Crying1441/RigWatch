using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using VRAMbo.Core.Platform;
using VRAMbo.Core.Sensors;

namespace VRAMbo.Helper;

internal static class Program
{
    private const int AccessDenied = 5, BadArguments = 87, Failed = 1;
    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(20);

    private static int Main(string[] args)
    {
        // Also for DLLs that are loaded by name later on.
        if (!SetDefaultDllDirectories(0x800))
            return Marshal.GetLastPInvokeError();
        try
        {
            switch (args)
            {
                case ["--service"]:
                    ServiceBase.Run(new Service());
                    return 0;
                case ["--install"]:
                    return AsAdmin(Install);
                case ["--uninstall"]:
                    return AsAdmin(Uninstall);
                case ["--console"]:
                    // For trying it out without installing. Gets no more rights than whoever starts it.
                    RunFeed(CancellationToken.None);
                    return 0;
                default:
                    Console.Error.WriteLine("Reads CPU, motherboard and drive sensors for VRAMbo. Set it up in VRAMbo's Settings.");
                    return BadArguments;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return ex is Win32Exception { NativeErrorCode: not 0 } win ? win.NativeErrorCode : Failed;
        }
    }

    private static int AsAdmin(Action action)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return AccessDenied;
        action();
        return 0;
    }

    private static void Install()
    {
        ServiceControl.Stop(HelperProtocol.ServiceName);
        Directory.CreateDirectory(HelperProtocol.InstallDir);
        // The copy gets the access rules of Program Files, not those of the folder it came from.
        Retry(() => File.Copy(Environment.ProcessPath!, HelperProtocol.InstalledExe, overwrite: true));
        ServiceControl.Install(HelperProtocol.ServiceName, HelperProtocol.DisplayName,
            "Reads CPU, motherboard and drive temperatures for VRAMbo. Runs only while VRAMbo uses it.",
            $"\"{HelperProtocol.InstalledExe}\" --service");
    }

    private static void Uninstall()
    {
        ServiceControl.Stop(HelperProtocol.ServiceName);
        ServiceControl.Remove(HelperProtocol.ServiceName);
        if (!Directory.Exists(HelperProtocol.InstallDir))
            return;
        Retry(() => File.Delete(HelperProtocol.InstalledExe));
        if (!Directory.EnumerateFileSystemEntries(HelperProtocol.InstallDir).Any())
            Directory.Delete(HelperProtocol.InstallDir);
    }

    /// <summary>The file stays locked for a moment after the service has stopped.</summary>
    private static void Retry(Action action)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (i < 20 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(250);
            }
        }
    }

    private static void RunFeed(CancellationToken stop)
    {
        LhmSource? source = null;
        try
        {
            // Opened by the first listener, so a pipe that can't be opened doesn't touch the hardware.
            new SensorFeed(HelperProtocol.PipeName, () => Read(source ??= new LhmSource(gpu: false, cpuBoard: true, CpuTopology.Detect().PerformanceCoreCount)))
                .RunAsync(IdleLimit, stop).GetAwaiter().GetResult();
        }
        finally
        {
            source?.Dispose();
        }
    }

    private static HelperReading[] Read(LhmSource source)
    {
        var values = new Dictionary<string, double>();
        source.Read(values);
        return source.Sensors.Where(s => values.ContainsKey(s.Key))
            .Select(s => new HelperReading(s.Key, s.Name, s.Unit, s.Hardware, s.Category, values[s.Key])).ToArray();
    }

    /// <summary>Anyone signed in may start it, so the arguments it is started with are ignored.</summary>
    private sealed class Service : ServiceBase
    {
        private readonly CancellationTokenSource _stop = new();
        private Task? _feed;

        public Service() => (ServiceName, AutoLog, CanShutdown) = (HelperProtocol.ServiceName, false, true);

        protected override void OnStart(string[] args) => _feed = Task.Run(() =>
        {
            try
            {
                RunFeed(_stop.Token);
            }
            catch (Exception)
            {
                ExitCode = 1064; // ERROR_EXCEPTION_IN_SERVICE
            }
            if (!_stop.IsCancellationRequested)
                Task.Run(Stop);
        });

        protected override void OnStop()
        {
            _stop.Cancel();
            _feed?.Wait(TimeSpan.FromSeconds(15));
        }

        protected override void OnShutdown() => OnStop();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint flags);
}
