// KEY-02 (docs/TOOLKIT.md): whether Windows passes on what a macro sends. A program that runs as administrator, the lock screen and
// the UAC desktop take no input from an ordinary program, and SendInput does not say so (Microsoft's SendInput page).
using System.Runtime.InteropServices;

namespace FileExplorer.Macros;

internal static class MacroInput
{
#if DEBUG
    internal static Func<bool> RefusedForVerification;
#endif
    static readonly object Sync = new();
    static IntPtr lastWindow;
    static bool lastRefused;

    /// Input sent now would not arrive.
    internal static bool Refused()
    {
#if DEBUG
        if (RefusedForVerification != null) return RefusedForVerification();
        if (MacroPlayer.SendForVerification != null) return false;
#endif
        IntPtr desktop = OpenInputDesktop(0, false, 0x0001);
        if (desktop == IntPtr.Zero) return true;
        CloseDesktop(desktop);
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return false;
        lock (Sync)
        {
            if (window == lastWindow) return lastRefused;
            GetWindowThreadProcessId(window, out uint pid);
            lastRefused = Level(pid) > Level((uint)Environment.ProcessId);
            lastWindow = window;
            return lastRefused;
        }
    }

    /// The process's integrity level; one whose token this account may not read runs higher.
    static uint Level(uint pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid), token = IntPtr.Zero, buffer = IntPtr.Zero;
        try
        {
            if (process == IntPtr.Zero || !OpenProcessToken(process, 0x0008, out token)) return uint.MaxValue;
            GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int size);
            if (size <= 0) return uint.MaxValue;
            buffer = Marshal.AllocHGlobal(size);
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out _)) return uint.MaxValue;
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            return (uint)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(Marshal.ReadByte(GetSidSubAuthorityCount(sid)) - 1)));
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if (token != IntPtr.Zero) CloseHandle(token);
            if (process != IntPtr.Zero) CloseHandle(process);
        }
    }

    const int TokenIntegrityLevel = 25;
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr buffer, int size, out int needed);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
}
