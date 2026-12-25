#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-12, LN-15 (docs/LENOVO.md): UI checks for the Keyboard lights window, LightMap, LightEffectDialog, LightProfileFile and four-zone presets.
public partial class MainWindow
{
    async Task VerifyKeyboardLightsUiAsync(string root, Action<bool, string> check)
    {
        VerifyKeyboardLayouts(check);
        VerifyLightMapSelection(check);
        VerifyLightProfileFile(check);
        VerifyLightEffectDialog(check);
        await VerifyKeyboardLightsWindowAsync(check);
        await VerifyZonePresetsAsync(root, check);
    }

    static void VerifyKeyboardLayouts(Action<bool, string> check)
    {
        var problems = new List<string>();
        foreach (var (layout, keys) in KeyboardLayouts.AllCombinations)
        {
            var spots = KeyboardLayouts.Build(layout, keys);
            if (spots.Length == 0) { problems.Add($"{layout}/{keys}: empty"); continue; }
            if (spots.Select(s => s.Id).Distinct().Count() != spots.Length)
                problems.Add($"{layout}/{keys}: duplicate codes");
            for (int i = 0; i < spots.Length; i++)
            {
                var a = spots[i];
                for (int j = i + 1; j < spots.Length; j++)
                {
                    var b = spots[j];
                    if (a.X < b.X + b.Width - 0.1 && a.X + a.Width > b.X + 0.1 &&
                        a.Y < b.Y + b.Height - 0.1 && a.Y + a.Height > b.Y + 0.1)
                        problems.Add($"{layout}/{keys}: overlap 0x{a.Id:X4}/0x{b.Id:X4}");
                }
            }
        }
        check(problems.Count == 0, "LN-12 every keyboard layout has unique codes and no overlapping spots: " + string.Join("; ", problems));
    }

    static void VerifyLightMapSelection(Action<bool, string> check)
    {
        var map = new LightMap { Width = 660, Height = 244 };
        map.SetSpots(KeyboardLayouts.Build("keyboard", "ansi"));
        map.Measure(new Size(660, 244));
        map.Arrange(new Rect(0, 0, 660, 244));

        map.ClickAt(new Point(15, 15), false); // Esc (0x01)
        bool clicked = map.Selected.Count == 1 && map.Selected.Contains(0x01);
        map.ClickAt(new Point(48, 15), true); // Ctrl-click F1 (0x02)
        bool ctrlAdded = map.Selected.SetEquals([0x01, 0x02]);
        map.ClickAt(new Point(15, 15), true); // Ctrl-click Esc removes it
        bool ctrlRemoved = map.Selected.SetEquals([0x02]);
        map.DragRect(new Rect(10, 10, 90, 20), false);
        bool dragged = map.Selected.Count >= 3;
        map.HandleKey(Key.A, ModifierKeys.Control);
        bool all = map.Selected.Count == 101;
        map.HandleKey(Key.Escape, ModifierKeys.None);
        bool none = map.Selected.Count == 0;
        map.HandleKey(Key.Right, ModifierKeys.None);
        map.HandleKey(Key.Space, ModifierKeys.None);
        bool keySel = map.Selected.Count == 1;
        check(clicked && ctrlAdded && ctrlRemoved && dragged && all && none && keySel,
            $"LN-12 LightMap supports click, Ctrl-click, drag rectangle and keyboard selection: {clicked}/{ctrlAdded}/{ctrlRemoved}/{dragged}/{all}/{none}/{keySel}");
    }

    static void VerifyLightProfileFile(Action<bool, string> check)
    {
        const string toolkitJson = """
            [
              {
                "Type": "ColorWave",
                "Speed": "Speed2",
                "Direction": "LeftToRight",
                "ClockwiseDirection": "None",
                "Colors": [
                  {
                    "R": 255,
                    "G": 0,
                    "B": 128
                  }
                ],
                "Keys": [
                  1,
                  2,
                  3
                ],
                "UseVantageColorBoost": false,
                "ColorMode": "ColorList"
              }
            ]
            """;
        var (effects, err) = LightProfileFile.Parse(toolkitJson);
        string written = effects != null ? LightProfileFile.Format(effects) : "";
        string normIn = JsonSerializer.Serialize(JsonDocument.Parse(toolkitJson).RootElement); // without the layout's spaces
        string normOut = string.IsNullOrEmpty(written) ? "" : JsonSerializer.Serialize(JsonDocument.Parse(written).RootElement);
        var (_, bigErr) = LightProfileFile.Parse(new string(' ', LightProfileFile.MaxBytes + 10));
        check(err == null && effects is { Length: 1 } && normIn == normOut && bigErr != null,
            $"LN-12 LightProfileFile round-trips toolkit JSON and refuses files over 1 MB: err={err}, same={normIn == normOut}");
    }

