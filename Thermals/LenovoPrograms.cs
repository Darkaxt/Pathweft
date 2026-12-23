// Adapted from Lenovo Legion Toolkit SoftwareDisabler (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

/// One thing of a Lenovo program that can start by itself. State is what it is set to now and what Turn on puts back:
/// a service's "start/delayed/running", a task's "on" or "off", a start entry's bytes ("" without any), an app's start state.
internal sealed record LenovoPart(string Kind, string Name, string State);

/// What Turn off or Turn on did: one line for each part that did not change.
internal sealed record LenovoResult(int Changed, string[] Failed);

/// The PC as this feature sees it, so the checks can use an invented one.
internal interface ILenovoPc
{
    /// Null when there is no such service, or one of that name from another maker.
    string Service(string name);
    /// None while the folder of the program that brought them is not there.
    IEnumerable<string> Drivers(string prefix, string folder);
    IEnumerable<(string Path, bool On)> Tasks(string folder);
    /// The Run entries by these names or whose program is in one of these folders, as "HKLM|Run|name", with their switch.
    IEnumerable<(string Entry, string Switch)> StartEntries(string[] names, string[] folders);
    /// The start state of a packaged app, as "package\task" and its number; none when it is not installed.
    (string Key, int State)? AppStart(string package, string task);
    int Running(LenovoProgram program);
    /// Each throws with the reason when it did not work.
    void SetService(string name, string state);
    void StopService(string name);
    void SetTask(string path, bool on);
    void SetStartEntry(string entry, string value);
    void SetAppStart(string key, int state);
    void Close(LenovoProgram program);
}

internal sealed record LenovoProgram(string Id, string Name, string[] Services, string[] Processes, string[] Tasks = null, string[] StartNames = null, string[] StartFolders = null,
    string DriverPrefix = null, string DriverFolder = null, (string Package, string Task)? App = null);

/// MOVE-01 (docs/TOOLKIT.md): turns Lenovo's own programs off and puts back exactly what was noted. What needs an administrator runs in the
/// administrator session, which takes a program's id from this list and never a name from the request; the signed-in user's own
/// entries are changed here. Nothing is uninstalled.
internal static class LenovoPrograms
{
    static string Folder(Environment.SpecialFolder root, params string[] parts) => Path.Combine([Environment.GetFolderPath(root), .. parts]);

    internal static readonly LenovoProgram[] All =
    [
        new("vantage", "Lenovo Vantage", ["ImControllerService", "LenovoVantageService"],
            ["BGHelper", "Lenovo.Modern.ImController", "Lenovo.Vantage", "LenovoVantage", "QSHelper", "ScheduleEventAction"],
            [@"\Lenovo\BatteryGauge", @"\Lenovo\ImController", @"\Lenovo\ImController\Plugins", @"\Lenovo\ImController\TimeBasedEvents", @"\Lenovo\UDC", @"\Lenovo\Vantage", @"\Lenovo\Vantage\Schedule"],
            ["LenovoVantageToolbar", "LenovoVantage"], [Folder(Environment.SpecialFolder.CommonApplicationData, "Lenovo", "Vantage")]),
        new("legion_zone", "Legion Zone", ["LZService", "StreamingService"],
            ["BorderlessSpace", "ContextMenuInstaller", "DoudouAI", "LegionZone", "LZAgent", "LZInstall", "LZMain", "lzolhelp64", "LZService", "LZStrategy", "LZTray", "LZUpdate", "NvOcScanner", "StreamingDiagnosis", "StreamingHost", "StreamingService"],
            StartFolders: [Folder(Environment.SpecialFolder.ProgramFilesX86, "Lenovo", "LegionZone"), Folder(Environment.SpecialFolder.ProgramFiles, "Lenovo", "LegionZone")],
            DriverPrefix: "AMDRyzenMasterDriver", DriverFolder: Folder(Environment.SpecialFolder.ProgramFilesX86, "Lenovo", "LegionZone")),
        new("legion_space", "Legion Space", ["DAService"], ["Bino3D", "LegionGameWidget", "LegionSpace", "LegionSpaceComponent", "LegionSpaceToast", "LSDaemon"]),
        new("hotkeys", "Lenovo Hotkeys", ["LenovoFnAndFunctionKeys"], ["LenovoUtilityUI", "LenovoUtilityService", "LenovoSmartKey", "utility"], App: ("LenovoUtility", "LenovoUtilityID")),
    ];
    internal static LenovoProgram Of(string id) => All.FirstOrDefault(p => p.Id == id) ?? throw new ArgumentException("Unknown Lenovo program");

