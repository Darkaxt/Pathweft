// THERM-53 (docs/THERMALS-COOLER.md): pure BS1 protocol, BLE candidate selection, reconnect-rule and fault-classification
// logic shared by pathweft-hardwared and Debug verification (ported from THRM 695dfb5; MIT).
using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;

namespace Pathweft.Hardware.Cooler;

internal sealed class BleUnavailableException(string message, Exception inner = null) : System.IO.IOException(message, inner) { }

internal readonly record struct BleCandidate(ulong Address, BluetoothAddressType AddressType, string Name);

/// Pure candidate-selection state machine for BS1 BLE scanning (THRM ble.go:160-276):
/// - Case-sensitive name containing "BS1" -> accept immediately.
/// - Non-empty name without "BS1" -> never match by FFF0 service UUID alone.
/// - Unnamed FFF0 candidate matching lastAddress -> accept immediately.
/// - Otherwise remember first unnamed FFF0 candidate; accept unnamed after 3 s from scan start, or first remembered at 10 s deadline.
/// PC-11: with `accept`, only an address it accepts is ever a candidate; the first other cooler is only remembered (Other).
internal sealed class Bs1BleSelector(ulong? lastAddress, Func<ulong, bool> accept = null)
{
    public static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan UnnamedAcceptDelay = TimeSpan.FromSeconds(3);

    private BleCandidate? firstUnnamed;
    public BleCandidate? Other { get; private set; }

    public BleCandidate? Evaluate(ulong address, BluetoothAddressType addressType, string name, bool hasFff0, TimeSpan elapsed)
    {
        if (accept != null)
        {
            if (accept(address)) return hasFff0 || name?.Contains("BS1", StringComparison.Ordinal) == true ? new BleCandidate(address, addressType, name) : null;
            if (name?.Contains("BS1", StringComparison.Ordinal) == true) Other ??= new BleCandidate(address, addressType, name);
            return null;
        }
        if (!string.IsNullOrEmpty(name))
        {
            return name.Contains("BS1", StringComparison.Ordinal)
                ? new BleCandidate(address, addressType, name)
                : null;
        }
        if (!hasFff0) return null;
        var candidate = new BleCandidate(address, addressType, null);
        if (lastAddress.HasValue && lastAddress.Value == address) return candidate;
        firstUnnamed ??= candidate;
        if (elapsed >= UnnamedAcceptDelay) return candidate;
        return null;
    }

    public BleCandidate? AtDeadline() => firstUnnamed;
}

internal static class Bs1Logic
{
    public const ushort VendorId = 0x04A0, ProductId = 0x2501, MinVendorUsagePage = 0xFF00;
    public static readonly TimeSpan UnknownBleScanInterval = TimeSpan.FromMinutes(15);

    public static bool IsValidHidCandidate(ushort vid, ushort pid, ushort usagePage)
        => vid == VendorId && pid == ProductId && usagePage >= MinVendorUsagePage;

    public static bool TryParseIncoming(ReadOnlySpan<byte> data, out byte command, out byte[] payload, out bool checksumOk)
    {
        command = 0; payload = []; checksumOk = false;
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
        command = data[offset + 2];
        payload = data.Slice(offset + 4, length - 2).ToArray();
        checksumOk = (byte)sum == data[checksumIndex];
        return true;
    }

    public static bool TryDecodeStatus(ReadOnlySpan<byte> payload, bool isBle, out int gear, out bool realtime,
        out int actualRpm, out int targetRpm, out int maxGear, out int maxCode)
    {
        gear = actualRpm = targetRpm = maxGear = 0;
        maxCode = -1;
        realtime = false;
        if (payload.Length < 7) return false;
        byte gearByte = payload[0];
        byte modeByte = payload[1];
        actualRpm = payload[3] | (payload[4] << 8);
        targetRpm = payload[5] | (payload[6] << 8);
        realtime = modeByte switch
        {
            0x00 or 0x02 or 0x04 or 0x06 or 0x08 or 0x0A => false,
            0x01 or 0x03 or 0x05 or 0x07 or 0x09 or 0x0B => true,
            _ => false,
        };
        if (isBle)
        {
            gear = (gearByte & 0x0F) switch { 0x8 => 1, 0xA => 2, 0xC => 3, 0xE => 4, _ => 0 };
            int hi = gearByte >> 4;
            maxGear = hi switch { 0x2 => 2, 0x4 => 3, 0x6 => 4, _ => 0 };
            maxCode = maxGear > 0 ? hi : -1;
        }
        else
        {
            gear = gearByte switch { 0x30 => 1, 0x32 => 2, 0x34 => 3, 0x36 => 4, _ => 0 };
        }
        return true;
    }

    public static bool ShouldAllowBleScan(bool manual, string lastFamily, bool hasScannedBefore, TimeSpan sinceLastScan)
    {
        if (manual) return true;
        if (lastFamily == "bs23") return false;
        if (lastFamily == "bs1") return true;
        return !hasScannedBefore || sinceLastScan >= UnknownBleScanInterval;
    }

    // A1: include BleUnavailableException so Task.Wait AggregateException from watcher Stopped is handled.
    public static bool IsBluetoothUnavailable(Exception ex) =>
        ex is BleUnavailableException or COMException or TypeLoadException or PlatformNotSupportedException or UnauthorizedAccessException or NotSupportedException
        || (ex is AggregateException agg && agg.InnerExceptions.Any(IsBluetoothUnavailable));
}
