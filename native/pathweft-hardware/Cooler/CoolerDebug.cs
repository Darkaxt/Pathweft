// THERM-52 (docs/THERMALS-COOLER.md): debug frame capture, canonical hex parser and protocol decoder, ported from THRM
// (github.com/TIANLI0/THRM, commit 695dfb5, internal/device/debug.go and internal/deviceproto/protocol.go; MIT).
using System.Text;

namespace Pathweft.Hardware.Cooler;

internal sealed record DebugFrame(
    long Id, string Time, string Direction, string RawHex, string FrameHex, string Command,
    int? Length, string Checksum, string Decoded);

internal static class CoolerDebug
{
    public const int MaxFrames = 100, DefaultWaitMs = 900, MaxWaitMs = 5000;

    /// THERM-52: the read-only commands allowed without confirmation (THRM DebugCommandPresets).
    public static readonly HashSet<byte> ReadCommands =
    [
        Cmd.FirmwareVersion, Cmd.ConfigState, Cmd.DeviceId, Cmd.Capability, Cmd.RuntimeProfile,
        Cmd.IdentityBlock, Cmd.RpmState, Cmd.GearTable, Cmd.WorkMode, Cmd.RgbStatus,
    ];

    public static bool IsReadCommand(byte command) => ReadCommands.Contains(command);

    public static bool MutatesDevice(byte command) => !IsReadCommand(command) && command != Cmd.Status;

    /// Canonical parser for the three debug console input forms (THRM deviceproto/protocol.go NormalizeDebugInput):
    /// 1) 02 5A A5 ... (HID report-prefixed frame)
    /// 2) 5A A5 ... (bare protocol frame)
    /// 3) cmd [payload...] (command byte with optional payload)
    public static (byte[] Frame, byte Command, byte[] Payload) NormalizeInput(string input)
    {
        byte[] data = ParseHex(input);
        if (data.Length == 0) throw new CoolerException("Enter a command in hexadecimal.");
        if (data.Length >= 3 && data[0] == CoolerProtocol.ReportId && data[1] == 0x5A && data[2] == 0xA5)
            return ParseOutboundFrame(data, 1);
        if (data.Length >= 2 && data[0] == 0x5A && data[1] == 0xA5)
            return ParseOutboundFrame(data, 0);
        byte cmd = data[0];
        byte[] payload = data.Length > 1 ? data[1..] : [];
        ValidateOutbound(cmd, payload);
        byte[] frame = BuildFrame(cmd, payload);
        return (frame, cmd, payload);
    }

    private static (byte[] Frame, byte Command, byte[] Payload) ParseOutboundFrame(byte[] data, int offset)
    {
        if (!CoolerProtocol.TryParse(data.AsSpan(offset), out var parsed))
            throw new CoolerException("Invalid protocol frame.");
        if (!parsed.ChecksumOk)
            throw new CoolerException("Invalid frame checksum.");
        ValidateOutbound(parsed.Command, parsed.Payload);
        int frameLen = 5 + parsed.Payload.Length;
        byte[] frame = data.AsSpan(offset, frameLen).ToArray();
        return (frame, parsed.Command, parsed.Payload);
    }

    private static void ValidateOutbound(byte command, ReadOnlySpan<byte> payload)
    {
        try { CoolerProtocol.Validate(command, payload); }
        catch (ArgumentException ex) { throw new CoolerException(ex.Message); }
    }

    public static byte[] BuildFrame(byte command, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[5 + payload.Length];
        frame[0] = 0x5A;
        frame[1] = 0xA5;
        frame[2] = command;
        frame[3] = (byte)(2 + payload.Length);
        payload.CopyTo(frame.AsSpan(4));
        frame[4 + payload.Length] = CoolerProtocol.Checksum(command, payload);
        return frame;
    }

