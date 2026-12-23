// GAME-04 (docs/GAMES.md): Nintendo Switch packages (.nsp, .nsz, .xci, .xcz).
// Written from the public PFS0 / HFS0 / XCI header specifications.
using System.Text;

namespace FileExplorer.Games;

internal sealed class SwitchFormat : IGameFormat
{
    static readonly byte[] Pfs0Magic = "PFS0"u8.ToArray();
    static readonly byte[] Hfs0Magic = "HFS0"u8.ToArray();
    static readonly byte[] HeadMagic = "HEAD"u8.ToArray();

    public string[] Extensions { get; } = [".nsp", ".nsz", ".xci", ".xcz"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 16) return null;
        byte[] head = file.Take(0, 16);
        if (head is null) return null;

        if (head.AsSpan(0, 4).SequenceEqual(Pfs0Magic))
            return ReadPfs0(file);

        return ReadXci(file);
    }

    static GameInfo ReadPfs0(GameBytes file)
    {
        List<string> names = ReadFsNames(file, 0, Pfs0Magic, 24);
        if (names is null) return null;

        ExtractIds(names, out string titleId, out string keyGen);
        return new GameInfo("Nintendo Switch") { Encrypted = true }
            .With("Title ID", titleId)
            .With("Key generation", keyGen)
            .With("Files", names.Count.ToString());
    }

    static GameInfo ReadXci(GameBytes file)
    {
        long keyArea = 0;
        byte[] h = file.Take(0x100, 0x100);
        if (h is null || !h.AsSpan(0, 4).SequenceEqual(HeadMagic))
        {
            keyArea = 0x1000;
            h = file.Take(keyArea + 0x100, 0x100);
            if (h is null || !h.AsSpan(0, 4).SequenceEqual(HeadMagic))
                return null;
        }

        string cartSize = h[0x0D] switch
        {
            0xFA => "1 GiB",
            0xF8 => "2 GiB",
            0xF0 => "4 GiB",
            0xE0 => "8 GiB",
            0xE1 => "16 GiB",
            0xE2 => "32 GiB",
            _ => null
        };

        long hfs0Off = (long)GameText.U64(h, 0x30);
        List<string> names = null;
        if (hfs0Off > 0 && keyArea + hfs0Off + 16 <= file.Length)
        {
            names = ReadXciSecureNames(file, keyArea + hfs0Off)
                ?? ReadFsNames(file, keyArea + hfs0Off, Hfs0Magic, 64);
        }

        string titleId = null, keyGen = null;
        if (names is not null) ExtractIds(names, out titleId, out keyGen);

        var info = new GameInfo("Nintendo Switch") { Encrypted = true }
            .With("Title ID", titleId)
            .With("Key generation", keyGen);
        if (names is not null) info.With("Files", names.Count.ToString());
        info.With("Cartridge size", cartSize);
        return info;
    }

    static List<string> ReadXciSecureNames(GameBytes file, long rootOff)
    {
        byte[] hdr = file.Take(rootOff, 16);
        if (hdr is null || !hdr.AsSpan(0, 4).SequenceEqual(Hfs0Magic)) return null;
        uint count = GameText.U32(hdr, 4);
        uint strSize = GameText.U32(hdr, 8);
        if (count == 0 || count > 64 || strSize > (1 << 20)) return null;

        long tableBytes = count * 64L;
        byte[] tbl = file.Take(rootOff + 16, (int)tableBytes);
        byte[] strs = file.Take(rootOff + 16 + tableBytes, (int)strSize);
        if (tbl is null || strs is null) return null;

        long dataBase = rootOff + 16 + tableBytes + strSize;
        for (int i = 0; i < count; i++)
        {
            uint nameOff = GameText.U32(tbl, i * 64 + 16);
            string partName = ReadNullString(strs, (int)nameOff);
            if (partName is not null && partName.Equals("secure", StringComparison.OrdinalIgnoreCase))
            {
                long partOff = (long)GameText.U64(tbl, i * 64);
                return ReadFsNames(file, dataBase + partOff, Hfs0Magic, 64);
            }
        }
        return null;
    }

    static List<string> ReadFsNames(GameBytes file, long offset, byte[] magic, int entrySize)
    {
        byte[] hdr = file.Take(offset, 16);
        if (hdr is null || !hdr.AsSpan(0, 4).SequenceEqual(magic)) return null;
        uint count = GameText.U32(hdr, 4);
        uint strSize = GameText.U32(hdr, 8);
        if (count > 4096 || strSize > (2 << 20)) return null;

        long tableBytes = count * (long)entrySize;
        if (offset + 16 + tableBytes + strSize > file.Length) return null;
        byte[] tbl = file.Take(offset + 16, (int)tableBytes);
        byte[] strs = file.Take(offset + 16 + tableBytes, (int)strSize);
        if (tbl is null || strs is null) return null;

        var names = new List<string>((int)count);
        for (int i = 0; i < count; i++)
        {
            uint nameOff = GameText.U32(tbl, i * entrySize + 16);
            string s = ReadNullString(strs, (int)nameOff);
            if (s is not null) names.Add(s);
        }
        return names;
    }

    static string ReadNullString(byte[] buf, int off)
    {
        if (off < 0 || off >= buf.Length) return null;
        int end = Array.IndexOf(buf, (byte)0, off);
        if (end < 0) end = buf.Length;
        return end > off ? Encoding.UTF8.GetString(buf, off, end - off) : null;
    }

    static void ExtractIds(List<string> names, out string titleId, out string keyGen)
    {
        titleId = null;
        keyGen = null;
        foreach (string n in names)
        {
            if (n.EndsWith(".tik", StringComparison.OrdinalIgnoreCase) && n.Length >= 36 && IsHex(n.AsSpan(0, 32)))
            {
                titleId = n[..16].ToUpperInvariant();
                if (int.TryParse(n.AsSpan(30, 2), System.Globalization.NumberStyles.HexNumber, null, out int kg) && kg > 0)
                    keyGen = kg.ToString();
                return;
            }
        }
        foreach (string n in names)
        {
            // Like the ticket it is named after the rights ID; a .cnmt.nca is named after its content.
            if (n.EndsWith(".cert", StringComparison.OrdinalIgnoreCase) && n.Length >= 37 && IsHex(n.AsSpan(0, 32)))
            {
                titleId = n[..16].ToUpperInvariant();
                return;
            }
        }
    }

    static bool IsHex(ReadOnlySpan<char> s)
    {
        foreach (char c in s)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        return true;
    }
}
