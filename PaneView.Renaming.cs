using System.IO;

namespace FileExplorer;

/// CORE-55: renames a drive has not done yet. The row shows its new name, dimmed, and is not renamed again meanwhile. Kept by path, so
/// a list read anew while it waits still shows it. The window's thread only.
static class RenameWaits
{
    static readonly Dictionary<string, string> waiting = new(StringComparer.OrdinalIgnoreCase);

    internal static string For(string path) => waiting.Count > 0 && path != null ? waiting.GetValueOrDefault(path) : null;

    internal static void Begin(string path, string name, IEnumerable<Entry> rows)
    {
        waiting[path] = name;
        foreach (var row in Of(path, rows)) row.NewName = name;
    }

    /// Done: the row keeps the new name until the folder is listed anew. Failed: it has its old one again.
    internal static void End(string path, bool done, IEnumerable<Entry> rows)
    {
        if (!waiting.Remove(path, out string name)) return;
        foreach (var row in Of(path, rows)) row.NewName = done ? name : null;
    }

    static Entry[] Of(string path, IEnumerable<Entry> rows) => [.. rows.Where(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase))];

    /// The drive as the status line names it.
    internal static string Drive(string path) =>
        CloudVolumes.OnGoogleDrive(path) ? "Google Drive" : CloudVolumes.OnTresorit(path) ? "Tresorit"
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? "the network share" : "drive " + Path.GetPathRoot(path).TrimEnd('\\');
}

public partial class MainWindow
{
    readonly List<string> waitTexts = new();

    /// The status line says what waits for its drive. With several, the newest; when that one ends, the newest still waiting.
    void SayWaiting(string text) { waitTexts.Add(text); Status.Text = text; }
    void EndWaiting(string text)
    {
        waitTexts.Remove(text);
        if (Status.Text == text) Status.Text = waitTexts.LastOrDefault() ?? "";
    }
}

public partial class Entry
{
    string newName;
    internal string NewName { set { newName = value; Changed(nameof(ShownName)); Changed(nameof(Dimmed)); } }
    internal bool RenameWaiting => RenameWaits.For(Path) != null;
    /// Its name, or the one a rename still waiting for its drive will give it.
    public string ShownName => newName ?? RenameWaits.For(Path) ?? Name;
}
