#if DEBUG
using System.Diagnostics;
using System.IO;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    async Task VerifyCoolerGearAndLights(string root, string coolerLog, CoolingView cooling, Action<bool, string> check)
    {
        // THERM-17: gear, fixed speed, lights and a refused curve.
        await cooling.ModeForVerificationAsync("gear");
        int mark = CoolerFrames(coolerLog).Length;
        await cooling.GearForVerificationAsync("quiet");
        bool GearSent() => CoolerFrames(coolerLog)[mark..].Any(f => f.Contains("\"cmd\":\"08\"") && f.Contains("\"payload\":\"01") || f.Contains("\"cmd\":\"26\"") && f.Contains("\"payload\":\"00"));
        check(await CoolerUntil(() => Task.FromResult(GearSent())) && (await CoolerStatusNow())?.Config?.Gear == "quiet" && cooling.ResultForVerification == "Applied",
            "THERM-17 the Quiet gear selects gear 1 on the cooler: " + cooling.ResultForVerification);
        mark = CoolerFrames(coolerLog).Length;
        await CoolerClient.SetAsync(new { lights = "single", colours = new[] { "FF8000" } }, CancellationToken.None);
        // THRM's upload: enable, init (41), the programme in 0x47 frames, commit (43).
        bool Uploaded() { var f = CoolerFrames(coolerLog)[mark..]; return f.Any(l => l.Contains("\"cmd\":\"41\"")) && f.Any(l => l.Contains("\"cmd\":\"47\"") && l.Contains("FF8000")) && f.Any(l => l.Contains("\"cmd\":\"43\"") && l.Contains("\"payload\":\"01\"")); }
        check(await CoolerUntil(() => Task.FromResult(Uploaded())), "THERM-17 one colour uploads a light programme to the cooler");
        // THERM-30 (THRM rgb.go): one colour does not use the light speed, so changing it gives the same programme: nothing is sent.
        await Task.Delay(500);
        mark = CoolerFrames(coolerLog).Length;
        await CoolerClient.SetAsync(new { light_speed = "fast" }, CancellationToken.None);
        await Task.Delay(1500);
        check(!CoolerFrames(coolerLog)[mark..].Any(l => l.Contains("\"cmd\":\"41\"") || l.Contains("\"cmd\":\"47\"") || l.Contains("\"cmd\":\"46\"")),
            "THERM-30 the same light programme is not uploaded again: changing the speed of one colour sends no 41/47/46 frames");
        string invalid = null;
        try { await CoolerClient.CurveAsync(new { profile = "performance", points = new[] { new[] { 30, 2000 }, new[] { 40, 1000 } } }, CancellationToken.None); } catch (InvalidOperationException e) { invalid = e.Message; }
        check(invalid != null && (await CoolerStatusNow())?.Config?.Active.Points.Length == 4, "THERM-17 a curve whose speed falls is refused and the curve is kept: " + invalid);
        await cooling.ModeForVerificationAsync("curve");
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 });

        // THERM-30 (THRM updateSmartTemperatureLightLocked): by temperature, a band with the same preset sends nothing, the same
        // bands again start nothing, and a new preset waits until it has been wanted for 3 s.
        {
            string temps = Path.Combine(root, "thermals-fixture.jsonl") + ".temp";
            bool Has(string[] f, string cmd, string payload) => f.Any(l => l.Contains($"\"cmd\":\"{cmd}\"") && l.Contains($"\"payload\":\"{payload}\""));
            int Count(string[] f, string cmd) => f.Count(l => l.Contains($"\"cmd\":\"{cmd}\""));
            File.WriteAllText(temps, "50 40");
            await Task.Delay(2500);
            int start = CoolerFrames(coolerLog).Length;
            var bands = new[] { new[] { 0, 1 }, new[] { 45, 1 }, new[] { 70, 2 } };
            await CoolerClient.SetAsync(new { lights = "smart_temp", bands }, CancellationToken.None);
            CoolerInfo banded = null;
            bool band1 = await CoolerUntil(async () => (banded = await CoolerStatusNow()) is { LightBand: 1 }, 8000);
            await Task.Delay(2000);
            string[] f1 = CoolerFrames(coolerLog)[start..];
            check(band1 && Count(f1, "44") == 2 && Has(f1, "44", "00") && Has(f1, "44", "01"),
                $"THERM-30 by temperature starts with 44 00 and the first band's preset (44 01); at 50 °C the second band, with the same preset, sends nothing more: band {banded?.LightBand}, {Count(f1, "44")} preset frames");
            int again = CoolerFrames(coolerLog).Length;
            await CoolerClient.SetAsync(new { lights = "smart_temp", bands }, CancellationToken.None);
            await Task.Delay(1500);
            check(Count(CoolerFrames(coolerLog)[again..], "44") == 0, "THERM-30 asking for the same temperature bands again sends nothing to the cooler");
            int hot = CoolerFrames(coolerLog).Length;
            var clock = Stopwatch.StartNew();
            File.WriteAllText(temps, "80 60");
            bool switched = await CoolerUntil(() => Task.FromResult(Has(CoolerFrames(coolerLog)[hot..], "44", "02")), 15000);
            long waited = clock.ElapsedMilliseconds;
            CoolerInfo third = await CoolerStatusNow();
            check(switched && waited >= 2500 && third?.LightBand == 2 && Count(CoolerFrames(coolerLog)[hot..], "44") == 1,
                $"THERM-30 at 80 °C the third band's preset (44 02) is sent once, only after it has been wanted for 3 s ({waited} ms): band {third?.LightBand}");
            // Audit issue 81: the strip refuses a change to Off; the setting stays by temperature and, once the strip answers
            // again, the next readings send the band's preset again.
            File.WriteAllText(coolerLog + ".lightfail", "");
            string refusedOff = null;
            try { await CoolerClient.SetAsync(new { lights = "off" }, CancellationToken.None); } catch (InvalidOperationException e) { refusedOff = e.Message; }
            int healed = CoolerFrames(coolerLog).Length;
            File.Delete(coolerLog + ".lightfail");
            CoolerInfo kept = null;
            bool resumed = await CoolerUntil(async () => Has(CoolerFrames(coolerLog)[healed..], "44", "02") && (kept = await CoolerStatusNow()) is { LightBand: 2 }, 20000);
            check(refusedOff != null && resumed && kept?.Config?.Lights == "smart_temp",
                $"THERM-30 a refused change from the lights by temperature to Off keeps them by temperature, and once the strip answers the band's preset is sent again (audit issue 81): {refusedOff} / band {kept?.LightBand} {kept?.Config?.Lights}");
            // Audit issue 82: the strip's switch-off (46 00) takes effect but its answer is lost; the change is refused, and
            // the band's preset that follows switches the strip on (46 01) before it, so the strip is not left dark.
            File.WriteAllText(coolerLog + ".offloss", "");
            string lostOff = null;
            try { await CoolerClient.SetAsync(new { lights = "off" }, CancellationToken.None); } catch (InvalidOperationException e) { lostOff = e.Message; }
            File.Delete(coolerLog + ".offloss");
            int lostMark = CoolerFrames(coolerLog).Length;
            CoolerInfo relitBand = null;
            bool backOn = await CoolerUntil(async () => Has(CoolerFrames(coolerLog)[lostMark..], "44", "02") && (relitBand = await CoolerStatusNow()) is { LightBand: 2 }, 20000);
            string[] lostFrames = CoolerFrames(coolerLog)[lostMark..];
            int on = Array.FindIndex(lostFrames, l => l.Contains("\"cmd\":\"46\"") && l.Contains("\"payload\":\"01\""));
            int preset = Array.FindIndex(lostFrames, l => l.Contains("\"cmd\":\"44\"") && l.Contains("\"payload\":\"02\""));
            check(lostOff != null && backOn && on >= 0 && on < preset && relitBand?.Config?.Lights == "smart_temp",
                $"THERM-30 when the answer to the strip's switch-off is lost, the next band's preset switches the strip on first (46 01 before 44 02) (audit issue 82): {lostOff} / band {relitBand?.LightBand}");
            File.Delete(temps);
            await CoolerClient.SetAsync(new { lights = "single", colours = new[] { "FF8000" } }, CancellationToken.None);
            await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 }, 20000);
        }
    }
}
#endif
