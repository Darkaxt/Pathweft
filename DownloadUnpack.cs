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

// DL-29: unpacks finished downloaded archives into a new folder beside the archive.
internal sealed class DownloadUnpack
{
    static readonly HashSet<string> UnpackableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".tgz", ".gz", ".bz2", ".xz", ".lzma", ".zst", ".001"
    };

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
        public HashSet<string> Paths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal DownloadUnpack(DownloadsClient client, MainWindow mainWindow)
    {
        this.client = client ?? DownloadsClient.Shared;
        this.mainWindow = mainWindow;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(15) };
            timer.Tick += (_, _) => _ = CheckOnceAsync();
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

    internal static bool IsUnpackableArchive(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        if (UnpackableExtensions.Contains(ext)) return true;
        if (OldRarRegex.IsMatch(path) || SplitZipRegex.IsMatch(path) || NumericSplitRegex.IsMatch(path)) return true;
        return false;
    }

    internal static string ArchiveFolderBaseName(string path)
    {
        string name = Path.GetFileName(path) ?? "Archive";
        var m = PartRarRegex.Match(name);
        if (m.Success) return m.Groups["base"].Value;
        m = NumericSplitRegex.Match(name);
        if (m.Success) name = m.Groups["base"].Value;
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

    // Group key for multi-part archives in the same folder.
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
            int n = int.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture) + 2; // .rar is 1, .r00 is 2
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
        m = NumericSplitRegex.Match(name);
        if (m.Success)
        {
            int n = int.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture);
            return (Path.Combine(dir, m.Groups["base"].Value + "|numsplit"), n, n == 1);
        }
        return (fullPath, 1, true);
    }

    internal async Task CheckOnceAsync(CancellationToken cancel = default)
    {
        if (!client.Enabled) return;
        var settings = client.ReadSettings();
        if (settings.Unpack is not { Enabled: true }) return;
        if (!await gate.WaitAsync(0, cancel)) return;
        try
        {
            var list = await client.ListAllPagedAsync(cancel, allowRestart: false);
            if (list == null) return;
            var state = ReadState();

            // First time Unpack is enabled: record already-finished downloads without unpacking them.
            if (!state.Initialized)
            {
                state.Initialized = true;
                foreach (var it in list.Items.Where(i => i.Status == "complete"))
                {
                    state.Gids.Add(it.Gid);
                    foreach (string f in it.Files) state.Paths.Add(f);
                }
                WriteState(state);
                return;
            }

            // Build set of unfinished part keys so we wait while any part is still downloading.
            var unfinishedSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in list.Items.Where(i => i.Status is "active" or "waiting" or "paused"))
                foreach (string f in it.Files.Where(IsUnpackableArchive))
                    unfinishedSets.Add(ClassifyPart(f).SetKey);

            // Group all completed archive files by set key.
            var completedSets = new Dictionary<string, List<(DownloadItem Item, string Path, int Part, bool Primary)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in list.Items.Where(i => i.Status == "complete"))
            {
                foreach (string f in it.Files)
                {
                    if (!IsUnpackableArchive(f) || !File.Exists(f)) continue;
                    var (key, part, primary) = ClassifyPart(f);
                    if (!completedSets.TryGetValue(key, out var group))
                        completedSets[key] = group = [];
                    group.Add((it, f, part, primary));
                }
            }

            foreach (var (setKey, members) in completedSets)
            {
                if (unfinishedSets.Contains(setKey)) continue;
                if (members.All(m => state.Gids.Contains(m.Item.Gid) || state.Paths.Contains(m.Path))) continue;

                // Find primary part and verify continuity for multi-part sets.
                var primary = members.FirstOrDefault(m => m.Primary);
                bool missing = primary.Path == null;
                if (!missing && members.Count > 1)
                {
                    var parts = members.Select(m => m.Part).Distinct().OrderBy(x => x).ToArray();
                    if (setKey.EndsWith("|splitzip", StringComparison.Ordinal))
                    {
                        // .zip (0) + .z01 (1).. .zNN (N)
                        int max = parts[^1];
                        for (int p = 1; p <= max; p++) if (!parts.Contains(p)) { missing = true; break; }
                    }
                    else
                    {
                        for (int p = 1; p <= parts[^1]; p++) if (!parts.Contains(p)) { missing = true; break; }
                    }
                }
                if (missing)
                {
                    foreach (var m in members) Notes[m.Item.Gid] = "Parts missing";
                    continue;
                }

                // Unpack!
                foreach (var m in members) Notes[m.Item.Gid] = "Unpacking";
                string dest = UniqueFolderBeside(primary.Path);
                bool isTorrent = members.Any(m => m.Item.IsTorrent);
                string outcomeNote;
                bool succeeded = false;
                try
                {
                    await Task.Run(() =>
                    {
                        var topNames = Archive.List(primary.Path, "").Select(i => i.Name).ToArray();
                        Directory.CreateDirectory(dest);
                        Archive.ExtractTo(primary.Path, topNames, "", dest, Choice.Skip, null, cancel);
                    }, cancel);
                    succeeded = true;
                    outcomeNote = "Unpacked";
                }
                catch (ArchivePasswordException)
                {
                    outcomeNote = "Needs a password";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SharpSevenZip.Exceptions.SharpSevenZipException)
                {
                    outcomeNote = ex.Message;
                }

                foreach (var m in members)
                {
                    Notes[m.Item.Gid] = outcomeNote;
                    state.Gids.Add(m.Item.Gid);
                    state.Paths.Add(m.Path);
                }
                WriteState(state);

                // Recycle archive parts only after success, when Recycle is on, and never for torrents.
                if (succeeded && settings.Unpack.Recycle && !isTorrent)
                {
                    var toRecycle = members.Select(m => m.Path).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList();
                    if (toRecycle.Count > 0) RecycleParts(toRecycle);
                }
            }
        }
        finally
        {
            gate.Release();
        }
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
