using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's RunAutomationStep.cs and CMD.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal static class AutomationPrograms
{
#if DEBUG
    internal static Func<string, bool> ProgramExistsForVerification;
    internal static Func<string, bool> ProgramRunningForVerification;
    internal static bool? ElevatedForVerification;
    internal static int? RunWin32ErrorForVerification;
    internal static bool CloseNoWindowForVerification;
    internal static bool CloseRefusesForVerification;
#endif

    internal static async Task<string> RunAsync(string path, string arguments, bool hidden, bool wait, bool once, AutomationRun run, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Choose a program to run.";
        if (run != null) run.Output = "";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            if (ElevatedForVerification == true)
                return "Pathweft runs as administrator, and programs started from here would too. Run it from the normal Pathweft.";
            bool exists = ProgramExistsForVerification != null ? ProgramExistsForVerification(path) : File.Exists(path);
            if (!exists) return "The program file was not found.";
            if (RunWin32ErrorForVerification == ErrorElevationRequired)
                return "This program needs administrator rights, which an automation does not give.";
            if (once && ProgramRunningForVerification?.Invoke(path) == true) return null;
            AutomationSteps.CallsForVerification.Add($"program.run {path} hidden={(hidden ? "1" : "0")} wait={(wait ? "1" : "0")}");
            return null;
        }
#endif
        if (FileLocksmith.IsElevated())
            return "Pathweft runs as administrator, and programs started from here would too. Run it from the normal Pathweft.";
        if (!File.Exists(path)) return "The program file was not found.";
        if (once && FindProcesses(path) is { Count: > 0 } already)
        {
            foreach (var p in already) p.Dispose();
            return null;
        }
        bool listen = wait && hidden && run != null;
        var info = new ProcessStartInfo
        {
            RedirectStandardOutput = listen,
            FileName = path,
            Arguments = arguments ?? "",
            WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            UseShellExecute = false,
            CreateNoWindow = hidden,
            WindowStyle = hidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
        };
        try
        {
            using var process = Process.Start(info);
            if (process == null) return "The program did not start.";
            if (!wait) return null;
            var written = listen ? ReadAsync(process.StandardOutput, cancel) : null;
            await EndOf(process, cancel).ConfigureAwait(false);
            // A program it started can hold its output open: what came by then counts.
            if (written != null && await Task.WhenAny(written, Task.Delay(2000, cancel)).ConfigureAwait(false) == written) run.Output = await written.ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorElevationRequired)
        {
            return "This program needs administrator rights, which an automation does not give.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return $"The program could not be started: {ex.Message}";
        }
    }

    // WaitForExitAsync would also wait for the end of a redirected output, which a program left behind can hold open.
    static async Task EndOf(Process process, CancellationToken cancel)
    {
        while (!process.HasExited) await Task.Delay(100, cancel).ConfigureAwait(false);
    }

    /// Reads to the end, so a talkative program is never held up, and keeps the first part.
    static async Task<string> ReadAsync(StreamReader from, CancellationToken cancel)
    {
        const int Most = 2000;
        var kept = new System.Text.StringBuilder();
        var part = new char[4096];
        try
        {
            while (await from.ReadAsync(part, cancel).ConfigureAwait(false) is > 0 and int n)
                if (kept.Length < Most) kept.Append(part, 0, Math.Min(n, Most - kept.Length));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { } // the program or the run ended
        return kept.ToString().TrimEnd();
    }

    internal static async Task<string> CloseAsync(string program, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(program)) return "Choose a program to close.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            bool running = ProgramRunningForVerification == null || ProgramRunningForVerification(program);
            if (!running) return "The program is not running.";
            if (CloseNoWindowForVerification) return "The program has no window to close.";
            AutomationSteps.CallsForVerification.Add($"program.close {program}");
            return CloseRefusesForVerification ? "The program stayed open after being asked to close." : null;
        }
#endif
        var targets = FindProcesses(program);
        if (targets.Count == 0) return "The program is not running.";
        try
        {
            var pids = new HashSet<uint>(targets.Select(p => (uint)p.Id));
            int sent = 0;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pids.Contains(pid) && PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero)) sent++;
                return true;
            }, IntPtr.Zero);
            if (sent == 0) return "The program has no window to close.";

            long deadline = Environment.TickCount64 + 10_000;
            while (Environment.TickCount64 < deadline)
            {
                if (targets.All(HasExited)) return null;
                await Task.Delay(100, cancel).ConfigureAwait(false);
            }
            return targets.All(HasExited) ? null : "The program stayed open after being asked to close.";
        }
        finally
        {
            foreach (var p in targets) p.Dispose();
        }
    }

    static List<Process> FindProcesses(string program)
    {
        bool byPath = program.Contains('\\') || program.Contains('/');
        string wantedName = Path.GetFileNameWithoutExtension(program);
        int self = Environment.ProcessId;
        var matched = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            bool hit = false;
            try
            {
                if (p.Id == self) hit = false;
                else if (byPath) hit = string.Equals(p.MainModule?.FileName, program, StringComparison.OrdinalIgnoreCase);
                else hit = string.Equals(p.ProcessName, wantedName, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            if (hit) matched.Add(p);
            else p.Dispose();
        }
        return matched;
    }

    static bool HasExited(Process p)
    {
        try { return p.HasExited; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return true; }
    }

    const int ErrorElevationRequired = 740;
    const uint WmClose = 0x0010, GwOwner = 4;
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
}
