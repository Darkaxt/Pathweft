// GAME-01, GAME-06, GAME-07 (docs/GAMES.md): which reader a file goes to, by its name and then by what it holds.
using System.IO;

namespace FileExplorer.Games;

internal static class GameFiles
{
    static readonly Lazy<Dictionary<string, List<IGameFormat>>> byExtension = new(() =>
    {
        var map = new Dictionary<string, List<IGameFormat>>(StringComparer.OrdinalIgnoreCase);
        foreach (var format in (IGameFormat[])[.. Handhelds.All, .. Consoles.All, .. Discs.All, .. Packages.All, new PlainCartridge()])
            foreach (string extension in format.Extensions)
            {
                if (!map.TryGetValue(extension, out var list)) map[extension] = list = [];
                list.Add(format);
            }
        return map;
    });
    /// Lists of tracks: the game is in one of the files they name.
    static readonly HashSet<string> Sheets = new(StringComparer.OrdinalIgnoreCase) { ".cue", ".gdi" };
    /// Types other programs use too: a file of these is a game only when its content says so, and the menus don't offer the card for others.
    static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
    { ".bin", ".iso", ".img", ".md", ".gen", ".vb", ".min", ".sms", ".gg", ".cue", ".pkg", ".raw", ".elf", ".mb", ".app", ".tmd", ".dol", ".bs", ".fc", ".int", ".pc2", ".ids", ".smd", ".j64" };
    /// Formats that can hold a picture of their own; the lists read no others.
    static readonly HashSet<string> Pictured = new(StringComparer.OrdinalIgnoreCase)
    {
        ".3ds", ".cci", ".cia", ".cxi", ".3dsx", ".zcci", ".zcia", ".zcxi", ".z3dsx", ".nds", ".dsi", ".srl", ".ids",
        ".iso", ".gcm", ".wbfs", ".ciso", ".gcz", ".cso", ".chd", ".wua", ".pkg", ".vpk", ".gdi", ".cdi", ".cue", ".nsp", ".xci",
    };

    internal static IReadOnlyCollection<string> Extensions => byExtension.Value.Keys;
    internal static bool IsGameName(string path) => byExtension.Value.ContainsKey(Path.GetExtension(path));
    internal static bool SharedType(string path) => Shared.Contains(Path.GetExtension(path));
    internal static bool MayHavePicture(string path) => Pictured.Contains(Path.GetExtension(path)) && IsGameName(path);

    /// The game a file holds, or null. A file that only looks like one, a damaged one and one that asks for too much give null too.
    internal static GameInfo Read(string path, CancellationToken cancel)
    {
        string file = path;
        if (Sheets.Contains(Path.GetExtension(path)))
        {
            file = DataTrack(path);
            if (file == null) return null;
        }
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
        return Read(new GameStream(stream, cancel), Path.GetFileName(path));
    }

    /// name: the file's own name; its extension chooses the readers.
    internal static GameInfo Read(GameBytes bytes, string name)
    {
        if (!byExtension.Value.TryGetValue(Path.GetExtension(name), out var formats)) return null;
        foreach (var format in formats)
        {
            try { if (format.Read(bytes, name) is { } game) return game; }
            catch (InvalidDataException) { }
            // a reader's own slip on a hostile file must not cost the window more than this card (GAME-07)
            catch (Exception ex) when (ex is EndOfStreamException or not (OperationCanceledException or IOException or UnauthorizedAccessException or OutOfMemoryException)) { }
        }
        return null;
    }

#if DEBUG
    /// Without the net under the readers: a slip shows.
    internal static void ReadStrictForVerification(GameBytes bytes, string name)
    {
        foreach (var format in byExtension.Value[Path.GetExtension(name)]) format.Read(bytes, name);
    }
#endif

    const int LongestSheet = 256 * 1024;
    /// The file with the first data track, in the sheet's own folder: a name with a path in it is not followed.
    static string DataTrack(string sheet)
    {
        var info = new FileInfo(sheet);
        if (!info.Exists || info.Length > LongestSheet) return null;
        string name = TrackName(File.ReadAllLines(sheet), Path.GetExtension(sheet));
        if (name == null || name != Path.GetFileName(name)) return null;
        string file = Path.Combine(info.DirectoryName, name);
        return File.Exists(file) ? file : null;
    }
    internal static string TrackName(IReadOnlyList<string> lines, string extension)
    {
        if (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase))
        {
            string file = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)) file = Quoted(line[5..].Trim());
                else if (line.StartsWith("TRACK ", StringComparison.OrdinalIgnoreCase) && !line.EndsWith("AUDIO", StringComparison.OrdinalIgnoreCase)) return file;
            }
            return null;
        }
        // .gdi: "track, first sector, type (4 = data), sector size, file, offset"; a Dreamcast game starts at sector 45000
        foreach (string line in lines.Skip(1))
        {
            var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 6 || parts[1] != "45000" || parts[2] != "4") continue;
            int quote = line.IndexOf('"');
            return quote >= 0 ? Quoted(line[quote..]) : parts[4];
        }
        return null;
    }
    static string Quoted(string text)
    {
        if (text.StartsWith('"')) return text.IndexOf('"', 1) is > 0 and var end ? text[1..end] : null;
        int space = text.LastIndexOf(' '); // FILE name BINARY
        return space > 0 ? text[..space] : text;
    }
}
