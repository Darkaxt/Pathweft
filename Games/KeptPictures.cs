// GAME-12a, GAME-12c (docs/GAMES-PICTURES.md, "One state"): the pictures read once, in memory and on disk. "None" is an answer too.
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace FileExplorer.Games;

internal static class KeptPictures
{
    /// Goes up when a reader finds more than before: older answers are then not found any more.
    const int Readers = 1;
    const int Magic = 0x50475750, MostTracks = 100, MostPicture = 2 << 20;
    const long MostOnDisk = 256L << 20, Cluster = 4096;

    /// Everything below, on disk too: an answer is written only while the number it was asked with is still the same.
    static readonly object gate = new();
    static readonly PictureCache memory = new(64L << 20);
    /// One kind's answers since it was cleared last. Name begins the names of its files, and a file on disk says which one is valid:
    /// with another state everything before is gone at once, also a file that could not be deleted.
    sealed class State(int number, string name) { internal readonly int Number = number; internal readonly string Name = name; internal bool OnDisk; }
    static State games, switches;
    static long onDisk = -1;
    static bool gamesStay, switchesStay;
    /// The last Clear could not reach the disk: what lies there would be found again after a restart. Clear may be asked again.
    internal static bool NotCleared => Volatile.Read(ref gamesStay) || Volatile.Read(ref switchesStay);

    /// A file has a new picture. Raised on any thread.
    internal static event Action<string> Arrived;
    /// All of one kind are forgotten (true: Switch). Raised on any thread.
    internal static event Action<bool> Cleared;
    /// What is on disk became more or less. Raised on any thread.
    internal static event Action Changed;

