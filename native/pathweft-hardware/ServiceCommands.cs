using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware;

internal static class ServiceCommands
{
    private const uint Connect = 1, CreateServiceAccess = 2, QueryStatus = 4, ChangeConfig = 2, StartAccess = 0x10, DeleteAccess = 0x10000;
    private const uint OwnProcess = 0x10, AutoStart = 2, NormalError = 1;
    private const int DoesNotExist = 1060;
    private const string DisplayName = "Pathweft hardware service";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static void Execute(string command)
    {
        switch (command)
        {
            case "install": Install(); break;
            case "uninstall": Uninstall(); break;
            case "start": Start(); break;
            case "stop": Stop(); break;
            case "status": Status(); break;
            default: throw new ArgumentException("Unknown hardware service command.");
        }
    }

    private static void Install()
    {
        using var manager = Checked(OpenSCManagerW(null, null, Connect | CreateServiceAccess));
        using var existing = OpenServiceW(manager, Program.Service, ChangeConfig | StartAccess | QueryStatus);
        int error = Marshal.GetLastPInvokeError();
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the service executable.");
        if (!Path.GetFileName(executable).Equals("pathweft-hardwared.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Install must run from pathweft-hardwared.exe.");
        // A LocalSystem service must run from a folder only administrators can change, as the network service does.
        string programFiles = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).TrimEnd('\\') + "\\";
        if (!Path.GetFullPath(executable).StartsWith(programFiles, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Install must run from the copy Pathweft's setup put under Program Files.");
        string commandLine = $"\"{executable}\"";
        if (existing.IsInvalid)
        {
            if (error != DoesNotExist) throw new Win32Exception(error);
            using var created = Checked(CreateServiceW(manager, Program.Service, DisplayName, ChangeConfig | StartAccess | QueryStatus,
                OwnProcess, AutoStart, NormalError, commandLine, null, IntPtr.Zero, null, null, null));
            SetRecovery(created);
        }
        else
        {
            Stop();
            Check(ChangeServiceConfigW(existing, OwnProcess, AutoStart, NormalError, commandLine,
                null, IntPtr.Zero, null, "LocalSystem", null, DisplayName));
            SetRecovery(existing);
        }
        Start();
    }

    private static void SetRecovery(ScHandle service)
    {
        var description = new Description { Text = "Samples hardware sensors and maintains Pathweft thermal history and spike logs." };
        Check(ChangeDescription(service, 1, ref description));
        IntPtr actions = Marshal.AllocHGlobal(3 * 8);
        try
        {
            int[] delays = [5000, 30000, 60000];
            for (int i = 0; i < delays.Length; i++)
            {
                Marshal.WriteInt32(actions, i * 8, 1); // SC_ACTION_RESTART
                Marshal.WriteInt32(actions, i * 8 + 4, delays[i]);
            }
            var recovery = new FailureActions { ResetPeriod = 86400, Count = 3, Actions = actions };
            Check(ChangeFailureActions(service, 2, ref recovery));
        }
        finally { Marshal.FreeHGlobal(actions); }
    }

    private static void Uninstall()
    {
        using var manager = Checked(OpenSCManagerW(null, null, Connect));
        using var service = OpenServiceW(manager, Program.Service, DeleteAccess);
        int error = Marshal.GetLastPInvokeError();
        if (service.IsInvalid && error == DoesNotExist) return;
        if (service.IsInvalid) throw new Win32Exception(error);
        Stop();
        Check(DeleteService(service));
    }

    // THERM-51: only the sampler's explicit recovery asks SYSTEM to start PawnIO.
    internal static bool PawnIoRunning(bool startIfStopped = false)
    {
        using var manager = Checked(OpenSCManagerW(null, null, Connect));
        using var driver = OpenServiceW(manager, "PawnIO", QueryStatus | (startIfStopped ? StartAccess : 0));
        if (driver.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == DoesNotExist) return false;
            throw new Win32Exception(error);
        }
        Check(QueryServiceStatusEx(driver, 0, out var status, Marshal.SizeOf<StatusProcess>(), out _));
        if (status.State == 1 && startIfStopped) Check(StartServiceW(driver, 0, IntPtr.Zero));
        return status.State == 4;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(ScHandle service, int argc, IntPtr argv);

    private static void Start()
    {
        using var service = new ServiceController(Program.Service);
        if (service.Status == ServiceControllerStatus.StopPending) service.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
        if (service.Status == ServiceControllerStatus.Stopped) service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, Timeout);
    }

    private static void Stop()
    {
        using var service = new ServiceController(Program.Service);
        try
        {
            if (service.Status == ServiceControllerStatus.Stopped) return;
            if (service.Status == ServiceControllerStatus.StartPending) service.WaitForStatus(ServiceControllerStatus.Running, Timeout);
            if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
            service.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
        }
        catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: DoesNotExist }) { }
    }

    private static void Status()
    {
        using var manager = Checked(OpenSCManagerW(null, null, Connect));
        using var service = OpenServiceW(manager, Program.Service, QueryStatus);
        int error = Marshal.GetLastPInvokeError();
        if (service.IsInvalid)
        {
            if (error != DoesNotExist) throw new Win32Exception(error);
            Console.WriteLine("{\"state\":\"not_installed\",\"pid\":0}");
            return;
        }
        Check(QueryServiceStatusEx(service, 0, out var status, Marshal.SizeOf<StatusProcess>(), out _));
        string state = status.State switch
        {
            1 => "stopped", 2 => "start_pending", 3 => "stop_pending", 4 => "running",
            5 => "continue_pending", 6 => "pause_pending", 7 => "paused", _ => "unknown"
        };
        Console.WriteLine(JsonSerializer.Serialize(new { state, pid = status.Pid }, Protocol.Json));
    }

    private static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastPInvokeError()); }
    private static ScHandle Checked(ScHandle handle)
    {
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw new Win32Exception(error);
    }

    private sealed class ScHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ScHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Description { public string Text; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FailureActions { public uint ResetPeriod; public IntPtr RebootMessage, Command; public uint Count; public IntPtr Actions; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StatusProcess { public uint Type, State, Accepted, Win32Exit, ServiceExit, Checkpoint, Hint, Pid, Flags; }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ScHandle OpenSCManagerW(string machine, string database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ScHandle OpenServiceW(ScHandle manager, string name, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ScHandle CreateServiceW(ScHandle manager, string name, string display, uint access, uint type, uint start, uint error,
        string binary, string group, IntPtr tag, string dependencies, string account, string password);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(ScHandle service, uint type, uint start, uint error,
        string binary, string group, IntPtr tag, string dependencies, string account, string password, string display);
    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", ExactSpelling = true, SetLastError = true)]
    private static extern bool ChangeDescription(ScHandle service, uint level, ref Description description);
    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", ExactSpelling = true, SetLastError = true)]
    private static extern bool ChangeFailureActions(ScHandle service, uint level, ref FailureActions actions);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(ScHandle service, int level, out StatusProcess status, int bytes, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(ScHandle service);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
