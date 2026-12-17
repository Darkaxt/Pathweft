using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

// MAINT-67: finds updates that would overwrite a fork of the app, before they are offered.
// Rule A: another publisher's app is installed inside the app's folder (a fork installed over it).
// Rule B: a Windows Installer app's own program (.exe key file) on disk no longer carries a version
//         stamp although the installer recorded one, so another build replaced it.
// Rule C (MAINT-105): the installed version carries a custom build tag (1.15.1-ba.42) the offered version doesn't.
// A finding is added once to My forks; removing it there keeps it removed (packages-forks-detected.json).
internal static class PackageForkDetector
{
    internal sealed record Finding(PackageEntry Entry, string Reason);

    // (file path on disk, version the installer recorded) for each key file of an MSI product.
    internal static Func<string, IEnumerable<(string Path, string RecordedVersion)>> MsiKeyFiles = ReadMsiKeyFiles;
    internal static Func<string, string> FileVersionOf = path =>
    {
        try { return FileVersionInfo.GetVersionInfo(path).FileVersion?.Trim() ?? ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    };

    internal static string DetectedPath(string profileDir = null) => Path.Combine(profileDir ?? Settings.Dir, "packages-forks-detected.json");

    internal static Finding[] Detect(IReadOnlyList<PackageEntry> updates, IReadOnlyList<PackageEntry> installed, IReadOnlyList<InstalledApp> desktopApps)
    {
        var apps = (desktopApps ?? []).Where(a => a.Source == MaintenanceApps.Desktop).ToArray();
        var byKey = (installed ?? []).GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        List<Finding> found = [];
        foreach (var update in updates ?? [])
        {
            string tag = ForkTag(update.Version, update.NewVersion);
            if (tag.Length > 0)
            {
                found.Add(new(update, $"Found automatically: the installed version {update.Version} carries the custom build tag \"{tag}\", which {update.NewVersion} doesn't"));
                continue;
            }
            var app =byKey.TryGetValue(update.Key, out var inst) && inst.DesktopApp is { } attached && attached.Source == MaintenanceApps.Desktop
                ? attached
                : apps.FirstOrDefault(a => a.Name.Equals(update.Name, StringComparison.OrdinalIgnoreCase) && a.Version.Equals(update.Version, StringComparison.OrdinalIgnoreCase));
            if (app == null) continue;
            string reason = Check(app, apps);
            if (reason.Length > 0) found.Add(new(update, reason));
        }
        return [.. found];
    }

    static string Check(InstalledApp app, InstalledApp[] apps)
    {
        List<string> folders = [];
        if (Qualified(app.Location)) folders.Add(app.Location);
        (string Path, string RecordedVersion)[] keyFiles = [];
        if (app.ProductCode.Length > 0)
        {
            try { keyFiles = MsiKeyFiles(app.ProductCode).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException) { keyFiles = []; }
            foreach (var (path, _) in keyFiles)
                if (Qualified(path) && Path.GetDirectoryName(path) is { } dir && ProductFolder(dir)) folders.Add(dir);
        }

        foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var other in apps)
            {
                if (other.Id == app.Id || !Qualified(other.Location) || other.Publisher.Length == 0) continue;
                if (other.Publisher.Equals(app.Publisher, StringComparison.OrdinalIgnoreCase)) continue;
                if (!MaintenanceApps.Inside(other.Location, folder)) continue;
                return $"Found automatically: {other.Name} ({other.Publisher}) is installed inside this app's folder";
            }

        foreach (var (path, recorded) in keyFiles)
        {
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || recorded.Length == 0 || !File.Exists(path)) continue;
            if (FileVersionOf(path).Length == 0)
                return $"Found automatically: {Path.GetFileName(path)} was replaced by a build without this app's version stamp";
        }
        return "";
    }

    // Rule C: a version like 1.15.1-ba.42 is a custom build of 1.15.1. Ordinary pre-release and platform words,
    // bare build numbers and commit hashes are not tags, nor is a tag the offered version carries too.
    static readonly HashSet<string> NotForkTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "alpha", "beta", "rc", "pre", "preview", "dev", "nightly", "canary", "snapshot", "insider", "build", "release",
        "stable", "final", "hotfix", "patch", "update", "fix", "lts", "esr", "x64", "x86", "arm", "arm64", "win", "windows",
        "portable", "setup", "full", "test", "next", "experimental", "unstable", "daily", "weekly", "ga", "sp", "rev", "pr",
    };

    internal static string ForkTag(string installed, string offered)
    {
        installed = (installed ?? "").Trim();
        int cut = installed.IndexOfAny(['-', '+']);
        if (cut <= 0 || !char.IsDigit(installed[0])) return "";
        string suffix = installed[(cut + 1)..];
        string firstPart = suffix.Split('.', '-', '+')[0];
        if (firstPart.Length >= 7 && firstPart.All(Uri.IsHexDigit)) return "";
        string tag = new(suffix.TakeWhile(char.IsAsciiLetter).ToArray());
        if (tag.Length < 2 || NotForkTags.Contains(tag)) return "";
        if ((offered ?? "").Contains(tag, StringComparison.OrdinalIgnoreCase)) return "";
        return tag.ToLowerInvariant();
    }

    static bool Qualified(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path);

    // Shared system folders are not an app's own folder.
    static bool ProductFolder(string dir)
    {
        string[] shared =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
        ];
        if (shared.Any(s => s.Length > 0 && MaintenanceApps.Inside(dir, s))) return false;
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.GetPathRoot(dir) ?? "",
        ];
        string trimmed = Path.TrimEndingDirectorySeparator(dir);
        return !roots.Any(r => r.Length > 0 && Path.TrimEndingDirectorySeparator(r).Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    // Adds new findings to My forks once; returns the findings that are protected now (new or still listed).
    internal static Finding[] Apply(Finding[] findings, string profileDir = null)
    {
        if (findings.Length == 0) return [];
        // Issue 126: an unreadable fork list is never rewritten; nothing is added (installs and updates are held anyway).
        // Audit issue 139: the additions go to the list as stored now, under the fork list's write lock.
        var detected = LoadDetected(profileDir);
        bool changed = false;
        List<Finding> protectedNow = [];
        try
        {
            PackagePolicyStore.UpdateForks(forks =>
            {
                foreach (var f in findings)
                {
                    string key = f.Entry.Key;
                    bool listed = PackageGate.MatchesFork(f.Entry.Manager, f.Entry.Id, f.Entry.InstallLocation, forks);
                    if (!listed && detected.Add(key))
                    {
                        forks.Add(new(f.Entry.Manager.ToString(), f.Entry.Id, "", f.Reason));
                        listed = true;
                        changed = true;
                    }
                    if (listed) protectedNow.Add(f);
                }
                return changed;
            }, profileDir);
        }
        catch (ForkPolicyUnreadableException) { return []; }
        if (changed)
        {
            string path = DetectedPath(profileDir);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(detected.Order(StringComparer.OrdinalIgnoreCase).ToArray()));
        }
        return [.. protectedNow];
    }

    static HashSet<string> LoadDetected(string profileDir)
    {
        string path = DetectedPath(profileDir);
        try
        {
            if (File.Exists(path))
                return new(JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    // Reads the installed product's cached package read-only: key files of its components and the versions it recorded.
    static IEnumerable<(string Path, string RecordedVersion)> ReadMsiKeyFiles(string productCode)
    {
        string package = ProductInfo(productCode, "LocalPackage");
        if (package.Length == 0 || !File.Exists(package)) return [];
        List<(string, string)> files = [];
        if (MsiOpenDatabase(package, IntPtr.Zero, out var db) != 0) return [];
        try
        {
            const string query = "SELECT `Component`.`ComponentId`, `File`.`Version` FROM `Component`, `File` WHERE `Component`.`KeyPath` = `File`.`File`";
            if (MsiDatabaseOpenView(db, query, out var view) != 0) return [];
            try
            {
                if (MsiViewExecute(view, IntPtr.Zero) != 0) return [];
                while (files.Count < 200 && MsiViewFetch(view, out var record) == 0)
                {
                    try
                    {
                        string componentId = RecordString(record, 1), version = RecordString(record, 2);
                        if (componentId.Length == 0) continue;
                        var buffer = new StringBuilder(1024);
                        uint length = (uint)buffer.Capacity;
                        int state = MsiGetComponentPath(productCode, componentId, buffer, ref length);
                        if (state == 3 /* INSTALLSTATE_LOCAL */ && buffer.Length > 0) files.Add((buffer.ToString(), version));
                    }
                    finally { MsiCloseHandle(record); }
                }
            }
            finally { MsiCloseHandle(view); }
        }
        finally { MsiCloseHandle(db); }
        return files;
    }

    static string ProductInfo(string productCode, string property)
    {
        uint length = 1024;
        var buffer = new StringBuilder((int)length);
        return MsiGetProductInfo(productCode, property, buffer, ref length) == 0 ? buffer.ToString() : "";
    }

    static string RecordString(IntPtr record, uint field)
    {
        uint length = 512;
        var buffer = new StringBuilder((int)length);
        return MsiRecordGetString(record, field, buffer, ref length) == 0 ? buffer.ToString() : "";
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetProductInfoW")]
    static extern uint MsiGetProductInfo(string product, string property, StringBuilder value, ref uint length);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiOpenDatabaseW")]
    static extern uint MsiOpenDatabase(string path, IntPtr persist, out IntPtr database);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiDatabaseOpenViewW")]
    static extern uint MsiDatabaseOpenView(IntPtr database, string query, out IntPtr view);
    [DllImport("msi.dll")]
    static extern uint MsiViewExecute(IntPtr view, IntPtr record);
    [DllImport("msi.dll")]
    static extern uint MsiViewFetch(IntPtr view, out IntPtr record);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiRecordGetStringW")]
    static extern uint MsiRecordGetString(IntPtr record, uint field, StringBuilder value, ref uint length);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetComponentPathW")]
    static extern int MsiGetComponentPath(string product, string component, StringBuilder path, ref uint length);
    [DllImport("msi.dll")]
    static extern uint MsiCloseHandle(IntPtr handle);
}
