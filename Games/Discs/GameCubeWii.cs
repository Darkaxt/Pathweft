// GAME-04, GAME-07 (docs/GAMES.md): Nintendo GameCube and Wii disc reader (.iso, .gcm, .gcz, .ciso, .wbfs, .rvz, .wia).
// Ported from rom-properties v2.9 (Console/GameCube.cpp, GameCubeBNR.cpp, GameCubeRegions.cpp, WiiCommon.cpp, gcn_structs.h, gcn_banner.h, disc/GcnFst.cpp).
using System.Text;

namespace FileExplorer.Games;

internal sealed class GameCubeWiiFormat : IGameFormat
{
    const uint GcnMagic = 0xC2339F3D;
    const uint WiiMagic = 0x5D1C9EA3;
    const uint WiaMagic = 0x57494101; // "WIA\x01"
    const uint RvzMagic = 0x52565A01; // "RVZ\x01"
    const uint Bnr1Magic = 0x424E5231; // "BNR1"
    const uint Bnr2Magic = 0x424E5232; // "BNR2"

    public string[] Extensions { get; } = [".iso", ".gcm", ".gcz", ".ciso", ".wbfs", ".rvz", ".wia"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 0x64) return null;

        bool headerOnly = false;
        GameBytes disc = null;
        byte[] header = null;

        byte[] probe = file.Take(0, 4);
        if (probe is null) return null;
        uint firstMagic = GameText.U32Big(probe, 0);
        disc = DiscImages.Open(file);
        if (disc == file && (firstMagic == WiaMagic || firstMagic == RvzMagic))
        {
            // Wii discs in WIA/RVZ stay header-only (GAME-10); RvzReader.TryOpen returns null for them.
            headerOnly = true;
            header = file.Take(0x58, 0x64);
        }
        else
        {
            header = disc.Take(0, 0x64);
        }

        if (header is null) return null;
        uint magicWii = GameText.U32Big(header, 0x18);
        uint magicGcn = GameText.U32Big(header, 0x1C);
        bool isWii = magicWii == WiiMagic;
        bool isGcn = magicGcn == GcnMagic;
        if (!isWii && !isGcn) return null;

        string id6 = FormatId6(header.AsSpan(0, 6));
        char idRegion = (char)header[3];
        string companyCode = GameText.Ascii(header.AsSpan(4, 2));
        byte discNum = header[6];
        byte revision = header[7];
        bool isJapan = idRegion == 'J' || idRegion == 'W';
        string title = GameText.Clean(header.AsSpan(0x20, 64), isJapan ? GameText.ShiftJis : GameText.Western);

        uint? regionCode = null;
        if (!headerOnly && disc is not null)
        {
            long regOff = isWii ? 0x4E000 : 0x458; // RVL_RegionSetting or bi2.bin + 0x18
            byte[] regBytes = GameBytes.Optional(() => disc.Take(regOff, 4));
            if (regBytes is not null) regionCode = GameText.U32Big(regBytes, 0);
        }

        string region = FormatRegion(regionCode, idRegion);
        GamePicture banner = (!headerOnly && isGcn && disc is not null) ? GameBytes.Optional(() => ReadGcnBanner(disc)) : null;

