// THERM-14 (docs/THERMALS.md): the Flydigi BS-series cooler's HID frame format, ported from THRM
// (github.com/Darkaxt/THRM, a fork of TIANLI0/THRM, internal/deviceproto; MIT).
namespace Pathweft.Hardware.Cooler;

internal static class Cmd
{
    public const byte FirmwareVersion = 0x01, ConfigState = 0x02, Initialize = 0x03, DeviceId = 0x04, ClearLatch = 0x05,
        FactoryReset = 0x06, Capability = 0x07, FixedGear = 0x08, RuntimeProfile = 0x09, IdentityBlock = 0x0B,
        PowerOnStart = 0x0C, SmartStartStop = 0x0D, RealtimeRpm = 0x21, RpmState = 0x22, EnterRealtime = 0x23,
        ExitRealtime = 0x24, WorkMode = 0x25, GearRpm = 0x26, GearTable = 0x27, RgbInit = 0x41, RgbChunk = 0x42,
        RgbCommit = 0x43, RgbPreset = 0x44, RgbStatus = 0x45, RgbEnable = 0x46, RgbFrame = 0x47, GearLight = 0x48,
        Status = 0xEF;
}

internal readonly record struct Frame(byte Command, byte[] Payload, bool ChecksumOk);

/// THERM-53: explicit protocol family and session transport (never a synthetic PID).
internal enum CoolerFamily { Bs23, Bs1 }

internal enum CoolerTransport { Usb, Ble }

internal static class CoolerProtocol
{
    public const ushort VendorId = 0x37D7;
    public const ushort Bs1VendorId = 0x04A0, Bs1ProductId = 0x2501;
    public const ushort Bs2 = 0x1001, Bs2Pro = 0x1002, Bs3 = 0x1003, Bs3Pro = 0x1004;
    /// THRM's connection priority (device.go supportedHIDProductIDs).
    public static readonly ushort[] Products = [Bs2Pro, Bs3, Bs3Pro, Bs2];
    public const byte ReportId = 0x02;
    /// The report every command is sent in, report ID included. The firmware's Bluetooth HID branch accepts exactly 24 bytes
    /// after the report ID, so light frames use the same length (THRM debug.go hidLightReportLen).
    public const int ReportLength = 25;
    /// 256-byte RGB stream buffer / 10 bytes per 0x47 frame: indices 0..24 are safe; the firmware checks neither bound.
    public const int RgbFrameLimit = 25;

    public static string Model(ushort product) => product switch
    {
        Bs2 => "BS2", Bs2Pro => "BS2 Pro", Bs3 => "BS3", Bs3Pro => "BS3 Pro", _ => "Unknown",
    };

    public static byte Checksum(byte command, ReadOnlySpan<byte> payload)
    {
        int sum = command + 2 + payload.Length;
        foreach (byte b in payload) sum += b;
        return (byte)sum;
    }

    /// `02 5A A5 cmd len payload checksum` zero-padded to the report length; len = payload + 2.
    public static byte[] Report(byte command, ReadOnlySpan<byte> payload, int length)
    {
        Validate(command, payload);
        int needed = 1 + 5 + payload.Length;
        var report = new byte[Math.Max(length, needed)];
        report[0] = ReportId; report[1] = 0x5A; report[2] = 0xA5; report[3] = command; report[4] = (byte)(2 + payload.Length);
        payload.CopyTo(report.AsSpan(5));
        report[5 + payload.Length] = Checksum(command, payload);
        return report;
    }

    /// Refuses the frames that make the firmware write out of bounds (THRM protocol.go ValidateOutboundFrame).
    public static void Validate(byte command, ReadOnlySpan<byte> payload)
    {
        switch (command)
        {
            case Cmd.RgbFrame when payload.Length < 1 || payload[0] >= RgbFrameLimit:
                throw new ArgumentException("0x47 frame index out of the firmware buffer");
            case Cmd.GearRpm when payload.Length < 1 || payload[0] > 3:
                throw new ArgumentException("0x26 gear index outside 0..3");
            case Cmd.FixedGear when payload.Length < 1 || payload[0] is < 1 or > 4:
                throw new ArgumentException("0x08 gear outside 1..4");
        }
    }

    /// Accepts the magic at offset 0 or 1 (after a report ID); trailing padding is ignored.
    public static bool TryParse(ReadOnlySpan<byte> data, out Frame frame)
    {
        frame = default;
        int offset;
        if (data.Length >= 2 && data[0] == 0x5A && data[1] == 0xA5) offset = 0;
        else if (data.Length >= 3 && data[1] == 0x5A && data[2] == 0xA5) offset = 1;
        else return false;
        if (data.Length < offset + 5) return false;
        int length = data[offset + 3];
        if (length < 2 || data.Length < offset + 2 + length + 1) return false;
        int checksumIndex = offset + 2 + length;
        int sum = 0;
        for (int i = offset + 2; i < checksumIndex; i++) sum += data[i];
        frame = new Frame(data[offset + 2], data.Slice(offset + 4, length - 2).ToArray(), (byte)sum == data[checksumIndex]);
        return true;
    }

    /// Low nibble of the status gear byte: 8/A/C/E = gears 1..4 (quiet, standard, performance, extreme); 0 unknown.
    public static int SelectedGear(byte value) => (value & 0x0F) switch { 0x8 => 1, 0xA => 2, 0xC => 3, 0xE => 4, _ => 0 };

    /// The highest gear 0x08 really selects for a controller capability tier (it still acknowledges the others).
    public static int MaxFixedGear(int tier) => tier == 1 ? 3 : 4;
    /// The highest gear 0x26 really selects for a controller capability tier.
    public static int MaxGearRpmGear(int tier) => tier switch { 1 => 2, 2 => 3, _ => 4 };

    /// THRM's reported maximum (frontend lib/manualGearPresets.ts getReportedMaxRpm, components/DeviceStatus.tsx): the
    /// status byte's max-gear code follows the cooler's power: 2,760 RPM on the standard ceiling, 3,300 on the strong one
    /// (THRM: "Use a PD 27W charger to unlock the upper limit"), 4,000 with the overclock ceiling unlocked. BS2 and BS3
    /// stop at 3,300; an unmapped code takes the extreme gear slot's speed; before any status, 4,000 (THERM-24, S207).
    public static int TopRpm(ushort product, int maxCode, int[] gearTable)
    {
        if (product is Bs2 or Bs3) return 3300;
        int mapped = maxCode switch { 0x2 or 0x3 or 0xA => 2760, 0x4 or 0xC => 3300, 0x6 or 0xE => 4000, _ => 0 };
        if (mapped > 0) return mapped;
        return maxCode >= 0 && gearTable is { Length: >= 4 } && gearTable[3] > 0 ? gearTable[3] : 4000;
    }

    /// The highest gear a status max-gear code allows (THRM DecodeGearSetting, with getReportedMaxRpm's extra codes).
    public static int MaxGearOf(int maxCode) => maxCode switch { 0x2 or 0x3 or 0xA => 2, 0x4 or 0xC => 3, 0x6 or 0xE => 4, _ => 0 };

    public static string AckName(byte command, byte status) => status switch
    {
        1 => "success",
        5 when command == Cmd.Initialize => "already initialized",
        2 when command == Cmd.RealtimeRpm => "realtime mode is not active",
        3 when command == Cmd.EnterRealtime => "already in realtime mode",
        2 when command == Cmd.ExitRealtime => "already outside realtime mode",
        5 when command == Cmd.RgbInit => "RGB stream buffer unavailable",
        5 => "busy or unavailable",
        _ => "invalid or rejected",
    };
}
