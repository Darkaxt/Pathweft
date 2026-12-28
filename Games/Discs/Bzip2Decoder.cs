// GAME-10 (docs/GAMES-PICTURES.md): bzip2 stream decoder for WIA and RVZ disc images.
// Written from the public bzip2 format specification (libbzip2 by Julian Seward).
namespace FileExplorer.Games;

internal sealed class Bzip2Decoder
{
    const ulong BlockMagic = 0x314159265359UL;
    const ulong EndMagic = 0x177245385090UL;
    const int MaxGroups = 6;
    const int MaxSelectors = 32768;
    /// Worst-case block tables (level 9: 900 KB bwt + 3.6 MB tt) plus Huffman/selector tables.
    internal const long MaxWorkspace = 9L * 500_000 + 65_536;

    readonly byte[] src;
    readonly int end;
    int pos;
    ulong bitBuf;
    int bitCount;
    bool eof;

    Bzip2Decoder(byte[] src, int start, int end)
    {
        this.src = src;
        pos = start;
        this.end = end;
    }

    /// Decompresses a bzip2 stream into dst; returns bytes written, or -1 on damaged or oversized data.
    internal static int Decode(byte[] src, Span<byte> dst) => src is null ? -1 : Decode(src, 0, src.Length, dst);

    internal static int Decode(byte[] src, int offset, int length, Span<byte> dst)
    {
        if (src is null || offset < 0 || length < 14 || offset > src.Length - length) return -1;
        if (src[offset] != (byte)'B' || src[offset + 1] != (byte)'Z' || src[offset + 2] != (byte)'h') return -1;
        int level = src[offset + 3] - '0';
        if (level < 1 || level > 9) return -1;
        return new Bzip2Decoder(src, offset + 4, offset + length).Run(level * 100_000, dst);
    }

    int Run(int blockSize, Span<byte> dst)
    {
        var bwt = new byte[blockSize];
        var tt = new uint[blockSize];
        int di = 0;

        while (true)
        {
            ulong magic = ((ulong)(uint)ReadBits(24) << 24) | (uint)ReadBits(24);
            if (eof) return -1;
            if (magic == EndMagic)
            {
                ReadBits(16); ReadBits(16); // combined CRC
                return eof ? -1 : di;
            }
            if (magic != BlockMagic) return -1;
            di = DecodeBlock(blockSize, bwt, tt, dst, di);
            if (di < 0) return -1;
        }
    }

    int DecodeBlock(int blockSize, byte[] bwt, uint[] tt, Span<byte> dst, int di)
    {
        ReadBits(16); ReadBits(16); // block CRC
        if (ReadBits(1) != 0) return -1; // randomized blocks are deprecated
        int origPtr = ReadBits(24);

        var seqToUnseq = new byte[256];
        int nInUse = 0;
        int inUse16 = ReadBits(16);
        for (int i = 0; i < 16; i++)
        {
            if ((inUse16 & (1 << (15 - i))) == 0) continue;
            int mask = ReadBits(16);
            for (int j = 0; j < 16; j++)
                if ((mask & (1 << (15 - j))) != 0)
                    seqToUnseq[nInUse++] = (byte)(i * 16 + j);
        }
        if (eof || nInUse == 0) return -1;

        int alphaSize = nInUse + 2;
        int nGroups = ReadBits(3);
        int nSelectors = ReadBits(15);
        if (eof || nGroups < 2 || nGroups > MaxGroups || nSelectors < 1 || nSelectors > MaxSelectors) return -1;

        var selectors = ReadSelectors(nGroups, nSelectors);
        if (selectors is null) return -1;

        var minLens = new int[nGroups];
        var limits = new int[nGroups][];
        var bases = new int[nGroups][];
        var perms = new int[nGroups][];
        for (int g = 0; g < nGroups; g++)
        {
            if (!ReadHuffmanTable(alphaSize, out minLens[g], out limits[g], out bases[g], out perms[g]))
                return -1;
        }

        var cftab = new int[256];
        int nBlock = DecodeSymbols(blockSize, alphaSize, nInUse, seqToUnseq, selectors, minLens, limits, bases, perms, bwt, cftab);
        if (nBlock < 0 || origPtr < 0 || origPtr >= nBlock) return -1;

        return InverseBwtAndRle(bwt, tt, cftab, nBlock, origPtr, dst, di);
    }

    byte[] ReadSelectors(int nGroups, int nSelectors)
    {
        var mtf = new byte[nGroups];
        for (int i = 0; i < nGroups; i++) mtf[i] = (byte)i;
        var selectors = new byte[nSelectors];
        for (int i = 0; i < nSelectors; i++)
        {
            int j = 0;
            while (ReadBits(1) == 1)
            {
                j++;
                if (j >= nGroups || eof) return null;
            }
            byte v = mtf[j];
            for (int k = j; k > 0; k--) mtf[k] = mtf[k - 1];
            mtf[0] = v;
            selectors[i] = v;
        }
        return eof ? null : selectors;
    }

