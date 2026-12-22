#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using FileExplorer.Thermals;
using Pathweft.Hardware;

namespace FileExplorer;

// THERM-36 (issue 127) and THERM-37 (issue 128): the drive watch's parsers and baseline on synthetic data, and the console
// service's drive watch on a fake drive list. No drive is ever opened: the fake is a JSON file the checks rewrite.
public partial class MainWindow
{
    static string DrivesFake(string root) => Path.Combine(root, "drives-fake.json");

    static string FakeDrives(params object[] disks) => JsonSerializer.Serialize(disks);
    static object UsbSsd(ulong? errors, bool fail = false) => new { disk = 7, name = "Test Enclosure", model = "Test SSD 1TB", serial = "TESTSERIAL1", usb = true, bridge = "174c:2362", kelvin = 318, media_errors = errors, fail };
    static object OtherBridge() => new { disk = 8, name = "Test Other Enclosure", model = "Test SSD 2TB", serial = "TESTSERIAL2", usb = true, bridge = "0bda:9210", kelvin = 320, media_errors = 0 };
    static object NativeNvme() => new { disk = 9, name = "Test NVMe", model = "Test NVMe 2TB", serial = "TESTSERIAL3", usb = false, kelvin = 310, media_errors = 0 };

    internal static void VerifyDriveData(Action<bool, string> check)
    {
        // The ASMedia command: smartmontools' sntasmedia layout for the health log (NUMDL 127) and Identify Controller.
        byte[] health = DriveLogs.HealthCdb, identify = DriveLogs.IdentifyCdb;
        check(health.Length == 16 && health[0] == 0xE6 && health[1] == 0x02 && health[3] == 0x02 && health[6] == 0 && health[7] == 0x7F && health.Skip(8).All(b => b == 0)
            && identify[0] == 0xE6 && identify[1] == 0x06 && identify[3] == 0x01 && identify[7] == 0
            && DriveLogs.UsbIds(@"USB\VID_174C&PID_2362\0123") == (0x174C, 0x2362) && DriveLogs.UsbIds(@"USBSTOR\DISK&VEN_X") == null
            && DriveLogs.Asmedia(0x174C, 0x2362) && !DriveLogs.Asmedia(0x0BDA, 0x9210) && DriveLogs.Asmedia(0x0781, 0x55AF)
            && DriveLogs.UsbIds(@"USB\VID_0781&PID_55AF\0123") is { } ids && DriveLogs.Asmedia(ids.Vid, ids.Pid),
            "THERM-36 the bridge command is smartmontools' sntasmedia layout (0xE6, health log with 127 dwords, Identify Controller), only listed ASMedia bridges are asked, and 0781:55AF is listed (THERM-38): " + Convert.ToHexString(health));

        static byte[] Log(int kelvin, ulong media, ulong entries = 0)
        {
            var log = new byte[512];
            BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1), (ushort)kelvin);
            BinaryPrimitives.WriteUInt128LittleEndian(log.AsSpan(160), media);
            BinaryPrimitives.WriteUInt128LittleEndian(log.AsSpan(176), entries);
            return log;
        }
        var good = DriveLogs.ParseHealth(Log(318, 3, 99), 512);
        var truncated = DriveLogs.ParseHealth(Log(318, 3), 256);
        var empty = DriveLogs.ParseHealth(new byte[512], 512);
        var implausible = DriveLogs.ParseHealth(Log(600, 2), 512);
        var sparse = DriveLogs.ParseIdentify(new byte[4096], 4096);
        check(good is { Temp: 45f, MediaErrors: 3, Problem: null } && truncated is { Temp: null, MediaErrors: null } && empty is { Temp: null, MediaErrors: null }
            && implausible is { Temp: null, MediaErrors: 2 } && sparse is (null, null) && DriveLogs.IdentityKey(null, "S") == null && DriveLogs.IdentityKey("M", " ") == null
            && DriveLogs.IdentityKey("M", "S") is { Length: 32 } key && !key.Contains('S'),
            $"THERM-36 a good health log gives the temperature and the media error count (never the error log entries); a truncated or empty log gives nothing, an implausible temperature is unknown, a sparse Identify gives no identity: {good}, {truncated.Problem}, {empty.Problem}, {implausible}");

        // FromNvme in Pathweft: Media and Data Integrity Errors at 160, not the Error Information Log Entries at 176.
        var fromNvme = WindowsDriveHealth.FromNvme(new DriveHealth(1, "Test NVMe", DateTimeOffset.UtcNow), Log(310, 5, 77));
        check(fromNvme.MediaErrors == 5 && fromNvme.Details.Contains("5 media errors"), "THERM-37 Pathweft's own NVMe read takes the media error count from bytes 160-175: " + fromNvme.Details);

        // The baseline: 1 → 1 → unavailable → restart → 3 → 3 is one rise of 2; a replacement on the same port starts its own
        // baseline; a fall resets the baseline without a rise; a drive without identity is never tracked.
        var t = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var book = new DriveBook();
        var seen = new List<DriveEvent>
        {
            book.Observe("a", "Test SSD", 1, t),
            book.Observe("a", "Test SSD", 1, t.AddMinutes(10)),
            book.Observe("a", "Test SSD", null, t.AddMinutes(20)),
        };
        bool unavailableKept = book.Drives["a"] is { Last: 1, UnavailableAt: not null };
        book = JsonSerializer.Deserialize<DriveBook>(JsonSerializer.Serialize(book));
        seen.Add(book.Observe("a", "Test SSD", 3, t.AddMinutes(30)));
        seen.Add(book.Observe("a", "Test SSD", 3, t.AddMinutes(40)));
        var rises = seen.Where(e => e != null).ToArray();
        check(unavailableKept && rises is [{ Kind: "increase", From: 1, To: 3 } rise] && rise.FromAt == t.AddMinutes(10) && book.Drives["a"] is { Baseline: 1, Last: 3, UnavailableAt: null },
            "THERM-37 1 → 1 → unavailable → restart → 3 → 3 gives exactly one rise (+2) from the last good check, and unavailable is never zero: " + string.Join(", ", rises.Select(e => $"{e.Kind} {e.From}->{e.To}")));
        var replacement = book.Observe("b", "Test SSD", 40, t.AddMinutes(50));
        var fall = book.Observe("a", "Test SSD", 0, t.AddMinutes(60));
        var anonymous = book.Observe(null, "Test SSD", 9, t.AddMinutes(70));
        check(replacement == null && book.Drives["b"].Baseline == 40 && fall is { Kind: "reset", From: 3, To: 0 } && book.Drives["a"].Baseline == 0
            && anonymous == null && book.Drives.Count == 2 && book.NextId == 3,
            $"THERM-37 a replacement drive on the same port starts its own baseline (40 errors are history, no alert), a fall resets the baseline without a rise, and a drive without identity is not tracked: {fall?.Kind}");
    }

    /// THERM-36, THERM-37 on the console service: the fake drives through the real watch, the drives operation, the USB reading
    /// in the Components parts and one notice per rise.
    internal static async Task VerifyDriveWatch(string root, ThermalsHost host, Func<Func<Task<bool>>, int, Task<bool>> until, Action<bool, string> check)
    {
        string fake = DrivesFake(root);
        File.WriteAllText(fake, FakeDrives(UsbSsd(1), OtherBridge(), NativeNvme()));
        HardwareDrives drives = null;
        async Task<HardwareDrives> Drives() { using var c = new CancellationTokenSource(3000); try { return await HardwareClient.DrivesAsync(c.Token); } catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return null; } }
        bool read = await until(async () => (drives = await Drives()) is { Drives.Length: 2 } d && d.Drives.Any(x => x is { Disk: 7, Temp: 45, MediaErrors: 1, Usb: true }), 10000);
        check(read && drives.Drives.Single(x => x.Disk == 9) is { Temp: null, MediaErrors: 0, Usb: false } && drives.Drives.All(x => x.Disk != 8)
            && drives.Tracked.Length == 2 && drives.Tracked.All(x => x.Events.Length == 0) && drives.Drives.Single(x => x.Disk == 7).Tracked is { Baseline: 1 },
            "THERM-36 the drives operation gives the USB drive behind an ASMedia bridge its temperature (45 °C) and errors, reads only the error count of a native NVMe drive, never asks another bridge, and starts both baselines without an incident: "
            + string.Join(", ", drives?.Drives.Select(x => $"{x.Disk} {x.Temp} {x.MediaErrors}") ?? []));
        HardwareSnapshot snap = null;
        bool part = await until(async () => { using var c = new CancellationTokenSource(3000); try { snap = await HardwareClient.SnapshotAsync(c.Token); } catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return false; } return snap?.Reading.Parts.Any(p => p is { Kind: "storage", Bus: "usb", Temp: 45 }) == true; }, 6000);
        check(part, "THERM-36 the Components map lists the USB drive with the bridge's temperature: " + string.Join(", ", snap?.Reading.Parts.Where(p => p.Kind == "storage").Select(p => p.Name + " " + p.Temp) ?? []));
        // Performance's drive strip takes the service's reading for the same disk.
        var merged = WindowsDriveHealth.WithService(new DriveHealth(7, "Test Enclosure", DateTimeOffset.UtcNow, Source: "Windows Storage"), drives?.Drives.FirstOrDefault(x => x.Disk == 7));
        var stale = WindowsDriveHealth.WithService(new DriveHealth(7, "Test Enclosure", DateTimeOffset.UtcNow), drives?.Drives.FirstOrDefault(x => x.Disk == 7) is { } d7 ? d7 with { Checked = DateTimeOffset.UtcNow.AddHours(-1) } : null);
        check(merged is { TempC: 45, MediaErrors: 1, Errors.Baseline: 1 } && merged.Source.Contains("USB bridge") && stale.TempC == null,
            $"THERM-36 Performance's drive health shows the bridge's temperature and the tracked count for the same disk, and never an hour-old reading: {merged.Source}");

        // Unplugged (the drive does not answer), then back with 3: one notice of +2; then 3 again: nothing more.
        int before = host.NoticesForVerification.Count;
        File.WriteAllText(fake, FakeDrives(UsbSsd(null, fail: true), NativeNvme()));
        bool unavailable = await until(async () => (drives = await Drives())?.Tracked.Any(x => x.UnavailableAt != null && x.Last == 1) == true, 6000);
        File.WriteAllText(fake, FakeDrives(UsbSsd(3), NativeNvme()));
        bool told = await until(() => Task.FromResult(host.NoticesForVerification.Skip(before).Any(n => n.StartsWith(DriveAlerts.Title))), 10000);
        await Task.Delay(2500);
        check(host.StayingForVerification.Contains(DriveAlerts.Title), "TRAY-01 a drive's error notice stays by the clock until it is clicked");
        var notices = host.NoticesForVerification.Skip(before).Where(n => n.StartsWith(DriveAlerts.Title)).ToArray();
        check(unavailable && told && notices.Length == 1 && notices[0].Contains("from 1 to 3 (+2)") && notices[0].Contains("Back up") && !notices[0].Contains("TESTSERIAL")
            && ThermalsSettings.Read().DrivesNotified >= 1,
            "THERM-37 an unreadable count is kept as unavailable, and the rise to 3 is told once with both counts, the change, the interval and what to do: " + string.Join(" / ", notices));
        File.WriteAllText(fake, "[]");
    }
}
#endif
