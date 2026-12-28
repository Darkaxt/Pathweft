using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileExplorer;

// ARCS-01/02 (docs/ARCHIVE-SEARCH.md): the list of an archive's entries for the index service, from its headers alone.
// Unlike Archive.Read, which browses and edits and so refuses what it cannot represent, this keeps every entry it can
// name and says what is odd about it. zip and rar are read here (their own checksums, times and names); 7z by 7-Zip.

/// One entry as the archive stores it. Search: the path to search by, when it is not the stored one with backslashes.
/// Modified: a FILETIME, real UTC or (Local) the stored wall-clock time as it is.
internal sealed record ListedEntry(string Stored, string Search, bool Folder, long Size, long? Packed, string Algorithm, string Checksum, long? Modified, bool Local, string[] Flags);

/// Outcome: complete, partial, truncated, names_encrypted, unreadable or busy (index-service/PROTOCOL.md).
internal sealed record ArchiveList(string Outcome, IReadOnlyList<ListedEntry> Entries, long Skipped, string Error, long BytesRead);

internal readonly record struct ArchiveLimits(int Entries, long PathBytes, int Batch, int PathChars)
{
    internal static readonly ArchiveLimits Default = new(200_000, 64L << 20, 5_000, 32_767);
}

/// The archive is damaged or cut short; entries read before it are kept.
internal sealed class ArchiveDamagedException(string message) : Exception(message);
/// A later volume is not there: the list is partial, also when no entry could be read from the volumes that are.
sealed class ArchiveVolumeMissingException() : Exception("A later volume is missing.");
/// Names, and so the list, are encrypted.
sealed class ArchiveNamesEncryptedException() : Exception("The file names are encrypted.");
/// The service's limit was reached.
sealed class ArchiveFullException() : Exception("The archive has more entries than the index takes.");

internal static class ArchiveLister
{
    const long SevenZipHeader = 64L << 20; // 7-Zip holds the packed header in memory
    const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);

    /// Null when the archive is gone.
    internal static ArchiveList Read(string path, ArchiveLimits limits, CancellationToken token)
    {
        var sink = new ArchiveSink(limits);
        ArchiveSource source = null;
        ArchiveList End(string outcome, string error) => new(outcome, outcome is "complete" or "partial" or "truncated" ? sink.Entries : [], sink.Skipped, error, source?.BytesRead ?? 0);
        // Damaged: what was read before the damage stays searchable.
        ArchiveList Damaged(string why) => sink.Entries.Count > 0 ? End("partial", why) : End("unreadable", why);
        try
        {
            source = ArchiveSource.Open(path, token);
            string note = Format(source, path) switch
            {
                "7z" => SevenZip(source, sink),
                "rar" => RarHeaders.List(source, path, sink, token),
                _ => ZipDirectory.List(source, sink),
            };
            if (note != null) return Damaged(note);
            return sink.Skipped > 0 ? End("partial", sink.Skipped == 1 ? "1 entry without a usable name" : $"{sink.Skipped:N0} entries without a usable name") : End("complete", null);
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (ArchiveFullException error) { return End("truncated", error.Message); }
        catch (ArchiveNamesEncryptedException error) { return End("names_encrypted", error.Message); }
        catch (ArchiveVolumeMissingException error) { return End("partial", error.Message); }
        catch (ArchiveDamagedException error) { return Damaged(error.Message); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException) { return End("unreadable", "Windows does not let you read this archive."); }
        catch (IOException error)
        {
            bool open = error.HResult is SharingViolation or LockViolation;
            return End("busy", open ? "Another program has the archive open." : error.Message);
        }
        catch (OutOfMemoryException) { return End("unreadable", "Reading the list needs more memory than it may use."); }
        finally { source?.Dispose(); }
    }

    // By content: a .cbr is often a zip, and a renamed archive keeps its real format.
    static string Format(ArchiveSource source, string path)
    {
        var head = new byte[8];
        int read = source.ReadAt(0, head);
        if (read == 0) throw new ArchiveDamagedException("The file is empty.");
        if (read >= 6 && head.AsSpan(0, 6).SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C])) return "7z";
        if (read >= 6 && head.AsSpan(0, 6).SequenceEqual((ReadOnlySpan<byte>)[0x52, 0x61, 0x72, 0x21, 0x1A, 0x07])) return "rar";
        if (read >= 2 && head[0] == 'P' && head[1] == 'K') return "zip";
        string name = path.EndsWith(".001", StringComparison.Ordinal) ? path[..^4] : path;
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".7z" or ".cb7" => throw new ArchiveDamagedException("This is not a 7z archive."),
            ".rar" or ".cbr" => throw new ArchiveDamagedException("This is not a RAR archive."),
            _ => "zip", // data may stand in front of a zip
        };
    }

    // The start header says where the list lies; 7-Zip reads it (SevenZipList).
    static string SevenZip(ArchiveSource source, ArchiveSink sink)
    {
        var start = new byte[32];
        if (source.ReadAt(0, start) < 32) throw new ArchiveDamagedException("The archive is cut short.");
        long offset = BitConverter.ToInt64(start, 12), size = BitConverter.ToInt64(start, 20);
        if (offset < 0 || size < 0) throw new ArchiveDamagedException("The archive's list is damaged.");
        if (size == 0) return null; // an empty archive
        if (size > SevenZipHeader) throw new ArchiveDamagedException("The archive's list is too large to read.");
        if (offset > source.Length - 32 - size) throw source.EndMissing("The archive is cut short.");
        if (Archive.HidesNames(source)) throw new ArchiveNamesEncryptedException();
        return SevenZipList.Read(source, sink);
    }
}

