// GAME-04 (docs/GAMES.md): PARAM.SFO, what a PSP disc and a Vita package say of themselves.
using System.Text;

namespace FileExplorer.Games;

internal static class ParamSfo
{
    internal static Dictionary<string, string> Parse(byte[] data)
    {
        if (data is null || data.Length < 20) return null;
        if (data[0] != 0x00 || data[1] != (byte)'P' || data[2] != (byte)'S' || data[3] != (byte)'F')
            return null;

        uint keyTable = GameText.U32(data, 8);
        uint dataTable = GameText.U32(data, 12);
        uint count = GameText.U32(data, 16);
        if (count > 1024 || keyTable >= (uint)data.Length || dataTable > (uint)data.Length)
            return null;
        if (20L + count * 16L > data.Length) return null;

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            int e = 20 + i * 16;
            ushort keyOff = GameText.U16(data, e);
            ushort fmt = GameText.U16(data, e + 2);
            uint len = GameText.U32(data, e + 4);
            uint dataOff = GameText.U32(data, e + 12);

            long kPos = (long)keyTable + keyOff;
            if (kPos >= data.Length) continue;
            int kEnd = Array.IndexOf(data, (byte)0, (int)kPos);
            if (kEnd < 0) kEnd = data.Length;
            string key = Encoding.ASCII.GetString(data, (int)kPos, kEnd - (int)kPos);

            long dPos = (long)dataTable + dataOff;
            if (dPos < 0 || dPos > data.Length || len > (uint)(data.Length - dPos)) continue;

            if (fmt is 0x0004 or 0x0204)
            {
                string val = GameText.Clean(data.AsSpan((int)dPos, (int)len), Encoding.UTF8);
                if (val is not null) map[key] = val;
            }
            else if (fmt == 0x0404 && len >= 4)
            {
                map[key] = GameText.U32(data, (int)dPos).ToString();
            }
        }
        return map;
    }
}
