using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VRAMbo.Core.Platform;

/// <summary>Which rights a program from the user's own folders gets.</summary>
internal enum RunAs
{
    /// <summary>VRAMbo has no admin rights, so there is nothing to hand on.</summary>
    Self,
    /// <summary>VRAMbo is elevated: borrow the rights of the normal desktop.</summary>
    DesktopUser,
    /// <summary>VRAMbo is elevated and has no lower rights to give: don't start the program at all.</summary>
    Nobody,
}

/// <summary>What matters about the rights a process runs with.</summary>
internal readonly record struct Rights(bool Elevated, string? User);

/// <summary>
/// Runs a command-line program that lives in a folder the user can write to, with its output redirected. Any program of
/// that user could have replaced such a file, so it never gets VRAMbo's admin rights: when VRAMbo runs as
/// administrator, the program is started with the rights of the desktop (Explorer) instead, or not at all.
/// </summary>
internal sealed class UserProgram : IDisposable
{
    private const int HighIntegrity = 0x3000;
    private static volatile bool _failed;

    private UserProgram(Process process, StreamReader output, StreamReader error) => (Process, Output, Error) = (process, output, error);

    public Process Process { get; }
    public StreamReader Output { get; }
    public StreamReader Error { get; }

    /// <summary>False when VRAMbo is elevated and can't start programs without passing its admin rights on.</summary>
    public static bool IsAvailable
    {
        get
        {
            var self = Own();
            if (!self.Elevated)
                return true;
            using var token = DesktopToken();
            return !_failed && Decide(self, token == null ? null : Read(token)) == RunAs.DesktopUser;
        }
    }

    /// <param name="self">VRAMbo's own rights.</param>
    /// <param name="desktop">The rights Explorer runs with, or null if they couldn't be read.</param>
    internal static RunAs Decide(Rights self, Rights? desktop) =>
        !self.Elevated ? RunAs.Self
        // The desktop is elevated too when UAC is off. Another user means VRAMbo runs under a separate admin account,
        // whose folders the desktop's user has no business in.
        : desktop is { Elevated: false, User: not null } d && d.User == self.User ? RunAs.DesktopUser
        : RunAs.Nobody;

    /// <summary>Returns null if the program may not be started. Throws <see cref="Win32Exception"/> if starting it fails.</summary>
    public static UserProgram? Start(string exe, string arguments)
    {
        var self = Own();
        if (!self.Elevated)
            return StartAsSelf(exe, arguments);
        // The token that was checked is the one that gets used.
        using var token = DesktopToken();
        if (token == null || Decide(self, Read(token)) != RunAs.DesktopUser)
            return null;
        try
        {
            var program = StartWithToken(token, exe, arguments);
            _failed = false;
            return program;
        }
        catch
        {
            _failed = true;
            throw;
        }
    }

    private static UserProgram? StartAsSelf(string exe, string arguments)
    {
        var process = Process.Start(new ProcessStartInfo(exe, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        });
        return process == null ? null : new UserProgram(process, process.StandardOutput, process.StandardError);
    }

    private static UserProgram StartWithToken(SafeAccessTokenHandle token, string exe, string arguments)
    {
        var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        Process? process = null;
        try
        {
            var startup = new StartupInfo
            {
                Size = Marshal.SizeOf<StartupInfo>(),
                Flags = UseStdHandles,
                StdOutput = output.ClientSafePipeHandle.DangerousGetHandle(),
                StdError = error.ClientSafePipeHandle.DangerousGetHandle(),
            };
            var commandLine = new StringBuilder($"\"{exe}\" {arguments}");
            // Suspended, so it can't be gone before there is a Process for it.
            if (!CreateProcessWithTokenW(token, 0, exe, commandLine, CreateSuspended | CreateNoWindow, IntPtr.Zero,
                    Path.GetDirectoryName(exe), ref startup, out var info))
                throw new Win32Exception();
            try
            {
                process = Process.GetProcessById(info.ProcessId);
                _ = process.SafeHandle;
                if (ResumeThread(info.Thread) == uint.MaxValue)
                    throw new Win32Exception();
            }
            catch
            {
                TerminateProcess(info.Process, 1);
                throw;
            }
            finally
            {
                CloseHandle(info.Thread);
                CloseHandle(info.Process);
            }
            // Only the program holds the writing ends now, so reading stops when it does.
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
            return new UserProgram(process, new StreamReader(output, Encoding.UTF8), new StreamReader(error, Encoding.UTF8));
        }
        catch
        {
            process?.Dispose();
            output.Dispose();
            error.Dispose();
            throw;
        }
    }

    private static Rights Own()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return Read(identity);
    }

    private static Rights? Read(SafeAccessTokenHandle token)
    {
        try
        {
            using var identity = new WindowsIdentity(token.DangerousGetHandle());
            return Read(identity);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Rights Read(WindowsIdentity identity) =>
        new(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) || Integrity(identity.AccessToken) >= HighIntegrity,
            identity.User?.Value);

    /// <summary>Unreadable counts as high, which errs on the side of not starting anything.</summary>
    private static int Integrity(SafeAccessTokenHandle token)
    {
        GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var length);
        if (length <= 0)
            return int.MaxValue;
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _))
                return int.MaxValue;
            // S-1-16-<level>
            var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;
            return int.TryParse(sid[(sid.LastIndexOf('-') + 1)..], out var level) ? level : int.MaxValue;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>A copy of the token of the process that shows the desktop, normally Explorer.</summary>
    private static SafeAccessTokenHandle? DesktopToken()
    {
        var window = GetShellWindow();
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var pid) == 0)
            return null;
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process.IsInvalid)
            return null;
        if (!OpenProcessToken(process, TokenDuplicate | TokenQuery, out var token))
        {
            token.Dispose();
            return null;
        }
        using (token)
        {
            if (DuplicateTokenEx(token, TokenAssignPrimary | TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAdjustSessionId,
                    IntPtr.Zero, SecurityImpersonation, TokenPrimary, out var copy))
                return copy;
            copy.Dispose();
            return null;
        }
    }

    public void Dispose() => Process.Dispose();

    private const int UseStdHandles = 0x100;
    private const uint CreateSuspended = 0x4, CreateNoWindow = 0x08000000;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenAssignPrimary = 0x1, TokenDuplicate = 0x2, TokenQuery = 0x8, TokenAdjustDefault = 0x80, TokenAdjustSessionId = 0x100;
    private const int SecurityImpersonation = 2, TokenPrimary = 1, TokenIntegrityLevel = 25;

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, uint access, IntPtr attributes, int impersonationLevel,
        int tokenType, out SafeAccessTokenHandle copy);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, IntPtr info, int length, out int needed);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessWithTokenW(SafeAccessTokenHandle token, uint logonFlags, string exe, StringBuilder commandLine,
        uint creationFlags, IntPtr environment, string? folder, ref StartupInfo startup, out ProcessInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