/// Collects entries, cleans their paths for searching and sets the flags. Nothing here becomes a path on disk.
sealed class ArchiveSink(ArchiveLimits limits)
{
    internal readonly List<ListedEntry> Entries = new();
    internal long Skipped;
    /// Asked for one volume alone: the names of what begins before it or goes on after it.
    internal HashSet<string> Split;
    long pathBytes;
    readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

    internal void Add(string stored, bool folder, long size, long? packed, uint? crc, byte[] blake, long? modified, bool local, bool encrypted, bool link)
    {
        stored = Text(stored);
        bool unsafePath = false, changed = false;
        var parts = new List<string>();
        if (stored.Length > 0 && stored[0] is '/' or '\\') unsafePath = true;
        foreach (string part in stored.Split('/', '\\'))
        {
            if (part.Length == 0) continue;
            if (part == ".") { changed = true; continue; }
            if (part == "..") { unsafePath = changed = true; continue; } // never searched for as a way out of the archive
            if (part.Contains(':')) { unsafePath = changed = true; parts.Add(part.Replace(':', '_')); continue; }
            if (Archive.Unusable(part)) unsafePath = true; // a device, or a name Windows cannot store: the pane refuses it too
            parts.Add(part);
        }
        if (parts.Count == 0) { if (stored is not ("." or "./" or "/")) Skipped++; return; }
        string search = string.Join('\\', parts);
        if (stored.Length > limits.PathChars || search.Length > limits.PathChars) { Skipped++; return; }
        long bytes = Encoding.UTF8.GetByteCount(stored) + (changed ? Encoding.UTF8.GetByteCount(search) : 0);
        if (Entries.Count >= limits.Entries || pathBytes + bytes > limits.PathBytes) throw new ArchiveFullException();
        pathBytes += bytes;
        var flags = new List<string>(4);
        if (encrypted) flags.Add("encrypted");
        if (link) flags.Add("link");
        if (unsafePath) flags.Add("unsafe");
        if (!seen.Add(search)) flags.Add("duplicate");
        string algorithm = null, checksum = null;
        if (!folder && blake != null) (algorithm, checksum) = ("blake2sp", Convert.ToHexString(blake).ToLowerInvariant());
        else if (!folder && crc is { } value) (algorithm, checksum) = ("crc32", value.ToString("x8"));
        Entries.Add(new(stored, changed ? search : null, folder, folder ? 0 : Math.Max(0, size), folder ? null : packed, algorithm, checksum, modified, local && modified != null, flags.ToArray()));
    }

