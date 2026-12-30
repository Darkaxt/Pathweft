#if DEBUG
using System.Diagnostics;
using System.IO;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    async Task VerifyCoolerSafetyRampAndStall(string root, string coolerLog, Action<bool, string> check)
    {
        // THERM-28: cooler safety as THRM does it, on the fake cooler (S208). It ends connected on the curve at 2,600 RPM.
        string fixturePath = Path.Combine(root, "thermals-fixture.jsonl");
        await VerifySensorMaintenance(fixturePath, Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"), check); // THERM-51, before the .stall scenarios (clean cooldown)

        // The ramp moves once per reading: from the Quiet curve's 2,000 RPM, with the readings held, switching to the
        // Performance curve (2,600 RPM at 90 °C) steps up once, and asking for the curve again three times does not step again.
        // (Going down to Quiet is no test: the speed is clamped to the curve's top, 2,000 RPM, at once.)
        await CoolerClient.SetAsync(new { profile = "quiet" }, CancellationToken.None);
        CoolerInfo quietInfo = null;
        bool onQuiet = await CoolerUntil(async () => (quietInfo = await CoolerStatusNow()) is { CommandedRpm: 2000 }, 20000);
        check(quietInfo?.Config is { TargetTemp: 60, LearningBias: "quiet" },
            $"THERM-31 switching to the Quiet curve loads its own target (60 °C) and bias (quieter): {quietInfo?.Config?.TargetTemp} / {quietInfo?.Config?.LearningBias}");
        // A re-application on the reading that made the switch starts from that reading's previous target (2,600), so
        // newer readings (one a second) must first make 2,000 the starting point.
        await Task.Delay(2500);
        File.WriteAllText(fixturePath + ".stall", "");
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        int steppedRpm = (await CoolerStatusNow())?.CommandedRpm ?? -1;
        for (int i = 0; i < 3; i++) await CoolerClient.SetAsync(new { mode = "curve" }, CancellationToken.None);
        int repeatedCurve = (await CoolerStatusNow())?.CommandedRpm ?? -1;
        File.Delete(fixturePath + ".stall");
        check(onQuiet && steppedRpm is > 2000 and < 2600 && repeatedCurve == steppedRpm,
            $"THERM-28 the fan speed ramps one step per reading: the Performance curve steps 2,000 → {steppedRpm} RPM and three more curve requests on the same reading leave it at {repeatedCurve} RPM");
        CoolerInfo backInfo = null;
        await CoolerUntil(async () => (backInfo = await CoolerStatusNow()) is { CommandedRpm: 2600 }, 20000);
        check(backInfo?.Config is { TargetTemp: 72, LearningBias: "balanced" },
            $"THERM-31 back on the Performance curve its own target (72 °C) and bias (balanced) return: {backInfo?.Config?.TargetTemp} / {backInfo?.Config?.LearningBias}");

        // The sensor readings stop: after three update intervals without a fresh reading the fan goes to the curve's top.
        File.WriteAllText(fixturePath + ".stall", "");
        CoolerInfo stalled = null;
        bool fallback = await CoolerUntil(async () => (stalled = await CoolerStatusNow()) is { CommandedRpm: 3000, Error: { } fe } && fe.Contains("safe fallback"), 20000);
        File.WriteAllText(coolerLog + ".unplugged", "");
        bool gone = await CoolerUntil(async () => (await CoolerStatusNow()) is { State: not "connected" }, 30000);
        int reconnectMark = CoolerFrames(coolerLog).Length;
        File.Delete(coolerLog + ".unplugged");
        CoolerInfo again = null;
        bool resent = await CoolerUntil(async () => (again = await CoolerStatusNow()) is { State: "connected", CommandedRpm: 3000, Error: { } ae } && ae.Contains("safe fallback")
            && CoolerHas(CoolerFrames(coolerLog)[reconnectMark..], "21", "B80B"), 45000);
        check(gone && resent, "THERM-28 a cooler that reconnects while the readings are still stalled gets the safe fallback (21 B80B) again: " + again?.State + " " + again?.CommandedRpm + " " + again?.Error);
        File.Delete(fixturePath + ".stall");
        CoolerInfo recovered = null;
        bool recovers = await CoolerUntil(async () => (recovered = await CoolerStatusNow()) is { CommandedRpm: 2600 } r && r.Error?.Contains("safe fallback") != true, 30000);
        check(fallback && recovers,
            "THERM-28 when the temperature readings stop the fan goes to the curve's safe top speed (3,000 RPM) and the status says so; when they return the curve's 2,600 RPM comes back and the notice clears: "
            + stalled?.CommandedRpm + " " + stalled?.Error + " / " + recovered?.CommandedRpm + " " + recovered?.Error);

        // The cooler goes silent while its handle still opens: dropped after 12 s without a frame, and a handle that does
        // not answer is not shown as connected.
        // Audit issue 77: the identity answers of a Refresh are in the link ring when the silence's snapshot is logged.
        await CoolerClient.DeviceAsync(true, CancellationToken.None);
        File.WriteAllText(coolerLog + ".silent", "");
        CoolerInfo dropped = null;
        bool left = await CoolerUntil(async () => (dropped = await CoolerStatusNow()) is { State: not "connected" }, 25000);
        bool stayedOff = left;
        for (int i = 0; i < 40 && stayedOff; i++) { stayedOff = (await CoolerStatusNow()) is not { State: "connected" }; await Task.Delay(500); }
        check(left && stayedOff, "THERM-28 a cooler that stops answering is dropped within seconds of 12 s of silence and is not shown as connected again while it stays silent: " + dropped?.State);

        // It answers again but refuses its light commands: the fan control runs anyway and the status reports the lights.
        File.WriteAllText(coolerLog + ".lightfail", "");
        File.Delete(coolerLog + ".silent");
        CoolerInfo lit = null;
        bool despite = await CoolerUntil(async () => (lit = await CoolerStatusNow()) is { State: "connected", CommandedRpm: 2600, Error: { } le } && le.Contains("Lights"), 70000);
        File.Delete(coolerLog + ".lightfail");
        check(despite, "THERM-28 when the light strip refuses its commands after a reconnect the fan control still runs at 2,600 RPM and the status reports the lights: " + lit?.State + " " + lit?.Error);
        await CoolerClient.SetAsync(new { lights = "single", colours = new[] { "FF8000" } }, CancellationToken.None);
        CoolerInfo relit = null;
        check(await CoolerUntil(async () => (relit = await CoolerStatusNow()) is { State: "connected" } && relit.Error?.Contains("Lights") != true),
            "THERM-28 setting the lights again once the strip answers clears the lights notice: " + relit?.Error);

        // The cooler acknowledges a gear but stays where it was: the change fails and the settings keep the curve.
        File.WriteAllText(coolerLog + ".stuckgear", "");
        string stuck = null;
        try { await CoolerClient.SetAsync(new { mode = "gear", gear = "performance" }, CancellationToken.None); } catch (InvalidOperationException e) { stuck = e.Message; }
        var kept = await CoolerStatusNow();
        File.Delete(coolerLog + ".stuckgear");
        check(stuck?.Contains("acknowledged gear") == true && kept?.Config is { Mode: "curve", Gear: "quiet" },
            "THERM-28 a gear the cooler acknowledges but does not switch to is refused and the settings keep the curve and the Quiet gear: " + stuck + " " + kept?.Config?.Mode + " " + kept?.Config?.Gear);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 });
        await CoolerClient.SetAsync(new { mode = "fixed", rpm = 2000 }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2000 });
        File.WriteAllText(coolerLog + ".stuckgear", "");
        string stuckFixed = null;
        try { await CoolerClient.SetAsync(new { mode = "gear", gear = "performance" }, CancellationToken.None); } catch (InvalidOperationException e) { stuckFixed = e.Message; }
        CoolerInfo keptFixed = null;
        bool fixedBack = await CoolerUntil(async () => (keptFixed = await CoolerStatusNow()) is { CommandedRpm: 2000, Config.Mode: "fixed" });
        File.Delete(coolerLog + ".stuckgear");
        check(stuckFixed != null && fixedBack, "THERM-28 a gear refused while on a fixed speed puts the fixed 2,000 RPM back: " + stuckFixed + " " + keptFixed?.CommandedRpm + " " + keptFixed?.Config?.Mode);
        await CoolerClient.SetAsync(new { mode = "curve" }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 });

        // A live THRM import whose manual gear the cooler refuses fails and saves nothing: the curve stays.
        File.WriteAllText(coolerLog + ".stuckgear", "");
        string importRefused = null;
        try
        {
            await CoolerClient.ImportAsync("""
                {"autoControl":false,"customSpeedEnabled":false,"customSpeedRPM":2100,"manualGear":"强劲","manualLevel":"中",
                 "activeFanCurveProfileId":"performance","tempSource":"max","tempUpdateRate":1,"tempSampleCount":1,
                 "fanCurveProfiles":[{"id":"performance","name":"Performance","curve":[{"temperature":30,"rpm":1700},{"temperature":100,"rpm":3000}]}],
                 "gearLight":true,"powerOnStart":true,"smartStartStop":"immediate","suspendTurnOff":false}
                """, CancellationToken.None);
        }
        catch (InvalidOperationException e) { importRefused = e.Message; }
        CoolerInfo afterImport = null;
        bool curveKept = await CoolerUntil(async () => (afterImport = await CoolerStatusNow()) is { CommandedRpm: 2600, Config.Mode: "curve" });
        File.Delete(coolerLog + ".stuckgear");
        check(importRefused?.Contains("acknowledged gear") == true && curveKept,
            "THERM-28 a live THRM import whose gear the cooler refuses fails and keeps the curve at 2,600 RPM: " + importRefused + " " + afterImport?.Config?.Mode + " " + afterImport?.CommandedRpm);
    }

    async Task VerifyCoolerSafetyPowerAndButton(string coolerLog, Action<bool, string> check)
    {
        // An automatic wake without a sleep notice before it (THRM system_device.go): the link is recovered at once.
        int unsignalledMark = CoolerFrames(coolerLog).Length;
        await CoolerPower("resume_automatic");
        check(await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected", CommandedRpm: 2600 } && CoolerHas(CoolerFrames(coolerLog)[unsignalledMark..], "01", ""), 30000),
            "THERM-28 an automatic wake without a sleep notice reconnects the cooler at once and the curve's 2,600 RPM returns");

        // Owner 2026-12-17 (the cooler kept running through a hibernate): with Fan and lights off while asleep on, sleep sends
        // the fan's 0 RPM and the service log says each step was done; with it off, the log says the fan was left as it was.
        {
            string sleepData = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_DATA") ?? "";
            bool Logged(string text) => SharedLines(Path.Combine(sleepData, "service.log")).Any(l => l.Contains(text));
            await CoolerClient.SetAsync(new { suspend_turn_off = true }, CancellationToken.None);
            int offMark = CoolerFrames(coolerLog).Length;
            await CoolerPower("suspend");
            bool offAsleep = await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "suspended" });
            bool fanOffSent = CoolerHas(CoolerFrames(coolerLog)[offMark..], "21", "0000");
            bool fanOffLogged = await UntilTrue(async () => await Task.FromResult(Logged("Cooler: fan off before sleep: done.") && Logged("Cooler: gear light off before sleep: done.")), 5000);
            await CoolerPower("resume");
            await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected", CommandedRpm: 2600 }, 30000);
            await CoolerClient.SetAsync(new { suspend_turn_off = false }, CancellationToken.None);
            await CoolerPower("suspend");
            bool leftLogged = await UntilTrue(async () => await Task.FromResult(Logged("Cooler: going to sleep; the fan and lights stay as they are")), 5000);
            await CoolerPower("resume");
            await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected", CommandedRpm: 2600 }, 30000);
            check(offAsleep && fanOffSent && fanOffLogged && leftLogged,
                $"THERM-28 sleep with Fan and lights off while asleep sends the fan's 0 RPM and logs each step done; with it off the log says the fan was left as it was (asleep {offAsleep}, 0 RPM sent {fanOffSent}, steps logged {fanOffLogged}, left logged {leftLogged})");
        }

        // The PC wakes without anyone at it: the cooler waits, its fan held quiet (21 0000), until you are back.
        await CoolerPower("suspend");
        bool asleep = await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "suspended" });
        int wakeMark = CoolerFrames(coolerLog).Length;
        await CoolerPower("resume_automatic");
        string[] wakeFrames = [];
        bool held = await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "wake_deferred" } && CoolerHas(wakeFrames = CoolerFrames(coolerLog)[wakeMark..], "21", "0000"), 20000);
        await Task.Delay(1500);
        wakeFrames = CoolerFrames(coolerLog)[wakeMark..];
        var waiting = await CoolerStatusNow();
        check(asleep && held && !CoolerHas(wakeFrames, "21", "280A") && waiting?.State == "wake_deferred",
            $"THERM-28 after a wake with nobody at the PC the cooler waits for you with its fan held quiet (21 0000) and is not driven to the curve ({wakeFrames.Length} frames): " + waiting?.State);
        await CoolerPower("resume");
        check(await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected", CommandedRpm: 2600 }, 30000),
            "THERM-28 once you are back the cooler is taken back and the curve's 2,600 RPM returns");

        // THERM-29 (S209): the cooler's own button picks a gear while the curve runs. By default (THRM's "keep the
        // configuration") the curve takes the fan back at once; with Follow the cooler's button the curve turns off.
        int buttonMark = CoolerFrames(coolerLog).Length;
        File.WriteAllText(coolerLog + ".button", "1");
        CoolerInfo retaken = null;
        bool retakes = await CoolerUntil(async () => !File.Exists(coolerLog + ".button") && CoolerHas(CoolerFrames(coolerLog)[buttonMark..], "23", "")
            && (retaken = await CoolerStatusNow()) is { State: "connected", Realtime: true, CommandedRpm: 2600, Config.Mode: "curve" }, 15000);
        check(retakes, "THERM-29 when the cooler's own button picks a gear while the curve runs, the curve takes the fan back at once (23, then 2,600 RPM) and stays the mode: "
            + retaken?.Realtime + " " + retaken?.Config?.Mode + " " + retaken?.CommandedRpm);
        await CoolerClient.SetAsync(new { follow_cooler_button = true }, CancellationToken.None);
        File.WriteAllText(coolerLog + ".button", "3");
        CoolerInfo followed = null;
        bool gearKept = await CoolerUntil(async () => (followed = await CoolerStatusNow()) is { State: "connected", Realtime: false, Config: { Mode: "gear", Gear: "performance", FollowCoolerButton: true } }, 15000);
        int followMark = CoolerFrames(coolerLog).Length;
        await Task.Delay(2500);
        check(gearKept && !CoolerHas(CoolerFrames(coolerLog)[followMark..], "21", "") && !CoolerHas(CoolerFrames(coolerLog)[followMark..], "23", ""),
            "THERM-29 with Follow the cooler's button on, the button's gear 3 turns the curve off and is saved as the Performance gear, with no speed commands after it: "
            + followed?.Config?.Mode + " " + followed?.Config?.Gear);
        await CoolerClient.SetAsync(new { follow_cooler_button = false, mode = "curve" }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600, Realtime: true }, 20000);

        // THERM-29: a cooler plugged in again reconnects when Windows reports it, not when the growing backoff runs out
        // (2, 5, then 10 s: about 8 s after the loss the next try is 10 s away).
        File.WriteAllText(coolerLog + ".unplugged", "");
        bool dropped2 = await CoolerUntil(async () => (await CoolerStatusNow()) is { State: not "connected" }, 30000);
        await Task.Delay(8000);
        File.Delete(coolerLog + ".unplugged");
        var arrivalClock = Stopwatch.StartNew();
        await CoolerPower("arrival");
        bool arrived = await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected" }, 4000);
        check(dropped2 && arrived, $"THERM-29 when Windows reports the cooler plugged in it reconnects at once ({arrivalClock.ElapsedMilliseconds} ms) instead of after the backoff");
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 }, 20000);

        // THERM-29: Disconnect closes the cooler without a command and it stays closed; Connect connects at once, and the
        // start-up replay sends the curve's speed at the current temperature first. A standard BS3 selects three gears.
        File.WriteAllText(coolerLog + ".product", "1003");
        await CoolerClient.SetAsync(new { connection = "disconnect" }, CancellationToken.None);
        var closedNow = await CoolerStatusNow();
        int closedMark = CoolerFrames(coolerLog).Length;
        await Task.Delay(3000);
        var stillClosed = await CoolerStatusNow();
        check(closedNow is { State: "disconnected" } && stillClosed is { State: "disconnected" } && CoolerFrames(coolerLog).Length == closedMark,
            "THERM-29 Disconnect closes the cooler without commands to it, and Pathweft does not reconnect on its own: " + closedNow?.State + " " + stillClosed?.State);
        int connectMark = CoolerFrames(coolerLog).Length;
        await CoolerClient.SetAsync(new { connection = "connect" }, CancellationToken.None);
        var bs3 = await CoolerStatusNow();
        await CoolerUntil(async () => CoolerHas(CoolerFrames(coolerLog)[connectMark..], "21", ""), 10000);
        string[] startFrames = CoolerFrames(coolerLog)[connectMark..];
        string firstSpeed = startFrames.FirstOrDefault(f => f.Contains("\"cmd\":\"21\""));
        string fourthGear = null;
        try { await CoolerClient.SetAsync(new { mode = "gear", gear = "extreme" }, CancellationToken.None); } catch (InvalidOperationException e) { fourthGear = e.Message; }
        check(bs3 is { State: "connected", GearLimit: 3 } && firstSpeed?.Contains("\"payload\":\"280A") == true,
            "THERM-29 Connect connects at once and the first speed sent is the curve's 2,600 RPM at the current temperature: " + bs3?.State + " " + firstSpeed);
        check(fourthGear?.Contains("gears 1 to 3") == true && (await CoolerStatusNow())?.Config?.Mode == "curve",
            "THERM-29 a standard BS3 selects gears 1 to 3: the fourth is refused and the settings keep the curve: " + fourthGear);
        File.Delete(coolerLog + ".product");
        await CoolerClient.SetAsync(new { connection = "disconnect" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { connection = "connect" }, CancellationToken.None);
        CoolerInfo normalAgain = null;
        check(await CoolerUntil(async () => (normalAgain = await CoolerStatusNow()) is { State: "connected", GearLimit: 4, CommandedRpm: 2600 }, 20000),
            "THERM-29 the BS2 Pro selects all four gears and the curve's 2,600 RPM continues: " + normalAgain?.GearLimit + " " + normalAgain?.CommandedRpm);
    }

    async Task VerifyCoolerSafetyEdgeCases(string root, string coolerLog, Action<bool, string> check)
    {
        string fixturePath = Path.Combine(root, "thermals-fixture.jsonl");
        // THERM-29 (audit, issue 73): a saved gear above the cooler's limit is sent as its highest gear at that gear's own
        // level: Extreme at its low level on a BS3 is gear 3 at the Performance gear's high level (3,300 RPM), not at Extreme's
        // low slot (2,800 RPM).
        await CoolerClient.SetAsync(new { gear = "performance", level = "high", gear_rpm = new[] { new[] { 1300, 1700, 1900 }, new[] { 2100, 2400, 2700 }, new[] { 2800, 3000, 3300 }, new[] { 3500, 3700, 4000 } } }, CancellationToken.None);
        await CoolerClient.SetAsync(new { gear = "extreme", level = "low" }, CancellationToken.None);
        File.WriteAllText(coolerLog + ".product", "1003");
        await CoolerClient.SetAsync(new { connection = "disconnect" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { connection = "connect" }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected", GearLimit: 3, CommandedRpm: 2600 }, 20000);
        int clampMark = CoolerFrames(coolerLog).Length;
        await CoolerClient.SetAsync(new { mode = "gear" }, CancellationToken.None);
        var clamped = await CoolerStatusNow();
        check(CoolerHas(CoolerFrames(coolerLog)[clampMark..], "26", "02E40C") && clamped?.Config is { Mode: "gear", Gear: "extreme" },
            "THERM-29 a saved Extreme gear at its low level on a standard BS3 is sent as gear 3 at the Performance gear's own high level, 3,300 RPM (26 02E40C), and the setting keeps Extreme: "
            + clamped?.Config?.Mode + " " + clamped?.Config?.Gear);
        await CoolerClient.SetAsync(new { mode = "curve" }, CancellationToken.None);
        File.Delete(coolerLog + ".product");
        await CoolerClient.SetAsync(new { connection = "disconnect" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { connection = "connect" }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected", GearLimit: 4, CommandedRpm: 2600 }, 20000);

        // THERM-29 (audit, issue 76): a cooler plugged in again while the PC waits after an automatic wake has its fan held
        // quiet again, after the earlier hold succeeded.
        await CoolerPower("suspend");
        int quietMark = CoolerFrames(coolerLog).Length;
        await CoolerPower("resume_automatic");
        bool firstQuiet = await CoolerUntil(async () => CoolerHas(CoolerFrames(coolerLog)[quietMark..], "21", "0000"), 10000);
        int replugMark = CoolerFrames(coolerLog).Length;
        await CoolerPower("arrival");
        bool renewed = await CoolerUntil(async () => CoolerHas(CoolerFrames(coolerLog)[replugMark..], "21", "0000"), 10000);
        check(firstQuiet && renewed, "THERM-29 a cooler plugged in again while the PC waits after an automatic wake has its fan held quiet again (21 0000) after the earlier hold succeeded");
        await CoolerPower("resume");
        await CoolerUntil(async () => (await CoolerStatusNow()) is { State: "connected", CommandedRpm: 2600 }, 30000);

        // THERM-29 (audit, issue 72): after Disconnect, sleep, an automatic wake, a plug-in and your return send nothing.
        await CoolerClient.SetAsync(new { connection = "disconnect" }, CancellationToken.None);
        int asleepMark = CoolerFrames(coolerLog).Length;
        await CoolerPower("suspend");
        await CoolerPower("resume_automatic");
        await Task.Delay(2500);
        await CoolerPower("arrival");
        await Task.Delay(1500);
        await CoolerPower("resume");
        await Task.Delay(2000);
        var stillOff = await CoolerStatusNow();
        int sentWhileOff = CoolerFrames(coolerLog).Length - asleepMark;
        check(sentWhileOff == 0 && stillOff is { State: "disconnected" },
            $"THERM-29 after Disconnect, sleep, an automatic wake, a plug-in and your return send nothing to the cooler ({sentWhileOff} frames) and it stays disconnected: " + stillOff?.State);

        // THERM-29 (audit, issue 75): while the curve waits for its first temperature, a gear the cooler acknowledges but does
        // not switch to is refused and not saved (the fake starts in gear 2, so gear 1 is asked).
        File.WriteAllText(fixturePath + ".stall", "");
        await Task.Delay(3500);
        File.WriteAllText(coolerLog + ".stuckgear", "");
        await CoolerClient.SetAsync(new { connection = "connect" }, CancellationToken.None);
        var waitingForTemp = await CoolerStatusNow();
        string waitRefusal = null;
        try { await CoolerClient.SetAsync(new { mode = "gear", gear = "quiet" }, CancellationToken.None); } catch (InvalidOperationException e) { waitRefusal = e.Message; }
        var afterStuck = await CoolerStatusNow();
        // The same through a THRM import of a manual gear (audit, issue 75).
        string importWaitRefusal = null;
        try
        {
            await CoolerClient.ImportAsync("""
                {"autoControl":false,"customSpeedEnabled":false,"customSpeedRPM":2100,"manualGear":"静音","manualLevel":"中",
                 "activeFanCurveProfileId":"performance","tempSource":"max","tempUpdateRate":1,"tempSampleCount":1,
                 "fanCurveProfiles":[{"id":"performance","name":"Performance","curve":[{"temperature":30,"rpm":1700},{"temperature":100,"rpm":3000}]}],
                 "gearLight":true,"powerOnStart":true,"smartStartStop":"immediate","suspendTurnOff":false}
                """, CancellationToken.None);
        }
        catch (InvalidOperationException e) { importWaitRefusal = e.Message; }
        var afterImportWait = await CoolerStatusNow();
        File.Delete(coolerLog + ".stuckgear");
        File.Delete(fixturePath + ".stall");
        check(waitingForTemp is { State: "connected" } && waitRefusal?.Contains("acknowledged gear 1") == true && afterStuck?.Config is { Mode: "curve", Gear: "extreme" },
            "THERM-29 while the curve waits for its first temperature, a gear the cooler acknowledges without switching to is refused and the settings keep the curve: "
            + waitRefusal + " " + afterStuck?.Config?.Mode + " " + afterStuck?.Config?.Gear);
        check(importWaitRefusal?.Contains("acknowledged gear 1") == true && afterImportWait?.Config is { Mode: "curve", Gear: "extreme" },
            "THERM-29 while the curve waits for its first temperature, a THRM import of a gear the cooler does not switch to is refused and the settings keep the curve: "
            + importWaitRefusal + " " + afterImportWait?.Config?.Mode + " " + afterImportWait?.Config?.Gear);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 }, 30000);

        // THERM-29 (audit, issue 74): a cooler already under realtime control at 0 RPM keeps 0 after connecting until the next
        // reading; the reading the start-up replay used does not move it again.
        await CoolerClient.SetAsync(new { connection = "disconnect" }, CancellationToken.None);
        File.WriteAllText(coolerLog + ".realtime", "");
        await Task.Delay(1200);
        File.WriteAllText(fixturePath + ".stall", "");
        int realtimeMark = CoolerFrames(coolerLog).Length;
        await CoolerClient.SetAsync(new { connection = "connect" }, CancellationToken.None);
        bool replayedSpeed = await CoolerUntil(async () => CoolerFrames(coolerLog)[realtimeMark..].Any(f => f.Contains("\"cmd\":\"21\"")), 5000);
        await Task.Delay(1500);
        string[] heldSpeeds = CoolerFrames(coolerLog)[realtimeMark..].Where(f => f.Contains("\"cmd\":\"21\"")).ToArray();
        File.Delete(fixturePath + ".stall");
        File.Delete(coolerLog + ".realtime");
        check(replayedSpeed && heldSpeeds.Length > 0 && heldSpeeds.All(f => f.Contains("\"payload\":\"0000")),
            "THERM-29 a cooler under realtime control at 0 RPM keeps 0 after connecting, with no other speed before the next reading: " + string.Join(" | ", heldSpeeds));
        CoolerInfo moved = null;
        check(await CoolerUntil(async () => (moved = await CoolerStatusNow()) is { CommandedRpm: 2600 }, 30000),
            "THERM-29 the next reading moves the fan to the curve's 2,600 RPM: " + moved?.CommandedRpm);
    }
}
#endif