    /// Parts of the signed-in user, which need no administrator (and would be another account's in a session of one).
    static bool OfUser(LenovoPart p) => p.Kind == "app" || p.Kind == "start" && p.Name.StartsWith("HKCU|", StringComparison.Ordinal);

    /// Everything of the program that is there, each with its present state.
    internal static LenovoPart[] Read(LenovoProgram p, ILenovoPc pc)
    {
        var parts = new List<LenovoPart>();
        IEnumerable<string> services = p.Services;
        if (p.DriverPrefix != null) services = services.Concat(pc.Drivers(p.DriverPrefix, p.DriverFolder));
        foreach (string s in services) if (pc.Service(s) is string state) parts.Add(new("service", s, state));
        foreach (string folder in p.Tasks ?? []) foreach (var (path, on) in pc.Tasks(folder)) parts.Add(new("task", path, on ? "on" : "off"));
        if (p.StartNames != null || p.StartFolders != null) foreach (var (entry, value) in pc.StartEntries(p.StartNames ?? [], p.StartFolders ?? [])) parts.Add(new("start", entry, value));
        if (p.App is var (package, task) && pc.AppStart(package, task) is var (key, start)) parts.Add(new("app", key, start.ToString()));
        return [.. parts];
    }

    internal static bool IsOff(LenovoPart p) => p.Kind switch
    {
        "service" => p.State.StartsWith("4/", StringComparison.Ordinal) && p.State.EndsWith("/stopped", StringComparison.Ordinal),
        "task" => p.State == "off",
        "start" => p.State.Length >= 2 && Convert.ToInt32(p.State[..2], 16) % 2 == 1, // StartupApproved: an odd first byte is off
        _ => p.State is "0" or "1", // StartupTaskState: disabled, disabled by the user
    };

    /// The names shown before anything is turned off.
    internal static string Describe(LenovoPart p) => p.Kind switch
    {
        "service" => "Service " + p.Name, "task" => "Task " + p.Name.TrimStart('\\'), "start" => "Start entry " + p.Name.Split('|')[^1], _ => "Start with Windows",
    };

    // --- the two directions, on the parts of one side (administrator or user) ---

    internal static LenovoResult TurnOff(LenovoProgram p, ILenovoPc pc, bool user)
    {
        int changed = 0; var failed = new List<string>();
        // Tasks first, so none of them starts a service again.
        foreach (var part in Read(p, pc).Where(x => OfUser(x) == user && !IsOff(x)).OrderBy(x => x.Kind == "task" ? 0 : 1))
            Try(part, () =>
            {
                switch (part.Kind)
                {
                    case "service": pc.SetService(part.Name, "4/0/stopped"); if (!part.State.EndsWith("/stopped", StringComparison.Ordinal)) pc.StopService(part.Name); break;
                    case "task": pc.SetTask(part.Name, false); break;
                    case "start": pc.SetStartEntry(part.Name, "03000000" + Convert.ToHexString(BitConverter.GetBytes(DateTime.Now.ToFileTime()))); break;
                    case "app": pc.SetAppStart(part.Name, 1); break;
                }
            }, ref changed, failed);
        if (!user)
            try { pc.Close(p); } catch (Exception ex) when (Expected(ex)) { failed.Add("Open programs: " + ex.Message); }
        return new(changed, [.. failed]);
    }

