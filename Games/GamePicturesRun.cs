// GAME-12d (docs/GAMES-PICTURES.md, "The command"): the pictures of a cloud folder's games, read because the user asked for them.
using System.IO;

namespace FileExplorer.Games;

/// What one press may download and what it works on, from names, sizes and attributes alone: no file is opened to make it.
internal sealed class GamePicturesRun
{
    internal sealed record Item(string Path, long Size, DateTime Modified, GameOrigin Origin);
    const int MostFailures = 10;
    /// Every file of the folder as it was when the question was asked: nothing else, and none changed since, is read.
    IReadOnlyDictionary<string, Item> planned;
    static readonly HashSet<string> TrackTypes = new(StringComparer.OrdinalIgnoreCase) { ".bin", ".iso", ".img", ".raw" };

    internal string Folder { get; private init; }
    /// The files that may be downloaded, each once, and the games worked on, sheets first.
    internal IReadOnlyDictionary<string, Item> Allowed { get; private init; }
    internal IReadOnlyList<Item> Work { get; private init; }
    internal long Bytes => Allowed.Values.Sum(i => i.Size);

    internal int Done { get; private set; }
    internal int Found { get; private set; }
    /// Changed, gone, or with a track that may not be downloaded.
    internal int LeftOut { get; private set; }
    /// Why it ended early, or null.
    internal string Stopped { get; private set; }

    internal static GamePicturesRun Plan(string folder, CancellationToken cancel)
    {
        var all = new List<Item>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles()) { cancel.ThrowIfCancellationRequested(); all.Add(Now(file)); }
        var files = all.Where(f => f.Size > 0).ToList();
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ofSheets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(f => f.Origin is GameOrigin.Online or GameOrigin.Local && GameFiles.MayHavePicture(f.Path)))
        {
            cancel.ThrowIfCancellationRequested();
            if (Kept(file) is not { } kept) unknown.Add(file.Path);
            else foreach (var track in kept.Tracks) ofSheets.Add(Path.Combine(folder, track.Name));
        }
        var sheets = files.Where(f => GameFiles.IsSheet(f.Path) && unknown.Contains(f.Path)).ToList();
        var online = files.Where(f => f.Origin == GameOrigin.Online).ToList();
        var games = online.Where(f => unknown.Contains(f.Path) && !ofSheets.Contains(f.Path)).ToList();
        // a sheet's tracks are not known before it is read, so all that could be one count
        var tracks = sheets.Count == 0 ? [] : online.Where(f => TrackTypes.Contains(Path.GetExtension(f.Path)));
        return new()
        {
            Folder = folder, planned = all.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase),
            Allowed = games.Concat(tracks).DistinctBy(f => f.Path).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase),
            Work = [.. sheets, .. games.Where(f => !GameFiles.IsSheet(f.Path))],
        };
    }
    static Item Now(FileInfo file) => new(file.FullName, file.Length, file.LastWriteTime, GameSource.Of(file.FullName, file.Attributes));
    static GameImages Kept(Item item) => KeptPictures.Get(KeptPictures.Ask(item.Path, item.Modified, item.Size, item.Origin));

    /// One at a time. A read the drive does not give back is left behind when the user cancels.
    internal async Task Run(Action changed, CancellationToken cancel)
    {
        var tracks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int failures = 0;
        foreach (var item in Work)
        {
            if (cancel.IsCancellationRequested) return;
            changed();
            if (!tracks.Contains(item.Path)) // its sheet said what there is
            {
                var read = Task.Run(() => Read(item, cancel));
                if (await Task.WhenAny(read, Task.Delay(Timeout.Infinite, cancel)) != read)
                {
                    _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    return;
                }
                try
                {
                    var (images, leftOut, asked) = await read;
                    failures = 0;
                    tracks.UnionWith(asked);
                    if (leftOut) LeftOut++;
                    if (images?.Row != null) Found++;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LeftOut++;
                    if (++failures == MostFailures) { Stopped = $"{MostFailures} files in a row could not be read: {ex.Message}"; return; }
                }
            }
            Done++;
        }
        changed();
    }

    (GameImages Images, bool LeftOut, IEnumerable<string> Tracks) Read(Item item, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Approved(new(item.Path))) return (null, true, []);
        var question = KeptPictures.Ask(item.Path, item.Modified, item.Size, item.Origin);
        var tracks = new SheetTracks(Approved);
        var images = GamePictures.Images(GamePictures.Decoded(GameFiles.Read(item.Path, cancel, forPicture: true, tracks)), tracks);
        var names = tracks.Asked.Select(t => Path.Combine(Folder, t.Name)).ToList();
        if (tracks.Refused) return (null, true, names);
        cancel.ThrowIfCancellationRequested();
        if (KeptPictures.Keep(question, images) && images.Row != null) KeptPictures.Tell(item.Path);
        return (images, false, names);
    }
    /// As it was planned, and here, or one of those that may be downloaded.
    bool Approved(FileInfo file) => file.Exists && planned.TryGetValue(file.FullName, out var then) && Now(file) is var now
        && now.Size == then.Size && now.Modified == then.Modified && (now.Origin == GameOrigin.Local || now.Origin == GameOrigin.Online && Allowed.ContainsKey(now.Path));
}