    void VerifyLightEffectDialog(Action<bool, string> check)
    {
        var dlg = new LightEffectDialog(null, "Add effect", KeyboardLightsClient.AllKinds, null);
        dlg.SelectTypeForVerification("always");
        var always = dlg.VisibleForVerification;
        dlg.SelectTypeForVerification("rainbow_wave");
        var wave = dlg.VisibleForVerification;
        dlg.SelectTypeForVerification("screen");
        var screen = dlg.VisibleForVerification;
        check(always is { Speed: false, Direction: false, Colours: true, Random: true, Boost: false }
              && wave is { Speed: true, Direction: true, Colours: false, Random: false, Boost: false }
              && screen is { Speed: false, Direction: false, Colours: false, Random: false, Boost: true },
            $"LN-12 LightEffectDialog shows only the controls each effect type has: always={always}, wave={wave}, screen={screen}");
        RenderThemeCaptures((FrameworkElement)dlg.Content, 380, 320, "lights-dialog");
        string[] eight = ["FF0000", "FF8000", "FFE000", "00C000", "00C0C0", "0060FF", "8000FF", "FFFFFF"];
        var full = new LightEffectDialog(null, "Edit effect", KeyboardLightsClient.AllKinds, new("colour_wave", 2, "right", eight, false, false));
        RenderThemeCaptures((FrameworkElement)full.Content, 380, 320, "lights-dialog-colours");

        // AMB-28: a light's own effects come with a brightness of their own scale and up to two colours.
        var kinds = Ambient.AmbientEffects.Parse(System.Text.Json.Nodes.JsonNode.Parse("""
            {"online":true,"busy":false,"chosen":{"id":"slow_wave","speed":3,"brightness":2,"direction":"out","colours":["FF0000","00FF00"]},"effects":[
              {"id":"stored","name":"As stored in the light","speed":false,"brightness":0,"colours":0,"random":false,"directions":[]},
              {"id":"slow_wave","name":"Slow wave","speed":true,"brightness":3,"colours":2,"random":true,"directions":["left","out"]}]}
            """));
        var own = new LightEffectDialog(null, "Effect", kinds.Kinds, Ambient.AmbientEffects.Choice(kinds.Chosen));
        var chosen = own.ResultForVerification();
        bool level = own.LevelForVerification && own.SwatchesForVerification == 2;
        RenderThemeCaptures((FrameworkElement)own.Content, 380, 320, "lights-dialog-own");
        own.SelectTypeForVerification("stored");
        check(level && chosen is { Type: "slow_wave", Speed: 3, Direction: "out", Brightness: 2, Random: false } && chosen.Colours.SequenceEqual(["FF0000", "00FF00"]) && !own.LevelForVerification && own.ResultForVerification() is { Type: "stored", Brightness: 0, Colours.Length: 0 }
              && Ambient.AmbientEffects.Write(chosen).ToJsonString() == kinds.Chosen.ToJsonString(),
            "AMB-28 the effect dialog has a brightness and two colours where the light has them, and gives back what it was opened with: " + chosen);
    }

