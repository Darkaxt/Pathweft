using System.IO;
using Microsoft.Win32;

namespace FileExplorer.StartMenu;

/// SAB-26 (owner, 2026-12-03: "initialize our settings based on StartAllBack and then use our custom wired overrides"):
/// Pathweft's own Start menu settings, in startmenu.txt in Pathweft's settings folder, one "name=value" per line, under
/// StartAllBack's value names. The menu runs in Pathweft's helper and Settings changes them in Pathweft's window, so
/// they have a file of their own, which the menu watches (StartMenuSettingsWatcher) and which only Settings writes.
/// The first time they are needed they are taken from StartAllBack (HKCU\Software\StartIsBack, single values, read only)
/// and Windows' own Start values (Explorer\Advanced); a value neither has stays absent and keeps StartAllBack's
/// default. From then on these govern the menu; "Copy from StartAllBack" takes them again.
internal static class StartMenuSettings
{
    internal const string FileName = "startmenu.txt";
    internal static string FilePath => Path.Combine(Settings.Dir, FileName);

    /// StartAllBack's own values (HKCU\Software\StartIsBack): the Start Menu tab and the visual style.
    internal static readonly string[] StartAllBackNames =
    [
        "Start_MinMFU", "Start_LargeMFUIcons", "Start_LargeAllAppsIcons", "Start_LargeSearchIcons", "Start_LargeFlyoutIcons",
        "AllProgramsFlyout", "Start_AutoCascade", "StartMetroAppsFolder", "Start_SortOverride", "Start_NotifyNewApps",
        "Start_RightPaneIcons", "HideUserFrame", "AlterStyle", "StartMenuAlpha", "StartMenuBlur", "WinkeyFunction", "Start_AskCortana",
    ];
    /// Windows' Start values StartAllBack shows on the same tab (Explorer\Advanced).
    internal static readonly string[] AdvancedNames =
        ["Start_PowerButtonAction", "Start_SearchPrograms", "Start_SearchFiles", "Start_TrackProgs", "Start_TrackDocs", "Start_JumpListItems"];
    /// Custom folders: full paths separated by "|" (StartAllBack keeps them as item IDs in StartPage2's CustomFolders).
    internal const string CustomFoldersName = "CustomFolders";

    static readonly object gate = new();

    /// The values, taken from StartAllBack first if there is no file yet.
    internal static Dictionary<string, string> Values()
    {
        lock (gate)
        {
            if (Read() is { } values)
            {
                // names added after the file was made (1.1.143) are taken from StartAllBack once, as the rest were
                if (values.Count > 0 && !values.ContainsKey("WinkeyFunction"))
                {
                    var from = FromStartAllBack();
                    foreach (var name in new[] { "WinkeyFunction", "Start_AskCortana" }) values[name] = from.GetValueOrDefault(name, "0");
                    try { Write(values); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                return values;
            }
            var seeded = FromStartAllBack();
            try { Write(seeded); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return seeded;
        }
    }

    static Dictionary<string, string> Read()
    {
        string[] lines;
        try { lines = File.ReadAllLines(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // being replaced this moment: once more, else StartAllBack's defaults until the watcher reports it
            try { Thread.Sleep(50); lines = File.ReadAllLines(FilePath); }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { return new(StringComparer.OrdinalIgnoreCase); }
        }
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
            if (!line.StartsWith('#') && line.IndexOf('=') is int at and > 0) values[line[..at].Trim()] = line[(at + 1)..].Trim();
        return values;
    }

    static void Write(Dictionary<string, string> values)
    {
        Directory.CreateDirectory(Settings.Dir);
        var lines = new List<string> { "# Pathweft's Start menu settings (Settings → Start menu). Names are StartAllBack's." };
        lines.AddRange(values.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => v.Key + "=" + v.Value));
        string temp = FilePath + ".tmp";
        File.WriteAllLines(temp, lines);
        File.Move(temp, FilePath, overwrite: true);
    }

    /// Settings: one value changed (null removes it, so StartAllBack's default applies).
    internal static void Set(string name, string value)
    {
        lock (gate)
        {
            var values = Values();
            if (value == null) values.Remove(name); else values[name] = value;
            Write(values);
        }
    }

    /// Several values changed together (a preset), written once.
    internal static void Set(IEnumerable<(string Name, string Value)> changes)
    {
        lock (gate)
        {
            var values = Values();
            foreach (var (name, value) in changes) if (value == null) values.Remove(name); else values[name] = value;
            Write(values);
        }
    }

    /// PC-09: true only when StartAllBack's own registry key has at least one recognized setting (or custom folders).
    internal static bool HasStartAllBackSettings(string keyPath = null, bool includeCustomFolders = true)
    {
        using var k = Registry.CurrentUser.OpenSubKey(keyPath ?? StartMenuOptions.Key);
        if (k != null)
        {
            foreach (var name in StartAllBackNames.Concat(StartMenuOptions.Items.Select(i => i.Name)))
            {
                var value = k.GetValue(name);
                if (value is int || (value is string && name == "AlterStyle")) return true;
            }
        }
        return includeCustomFolders && keyPath == null && StartMenuItems.StartAllBackCustomFolders().Count > 0;
    }

    /// "Copy from StartAllBack": every value taken from StartAllBack and Windows again.
    /// PC-09: returns false and leaves startmenu.txt untouched byte-for-byte when StartAllBack's settings are absent.
    internal static bool CopyFromStartAllBack(string keyPath = null, string advancedKeyPath = null, bool includeCustomFolders = true)
    {
        lock (gate)
        {
            if (!HasStartAllBackSettings(keyPath, includeCustomFolders)) return false;
            Write(FromStartAllBack(keyPath, advancedKeyPath, includeCustomFolders));
            return true;
        }
    }

    /// StartAllBack's and Windows' current values; absent ones are left out.
    internal static Dictionary<string, string> FromStartAllBack(string keyPath = null, string advancedKeyPath = null, bool includeCustomFolders = true)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void From(string key, IEnumerable<string> names)
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            if (k == null) return;
            foreach (var name in names)
                switch (k.GetValue(name))
                {
                    case int v: values[name] = v.ToString(System.Globalization.CultureInfo.InvariantCulture); break;
                    case string s when name == "AlterStyle": values[name] = s; break;
                }
        }
        From(keyPath ?? StartMenuOptions.Key, StartAllBackNames.Concat(StartMenuOptions.Items.Select(i => i.Name)));
        From(advancedKeyPath ?? StartMenuOptions.AdvancedKey, AdvancedNames);
        if (includeCustomFolders && keyPath == null)
        {
            var folders = StartMenuItems.StartAllBackCustomFolders();
            if (folders.Count > 0) values[CustomFoldersName] = string.Join("|", folders);
        }
        return values;
    }

    internal static int Int(IReadOnlyDictionary<string, string> values, string name, int fallback)
        => values.TryGetValue(name, out var s) && int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) ? v : fallback;

    internal static IReadOnlyList<string> Folders(IReadOnlyDictionary<string, string> values)
        => values.TryGetValue(CustomFoldersName, out var s) ? s.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
}
