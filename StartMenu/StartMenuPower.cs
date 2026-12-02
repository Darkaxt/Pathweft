using System.Runtime.InteropServices;
using System.IO;
using Microsoft.Win32;

namespace FileExplorer.StartMenu;

/// SAB-02 (S6b): the power button and its menu, doing what Windows' own Start menu does: Shut down (with fast
/// startup when it is on), Restart, Sleep, Hibernate when available, Sign out, Lock and Switch user.
internal static class StartMenuPower
{
    internal static readonly (string Name, Action Run)[] Actions =
    [
        ("Switch user", () => WTSDisconnectSession(IntPtr.Zero, -1, false)),
        ("Sign out", () => ExitWindowsEx(0 /* EWX_LOGOFF */, Planned)),
        ("Lock", () => LockWorkStation()),
        ("Restart", () => Shutdown(0x4 /* SHUTDOWN_RESTART */)),
        ("Sleep", () => SetSuspendState(false, false, false)),
        ("Hibernate", () => SetSuspendState(true, false, false)),
        ("Shut down", () => Shutdown(0x8 /* SHUTDOWN_POWEROFF */ | (FastStartup ? 0x400u /* SHUTDOWN_HYBRID */ : 0))),
    ];

    internal static IEnumerable<(string Name, Action Run)> Available => Actions.Where(a => a.Name switch
    {
        "Hibernate" => IsPwrHibernateAllowed() && !HibernateHidden,
        "Sleep" => IsPwrSuspendAllowed(),
        _ => true,
    });

    /// SAB-20: the options menu as StartAllBack's (owner, 2026-12-02: "Missing icons and the update pending
    /// notification"): Switch user and Sign out, then Lock and Restart, then Sleep, Hibernate and Shut down, each with
    /// its icon, and, while Windows Update waits for a restart, "Update
    /// and shut down" before Shut down and "Update and restart" after it, with Windows' estimate and a shield. A null
    /// name is a separator.
    /// SAB-24 (owner 2026-12-02: "Hibernate shouldn't appear when expanded, because it doesn't appear in startallback"):
    /// as Windows 7's and StartAllBack's, the menu leaves out the button's own action; Hibernate, when listed, has the
    /// moon the button shows for it.
    internal static List<(string Name, string Glyph, Action Run)> Menu(string button)
    {
        var offered = Available.Where(a => a.Name != button).ToDictionary(a => a.Name, a => a.Run);
        bool update = UpdatePending; string estimate = Estimate;
        var menu = new List<(string Name, string Glyph, Action Run)>();
        void Add(string name, string glyph) { if (offered.TryGetValue(name, out var run)) menu.Add((name, glyph, run)); }
        Add("Switch user", "\uE748"); Add("Sign out", "\uE8D7"); menu.Add(default);
        Add("Lock", "\uE72E"); Add("Restart", "\uE777"); menu.Add(default);
        Add("Sleep", "\uE708"); Add("Hibernate", "\uE708");
        if (update) menu.Add(("Update and shut down" + estimate, "\uEA18", () => Shutdown(0x8 /* SHUTDOWN_POWEROFF */ | 0x40 /* SHUTDOWN_INSTALL_UPDATES */)));
        Add("Shut down", "\uE7E8");
        if (update) menu.Add(("Update and restart" + estimate, "\uEA18", () => Shutdown(0x4 /* SHUTDOWN_RESTART */ | 0x40 /* SHUTDOWN_INSTALL_UPDATES */)));
        return menu;
    }

    /// Windows Update has installed updates that finish at the next restart or shutdown (Windows' own menu then offers
    /// Update and shut down and Update and restart). Read only.
    internal static bool UpdatePending
    {
        get
        {
            try { using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"); return key != null; }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
        }
    }

    /// Windows Update's own estimate of the restart's downtime, as its menu shows it: " (estimate: 4 min)".
    static string Estimate
    {
        get
        {
            const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\WindowsUpdate\UX\RebootDowntime";
            try
            {
                int low = Registry.GetValue(key, "DowntimeEstimateLow", 0) is int l ? l : 0, high = Registry.GetValue(key, "DowntimeEstimateHigh", 0) is int h ? h : 0;
                return low <= 0 ? "" : high > low ? $" (estimate: {low}-{high} min)" : $" (estimate: {low} min)";
            }
            catch (Exception e) when (e is System.Security.SecurityException or IOException) { return ""; }
        }
    }

    /// The power button's own action, as StartAllBack's "Power button default action" sets it (Windows 7's
    /// Start_PowerButtonAction: 1 sign out, 2 shut down, 4 restart, 0x10 sleep, 0x40 hibernate, 0x100 switch user,
    /// 0x200 lock). An action this PC does not offer shows Sign out, as StartAllBack does.
    internal static (string Name, Action Run) Button(int action)
    {
        string name = action switch { 1 => "Sign out", 4 => "Restart", 0x10 => "Sleep", 0x40 => "Hibernate", 0x100 => "Switch user", 0x200 => "Lock", _ => "Shut down" };
        return Available.FirstOrDefault(a => a.Name == name) is { Name: not null } found ? found : Actions.First(a => a.Name == "Sign out");
    }

    const uint Planned = 0x80000000; // SHTDN_REASON_FLAG_PLANNED

    static bool FastStartup => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0) is 1;
    /// Windows' menu offers Hibernate only when the power options show it.
    static bool HibernateHidden => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FlyoutMenuSettings", "ShowHibernateOption", 0) is not 1;

    static void Shutdown(uint flags)
    {
        EnablePrivilege("SeShutdownPrivilege");
        InitiateShutdown(null, null, 0, flags, Planned);
    }

    static void EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x8, out var token)) return;
        try
        {
            if (!LookupPrivilegeValue(null, name, out long luid)) return;
            var state = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 2 };
            AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TOKEN_PRIVILEGES { public int Count; public long Luid; public int Attributes; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint InitiateShutdown(string machine, string message, uint grace, uint flags, uint reason);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValue(string system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, int length, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("wtsapi32.dll")] static extern bool WTSDisconnectSession(IntPtr server, int session, bool wait);
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [DllImport("powrprof.dll")] static extern bool IsPwrHibernateAllowed();
    [DllImport("powrprof.dll")] static extern bool IsPwrSuspendAllowed();
}