    bool ReadHuffmanTable(int alphaSize, out int minLen, out int[] limit, out int[] baseT, out int[] perm)
    {
        minLen = 20;
        limit = null; baseT = null; perm = null;
        var lens = new int[alphaSize];
        int maxLen = 0;
        int curr = ReadBits(5);
        if (eof || curr < 1 || curr > 20) return false;

        for (int i = 0; i < alphaSize; i++)
        {
            while (ReadBits(1) == 1)
            {
                curr += ReadBits(1) == 0 ? 1 : -1;
                if (eof || curr < 1 || curr > 20) return false;
            }
            lens[i] = curr;
            if (curr < minLen) minLen = curr;
            if (curr > maxLen) maxLen = curr;
        }

        perm = new int[alphaSize];
        int pp = 0;
        for (int l = minLen; l <= maxLen; l++)
            for (int i = 0; i < alphaSize; i++)
                if (lens[i] == l) perm[pp++] = i;

        baseT = new int[23];
        limit = new int[23];
        for (int i = 0; i < alphaSize; i++) baseT[lens[i] + 1]++;
        for (int i = 1; i < 23; i++) baseT[i] += baseT[i - 1];

        int vec = 0;
        for (int i = minLen; i <= maxLen; i++)
        {
            vec += baseT[i + 1] - baseT[i];
            limit[i] = vec - 1;
            vec <<= 1;
        }
        for (int i = minLen + 1; i <= maxLen; i++)
            baseT[i] = ((limit[i - 1] + 1) << 1) - baseT[i];
        return !eof;
    }

    int DecodeSymbols(int blockSize, int alphaSize, int nInUse, byte[] seqToUnseq, byte[] selectors,
        int[] minLens, int[][] limits, int[][] bases, int[][] perms, byte[] bwt, int[] cftab)
    {
        var mtf = new byte[nInUse];
        for (int i = 0; i < nInUse; i++) mtf[i] = (byte)i;
        int eob = alphaSize - 1;
        int nBlock = 0, groupNo = -1, groupPos = 0, g = 0;

        int NextSym()
        {
            if (groupPos == 0)
            {
                groupNo++;
                if (groupNo >= selectors.Length) return -1;
                g = selectors[groupNo];
                groupPos = 50;
            }
            groupPos--;
            int zn = minLens[g];
            int zvec = ReadBits(zn);
            while (zvec > limits[g][zn])
            {
                zn++;
                if (zn > 20 || eof) return -1;
                zvec = (zvec << 1) | ReadBits(1);
            }
            int idx = zvec - bases[g][zn];
            return (uint)idx < (uint)alphaSize ? perms[g][idx] : -1;
        }

        int sym = NextSym();
        while (sym != eob)
        {
            if (sym < 0) return -1;
            if (sym <= 1)
            {
                int run = 0, power = 1;
                while (sym <= 1)
                {
                    if (power > blockSize) return -1;
                    run += (sym + 1) * power;
                    if (run > blockSize - nBlock) return -1;
                    power <<= 1;
                    sym = NextSym();
                    if (sym < 0) return -1;
                }
                byte ch = seqToUnseq[mtf[0]];
                cftab[ch] += run;
                bwt.AsSpan(nBlock, run).Fill(ch);
                nBlock += run;
                continue;
            }

            if (nBlock >= blockSize) return -1;
            int idx = sym - 1;
            byte uc = mtf[idx];
            for (int k = idx; k > 0; k--) mtf[k] = mtf[k - 1];
            mtf[0] = uc;
            byte b = seqToUnseq[uc];
            cftab[b]++;
            bwt[nBlock++] = b;
            sym = NextSym();
        }
        return nBlock;
    }

    static int InverseBwtAndRle(byte[] bwt, uint[] tt, int[] cftab, int nBlock, int origPtr, Span<byte> dst, int di)
    {
        int sum = 0;
        for (int i = 0; i < 256; i++) { int tmp = cftab[i]; cftab[i] = sum; sum += tmp; }
        for (int i = 0; i < nBlock; i++) tt[cftab[bwt[i]]++] = (uint)i;

        uint tPos = tt[origPtr];
        int prev = -1, run = 0;
        for (int i = 0; i < nBlock; i++)
        {
            byte b = bwt[tPos];
            tPos = tt[tPos];
            if (run == 4)
            {
                if (b > dst.Length - di) return -1;
                dst.Slice(di, b).Fill((byte)prev);
                di += b;
                prev = -1;
                run = 0;
            }
            else
            {
                if (di >= dst.Length) return -1;
                dst[di++] = b;
                if (b == prev) run++;
                else { prev = b; run = 1; }
            }
        }
        return di;
    }

    int ReadBits(int count)
    {
        while (bitCount < count)
        {
            if (pos >= end) { eof = true; return 0; }
            bitBuf = (bitBuf << 8) | src[pos++];
            bitCount += 8;
        }
        bitCount -= count;
        return (int)((bitBuf >> bitCount) & ((1UL << count) - 1));
    }
}
