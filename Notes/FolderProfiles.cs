using System.IO;
using System.Text.Json;

namespace FileExplorer;

/// BROWSE-05: a folder's saved view: view mode, columns (order and widths), sort, date grouping and
/// hidden files. Folders are always listed before files in Pathweft, so that is not a profile choice.
/// Unset fields fall back to the user's current defaults.
internal sealed class FolderProfile
{
    public string Mode { get; set; }                       // PaneView.ViewMode name
    public List<string> Columns { get; set; }              // null: the defaults (chosen or automatic)
    public Dictionary<string, double> Widths { get; set; } = new();
    public string Sort { get; set; }
    public bool Descending { get; set; }
    public bool GroupByDate { get; set; }
    public bool Hidden { get; set; }
    public bool Subfolders { get; set; }                    // applies to the folders below too
    internal FolderProfile Copy() => new()
    {
        Mode = Mode, Columns = Columns?.ToList(), Widths = new(Widths ?? new()), Sort = Sort, Descending = Descending,
        GroupByDate = GroupByDate, Hidden = Hidden, Subfolders = Subfolders,
    };
}

/// folder-profiles.json in the data folder. The folder's own profile wins; otherwise the nearest
/// ancestor saved for its subfolders; otherwise none (the defaults). Each pane and tab applies them
/// on its own as it navigates.
internal static class FolderProfiles
{
    static readonly JsonMapStore<FolderProfile> store = new(() => Path.Combine(Settings.Dir, "folder-profiles.json"));
    internal static event Action Changed { add => store.Changed += value; remove => store.Changed -= value; }
    static Dictionary<string, FolderProfile> All => store.All;
    internal static int Count => All.Count;
    internal static string LoadError => store.LoadError;
    internal static bool HasUnsavedChanges => store.HasUnsavedChanges;
    static string Key(string folder) => folder.Length > 3 ? folder.TrimEnd('\\') : folder;

    /// The profile that applies to this folder and the folder it was saved for, or (null, null).
    internal static (string Folder, FolderProfile Profile) Find(string folder)
    {
        if (string.IsNullOrEmpty(folder) || All.Count == 0) return (null, null);
        var key = Key(folder);
        if (All.TryGetValue(key, out var own)) return (key, own);
        for (var parent = Path.GetDirectoryName(key); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            if (All.TryGetValue(Key(parent), out var above) && above.Subfolders) return (Key(parent), above);
        return (null, null);
    }
    internal static string Set(string folder, FolderProfile profile) { quiet?.Stop(); return store.Set(Key(folder), profile); }
    internal static bool Remove(string folder) { quiet?.Stop(); return store.Remove(Key(folder)).Removed; }
    internal static string Save(bool notify = true) { quiet?.Stop(); return store.Save(notify); }
    internal static void Reload() => store.Reload();
    /// A column width dragged in a profiled folder: written once the drag settles, without reapplying.
    static System.Windows.Threading.DispatcherTimer quiet;
    internal static void SaveSoon()
    {
        quiet ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        quiet.Tick -= Quiet; quiet.Tick += Quiet; quiet.Stop(); quiet.Start();
    }
    static void Quiet(object sender, EventArgs e) => Save(notify: false);
}
