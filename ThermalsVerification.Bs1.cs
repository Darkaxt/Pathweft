#if DEBUG
// THERM-53 (docs/THERMALS-COOLER.md): fake-cooler verification for the BS1 cooler (USB HID and Bluetooth LE).
using System.IO;
using System.Text.Json;
using FileExplorer.Thermals;
using Pathweft.Hardware.Cooler;
using Windows.Devices.Bluetooth;

namespace FileExplorer;

public partial class MainWindow
{
    static async Task VerifyBs1(string coolerLog, Action<bool, string> check)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(90));

        // Helper: disconnect, swap fake markers, and reconnect.
        async Task<CoolerInfo> WaitState(string wanted, int timeoutMs = 8000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            CoolerInfo last = null;
            while (DateTime.UtcNow < deadline)
            {
                last = await CoolerClient.StatusAsync(cancel.Token);
                if (last?.State == wanted) return last;
                await Task.Delay(150, cancel.Token);
            }
            return last;
        }

        void ClearMarkers()
        {
            foreach (string ext in new[]
            {
                ".bs1-usb", ".bs1-ble", ".bs1-unresponsive", ".ble-unavailable", ".ble-cccd-fail",
                ".ble-bogus", ".bs1-gear-byte", ".disconnect-on-kick", ".unplugged", ".silent"
            })
                try { File.Delete(coolerLog + ext); } catch (IOException) { }
        }

        try
        {
            // 1. Power hint, state text, and A11 direct in-process BS1 logic checks.
            check(CoolerClient.PowerHint(null, true, "BS1") == "BS1 can reach up to 3,000 RPM in overclock mode.",
                "THERM-53 BS1 power hint text matches specification");
            check(CoolerClient.StateText("unresponsive").Contains("unplug and replug", StringComparison.OrdinalIgnoreCase),
                "THERM-53 unresponsive state text tells user to unplug and replug");

            // A11: IsValidHidCandidate (wrong VID, wrong PID, usage < 0xFF00 refused).
            check(Bs1Logic.IsValidHidCandidate(0x04A0, 0x2501, 0xFF00)
                && !Bs1Logic.IsValidHidCandidate(0x37D7, 0x2501, 0xFF00)
                && !Bs1Logic.IsValidHidCandidate(0x04A0, 0x1002, 0xFF00)
                && !Bs1Logic.IsValidHidCandidate(0x04A0, 0x2501, 0x0001),
                "THERM-53 IsValidHidCandidate accepts 04A0:2501 >= FF00 and refuses wrong VID/PID/usage");

            // A11: TryParseIncoming & TryDecodeStatus (malformed, truncated, bad checksum).
            check(!Bs1Logic.TryParseIncoming([], out _, out _, out _)
                && !Bs1Logic.TryParseIncoming([0x5A, 0xA5, 0xEF, 0x09, 0x32], out _, out _, out _)
                && Bs1Logic.TryParseIncoming([0x5A, 0xA5, 0x08, 0x03, 0x02, 0xFF], out _, out _, out bool badSum) && !badSum
                && !Bs1Logic.TryDecodeStatus([0x32, 0x00, 0x00], isBle: false, out _, out _, out _, out _, out _, out _)
                && Bs1Logic.TryDecodeStatus([0x6A, 0x00, 0x00, 0x34, 0x08, 0x34, 0x08], isBle: true, out int bleGear, out _, out _, out _, out int bleMaxGear, out _)
                && bleGear == 2 && bleMaxGear == 4
                && Bs1Logic.TryDecodeStatus([0x32, 0x00, 0x00, 0x34, 0x08, 0x34, 0x08], isBle: false, out int usbGear, out _, out _, out _, out int usbMaxGear, out _)
                && usbGear == 2 && usbMaxGear == 0,
                "THERM-53 TryParseIncoming/TryDecodeStatus reject malformed/truncated/bad-checksum and decode BLE 6A & USB 32 as gear 2");

            // A11: Bs1BleSelector (named at once, non-BS1 ignored, unnamed known address at once, unnamed after 3 s, deadline).
            var sel = new Bs1BleSelector(0xAAAABBBBCCCCUL);
            check(sel.Evaluate(1, BluetoothAddressType.Public, "Flydigi BS1", false, TimeSpan.Zero)?.Address == 1
                && sel.Evaluate(2, BluetoothAddressType.Public, "bs1-lower", true, TimeSpan.Zero) == null
                && sel.Evaluate(3, BluetoothAddressType.Public, "OtherFan", true, TimeSpan.FromSeconds(5)) == null
                && sel.Evaluate(0xAAAABBBBCCCCUL, BluetoothAddressType.Public, "", true, TimeSpan.Zero)?.Address == 0xAAAABBBBCCCCUL
                && sel.Evaluate(4, BluetoothAddressType.Public, "", true, TimeSpan.FromSeconds(1)) == null
                && sel.AtDeadline()?.Address == 4
                && sel.Evaluate(5, BluetoothAddressType.Public, "", true, TimeSpan.FromSeconds(3))?.Address == 5,
                "THERM-53 Bs1BleSelector handles named, non-BS1, known-address, 3 s unnamed, and deadline timing");

            // A11: ShouldAllowBleScan (each family and manual override).
            check(!Bs1Logic.ShouldAllowBleScan(false, "bs23", false, TimeSpan.Zero)
                && Bs1Logic.ShouldAllowBleScan(true, "bs23", true, TimeSpan.Zero)
                && Bs1Logic.ShouldAllowBleScan(false, "bs1", true, TimeSpan.Zero)
                && Bs1Logic.ShouldAllowBleScan(false, null, false, TimeSpan.Zero)
                && !Bs1Logic.ShouldAllowBleScan(false, null, true, TimeSpan.FromMinutes(14))
                && Bs1Logic.ShouldAllowBleScan(false, null, true, TimeSpan.FromMinutes(15)),
                "THERM-53 ShouldAllowBleScan enforces bs23/bs1/unknown 15-min throttle and manual override");

            // A11 / A1: AggregateException wrapping BleUnavailableException is classified as Bluetooth unavailable.
            check(Bs1Logic.IsBluetoothUnavailable(new AggregateException(new BleUnavailableException("Bluetooth unavailable"))),
                "THERM-53 A1 AggregateException wrapping BleUnavailableException is handled cleanly");

            // 2. BS1 USB HID unresponsive: marks state unresponsive and suppresses BLE fallback.
            await CoolerClient.SetAsync(new { connection = "disconnect" }, cancel.Token);
            ClearMarkers();
            File.WriteAllText(coolerLog + ".bs1-usb", "");
            File.WriteAllText(coolerLog + ".bs1-ble", "");
            File.WriteAllText(coolerLog + ".bs1-unresponsive", "");
            bool connectFailed = false;
            try { await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token); }
            catch (InvalidOperationException ex) { connectFailed = ex.Message.Contains("unplug and replug", StringComparison.OrdinalIgnoreCase); }
            var unresp = await CoolerClient.StatusAsync(cancel.Token);
            check(connectFailed && unresp is { State: "unresponsive", Bs1Unresponsive: true },
                "THERM-53 BS1 USB unresponsive suppresses BLE fallback and reports unplug and replug");

            // 3. BS1 USB HID connect: model BS1, transport USB, gear 0x32 -> gear 2, USB 32-byte envelope golden frames.
            ClearMarkers();
            File.WriteAllText(coolerLog + ".bs1-usb", "");
            File.WriteAllText(coolerLog + ".bs1-gear-byte", "32");
            await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token);
            var usbStatus = await WaitState("connected");
            check(usbStatus is { State: "connected", Model: "BS1", IsBs1: true, TransportLabel: "USB", Gear: "standard" },
                "THERM-53 BS1 USB connects with model BS1, transport USB, and gear byte 32 as gear 2");

            int mark = SharedLines(coolerLog).Length;
            await CoolerClient.SetAsync(new { mode = "gear", gear = "standard" }, cancel.Token);
            await CoolerClient.SetAsync(new { power_on_start = true }, cancel.Token);
            await CoolerClient.SetAsync(new { power_on_start = false }, cancel.Token);
            string[] usbLines = SharedLines(coolerLog).Skip(mark).ToArray();
            // Gear 2 USB 32-byte envelope: 01 5A A5 08 03 02 00..00 0D
            string expectedGear2Usb = "015AA5080302" + new string('0', 50) + "0D";
            string expectedPowerOnUsb = "015AA50C0301" + new string('0', 50) + "10";
            string expectedPowerOffUsb = "015AA50C0302" + new string('0', 50) + "11";
            check(usbLines.Any(l => l.Contains(expectedGear2Usb, StringComparison.OrdinalIgnoreCase)),
                "THERM-53 BS1 USB gear 2 golden 32-byte envelope (01 5A A5 08 03 02 ... 0D)");
            check(usbLines.Any(l => l.Contains(expectedPowerOnUsb, StringComparison.OrdinalIgnoreCase))
                && usbLines.Any(l => l.Contains(expectedPowerOffUsb, StringComparison.OrdinalIgnoreCase)),
                "THERM-53 BS1 USB power-on start golden 32-byte envelopes (0C 01/02)");

            // Capability gating: BS1 never receives BS2/BS3-only frames (01, 02, 03, 04, 07, 09, 0B, 0D, 24, 26, 27, 41..44, 46..48).
            await CoolerClient.SetAsync(new { gear_light = false, smart_start_stop = "immediate", lights = "single", colours = new[] { "FF0000" } }, cancel.Token);
            string[] allBs1Lines = SharedLines(coolerLog).Skip(mark).ToArray();
            string[] forbidden = ["\"cmd\":\"01\"", "\"cmd\":\"02\"", "\"cmd\":\"03\"", "\"cmd\":\"04\"", "\"cmd\":\"07\"",
                "\"cmd\":\"09\"", "\"cmd\":\"0B\"", "\"cmd\":\"0D\"", "\"cmd\":\"24\"", "\"cmd\":\"26\"", "\"cmd\":\"27\"",
                "\"cmd\":\"41\"", "\"cmd\":\"42\"", "\"cmd\":\"43\"", "\"cmd\":\"44\"", "\"cmd\":\"46\"", "\"cmd\":\"47\"", "\"cmd\":\"48\""];
            check(!allBs1Lines.Any(l => forbidden.Any(f => l.Contains(f, StringComparison.OrdinalIgnoreCase))),
                "THERM-53 BS1 never receives BS2/BS3-only frames");

            // Maintenance and debug console (A4) are refused on BS1.
            bool maintRefused = false;
            try { await CoolerClient.MaintenanceAsync("initialize", cancel.Token); }
            catch (InvalidOperationException) { maintRefused = true; }
            check(maintRefused, "THERM-53 controller maintenance is refused on BS1");

            await CoolerClient.SetAsync(new { debug_mode = true }, cancel.Token);
            bool debugRefused = false;
            try { await CoolerClient.DebugSendAsync("01", 200, false, cancel.Token); }
            catch (InvalidOperationException ex) { debugRefused = ex.Message.Contains("BS2/BS3", StringComparison.OrdinalIgnoreCase); }
            await CoolerClient.SetAsync(new { debug_mode = false }, cancel.Token);
            check(debugRefused, "THERM-53 A4 debug console refuses BS1 with BS2/BS3-only message");

            // 4. BS1 zero-to-positive kick: 21 0000 then positive target -> 23, 21 max(target,1700), 21 target.
            await CoolerClient.SetAsync(new { mode = "fixed", rpm = 0 }, cancel.Token);
            mark = SharedLines(coolerLog).Length;
            await CoolerClient.SetAsync(new { mode = "fixed", rpm = 1200 }, cancel.Token);
            string[] kickLines = SharedLines(coolerLog).Skip(mark).ToArray();
            int idx23 = Array.FindIndex(kickLines, l => l.Contains("\"cmd\":\"23\""));
            int idxKick = Array.FindIndex(kickLines, l => l.Contains("\"cmd\":\"21\"") && l.Contains("\"payload\":\"A406\""));
            int idxTarget = Array.FindIndex(kickLines, l => l.Contains("\"cmd\":\"21\"") && l.Contains("\"payload\":\"B004\""));
            check(idx23 >= 0 && idxKick > idx23 && idxTarget > idxKick,
                "THERM-53 BS1 zero-to-positive kick sends 23, then 1700 RPM (A406), then target 1200 RPM (B004)");

            // 5. Disconnect during kick fails cleanly.
            await CoolerClient.SetAsync(new { mode = "fixed", rpm = 0 }, cancel.Token);
            File.WriteAllText(coolerLog + ".disconnect-on-kick", "");
            bool kickFailed = false;
            try { await CoolerClient.SetAsync(new { mode = "fixed", rpm = 1400 }, cancel.Token); }
            catch (InvalidOperationException) { kickFailed = true; }
            check(kickFailed, "THERM-53 disconnect during BS1 zero-to-positive kick fails cleanly");

            // 6. BS1 BLE: unavailable, CCCD fail, bogus peer, and successful BLE connect with gear 6A -> gear 2.
            await CoolerClient.SetAsync(new { connection = "disconnect" }, cancel.Token);
            ClearMarkers();
            File.WriteAllText(coolerLog + ".bs1-ble", "");
            File.WriteAllText(coolerLog + ".ble-unavailable", "");
            bool bleUnavail = false;
            try { await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token); }
            catch (InvalidOperationException ex) { bleUnavail = ex.Message.Contains("Bluetooth unavailable", StringComparison.OrdinalIgnoreCase); }
            check(bleUnavail, "THERM-53 BS1 BLE unavailable reported cleanly");

            File.Delete(coolerLog + ".ble-unavailable");
            File.WriteAllText(coolerLog + ".ble-cccd-fail", "");
            bool cccdRefused = false;
            try { await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token); }
            catch (InvalidOperationException) { cccdRefused = true; }
            check(cccdRefused, "THERM-53 BS1 BLE failed subscription refuses admission");

            File.Delete(coolerLog + ".ble-cccd-fail");
            File.WriteAllText(coolerLog + ".ble-bogus", "");
            bool bogusRefused = false;
            try { await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token); }
            catch (InvalidOperationException) { bogusRefused = true; }
            check(bogusRefused, "THERM-53 BS1 BLE bogus FFF0 peer refuses admission");

            File.Delete(coolerLog + ".ble-bogus");
            File.WriteAllText(coolerLog + ".bs1-gear-byte", "6A");
            await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token);
            var bleStatus = await WaitState("connected");
            check(bleStatus is { State: "connected", Model: "BS1", IsBs1: true, TransportLabel: "Bluetooth", Gear: "standard", MaxCode: 6 },
                "THERM-53 BS1 BLE connects with transport Bluetooth and gear byte 6A as gear 2 with ceiling 6");

            // Golden BLE raw frames (no 32-byte USB envelope).
            mark = SharedLines(coolerLog).Length;
            await CoolerClient.SetAsync(new { mode = "gear", gear = "quiet" }, cancel.Token);
            await CoolerClient.SetAsync(new { mode = "fixed", rpm = 0 }, cancel.Token);
            string[] bleLines = SharedLines(coolerLog).Skip(mark).ToArray();
            check(bleLines.Any(l => l.Contains("\"raw\":\"5AA50803010C\"")),
                "THERM-53 BS1 BLE gear 1 golden raw frame (5A A5 08 03 01 0C)");
            check(bleLines.Any(l => l.Contains("\"raw\":\"5AA5230225\""))
                && bleLines.Any(l => l.Contains("\"raw\":\"5AA52104000025\"")),
                "THERM-53 BS1 BLE enter-realtime (5A A5 23 02 25) and 0 RPM (5A A5 21 04 00 00 25) golden raw frames");

            // 7. BS1 3 s heartbeat: in gear 45 only; in realtime 23/45 alternation.
            await CoolerClient.SetAsync(new { mode = "gear", gear = "quiet" }, cancel.Token);
            mark = SharedLines(coolerLog).Length;
            await Task.Delay(3400, cancel.Token);
            string[] gearHb = SharedLines(coolerLog).Skip(mark).ToArray();
            check(gearHb.Any(l => l.Contains("\"raw\":\"5AA5450247\"")) && !gearHb.Any(l => l.Contains("\"raw\":\"5AA5230225\"")),
                "THERM-53 BS1 3 s heartbeat in gear sends 45 only");

            await CoolerClient.SetAsync(new { mode = "fixed", rpm = 2000 }, cancel.Token);
            mark = SharedLines(coolerLog).Length;
            await Task.Delay(6600, cancel.Token);
            string[] rtHb = SharedLines(coolerLog).Skip(mark).ToArray();
            check(rtHb.Any(l => l.Contains("\"raw\":\"5AA5230225\"")) && rtHb.Any(l => l.Contains("\"raw\":\"5AA5450247\"")),
                "THERM-53 BS1 3 s heartbeat in realtime alternates 23 and 45");

            // 8. Restore BS2/BS3 fake and confirm BS2/BS3 frames remain unchanged.
            await CoolerClient.SetAsync(new { connection = "disconnect" }, cancel.Token);
            ClearMarkers();
            await CoolerClient.SetAsync(new { connection = "connect" }, cancel.Token);
            var bs2Status = await WaitState("connected");
            check(bs2Status is { State: "connected", IsBs1: false, TransportLabel: "USB" },
                "THERM-53 BS2/BS3 fake reconnects cleanly and remains unchanged");
        }
        finally
        {
            ClearMarkers();
        }
    }
}
#endif
