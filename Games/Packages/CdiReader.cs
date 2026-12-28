// GAME-04, GAME-14 (docs/GAMES.md, docs/GAMES-PICTURES.md): DiscJuggler (.cdi) last data track locator.
// Ported from rom-properties v2.9: src/libromdata/disc/CdiReader.cpp.
namespace FileExplorer.Games;

internal static class CdiReader
{
    static readonly byte[] TrackMark = [0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF];
    static readonly int[] SectorSizes = [2048, 2336, 2352, 2352 + 16, 2352 + 96];

    internal static GameBytes TryOpenLastDataTrack(GameBytes file)
    {
        if (file is null || file.Length < 16) return null;
        byte[] footer = file.Take(file.Length - 8, 8);
        if (footer is null) return null;

        uint version = GameText.U32(footer, 0);
        if (version is not (0x80000004u or 0x80000005u or 0x80000006u)) return null;
        uint headerOffsetVal = GameText.U32(footer, 4);
        long headerOff = version == 0x80000006u ? file.Length - headerOffsetVal : headerOffsetVal;
        if (headerOff < 0 || headerOff >= file.Length - 8) return null;

        long metaLen = file.Length - 8 - headerOff;
        if (metaLen < 2 || metaLen > (2 << 20)) return null;
        byte[] meta = file.Take(headerOff, (int)metaLen);
        if (meta is null) return null;

        int pos = 0;
        ushort sessions = GameText.U16(meta, pos);
        pos += 2;
        if (sessions == 0 || sessions > 64) return null;

        long trackOff = 0;
        long bestOff = -1, bestLen = 0, bestFirstSector = -1;
        int bestSectorSize = 2048;

        for (int s = 0; s < sessions; s++)
        {
            if (pos + 2 > meta.Length) return null;
            ushort tracks = GameText.U16(meta, pos);
            pos += 2;
            if (tracks == 0 || tracks > 99) return null;

            for (int t = 0; t < tracks; t++)
            {
                if (!ParseTrack(meta, ref pos, version, ref trackOff, ref bestOff, ref bestLen, ref bestSectorSize, ref bestFirstSector))
                    return null;
            }

            // Session footer: 4 + 8 bytes, and one more since version 3
            pos += version == 0x80000004u ? 12 : 13;
            if (pos > meta.Length) break;
        }

        if (bestOff < 0 || bestLen <= 0 || bestOff >= file.Length) return null;
        GameBytes slice = file.Part(bestOff, bestLen);
        GameBytes result = bestSectorSize == 2048 ? slice : Cdrom2352Reader.Of(slice, bestSectorSize);
        if (result is not null) result.FirstSector = bestFirstSector;
        return result;
    }

    static bool ParseTrack(byte[] meta, ref int pos, uint version, ref long trackOff,
        ref long bestOff, ref long bestLen, ref int bestSectorSize, ref long bestFirstSector)
    {
        if (pos + 24 > meta.Length) return false;
        pos += 4;
        if (!meta.AsSpan(pos, 10).SequenceEqual(TrackMark) || !meta.AsSpan(pos + 10, 10).SequenceEqual(TrackMark))
            return false;
        pos += 20;

        if (pos + 5 > meta.Length) return false;
        pos += 4;
        byte nameLen = meta[pos++];
        pos += nameLen + 19;
        if (pos + 4 > meta.Length) return false;
        uint marker = GameText.U32(meta, pos);
        pos += 4;
        if (marker == 0x80000000u) pos += 8;

        if (pos + 2 > meta.Length) return false;
        ushort numIdx = GameText.U16(meta, pos);
        pos += 2;
        if (numIdx == 0 || numIdx > 16 || pos + numIdx * 4 > meta.Length) return false;
        uint pregap = numIdx >= 2 ? GameText.U32(meta, pos) : 0;
        pos += numIdx * 4;

        if (pos + 50 > meta.Length) return false;
        uint cdTextCount = GameText.U32(meta, pos);
        if (cdTextCount != 0) return false;
        uint mode = GameText.U32(meta, pos + 6);
        uint startLba = GameText.U32(meta, pos + 22);
        uint totalLen = GameText.U32(meta, pos + 26);
        uint readMode = GameText.U32(meta, pos + 46);
        pos += 50;

        // Remaining per-track tail
        pos += 29;
        if (version != 0x80000004u)
        {
            pos += 5;
            if (pos + 4 > meta.Length) return false;
            uint extra = GameText.U32(meta, pos);
            pos += 4;
            if (extra == 0xFFFFFFFFu) pos += 78;
        }

        if (readMode >= (uint)SectorSizes.Length) return false;
        int secSize = SectorSizes[readMode];
        long byteLen = (long)totalLen * secSize;
        long dataStart = trackOff + (long)pregap * secSize;
        if (mode != 0 && byteLen > 0)
        {
            bestOff = dataStart;
            bestLen = Math.Max(0, byteLen - (long)pregap * secSize);
            bestSectorSize = secSize;
            bestFirstSector = (long)startLba + pregap;
        }
        trackOff += byteLen;
        return pos <= meta.Length;
    }
}
