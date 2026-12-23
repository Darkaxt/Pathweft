using System.IO;
using System.Text.Json;

namespace FileExplorer;

// LN-21, LN-22 (docs/LENOVO.md): small settings store for Lenovo updates (last catalogue source,
// download folder, and hidden packages keyed by source, package ID and version).
internal sealed class LenovoUpdatesSettings
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Source { get; set; } = "vantage";
    public string DownloadFolder { get; set; } = "";
    public HashSet<string> Hidden { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal static string FilePath(string profileDir = null) =>
        Path.Combine(profileDir ?? Settings.Dir, "lenovo-updates.json");

    internal string EffectiveDownloadFolder()
    {
        if (!string.IsNullOrWhiteSpace(DownloadFolder) && Directory.Exists(DownloadFolder))
            return DownloadFolder;
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    internal bool IsHidden(LenovoPackage package) =>
        package != null && (Hidden.Contains(package.HideKey) || Hidden.Contains(EveryVersion(package.Id)));
    /// As Lenovo Legion Toolkit hides them, by id alone; only its import writes this (MOVE-02).
    internal static string EveryVersion(string id) => "any:" + id;

    internal void SetHidden(LenovoPackage package, bool hide)
    {
        if (package == null) return;
        if (hide) Hidden.Add(package.HideKey);
        else { Hidden.Remove(package.HideKey); Hidden.Remove(EveryVersion(package.Id)); }
    }

    internal static LenovoUpdatesSettings Load(string profileDir = null)
    {
        string path = FilePath(profileDir);
        try
        {
            if (!File.Exists(path)) return new LenovoUpdatesSettings();
            var loaded = JsonSerializer.Deserialize<LenovoUpdatesSettings>(File.ReadAllText(path));
            if (loaded == null) return new LenovoUpdatesSettings();
            loaded.Hidden = new HashSet<string>(loaded.Hidden ?? [], StringComparer.OrdinalIgnoreCase);
            if (loaded.Source is not ("vantage" or "pcsupport")) loaded.Source = "vantage";
            loaded.DownloadFolder ??= "";
            return loaded;
        }
        catch (Exception)
        {
            return new LenovoUpdatesSettings();
        }
    }

    internal void Save(string profileDir = null)
    {
        string path = FilePath(profileDir);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