    /// Puts back what was noted. A part that is no longer there, or that a request invents, is named and left alone.
    internal static LenovoResult TurnOn(LenovoProgram p, LenovoPart[] noted, ILenovoPc pc, bool user)
    {
        int changed = 0; var failed = new List<string>();
        var here = Read(p, pc);
        foreach (var part in noted.Where(x => OfUser(x) == user).OrderBy(x => x.Kind == "service" ? 0 : 1))
        {
            var now = here.FirstOrDefault(x => x.Kind == part.Kind && x.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase));
            if (now == null) { failed.Add(Describe(part) + ": no longer there"); continue; }
            if (now.State == part.State) continue;
            Try(part, () =>
            {
                switch (part.Kind)
                {
                    case "service": pc.SetService(now.Name, part.State); break;
                    case "task": pc.SetTask(now.Name, part.State == "on"); break;
                    case "start": pc.SetStartEntry(now.Name, part.State); break;
                    case "app": pc.SetAppStart(now.Name, int.Parse(part.State)); break;
                }
            }, ref changed, failed);
        }
        return new(changed, [.. failed]);
    }

    static void Try(LenovoPart part, Action change, ref int changed, List<string> failed)
    {
        try { change(); changed++; }
        catch (Exception ex) when (Expected(ex)) { failed.Add(Describe(part) + ": " + ex.Message); }
    }
    static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or COMException or System.Security.SecurityException or FormatException or ArgumentException;

    // --- the administrator session's side: "read:<id>", "off:<id>", or "on:<id>" with the noted parts as the journal ---

    internal static string Elevated(string request, string noted, ILenovoPc pc = null)
    {
        pc ??= new WindowsLenovoPc();
        var at = request?.Split(':') ?? [];
        if (at.Length != 2) throw new ArgumentException("Unknown Lenovo program");
        var p = Of(at[1]);
        return at[0] switch
        {
            "read" => JsonSerializer.Serialize(Read(p, pc)),
            "off" => JsonSerializer.Serialize(TurnOff(p, pc, user: false)),
            "on" => JsonSerializer.Serialize(TurnOn(p, JsonSerializer.Deserialize<LenovoPart[]>(noted ?? "[]") ?? [], pc, user: false)),
            _ => throw new ArgumentException("Unknown action"),
        };
    }

    // --- the note, in the profile ---

    internal static string FilePath => Path.Combine(Settings.Dir, "lenovo-programs.json");
    internal static Dictionary<string, LenovoPart[]> Notes()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, LenovoPart[]>>(File.ReadAllText(FilePath)) ?? []; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (JsonException) { throw new IOException(Path.GetFileName(FilePath) + " could not be read; the noted state is unknown."); }
    }
    static void Note(string id, LenovoPart[] parts)
    {
        var all = Notes();
        if (parts == null) all.Remove(id); else all[id] = parts;
        Directory.CreateDirectory(Settings.Dir);
        File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FilePath + ".new", FilePath, overwrite: true);
    }

    // --- the window's side ---

    internal sealed record Status(LenovoProgram Program, bool On, bool Noted, LenovoPart[] Parts);

#if DEBUG
    internal static ILenovoPc PcForVerification;
#endif
    /// No PC at all under a test profile without an invented one: checks never read or change the real programs.
    static ILenovoPc Pc
    {
        get
        {
#if DEBUG
            if (PcForVerification != null || Settings.Profile != null) return PcForVerification;
#endif
            return new WindowsLenovoPc();
        }
    }

    /// The installed ones. A program is on while a part would start it or it is running.
    internal static Status[] Installed()
    {
        if (Pc is not { } pc) return [];
        var notes = Notes();
        return [.. from p in All let parts = Read(p, pc) where parts.Length > 0 || notes.ContainsKey(p.Id) select new Status(p, parts.Any(x => !IsOff(x)) || pc.Running(p) > 0, notes.ContainsKey(p.Id), parts)];
    }

    internal static async Task<LenovoResult> TurnOffAsync(LenovoProgram p)
    {
        var pc = Pc;
        // Read by the administrator, who also sees the tasks an ordinary account may not, and noted before anything changes.
        var parts = JsonSerializer.Deserialize<LenovoPart[]>(await AskAsync("read:" + p.Id, null)).Where(x => !OfUser(x)).Concat(Read(p, pc).Where(OfUser)).ToArray();
        // What an earlier, interrupted Turn off noted stays: that was the state to go back to.
        var earlier = Notes().GetValueOrDefault(p.Id) ?? [];
        Note(p.Id, [.. earlier, .. parts.Where(x => !earlier.Any(e => e.Kind == x.Kind && e.Name.Equals(x.Name, StringComparison.OrdinalIgnoreCase)))]);
        // The administrator's part first: refused or cancelled there, nothing has changed.
        var rest = JsonSerializer.Deserialize<LenovoResult>(await AskAsync("off:" + p.Id, null));
        var user = TurnOff(p, pc, user: true);
        return new(user.Changed + rest.Changed, [.. rest.Failed, .. user.Failed]);
    }

    internal static async Task<LenovoResult> TurnOnAsync(LenovoProgram p)
    {
        var noted = Notes().GetValueOrDefault(p.Id) ?? throw new InvalidOperationException("Pathweft has not noted an earlier state of " + p.Name + ".");
        var rest = JsonSerializer.Deserialize<LenovoResult>(await AskAsync("on:" + p.Id, JsonSerializer.Serialize(noted.Where(x => !OfUser(x)).ToArray())));
        var user = TurnOn(p, noted, Pc, user: true);
        var all = new LenovoResult(rest.Changed + user.Changed, [.. rest.Failed, .. user.Failed]);
        // Kept while something could not be put back, so Turn on can be pressed again; a part Lenovo has removed is no reason to keep it.
        if (all.Failed.All(f => f.EndsWith(": no longer there", StringComparison.Ordinal))) Note(p.Id, null);
        return all;
    }

    static async Task<string> AskAsync(string request, string noted)
    {
#if DEBUG
        if (PcForVerification is { } fake) return Elevated(request, noted, fake);
        if (Settings.Profile != null) throw new InvalidOperationException("Checks never reach the administrator session.");
#endif
        await using var worker = new MaintenanceClient();
        var reply = await worker.Start(new("lenovo-programs", request, noted, null), true);
        return reply.Ok ? reply.Message : throw new InvalidOperationException(reply.Message);
    }
}

