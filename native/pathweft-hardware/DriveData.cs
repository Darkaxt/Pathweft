// THERM-36 (issue 127) and THERM-37 (issue 128): the pure part of the drive watch, linked into Pathweft's Debug build for
// its checks. The ASMedia USB-to-NVMe command and its bridge list come from smartmontools (scsinvme.cpp
// sntasmedia_device::nvme_pass_through, drivedb.h "USB: ... ASMedia" entries; https://www.smartmontools.org/, r5650).
// Only the NVMe SMART/Health log (0x02) and Identify Controller are asked for: no Error Information log, no vendor dumps.
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Pathweft.Hardware;

internal static class DriveLogs
{
    /// USB bridges smartmontools drives with -d sntasmedia (VID, PID). Anything else is never sent a pass-through.
    internal static readonly (ushort Vid, ushort Pid)[] AsmediaBridges =
    [
        (0x0411, 0x039d), (0x04e8, 0x4001), (0x04e8, 0x61fb), (0x04e8, 0x61fd), (0x0781, 0x55ae), (0x0b05, 0x1932),
        (0x0bc2, 0xaa1a), (0x1058, 0x266e), (0x13fe, 0x6500), (0x174c, 0x2362), (0x174c, 0x2364),
        // THERM-38: not in drivedb.h yet; smartctl -d sntasmedia returns a valid health log through it (GitHub issue 127).
        (0x0781, 0x55af),
    ];

    internal static bool Asmedia(ushort vid, ushort pid) => AsmediaBridges.Contains((vid, pid));

    /// "USB\VID_174C&PID_2362\..." to (0x174C, 0x2362); null for anything else.
    internal static (ushort Vid, ushort Pid)? UsbIds(string instance)
    {
        if (instance == null || !instance.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) || instance.Length < 21) return null;
        return ushort.TryParse(instance.AsSpan(8, 4), System.Globalization.NumberStyles.HexNumber, null, out ushort vid)
            && instance.AsSpan(12, 5).Equals("&PID_", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(instance.AsSpan(17, 4), System.Globalization.NumberStyles.HexNumber, null, out ushort pid) ? (vid, pid) : null;
    }

    /// smartmontools sntasmedia: a 16-byte vendor CDB 0xE6 carrying the NVMe admin opcode and the low bytes of CDW10, CDW13
    /// and CDW12 big-endian, data in.
    internal static byte[] AsmediaCdb(byte opcode, uint cdw10, uint cdw12 = 0, uint cdw13 = 0)
    {
        var cdb = new byte[16];
        cdb[0] = 0xE6;
        cdb[1] = opcode;
        cdb[3] = (byte)cdw10;
        cdb[6] = (byte)(cdw10 >> 24);
        cdb[7] = (byte)(cdw10 >> 16);
        BinaryPrimitives.WriteUInt32BigEndian(cdb.AsSpan(8), cdw13);
        BinaryPrimitives.WriteUInt32BigEndian(cdb.AsSpan(12), cdw12);
        return cdb;
    }

    /// Get Log Page 0x02, all 512 bytes: NUMDL = 127 in CDW10's upper half.
    internal static byte[] HealthCdb => AsmediaCdb(0x02, (127u << 16) | 0x02);
    /// Identify Controller (CNS 1), 4096 bytes.
    internal static byte[] IdentifyCdb => AsmediaCdb(0x06, 1);

    internal sealed record Health(float? Temp, ulong? MediaErrors, string Problem);

    /// The NVMe SMART/Health log: the composite temperature (Kelvin, bytes 1-2) and Media and Data Integrity Errors (bytes
    /// 160-175, never the Error Information Log Entries at 176). A short, empty or implausible log gives nothing: never a zero.
    internal static Health ParseHealth(ReadOnlySpan<byte> log, int transferred)
    {
        if (transferred < 512 || log.Length < 512) return new(null, null, "the health log came back truncated");
        bool empty = true;
        foreach (byte b in log[..512]) if (b != 0) { empty = false; break; }
        if (empty) return new(null, null, "the health log came back empty");
        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        // Whole degrees as smartctl prints them (Kelvin - 273), so a reading can be compared with its output directly.
        float? temp = kelvin > 0 && PartSensors.Plausible(kelvin - 273) ? kelvin - 273 : null;
        UInt128 errors = BinaryPrimitives.ReadUInt128LittleEndian(log[160..]);
        return new(temp, errors > ulong.MaxValue ? ulong.MaxValue : (ulong)errors, temp == null ? "the drive reported no plausible temperature" : null);
    }

