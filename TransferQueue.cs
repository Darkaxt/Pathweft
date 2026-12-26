using System.IO;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

/// TRANSFER-21..24 (docs/TRANSFERS.md): what an ordinary copy or move was asked to do and which files arrived, kept
/// in one small file while it waits and runs. The first line is the request; then, tab separated,
/// "part  source  stamp  output  volume  id" for a file being written, "arrived  source  target  stamps of both" once it is
/// complete (the later line about a source counts), "name  source  copy" for "x - Copy" and "emptied  folder" for a moved folder.
/// The file is held open for as long as its transfer (or its offer) lives, so a second Pathweft leaves it alone.
internal sealed class TransferRecord
{
    internal sealed record Request(List<string> Sources, string Destination, bool Move, bool Verify, Dictionary<string, string> Names, DateTime When);
    sealed record Part(long Stamp, string To, uint Volume, ulong Id);
    sealed record Arrival(string To, long From, long Stamp);

    static string Folder => Path.Combine(DataFolder.Bulk, "transfer-queue");

    readonly string file;
    readonly object gate = new();
    // all by source
    readonly Dictionary<string, Arrival> arrived = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Part> parts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> copies = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> emptied = new(StringComparer.OrdinalIgnoreCase);
    FileStream stream;
    StreamWriter writer;
    bool ended, continues;
    internal Request Asked { get; private set; }
    internal int ArrivedFiles { get { lock (gate) return arrived.Count; } }

    TransferRecord(string file) => this.file = file;

    internal static TransferRecord For(Job job) => new(Path.Combine(Folder, $"{Guid.NewGuid():N}.txt"))
    { Asked = new(job.Sources, job.Destination, job.IsMove, job.Verify, job.Names?.ToDictionary(n => n.Key, n => n.Value), DateTime.UtcNow) };

    /// On the transfer's worker or a pool thread, never the window's. A record that cannot be written is given up.
    internal void Open()
    {
        lock (gate)
        {
            if (stream != null || ended) return;
            try
            {
                Directory.CreateDirectory(Folder);
                stream = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(JsonSerializer.Serialize(Asked));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GiveUp(); }
        }
    }

    /// The transfers that no running Pathweft owns, oldest first. Each stays held by this one.
    internal static List<TransferRecord> Left()
    {
        var left = new List<TransferRecord>();
        string[] files;
        try { files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.txt") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return left; }
        foreach (var file in files)
        {
            var record = new TransferRecord(file) { continues = true };
            try { record.stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // another Pathweft's
            try
            {
                if (record.Read()) left.Add(record);
                else record.End(); // cut off before its first line was whole: nothing had been copied
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                record.Close(); // keep the record for the next scan
            }
        }
        return left.OrderBy(r => r.Asked.When).ToList();
    }

    bool Read()
    {
        using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true))
        {
            try { Asked = JsonSerializer.Deserialize<Request>(reader.ReadLine() ?? ""); }
            catch (JsonException) { return false; }
            if (Asked?.Sources is not { Count: > 0 } || string.IsNullOrEmpty(Asked.Destination)) return false;
            while (reader.ReadLine() is { } line) Take(line.Split('\t'));
        }
        stream.Seek(0, SeekOrigin.End);
        writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
#if DEBUG
        BeforeRecoveryAppendForVerification?.Invoke();
#endif
        writer.WriteLine(); // ends a line that was cut off
        return true;
    }

    void Take(string[] line)
    {
        if (line is ["arrived", var source, var to, var a, var b] && long.TryParse(a, out var from) && long.TryParse(b, out var stamp))
        { arrived[source] = new(to, from, stamp); parts.Remove(source); }
        else if (line is ["part", var writing, var c, var output, var v, var i] && long.TryParse(c, out var was) && uint.TryParse(v, out var volume) && ulong.TryParse(i, out var id))
        { parts[writing] = new(was, output, volume, id); arrived.Remove(writing); }
        else if (line is ["name", var original, var copy]) copies[original] = copy;
        else if (line is ["emptied", var folder]) emptied.Add(folder);
    }

    void Note(params string[] line)
    {
        lock (gate)
        {
            Take(line);
            if (writer == null) return;
            try { writer.WriteLine(string.Join('\t', line)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GiveUp(); }
        }
    }

    internal void Writing(string source, TransferFile.Stamp from, string output, TransferFile.Stamp made)
        => Note("part", source, $"{Ferry.StampOf(from)}", output, $"{made.Volume}", $"{made.Id}");
    internal void Arrived(string source, long from, string target, long stamp) => Note("arrived", source, target, $"{from}", $"{stamp}");
    internal void Named(string source, string copy) => Note("name", source, copy);
    internal void Emptied(string folder) => Note("emptied", folder);

    internal string CopyOf(string source) { lock (gate) return continues ? copies.GetValueOrDefault(source) : null; }

    /// This file arrived in an earlier run, and neither side has changed since.
    internal (string Path, long Stamp)? Delivered(string source, TransferFile.Stamp now)
    {
        Arrival then;
        lock (gate) if (!continues || !arrived.TryGetValue(source, out then)) return null;
        return then.Stamp != 0 && then.From == Ferry.StampOf(now) && Ferry.Stamp(then.To) == then.Stamp
            ? (then.To, then.Stamp) : null;
    }

    /// An item of a move that is no longer at its source because an earlier run took it, not because its drive is away.
    internal bool Took(string source)
    {
        Arrival then;
        lock (gate)
        {
            if (!continues || !Asked.Move) return false;
            if (!arrived.TryGetValue(source, out then) && !emptied.Contains(source)) return false;
        }
        return Directory.Exists(Path.GetPathRoot(source)) && (then == null || then.Stamp != 0 && Ferry.Stamp(then.To) == then.Stamp);
    }

    /// Removes what an earlier run was still writing: only the very file it made, and only while its source is there as
    /// it was. One that can't be looked at now (its drive is away) stays noted for the next try.
    internal void ClearParts()
    {
        List<KeyValuePair<string, Part>> old;
        lock (gate) { if (!continues) return; old = parts.ToList(); }
        foreach (var (source, part) in old)
            try
            {
                if (!File.Exists(part.To) || Ferry.Stamp(source) != part.Stamp) continue;
                var now = TransferFile.Inspect(part.To);
                if (now.Volume == part.Volume && now.Id == part.Id) TransferFile.RemoveIncompleteCopy(part.To, now);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // stays, and is asked about like any existing file
    }

    /// The job that continues it writes on in the same record.
    internal void Resume() { lock (gate) continues = true; }

    /// The offer was declined.
    internal void Dismiss() { ClearParts(); End(); }
    internal void End() { lock (gate) GiveUp(); }

    void GiveUp()
    {
        if (!Close()) return;
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    bool Close()
    {
        ended = true;
        var held = stream;
        writer = null; stream = null;
        if (held == null) return false;
        try { held.Dispose(); } catch (IOException) { }
        return true;
    }

#if DEBUG
    internal static Action BeforeRecoveryAppendForVerification;
    /// As a crash leaves it: the file stays, held by nobody.
    internal void AbandonForVerification() { lock (gate) { ended = true; var held = stream; writer = null; stream = null; held?.Dispose(); } }
    internal static string[] FilesForVerification => Directory.Exists(Folder) ? Directory.GetFiles(Folder) : [];
#endif
}
