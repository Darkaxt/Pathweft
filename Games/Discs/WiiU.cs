// GAME-04, GAME-07, GAME-11 (docs/GAMES.md, docs/GAMES-PICTURES.md): Nintendo Wii U disc (.wud, .wux) and archive (.wua / ZArchive) reader.
// Ported from rom-properties v2.9 (Console/WiiU.cpp, Console/wiiu_structs.h) and Exzap/ZArchive (zarchivecommon.h).
using System.IO;
using System.Text;
using System.Xml.Linq;
using ZstdSharp;

namespace FileExplorer.Games;

internal sealed class WiiUFormat : IGameFormat
{
    const uint WupMagic = 0x5755502D; // "WUP-"
    const uint SecondaryMagic = 0xCC549EB9;
    const uint GcnMagic = 0xC2339F3D;
    const uint WiiMagic = 0x5D1C9EA3;
    const uint ZArchiveMagic = 0x169F52D6;
    const uint ZArchiveVersion = 0x61BF3A01;
    const int ZArchiveFooterSize = 144;
    const int ZArchiveBlockSize = 65536;

    public string[] Extensions { get; } = [".wud", ".wux", ".wua"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 0x64) return null;

        if (file.Length >= ZArchiveFooterSize)
        {
            byte[] footer = file.Take(file.Length - ZArchiveFooterSize, ZArchiveFooterSize);
            if (footer is not null
                && GameText.U32Big(footer, 136) == ZArchiveVersion
                && GameText.U32Big(footer, 140) == ZArchiveMagic)
            {
                return ReadWua(file, footer);
            }
        }

