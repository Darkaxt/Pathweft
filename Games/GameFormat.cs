// GAME-01, GAME-07 (docs/GAMES.md): what every reader of a game format gets and gives back.
// The readers are ported from rom-properties (https://github.com/GerbilSoft/rom-properties, v2.9, GPL-2.0).
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileExplorer.Games;

/// Pixels as WPF wants them: blue, green, red, alpha (straight), rows from the top.
internal sealed record GamePicture(int Width, int Height, byte[] Bgra);

/// Only what the file itself says. Rows are shown in this order; an empty value is left out by the page.
internal sealed record GameInfo(string Console, string Title = null)
{
    internal List<(string Name, string Value)> Rows { get; } = [];
    internal GamePicture Icon { get; init; }
    internal GamePicture Banner { get; init; }
    /// What an encrypted file hides stays hidden; the page says so.
    internal bool Encrypted { get; init; }
    internal GameInfo With(string name, string value) { if (!string.IsNullOrWhiteSpace(value)) Rows.Add((name, value.Trim())); return this; }
}

/// A part of a file, or of what a container holds, by position. Never throws for a position or size the file only promises.
internal abstract class GameBytes
{
    internal abstract long Length { get; }
    /// How many bytes were there; 0 outside the file.
    internal abstract int Read(long at, Span<byte> into);

    /// Exactly count bytes, or null.
    internal byte[] Take(long at, int count)
    {
        if (at < 0 || count < 0 || count > MostAtOnce || at > Length - count) return null;
        var data = new byte[count];
        return Read(at, data) == count ? data : null;
    }
    internal const int MostAtOnce = 4 << 20;
    /// The disc in this file, once DiscImages has opened it: the readers asked one after another share it.
    internal GameBytes Disc;
    /// Only the start of a game that is longer: what is missing says nothing about the game.
    internal bool StartOnly;
    /// The disc's sector this file starts with, when a sheet states it; -1: not known. Places inside the disc count from the disc's start.
    internal long FirstSector = -1;
    /// The data track that holds a sector of the disc, other than this one, when a sheet names it; its FirstSector is set. Reads count with this file's.
    internal Func<long, GameBytes> TrackAt;

    /// A picture, or another part the card can do without: over the reading budget, damaged or a reader's slip, it alone is missing.
    internal static T Optional<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (Exception ex) when (OnlyThisPart(ex)) { return null; }
    }
    /// Not when the file is gone or in use, the user moved on or memory ran out (GAME-07).
    internal static bool OnlyThisPart(Exception ex) => ex is EndOfStreamException or not (OperationCanceledException or IOException or UnauthorizedAccessException or OutOfMemoryException);

    /// A window on this one: a partition, a file of a disc image.
    internal GameBytes Part(long at, long length) => new Window(this, at, Math.Clamp(length, 0, Math.Max(0, Length - at)));

    sealed class Window(GameBytes whole, long start, long length) : GameBytes
    {
        internal override long Length => length;
        internal override int Read(long at, Span<byte> into)
        {
            if (start < 0 || at < 0 || at >= length) return 0;
            return whole.Read(start + at, into[..(int)Math.Min(into.Length, length - at)]);
        }
    }
}

/// A stream with a budget: one file never costs more than 16 MB of reading, the other tracks of its sheet included.
/// with: the file whose budget this one shares; spent: what its sheet cost already.
internal sealed class GameStream(Stream stream, CancellationToken cancel, GameStream with = null, long spent = 0) : GameBytes
{
    internal const long Budget = 16 << 20;
    sealed class Purse { internal long Left = Budget; }
    readonly Purse purse = with?.purse ?? new Purse { Left = Budget - spent };
    internal long Left => purse.Left;
    internal long Used => Budget - purse.Left;
    internal override long Length { get; } = stream.Length;
    internal override int Read(long at, Span<byte> into)
    {
        cancel.ThrowIfCancellationRequested();
        if (at < 0 || at >= Length || into.IsEmpty) return 0;
        if (into.Length > purse.Left) throw new InvalidDataException("This game file asks for too much reading.");
        stream.Position = at;
        int got = stream.ReadAtLeast(into, into.Length, throwOnEndOfStream: false);
        purse.Left -= got;
        return got;
    }
}

internal interface IGameFormat
{
    /// With the dot, lower case.
    string[] Extensions { get; }
    /// Null when the content is not this format (also for a file that only has the extension). A damaged file: null or what is certain.
    /// May throw InvalidDataException; nothing else.
    GameInfo Read(GameBytes file, string name);
}

internal static class GameText
{
    // From the provider itself: whether it is registered yet depends on who came first.
    internal static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932), Western = CodePagesEncodingProvider.Instance.GetEncoding(1252);

    /// Up to the first zero, without control characters, trimmed; null when nothing is left.
    internal static string Clean(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        string text = encoding.GetString(bytes);
        int end = text.IndexOf('\0');
        if (end >= 0) text = text[..end];
        text = new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return text.Length == 0 ? null : text;
    }
    /// The byte a cartridge counts its releases with: 0 is the first one, most games never had another.
    internal static string Revision(int number) => number == 0 ? "Original release" : $"Revision {number}";
    /// A title for each language, as the file has them. Many games repeat one title in every place, whatever they speak, so the
    /// languages are named only when each title differs from the others.
    internal static string TitleLanguages(string[] names, Func<int, string> title)
    {
        var filled = Enumerable.Range(0, names.Length).Select(i => (Name: names[i], Title: title(i))).Where(x => x.Title != null).ToList();
        return filled.Count > 0 && filled.Select(x => x.Title).Distinct().Count() == filled.Count ? string.Join(", ", filled.Select(x => x.Name)) : null;
    }
    internal static string Ascii(ReadOnlySpan<byte> bytes) => Clean(bytes, Western);
    internal static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    internal static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    internal static ulong U64(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
    internal static ushort U16Big(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16BigEndian(b[at..]);
    internal static uint U32Big(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b[at..]);
    internal static ulong U64Big(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt64BigEndian(b[at..]);
}
