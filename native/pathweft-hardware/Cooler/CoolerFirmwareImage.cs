// THERM-54 (docs/THERMALS-COOLER.md): WCH CH59x chip definitions and Intel HEX / raw firmware image parser.
// Ported from THRM (https://github.com/TIANLI0/THRM, commit 695dfb5, internal/fwflash/firmware.go and chip.go; MIT)
// which credits ch32-rs/wchisp.
using System.Globalization;
using System.IO;
using System.Text;

namespace Pathweft.Hardware.Cooler;

internal sealed record CoolerFirmwareChip(string Name, byte ChipId, byte DeviceType, uint FlashSize, uint EepromSize)
{
    internal static readonly CoolerFirmwareChip[] Known =
    [
        new("CH591", 0x91, 0x22, 196608, 32768),
        new("CH592", 0x92, 0x22, 458752, 32768),
    ];

    internal static CoolerFirmwareChip Find(byte chipId, byte deviceType)
        => Array.Find(Known, c => c.ChipId == chipId && c.DeviceType == deviceType);

    internal int UidSize => DeviceType == 0x11 ? 4 : 8;
    internal uint MinEraseSectors => DeviceType == 0x10 ? 4u : 8u;
    internal bool SupportsCodeFlashProtect => DeviceType is 0x14 or 0x15 or 0x17 or 0x18 or 0x19 or 0x20;
}

internal static class CoolerFirmwareImage
{
    internal const int SectorSize = 1024;
    internal const int MaxImageSpan = 1024 * 1024;
    internal const int MaxDownloadBytes = 2 * 1024 * 1024;

    internal static bool LooksLikeIntelHex(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            if (b is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t') continue;
            return b == (byte)':';
        }
        return false;
    }

    internal static byte[] LoadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("No firmware file path was given.");
        var info = new FileInfo(path);
        if (!info.Exists) throw new InvalidOperationException("The firmware file does not exist.");
        if (info.Length == 0) throw new InvalidOperationException("The firmware file is empty.");
        if (info.Length > MaxDownloadBytes) throw new InvalidOperationException($"The firmware file exceeds the {MaxDownloadBytes} byte limit.");
        return ParseBytes(File.ReadAllBytes(path));
    }

    internal static byte[] ParseBytes(byte[] data)
    {
        if (data == null || data.Length == 0) throw new InvalidOperationException("Firmware image is empty.");
        return LooksLikeIntelHex(data) ? ParseIntelHex(data) : data;
    }

    internal static byte[] ParseIntelHex(byte[] data)
    {
        var mem = new Dictionary<uint, byte>();
        uint baseAddr = 0;
        using var reader = new StringReader(Encoding.ASCII.GetString(data));
        string rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] != ':') continue;
            byte[] b;
            try { b = Convert.FromHexString(line.AsSpan(1)); }
            catch (FormatException) { throw new InvalidOperationException("Intel HEX line has invalid hexadecimal data."); }
            if (b.Length < 5) throw new InvalidOperationException("Intel HEX line is too short.");

            byte sum = 0;
            foreach (byte x in b) sum += x;
            if (sum != 0) throw new InvalidOperationException("Intel HEX line checksum failed.");

            int count = b[0];
            if (b.Length != count + 5) throw new InvalidOperationException("Intel HEX line length does not match byte count.");

            uint addr = ((uint)b[1] << 8) | b[2];
            byte rtype = b[3];
            if ((rtype == 0x02 || rtype == 0x04) && count != 2)
                throw new InvalidOperationException("Intel HEX extended address record has invalid length.");

            switch (rtype)
            {
                case 0x00:
                    for (int i = 0; i < count; i++) mem[baseAddr + addr + (uint)i] = b[4 + i];
                    break;
                case 0x01:
                    goto done;
                case 0x02:
                    baseAddr = (((uint)b[4] << 8) | b[5]) << 4;
                    break;
                case 0x04:
                    baseAddr = (((uint)b[4] << 8) | b[5]) << 16;
                    break;
            }
        }
    done:
        if (mem.Count == 0) throw new InvalidOperationException("Intel HEX file contains no data records.");
        uint lo = uint.MaxValue, hi = 0;
        foreach (uint a in mem.Keys)
        {
            if (a < lo) lo = a;
            if (a > hi) hi = a;
        }
        ulong span = (ulong)hi - lo;
        if (span >= MaxImageSpan)
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                "Intel HEX address span (0x{0:X8}-0x{1:X8}) exceeds the 1 MiB limit.", lo, hi));

        byte[] flattened = new byte[span + 1];
        Array.Fill(flattened, (byte)0xFF);
        foreach (var kv in mem) flattened[kv.Key - lo] = kv.Value;
        return flattened;
    }

    internal static void ValidateBasic(byte[] raw)
    {
        if (raw == null || raw.Length == 0) throw new InvalidOperationException("Firmware image is empty.");
        foreach (byte b in raw)
            if (b != 0x00 && b != 0xFF) return;
        throw new InvalidOperationException("Firmware image contains only blank bytes (0x00/0xFF).");
    }

    internal static void ValidateForChip(byte[] raw, CoolerFirmwareChip chip)
    {
        ValidateBasic(raw);
        if (chip.FlashSize > 0 && (uint)raw.Length > chip.FlashSize)
            throw new InvalidOperationException($"Firmware image ({raw.Length} bytes) exceeds {chip.Name} code flash size ({chip.FlashSize} bytes).");
    }

    internal static byte[] PadToSectorBoundary(byte[] raw)
    {
        int rem = raw.Length % SectorSize;
        if (rem == 0) return raw;
        byte[] padded = new byte[raw.Length + (SectorSize - rem)];
        Buffer.BlockCopy(raw, 0, padded, 0, raw.Length);
        return padded;
    }
}
