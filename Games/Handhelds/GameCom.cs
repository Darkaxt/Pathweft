// GAME-15, GAME-07 (docs/GAMES-PICTURES.md): Tiger game.com cartridges (.tgc, .bin).
// Ported from rom-properties v2.9 (Handheld/GameCom.cpp, gcom_structs.h).
using System.Numerics;

namespace FileExplorer.Games;

internal sealed class GameCom : IGameFormat
{
    const int Side = 64, HasIcon = 2, IconPacked = 8;
    /// Icons are cut out of banks of 256 x 256 pixels with 2 bits each; packed ones count in smaller banks.
    const int Bank = 0x4000, PackedBank = 0x2000, BankLine = 64;

    public string[] Extensions { get; } = [".tgc", ".bin"];

    public GameInfo Read(GameBytes file, string name)
    {
        byte[] header = Header(file, 0x40000) ?? Header(file, 0);
        if (header is null) return null;
        var icon = (header[4] & HasIcon) == 0 ? null : GameBytes.Optional(() => (header[4] & IconPacked) != 0 ? Packed(file, header) : Plain(file, header));
        return new GameInfo("Tiger game.com", GameText.Ascii(header.AsSpan(0x11, 9))) { Icon = icon }
            .With("Game ID", $"0x{GameText.U16(header, 0x1A):X4}");
    }

    static byte[] Header(GameBytes file, long at) => file?.Take(at, 32) is { } header && header.AsSpan(5, 9).SequenceEqual("TigerDMGC"u8) ? header : null;

    /// Where a bank starts; -1: nowhere. Dumps are often too short: two sizes lack 256 KB in front, and others repeat as the cartridge does.
    static long BankStart(long fileSize, int bank, int size)
    {
        long at = (long)bank * size, missing = at > 256 * 1024 && fileSize is (768 * 1024 or 1792 * 1024) ? 256 * 1024 : 0;
        at -= missing;
        if (at <= fileSize) return at;
        if (at > fileSize * 2 && at > 1024 * 1024) return -1;
        long whole = (long)BitOperations.RoundUpToPowerOf2((ulong)fileSize + 1) / 2; // the largest power of two in it
        return whole < size ? -1 : (bank & whole / size - 1) * size - missing;
    }

    static GamePicture Plain(GameBytes file, byte[] header)
    {
        int x = header[0x0F], y = header[0x10];
        if (x > 256 - Side || y > 256 - Side) return null;
        long bank = BankStart(file.Length, header[0x0E], Bank);
        // the last column ends with the icon, not with the bank
        byte[] data = bank < 0 ? null : file.Take(bank + x * BankLine + y / 4, (Side - 1) * BankLine + (Side + y % 4 + 3) / 4);
        return data is null ? null : Picture(data, BankLine, y % 4);
    }

    static GamePicture Packed(GameBytes file, byte[] header)
    {
        long at = BankStart(file.Length, header[0x0E], PackedBank);
        if (at < 0) return null;
        at += header[0x0F] << 8 | header[0x10];
        if (at >= 0x6000) at -= 0x6000; // as the reference does; it does not know why either
        var packed = new byte[Side * Side]; // what the file is too short for stays zero: white
        if (file.Read(at, packed.AsSpan(0, (int)Math.Clamp(file.Length - at, 0, packed.Length))) == 0) return null;
        return Unpack(packed) is { } data ? Picture(data, Side / 4, 0) : null;
    }

    /// C0, count (2 bytes), value; C1 to FF: count in the low 6 bits, value; anything else is itself. Null unless it fills the icon exactly.
    static byte[] Unpack(byte[] from)
    {
        var to = new byte[Side * Side / 4];
        int at = 0, done = 0;
        while (done < to.Length)
        {
            if (at >= from.Length) return null;
            int count = 1, value = at;
            if (from[at] == 0xC0)
            {
                value = at + 3;
                if (value >= from.Length) return null;
                count = GameText.U16(from, at + 1);
            }
            else if (from[at] > 0xC0) (count, value) = (from[at] & 0x3F, at + 1);
            if (value >= from.Length || count > to.Length - done) return null;
            to.AsSpan(done, count).Fill(from[value]);
            done += count;
            at = value + 1;
        }
        return to;
    }

    /// The picture lies on its side: each line of the data is a column, from the top, four pixels to a byte.
    static GamePicture Picture(byte[] data, int line, int skipped)
    {
        ReadOnlySpan<byte> greys = [0xFF, 0xC0, 0x80, 0x00];
        var bgra = new byte[Side * Side * 4];
        for (int x = 0; x < Side; x++)
            for (int y = 0; y < Side; y++)
            {
                int from = y + skipped, to = (y * Side + x) * 4;
                bgra.AsSpan(to, 3).Fill(greys[data[x * line + from / 4] >> 6 - from % 4 * 2 & 3]);
                bgra[to + 3] = 255;
            }
        return new GamePicture(Side, Side, bgra);
    }
}
