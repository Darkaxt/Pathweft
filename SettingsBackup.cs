// MOVE-03 (docs/TOOLKIT.md): the chosen groups of Pathweft's settings in one file, and back. Passwords, tokens and keys are in Windows
// Credential Manager and never in these files; the services' own settings (cooler, laptop, network, downloads) stay with the services.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FileExplorer;

internal static class SettingsBackup
{
    /// Chosen: ticked when a backup starts. Macros are not, because a recording holds every key that was pressed, also a typed password.
    internal sealed record Group(string Id, string Name, string[] Files, bool Chosen = true);
    internal sealed record Backup(string Pathweft, int Version, string App, DateTime Created, Dictionary<string, string> Files);
    internal sealed record Request(Dictionary<string, string> Files, int Pid, long Started);
    internal sealed record Result(bool Success, string Message);

    internal const string Kind = "settings-backup";
    const int Version = 1;
    const long MaxBytes = 64 << 20;

    internal static readonly Group[] Groups =
    [
        new("general", "Appearance, layout, browsing, previews and transfers", ["settings.txt", "folder-routes.json"]),
        new("sidebar", "Quick access, saved searches, workspaces, collections and folder profiles", ["quickaccess.txt", "saved-searches.json", "workspaces.json", "collections.json", "aliases.json", "folder-profiles.json"]),
        new("start", "Start menu", ["startmenu.txt"]),
        new("thermals", "Thermals, laptop, on-screen display and quick controls", ["thermals.txt", "osd.json", "specialkeys.json", "lenovo-updates.json"]),
        new("lights", "Ambient lights, warm screen and keep awake, without the keys of network lights", ["lights/lights.json"]), // AMB-64: their engine's own file
        new("automation", "Actions and automations", ["actions.json", "automations.json"]),
        new("notices", "Notices", ["notices.json"]),
        new("connections", "Remote connections, without their passwords", ["connections.json"]),
        new("macros", "Macros, with every recorded key", ["macros.json"], Chosen: false),
    ];

    /// Of this PC or this moment, so neither saved nor changed: what is registered with Windows, remembered state and what was already told.
    static readonly HashSet<string> OwnSettings = new(StringComparer.OrdinalIgnoreCase)
        { "wine", "startmenu", "adminatstart", "lastseen", "recent", "destinations", "window", "maximized", "split", "previewwidth", "pipwidth", "pipheight", "terminal.height", "downloads.detailsheight", "switchkeys" };
    static readonly HashSet<string> OwnThermals = new(StringComparer.OrdinalIgnoreCase)
        { "stabilityack", "stabilitynotified", "drivesnotified", Thermals.ThermalsSettings.WarrantyStartKey, Thermals.ThermalsSettings.WarrantyEndKey };
    static HashSet<string> OwnOf(string file) => file switch { "settings.txt" => OwnSettings, "thermals.txt" => OwnThermals, _ => null };

    static string KeyOf(string line) => line.StartsWith('#') || line.IndexOf('=') is not (int at and > 0) ? null : line[..at].Trim();

    // --- saving ---

    /// The groups of which there is a file.
    internal static Group[] Present(string folder) => [.. Groups.Where(g => g.Files.Any(f => File.Exists(Path.Combine(folder, f))))];