        return ReadWudOrWux(file);
    }

    static GameInfo ReadWudOrWux(GameBytes file)
    {
        GameBytes disc = DiscImages.Open(file);
        if (disc.Length < 0x20000) return null;

        byte[] header = disc.Take(0, 0x64);
        if (header is null || GameText.U32Big(header, 0) != WupMagic) return null;
        if (header[3] != '-' || header[5] != '-' || header[10] != '-' || header[13] != '-') return null;
        if (header[20] != '-' && !header.AsSpan(14, 8).SequenceEqual("        "u8)) return null;
        if (GameText.U32Big(header, 0x18) == WiiMagic || GameText.U32Big(header, 0x1C) == GcnMagic) return null;

        byte[] sec = disc.Take(0x10000, 4);
        if (sec is null || GameText.U32Big(sec, 0) != SecondaryMagic) return null;

        string id10 = GameText.Ascii(header.AsSpan(0, 10));
        string version = GameText.Ascii(header.AsSpan(11, 2));
        string region = header[20] == '-' ? MapDiscRegion(GameText.Ascii(header.AsSpan(17, 3))) : null;
        string discNum = header[20] == '-' && header[21] >= '0' && header[21] <= '9'
            ? ((header[21] - '0') + 1).ToString()
            : null;

        var info = new GameInfo("Nintendo Wii U") { Encrypted = true };
        info.With("Product code", id10)
            .With("Region", region)
            .With("Version", version)
            .With("Disc", discNum);
        return info;
    }

    static GameInfo ReadWua(GameBytes file, byte[] footer)
    {
        ulong dataOff = GameText.U64Big(footer, 0), dataSz = GameText.U64Big(footer, 8);
        ulong recOff = GameText.U64Big(footer, 16), recSz = GameText.U64Big(footer, 24);
        ulong nameOff = GameText.U64Big(footer, 32), nameSz = GameText.U64Big(footer, 40);
        ulong treeOff = GameText.U64Big(footer, 48), treeSz = GameText.U64Big(footer, 56);
        ulong totalSize = GameText.U64Big(footer, 128);

        if (totalSize > (ulong)file.Length) return null;
        if (!InBounds(dataOff, dataSz, file.Length) || !InBounds(recOff, recSz, file.Length)
            || !InBounds(nameOff, nameSz, file.Length) || !InBounds(treeOff, treeSz, file.Length))
            return null;
        if (nameSz > GameBytes.MostAtOnce || treeSz < 16 || treeSz > GameBytes.MostAtOnce || treeSz % 16 != 0)
            return null;

        byte[] names = file.Take((long)nameOff, (int)nameSz);
        byte[] tree = file.Take((long)treeOff, (int)treeSz);
        if (names is null || tree is null) return null;

        int nodeCount = tree.Length / 16;
        uint rootStart = GameText.U32Big(tree, 4);
        uint rootCount = GameText.U32Big(tree, 8);
        if ((tree[0] & 0x80) != 0 || (ulong)rootStart + rootCount > (ulong)nodeCount) return null;

        // Find the base game directory (preferring 00050000* or first dir with meta/meta.xml).
        int chosenDir = -1;
        string chosenName = null;
        for (uint i = 0; i < rootCount && i < 1024; i++)
        {
            int idx = (int)(rootStart + i);
            if ((tree[idx * 16] & 0x80) != 0) continue;
            string dirName = ReadZName(names, (int)(GameText.U32Big(tree, idx * 16) & 0x7FFFFFFF), 256);
            if (dirName is null) continue;
            if (FindChild(tree, names, nodeCount, idx, "meta", isFile: false) >= 0)
            {
                if (chosenDir < 0 || dirName.StartsWith("00050000", StringComparison.OrdinalIgnoreCase))
                {
                    chosenDir = idx;
                    chosenName = dirName;
                    if (dirName.StartsWith("00050000", StringComparison.OrdinalIgnoreCase)) break;
                }
            }
        }
        if (chosenDir < 0) return null;

        var za = new ZArchiveReader(file, (long)dataOff, (long)dataSz, (long)recOff, (long)recSz);
        int metaDir = FindChild(tree, names, nodeCount, chosenDir, "meta", isFile: false);
        int xmlNode = FindChild(tree, names, nodeCount, metaDir, "meta.xml", isFile: true);
        int iconNode = FindChild(tree, names, nodeCount, metaDir, "iconTex.tga", isFile: true);
        int bannerNode = FindChild(tree, names, nodeCount, metaDir, "bootTvTex.tga", isFile: true);

        string title = null, titleId = null, version = null, publisher = null, region = null;
        if (chosenName is not null)
        {
            int vIdx = chosenName.IndexOf("_v", StringComparison.OrdinalIgnoreCase);
            if (vIdx > 0)
            {
                titleId = chosenName[..vIdx].ToUpperInvariant();
                version = chosenName[(vIdx + 2)..];
            }
        }

        if (xmlNode >= 0)
        {
            byte[] xmlBytes = ReadZFile(za, tree, xmlNode, 256 * 1024);
            if (xmlBytes is not null) ParseMetaXml(xmlBytes, ref title, ref titleId, ref version, ref publisher, ref region);
        }

        GamePicture icon = iconNode < 0 ? null : GameBytes.Optional(() =>
        {
            byte[] tgaBytes = ReadZFile(za, tree, iconNode, (1 << 20) + 1024);
            return tgaBytes is not null ? DecodeTga(tgaBytes, 512, 512) : null;
        });

        GamePicture banner = bannerNode < 0 ? null : GameBytes.Optional(() =>
        {
            byte[] tgaBytes = ReadZFile(za, tree, bannerNode, 9 << 20);
            return tgaBytes is not null ? DecodeTga(tgaBytes, 1920, 1088) : null;
        });

        var info = new GameInfo("Nintendo Wii U", title) { Icon = icon, Banner = banner };
        info.With("Title ID", titleId)
            .With("Publisher", publisher)
            .With("Region", region)
            .With("Version", version);
        return info;
    }

    static bool InBounds(ulong off, ulong sz, long len) =>
        off <= (ulong)len && sz <= (ulong)len - off;

    /// Null also for a name longer than asked for: a hostile file's names would cost minutes to compare.
    static string ReadZName(byte[] names, int offset, int longest)
    {
        if (offset < 0 || offset >= names.Length) return null;
        int len = names[offset++];
        if ((len & 0x80) != 0)
        {
            if (offset >= names.Length) return null;
            len = ((len & 0x7F) << 8) | names[offset++];
        }
        if (len <= 0 || len > longest || offset + len > names.Length) return null;
        return Encoding.UTF8.GetString(names, offset, len);
    }

    static int FindChild(byte[] tree, byte[] names, int nodeCount, int dirIdx, string target, bool isFile)
    {
        if (dirIdx < 0 || dirIdx >= nodeCount) return -1;
        uint start = GameText.U32Big(tree, dirIdx * 16 + 4);
        uint count = GameText.U32Big(tree, dirIdx * 16 + 8);
        if ((ulong)start + count > (ulong)nodeCount) return -1;
        for (uint i = 0; i < count && i < 4096; i++)
        {
            int idx = (int)(start + i);
            uint flagAndOff = GameText.U32Big(tree, idx * 16);
            bool nodeIsFile = (flagAndOff & 0x80000000) != 0;
            if (nodeIsFile != isFile) continue;
            string name = ReadZName(names, (int)(flagAndOff & 0x7FFFFFFF), target.Length);
            if (name is not null && name.Equals(target, StringComparison.OrdinalIgnoreCase))
                return idx;
        }
        return -1;
    }

    static byte[] ReadZFile(ZArchiveReader za, byte[] tree, int nodeIdx, int maxBytes)
    {
        int off = nodeIdx * 16;
        uint offLow = GameText.U32Big(tree, off + 4);
        uint szLow = GameText.U32Big(tree, off + 8);
        uint hi = GameText.U32Big(tree, off + 12);
        long fileOff = offLow | ((long)(hi & 0xFFFF) << 32);
        long fileSz = szLow | ((long)(hi >> 16) << 32);
        if (fileSz <= 0 || fileSz > maxBytes) return null;
        return za.ReadFile(fileOff, (int)fileSz);
    }

    static void ParseMetaXml(byte[] xmlBytes, ref string title, ref string titleId, ref string version, ref string publisher, ref string region)
    {
        try
        {
            using var ms = new MemoryStream(xmlBytes, writable: false);
            var doc = XDocument.Load(ms);
            XElement root = doc.Root;
            if (root is null) return;

            string xmlTid = root.Element("title_id")?.Value?.Trim();
            if (!string.IsNullOrEmpty(xmlTid)) titleId = xmlTid.ToUpperInvariant();
            string xmlVer = root.Element("title_version")?.Value?.Trim();
            if (!string.IsNullOrEmpty(xmlVer)) version = xmlVer;

            title = FirstNonEmpty(root, "longname_en", "longname_ja", "longname_fr", "longname_de", "longname_es", "longname_it", "shortname_en") ?? title;
            publisher = FirstNonEmpty(root, "publisher_en", "publisher_ja", "publisher_fr", "publisher_de", "publisher_es", "publisher_it") ?? publisher;

            string regHex = root.Element("region")?.Value?.Trim();
            if (!string.IsNullOrEmpty(regHex) && uint.TryParse(regHex, System.Globalization.NumberStyles.HexNumber, null, out uint mask))
                region = FormatRegionMask(mask);
        }
        catch { }
    }

    static string FirstNonEmpty(XElement root, params string[] names)
    {
        foreach (string n in names)
        {
            string v = root.Element(n)?.Value?.Trim();
            if (!string.IsNullOrEmpty(v)) return v.Replace('\n', ' ').Replace('\r', ' ');
        }
        return null;
    }

    static string FormatRegionMask(uint mask)
    {
        if (mask == 0xFFFFFFFF || (mask & 0x77) == 0x77) return "Region-Free";
        var list = new List<string>();
        if ((mask & 0x01) != 0) list.Add("Japan");
        if ((mask & 0x02) != 0) list.Add("USA");
        if ((mask & 0x04) != 0) list.Add("Europe");
        if ((mask & 0x10) != 0) list.Add("China");
        if ((mask & 0x20) != 0) list.Add("South Korea");
        if ((mask & 0x40) != 0) list.Add("Taiwan");
        return list.Count > 0 ? string.Join(", ", list) : $"0x{mask:X}";
    }

    static string MapDiscRegion(string code) => code switch
    {
        "JPN" => "Japan", "USA" => "USA", "EUR" => "Europe",
        "CHN" => "China", "KOR" => "South Korea", "TWN" => "Taiwan",
        _ => code,
    };

    static GamePicture DecodeTga(byte[] data, int maxWidth, int maxHeight)
    {
        if (data.Length < 18) return null;
        byte idLen = data[0], colorMapType = data[1], imageType = data[2];
        if (colorMapType != 0 || imageType != 2) return null;
        int w = GameText.U16(data, 12);
        int h = GameText.U16(data, 14);
        byte bpp = data[16];
        byte desc = data[17];
        if (w <= 0 || h <= 0 || w > maxWidth || h > maxHeight || (bpp != 24 && bpp != 32)) return null;

        int bytesPerPx = bpp / 8;
        int pixelStart = 18 + idLen;
        if (pixelStart + (long)w * h * bytesPerPx > data.Length) return null;

        bool topDown = (desc & 0x20) != 0;
        var bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int srcY = topDown ? y : (h - 1 - y);
            int srcRow = pixelStart + srcY * w * bytesPerPx;
            int dstRow = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int si = srcRow + x * bytesPerPx;
                int di = dstRow + x * 4;
                bgra[di] = data[si];
                bgra[di + 1] = data[si + 1];
                bgra[di + 2] = data[si + 2];
                bgra[di + 3] = bytesPerPx == 4 ? data[si + 3] : (byte)0xFF;
            }
        }
        return new GamePicture(w, h, bgra);
    }

    sealed class ZArchiveReader(GameBytes file, long dataOff, long dataSz, long recOff, long recSz)
    {
        readonly byte[] blockBuf = new byte[ZArchiveBlockSize];
        long cachedBlock = -1;

        internal byte[] ReadFile(long fileOff, int length)
        {
            var result = new byte[length];
            int done = 0;
            long pos = fileOff;
            while (done < length)
            {
                long blockIdx = pos / ZArchiveBlockSize;
                int offInBlock = (int)(pos % ZArchiveBlockSize);
                int chunk = Math.Min(length - done, ZArchiveBlockSize - offInBlock);
                if (blockIdx != cachedBlock && !LoadBlock(blockIdx)) return null;
                Buffer.BlockCopy(blockBuf, offInBlock, result, done, chunk);
                done += chunk;
                pos += chunk;
            }
            return result;
        }

        bool LoadBlock(long blockIdx)
        {
            cachedBlock = -1;
            long recIndex = blockIdx / 16;
            int subIndex = (int)(blockIdx % 16);
            long recPos = recIndex * 40;
            if (recPos + 40 > recSz) return false;

            byte[] rec = file.Take(recOff + recPos, 40);
            if (rec is null) return false;

            ulong relOff = GameText.U64Big(rec, 0);
            for (int i = 0; i < subIndex; i++)
                relOff += (ulong)GameText.U16Big(rec, 8 + i * 2) + 1;
            int compSize = GameText.U16Big(rec, 8 + subIndex * 2) + 1;
            if (compSize <= 0 || compSize > ZArchiveBlockSize || relOff + (ulong)compSize > (ulong)dataSz)
                return false;

            byte[] raw = file.Take(dataOff + (long)relOff, compSize);
            if (raw is null) return false;

            if (compSize == ZArchiveBlockSize)
            {
                Buffer.BlockCopy(raw, 0, blockBuf, 0, ZArchiveBlockSize);
            }
            else
            {
                try
                {
                    using var dec = new Decompressor();
                    if (!dec.TryUnwrap(raw, blockBuf, out int written) || written <= 0) return false;
                    if (written < ZArchiveBlockSize) Array.Clear(blockBuf, written, ZArchiveBlockSize - written);
                }
                catch { return false; }
            }
            cachedBlock = blockIdx;
            return true;
        }
    }
}