    async Task VerifyKeyboardLightsWindowAsync(Action<bool, string> check)
    {
        var sentWrites = new List<(string Revision, int Count, string FirstType)>();
        int statePolls = 0, profileReads = 0;
        bool refuseNext = false;
        string currentRev = "rev-1";
        var stored = new List<KeyboardLightEffect> { new("always", 0, "none", "none", ["FF0000"], false, false, [1, 2]) };

        var prev = KeyboardLightsClient.RequestForVerification;
        KeyboardLightsClient.RequestForVerification = (op, fields, _) =>
        {
            var json = JsonSerializer.SerializeToElement(fields ?? new { });
            if (op == "laptop_lights")
            {
                string get = json.GetProperty("get").GetString();
                if (get == "map")
                    return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true, layout = "full", keys = "ansi", grid = Array.Empty<int[]>(), extra = Array.Empty<int>(), types = KeyboardLightsClient.AllKinds.Select(k => k.Id).ToArray() }));
                if (get == "profile")
                {
                    profileReads++;
                    return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new
                    {
                        ok = true, profile = 1, revision = currentRev,
                        effects = stored.Select(e => new { type = e.Type, speed = e.Speed, direction = e.Direction, turn = e.Turn, colours = e.Colours, random = e.Random, boost = e.Boost, keys = e.Keys }).ToArray(),
                    }));
                }
                if (get == "state")
                {
                    statePolls++;
                    return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true, colours = new[] { new[] { 1, 0xFF0000 }, new[] { 2, 0x00FF00 } } }));
                }
            }
            if (op == "laptop_set" && json.TryGetProperty("keyboard", out var kb) && kb.TryGetProperty("write_profile", out var wp))
            {
                string rev = wp.TryGetProperty("revision", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString() : null;
                var effs = wp.GetProperty("effects").EnumerateArray().ToArray();
                sentWrites.Add((rev, effs.Length, effs.Length > 0 ? effs[0].GetProperty("type").GetString() : ""));
                if (refuseNext)
                {
                    refuseNext = false;
                    return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true, outcome = "refused", message = "Profile changed on the keyboard." }));
                }
                stored = effs.Select(e => new KeyboardLightEffect(
                    e.GetProperty("type").GetString(), e.GetProperty("speed").GetInt32(), e.GetProperty("direction").GetString(), e.GetProperty("turn").GetString(),
                    e.GetProperty("colours").EnumerateArray().Select(c => c.GetString()).ToArray(), e.GetProperty("random").GetBoolean(), e.GetProperty("boost").GetBoolean(),
                    e.GetProperty("keys").EnumerateArray().Select(k => k.GetInt32()).ToArray())).ToList();
                currentRev = "rev-" + (sentWrites.Count + 1);
                return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true, outcome = "applied", message = "Applied" }));
            }
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true, outcome = "applied" }));
        };

        try
        {
            var win = new KeyboardLightsWindow(null, 1, 5);
            await win.LoadInitialAsync();
            await win.PollStateAsync(); // hidden: must not poll
            bool noPollHidden = statePolls == 0;

            win.PickEffectForVerification = (_, _, _) => new LightEffectChoice("rainbow_wave", 2, "right", [], false, false);
            await win.AddEffectAsync();
            win.PickEffectForVerification = (_, _, _) => new LightEffectChoice("always", 0, null, ["00FF00"], false, false);
            await win.EditEffectAsync(0);
            await win.MoveEffectAsync(1, -1);
            await win.DeleteEffectAsync(1);

            int readsBeforeRefuse = profileReads;
            refuseNext = true;
            await win.DeleteEffectAsync(0);
            bool refusedReloaded = profileReads > readsBeforeRefuse && win.ResultForVerification.Contains("Profile changed");

            check(noPollHidden && sentWrites.Count == 5 && sentWrites[0] == ("rev-1", 2, "always") && sentWrites[2].FirstType == "rainbow_wave" && refusedReloaded,
                $"LN-12 KeyboardLightsWindow sends add/edit/order/delete with revision, reloads on refusal, and does not poll while hidden: hidden={noPollHidden}, writes={sentWrites.Count}, refused={refusedReloaded}");

            // The keyboard's own key switches the profile while a dialog or question is open.
            int writes = sentWrites.Count, resets = 0;
            win.PickEffectForVerification = (_, _, _) => { win.LoadProfileAsync(2).GetAwaiter().GetResult(); return new LightEffectChoice("always", 0, null, ["0000FF"], false, false); };
            await win.LoadProfileAsync(1); await win.AddEffectAsync();
            bool addStopped = win.ResultForVerification.Contains("changed meanwhile");
            await win.LoadProfileAsync(1); await win.EditEffectAsync(0);
            bool editStopped = win.ResultForVerification.Contains("changed meanwhile");
            var answer = KeyboardLightsClient.RequestForVerification;
            KeyboardLightsClient.RequestForVerification = (op, fields, cancel) => { if (JsonSerializer.Serialize(fields).Contains("reset_profile")) resets++; return answer(op, fields, cancel); };
            win.ChooseForVerification = (_, _) => { win.LoadProfileAsync(2).GetAwaiter().GetResult(); return 0; };
            await win.LoadProfileAsync(1); await win.ResetProfileAsync();
            KeyboardLightsClient.RequestForVerification = answer;
            check(addStopped && editStopped && sentWrites.Count == writes && resets == 0,
                $"LN-12 an edit or reset started on one profile is not written into another that the keyboard's key switched to meanwhile: add={addStopped}, edit={editStopped}, writes={sentWrites.Count - writes}, resets={resets}");
            await win.LoadProfileAsync(1);

            stored.Add(new("breathing", 2, "none", "none", ["FF0000", "00FF00"], false, false, [20, 21, 22]));
            await win.LoadProfileAsync(1);
            var keyboard = KeyboardLayouts.Build("full", "ansi");
            win.MapForVerification.SetColours(keyboard.Select((s, i) => (s.Id, i)).Where(k => k.i % 7 != 0).ToDictionary(k => k.Id, k => Color.FromRgb((byte)(k.i * 2), (byte)(255 - k.i * 2), (byte)(k.i % 3 * 110))));
            win.MapForVerification.Select(keyboard.Skip(40).Take(12).Select(s => s.Id));
            RenderThemeCaptures((FrameworkElement)win.Content, 760, 680, "lights-window");
        }
        finally
        {
            KeyboardLightsClient.RequestForVerification = prev;
        }
    }

    async Task VerifyZonePresetsAsync(string root, Action<bool, string> check)
    {
        var sent = new List<string>();
        var presets = Enumerable.Range(0, 4).Select(_ => LaptopZonesInfo.Default).ToArray();
        var kb = new LaptopKeyboardInfo("zones", 0, 0, null, 0, 0, LaptopZonesInfo.Default, Active: 1, Presets: presets);
        var info = new LaptopInfo(true, ["quiet", "balance"], "balance", "adapter", [], [], [], [], null, [1, 1, 1, 1, 1, 1, 1, 1, 3, 5], false, false, kb, false,
            new(false, false, false, "none", "none", false, [], null, []), null, [], null, []);

        var controller = new QuickControlsController
        {
            CoolerStatusAsync = _ => Task.FromResult<CoolerInfo>(null),
            ProtectStatusAsync = _ => Task.FromResult<bool?>(null),
            ControlDHasTokenProvider = () => false,
            LaptopStatusAsync = _ => Task.FromResult(info),
            LaptopSetAsync = (f, _) => { sent.Add(JsonSerializer.Serialize(f)); return Task.FromResult(new LaptopAnswer("applied", null, info)); },
            LaptopPresetAsync = (_, _) => Task.FromResult(new LaptopAnswer("applied", null, info)),
        };
        var snap = await controller.RefreshAsync(null, CancellationToken.None);
        var tile = controller.BuildTiles(snap, new QuickControlsLayout([], [], false, null), false).First(t => t.Id == "laptop.keyboard");
        await tile.ToggleAsync(CancellationToken.None);
        await tile.Choices.First(c => c.Id == "z2").ApplyAsync(CancellationToken.None);
        check(tile.Choices.Length == 5 && sent.SequenceEqual(["{\"keyboard\":{\"next\":true}}", "{\"keyboard\":{\"preset\":2}}"]),
            "LN-15 Quick controls four-zone tile lists Off and 4 presets, click sends next:true: " + string.Join(" ", sent));

        var view = new LaptopView();
        string rgbFile = Path.Combine(root, "rgb_keyboard.json");
        File.WriteAllText(rgbFile, "{}");
        var prevRgb = LaptopClient.ToolkitRgbKeyboardForVerification;
        LaptopClient.ToolkitRgbKeyboardForVerification = rgbFile;
        try
        {
            view.Show(info);
            bool importShown = view.ControlForVerification("zone_import").Visibility == Visibility.Visible;
            bool detailsShown = view.ControlForVerification("zone_effect").IsVisible || view.ControlForVerification("zone_effect").Visibility == Visibility.Visible;
            view.Show(info with { Keyboard = kb with { Active = 0, Zones = null } });
            bool offHides = ((FrameworkElement)view.ControlForVerification("zone_effect").Parent).Visibility == Visibility.Visible && ((FrameworkElement)((FrameworkElement)view.ControlForVerification("zone_effect").Parent).Parent).Visibility == Visibility.Collapsed;
            check(importShown && detailsShown && offHides, $"LN-15 four-zone page shows presets and import, and hides details when Off: import={importShown}, details={detailsShown}, offHides={offHides}");
            view.Show(info);
            RenderThemeCaptures(view, 460, 520, "lights-zones");
        }
        finally
        {
            LaptopClient.ToolkitRgbKeyboardForVerification = prevRgb;
        }
    }

    internal void RenderThemeCaptures(FrameworkElement element, int width, int height, string name)
    {
        var (native, mode) = (Settings.NativeTheme, Settings.NativeMode);
        try
        {
            foreach (string theme in new[] { "dark", "light" })
            {
                Settings.NativeTheme = true; Settings.NativeMode = theme; ApplyAppearance();
                System.Windows.Documents.TextElement.SetForeground(element, (Brush)FindResource("Palette.E8EEF6")); // the window's text colour, which a part on its own does not inherit
                element.InvalidateMeasure();
                element.Measure(new Size(width, height));
                element.Arrange(new Rect(0, 0, width, height));
                element.UpdateLayout();
                LaptopPicture(element, width, height, name + "-" + theme, theme == "dark" ? Color.FromRgb(0x14, 0x17, 0x1E) : Color.FromRgb(0xF3, 0xF5, 0xF8));
            }
        }
        finally { Settings.NativeTheme = native; Settings.NativeMode = mode; ApplyAppearance(); }
    }
}
#endif