    internal static void Save(string folder, IEnumerable<string> groups, string target)
    {
        var files = new Dictionary<string, string>();
        foreach (string name in Groups.Where(g => groups.Contains(g.Id)).SelectMany(g => g.Files))
        {
            string path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;
            files[name] = OwnOf(name) is { } own ? string.Join("\n", File.ReadAllLines(path).Where(l => KeyOf(l) is not { } k || !own.Contains(k))) : File.ReadAllText(path);
        }
        if (files.Count == 0) throw new IOException("There is nothing to back up in these groups yet.");
        string partial = target + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(new Backup(Kind, Version, AppVersion(), DateTime.UtcNow, files), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(partial, target, overwrite: true);
    }

    static string AppVersion() => typeof(SettingsBackup).Assembly.GetName().Version?.ToString(3) ?? "";

    // --- reading ---

    /// Only files this version knows, each whole and readable; anything else in the backup is an error, not a surprise.
    internal static Backup Read(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new IOException("The file is too large for a settings backup.");
        Backup b;
        try { b = JsonSerializer.Deserialize<Backup>(File.ReadAllText(path)); }
        catch (JsonException) { throw new IOException("This is not a Pathweft settings backup, or it is damaged."); }
        if (b?.Pathweft != Kind || b.Files is not { Count: > 0 }) throw new IOException("This is not a Pathweft settings backup.");
        if (b.Version > Version) throw new IOException($"This backup is from a newer Pathweft ({b.App}). Update Pathweft first.");
        var known = Groups.SelectMany(g => g.Files).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, text) in b.Files)
        {
            if (!known.Contains(name) || text == null) throw new IOException($"The backup holds something Pathweft does not know: {Regex.Replace(name, @"[^\w.\-]", "?")}.");
            if (!name.EndsWith(".json", StringComparison.Ordinal)) continue;
            try { using var _ = JsonDocument.Parse(text); }
            catch (JsonException) { throw new IOException($"The backup is damaged ({name})."); }
        }
        return b;
    }

    internal static Group[] GroupsIn(Backup b) => [.. Groups.Where(g => g.Files.Any(b.Files.ContainsKey))];
    internal static Dictionary<string, string> Chosen(Backup b, IEnumerable<string> groups) =>
        Groups.Where(g => groups.Contains(g.Id)).SelectMany(g => g.Files).Where(b.Files.ContainsKey).ToDictionary(f => f, f => b.Files[f]);

    // --- restoring ---

    /// Writes the files and answers the folder with the earlier ones. When one cannot be written, all are put back.
    internal static string Apply(string folder, Dictionary<string, string> files)
    {
        Directory.CreateDirectory(folder);
        string first = Path.Combine(folder, "before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")), earlier = first;
        for (int n = 2; Directory.Exists(earlier); n++) earlier = first + "~" + n;
        Directory.CreateDirectory(earlier);
        // All of them are kept before the first one changes.
        foreach (string name in files.Keys)
            if (File.Exists(Path.Combine(folder, name)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(earlier, name)));
                File.Copy(Path.Combine(folder, name), Path.Combine(earlier, name));
            }
        var written = new List<string>();
        try
        {
            foreach (var (name, text) in files)
            {
                string path = Path.Combine(folder, name), partial = path + ".restore";
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(partial, OwnOf(name) is { } own ? Merge(File.Exists(path) ? File.ReadAllLines(path) : [], text, own) : text);
                File.Move(partial, path, overwrite: true);
                written.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only the files already changed are put back: the one that could not be written is still as it was.
            bool allBack = true;
            foreach (string name in files.Keys)
            {
                string path = Path.Combine(folder, name), kept = Path.Combine(earlier, name);
                try { File.Delete(path + ".restore"); } catch (Exception left) when (left is IOException or UnauthorizedAccessException) { }
                if (!written.Contains(name)) continue;
                try { if (File.Exists(kept)) File.Copy(kept, path, overwrite: true); else File.Delete(path); }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException) { allBack = false; }
            }
            if (!allBack) throw new IOException($"{ex.Message} The earlier settings are in {earlier}.", ex);
            throw new IOException("Nothing was changed: " + ex.Message, ex);
        }
        return earlier;
    }

    /// This PC's own lines stay as they are; everything else is as in the backup.
    static string Merge(string[] now, string text, HashSet<string> own) =>
        string.Join("\n", now.Where(l => KeyOf(l) is { } k && own.Contains(k)).Concat(text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && (KeyOf(l) is not { } k || !own.Contains(k))))) + "\n";

    // --- the restart: a worker waits for this Pathweft to close, so nothing it saves on closing overwrites the restored files ---

    static string ResultPath => Path.Combine(Settings.Dir, "restore-result.json");
    static bool Installed => Settings.Profile == null && Settings.Portable == null;

    /// What the last restore did, told once.
    internal static Result TakeResult()
    {
        try
        {
            if (!File.Exists(ResultPath)) return null;
            var r = JsonSerializer.Deserialize<Result>(File.ReadAllText(ResultPath));
            File.Delete(ResultPath);
            return r;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static void Start(MainWindow window, Dictionary<string, string> files)
    {
        if (window.LightsBlocker is { } lights) throw new IOException(lights);
        if (window.UpdateInstallationBlocker is { } blocker) throw new IOException(blocker.Replace(" before installing the update", " first"));
        using var self = Process.GetCurrentProcess();
        string path = Path.Combine(Settings.Dir, "settings-restore-" + Guid.NewGuid().ToString("N") + ".json");
        Directory.CreateDirectory(Settings.Dir);
        File.WriteAllText(path, JsonSerializer.Serialize(new Request(files, self.Id, self.StartTime.ToUniversalTime().Ticks)));
        var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--restore-settings=" + path);
        try { using var worker = Process.Start(start) ?? throw new IOException("The restore could not start."); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { File.Delete(path); throw new IOException(ex.Message, ex); }
        _ = window.EndForHelperAsync(); // the worker waits for this process
    }

    internal static int Run(string requestPath)
    {
        Result result;
        try
        {
            string full = Path.GetFullPath(requestPath);
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(Settings.Dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("settings-restore-", StringComparison.Ordinal)) return 1;
            var request = JsonSerializer.Deserialize<Request>(File.ReadAllText(full));
            File.Delete(full);
            var known = Groups.SelectMany(g => g.Files).ToHashSet(StringComparer.Ordinal);
            if (request?.Files is not { Count: > 0 } || !request.Files.Keys.All(known.Contains)) return 1;
            try
            {
                using var parent = Process.GetProcessById(request.Pid);
                if (parent.StartTime.ToUniversalTime().Ticks == request.Started) parent.WaitForExit();
            }
            catch (ArgumentException) { } // it has closed already
            if (Program.Running) throw new IOException("Another Pathweft window is using these settings.");
            if (Installed) Agent.StopForUpdate();
            result = new(true, "Your settings are restored. The earlier ones are in " + Apply(Settings.Dir, request.Files) + ".");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception) { result = new(false, ex.Message); }
        try
        {
            File.WriteAllText(ResultPath, JsonSerializer.Serialize(result));
            if (Installed) { if (DesktopLaunch.FromSetup(true) != 0) File.WriteAllText(ResultPath, JsonSerializer.Serialize(result with { Message = result.Message + " Windows integration could not start again; check Settings, Windows integration." })); DesktopLaunch.Start("--front --storage-result"); }
            else Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--front --storage-result") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException) { return 1; }
        return result.Success ? 0 : 1;
    }
}
