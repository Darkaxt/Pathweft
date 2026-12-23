// GAME-04 (docs/GAMES.md): raw LZMA (lc 3, lp 0, pb 2) of the lzma and cdlz hunks of a CHD.
// Written from the public LZMA specification.
namespace FileExplorer.Games;

internal sealed class ChdLzma
{
    const int Lc = 3, Pb = 2, PosMask = (1 << Pb) - 1, States = 12, LenToPos = 4;
    const int IsMatch = 0, IsRep = IsMatch + (States << Pb), IsRepG0 = IsRep + States, IsRepG1 = IsRepG0 + States,
        IsRepG2 = IsRepG1 + States, IsRep0Long = IsRepG2 + States, PosSlot = IsRep0Long + (States << Pb),
        SpecPos = PosSlot + (LenToPos << 6), Align = SpecPos + 115, LenCoder = Align + 16, RepLenCoder = LenCoder + 514,
        Literal = RepLenCoder + 514;

    readonly byte[] src;
    readonly ushort[] probs = new ushort[Literal + (768 << Lc)];
    uint range = 0xFFFFFFFFu, code;
    int at = 5, state;
    uint rep0, rep1, rep2, rep3;
    /// The data ended before the output did: what comes after is worthless.
    bool cut;

    ChdLzma(byte[] src)
    {
        this.src = src;
        code = GameText.U32Big(src, 1);
        Array.Fill(probs, (ushort)1024);
    }

    /// How many bytes came out; -1 for damaged data.
    internal static int Decode(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        if (src.Length < 5 || src[0] != 0 || dst.IsEmpty) return -1;
        return new ChdLzma(src.ToArray()).Run(dst);
    }

    int Run(Span<byte> dst)
    {
        int di = 0;
        while (di < dst.Length)
        {
            int posState = di & PosMask;
            if (Bit(IsMatch + (state << Pb) + posState) == 0)
            {
                if (state >= 7 && rep0 >= (uint)di) return -1;
                dst[di] = ReadLiteral(di > 0 ? dst[di - 1] : (byte)0, state >= 7 ? dst[di - 1 - (int)rep0] : -1);
                di++;
                state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
            }
            else
            {
                int length = Bit(IsRep + state) == 1 ? Repeat(posState) : Match(posState);
                if (cut) return -1;
                if (rep0 == 0xFFFFFFFFu) break; // the end mark
                if (rep0 >= (uint)di || length > dst.Length - di) return -1;
                for (int from = di - 1 - (int)rep0; length > 0; length--) dst[di++] = dst[from++];
            }
            if (cut) return -1;
        }
        return di;
    }

    /// One of the last four distances again; the length to copy.
    int Repeat(int posState)
    {
        if (Bit(IsRepG0 + state) == 0)
        {
            if (Bit(IsRep0Long + (state << Pb) + posState) == 0) { state = state < 7 ? 9 : 11; return 1; }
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
    byte ReadLiteral(byte before, int matched)
    {
        int probability = Literal + 768 * (before >> (8 - Lc)), symbol = 1;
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
        if (at < src.Length) code |= src[at++];
        else cut = true;
    }
}
