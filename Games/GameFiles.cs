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
    { ".bin", ".iso", ".img", ".md", ".gen", ".vb", ".min", ".sms", ".gg", ".cue", ".pkg", ".bs", ".smd", ".sv", ".ws", ".gb", ".col", ".vec", ".sg", ".qd" };
    /// Formats whose readers can give a picture; the lists read no others, and so no sheet's track either.
    static readonly HashSet<string> Pictured = new(StringComparer.OrdinalIgnoreCase)
    {
        ".3ds", ".cci", ".cia", ".cxi", ".3dsx", ".zcci", ".zcia", ".zcxi", ".z3dsx", ".nds", ".dsi", ".srl",
        ".iso", ".gcm", ".ciso", ".gcz", ".cso", ".zso", ".jso", ".dax", ".chd", ".wua", ".vpk", ".rvz", ".wia",
        ".bin", ".img", ".gdi", ".cue", ".cdi", ".xbe", ".xiso", ".tgc",
    };
    static readonly HashSet<string> SwitchTypes = new(StringComparer.OrdinalIgnoreCase) { ".nsp", ".nsz", ".xci", ".xcz" };

    internal static IReadOnlyCollection<string> Extensions => byExtension.Value.Keys;
    internal static bool IsGameName(string path) => byExtension.Value.ContainsKey(Path.GetExtension(path)) || InContentFolder(path);
    internal static bool SharedType(string path) => Path.GetExtension(path) is "" or null || Shared.Contains(Path.GetExtension(path));
    internal static bool IsSheet(string path) => Sheets.Contains(Path.GetExtension(path));
    /// Types a sheet's tracks have.
    internal static bool TrackType(string path) => Path.GetExtension(path).ToLowerInvariant() is ".bin" or ".iso" or ".img" or ".raw";
    /// Types that are games and nothing else, or that a list may show a picture of.
    internal static bool SurelyGame(string path) => MayHavePicture(path) || IsGameName(path) && !SharedType(path);
    internal static bool IsSwitch(string path) => SwitchTypes.Contains(Path.GetExtension(path));
    /// Without the key file no list opens a Switch file (GAME-09b).
    internal static bool MayHavePicture(string path) => Pictured.Contains(Path.GetExtension(path)) || IsSwitch(path) && SwitchFormat.Keys?.Invoke()?.HeaderKey != null || InContentFolder(path);
    /// GAME-17: Xbox 360 packages have no extension; lists know them by their folder alone.
    static bool InContentFolder(string path) => Path.GetExtension(path) == "" && Xbox360Package.ContentFolder(Path.GetFileName(Path.GetDirectoryName(path)));

    /// The game a file holds, or null. A file that only looks like one, a damaged one and one that asks for too much give null too.
    /// forPicture: for a list, which leaves alone what would cost much and give no picture.
    /// tracks: gets what a sheet asked of the files beside it, and decides which may be opened.
    internal static GameInfo Read(string path, CancellationToken cancel, bool forPicture = false, SheetTracks tracks = null)
    {
        tracks ??= SheetTracks.Chosen();
        string file = path;
        string[] sheet = null;
        if (Sheets.Contains(Path.GetExtension(path)))
        {
            sheet = SheetLines(path, cancel);
            foreach (string name in TrackNames(sheet ?? [], Path.GetExtension(path))) tracks.Note(path, name);
            if (sheet == null) return null;
            file = tracks.Open(path, TrackName(sheet, Path.GetExtension(path)));
            if (file == null) return null;
        }
        using var stream = Open(file, cancel);
        var bytes = new GameStream(stream, cancel, spent: sheet == null ? 0 : new FileInfo(path).Length);
        var later = new List<FileStream>();
        try
        {
            if (sheet != null && HighDensity(sheet, Path.GetExtension(path)))
            {
                bytes.FirstSector = HighDensityStart;
                bytes.TrackAt = sector =>
                {
                    if (later.Count >= 4 || LaterTrack(sheet, Path.GetExtension(path), sector) is not var (first, name)) return null;
                    if (tracks.Open(path, name) is not { } other || other.Equals(file, StringComparison.OrdinalIgnoreCase)) return null;
                    later.Add(Open(other, cancel));
                    return new GameStream(later[^1], cancel, bytes) { FirstSector = first };
                };
            }
            return forPicture && ChdImage.TooLargeForAPicture(bytes) ? null : Read(bytes, Path.GetFileName(path));
        }
        finally { foreach (var one in later) one.Dispose(); }
    }
    /// Each question before this may have waited for a drive: a file is not opened, and so not downloaded, after the user cancelled.
    static FileStream Open(string file, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
#if DEBUG
        OpenedForVerification?.Invoke(file);
#endif
        return new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
    }
