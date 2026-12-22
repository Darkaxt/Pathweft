#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer;

// Verification checks for S231: issues 258..263 and LN-13 (docs/LENOVO.md), using the fake firmware only.
public partial class MainWindow
{
    async Task VerifyLaptopS231(string root, string exe, Action<bool, string> check)
    {
        await VerifyLaptopSaveFailure259(root, exe, check);
        await VerifyLaptopRevision260(root, exe, check);
        await VerifyLaptopReadback261(root, exe, check);
        await VerifyLaptopHolderExit262(root, exe, check);
        await VerifyLaptopImport263(root, exe, check);
        await VerifyLaptopFnHoldLn13(root, exe, check);
    }

    static async Task VerifyLaptopSaveFailure259(string root, string exe, Action<bool, string> check)
    {
        using var t = new LaptopTrial(root, exe, "savefail", LaptopFixture());
        await t.Set(new { mode = "custom" });
        var saved = await t.Preset(new { action = "save", preset = new { name = "Base", values = new { cpu_long = 75 } } });
        string id = saved.Info.Config.ActivePreset.Id;
        int writesBefore = t.Log.Length;
        string tmpDir = Path.Combine(t.Data, "laptop.json.tmp");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var failed = await t.Preset(new { action = "save", preset = new { id, name = "Base", values = new { cpu_long = 110 } } });
            var after = await t.Status();
            check(failed.Outcome == "failed" && failed.Message.Contains("could not be written") && after.Config.ActivePreset.Values["cpu_long"] == 75 && t.Log.Length == writesBefore,
                $"LN-03 (#259) failed persistence reports failed, keeps service state unchanged and writes no hardware: {failed.Outcome} / {failed.Message}");
        }
        finally { Directory.Delete(tmpDir); }
    }

    static async Task VerifyLaptopRevision260(string root, string exe, Action<bool, string> check)
    {
        using var t = new LaptopTrial(root, exe, "rev260", LaptopFixture());
        var a = await t.Preset(new { action = "save", preset = new { name = "Alpha", values = new { cpu_long = 70 } } });
        var b = await t.Preset(new { action = "save", preset = new { name = "Beta", values = new { cpu_long = 85 } } });
        string idA = a.Info.Config.Presets.First(p => p.Name == "Alpha").Id;
        string idB = b.Info.Config.Presets.First(p => p.Name == "Beta").Id;
        string revB = b.Info.Config.Presets.First(p => p.Id == idB).Revision;
        await t.Preset(new { action = "choose", id = idA });
        // Modify Beta so revB is stale.
        await t.Preset(new { action = "save", preset = new { id = idB, name = "Beta", values = new { cpu_long = 95 } } });
        var stale = await t.Preset(new { action = "choose", id = idB, revision = revB, write = false });
        bool activeStillA = (await t.Status()).Config.Active == idA;
        // Now enter Custom with KeepPreset on, and send choose with write=false using fresh revision.
        await t.Set(new { keep_preset = true });
        await t.Set(new { mode = "custom" });
        string freshRevB = (await t.Status()).Config.Presets.First(p => p.Id == idB).Revision;
        var modeChanged = await t.Preset(new { action = "choose", id = idB, revision = freshRevB, write = false });
        bool stillA2 = (await t.Status()).Config.Active == idA;
        // Leave Custom and try apply: must refuse without changing active.
        await t.Set(new { mode = "balance" });
        var outside = await t.Preset(new { action = "apply", id = idB, revision = freshRevB });
        bool stillA3 = (await t.Status()).Config.Active == idA;
        check(stale.Outcome == "refused" && activeStillA && modeChanged.Outcome == "refused" && stillA2 && outside.Outcome == "refused" && stillA3,
            $"LN-03 (#260) stale revision, write mismatch and outside-Custom apply refuse without changing active: {stale.Outcome}/{modeChanged.Outcome}/{outside.Outcome}");
    }

    static async Task VerifyLaptopReadback261(string root, string exe, Action<bool, string> check)
    {
        var fixture = LaptopFixture();
        fixture["ignore"] = new JsonArray("feature.01020000"); // cpu_long setter returns ok without changing value
        using var t = new LaptopTrial(root, exe, "readback261", fixture);
        await t.Set(new { mode = "custom" });
        var saved = await t.Preset(new { action = "save", preset = new { name = "Check", values = new { cpu_long = 105 }, full_speed = false } });
        var res = await t.Preset(new { action = "apply", id = saved.Info.Config.ActivePreset.Id, revision = saved.Info.Config.ActivePreset.Revision });
        check(res.Info.PresetState == "partial" && res.Info.PresetFailed.Contains("cpu_long"),
            $"LN-03 (#261) ignored setter is detected on readback as partial with cpu_long in preset_failed: {res.Info.PresetState} [{string.Join(",", res.Info.PresetFailed)}]");

        // Unavailable full_speed read with full_speed requested -> preset_unverified.
        await t.Change(s =>
        {
            s["ignore"] = new JsonArray();
            ((JsonObject)s["wmi"]).Remove("feature.04020000");
        });
        var saved2 = await t.Preset(new { action = "save", preset = new { name = "FullCheck", values = new { cpu_long = 80 }, full_speed = true } });
        var res2 = await t.Preset(new { action = "apply", id = saved2.Info.Config.ActivePreset.Id, revision = saved2.Info.Config.ActivePreset.Revision });
        check(res2.Info.PresetState == "partial" && res2.Info.PresetUnverified.Contains("full_speed"),
            $"LN-03 (#261) unavailable full_speed read reports partial with full_speed in preset_unverified: {res2.Info.PresetState} [{string.Join(",", res2.Info.PresetUnverified)}]");
    }

    static async Task VerifyLaptopHolderExit262(string root, string exe, Action<bool, string> check)
    {
        var fixture = LaptopFixture();
        fixture["tools"] = new JsonArray("Lenovo Legion Toolkit");
        using var t = new LaptopTrial(root, exe, "holder262", fixture);
        await t.Set(new { mode = "custom" });
        await t.Preset(new { action = "save", preset = new { name = "Held", values = new { cpu_long = 88 } } });
        var waiting = await t.Set(new { keep_preset = true });
        bool heldFirst = waiting.Outcome == "waiting" && waiting.Info.PresetState == "held";
        // Close the toolkit without changing mode.
        await t.Change(s => s["tools"] = new JsonArray());
        bool appliedOnce = await UntilTrue(async () => (await t.Status()).PresetState == "applied", 5000);
        int writesAfterApply = t.Log.Count(l => l.Contains($"IDs={0x01020000} "));
        await Task.Delay(500);
        int writesLater = t.Log.Count(l => l.Contains($"IDs={0x01020000} "));
        check(heldFirst && appliedOnce && writesAfterApply == 1 && writesLater == writesAfterApply,
            $"LN-03 (#262) closing Toolkit applies held preset once without repeating: held={heldFirst}, applied={appliedOnce}, writes={writesAfterApply}->{writesLater}");
    }

    static async Task VerifyLaptopImport263(string root, string exe, Action<bool, string> check)
    {
        using var t = new LaptopTrial(root, exe, "import263", LaptopFixture());
        for (int i = 0; i < 19; i++)
            await t.Preset(new { action = "save", preset = new { name = $"Existing {i}", values = new { cpu_long = 60 } } });
        int writesBefore = t.Log.Length;
        string toolkitJson = """
            {
              "ActivePresetId": "p1",
              "Presets": {
                "p1": {
                  "Name": "BadFan",
                  "CPULongTermPowerLimit": { "Value": 999 },
                  "FanTable": { "FSS0": 1, "FSS1": 2 }
                },
                "p2": {
                  "Name": "Overflow",
                  "CPULongTermPowerLimit": { "Value": 70 }
                }
              }
            }
            """;
        var imp = await t.Preset(new { action = "import", text = toolkitJson });
        var badFan = imp.Info.Config.Presets.FirstOrDefault(p => p.Name == "BadFan");
        check(imp.Done && badFan != null && badFan.FanTable == null && badFan.FullSpeed == false
            && imp.Message.Contains("fan table left out") && imp.Message.Contains("Overflow: skipped")
            && imp.Info.Config.Presets.Length == 20 && t.Log.Length == writesBefore,
            $"LN-03 (#263) import omits malformed fan table, reports skipped presets and writes no hardware: {imp.Message}");
    }

    static async Task VerifyLaptopFnHoldLn13(string root, string exe, Action<bool, string> check)
    {
        using var t = new LaptopTrial(root, exe, "fnhold13", LaptopFixture());
        await t.Set(new { feature = "fn_lock", value = "on" });
        bool keyDown = true; // what Windows would say about the key
        using var hold = new LaptopFnHold((down, ct) => t.Ask("laptop_hold", new { down }), holdMs: 180, renewMs: 300, isDown: _ => keyDown);
        hold.SetModifiers(["ctrl"]);

        // 1. Short 100 ms press writes nothing.
        int w0 = t.Log.Length;
        hold.OnKey(0xA2, true);
        await Task.Delay(100);
        hold.OnKey(0xA2, false);
        await Task.Delay(150);
        bool shortNoWrite = t.Log.Length == w0 && (await t.Status()).Feature("fn_lock").State == "on";

        // 2. Held >= 180 ms writes off, then on at release.
        hold.OnKey(0xA2, true);
        bool wentOff = await UntilTrue(async () => (await t.Status()).Feature("fn_lock").State == "off", 1500);
        hold.OnKey(0xA2, false);
        bool wentOn = await UntilTrue(async () => (await t.Status()).Feature("fn_lock").State == "on", 1500);

        // 2b. The release was never seen (an elevated prompt took the keyboard): the next look at the key ends it.
        hold.OnKey(0xA2, true);
        await UntilTrue(async () => (await t.Status()).Feature("fn_lock").State == "off", 1500);
        keyDown = false;
        bool missedRelease = await UntilTrue(async () => (await t.Status()).Feature("fn_lock").State == "on", 1500);
        ThermalsSettings.Set(ThermalsSettings.FnHoldKey, "alt, ctrl,win");
        bool setting = ThermalsSettings.Read().FnHold == "ctrl,alt";
        ThermalsSettings.Set((ThermalsSettings.FnHoldKey, null));

        // 3. Helper goes silent -> service restores Fn lock on after timeout.
        await t.Ask("laptop_hold", new { down = true });
        bool silentOff = (await t.Status()).Feature("fn_lock").State == "off";
        bool silentRestored = await UntilTrue(async () => (await t.Status()).Feature("fn_lock").State == "on", 2000);

        // 4. Fn lock already off writes nothing.
        await t.Set(new { feature = "fn_lock", value = "off" });
        int wOff = t.Log.Length;
        await t.Ask("laptop_hold", new { down = true });
        await t.Ask("laptop_hold", new { down = false });
        bool offNoWrite = t.Log.Length == wOff;

        // 5. Toolkit running writes nothing.
        await t.Set(new { feature = "fn_lock", value = "on" });
        await t.Change(s => s["tools"] = new JsonArray("Lenovo Legion Toolkit"));
        int wTool = t.Log.Length;
        await t.Ask("laptop_hold", new { down = true });
        bool toolNoWrite = t.Log.Length == wTool && (await t.Status()).Feature("fn_lock").State == "on";

        check(shortNoWrite && wentOff && wentOn && missedRelease && setting && silentOff && silentRestored && offNoWrite && toolNoWrite,
            $"LN-13 Fn hold: short={shortNoWrite}, off={wentOff}, on={wentOn}, missed release={missedRelease}, setting={setting}, silent={silentOff}->{silentRestored}, fnOff={offNoWrite}, tool={toolNoWrite}");
    }
}
#endif