    // NUL ends a name for the service, and half a surrogate pair cannot be sent.
    static string Text(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        char[] text = null;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsHighSurrogate(c) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1])) { i++; continue; }
            if (c == 0 || char.IsSurrogate(c)) (text ??= name.ToCharArray())[i] = '\uFFFD';
        }
        return text == null ? name : new string(text);
    }

    // A zip or RAR 4 time: the wall clock where it was packed, in two-second steps. None when it is not a date.
    internal static long? DosTime(uint time, int addSeconds = 0, long ticks = 0)
    {
        if (time == 0) return null;
        try
        {
            return new DateTime(1980 + (int)(time >> 25), (int)(time >> 21 & 15), (int)(time >> 16 & 31), (int)(time >> 11 & 31), (int)(time >> 5 & 63), (int)(time & 31) * 2, DateTimeKind.Utc)
                .AddSeconds(addSeconds).AddTicks(ticks).ToFileTimeUtc();
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }
    internal static long? UnixTime(long seconds, long ticks = 0)
    {
        try { return DateTime.UnixEpoch.AddSeconds(seconds).AddTicks(ticks).ToFileTimeUtc() is var time && time > 0 ? time : null; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    static readonly Lazy<Encoding> oem = new(() =>
    {
        try { return CodePagesEncodingProvider.Instance.GetEncoding((int)GetOEMCP()) ?? Encoding.UTF8; }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return Encoding.UTF8; }
    });
    /// The code page old zip and RAR names are in, as 7-Zip takes them.
    internal static Encoding Oem => oem.Value;
    [DllImport("kernel32.dll")] static extern uint GetOEMCP();
}

/// The archive's bytes: one file, or the parts of a split one (.001, .002 …) as one. Shared with every other program,
/// read only where asked. A failed read is kept, since 7-Zip's library does not pass it on.
internal sealed class ArchiveSource : Stream
{
    readonly List<(FileStream File, long Start)> parts = new();
    readonly CancellationToken token;
    long length, position;
    bool split;
    Stream over;
    Exception failure;
    internal long BytesRead { get; private set; }

    ArchiveSource(CancellationToken token) => this.token = token;
    /// A stream the caller keeps, and nothing else.
    internal static ArchiveSource Over(Stream stream, CancellationToken token) => new(token) { over = stream, length = stream.Length };
    internal static ArchiveSource Open(string path, CancellationToken token)
    {
        var source = new ArchiveSource(token);
        try
        {
            source.Append(path);
            if (source.split = path.EndsWith(".001", StringComparison.Ordinal))
                for (int i = 2; i < 10_000; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string next = path[..^3] + i.ToString("000");
                    if (!File.Exists(next)) break;
                    source.Append(next);
                }
            return source;
        }
        catch { source.Dispose(); throw; }
    }
    void Append(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.RandomAccess);
        parts.Add((file, length)); length += file.Length;
    }

    /// Why the archive's end is not where it should be. A split set whose last part is as long as the first (or is the
    /// first) goes on in a part that is not there; any other file is cut short.
    internal Exception EndMissing(string cut) =>
        split && (parts.Count == 1 || length - parts[^1].Start == parts[1].Start) ? new ArchiveVolumeMissingException() : new ArchiveDamagedException(cut);

    internal void Check() => token.ThrowIfCancellationRequested();
    internal void Rethrow()
    {
        token.ThrowIfCancellationRequested();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }
    /// As many bytes as there are, up to the buffer's length.
    internal int ReadAt(long at, Span<byte> buffer)
    {
        position = at;
        int total = 0;
        while (total < buffer.Length && Read(buffer[total..]) is var read and > 0) total += read;
        return total;
    }
    public override int Read(Span<byte> buffer)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (buffer.Length == 0 || position < 0 || position >= length) return 0;
            if (over != null)
            {
                over.Position = position;
                int got = over.Read(buffer);
                position += got; BytesRead += got;
                return got;
            }
            int index = parts.Count - 1;
            while (parts[index].Start > position) index--;
            var (file, start) = parts[index];
            long end = index + 1 < parts.Count ? parts[index + 1].Start : length;
            int wanted = (int)Math.Min(buffer.Length, end - position);
            int read = RandomAccess.Read(file.SafeFileHandle, buffer[..wanted], position - start);
            position += read; BytesRead += read;
            return read;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { failure ??= error; throw; }
    }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override long Seek(long offset, SeekOrigin origin) => position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => position + offset, _ => length + offset };
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => position; set => position = value; }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) foreach (var (file, _) in parts) file.Dispose(); base.Dispose(disposing); }
}

/// A moving window over the source: headers next to each other cost one read.
sealed class HeaderWindow(ArchiveSource source, int size)
{
    byte[] buffer = new byte[size];
    long start; int filled;
    /// `count` bytes at `at`; an archive that ends before them is damaged.
    internal ReadOnlySpan<byte> At(long at, int count)
    {
        if (at < 0 || count < 0 || at > source.Length - count) throw new ArchiveDamagedException("The archive ends in the middle of its list.");
        if (at < start || at + count > start + filled)
        {
            source.Check();
            if (count > buffer.Length) buffer = new byte[count];
            filled = 0; start = at;
            filled = source.ReadAt(at, buffer.AsSpan(0, Math.Max(count, size))); // one long header must not make every later read as long
            if (filled < count) throw new ArchiveDamagedException("The archive ends in the middle of its list.");
        }
        return buffer.AsSpan((int)(at - start), count);
    }
}
