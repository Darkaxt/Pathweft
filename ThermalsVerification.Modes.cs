#if DEBUG
using System.Text.Json.Nodes;
using FileExplorer.Automations;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    internal Task VerifyModes238Async(Action<bool, string> check)
    {
        var prevDisplayCalls = DisplayActions.CallsForVerification;
        var prevDisplayRates = DisplayActions.RatesForVerification;
        var prevDynSup = DisplayActions.DynamicSupportedForVerification;
        var prevDynAct = DisplayActions.DynamicActiveForVerification;
        var prevAutoCalls = AutomationSteps.CallsForVerification;
        var prevBrightSup = AutomationDisplay.BrightnessSupportedForVerification;
        var prevSync = AutomationDisplay.SyncBrightnessForVerification;
        string prevExcluded = ThermalsSettings.Read().ExcludedRates;

        try
        {
            // MODE-03: dynamic refresh rate, left-out rates persisted in ThermalsSettings, NextRate()
            DisplayActions.CallsForVerification = [];
            DisplayActions.RatesForVerification = (60, [60, 120, 240]);
            DisplayActions.DynamicSupportedForVerification = true;
            DisplayActions.DynamicActiveForVerification = false;

            // Cannot exclude all rates (at least one must stay)
            check(!DisplayActions.SetExcludedRates([60, 120, 240], skipDynamic: true),
                "MODE-03 refuses to exclude every refresh rate");

            // Point 27/31: left-out rates written to ThermalsSettings and read back across instances
            check(DisplayActions.SetExcludedRates([120], skipDynamic: false),
                "MODE-03 excludes 120 Hz while keeping others");
            var (loadedExcluded, loadedSkipDyn) = DisplayActions.LoadExcludedRates();
            check(loadedExcluded.Contains(120) && !loadedSkipDyn && ThermalsSettings.Read().ExcludedRates == "120",
                "MODE-03 left-out rates persist in ThermalsSettings");

            var step1 = DisplayActions.NextRate();
            check(step1.Error == null && step1.Chosen == "240 Hz", "MODE-03 NextRate skips excluded 120 Hz to 240 Hz");
            var step2 = DisplayActions.NextRate();
            check(step2.Error == null && step2.Chosen == "Dynamic" && DisplayActions.IsDynamicRateActive(),
                "MODE-03 NextRate cycles to Dynamic");
            var step3 = DisplayActions.NextRate();
            check(step3.Error == null && step3.Chosen == "60 Hz" && !DisplayActions.IsDynamicRateActive(),
                "MODE-03 NextRate cycles from Dynamic back to 60 Hz");

            // MODE-03: automation step display.rate dynamic
            AutomationSteps.CallsForVerification = [];
            string dynErr = AutomationDisplay.SetRateDynamic();
            check(dynErr == null && AutomationSteps.CallsForVerification.Contains("display.rate dynamic"),
                "MODE-03 automation display.rate supports dynamic");

            // MODE-04: brightness sync switch (off by default, stored in ThermalsSettings)
            AutomationDisplay.BrightnessSupportedForVerification = true;
            AutomationDisplay.SyncBrightnessForVerification = null;
            ThermalsSettings.Set(ThermalsSettings.SyncBrightnessKey, false);
            AutomationSteps.CallsForVerification.Clear();
            check(AutomationDisplay.SetBrightness(70) == null
                && AutomationSteps.CallsForVerification.Contains("display.brightness 70")
                && !AutomationSteps.CallsForVerification.Contains("display.brightness.sync 70"),
                "MODE-04 brightness sync is off by default");

            ThermalsSettings.Set(ThermalsSettings.SyncBrightnessKey, true);
            AutomationSteps.CallsForVerification.Clear();
            check(AutomationDisplay.SetBrightness(80) == null
                && AutomationSteps.CallsForVerification.Contains("display.brightness 80")
                && AutomationSteps.CallsForVerification.Contains("display.brightness.sync 80"),
                "MODE-04 brightness sync writes across power plans when enabled in ThermalsSettings");
        }
        finally
        {
            ThermalsSettings.Set(ThermalsSettings.ExcludedRatesKey, string.IsNullOrEmpty(prevExcluded) ? null : prevExcluded);
            ThermalsSettings.Set(ThermalsSettings.SyncBrightnessKey, null);
            DisplayActions.CallsForVerification = prevDisplayCalls;
            DisplayActions.RatesForVerification = prevDisplayRates;
            DisplayActions.DynamicSupportedForVerification = prevDynSup;
            DisplayActions.DynamicActiveForVerification = prevDynAct;
            AutomationSteps.CallsForVerification = prevAutoCalls;
            AutomationDisplay.BrightnessSupportedForVerification = prevBrightSup;
            AutomationDisplay.SyncBrightnessForVerification = prevSync;
        }

        return Task.CompletedTask;
    }

    // Point 20 & 31: AI mode and platform fan table minimum through the real pipe with FakeLenovoHost.
    static async Task VerifyModes238PipeAsync(string root, string exe, Action<bool, string> check)
    {
        // AI mode: game starts, ends, mode changes, power changes, switch off, and every write in fake log.
        var aiFixture = LaptopFixture();
        ((JsonObject)aiFixture["wmi"])["GetIntelligentSubMode"] = 0;
        ((JsonObject)aiFixture["wmi"])["GetSmartFanMode"] = 2; // Balance
        ((JsonObject)aiFixture["rows"])["LENOVO_INTELLIGENT_OP_LIST"] = new JsonArray(
            new JsonObject { ["processname"] = "gameA.exe", ["mode"] = 3 },
            new JsonObject { ["processname"] = "gameB.exe", ["mode"] = 5 });

        using (var t = new LaptopTrial(root, exe, "aimode238", aiFixture))
        {
            var status0 = await t.Status();
            check(status0.AiSupported && !status0.AiMode, "MODE-01 AI mode is supported and off by default");

            // Enable AI mode and report listed game
            await t.Set(new { ai_mode = true });
            int before = t.Log.Length;
            await LaptopClient.AiModeAsync(null, "gameB.exe", CancellationToken.None);
            check(t.Log[before..].Contains("LENOVO_GAMEZONE_DATA.SetIntelligentSubMode Data=5"),
                "MODE-01 AI mode sets listed sub-mode (5) for gameB.exe in Balance on mains");

            // Unlisted game uses first listed sub-mode (3)
            before = t.Log.Length;
            await LaptopClient.AiModeAsync(null, "unlisted.exe", CancellationToken.None);
            check(t.Log[before..].Contains("LENOVO_GAMEZONE_DATA.SetIntelligentSubMode Data=3"),
                "MODE-01 AI mode uses first listed sub-mode (3) for unlisted game");

            // Game ends -> back to 0
            before = t.Log.Length;
            await LaptopClient.AiModeAsync(null, null, CancellationToken.None);
            check(t.Log[before..].Contains("LENOVO_GAMEZONE_DATA.SetIntelligentSubMode Data=0"),
                "MODE-01 AI mode resets to 0 when game ends");

            // Game running, then mode changes away from Balance -> back to 0
            await LaptopClient.AiModeAsync(null, "gameA.exe", CancellationToken.None);
            before = t.Log.Length;
            await t.Set(new { mode = "performance" });
            check(t.Log[before..].Contains("LENOVO_GAMEZONE_DATA.SetIntelligentSubMode Data=0"),
                "MODE-01 AI mode resets to 0 when power mode leaves Balance");

            // Back to Balance, game running, then switch goes off -> back to 0
            await t.Set(new { mode = "balance" });
            await LaptopClient.AiModeAsync(null, "gameA.exe", CancellationToken.None);
            before = t.Log.Length;
            await t.Set(new { ai_mode = false });
            check(t.Log[before..].Contains("LENOVO_GAMEZONE_DATA.SetIntelligentSubMode Data=0"),
                "MODE-01 AI mode resets to 0 when switch goes off");
        }

        // Point 20: newer laptop refuses zeros in fan table; legacy laptop keeps zeros at points 0-6 and refuses 0 at point 9.
        // KEY-01: a key pressed while a request waits answers it; a number from before a restart of the service is answered at once.
        using (var keys = new LaptopTrial(root, exe, "keys238", LaptopFixture()))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var present = await keys.Ask("laptop_keys", new { after = -1L });
            clock.Restart();
            var later = await keys.Ask("laptop_keys", new { after = 999999L });
            check(present.GetProperty("supported").GetBoolean() && later.GetProperty("keys").GetArrayLength() == 0 && clock.ElapsedMilliseconds < 3000,
                "KEY-01 laptop_keys answers at once for after < 0 and after > seq");
            long seq = present.GetProperty("seq").GetInt64();
            var waiting = keys.Ask("laptop_keys", new { after = seq });
            await Task.Delay(300);
            bool waited = !waiting.IsCompleted;
            await keys.Change(s => s["keys"] = new JsonArray(FileExplorer.Thermals.SpecialKeys.FnF9));
            var pressed = await waiting;
            check(waited && pressed.GetProperty("seq").GetInt64() == seq + 1 && pressed.GetProperty("keys").EnumerateArray().Select(k => k.GetProperty("key").GetInt32()).SequenceEqual([FileExplorer.Thermals.SpecialKeys.FnF9]),
                "KEY-01 a pressed key answers the waiting request with its number: " + pressed);
            bool refused = false;
            try { await keys.Ask("laptop_unknown_op_238"); } catch (InvalidOperationException) { refused = true; }
            check(refused, "KEY-01 the service refuses an unknown laptop request");
        }

        using (var newer = new LaptopTrial(root, exe, "fanmin-new", LaptopFixture()))
        {
            var badNew = await newer.Preset(new { action = "save", preset = new { name = "ZeroNew", fan_table = new[] { 0, 0, 0, 0, 0, 0, 0, 1, 3, 5 } } });
            check(!badNew.Done, "MODE-02 newer platform refuses zeros in fan table");
        }

        var legacyFixture = LaptopFixture();
        var lwmi = (JsonObject)legacyFixture["wmi"];
        var lrows = (JsonObject)legacyFixture["rows"];
        lwmi["IsSupportSmartFan"] = 5;
        lwmi["GetSmartFanMode"] = 255;
        lwmi.Remove("feature.00090000");
        lwmi["Get_Legion_Device_Support_Feature"] = 0;
        lwmi["Fan_Get_FullSpeed"] = 0;
        foreach (string gone in new[] { "LENOVO_CAPABILITY_DATA_00", "LENOVO_CAPABILITY_DATA_01", "LENOVO_DISCRETE_DATA" }) lrows.Remove(gone);
        lwmi["CPU_Get_LongTerm_PowerLimit"] = new JsonObject { ["CurrentLongTerm_PowerLimit"] = 55, ["MinLongTerm_PowerLimit"] = 35, ["MaxLongTerm_PowerLimit"] = 90, ["step"] = 5 };
        lwmi["CPU_Get_Default_PowerLimit"] = new JsonObject { ["DefaultLongTermPowerlimit"] = 55, ["DefaultShortTermPowerlimit"] = 80 };

        using (var legacy = new LaptopTrial(root, exe, "fanmin-legacy", legacyFixture))
        {
            var okLegacy = await legacy.Preset(new { action = "save", preset = new { name = "ZeroOk", fan_table = new[] { 0, 0, 0, 0, 0, 0, 0, 1, 3, 5 } } });
            var badLegacy = await legacy.Preset(new { action = "save", preset = new { name = "ZeroBad", fan_table = new[] { 0, 0, 0, 0, 0, 0, 0, 1, 3, 0 } } });
            check(okLegacy.Done && !badLegacy.Done,
                "MODE-02 legacy platform accepts [0,0,0,0,0,0,0,1,3,5] and refuses 0 at hottest points");
        }
    }
}
#endif
