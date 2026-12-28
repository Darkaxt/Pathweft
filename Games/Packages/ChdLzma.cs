// GAME-04, GAME-10 (docs/GAMES.md, docs/GAMES-PICTURES.md): raw LZMA and LZMA2 decoder for CHD, WIA and RVZ.
// Written from the public LZMA / LZMA2 specification (7-Zip SDK).
namespace FileExplorer.Games;

internal sealed class ChdLzma
{
    const int MaxPb = 4, States = 12, LenToPos = 4;
    const int IsMatch = 0, IsRep = IsMatch + (States << MaxPb), IsRepG0 = IsRep + States, IsRepG1 = IsRepG0 + States,
        IsRepG2 = IsRepG1 + States, IsRep0Long = IsRepG2 + States, PosSlot = IsRep0Long + (States << MaxPb),
        SpecPos = PosSlot + (LenToPos << 6), Align = SpecPos + 115, LenCoder = Align + 16, RepLenCoder = LenCoder + 514,
        Literal = RepLenCoder + 514;

    readonly byte[] src;
    ushort[] probs;
    int lc, lp, pb, posMask, lpMask;
    uint range = 0xFFFFFFFFu, code;
    int at, endAt, state;
    uint rep0, rep1, rep2, rep3;
    /// The data ended before the output did: what comes after is worthless.
    bool cut;

    ChdLzma(byte[] src, int lc, int lp, int pb)
    {
        this.src = src;
        endAt = src.Length;
        SetProps(lc, lp, pb);
        ResetState();
    }

    void SetProps(int newLc, int newLp, int newPb)
    {
        lc = newLc;
        lp = newLp;
        pb = newPb;
        posMask = (1 << pb) - 1;
        lpMask = (1 << lp) - 1;
        probs = new ushort[Literal + (768 << (lc + lp))];
    }

    void ResetState()
    {
        state = 0;
        rep0 = rep1 = rep2 = rep3 = 0;
        Array.Fill(probs, (ushort)1024);
    }

    internal static long WorkspaceBytes(int lc, int lp) => (long)(Literal + (768 << (lc + lp))) * sizeof(ushort);
    internal const long MaxLzma2Workspace = (long)(Literal + (768 << 4)) * sizeof(ushort);

    bool InitRange(int offset, int length)
    {
        if (length < 5 || offset < 0 || offset > src.Length - length || src[offset] != 0) return false;
        range = 0xFFFFFFFFu;
        code = GameText.U32Big(src, offset + 1);
        at = offset + 5;
        endAt = offset + length;
        cut = false;
        return true;
    }

    /// How many bytes came out; -1 for damaged data. CHD uses lc 3, lp 0, pb 2.
    internal static int Decode(ReadOnlySpan<byte> src, Span<byte> dst) => Decode(src.ToArray(), 0, src.Length, dst, lc: 3, lp: 0, pb: 2);

    /// Raw LZMA with explicit lc, lp, pb; -1 for damaged data.
    internal static int Decode(byte[] src, Span<byte> dst, int lc, int lp, int pb) =>
        src is null ? -1 : Decode(src, 0, src.Length, dst, lc, lp, pb);

    internal static int Decode(byte[] src, int offset, int length, Span<byte> dst, int lc, int lp, int pb)
    {
        if (lc < 0 || lc > 8 || lp < 0 || lp > 4 || pb < 0 || pb > 4) return -1;
        if (src is null || offset < 0 || length < 5 || offset > src.Length - length || src[offset] != 0 || dst.IsEmpty) return -1;
        var dec = new ChdLzma(src, lc, lp, pb);
        return dec.InitRange(offset, length) ? dec.Run(dst, 0, dst.Length, 0) : -1;
    }

    /// LZMA2 stream framing over raw LZMA chunks; -1 for damaged data.
    internal static int DecodeLzma2(byte[] src, Span<byte> dst) => src is null ? -1 : DecodeLzma2(src, 0, src.Length, dst);

    internal static int DecodeLzma2(byte[] src, int offset, int length, Span<byte> dst)
    {
        if (src is null || offset < 0 || length <= 0 || offset > src.Length - length) return -1;
        ChdLzma dec = null;
        int si = offset, end = offset + length, di = 0, dictStart = 0;
        bool needDictReset = true, needProps = true;

        while (si < end)
        {
            byte ctrl = src[si++];
            if (ctrl == 0) return di;

            if (ctrl == 1 || ctrl == 2)
            {
                if (ctrl == 1) { dictStart = di; needDictReset = false; }
                else if (needDictReset) return -1;
                if (si + 2 > end) return -1;
                int size = ((src[si] << 8) | src[si + 1]) + 1;
                si += 2;
                if (size > end - si || size > dst.Length - di) return -1;
                src.AsSpan(si, size).CopyTo(dst.Slice(di, size));
                si += size;
                di += size;
                continue;
            }

            if (ctrl < 0x80) return -1;
            int mode = (ctrl >> 5) & 3;
            if (mode == 3) { dictStart = di; needDictReset = false; }
            else if (needDictReset) return -1;
            if (mode < 2 && needProps) return -1;

            if (si + 4 > end) return -1;
            int unpacked = (((ctrl & 0x1F) << 16) | (src[si] << 8) | src[si + 1]) + 1;
            int packed = ((src[si + 2] << 8) | src[si + 3]) + 1;
            si += 4;
            if (unpacked > dst.Length - di) return -1;

            if (mode >= 2)
            {
                if (si >= end) return -1;
                int prop = src[si++];
                if (prop >= 225) return -1;
                int cLc = prop % 9; prop /= 9;
                int cLp = prop % 5, cPb = prop / 5;
                if (cLc + cLp > 4) return -1;
                if (dec is null) dec = new ChdLzma(src, cLc, cLp, cPb);
                else { dec.SetProps(cLc, cLp, cPb); dec.ResetState(); }
                needProps = false;
            }
            else if (mode == 1) dec.ResetState();

            if (packed > end - si || !dec.InitRange(si, packed)) return -1;
            int got = dec.Run(dst, di, di + unpacked, dictStart);
            if (got != unpacked) return -1;
            si += packed;
            di += unpacked;
        }
        return -1;
    }