    /// Identify Controller's model (bytes 24-63) and serial (4-23); either may be blank on a sparse answer.
    internal static (string Model, string Serial) ParseIdentify(ReadOnlySpan<byte> identify, int transferred)
    {
        if (transferred < 64 || identify.Length < 64) return (null, null);
        static string Text(ReadOnlySpan<byte> b) => Encoding.ASCII.GetString(b).Trim('\0', ' ') is { Length: > 0 } s && s.All(c => c >= 0x20 && c < 0x7F) ? s : null;
        return (Text(identify[24..64]), Text(identify[4..24]));
    }

    /// A drive's lasting identity: a hash of its model and serial, so the serial itself is never stored or shown. Null when
    /// either is missing: such a drive is read but its error count is not tracked (it can't be told from its replacement).
    internal static string IdentityKey(string model, string serial)
    {
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(serial)) return null;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(model.Trim() + "\n" + serial.Trim()));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }
}

/// THERM-37: one observed change of a drive's media error count. "increase" is a rise since the last successful check;
/// "reset" a fall (a firmware reset or a cleared counter), which starts a new baseline and never counts as a rise.
internal sealed record DriveEvent(long Id, string Kind, ulong From, ulong To, DateTimeOffset FromAt, DateTimeOffset At);

internal sealed class DriveRecord
{
    public string Name { get; set; }
    public ulong Baseline { get; set; }
    public DateTimeOffset BaselineAt { get; set; }
    public ulong Last { get; set; }
    /// The last successful check.
    public DateTimeOffset LastAt { get; set; }
    /// A failed check after LastAt (the count was unreadable); cleared by the next good one.
    public DateTimeOffset? UnavailableAt { get; set; }
    public List<DriveEvent> Events { get; set; } = [];
}

/// THERM-37: the drives' media error counts, by identity key. The first valid count is the baseline (history, not an
/// incident); a later higher count is one event; unreadable is never zero; a lower count resets the baseline.
internal sealed class DriveBook
{
    internal const int KeptDrives = 64, KeptEvents = 50;
    public long NextId { get; set; } = 1;
    public Dictionary<string, DriveRecord> Drives { get; set; } = new(StringComparer.Ordinal);

    [JsonIgnore] internal bool Changed { get; set; }

    internal DriveEvent Observe(string key, string name, ulong? count, DateTimeOffset now)
    {
        if (key == null) return null;
        Drives.TryGetValue(key, out var record);
        if (count is not ulong value)
        {
            if (record != null && record.UnavailableAt == null) { record.UnavailableAt = now; Changed = true; }
            return null;
        }
        Changed = true;
        if (record == null)
        {
            Drives[key] = new() { Name = name, Baseline = value, BaselineAt = now, Last = value, LastAt = now };
            if (Drives.Count > KeptDrives) Drives.Remove(Drives.MinBy(d => d.Value.LastAt).Key);
            return null;
        }
        if (!string.IsNullOrEmpty(name)) record.Name = name;
        record.UnavailableAt = null;
        DriveEvent change = null;
        if (value > record.Last) change = new(NextId++, "increase", record.Last, value, record.LastAt, now);
        else if (value < record.Last)
        {
            change = new(NextId++, "reset", record.Last, value, record.LastAt, now);
            record.Baseline = value; record.BaselineAt = now;
        }
        if (change != null) { record.Events.Add(change); if (record.Events.Count > KeptEvents) record.Events.RemoveAt(0); }
        record.Last = value; record.LastAt = now;
        return change;
    }
}