        var info = new GameInfo(isWii ? "Nintendo Wii" : "Nintendo GameCube", title)
        {
            Banner = banner,
            Encrypted = isWii && header[0x61] == 0,
        };
        info.With("Product code", id6)
            .With("Publisher", GameTables.NintendoPublisher(companyCode))
            .With("Region", region)
            .With("Disc", (discNum + 1).ToString())
            .With("Version", $"1.{revision:D2}");
        return info;
    }

    static string FormatId6(ReadOnlySpan<byte> raw)
    {
        Span<char> chars = stackalloc char[6];
        for (int i = 0; i < 6; i++)
            chars[i] = raw[i] >= 0x20 && raw[i] < 0x7F ? (char)raw[i] : '_';
        return new string(chars);
    }

    static string FormatRegion(uint? regionCode, char idRegion)
    {
        if (regionCode is uint r)
        {
            string s = r switch
            {
                0 => idRegion switch { 'W' => "Taiwan", 'K' or 'T' or 'Q' => "South Korea", 'C' => "China", _ => "Japan" },
                1 => "USA",
                2 => idRegion switch
                {
                    'D' => "Germany", 'F' => "France", 'H' => "Netherlands", 'I' => "Italy",
                    'R' => "Russia", 'S' => "Spain", 'U' => "Australia", _ => "Europe / Australia",
                },
                3 => "Region-Free",
                4 => "South Korea",
                5 => "China",
                6 => "Taiwan",
                _ => null,
            };
            if (s is not null) return s;
        }
        return idRegion switch
        {
            'J' => "Japan", 'E' or 'N' => "USA", 'P' or 'X' or 'Y' or 'L' or 'M' => "Europe / Australia",
            'D' => "Germany", 'F' => "France", 'H' => "Netherlands", 'I' => "Italy",
            'R' => "Russia", 'S' => "Spain", 'U' => "Australia",
            'K' or 'Q' or 'T' => "South Korea", 'W' => "Taiwan", 'C' => "China",
            _ => idRegion >= 0x20 && idRegion < 0x7F ? idRegion.ToString() : null,
        };
    }

    static GamePicture ReadGcnBanner(GameBytes disc)
    {
        byte[] boot = disc.Take(0x420, 12);
        if (boot is null) return null;
        uint fstOffset = GameText.U32Big(boot, 4);
        uint fstSize = GameText.U32Big(boot, 8);
        if (fstOffset == 0 || fstSize < 24 || fstSize > GameBytes.MostAtOnce) return null;

        byte[] fst = disc.Take(fstOffset, (int)fstSize);
        if (fst is null) return null;

        uint fileCount = GameText.U32Big(fst, 8);
        if (fileCount <= 1 || fileCount > fstSize / 12 || fileCount > 65536) return null;
        int strBase = (int)(fileCount * 12);
        if (strBase >= fst.Length) return null;

        // Scan root directory entries for opening.bnr.
        int idx = 1;
        while (idx < fileCount)
        {
            int entryOff = idx * 12;
            uint typeAndName = GameText.U32Big(fst, entryOff);
            bool isDir = (typeAndName >> 24) == 1;
            int nameOff = (int)(typeAndName & 0xFFFFFF);
            if (isDir)
            {
                uint nextIdx = GameText.U32Big(fst, entryOff + 8);
                if (nextIdx <= (uint)idx || nextIdx >= fileCount) break;
                idx = (int)nextIdx;
                continue;
            }
            if (nameOff < fst.Length - strBase && MatchFstName(fst, strBase + nameOff, "opening.bnr"))
            {
                uint bnrOff = GameText.U32Big(fst, entryOff + 4);
                uint bnrSize = GameText.U32Big(fst, entryOff + 8);
                if (bnrSize < 0x1820) return null;
                byte[] bnr = disc.Take(bnrOff, 0x1820);
                if (bnr is null) return null;
                uint magic = GameText.U32Big(bnr, 0);
                if (magic != Bnr1Magic && magic != Bnr2Magic) return null;
                return DecodeRgb5A3Banner(bnr.AsSpan(0x20, 96 * 32 * 2));
            }
            idx++;
        }
        return null;
    }

    static bool MatchFstName(byte[] fst, int start, string expected)
    {
        int end = Array.IndexOf(fst, (byte)0, start);
        if (end < 0) end = fst.Length;
        int len = end - start;
        if (len != expected.Length) return false;
        return Encoding.Latin1.GetString(fst, start, len).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    static GamePicture DecodeRgb5A3Banner(ReadOnlySpan<byte> src)
    {
        const int W = 96, H = 32;
        var bgra = new byte[W * H * 4];
        int si = 0;
        for (int ty = 0; ty < H; ty += 4)
        {
            for (int tx = 0; tx < W; tx += 4)
            {
                for (int py = 0; py < 4; py++)
                {
                    for (int px = 0; px < 4; px++)
                    {
                        ushort v = GameText.U16Big(src, si);
                        si += 2;
                        byte a, r, g, b;
                        if ((v & 0x8000) != 0)
                        {
                            a = 0xFF;
                            r = (byte)(((v >> 10) & 0x1F) * 255 / 31);
                            g = (byte)(((v >> 5) & 0x1F) * 255 / 31);
                            b = (byte)((v & 0x1F) * 255 / 31);
                        }
                        else
                        {
                            a = (byte)(((v >> 12) & 0x07) * 255 / 7);
                            r = (byte)(((v >> 8) & 0x0F) * 17);
                            g = (byte)(((v >> 4) & 0x0F) * 17);
                            b = (byte)((v & 0x0F) * 17);
                        }
                        int di = ((ty + py) * W + (tx + px)) * 4;
                        bgra[di] = b;
                        bgra[di + 1] = g;
                        bgra[di + 2] = r;
                        bgra[di + 3] = a;
                    }
                }
            }
        }
        return new GamePicture(W, H, bgra);
    }
}
