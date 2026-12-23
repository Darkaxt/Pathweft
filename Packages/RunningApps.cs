using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace FileExplorer;

// MAINT-75: a package's running app, found by the folder its processes run from.
internal sealed record RunningApp(int Pid, string Name, string Path, string AppUserModelId, bool HasWindow);

// MAINT-75: find, close and reopen a package's running app around an update. Tests replace Current.
internal interface IRunningApps
{
    IReadOnlyList<RunningApp> Find(PackageEntry entry, string installedVersion);
    Task<bool> CloseAsync(IReadOnlyList<RunningApp> apps, CancellationToken cancel);
    void Reopen(IReadOnlyList<RunningApp> apps);
}

internal sealed class RunningApps : IRunningApps
{
    internal static IRunningApps Current = new RunningApps();
    static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(15);

    public IReadOnlyList<RunningApp> Find(PackageEntry entry, string installedVersion)
    {
        if (entry == null) return [];
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // folder -> AUMID ("" for desktop programs)
        foreach (string location in new[] { entry.InstallLocation, entry.DesktopApp?.Location })
            if (Specific(location)) folders.TryAdd(Path.TrimEndingDirectorySeparator(location), "");
        foreach (var (folder, aumid) in StoreFolders(entry, installedVersion)) folders.TryAdd(folder, aumid);
        if (folders.Count == 0) return [];

        var found = new List<RunningApp>();
        int self = Environment.ProcessId;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == self || process.Id <= 4) continue;
                string path = ImagePath(process.Id);
                if (path == null) continue;
                var match = folders.FirstOrDefault(f => MaintenanceApps.Inside(path, f.Key));
                if (match.Key == null) continue;
                bool window = false;
                try { window = process.MainWindowHandle != IntPtr.Zero; } catch (InvalidOperationException) { }
                found.Add(new(process.Id, process.ProcessName, path, match.Value, window));
            }
        }
        return found;
    }

    // A folder narrow enough to belong to one app: not a drive root or a shared parent such as Program Files.
    static bool Specific(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return false;
        string full = Path.TrimEndingDirectorySeparator(folder);
        if (Path.GetPathRoot(full)?.TrimEnd('\\').Equals(full, StringComparison.OrdinalIgnoreCase) != false) return false;
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.Windows, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.CommonApplicationData })
        {
            string parent = Environment.GetFolderPath(special);
            if (parent.Length > 0 && Path.TrimEndingDirectorySeparator(parent).Equals(full, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return Directory.Exists(full);
    }

    // Store (MSIX) packages: same version as the installed one and the same display name or publisher prefix
    // (a WinGet ID can install a differently named Store package from the same publisher).
    static IEnumerable<(string Folder, string Aumid)> StoreFolders(PackageEntry entry, string installedVersion)
    {
        string version = (installedVersion ?? "").Trim();
        string prefix = entry.Id.Contains('.') ? entry.Id[..(entry.Id.IndexOf('.') + 1)] : "";
        var found = new List<(string, string)>();
        try
        {
            foreach (var package in new Windows.Management.Deployment.PackageManager().FindPackagesForUserWithPackageTypes("", Windows.Management.Deployment.PackageTypes.Main))
            {
                try
                {
                    var v = package.Id.Version;
                    string packageVersion = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
                    bool sameVersion = version.Length > 0 && !PackageVersionComparer.IsUnknown(version) && packageVersion.StartsWith(version, StringComparison.OrdinalIgnoreCase);
                    bool sameName = package.DisplayName.Equals(entry.Name, StringComparison.OrdinalIgnoreCase);
                    bool samePublisher = prefix.Length > 1 && package.Id.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                    if (!(sameName || sameVersion && samePublisher)) continue;
                    string folder = package.InstalledLocation.Path;
                    string aumid = package.GetAppListEntriesAsync().AsTask().GetAwaiter().GetResult().FirstOrDefault()?.AppUserModelId ?? "";
                    found.Add((folder, aumid));
                }
                catch (Exception error) when (error is COMException or UnauthorizedAccessException or FileNotFoundException or ArgumentException) { }
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { }
        return found;
    }

    // Asks each app window to close (as clicking its close button would) and waits; never ends a process.
    public async Task<bool> CloseAsync(IReadOnlyList<RunningApp> apps, CancellationToken cancel)
    {
        foreach (var app in apps.Where(a => a.HasWindow))
        {
            try { using var process = Process.GetProcessById(app.Pid); process.CloseMainWindow(); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        var deadline = DateTime.UtcNow + CloseWait;
        while (DateTime.UtcNow < deadline)
        {
            if (apps.All(a => !Alive(a.Pid))) return true;
            await Task.Delay(250, cancel).ConfigureAwait(false);
        }
        return apps.All(a => !Alive(a.Pid));
    }

    // Reopens what was closed: Store apps by their app ID (the update moved their folder), programs by their file.
    public void Reopen(IReadOnlyList<RunningApp> apps)
    {
        foreach (var app in apps.Where(a => a.HasWindow).DistinctBy(a => a.AppUserModelId.Length > 0 ? a.AppUserModelId : a.Path))
        {
            try
            {
                if (app.AppUserModelId.Length > 0)
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + app.AppUserModelId) { UseShellExecute = true })?.Dispose();
                else if (File.Exists(app.Path))
                    Process.Start(new ProcessStartInfo(app.Path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app.Path) })?.Dispose();
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { }
        }
    }

    static bool Alive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static string ImagePath(int pid)
    {
        IntPtr handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle == IntPtr.Zero) return null;
        try
        {
            var name = new System.Text.StringBuilder(1024);
            int size = name.Capacity;
            return QueryFullProcessImageName(handle, 0, name, ref size) ? name.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder name, ref int size);
}