#if DEBUG
    /// Each file about to be opened for a game, a sheet and its tracks too.
    internal static Action<string> OpenedForVerification;
#endif

    /// name: the file's own name; its extension chooses the readers.
    internal static GameInfo Read(GameBytes bytes, string name)
    {
        if (Path.GetExtension(name) is "" or null) return GameBytes.Optional(() => Xbox360Package.Read(bytes));
        if (!byExtension.Value.TryGetValue(Path.GetExtension(name), out var formats)) return null;
        foreach (var format in formats)
        {
            try { if (format.Read(bytes, name) is { } game) return game; }
            catch (InvalidDataException) { }
            // a reader's own slip on a hostile file must not cost the window more than this card (GAME-07)
            catch (Exception ex) when (GameBytes.OnlyThisPart(ex)) { }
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

    internal const int LongestSheet = 256 * 1024;
    /// A Dreamcast game starts at this sector of its GD-ROM.
    const long HighDensityStart = 45000;
    internal static string[] SheetLines(ReadOnlySpan<byte> sheet) => System.Text.Encoding.UTF8.GetString(sheet).Split('\n', StringSplitOptions.TrimEntries);
    static string[] SheetLines(string sheet, CancellationToken cancel)
    {
        var info = new FileInfo(sheet);
        if (!info.Exists || info.Length > LongestSheet) return null;
        cancel.ThrowIfCancellationRequested();
#if DEBUG
        OpenedForVerification?.Invoke(sheet);
#endif
        var lines = File.ReadAllLines(sheet);
        cancel.ThrowIfCancellationRequested();
        return lines;
    }
    static bool HighDensity(string[] lines, string extension) => extension.Equals(".gdi", StringComparison.OrdinalIgnoreCase)
        || lines.Any(l => l.TrimStart().StartsWith("REM HIGH-DENSITY", StringComparison.OrdinalIgnoreCase));
    /// The last data track of a .gdi that starts at or before a sector; a .cue does not say where its tracks start on the disc.
    internal static (long First, string Name)? LaterTrack(IReadOnlyList<string> lines, string extension, long sector)
    {
        if (!extension.Equals(".gdi", StringComparison.OrdinalIgnoreCase)) return null;
        (long First, string Name)? found = null;
        foreach (string line in lines.Skip(1))
            if (GdiTrack(line) is var (first, data, name) && data && first > HighDensityStart && first <= sector && (found == null || first > found.Value.First)) found = (first, name);
        return found;
    }
    /// "track, first sector, type (4 = data), sector size, file, offset"
    static (long First, bool Data, string Name)? GdiTrack(string line)
    {
        var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 6 || !long.TryParse(parts[1], out long first)) return null;
        int quote = line.IndexOf('"');
        return (first, parts[2] == "4", quote >= 0 ? Quoted(line[quote..]) : parts[4]);
    }
    static IEnumerable<string> TrackNames(string[] lines, string extension) => (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase)
        ? lines.Select(l => l.Trim()).Where(l => l.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)).Select(l => Quoted(l[5..].Trim()))
        : lines.Select(l => GdiTrack(l) is var (_, _, name) ? name : null)).Where(n => n != null).Distinct(StringComparer.OrdinalIgnoreCase).Take(99);
    internal static string TrackName(IReadOnlyList<string> lines, string extension)
    {
        if (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase))
        {
            string file = null, found = null, before = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                // a Dreamcast disc: the game is in its second area, the first holds a note for computers
                if (line.StartsWith("REM HIGH-DENSITY", StringComparison.OrdinalIgnoreCase)) { before = found; found = null; }
                else if (line.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)) file = Quoted(line[5..].Trim());
                else if (line.StartsWith("TRACK ", StringComparison.OrdinalIgnoreCase) && !line.EndsWith("AUDIO", StringComparison.OrdinalIgnoreCase)) found ??= file;
            }
            return found ?? before;
        }
        foreach (string line in lines.Skip(1))
            if (GdiTrack(line) is var (first, data, name) && data && first == HighDensityStart) return name;
        return null;
    }
    static string Quoted(string text)
    {
        if (text.StartsWith('"')) return text.IndexOf('"', 1) is > 0 and var end ? text[1..end] : null;
        int space = text.LastIndexOf(' '); // FILE name BINARY
        return space > 0 ? text[..space] : text;
    }
}