    internal static string Folder => Path.Combine(DataFolder.Cache, "game-pictures");
    internal static int Number(bool ofSwitch) => Now(ofSwitch).Number;
    static State Now(bool ofSwitch)
    {
        if (Volatile.Read(ref ofSwitch ? ref switches : ref games) is { } known) return known;
        lock (gate) return (ofSwitch ? ref switches : ref games) ??= Saved(ofSwitch, 1);
    }
    static string StateFile(bool ofSwitch) => Path.Combine(Folder, ofSwitch ? "switch.state" : "games.state");
    /// Beside a state file that could not be removed: what it names was cleared.
    static string GoneFile(string name) => Path.Combine(Folder, name + ".gone");
    static State Fresh(bool ofSwitch, int number) => new(number, (ofSwitch ? "s" : "g") + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant());
    static State Saved(bool ofSwitch, int number)
    {
        try
        {
            string name = File.ReadAllText(StateFile(ofSwitch));
            if (name.Length == 9 && name[0] == (ofSwitch ? 's' : 'g') && name[1..].All(char.IsAsciiHexDigitLower) && !File.Exists(GoneFile(name))) return new(number, name) { OnDisk = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Fresh(ofSwitch, number);
    }

    /// A file as it is now, and the state its answer will belong to.
    /// File: where its answer is on disk; null: nowhere.
    internal sealed record Question(string Path, string Key, bool Switch, int Number, string File);
    internal static Question Ask(string path, DateTime modified, long size, GameOrigin origin)
    {
        bool ofSwitch = GameFiles.IsSwitch(path);
        string key = $"{path.ToUpperInvariant()}|{modified.Ticks}|{size}", kept = ofSwitch ? $"{key}|{SwitchKeyFile.Version}" : key;
        var state = Now(ofSwitch); // after the key file was asked: a new one forgets what was before
        return new(path, key, ofSwitch, state.Number, origin.Keeps() ? FileOf(state, kept) : null);
    }

    /// Null: not known.
    internal static GameImages Get(Question question)
    {
        if (Number(question.Switch) != question.Number) return null;
        if (memory.Get(question.Key) is { } known)
        {
            if (TrackStamp.AllHold(known.Tracks, question.Path)) return known;
            memory.Remove(key => key == question.Key);
        }
        if (question.File == null) return null;
        var kept = Load(question.File);
        if (kept == null || !TrackStamp.AllHold(kept.Tracks, question.Path)) return null;
        lock (gate)
        {
            if (Number(question.Switch) != question.Number) return null;
            memory.Add(question.Key, kept);
        }
        return kept;
    }

    /// False: it was cleared meanwhile, and the answer may not be shown either.
    internal static bool Keep(Question question, GameImages images)
    {
        byte[] data = question.File != null ? Pack(images) : null;
        lock (gate)
        {
            if (Number(question.Switch) != question.Number) return false;
            memory.Add(question.Key, images);
            if (data != null) Store(question, data);
        }
        if (data != null) Changed?.Invoke();
        return true;
    }
    internal static void Tell(string path) => Arrived?.Invoke(path);

    /// Both kinds unless one is named. quiet: the lists are not told (checks).
    internal static void Clear(bool? switches = null, bool quiet = false)
    {
        foreach (bool kind in switches is { } one ? [one] : new[] { false, true })
        {
            List<FileInfo> old; bool holds = true;
            lock (gate)
            {
                var before = Now(kind); var next = Fresh(kind, before.Number + 1);
                memory.Remove(key => GameFiles.IsSwitch(key[..key.IndexOf('|')]) == kind);
                old = [.. Files().Where(f => f.Name[0] == next.Name[0])];
                Delete(new(StateFile(kind)));
                if (!File.Exists(StateFile(kind))) Unmark(kind);
                // in use: it cannot be rewritten either, and must not name the old answers after a restart. A file of its own says so, which nobody holds
                else foreach (string name in old.Where(f => f.Name.Length > 9).Select(f => f.Name[..9]).Append(before.Name).Distinct()) holds &= Mark(name);
                Volatile.Write(ref kind ? ref KeptPictures.switches : ref games, next);
            }
            // from here on nobody finds the old files; removing them may take its time. A Clear after this one has others
            foreach (var file in old) Delete(file);
            Volatile.Write(ref kind ? ref switchesStay : ref gamesStay, !holds && old.Any(f => File.Exists(f.FullName)));
            lock (gate) onDisk = -1;
            if (!quiet) Cleared?.Invoke(kind);
        }
        Changed?.Invoke();
    }

    internal static (int Count, long Bytes) OnDisk()
    {
        string g = Now(false).Name, s = Now(true).Name;
        var files = Files().Where(f => f.Extension == "" && (f.Name.StartsWith(g, StringComparison.Ordinal) || f.Name.StartsWith(s, StringComparison.Ordinal))).ToList();
        return (files.Count, files.Sum(Taken));
    }

    static string FileOf(State state, string key)
    {
        // the name tells nothing of the file it belongs to
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Readers}|{key}"));
        return Path.Combine(Folder, state.Name + "-" + Convert.ToHexString(hash, 0, 20).ToLowerInvariant());
    }
    /// All answers, also those of an earlier state.
    static IEnumerable<FileInfo> Files()
    {
        try { var folder = new DirectoryInfo(Folder); return folder.Exists ? folder.GetFiles().Where(f => f.Extension is not (".state" or ".gone")) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
    static long Taken(FileInfo file) => (file.Length + Cluster - 1) / Cluster * Cluster;
    static void Delete(FileInfo file)
    {
        try { file.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static bool Remember(bool ofSwitch, State state)
    {
        try { File.WriteAllText(StateFile(ofSwitch), state.Name); Unmark(ofSwitch); Volatile.Write(ref ofSwitch ? ref switchesStay : ref gamesStay, false); return state.OnDisk = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    static bool Mark(string name)
    {
        try { File.WriteAllBytes(GoneFile(name), []); return true; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return File.Exists(GoneFile(name)); }
    }
    /// The state file names none of them any more.
    static void Unmark(bool ofSwitch)
    {
        try { foreach (string file in Directory.GetFiles(Folder, (ofSwitch ? "s" : "g") + "*.gone")) Delete(new(file)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// A full or damaged store never stops a list: the picture is then read again another time.
    static void Store(Question question, byte[] data)
    {
        string path = question.File, fresh = path + ".new";
        try
        {
            Directory.CreateDirectory(Folder);
            var state = Now(question.Switch);
            if (!state.OnDisk && !Remember(question.Switch, state)) return;
            if (onDisk < 0) onDisk = Files().Sum(Taken);
            File.WriteAllBytes(fresh, data);
            File.Move(fresh, path, overwrite: true);
            onDisk += (data.Length + Cluster - 1) / Cluster * Cluster;
            if (onDisk <= MostOnDisk) return;
            var files = Files().OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long left = files.Sum(Taken);
            for (int i = files.Count - 1; i >= 0 && left > MostOnDisk / 4 * 3; i--) { left -= Taken(files[i]); Delete(files[i]); }
            onDisk = left;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Delete(new(fresh)); }
    }

    static byte[] Pack(GameImages images)
    {
        using var bytes = new MemoryStream();
        using (var to = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true))
        {
            to.Write(Magic); to.Write(images.Tracks.Count);
            foreach (var track in images.Tracks) { to.Write(track.Name); to.Write(track.Size); to.Write(track.Ticks); }
            foreach (var picture in new[] { images.Icon, images.Banner })
            {
                byte[] png = Png(picture);
                to.Write(png.Length); to.Write(png);
            }
        }
        return bytes.ToArray();
    }
    static byte[] Png(BitmapSource picture)
    {
        if (picture == null) return [];
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using var png = new MemoryStream(); encoder.Save(png);
        return png.ToArray();
    }

    static GameImages Load(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MostPicture * 2L + (1 << 20)) return null;
            using var from = new BinaryReader(new MemoryStream(File.ReadAllBytes(path), false), Encoding.UTF8);
            if (from.ReadInt32() != Magic) return null;
            int count = from.ReadInt32();
            if (count is < 0 or > MostTracks) return null;
            var tracks = new TrackStamp[count];
            for (int i = 0; i < tracks.Length; i++) tracks[i] = new(from.ReadString(), from.ReadInt64(), from.ReadInt64());
            BitmapSource Picture()
            {
                int length = from.ReadInt32();
                if (length is < 0 or > MostPicture) throw new InvalidDataException();
                return length == 0 ? null : GamePictures.Bitmap(new(0, 0, from.ReadBytes(length))) ?? throw new InvalidDataException();
            }
            var images = new GameImages(Picture(), Picture()) { Tracks = tracks };
            // the least used go first; a day is exact enough
            if (DateTime.UtcNow - file.LastWriteTimeUtc > TimeSpan.FromDays(1)) file.LastWriteTimeUtc = DateTime.UtcNow;
            return images;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException) { return null; }
    }

#if DEBUG
    /// As after a restart; pictures handed out before stay valid.
    internal static void ForgetMemoryForVerification()
    {
        lock (gate) { memory.Remove(_ => true); games = Saved(false, Number(false)); switches = Saved(true, Number(true)); }
        gamesStay = switchesStay = false;
        SwitchKeyFile.Forget();
    }
    internal static string[] FilesForVerification => [.. Files().Select(f => f.FullName)];
#endif
}