    int Run(Span<byte> dst, int start, int end, int dictStart)
    {
        int di = start;
        while (di < end)
        {
            int posState = (di - dictStart) & posMask;
            if (Bit(IsMatch + (state << pb) + posState) == 0)
            {
                if (state >= 7 && rep0 >= (uint)(di - dictStart)) return -1;
                byte before = di > dictStart ? dst[di - 1] : (byte)0;
                int matched = state >= 7 ? dst[di - 1 - (int)rep0] : -1;
                dst[di] = ReadLiteral(di - dictStart, before, matched);
                di++;
                state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
            }
            else
            {
                int length = Bit(IsRep + state) == 1 ? Repeat(posState) : Match(posState);
                if (cut) return -1;
                if (rep0 == 0xFFFFFFFFu) break; // the end mark
                if (rep0 >= (uint)(di - dictStart) || length > end - di) return -1;
                for (int from = di - 1 - (int)rep0; length > 0; length--) dst[di++] = dst[from++];
            }
            if (cut) return -1;
        }
        return di - start;
    }

    /// One of the last four distances again; the length to copy.
    int Repeat(int posState)
    {
        if (Bit(IsRepG0 + state) == 0)
        {
            if (Bit(IsRep0Long + (state << pb) + posState) == 0) { state = state < 7 ? 9 : 11; return 1; }
        }
        else
        {
            uint distance;
            if (Bit(IsRepG1 + state) == 0) distance = rep1;
            else
            {
                if (Bit(IsRepG2 + state) == 0) distance = rep2;
                else { distance = rep3; rep3 = rep2; }
                rep2 = rep1;
            }
            rep1 = rep0; rep0 = distance;
        }
        int length = Length(RepLenCoder, posState) + 2;
        state = state < 7 ? 8 : 11;
        return length;
    }

    /// A new distance; the length to copy.
    int Match(int posState)
    {
        rep3 = rep2; rep2 = rep1; rep1 = rep0;
        int length = Length(LenCoder, posState) + 2;
        state = state < 7 ? 7 : 10;
        int slot = Tree(PosSlot + (Math.Min(length - 2, LenToPos - 1) << 6), 6);
        if (slot < 4) { rep0 = (uint)slot; return length; }
        int direct = (slot >> 1) - 1;
        rep0 = (uint)(2 | (slot & 1)) << direct;
        if (slot < 14) rep0 += (uint)ReverseTree(SpecPos + (int)rep0 - slot, direct);
        else rep0 += (Direct(direct - 4) << 4) + (uint)ReverseTree(Align, 4);
        return length;
    }

    /// matched: the byte the last distance points at, or -1.
    byte ReadLiteral(int pos, byte before, int matched)
    {
        int litState = ((pos & lpMask) << lc) | (before >> (8 - lc));
        int probability = Literal + 768 * litState, symbol = 1;
        while (matched >= 0 && symbol < 0x100)
        {
            int expected = (matched >> 7) & 1;
            matched = (matched << 1) & 0xFF;
            int bit = Bit(probability + ((1 + expected) << 8) + symbol);
            symbol = (symbol << 1) | bit;
            if (bit != expected) break;
        }
        while (symbol < 0x100) symbol = (symbol << 1) | Bit(probability + symbol);
        return (byte)symbol;
    }

    int Length(int coder, int posState) =>
        Bit(coder) == 0 ? Tree(coder + 2 + (posState << 3), 3)
        : Bit(coder + 1) == 0 ? 8 + Tree(coder + 130 + (posState << 3), 3)
        : 16 + Tree(coder + 258, 8);

    int Tree(int start, int bits)
    {
        int node = 1;
        for (int i = 0; i < bits; i++) node = (node << 1) | Bit(start + node);
        return node - (1 << bits);
    }

    int ReverseTree(int start, int bits)
    {
        int node = 1, value = 0;
        for (int i = 0; i < bits; i++)
        {
            int bit = Bit(start + node);
            node = (node << 1) | bit;
            value |= bit << i;
        }
        return value;
    }

    uint Direct(int bits)
    {
        uint value = 0;
        for (; bits > 0; bits--)
        {
            range >>= 1;
            bool one = code >= range;
            if (one) code -= range;
            value = (value << 1) | (one ? 1u : 0u);
            Refill();
        }
        return value;
    }

    int Bit(int index)
    {
        uint probability = probs[index], bound = (range >> 11) * probability;
        int bit;
        if (code < bound) { range = bound; probs[index] = (ushort)(probability + ((2048 - probability) >> 5)); bit = 0; }
        else { range -= bound; code -= bound; probs[index] = (ushort)(probability - (probability >> 5)); bit = 1; }
        Refill();
        return bit;
    }

    void Refill()
    {
        if (range >= 0x01000000u) return;
        range <<= 8;
        code <<= 8;
        if (at < endAt) code |= src[at++];
        else cut = true;
    }
}
