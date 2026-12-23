// GAME-03 (docs/GAMES.md): NES and Famicom Disk System (.nes, .fds, .qd).
// Ported from rom-properties v2.9: src/libromdata/Console/NES.cpp, nes_structs.h.
using System.Text;

namespace FileExplorer.Games;

internal sealed class NesFormat : IGameFormat
{
    static readonly byte[] FdsMagic = "*NINTENDO-HVC*"u8.ToArray();

    public string[] Extensions { get; } = [".nes", ".fds", ".qd"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file.Length < 16) return null;
        byte[] head = file.Take(0, 16);
        if (head is null) return null;

        uint magic = GameText.U32Big(head, 0);
        if (magic == 0x4E45531Au || magic == 0x4E455300u)
            return ReadInes(file, head, magic == 0x4E455300u);

        if (magic == 0x4644531Au)
            return ReadFds(file, 16, head[4]);

        if (head[0] == 0x01 && head.AsSpan(1, 14).SequenceEqual(FdsMagic))
            return ReadFds(file, 0, 0);

        return null;
    }

    static GameInfo ReadInes(GameBytes file, byte[] h, bool wiiUVc)
    {
        byte prgBanks = h[4], chrBanks = h[5], f6 = h[6], f7 = h[7];
        bool isNes2 = (f7 & 0x0C) == 0x08 && IsValidNes2Size(file.Length, h);

        bool oldInes = !isNes2 && (h[12] != 0 || h[13] != 0 || h[14] != 0 || h[15] != 0);
        int mapper = (f6 >> 4);
        if (!oldInes) mapper |= (f7 & 0xF0);
        if (isNes2) mapper |= (h[8] & 0x0F) << 8;

        long prgSize = isNes2 ? CalcNes2PrgSize(h)
            : (prgBanks == 1 && chrBanks == 1 && file.Length == 16400 ? 8192L : prgBanks * 16384L);
        long chrSize = isNes2 ? CalcNes2ChrSize(h) : chrBanks * 8192L;

        bool battery = (f6 & 0x02) != 0;
        string tv = isNes2
            ? (h[12] & 0x03) switch { 0 => "NTSC", 1 => "PAL", 2 => "Multi-region", 3 => "Dendy", _ => null }
            : (!oldInes ? ((h[9] & 0x01) != 0 ? "PAL" : "NTSC") : null);

        string console = wiiUVc ? "Nintendo Entertainment System (Wii U VC)" : "Nintendo Entertainment System";
        var info = new GameInfo(console)
            .With("Format", isNes2 ? "NES 2.0" : "iNES")
            .With("Mapper", mapper.ToString());

        if (prgSize > 0) info.With("PRG ROM", GameTables.Size(prgSize));
        if (chrSize > 0) info.With("CHR ROM", GameTables.Size(chrSize));
        if (battery) info.With("Battery", "Yes");
        info.With("TV system", tv);
        return info;
    }

    static bool IsValidNes2Size(long fileLength, byte[] h)
    {
        if (fileLength == 16) return true;
        long prg = CalcNes2PrgSize(h);
        long chr = CalcNes2ChrSize(h);
        if (prg < 0 || chr < 0) return false;
        return 16L + prg + chr <= fileLength;
    }

    static long CalcNes2PrgSize(byte[] h)
    {
        int hi = h[9] & 0x0F;
        if (hi != 0x0F) return (h[4] | (hi << 8)) * 16384L;
        int exp = h[4] >> 2;
        if (exp > 24) return -1;
        return (1L << exp) * (((h[4] & 0x03) * 2) + 1);
    }

    static long CalcNes2ChrSize(byte[] h)
    {
        int hi = (h[9] & 0xF0) >> 4;
        if (hi != 0x0F) return (h[5] | (hi << 8)) * 8192L;
        int exp = h[5] >> 2;
        if (exp > 24) return -1;
        return (1L << exp) * (((h[5] & 0x03) * 2) + 1);
    }

    static GameInfo ReadFds(GameBytes file, long offset, byte fwNesSides)
    {
        byte[] fds = file.Take(offset, 58);
        if (fds is null || fds[0] != 0x01 || !fds.AsSpan(1, 14).SequenceEqual(FdsMagic))
            return null;

        string gameCode = GameText.Ascii(fds.AsSpan(16, 3));
        string publisher = GameTables.NintendoOldPublisher(fds[15]);
        string region = fds[34] == 0x49 ? "Japan" : (fds[34] != 0 ? $"0x{fds[34]:X2}" : null);
        string version = $"1.{fds[20]}";

        var info = new GameInfo("Famicom Disk System")
            .With("Product code", gameCode)
            .With("Publisher", publisher)
            .With("Region", region)
            .With("Version", version);

        if (fwNesSides > 0) info.With("Disk sides", fwNesSides.ToString());
        return info;
    }
}
