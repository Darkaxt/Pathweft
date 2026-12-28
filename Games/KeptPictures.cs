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
    static int games = 1, switches = 1;
    static long onDisk = -1;

    /// A file has a new picture. Raised on any thread.
    internal static event Action<string> Arrived;
    /// All of one kind are forgotten (true: Switch). Raised on any thread.
    internal static event Action<bool> Cleared;

    internal static string Folder => Path.Combine(DataFolder.Cache, "game-pictures");
    internal static int Number(bool ofSwitch) => ofSwitch ? Volatile.Read(ref switches) : Volatile.Read(ref games);

    /// A file as it is now, and the state its answer will belong to.
    internal sealed record Question(string Path, string Key, bool Switch, int Number, bool OnDisk);
    internal static Question Ask(string path, DateTime modified, long size, GameOrigin origin)
    {
        bool ofSwitch = GameFiles.IsSwitch(path);
        return new(path, $"{path.ToUpperInvariant()}|{modified.Ticks}|{size}", ofSwitch, Number(ofSwitch), origin.Keeps());
    }

    /// Null: not known.
    internal static GameImages Get(Question question)
    {
        if (memory.Get(question.Key) is { } known)
        {
            if (TrackStamp.AllHold(known.Tracks, question.Path)) return known;
            memory.Remove(key => key == question.Key);
        }
        if (!question.OnDisk) return null;
        var kept = Load(FileOf(question));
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
        byte[] data = question.OnDisk ? Pack(images) : null;
        lock (gate)
        {
            if (Number(question.Switch) != question.Number) return false;
            memory.Add(question.Key, images);
            if (data != null) Store(FileOf(question), data);
        }
        return true;
    }
    internal static void Tell(string path) => Arrived?.Invoke(path);

    /// Both kinds unless one is named. quiet: the lists are not told (checks).
    internal static void Clear(bool? switches = null, bool quiet = false)
    {
        foreach (bool kind in switches is { } one ? [one] : new[] { false, true })
        {
            lock (gate)
            {
                if (kind) KeptPictures.switches++; else games++;
                memory.Remove(key => GameFiles.IsSwitch(key[..key.IndexOf('|')]) == kind);
                foreach (var file in Files(kind ? "s*" : "g*")) Delete(file);
                onDisk = -1;
            }
            if (!quiet) Cleared?.Invoke(kind);
        }
    }

    internal static (int Count, long Bytes) OnDisk()
    {
        var files = Files("*").ToList();
        return (files.Count, files.Sum(Taken));
    }

    static string FileOf(Question q)
    {
        // the name tells nothing of the file it belongs to
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Readers}|{q.Key}"));
        return Path.Combine(Folder, (q.Switch ? "s" : "g") + Convert.ToHexString(hash, 0, 20).ToLowerInvariant());
    }
    static IEnumerable<FileInfo> Files(string pattern)
    {
        try { var folder = new DirectoryInfo(Folder); return folder.Exists ? folder.GetFiles(pattern) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
    static long Taken(FileInfo file) => (file.Length + Cluster - 1) / Cluster * Cluster;
    static void Delete(FileInfo file)
    {
        try { file.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// A full or damaged store never stops a list: the picture is then read again another time.
    static void Store(string path, byte[] data)
    {
        string fresh = path + ".new";
        try
        {
            Directory.CreateDirectory(Folder);
            if (onDisk < 0) onDisk = OnDisk().Bytes;
            File.WriteAllBytes(fresh, data);
            File.Move(fresh, path, overwrite: true);
            onDisk += (data.Length + Cluster - 1) / Cluster * Cluster;
            if (onDisk <= MostOnDisk) return;
            var files = Files("*").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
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
    /// As after a restart.
    internal static void ForgetMemoryForVerification() => memory.Remove(_ => true);
#endif
}
