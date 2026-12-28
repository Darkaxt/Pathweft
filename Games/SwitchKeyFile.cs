// GAME-09a (docs/GAMES-PICTURES.md): the key file the user chose for Switch games. Its content stays in memory and is shown nowhere.
using System.IO;

namespace FileExplorer.Games;

internal static class SwitchKeyFile
{
    const long Largest = 1 << 20;
    static readonly object gate = new();
    static (string Path, long Size, long Ticks) readAt;
    static SwitchKeys keys;
    static string problem;

    internal static bool Chosen => !string.IsNullOrEmpty(Settings.SwitchKeyFile);

    /// Null when none is chosen or it cannot be read. Read again after it changed.
    internal static SwitchKeys Read()
    {
        string path = Settings.SwitchKeyFile;
        if (string.IsNullOrEmpty(path)) return null;
        bool changed;
        SwitchKeys now;
        lock (gate)
        {
            var file = new FileInfo(path);
            var stamp = file.Exists ? (path, file.Length, file.LastWriteTimeUtc.Ticks) : (path, -1L, 0L);
            if (stamp == readAt) return keys;
            changed = readAt.Path == path;
            (keys, problem) = Load(file);
            readAt = stamp;
            now = keys;
        }
        // what was kept came from the keys before
        if (changed) KeptPictures.Clear(switches: true);
        return now;
    }

    static (SwitchKeys, string) Load(FileInfo file)
    {
        if (!file.Exists) return (null, Directory.Exists(file.FullName) ? "This is a folder." : "The file is not there.");
        if (file.Length > Largest) return (null, "This is no key file: it is too large.");
        try
        {
            var read = SwitchKeys.Parse(File.ReadAllText(file.FullName));
            return (read, read.Missing is { } kind ? $"A key is missing: {kind}" : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, "The file cannot be read."); }
    }

    /// For Settings: what is wrong with it, or null. Never a key.
    internal static string Problem() { Read(); lock (gate) return problem; }
    internal static void Forget() { lock (gate) { readAt = default; keys = null; problem = null; } }
}
