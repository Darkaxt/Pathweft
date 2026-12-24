using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FileExplorer;

// NET-99: local program files that Windows starts by itself (enabled Run/RunOnce, Startup folders,
// startup/logon scheduled tasks and third-party automatic services). Read-only.
internal static class StartupPrograms
{
    static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".js",
    };

    static readonly Regex UnquotedTarget = new(
        @"^.*?\.(exe|com|bat|cmd|lnk|vbs|js|ps1|msc|cpl|scr)(?=\s|,|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// Full paths of existing local program files that Windows starts by itself.
    internal static string[] Files(CancellationToken cancel)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ReadRegistry(found, cancel);
        ReadStartupFolders(found, cancel);
        ReadScheduledTasks(found, cancel);
        ReadAutomaticServices(found, cancel);
        return found.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// Parses a command line into a local program path, or null when it is not a local program file.
    /// Twin of MaintenanceStartup.MissingTarget and MaintenanceStartup.Missing; keep the rules aligned.
    internal static string Program(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string text = Environment.ExpandEnvironmentVariables(command.Trim());
        string file;
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            if (end < 0) return null;
            file = text[1..end];
        }
        else
        {
            var match = UnquotedTarget.Match(text);
            file = match.Success ? match.Value : text.Split(' ')[0];
        }
        return LocalProgram(file);
    }

    static string LocalProgram(string file)
    {
        file = Environment.ExpandEnvironmentVariables(file?.Trim().Trim('"') ?? "");
        if (file.Length < 4 || file.Contains('%') || file.StartsWith(@"\\") || !Path.IsPathFullyQualified(file)) return null;
        if (Environment.Is64BitProcess)
            file = Regex.Replace(file, @"\\Sysnative\\", @"\System32\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!ProgramExtensions.Contains(Path.GetExtension(file))) return null;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(file));
            if (drive.DriveType is DriveType.Network or DriveType.NoRootDirectory || !drive.IsReady) return null;
            return Path.GetFullPath(file);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    static void AddIfExists(HashSet<string> found, string candidate)
    {
        if (string.IsNullOrEmpty(candidate)) return;
        try
        {
            if (File.Exists(candidate)) found.Add(candidate);
        }
        catch (Exception ex) when (MaintenanceStartup.ReadError(ex)) { }
    }

    static void ReadRegistry(HashSet<string> found, CancellationToken cancel)
    {
        foreach (var source in Maintenance.StartupRoots)
        foreach (string path in MaintenanceStartup.RegistryPaths)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                using var root = RegistryKey.OpenBaseKey(source.Hive, source.View);
                using var key = root.OpenSubKey(path);
                if (key == null) continue;
                foreach (string name in key.GetValueNames())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (path == Maintenance.RunPath)
                    {
                        string group = source.View == RegistryView.Registry32 ? "Run32" : "Run";
                        if (MaintenanceStartup.Approval(root, group, name) != "Enabled") continue;
                    }
                    string raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
                    AddIfExists(found, Program(raw));
                }
            }
            catch (Exception ex) when (MaintenanceStartup.ReadError(ex)) { }
        }
    }

    static void ReadStartupFolders(HashSet<string> found, CancellationToken cancel)
    {
        foreach (var folder in MaintenanceStartup.Folders())
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(folder.Path)) continue;
                using var root = RegistryKey.OpenBaseKey(
                    folder.Scope == "Current user" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
                    RegistryView.Registry64);
                foreach (string file in Directory.EnumerateFiles(folder.Path).Where(MaintenanceStartup.StartsWithWindows))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (MaintenanceStartup.Approval(root, "StartupFolder", Path.GetFileName(file)) != "Enabled") continue;
                    string target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) : file;
                    AddIfExists(found, LocalProgram(target));
                }
            }
            catch (Exception ex) when (MaintenanceStartup.ReadError(ex)) { }
        }
    }

    static string ShortcutTarget(string lnk)
    {
        var link = (MainWindow.IShellLinkW)new MainWindow.ShellLink();
        IntPtr buffer = Marshal.AllocHGlobal(2 * 1024);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
            link.GetPath(buffer, 1024, IntPtr.Zero, 4); // SLGP_RAWPATH: stored path, unexpanded
            return Marshal.PtrToStringUni(buffer);
        }
        catch (Exception ex) when (MaintenanceStartup.ReadError(ex)) { return null; }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            Marshal.ReleaseComObject(link);
        }
    }

    static void ReadScheduledTasks(HashSet<string> found, CancellationToken cancel)
    {
        try
        {
            using var tasks = new MaintenanceStartup.TaskSession();
            tasks.Each((task, com) =>
            {
                if (!MaintenanceStartup.Relevant(task, com, out string _)) return;
                if (!(bool)task.Enabled) return;
                dynamic definition = com.Own(task.Definition);
                dynamic actions = com.Own(definition.Actions);
                for (int i = 1; i <= (int)actions.Count; i++)
                {
                    dynamic action = com.Own(actions[i]);
                    if ((int)action.Type == 0) AddIfExists(found, Program((string)action.Path));
                }
            }, cancel, (_, _) => { });
        }
        catch (Exception ex) when (MaintenanceStartup.ReadError(ex)) { }
    }

    static void ReadAutomaticServices(HashSet<string> found, CancellationToken cancel)
    {
        MaintenanceRow[] services;
        try { services = MaintenanceServices.List(new Dictionary<string, MaintenanceUndo>(), cancel); }
        catch (Exception ex) when (MaintenanceStartup.ReadError(ex)) { return; }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
        foreach (var row in services)
        {
            cancel.ThrowIfCancellationRequested();
            if (!row.StartupMode.StartsWith("Automatic")) continue;
            string binary;
            try { binary = MaintenanceStartup.ServiceExecutable(MaintenanceServices.Read(row.Type).Binary); }
            catch (Win32Exception) { continue; }
            if (binary.Length == 0 || binary.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue;
            string local = LocalProgram(binary);
            if (local == null || !File.Exists(local)) continue;
            try
            {
                if (FileVersionInfo.GetVersionInfo(local).CompanyName?.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) == true)
                    continue;
            }
            catch (IOException) { }
            found.Add(local);
        }
    }
}
