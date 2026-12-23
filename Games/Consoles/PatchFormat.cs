// GAME-05 (docs/GAMES.md): ROM patches (.ips, .bps, .ups, .xdelta, .vcdiff, .ppf).
// Written from the public format specifications (IPS, BPS, UPS, RFC 3284 VCDIFF, PPF 1.0-3.0).
namespace FileExplorer.Games;

internal sealed class PatchFormat : IGameFormat
{
    static readonly byte[] IpsMagic = "PATCH"u8.ToArray();
    static readonly byte[] BpsMagic = "BPS1"u8.ToArray();
    static readonly byte[] UpsMagic = "UPS1"u8.ToArray();
    static readonly byte[] VcdiffMagic = [0xD6, 0xC3, 0xC4];

    public string[] Extensions { get; } = [".ips", ".bps", ".ups", ".xdelta", ".vcdiff", ".ppf"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file.Length < 5) return null;
        byte[] head = file.Take(0, (int)Math.Min(64, file.Length));
        if (head is null) return null;

        if (head.AsSpan(0, 5).SequenceEqual(IpsMagic)) return ReadIps(file);
        if (head.AsSpan(0, 4).SequenceEqual(BpsMagic)) return ReadBpsOrUps(file, head, "BPS patch");
        if (head.AsSpan(0, 4).SequenceEqual(UpsMagic)) return ReadBpsOrUps(file, head, "UPS patch");
        if (head.AsSpan(0, 3).SequenceEqual(VcdiffMagic)) return ReadVcdiff(file, head);
        if (head[0] == (byte)'P' && head[1] == (byte)'P' && head[2] == (byte)'F' &&
            head[3] is (byte)'1' or (byte)'2' or (byte)'3' && head[4] == (byte)'0')
            return ReadPpf(file, head);

        return null;
    }

    static GameInfo ReadIps(GameBytes file)
    {
        long limit = Math.Min(file.Length, GameStream.Budget);
        long pos = 5;
        int records = 0;
        const int maxRecords = 2_000_000;

        while (pos + 3 <= limit && records < maxRecords)
        {
            byte[] tag = file.Take(pos, 3);
            if (tag is null) return null;
            if (tag[0] == (byte)'E' && tag[1] == (byte)'O' && tag[2] == (byte)'F')
            {
                long truncSize = -1;
                if (pos + 6 == file.Length)
                {
                    byte[] tr = file.Take(pos + 3, 3);
                    if (tr is not null)
                        truncSize = ((long)tr[0] << 16) | ((long)tr[1] << 8) | tr[2];
                }

                var info = new GameInfo("IPS patch")
                    .With("Records", records.ToString());
                if (truncSize >= 0) info.With("Target size", GameTables.Size(truncSize));
                return info;
            }

            byte[] szBytes = file.Take(pos + 3, 2);
            if (szBytes is null) return null;
            int size = GameText.U16Big(szBytes, 0);
            pos += 5;

            if (size == 0)
            {
                if (pos + 3 > file.Length) return null;
                pos += 3;
            }
            else
            {
                if (pos + size > file.Length) return null;
                pos += size;
            }
            records++;
        }

        return null;
    }

    static GameInfo ReadBpsOrUps(GameBytes file, byte[] head, string console)
    {
        if (file.Length < 16) return null;
        int pos = 4;
        if (!ReadByuuVlq(head, ref pos, out long sourceSize)) return null;
        if (!ReadByuuVlq(head, ref pos, out long targetSize)) return null;

        byte[] footer = file.Take(file.Length - 12, 12);
        if (footer is null) return null;

        uint sourceCrc = GameText.U32(footer, 0);
        uint targetCrc = GameText.U32(footer, 4);

        return new GameInfo(console)
            .With("Source size", GameTables.Size(sourceSize))
            .With("Target size", GameTables.Size(targetSize))
            .With("Source CRC-32", $"{sourceCrc:X8}")
            .With("Target CRC-32", $"{targetCrc:X8}");
    }

    static bool ReadByuuVlq(byte[] buf, ref int pos, out long value)
    {
        value = 0;
        long shift = 1;
        for (int i = 0; i < 10; i++)
        {
            if (pos >= buf.Length) return false;
            byte x = buf[pos++];
            value += (x & 0x7F) * shift;
            if ((x & 0x80) != 0) return true;
            if (shift > (long.MaxValue >> 7)) return false;
            shift <<= 7;
            value += shift;
        }
        return false;
    }

    static GameInfo ReadVcdiff(GameBytes file, byte[] head)
    {
        byte ver = head[3];
        if (ver != 0 && ver != (byte)'S') return null;

        string version = ver == (byte)'S' ? "xdelta3 (VCDIFF)" : "VCDIFF";
        return new GameInfo("xdelta patch")
            .With("Version", version);
    }

    static GameInfo ReadPpf(GameBytes file, byte[] head)
    {
        if (file.Length < 56) return null;
        string ver = $"{(char)head[3]}.0";
        string desc = GameText.Ascii(head.AsSpan(6, 50));

        var info = new GameInfo("PPF patch", desc)
            .With("Version", ver);

        if (head[3] == (byte)'2' && file.Length >= 60)
        {
            uint sourceSize = GameText.U32(head, 56);
            if (sourceSize > 0) info.With("Source size", GameTables.Size(sourceSize));
        }

        return info;
    }
}