/// This PC. Services and tasks go through Maintenance's own readers.
internal sealed class WindowsLenovoPc : ILenovoPc
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    const string Apps = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    /// Some of the names (StreamingService, DAService, utility) are not Lenovo's alone, so the file must be.
    static bool IsLenovo(string file)
    {
        if (string.IsNullOrEmpty(file)) return false;
        if (file.Contains("Lenovo", StringComparison.OrdinalIgnoreCase) || file.Contains("Legion", StringComparison.OrdinalIgnoreCase)) return true;
        try { return FileVersionInfo.GetVersionInfo(file).CompanyName?.Contains("Lenovo", StringComparison.OrdinalIgnoreCase) == true; }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    static string FileOf(string command)
    {
        string c = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
        if (c.StartsWith(@"\??\", StringComparison.Ordinal)) c = c[4..];
        if (c.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) c = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), c[12..]);
        if (c.StartsWith('"')) return c.IndexOf('"', 1) is > 1 and var end ? c[1..end] : c[1..];
        return c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? c[..(at + 4)] : c;
    }

    public string Service(string name)
    {
        try
        {
            var s = MaintenanceServices.Read(name);
            return IsLenovo(FileOf(s.Binary)) || name.StartsWith("AMDRyzenMasterDriver", StringComparison.OrdinalIgnoreCase) ? $"{s.Start}/{(s.Delayed ? 1 : 0)}/{(s.State == 1 ? "stopped" : "running")}" : null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1060) { return null; }
    }

    public IEnumerable<string> Drivers(string prefix, string folder)
    {
        if (!Directory.Exists(folder)) return [];
        using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        return all?.GetSubKeyNames().Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
    }

    public IEnumerable<(string Path, bool On)> Tasks(string folder)
    {
        var found = new List<(string, bool)>();
        using var com = new MaintenanceStartup.TaskSession();
        try
        {
            dynamic tasks = com.Own(com.Folder(folder).GetTasks(1));
            for (int i = 1; i <= (int)tasks.Count; i++) { dynamic task = com.Own(tasks[i]); found.Add(((string)task.Path, (bool)task.Enabled)); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException) { } // no such folder, or not for this account
        return found;
    }

    static IEnumerable<(string Hive, RegistryHive Root, RegistryView View, string Group)> Roots() =>
        [("HKCU", RegistryHive.CurrentUser, RegistryView.Registry64, "Run"), ("HKLM", RegistryHive.LocalMachine, RegistryView.Registry64, "Run"), ("HKLM", RegistryHive.LocalMachine, RegistryView.Registry32, "Run32")];

    public IEnumerable<(string Entry, string Switch)> StartEntries(string[] names, string[] folders)
    {
        var found = new List<(string, string)>();
        foreach (var (hive, root, view, group) in Roots())
        {
            using var key = RegistryKey.OpenBaseKey(root, view);
            using var run = key.OpenSubKey(Run);
            foreach (string name in run?.GetValueNames() ?? [])
            {
                string file = FileOf(run.GetValue(name) as string);
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase) && !folders.Any(f => file.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                using var approved = RegistryKey.OpenBaseKey(root, RegistryView.Registry64).OpenSubKey(Approved + group);
                found.Add(($"{hive}|{group}|{name}", approved?.GetValue(name) is byte[] b ? Convert.ToHexString(b) : ""));
            }
        }
        return found;
    }

    public (string Key, int State)? AppStart(string package, string task)
    {
        using var apps = Registry.CurrentUser.OpenSubKey(Apps);
        if (apps?.GetSubKeyNames().FirstOrDefault(n => n.Contains(package, StringComparison.OrdinalIgnoreCase)) is not { } name) return null;
        using var key = apps.OpenSubKey(name + "\\" + task);
        return key?.GetValue("State") is int state ? (name + "\\" + task, state) : null;
    }

    IEnumerable<Process> Matching(LenovoProgram p)
    {
        foreach (var process in Process.GetProcesses())
        {
            bool mine = false;
            try
            {
                if (p.Processes.Any(n => n == "utility" ? process.ProcessName.Equals(n, StringComparison.OrdinalIgnoreCase) : process.ProcessName.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                {
                    string file = RunningApps.ImagePath(process.Id);
                    mine = process.ProcessName.Equals("utility", StringComparison.OrdinalIgnoreCase)
                        ? file != null && FileVersionInfo.GetVersionInfo(file).FileDescription == "Lenovo Hotkeys" : IsLenovo(file);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException) { }
            if (mine) yield return process; else process.Dispose();
        }
    }

    public int Running(LenovoProgram program)
    {
        int count = 0;
        foreach (var p in Matching(program)) { count++; p.Dispose(); }
        return count;
    }

    public void SetService(string name, string state)
    {
        var parts = state.Split('/');
        if (parts.Length != 3 || !uint.TryParse(parts[0], out uint start) || start > 4) throw new FormatException("the noted state is damaged");
        MaintenanceServices.Configure(name, start, parts[1] == "1", stop: false);
        if (parts[2] == "running") MaintenanceServices.StartNow(name);
    }

    public void StopService(string name)
    {
        MaintenanceServices.Configure(name, 4, false, stop: true);
        for (long until = Environment.TickCount64 + 15_000; MaintenanceServices.Read(name).State != 1; Thread.Sleep(200))
            if (Environment.TickCount64 > until) throw new IOException("still stopping; it stays off after a restart");
    }

    public void SetTask(string path, bool on)
    {
        using var com = new MaintenanceStartup.TaskSession();
        dynamic task = com.Own(com.Root.GetTask(path));
        task.Enabled = on;
        if ((bool)task.Enabled != on) throw new IOException("Windows kept its state");
    }

    public void SetStartEntry(string entry, string value)
    {
        var at = entry.Split('|', 3);
        using var root = RegistryKey.OpenBaseKey(at[0] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = root.CreateSubKey(Approved + (at[1] == "Run32" ? "Run32" : "Run"));
        if (value.Length == 0) key.DeleteValue(at[2], throwOnMissingValue: false);
        else key.SetValue(at[2], Convert.FromHexString(value), RegistryValueKind.Binary);
    }

    public void SetAppStart(string key, int state)
    {
        using var app = Registry.CurrentUser.OpenSubKey(Apps + "\\" + key, writable: true) ?? throw new IOException("no longer there");
        app.SetValue("State", state, RegistryValueKind.DWord);
    }

    /// Only its own programs: a game started from Legion Space is a child of it and stays open.
    public void Close(LenovoProgram program)
    {
        var left = new List<string>();
        foreach (var p in Matching(program))
            using (p)
                try { p.Kill(); if (!p.WaitForExit(5000)) left.Add(p.ProcessName); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { try { if (!p.HasExited) left.Add(p.ProcessName); } catch (Exception gone) when (gone is InvalidOperationException or Win32Exception) { } }
        if (left.Count > 0) throw new IOException("still running: " + string.Join(", ", left.Distinct()));
    }
}