    public static byte[] ParseHex(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return [];
        var sb = new StringBuilder(input.Length);
        string cleaned = input.Replace("0x", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("0X", " ", StringComparison.OrdinalIgnoreCase);
        foreach (char c in cleaned)
        {
            if (char.IsWhiteSpace(c) || c is ',' or ':' or '-') continue;
            if (!Uri.IsHexDigit(c)) throw new CoolerException($"Invalid hex character '{c}'.");
            sb.Append(c);
        }
        if (sb.Length == 0) return [];
        if (sb.Length % 2 != 0) throw new CoolerException("Hex input must have an even number of digits.");
        var result = new byte[sb.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = Convert.ToByte(sb.ToString(i * 2, 2), 16);
        return result;
    }

    public static DebugFrame BuildDebugFrame(long id, bool tx, ReadOnlySpan<byte> raw)
    {
        string direction = tx ? "tx" : "rx";
        string time = DateTimeOffset.UtcNow.ToString("O");
        if (!TryLocateFrame(raw, out int offset, out int frameLen, out var parsed))
        {
            string unparsedHex = !tx && raw.Length > 4
                ? FormatHex(raw[..4]) + $" (+{raw.Length - 4} bytes withheld)"
                : FormatHex(raw);
            return new DebugFrame(id, time, direction, unparsedHex, null, null, null, null, "not protocol");
        }
        bool maskAll = !tx && parsed.Command == Cmd.DeviceId;
        bool maskIdentityTail = !tx && parsed.Command == Cmd.IdentityBlock;
        int payloadStartInRaw = offset + 4;
        int payloadLen = parsed.Payload.Length;
        string rawHex = FormatHexMasked(raw, payloadStartInRaw, payloadLen, maskAll, maskIdentityTail);
        string frameHex = FormatHexMasked(raw.Slice(offset, frameLen), 4, payloadLen, maskAll, maskIdentityTail);
        string checksum = parsed.ChecksumOk ? "OK" : "BAD";
        string decoded = tx ? DecodeRequest(parsed.Command, parsed.Payload) : DecodeResponse(parsed.Command, parsed.Payload, parsed.ChecksumOk);
        return new DebugFrame(id, time, direction, rawHex, frameHex, $"0x{parsed.Command:X2}", 2 + payloadLen, checksum, decoded);
    }

    private static bool TryLocateFrame(ReadOnlySpan<byte> data, out int offset, out int frameLen, out Frame frame)
    {
        offset = 0;
        frameLen = 0;
        frame = default;
        if (data.Length >= 2 && data[0] == 0x5A && data[1] == 0xA5) offset = 0;
        else if (data.Length >= 3 && data[1] == 0x5A && data[2] == 0xA5) offset = 1;
        else return false;
        if (!CoolerProtocol.TryParse(data[offset..], out frame)) return false;
        frameLen = 5 + frame.Payload.Length;
        return offset + frameLen <= data.Length;
    }

    private static string FormatHex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return "";
        var sb = new StringBuilder(bytes.Length * 3 - 1);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(bytes[i].ToString("X2"));
        }
        return sb.ToString();
    }

