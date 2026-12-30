using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;

namespace FileExplorer;

// DL-29: unpacks finished downloaded archives into a new folder beside the archive through the Transfers panel.
internal sealed class DownloadUnpack
{
    static readonly HashSet<string> UnpackableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".tgz", ".gz", ".bz2", ".xz", ".lzma", ".zst"
    };

    static readonly string[] SplitArchiveBases = [".7z", ".zip", ".rar", ".tar", ".gz", ".bz2", ".xz", ".zst"];

    static readonly Regex PartRarRegex = new(@"^(?<base>.+)\.part(?<num>\d+)\.rar$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex OldRarRegex = new(@"^(?<base>.+)\.r(?<num>\d{2,})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex SplitZipRegex = new(@"^(?<base>.+)\.z(?<num>\d{2,})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex NumericSplitRegex = new(@"^(?<base>.+)\.(?<num>\d{3})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly ConcurrentDictionary<string, string> Notes = new(StringComparer.Ordinal);
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    internal static DownloadUnpack Shared { get; private set; }
    internal static string NoteFor(string gid) => gid != null && Notes.TryGetValue(gid, out string n) ? n : null;

    readonly DownloadsClient client;
    readonly MainWindow mainWindow;
    readonly DispatcherTimer timer;
    readonly SemaphoreSlim gate = new(1, 1);
    bool started;

    sealed class UnpackedState
    {
        public bool Initialized { get; set; }
        public HashSet<string> Gids { get; set; } = new(StringComparer.Ordinal);
    }

    internal DownloadUnpack(DownloadsClient client, MainWindow mainWindow)
    {
        this.client = client ?? DownloadsClient.Shared;
        this.mainWindow = mainWindow;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(15) };
            timer.Tick += (_, _) => { _ = TellNotesAsync(); _ = CheckOnceAsync(); };
        }
    }

    internal static void StartShared(DownloadsClient client, MainWindow mainWindow)
    {
        Shared ??= new DownloadUnpack(client, mainWindow);
        Shared.Start();
    }

    internal void Start()
    {
        if (started) return;
        started = true;
        timer?.Start();
        _ = CheckOnceAsync();
    }

    internal void Stop()
    {
        started = false;
        timer?.Stop();
    }

    string StatePath => Path.Combine(client.DownloadsDir, "unpacked.json");

    UnpackedState ReadState()
    {
        try
        {
            if (File.Exists(StatePath))
                return JsonSerializer.Deserialize<UnpackedState>(File.ReadAllText(StatePath), JsonOpts) ?? new UnpackedState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new UnpackedState();
    }

    void WriteState(UnpackedState state)
    {
        try
        {
            Directory.CreateDirectory(client.DownloadsDir);
            string tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, StatePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static bool IsNumericSplitArchive(string path)
    {
        var m = NumericSplitRegex.Match(Path.GetFileName(path) ?? "");
        if (!m.Success) return false;
        string baseName = m.Groups["base"].Value;
        return SplitArchiveBases.Any(ext => baseName.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsUnpackableArchive(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        if (UnpackableExtensions.Contains(ext)) return true;
        if (OldRarRegex.IsMatch(path) || SplitZipRegex.IsMatch(path) || IsNumericSplitArchive(path)) return true;
        return false;
    }

    internal static string ArchiveFolderBaseName(string path)
    {
        string name = Path.GetFileName(path) ?? "Archive";
        var m = PartRarRegex.Match(name);
        if (m.Success) return m.Groups["base"].Value;
        if (IsNumericSplitArchive(name))
        {
            m = NumericSplitRegex.Match(name);
            name = m.Groups["base"].Value;
        }
        foreach (string compound in new[] { ".tar.gz", ".tar.xz", ".tar.bz2", ".tar.zst", ".tar.lzma" })
        {
            if (name.EndsWith(compound, StringComparison.OrdinalIgnoreCase))
                return name[..^compound.Length];
        }
        string stem = Path.GetFileNameWithoutExtension(name);
        return string.IsNullOrWhiteSpace(stem) ? "Archive" : stem;
    }

    internal static string UniqueFolderBeside(string archivePath)
    {
        string parent = Path.GetDirectoryName(archivePath) ?? "";
        string baseName = ArchiveFolderBaseName(archivePath);
        string candidate = Path.Combine(parent, baseName);
        if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        for (int i = 2; i < 1000; i++)
        {
            string next = Path.Combine(parent, $"{baseName} ({i})");
            if (!Directory.Exists(next) && !File.Exists(next)) return next;
        }
        return Path.Combine(parent, $"{baseName} ({Guid.NewGuid().ToString("N")[..6]})");
    }

    internal static (string SetKey, int PartIndex, bool IsPrimary) ClassifyPart(string fullPath)
    {
        string dir = Path.GetDirectoryName(fullPath) ?? "";
        string name = Path.GetFileName(fullPath) ?? "";
        var m = PartRarRegex.Match(name);
        if (m.Success)
        {
            int n = int.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture);
            return (Path.Combine(dir, m.Groups["base"].Value + "|partrar"), n, n == 1);
        }
        m = OldRarRegex.Match(name);
        if (m.Success)
        {
            int n = int.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture) + 2;
            return (Path.Combine(dir, m.Groups["base"].Value + "|oldrar"), n, false);
        }
        if (name.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
            return (Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + "|oldrar"), 1, true);
        m = SplitZipRegex.Match(name);
        if (m.Success)
        {
            int n = int.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture);
            return (Path.Combine(dir, m.Groups["base"].Value + "|splitzip"), n, false);
        }
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return (Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + "|splitzip"), 0, true);
        if (IsNumericSplitArchive(name))
        {
            m = NumericSplitRegex.Match(name);
            int n = int.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture);
            return (Path.Combine(dir, m.Groups["base"].Value + "|numsplit"), n, n == 1);
        }
        return (fullPath, 1, true);
    }

    /// The service hands them on, to this page and to programs that ask. It forgets them a minute after the last word, when no window runs.
    async Task TellNotesAsync()
    {
        if (!client.Enabled) return;
        try { await client.TellUnpackNotesAsync(new Dictionary<string, string>(Notes, StringComparer.Ordinal)); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { } // told again with the next look
    }

    /// What is unpacked by itself: a download, or one file of a torrent of several (TORR-09). Id is its line in the list. Key is kept in
    /// unpacked.json: a torrent started again has another gid and the same hash.
    sealed record Unpackable(string Key, string Id, DownloadItem Item, string[] Files, bool Done, bool Coming);

    static Unpackable[] Parts(IEnumerable<DownloadItem> items) => [.. items.SelectMany(i => i is { TorrentFileCount: > 1, TorrentFiles: not null }
        // Those taken off the list have ended too, and are not known any more; nothing is done with them again.
        ? i.TorrentFiles.Select(f => new Unpackable(DownloadFileId.Of(string.IsNullOrEmpty(i.InfoHash) ? i.Gid : i.InfoHash, f.Index), DownloadFileId.Of(i.Gid, f.Index), i, f.Place.Length > 0 ? [f.Place] : [],
            f.State == "complete", f.State is "active" or "waiting" or "paused"))
        : [new Unpackable(i.Gid, i.Gid, i, i.Files, i.Status == "complete", i.Status is "active" or "waiting" or "paused")])];

    internal async Task CheckOnceAsync(CancellationToken cancel = default)
    {
        if (!await gate.WaitAsync(0, cancel)) return;
        try
        {
            if (!client.Enabled) return;
            var settings = client.ReadSettings();
            var state = ReadState();
            if (settings.Unpack is not { Enabled: true })
            {
                // Reset Initialized when off so downloads finished while off are not unpacked when turned back on.
                if (state.Initialized) { state.Initialized = false; WriteState(state); }
                return;
            }

            var list = await client.ListAllPagedAsync(cancel, allowRestart: false);
            if (list is not { Complete: true }) return; // DL-43: a download missing from half a list would be forgotten and unpacked again

            var parts = Parts(list.Items);
            var allGids = new HashSet<string>(parts.Select(p => p.Key), StringComparer.Ordinal);
            // TORR-09: a torrent used to be noted as a whole. Of one unpacked by then, the finished files are.
            foreach (var old in parts.Where(p => p.Key != p.Item.Gid && state.Gids.Contains(p.Item.Gid)).ToArray())
                if (old.Done) state.Gids.Add(old.Key);

            // First time Unpack is enabled: record already-finished downloads without unpacking them.
            if (!state.Initialized)
            {
                state.Initialized = true;
                state.Gids.IntersectWith(allGids);
                state.Gids.UnionWith(parts.Where(p => p.Done).Select(p => p.Key));
                WriteState(state);
                return;
            }

            // While the files of a torrent are not told, those noted for it stay noted.
            string[] untold = [.. list.Items.Where(i => i.TorrentFiles == null && !string.IsNullOrEmpty(i.InfoHash)).Select(i => i.InfoHash + "#")];
            bool pruned = state.Gids.RemoveWhere(g => !allGids.Contains(g) && !untold.Any(u => g.StartsWith(u, StringComparison.Ordinal))) > 0;

            var unfinishedSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts.Where(p => p.Coming))
                foreach (string f in p.Files.Where(IsUnpackableArchive))
                    unfinishedSets.Add(ClassifyPart(f).SetKey);

            // Files are looked at off the UI thread: a download
            // folder on a share that does not answer must not hold the window.
            var completed = parts.Where(p => p.Done).SelectMany(p => p.Files.Where(IsUnpackableArchive).Select(f => (Of: p, Path: f))).ToArray();
            completed = await Task.Run(() => completed.Where(c => File.Exists(c.Path)).ToArray(), cancel);
            var completedSets = new Dictionary<string, List<(Unpackable Of, string Path, int Part, bool Primary)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (it, f) in completed)
            {
                var (key, part, primary) = ClassifyPart(f);
                if (!completedSets.TryGetValue(key, out var group))
                    completedSets[key] = group = [];
                group.Add((it, f, part, primary));
            }

            foreach (var (setKey, members) in completedSets)
            {
                if (unfinishedSets.Contains(setKey)) continue;
                if (members.All(m => state.Gids.Contains(m.Of.Key))) continue;

                var primary = members.FirstOrDefault(m => m.Primary);
                bool missing = primary.Path == null;
                if (!missing && members.Count > 1)
                {
                    var there = members.Select(m => m.Part).Distinct().OrderBy(x => x).ToArray();
                    int max = there[^1];
                    for (int p = 1; p <= max; p++) if (!there.Contains(p)) { missing = true; break; }
                }
                if (missing)
                {
                    foreach (var m in members) Notes[m.Of.Id] = "Parts missing";
                    _ = TellNotesAsync();
                    continue;
                }

                foreach (var m in members) Notes[m.Of.Id] = "Unpacking";
                _ = TellNotesAsync();
                bool isTorrent = members.Any(m => m.Of.Item.IsTorrent);
                bool succeeded = false;
                string outcomeNote;
                try
                {
                    // Made when it is named: on a failure only this folder of ours is deleted again.
                    string dest = await Task.Run(() => { string folder = UniqueFolderBeside(primary.Path); Directory.CreateDirectory(folder); return folder; }, cancel);
                    (succeeded, outcomeNote) = await ExtractArchiveAsync(primary.Path, dest, cancel);
                    if (!succeeded) await Task.Run(() => TryDeleteDir(dest), CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { outcomeNote = ex.Message; }

                foreach (var m in members)
                {
                    Notes[m.Of.Id] = outcomeNote;
                    state.Gids.Add(m.Of.Key);
                }
                _ = TellNotesAsync();
                WriteState(state); // at once: a crash in the next archive must not unpack this one again

                if (succeeded && settings.Unpack.Recycle && !isTorrent)
                {
                    var paths = members.Select(m => m.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var toRecycle = await Task.Run(() => paths.Where(File.Exists).ToList(), cancel);
                    if (toRecycle.Count > 0) RecycleParts(toRecycle);
                }
            }

            if (pruned) WriteState(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException) { }
        finally
        {
            gate.Release();
        }
    }

    internal async Task<(bool Succeeded, string Note)> ExtractArchiveAsync(string archivePath, string dest, CancellationToken cancel)
    {
        string joined = null;
        try
        {
            Directory.CreateDirectory(dest);
            // name.zip.001, .002 ... are the pieces of one file, and the archive code reads whole ones only.
            if (IsNumericSplitArchive(archivePath)) archivePath = joined = await Task.Run(() => JoinPieces(archivePath, dest, cancel), cancel);
            string[] topNames = await Task.Run(() => Archive.List(archivePath, "").Select(i => i.Name).ToArray(), cancel);

            if (mainWindow != null)
            {
                var virtualSources = topNames.Select(n => archivePath + "\\" + n).ToList();
                var job = await mainWindow.Dispatcher.InvokeAsync(() => mainWindow.Submit(virtualSources, dest, move: false, ask: false, journal: false));
                if (job != null)
                {
                    await job.Completion;
                    if (job.Phase == Phase.Cancelled) return (false, "Unpacking stopped");
                    if (job.Successful) return (true, "Unpacked");
                    string err = job.Errors.FirstOrDefault() ?? "Unpacking failed";
                    if (err.Contains("password", StringComparison.OrdinalIgnoreCase)) return (false, "Needs a password");
                    return (false, err);
                }
            }

            await Task.Run(() => Archive.ExtractTo(archivePath, topNames, "", dest, Choice.Skip, null, cancel), cancel);
            return (true, "Unpacked");
        }
        catch (OperationCanceledException) { return (false, "Unpacking stopped"); }
        catch (ArchivePasswordException) { return (false, "Needs a password"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SharpSevenZip.Exceptions.SharpSevenZipException)
        {
            return (false, ex.Message);
        }
        finally
        {
            if (joined != null)
                try { File.Delete(joined); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// The pieces that follow the first one, put together in the new folder.
    static string JoinPieces(string first, string dest, CancellationToken cancel)
    {
        string whole = first[..^4], target = Path.Combine(dest, "joining-" + Guid.NewGuid().ToString("N")[..8] + "-" + Path.GetFileName(whole));
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        for (int i = 1; File.Exists(whole + "." + i.ToString("D3", CultureInfo.InvariantCulture)); i++)
        {
            cancel.ThrowIfCancellationRequested();
            using var piece = new FileStream(whole + "." + i.ToString("D3", CultureInfo.InvariantCulture), FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[1 << 20];
            for (int read; (read = piece.Read(buffer)) > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
            }
        }
        return target;
    }

    static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void RecycleParts(List<string> paths)
    {
#if DEBUG
        if (RecycleForVerification != null) { RecycleForVerification(paths); return; }
#endif
        if (mainWindow != null)
            mainWindow.Dispatcher.BeginInvoke(() => mainWindow.Recycle(paths, UIOption.OnlyErrorDialogs));
    }

#if DEBUG
    internal static Action<List<string>> RecycleForVerification;
    internal static void ClearNotesForVerification() => Notes.Clear();
#endif
}
