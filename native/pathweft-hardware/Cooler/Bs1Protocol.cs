// THERM-53 (docs/THERMALS-COOLER.md): BS1 wire protocol, USB 32-byte envelope and EF status decoder, ported from THRM
// (github.com/TIANLI0/THRM, commit 695dfb5, internal/deviceproto/protocol.go, internal/device/bs1_hid.go, ble.go; MIT).
namespace Pathweft.Hardware.Cooler;

internal static class Bs1Protocol
{
    public const ushort VendorId = CoolerProtocol.Bs1VendorId;
    public const ushort ProductId = CoolerProtocol.Bs1ProductId;
    public const ushort MinVendorUsagePage = 0xFF00;
    public const string ProductNameMatch = "Flydigi BS1";
    public const byte UsbReportId = 0x01;
    public const int UsbReportLength = 32;
    public const int MaxRpm = 5000;
    public const int WakeRpm = 1700;
    public const int EnterRealtimeWaitMs = 50;
    public const int WakeKickWaitMs = 450;
    public const int HeartbeatIntervalMs = 3000;
    public const int HidProbeTimeoutMs = 2000;
    public const int HidNoDataTimeoutMs = 20000;
    public const int HidCloseWaitMs = 3000;
    public const int HidReadPollMs = 100;

    /// Nominal gear speeds for BS1: Quiet 1,300, Standard 2,100, Strong 2,800, Overclock 3,500 RPM.
    public static readonly int[] NominalGearRpm = [1300, 2100, 2800, 3500];

    /// Builds a raw BS1 frame: `5A A5 cmd len payload sum`, with `len = payload.Length + 2` and `sum = (cmd + len + sum(payload)) & 0xFF`.
    public static byte[] BuildFrame(byte command, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 253) throw new ArgumentException("BS1 payload too long.");
        byte len = (byte)(payload.Length + 2);
        var frame = new byte[5 + payload.Length];
        frame[0] = 0x5A;
        frame[1] = 0xA5;
        frame[2] = command;
        frame[3] = len;
        payload.CopyTo(frame.AsSpan(4));
        int sum = command + len;
        foreach (byte b in payload) sum += b;
        frame[^1] = (byte)sum;
        return frame;
    }

    /// Wraps a raw BS1 frame in the 32-byte USB HID output report: byte 0 = 0x01, frame without checksum at offset 1,
    /// zero padding, checksum at byte 31. Rejects frame length < 2 or >= 32.
    public static byte[] BuildUsbReport(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 2 || frame.Length >= UsbReportLength)
            throw new ArgumentException($"BS1 USB frame length must be 2..{UsbReportLength - 1}, got {frame.Length}.");
        var report = new byte[UsbReportLength];
        report[0] = UsbReportId;
        frame[..^1].CopyTo(report.AsSpan(1));
        report[UsbReportLength - 1] = frame[^1];
        return report;
    }

    /// Parses an incoming BS1 frame (BLE raw at offset 0, or USB RX with optional leading report ID 0x03 at offset 0,
    /// magic 5A A5 at offset 0 or 1, checksum in-frame, trailing padding ignored).
    public static bool TryParseIncoming(ReadOnlySpan<byte> data, out Frame frame)
        => CoolerProtocol.TryParse(data, out frame);

    public static byte[] GearFrame(int gear)
    {
        if (gear is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(gear), "BS1 gear must be 1..4.");
        return BuildFrame(Cmd.FixedGear, [(byte)gear]);
    }

    public static byte[] EnterRealtimeFrame() => BuildFrame(Cmd.EnterRealtime, []);

    public static byte[] RealtimeRpmFrame(int rpm)
    {
        if (rpm is < 0 or > MaxRpm) throw new ArgumentOutOfRangeException(nameof(rpm), "BS1 RPM must be 0..5000.");
        return BuildFrame(Cmd.RealtimeRpm, [(byte)rpm, (byte)(rpm >> 8)]);
    }

    public static byte[] KeepaliveFrame() => BuildFrame(Cmd.RgbStatus, []);

    public static byte[] PowerOnStartFrame(bool on) => BuildFrame(Cmd.PowerOnStart, [(byte)(on ? 1 : 2)]);

    /// Decodes a BS1 EF status payload (`[gear, mode, reserved, actualLo, actualHi, targetLo, targetHi, ...]`).
    /// Mode bytes: 00,02,04,06,08,0A = gear; 01,03,05,07,09,0B = realtime; others unknown.
    /// BLE gear nibble: 8/A/C/E = gears 1..4, high nibble 2/4/6 = Standard/Strong/Overclock ceiling.
    /// USB gear byte: 30/32/34/36 = gears 1..4, ceiling unknown.
    public static bool TryDecodeStatus(ReadOnlySpan<byte> payload, CoolerTransport transport, out CoolerStatus status)
    {
        status = null;
        if (payload.Length < 7) return false;
        byte gearByte = payload[0];
        byte modeByte = payload[1];
        int actualRpm = payload[3] | (payload[4] << 8);
        int targetRpm = payload[5] | (payload[6] << 8);

        bool realtime = modeByte switch
        {
            0x00 or 0x02 or 0x04 or 0x06 or 0x08 or 0x0A => false,
            0x01 or 0x03 or 0x05 or 0x07 or 0x09 or 0x0B => true,
            _ => false,
        };

        int gear, maxGear, maxCode;
        if (transport == CoolerTransport.Ble)
        {
            gear = (gearByte & 0x0F) switch { 0x8 => 1, 0xA => 2, 0xC => 3, 0xE => 4, _ => 0 };
            int hi = gearByte >> 4;
            maxGear = hi switch { 0x2 => 2, 0x4 => 3, 0x6 => 4, _ => 0 };
            maxCode = maxGear > 0 ? hi : -1;
        }
        else
        {
            gear = gearByte switch { 0x30 => 1, 0x32 => 2, 0x34 => 3, 0x36 => 4, _ => 0 };
            maxGear = 0;
            maxCode = -1;
        }

        status = new CoolerStatus(gear, realtime, actualRpm, targetRpm, maxGear, maxCode, DateTimeOffset.UtcNow, modeByte);
        return true;
    }

    public static bool IsValidHidCandidate(ushort vid, ushort pid, ushort usagePage)
        => vid == VendorId && pid == ProductId && usagePage >= MinVendorUsagePage;
}