    private static string FormatHexMasked(ReadOnlySpan<byte> bytes, int payloadOffset, int payloadLen, bool maskAll, bool maskIdentityTail)
    {
        if (!maskAll && !maskIdentityTail) return FormatHex(bytes);
        int maskFrom = maskAll ? payloadOffset : payloadOffset + Math.Min(7, payloadLen);
        int maskTo = payloadOffset + payloadLen;
        var sb = new StringBuilder(bytes.Length * 3);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            if (i >= maskFrom && i < maskTo) sb.Append("**");
            else sb.Append(bytes[i].ToString("X2"));
        }
        return sb.ToString();
    }

    private static string DecodeRequest(byte cmd, byte[] p) => cmd switch
    {
        Cmd.FirmwareVersion => "Read firmware version",
        Cmd.ConfigState => "Read initialization state",
        Cmd.Initialize => "Initialize controller",
        Cmd.DeviceId => "Read device identifier",
        Cmd.ClearLatch => "Clear initialization latch",
        Cmd.FactoryReset => "Factory re-initialize",
        Cmd.Capability => "Read controller capability",
        Cmd.FixedGear when p.Length >= 1 => $"Select fixed gear {p[0]}",
        Cmd.RuntimeProfile => "Read runtime profile",
        Cmd.IdentityBlock => "Read identity block",
        Cmd.PowerOnStart when p.Length >= 1 => $"Set power-on start ({(p[0] == 1 ? "on" : "off")})",
        Cmd.SmartStartStop when p.Length >= 1 => $"Set smart start/stop ({p[0]})",
        Cmd.RealtimeRpm when p.Length >= 2 => $"Set realtime RPM ({p[0] | p[1] << 8})",
        Cmd.RpmState => "Read RPM state",
        Cmd.EnterRealtime => "Enter realtime mode",
        Cmd.ExitRealtime => "Exit realtime mode",
        Cmd.WorkMode => "Read work status",
        Cmd.GearRpm when p.Length >= 3 => $"Set gear {p[0] + 1} RPM ({p[1] | p[2] << 8})",
        Cmd.GearTable => "Read gear RPM table",
        Cmd.RgbInit => "Init RGB upload",
        Cmd.RgbCommit => "Commit RGB upload",
        Cmd.RgbPreset when p.Length >= 1 => $"Set RGB preset {p[0]}",
        Cmd.RgbStatus => "Read RGB status",
        Cmd.RgbEnable when p.Length >= 1 => $"Set RGB {(p[0] != 0 ? "on" : "off")}",
        Cmd.RgbFrame when p.Length >= 1 => $"Write RGB frame {p[0]}",
        Cmd.GearLight when p.Length >= 1 => $"Set gear light {(p[0] != 0 ? "on" : "off")}",
        _ => $"Request 0x{cmd:X2} ({p.Length} B)",
    };

    private static string DecodeResponse(byte cmd, byte[] p, bool checksumOk)
    {
        string prefix = checksumOk ? "" : "[bad checksum] ";
        return prefix + cmd switch
        {
            Cmd.FirmwareVersion when p.Length >= 4 => $"Firmware {p[0]}.{p[1]}.{p[2]}.{p[3]}" + (p.Length >= 5 && p[4] != 0 ? $" (THRM {p[4]})" : ""),
            Cmd.ConfigState when p.Length >= 1 => p[0] switch { 1 => "Not initialized", 2 => "Initialized", _ => $"State 0x{p[0]:X2}" },
            Cmd.DeviceId => "Device identifier [masked]",
            Cmd.IdentityBlock when p.Length >= 7 => $"Identity marker {Convert.ToHexString(p, 0, 7)}, device ID [masked]",
            Cmd.IdentityBlock => "Identity block [masked]",
            Cmd.Capability when p.Length >= 1 => $"Controller tier {p[0]}",
            Cmd.RuntimeProfile when p.Length >= 1 => $"Runtime profile {p[0]}",
            Cmd.RpmState when p.Length >= 4 => $"Measured {p[0] | p[1] << 8} RPM, target {p[2] | p[3] << 8} RPM",
            Cmd.GearTable when p.Length >= 8 => $"Gears {p[0] | p[1] << 8}/{p[2] | p[3] << 8}/{p[4] | p[5] << 8}/{p[6] | p[7] << 8} RPM",
            Cmd.WorkMode when p.Length >= 1 => $"Work mode: {CoolerDevice.WorkStateName(p[0])}",
            Cmd.RgbStatus when p.Length >= 1 => $"RGB {(p[0] != 0 ? "on" : "off")}",
            Cmd.Status when p.Length >= 7 => $"Status: gear {CoolerProtocol.SelectedGear(p[0])}, {((p[1] & 1) != 0 ? "realtime" : "manual")}, {p[3] | p[4] << 8} RPM",
            _ when p.Length >= 1 => $"ACK 0x{cmd:X2}: {CoolerProtocol.AckName(cmd, p[0])} (0x{p[0]:X2})",
            _ => $"Response 0x{cmd:X2} (empty)",
        };
    }
}
