#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-12, LN-14, LN-15 (docs/LENOVO.md): verification of the hardware service's per-key effects, screen colours and four-zone
// presets on LaptopTrial with the fake host.
public partial class MainWindow
{
    /// Scenario "lights" (LN-12, LN-14 to LN-17). Every part runs even when one before it failed, so one run names all of them.
    async Task VerifyLights236(string root, Action<bool, string> check)
    {
        string exe = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_EXE");
        check(File.Exists(exe) && Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE") is { Length: > 0 }, "LN-11 the lights scenario has a test copy of the hardware service and never asks the installed one");
        DisplayActions.CallsForVerification = [];
        var failed = new List<string>();
        void Collect(bool passed, string criterion) { try { check(passed, criterion); } catch (InvalidOperationException) { failed.Add(criterion); } }
        async Task Part(string name, Func<Task> run)
        {
            try { await run(); }
            catch (Exception ex) { failed.Add(name + ": " + ex); }
        }
        await Part("keyboard service", () => VerifyKeyboardLightsAsync(root, exe, Collect));
        await Part("screen reader", () => VerifyLightScreenAsync(Collect));
        await Part("keyboard window", () => VerifyKeyboardLightsUiAsync(root, Collect));
        await Part("lamps", () => VerifyLampsAsync(root, exe, Collect));
        await Part("light program", () => VerifyAmbientAsync(root, Collect));
        DisplayActions.CallsForVerification = null;
        if (failed.Count > 0) throw new InvalidOperationException(failed.Count + " failed: " + string.Join(" | ", failed));
    }

    async Task VerifyKeyboardLightsAsync(string root, string exe, Action<bool, string> check)
    {
        var absent = NetworkClient.AbsentFor;
        NetworkClient.AbsentFor = TimeSpan.FromMilliseconds(200);
        try
        {
            await VerifySpectrumReports(root, exe, check);
            await VerifySpectrumGuards(root, exe, check);
            await VerifySpectrumScreen(root, exe, check);
            await VerifyZonePresets(root, exe, check);
        }
        finally { NetworkClient.AbsentFor = absent; }
    }

    /// Independently builds a CB effect-description report from the toolkit's Native.cs layout (LENOVO_SPECTRUM_EFFECT_DESCRIPTION).
    static string ExpectedSpectrumReport(int profile, params (byte Type, byte Speed, byte Turn, byte Dir, byte ColourMode, byte[][] Colours, ushort[] Keys)[] effects)
    {
        var buf = new byte[960];
        buf[0] = 7; buf[1] = 0xCB;
        buf[4] = (byte)profile; buf[5] = 1; buf[6] = 1;
        int pos = 7;
        for (int i = 0; i < effects.Length; i++)
        {
            var e = effects[i];
            buf[pos++] = (byte)(i + 1);
            buf[pos++] = 6; buf[pos++] = 1; buf[pos++] = e.Type;
            buf[pos++] = 2; buf[pos++] = e.Speed;
            buf[pos++] = 3; buf[pos++] = e.Turn;
            buf[pos++] = 4; buf[pos++] = e.Dir;
            buf[pos++] = 5; buf[pos++] = e.ColourMode;
            buf[pos++] = 6; buf[pos++] = 0;
            buf[pos++] = (byte)e.Colours.Length;
            foreach (var c in e.Colours) { buf[pos++] = c[0]; buf[pos++] = c[1]; buf[pos++] = c[2]; }
            buf[pos++] = (byte)e.Keys.Length;
            foreach (ushort k in e.Keys) { BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos, 2), k); pos += 2; }
        }
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), (ushort)(pos - 4));
        return "hid " + Convert.ToHexString(buf.AsSpan(0, pos));
    }

    static JsonObject SpectrumFixture(int rows = 2, int cols = 3, int[][] grid = null, int[] extra = null)
    {
        var state = LaptopFixture();
        var lights = (JsonObject)state["lights"];
        lights["rows"] = rows;
        lights["columns"] = cols;
        if (grid != null) lights["grid"] = new JsonArray(grid.Select(r => (JsonNode)new JsonArray(r.Select(c => (JsonNode)c).ToArray())).ToArray());
        if (extra != null) lights["extra"] = new JsonArray(extra.Select(c => (JsonNode)c).ToArray());
        lights["state"] = new JsonArray(new JsonArray(1, 0xFF0000), new JsonArray(2, 0x00FF00));
        return state;
    }

    static async Task VerifySpectrumReports(string root, string exe, Action<bool, string> check)
    {
        var state = SpectrumFixture(rows: 2, cols: 3, grid: [[1, 2, 0xA8], [4, 5, 6]], extra: [0x101, 0x102]);
        using (var t = new LaptopTrial(root, exe, "spectrum-reports", state))
        {
            var map = await t.Ask("laptop_lights", new { get = "map" });
            check(map.GetProperty("layout").GetString() == "keyboard" && map.GetProperty("keys").GetString() == "iso"
                && map.GetProperty("extra").GetArrayLength() == 2 && map.GetProperty("types").GetArrayLength() == 16,
                "LN-12 laptop_lights map reads C4/C5, detects ISO from 0xA8 and lists all 16 effect types");

            var live = await t.Ask("laptop_lights", new { get = "state" });
            var cols = live.GetProperty("colours");
            var active = await t.Ask("laptop_lights", new { get = "active" });
            check(active.GetProperty("profile").GetInt32() == 2 && active.GetProperty("brightness").GetInt32() == 5, "LN-12 the profile and level now are read from the keyboard, so its own keys show");
            check(cols.GetArrayLength() == 2 && cols[0][0].GetInt32() == 1 && cols[0][1].GetInt32() == 0xFF0000,
                "LN-12 laptop_lights state returns live key colours from a plain feature read");

            async Task<bool> CheckCase(string label, object[] effects, string expectedHex)
            {
                int mark = t.Log.Length;
                var ans = await t.Set(new { keyboard = new { write_profile = new { profile = 1, effects, revision = (string)null } } });
                string sent = t.Log[mark..].LastOrDefault(l => l.StartsWith("hid 07CB", StringComparison.Ordinal));
                bool ok = ans.Outcome == "applied" && sent == expectedHex;
                check(ok, $"LN-12 {label}: bytes match toolkit ({ans.Outcome})");
                return ok;
            }

            await CheckCase("always with one colour",
                [new { type = "always", speed = 0, direction = "none", turn = "none", colours = new[] { "FF0000" }, random = false, boost = false, keys = new[] { 1, 2 } }],
                ExpectedSpectrumReport(1, (11, 0, 0, 0, 2, [[0xFF, 0x00, 0x00]], [1, 2])));

            await CheckCase("colour_change with list of colours",
                [new { type = "colour_change", speed = 2, direction = "none", turn = "none", colours = new[] { "FF0000", "00FF00" }, random = false, boost = false, keys = new[] { 1 } }],
                ExpectedSpectrumReport(1, (3, 2, 0, 0, 2, [[0xFF, 0x00, 0x00], [0x00, 0xFF, 0x00]], [1])));

            await CheckCase("colour_change with random colours",
                [new { type = "colour_change", speed = 1, direction = "none", turn = "none", colours = Array.Empty<string>(), random = true, boost = false, keys = new[] { 1 } }],
                ExpectedSpectrumReport(1, (3, 1, 0, 0, 1, [], [1])));

            await CheckCase("rainbow_wave with direction",
                [new { type = "rainbow_wave", speed = 3, direction = "right", turn = "none", colours = Array.Empty<string>(), random = false, boost = false, keys = new[] { 1, 2 } }],
                ExpectedSpectrumReport(1, (2, 3, 0, 4, 0, [], [1, 2])));

            await CheckCase("spiral_rainbow with turn",
                [new { type = "spiral_rainbow", speed = 2, direction = "none", turn = "clockwise", colours = Array.Empty<string>(), random = false, boost = false, keys = new[] { 1 } }],
                ExpectedSpectrumReport(1, (1, 2, 1, 0, 0, [], [1])));

            await CheckCase("audio_bounce whole keyboard (0x65)",
                [new { type = "audio_bounce", speed = 1, direction = "none", turn = "none", colours = Array.Empty<string>(), random = false, boost = false, keys = Array.Empty<int>() }],
                ExpectedSpectrumReport(1, (10, 1, 0, 0, 0, [], [0x65])));

            await CheckCase("screen with boost (speed 3, 0x65)",
                [new { type = "screen", speed = 0, direction = "none", turn = "none", colours = Array.Empty<string>(), random = false, boost = true, keys = Array.Empty<int>() }],
                ExpectedSpectrumReport(1, (13, 3, 0, 0, 0, [], [0x65])));

            await CheckCase("two effects sharing keys (later takes shared keys)",
                [
                    new { type = "always", speed = 0, direction = "none", turn = "none", colours = new[] { "FF0000" }, random = false, boost = false, keys = new[] { 1, 2, 4 } },
                    new { type = "breathing", speed = 2, direction = "none", turn = "none", colours = new[] { "0000FF" }, random = false, boost = false, keys = new[] { 2, 5 } },
                ],
                ExpectedSpectrumReport(1,
                    (11, 0, 0, 0, 2, [[0xFF, 0x00, 0x00]], [1, 4]),
                    (21, 2, 0, 0, 2, [[0x00, 0x00, 0xFF]], [2, 5])));

            var readBack = await t.Ask("laptop_lights", new { get = "profile", profile = 1 });
            var readEffects = readBack.GetProperty("effects");
            check(readEffects.GetArrayLength() == 2 && readEffects[0].GetProperty("type").GetString() == "always"
                && readEffects[0].GetProperty("keys").GetArrayLength() == 2 && readEffects[1].GetProperty("type").GetString() == "breathing",
                "LN-12 reading back a written profile gives the same compressed effects");
        }

        // One-zone keyboard: key 1, direction left to right (4), hidden types excluded.
        var oneZone = SpectrumFixture(rows: 1, cols: 1, grid: [[1]]);
        oneZone["rows"]["LENOVO_LIGHTING_DATA"] = new JsonArray(new JsonObject { ["Lighting_ID"] = 0, ["Control_Interface"] = 1, ["Lighting_Type"] = 8 }); // (8 >> 1) & 7 == 4
        using var z = new LaptopTrial(root, exe, "spectrum-onezone", oneZone);
        var zMap = await z.Ask("laptop_lights", new { get = "map" });
        int zMark = z.Log.Length;
        var zAns = await z.Set(new { keyboard = new { write_profile = new { profile = 1, effects = new object[] { new { type = "always", speed = 0, direction = "none", turn = "none", colours = new[] { "00FF00" }, random = false, boost = false, keys = new[] { 99 } } }, revision = (string)null } } });
        string zSent = z.Log[zMark..].LastOrDefault(l => l.StartsWith("hid 07CB", StringComparison.Ordinal));
        check(zMap.GetProperty("layout").GetString() == "zone1" && zMap.GetProperty("types").GetArrayLength() == 6
            && zAns.Outcome == "applied" && zSent == ExpectedSpectrumReport(1, (11, 0, 0, 4, 2, [[0x00, 0xFF, 0x00]], [1])),
            "LN-12 one-zone keyboard uses layout zone1, hides unsupported types, encodes key 1 and direction left-to-right");
    }

    static async Task VerifySpectrumGuards(string root, string exe, Action<bool, string> check)
    {
        var state = SpectrumFixture();
        using var t = new LaptopTrial(root, exe, "spectrum-guards", state);

        // Stale revision.
        int mark = t.Log.Length;
        var stale = await t.Set(new { keyboard = new { write_profile = new { profile = 1, effects = Array.Empty<object>(), revision = "00000000" } } });
        check(stale.Outcome == "refused" && t.Log.Length == mark, "LN-12 write_profile with a stale revision is refused and writes nothing");

        // Too large (> 960 bytes).
        var huge = Enumerable.Range(0, 6).Select(i => (object)new { type = "always", speed = 0, direction = "none", turn = "none", colours = new[] { "FFFFFF" }, random = false, boost = false, keys = Enumerable.Range(i * 100 + 1, 100).ToArray() }).ToArray();
        mark = t.Log.Length;
        var over = await t.Set(new { keyboard = new { write_profile = new { profile = 1, effects = huge, revision = (string)null } } });
        check(over.Outcome == "refused" && over.Message.Contains("960") && t.Log.Length == mark, "LN-12 a profile over 960 bytes is refused with the reason and writes nothing");

        // Damaged answer (counts past the buffer end).
        var damaged = new byte[960];
        damaged[0] = 7; damaged[1] = 0xCC; damaged[4] = 2; damaged[5] = 1; damaged[6] = 1;
        damaged[7] = 1; damaged[10] = 11; damaged[21] = 255; damaged[787] = 255; // 255 colours end at 787, and 255 keys after them would end at 1298
        await t.Change(s => s["lights"]["profiles"] = new JsonObject { ["2"] = Convert.ToHexString(damaged) });
        var parsed = await t.Ask("laptop_lights", new { get = "profile", profile = 2 });
        check(parsed.GetProperty("effects").GetArrayLength() == 0, "LN-12 a damaged profile answer with counts past the buffer ends the list safely");

        // refuse_effect.
        await t.Change(s => s["lights"]["refuse_effect"] = 0);
        var refusedEff = await t.Set(new { keyboard = new { write_profile = new { profile = 1, effects = new object[] { new { type = "breathing", speed = 1, direction = "none", turn = "none", colours = new[] { "FF0000" }, random = false, boost = false, keys = new[] { 1 } } }, revision = (string)null } } });
        check(refusedEff.Outcome == "failed" && refusedEff.Message.Contains("The keyboard did not take Breathing"),
            "LN-12 refuse_effect reports failed with the effect name: " + refusedEff.Message);
        await t.Change(s => ((JsonObject)s["lights"]).Remove("refuse_effect"));

        // Vantage running refuses write_profile; Legion Toolkit running allows it.
        await t.Change(s => s["tools"] = new JsonArray("Lenovo Vantage"));
        mark = t.Log.Length;
        var vantage = await t.Set(new { keyboard = new { write_profile = new { profile = 1, effects = Array.Empty<object>(), revision = (string)null } } });
        await t.Change(s => s["tools"] = new JsonArray("Lenovo Legion Toolkit"));
        var toolkit = await t.Set(new { keyboard = new { write_profile = new { profile = 1, effects = Array.Empty<object>(), revision = (string)null } } });
        check(vantage.Outcome == "refused" && t.Log.Length == mark + 1 && toolkit.Outcome == "applied",
            "LN-12 write_profile is refused while Vantage runs and allowed while Lenovo Legion Toolkit runs");
    }

    static async Task VerifySpectrumScreen(string root, string exe, Action<bool, string> check)
    {
        var state = SpectrumFixture(rows: 1, cols: 2, grid: [[10, 20]], extra: [30]);
        using var t = new LaptopTrial(root, exe, "spectrum-screen", state);

        // Write screen effect to active profile (profile 2).
        await t.Set(new { keyboard = new { write_profile = new { profile = 2, effects = new object[] { new { type = "screen", speed = 0, direction = "none", turn = "none", colours = Array.Empty<string>(), random = false, boost = false, keys = Array.Empty<int>() } }, revision = (string)null } } });

        // Ask what is wanted.
        bool wanted = await UntilTrue(async () =>
        {
            var r = await t.Ask("lights_screen");
            return r.TryGetProperty("wanted", out var w) && w.ValueKind == JsonValueKind.Object && w.GetProperty("columns").GetInt32() == 2 && w.GetProperty("rows").GetInt32() == 1;
        }, 5000);
        check(wanted, "LN-14 lights_screen reports wanted grid size when the active profile has Screen colours");
        bool plain = (await t.Ask("lights_screen")).GetProperty("wanted").GetProperty("boost").ValueKind == JsonValueKind.False;
        await t.Set(new { keyboard = new { write_profile = new { profile = 2, effects = new object[] { new { type = "screen", speed = 0, direction = "none", turn = "none", colours = Array.Empty<string>(), random = false, boost = true, keys = Array.Empty<int>() } }, revision = (string)null } } });
        bool boosted = await UntilTrue(async () => (await t.Ask("lights_screen")).GetProperty("wanted") is { ValueKind: JsonValueKind.Object } w && w.GetProperty("boost").ValueKind == JsonValueKind.True, 5000);
        check(plain && boosted, "LN-14 the helper is told whether the effect wants stronger colours");

        // Send two frames: D0 start once, A1 with key 10=(200,100,50), key 20=(100,200,150), extra 30=avg(150,150,100).
        int mark = t.Log.Length;
        byte[] frame = [200, 100, 50, 100, 200, 150];
        await t.Ask("lights_screen", new { columns = 2, rows = 1, colours = Convert.ToBase64String(frame) });
        await t.Ask("lights_screen", new { columns = 2, rows = 1, colours = Convert.ToBase64String(frame) });
        bool sentBitmap = await UntilTrue(() => Task.FromResult(t.Log[mark..].Any(l => l.StartsWith("hid 07A1", StringComparison.Ordinal))), 4000);
        int starts = t.Log[mark..].Count(l => l == "hid 07D0C0030102");
        string bitmap = t.Log[mark..].FirstOrDefault(l => l.StartsWith("hid 07A1", StringComparison.Ordinal));
        // Expected A1: 07 A1 C0 03 | 0A 00 C8 64 32 | 14 00 64 C8 96 | 1E 00 96 96 64
        string expectedA1 = "hid 07A1C0030A00C86432140064C8961E00969664";
        check(sentBitmap && starts == 1 && bitmap == expectedA1,
            $"LN-14 screen frames send D0 start once and A1 with key colours and RGB average on extra lights: starts={starts} {bitmap}");

        // AMB-22: while the light engine drives the keyboard, the service lets go of it at once and asks for no colours.
        bool held = (await t.Ask("lights_screen")).GetProperty("keyboard_held").GetBoolean();
        int letMark = t.Log.Length;
        var left = await t.Ask("lights_screen", new { keyboard = false });
        bool letGo = await UntilTrue(() => Task.FromResult(t.Log[letMark..].Contains("hid 07D0C0030202")), 1500);
        bool told = await UntilTrue(async () => !(await t.Ask("lights_screen", new { keyboard = false })).GetProperty("keyboard_held").GetBoolean(), 1500);
        check(held && told, "AMB-22 the service says that it holds the keyboard while it shows the screen, and that it does not once it has let go");
        await t.Ask("lights_screen", new { keyboard = false, columns = 2, rows = 1, colours = Convert.ToBase64String(frame) });
        await Task.Delay(300);
        bool quiet = !t.Log[letMark..].Any(l => l.StartsWith("hid 07A1", StringComparison.Ordinal));
        bool asksAgain = (await t.Ask("lights_screen")).GetProperty("wanted").ValueKind == JsonValueKind.Object;
        check(left.GetProperty("wanted").ValueKind == JsonValueKind.Null && letGo && quiet && asksAgain, "AMB-22 the keyboard is left to the light engine while it drives it, and shows the screen again afterwards");
        await t.Ask("lights_screen", new { columns = 2, rows = 1, colours = Convert.ToBase64String(frame) });
        await UntilTrue(() => Task.FromResult(t.Log[letMark..].Any(l => l.StartsWith("hid 07A1", StringComparison.Ordinal))), 4000);

        // Silence for 2 seconds sends D0 stop.
        int stopMark = t.Log.Length;
        bool stoppedOnSilence = await UntilTrue(() => Task.FromResult(t.Log[stopMark..].Contains("hid 07D0C0030202")), 5000);
        check(stoppedOnSilence, "LN-14 2 seconds of silence sends D0 stop");

        // Send another frame, then change profile -> D0 stop.
        await t.Ask("lights_screen", new { columns = 2, rows = 1, colours = Convert.ToBase64String(frame) });
        await UntilTrue(() => Task.FromResult(t.Log[stopMark..].Any(l => l == "hid 07D0C0030102")), 4000);
        int profMark = t.Log.Length;
        await t.Set(new { keyboard = new { profile = 3 } });
        check(t.Log[profMark..].Any(l => l.StartsWith("hid 07D0C00302", StringComparison.Ordinal)),
            "LN-14 changing the active profile sends D0 stop");
    }

    static async Task VerifyZonePresets(string root, string exe, Action<bool, string> check)
    {
        var zones = LaptopFixture();
        zones["lights"] = new JsonObject { ["length"] = 33 };

        // Old laptop.json migration: Zones moved to preset 1, active 1, presets 2..4 defaults.
        using (var t = new LaptopTrial(root, exe, "zones-migrate", zones, data =>
            File.WriteAllText(Path.Combine(data, "laptop.json"), "{\"zones\":{\"effect\":\"breathing\",\"speed\":3,\"brightness\":2,\"colours\":[\"112233\",\"445566\",\"778899\",\"AABBCC\"]}}")))
        {
            var raw = await t.Ask("laptop_status", new { fresh = true });
            var kb = raw.GetProperty("keyboard");
            bool migrated = kb.GetProperty("active").GetInt32() == 1
                && kb.GetProperty("presets").GetArrayLength() == 4
                && kb.GetProperty("presets")[0].GetProperty("effect").GetString() == "breathing"
                && kb.GetProperty("presets")[1].GetProperty("colours")[0].GetString() == "FF0000";
            check(migrated, "LN-15 old laptop.json moves Zones to preset 1 (active 1) and fills presets 2..4 with toolkit defaults");

            // next cycles: 1 -> 2 -> 3 -> 4 -> 0 -> 1.
            var seq = new List<int>();
            for (int i = 0; i < 5; i++)
            {
                var r = await t.Ask("laptop_set", new { keyboard = new { next = true } });
                seq.Add(r.GetProperty("status").GetProperty("keyboard").GetProperty("active").GetInt32());
            }
            check(seq.SequenceEqual([2, 3, 4, 0, 1]), "LN-15 next cycles through presets 1..4 and off: " + string.Join(",", seq));

            // on:true switches last used preset back on when off, and changes nothing when active.
            await t.Ask("laptop_set", new { keyboard = new { preset = 3 } });
            await t.Ask("laptop_set", new { keyboard = new { preset = 0 } });
            var onFromOff = await t.Ask("laptop_set", new { keyboard = new { on = true } });
            int markOn = t.Log.Length;
            var onWhenActive = await t.Ask("laptop_set", new { keyboard = new { on = true } });
            check(onFromOff.GetProperty("status").GetProperty("keyboard").GetProperty("active").GetInt32() == 3
                && onWhenActive.GetProperty("status").GetProperty("keyboard").GetProperty("active").GetInt32() == 3
                && t.Log.Length == markOn,
                "LN-15 keyboard on:true restores the last used preset when off and writes nothing when already active");
            await t.Ask("laptop_set", new { keyboard = new { preset = 1 } });

            // same_colour copies zone 1 to all four.
            var same = await t.Ask("laptop_set", new { keyboard = new { same_colour = true } });
            var c = same.GetProperty("status").GetProperty("keyboard").GetProperty("zones").GetProperty("colours");
            check(Enumerable.Range(0, 4).All(i => c[i].GetString() == "112233"), "LN-15 same_colour copies the first zone colour to all four");

            // import toolkit rgb_keyboard.json (both names and numbers).
            string toolkitJson = "{\"State\":{\"SelectedPreset\":1,\"Presets\":{\"One\":{\"Effect\":\"WaveLTR\",\"Speed\":\"Fast\",\"Brightness\":\"High\",\"Zone1\":{\"R\":1,\"G\":2,\"B\":3}},\"Two\":{\"Effect\":1,\"Speed\":3,\"Brightness\":0,\"Zone1\":{\"R\":10,\"G\":20,\"B\":30},\"Zone2\":{\"R\":40,\"G\":50,\"B\":60},\"Zone3\":{\"R\":70,\"G\":80,\"B\":90},\"Zone4\":{\"R\":100,\"G\":110,\"B\":120}}}}}";
            var imp = await t.Ask("laptop_set", new { keyboard = new { import = toolkitJson } });
            var ikb = imp.GetProperty("status").GetProperty("keyboard");
            check(ikb.GetProperty("active").GetInt32() == 2
                && ikb.GetProperty("presets")[0].GetProperty("effect").GetString() == "wave_right"
                && ikb.GetProperty("presets")[1].GetProperty("effect").GetString() == "breathing"
                && ikb.GetProperty("presets")[1].GetProperty("colours")[0].GetString() == "0A141E",
                "LN-15 import reads toolkit rgb_keyboard.json with enum names and numbers");
        }

        // Service restart sends the active preset again.
        string savedConfig = File.ReadAllText(Path.Combine(root, "laptop-zones-migrate", "data", "laptop.json"));
        using var restarted = new LaptopTrial(root, exe, "zones-restart", zones, data => File.WriteAllText(Path.Combine(data, "laptop.json"), savedConfig));
        bool resent = await UntilTrue(() => Task.FromResult(restarted.Log.Any(l => l.StartsWith("hid CC160304010A141E", StringComparison.Ordinal))), 5000);
        check(resent, "LN-15 restarting the service sends the active four-zone preset again");
    }
}
#endif
