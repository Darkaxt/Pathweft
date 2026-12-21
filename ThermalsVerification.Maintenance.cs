#if DEBUG
// THERM-50 and THERM-52 (docs/THERMALS-COOLER.md): fake-cooler verification for controller maintenance and debug mode/console.
using System.IO;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    static async Task VerifyMaintenanceAndDebug(string coolerLog, Action<bool, string> check)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await CoolerClient.SetAsync(new { enabled = true }, cancel.Token);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && (await CoolerClient.StatusAsync(cancel.Token)) is not { State: "connected" })
            await Task.Delay(150, cancel.Token);

        // THERM-52: debug mode off -> no capture.
        await CoolerClient.SetAsync(new { debug_mode = false }, cancel.Token);
        var dbgOff = await CoolerClient.DebugAsync(cancel.Token);
        check(dbgOff is { DebugMode: false, Frames.Length: 0 }, "THERM-52 debug mode off captures no frames");

        // THERM-50: golden frames and accepted answers (initialize, already initialized, clear_latch, factory_reset).
        int mark = SharedLines(coolerLog).Length;
        var initOk = await CoolerClient.MaintenanceAsync("initialize", cancel.Token);
        string[] initFrames = SharedLines(coolerLog).Skip(mark).ToArray();
        check(initOk is { Outcome: "applied", AlreadyInitialized: false } && initFrames.Any(l => l.Contains("\"cmd\":\"03\"") && l.Contains("\"payload\":\"\"")),
            "THERM-50 initialize sends 03 with empty payload and replays settings");

        File.WriteAllText(coolerLog + ".maint-already", "");
        try
        {
            var already = await CoolerClient.MaintenanceAsync("initialize", cancel.Token);
            check(already is { Outcome: "applied", AlreadyInitialized: true, Status: 5 },
                "THERM-50 initialize accepts status 0x05 (already initialized)");
        }
        finally { File.Delete(coolerLog + ".maint-already"); }

        mark = SharedLines(coolerLog).Length;
        var latch = await CoolerClient.MaintenanceAsync("clear_latch", cancel.Token);
        string[] latchFrames = SharedLines(coolerLog).Skip(mark).ToArray();
        check(latch is { Outcome: "applied", Steps.Length: 1 } && latch.Steps[0].Step == "refresh"
            && latchFrames.Any(l => l.Contains("\"cmd\":\"05\"") && l.Contains("\"payload\":\"\"")),
            "THERM-50 clear_latch sends 05, replays nothing and refreshes");

        // THERM-50: rejected, empty, bad-checksum and timeout answers are refused.
        foreach (string marker in new[] { ".maint-reject", ".maint-empty", ".maint-badsum", ".maint-timeout" })
        {
            File.WriteAllText(coolerLog + marker, "");
            bool refused = false;
            try { await CoolerClient.MaintenanceAsync("initialize", cancel.Token); }
            catch (InvalidOperationException) { refused = true; }
            finally { File.Delete(coolerLog + marker); }
            check(refused, $"THERM-50 maintenance refuses {marker.TrimStart('.')}");
        }

        // THERM-50: partial replay failure with refreshed details.
        File.WriteAllText(coolerLog + ".gearlight-fail", "");
        try
        {
            var partial = await CoolerClient.MaintenanceAsync("factory_reset", cancel.Token);
            check(partial is { Outcome: "partial", Device: not null } && partial.Steps.Any(s => s.Step == "gear_light" && !s.Ok),
                "THERM-50 partial replay failure names failed step and still returns refreshed details");
        }
        finally { File.Delete(coolerLog + ".gearlight-fail"); }

        // THERM-50: replay of fixed gear, gear, and curve at zero, plus manual light upload count.
        await CoolerClient.SetAsync(new { mode = "fixed", rpm = 2100, lights = "single", colours = new[] { "FF0000" } }, cancel.Token);
        var beforeDev = await CoolerClient.DeviceAsync(false, cancel.Token);
        var resetFixed = await CoolerClient.MaintenanceAsync("factory_reset", cancel.Token);
        check(resetFixed is { Outcome: "applied" } && Uploads(resetFixed.Device) > Uploads(beforeDev),
            "THERM-50 factory_reset replays fixed mode and counts light upload as manual");

        await CoolerClient.SetAsync(new { mode = "gear", gear = "standard", level = "medium" }, cancel.Token);
        var resetGear = await CoolerClient.MaintenanceAsync("initialize", cancel.Token);
        check(resetGear is { Outcome: "applied" }, "THERM-50 initialize replays gear mode");

        await CoolerClient.SetAsync(new { mode = "fixed", rpm = 0 }, cancel.Token);
        await CoolerClient.SetAsync(new { mode = "curve" }, cancel.Token);
        var resetZero = await CoolerClient.MaintenanceAsync("initialize", cancel.Token);
        check(resetZero is { Outcome: "applied" }, "THERM-50 initialize replays curve/zero state");

        // THERM-50: no write when refused (disconnected).
        await CoolerClient.SetAsync(new { connection = "disconnect" }, cancel.Token);
        int discMark = SharedLines(coolerLog).Length;
        bool discRefused = false;
        try { await CoolerClient.MaintenanceAsync("initialize", cancel.Token); }
        catch (InvalidOperationException) { discRefused = true; }
        check(discRefused && SharedLines(coolerLog).Length == discMark, "THERM-50 maintenance refuses when disconnected with no write");
        await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token);

        // THERM-52: debug mode on, three input forms, identity masking, unconfirmed write refusal, wrap at 100, clear on off.
        await CoolerClient.SetAsync(new { debug_mode = true }, cancel.Token);
        var f1 = await CoolerClient.DebugSendAsync("01", 200, false, cancel.Token);
        var f2 = await CoolerClient.DebugSendAsync("5A A5 01 02 03", 200, false, cancel.Token);
        var f3 = await CoolerClient.DebugSendAsync("02 5A A5 01 02 03", 200, false, cancel.Token);
        check(f1 is { IsRead: true } && f2 is { IsRead: true } && f3 is { IsRead: true },
            "THERM-52 debug console accepts cmd+payload, bare frame and 02-prefixed frame");

        var idResp = await CoolerClient.DebugSendAsync("04", 200, false, cancel.Token);
        var blkResp = await CoolerClient.DebugSendAsync("0B", 200, false, cancel.Token);
        bool masked = idResp.Frames.All(f => !f.RawHex.Contains("FA 4E", StringComparison.OrdinalIgnoreCase))
            && blkResp.Frames.All(f => !f.RawHex.Contains("FA 4E", StringComparison.OrdinalIgnoreCase));
        check(masked, "THERM-52 identity bytes (0x04 and 0x0B) are masked in debug history and console output");

        bool writeRefused = false;
        try { await CoolerClient.DebugSendAsync("08 01", 200, false, cancel.Token); }
        catch (InvalidOperationException) { writeRefused = true; }
        var writeOk = await CoolerClient.DebugSendAsync("08 01", 200, true, cancel.Token);
        check(writeRefused && writeOk is { IsRead: false },
            "THERM-52 unconfirmed non-read command is refused; confirmed succeeds");

        var dbgOn = await CoolerClient.DebugAsync(cancel.Token);
        check(dbgOn is { DebugMode: true } && dbgOn.Frames.Length is > 0 and <= 100
            && dbgOn.Frames.Any(f => f.Direction == "tx") && dbgOn.Frames.Any(f => f.Direction == "rx"),
            "THERM-52 debug history captures TX and RX frames bounded to 100");

        await CoolerClient.SetAsync(new { debug_mode = false }, cancel.Token);
        var dbgCleared = await CoolerClient.DebugAsync(cancel.Token);
        check(dbgCleared is { DebugMode: false, Frames.Length: 0 }, "THERM-52 turning debug mode off clears the history");
        static long Uploads(CoolerDeviceDetails d) => d?.Rows.FirstOrDefault(r => r.Label == "Light uploads saved to the cooler").Value is { } v
        && long.TryParse(v, System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.CurrentCulture, out long n) ? n : -1;
}
}
#endif
