#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-59, AMB-61, AMB-62 (docs/AMBILIGHT-PARITY.md): a light outside the light map with its zones and driver options, the picture alone,
// and the run without anybody, against FakeLightProgram only.
public partial class MainWindow
{
    Task VerifyAmbientOutside(Action<bool, string> check) => WithOldLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        Task Settled() => AmbientSettled(page);
        AmbientDevicesTab.LightCard Card() => tab.CardForVerification("\0native-1");
        await Settled();
        check(tab.OthersForVerification.Children.Count == 1 && AmbientShown(Card().Hardware) && AmbientShown(Card().Effect) && !tab.NoneForVerification,
            "AMB-59 a light outside the light map has a place of its own, with its effects and its hardware");

        // the whole light or one zone; what was refused is asked again with the reason
        List<(string[] Parts, string Said, LightEffectChoice Now)> asked = [];
        tab.PickForVerification = (_, parts, said) =>
        {
            asked.Add(([.. parts.Select(p => p.Name)], said, parts[1].Now));
            return asked.Count == 1 ? (1, new("1", 5, "right", [], false, false)) : asked.Count == 2 ? (1, new("1", 4, "right", [], false, false)) : null;
        };
        fake.Take(); fake.Refuse = "native write failed";
        AmbientClick(Card().Effect); await Settled();
        var sent = fake.Take().Select(r => JsonNode.Parse(r)).ToArray();
        check(asked.Count == 2 && asked[0].Parts.SequenceEqual(["The whole light", "Strip", "Panel"]) && asked[0].Said == null && asked[1].Said is { Length: > 0 } && asked[1].Now is { Type: "1", Speed: 5 } && sent.Length >= 1 && sent[^1].At("mode").Whole("zone", -1) == 1 && sent[^1].At("mode").Whole("speed", 0) == 4,
            $"AMB-62 a zone is chosen like the whole light, and a refused choice stays to be tried again: {asked.Count}, {asked.LastOrDefault().Said}, {string.Join(" ", sent.Select(s => s.ToJsonString()))}");
        tab.PickForVerification = null;

        await AmbientLightWindow(page, Card().Hardware, w => VerifyAmbientDriver(w, page, fake, check));

        fake.Change(s =>
        {
            foreach (string name in new[] { "layout", "default_layout", "online" }) s[name] = new JsonArray();
            s["intensity"]["devices"] = new JsonArray();
            fake.Hardware["devices"] = new JsonArray();
        });
        await Settled(); await tab.LookForVerification(); await Settled();
        check(tab.NoneForVerification && tab.OthersForVerification.Children.Count == 0, "AMB-44 no lights at all is said");
    });

    async Task VerifyAmbientDriver(AmbientLightDialog window, AmbientPage page, FakeLightProgram fake, Action<bool, string> check)
    {
        T Field<T>(string name) where T : FrameworkElement => Below<T>(window.ZonesForVerification).Concat(Below<T>(window.DriverForVerification)).FirstOrDefault(f => AutomationProperties.GetName(f) == name);
        static IEnumerable<T> Below<T>(DependencyObject of) where T : DependencyObject
            => LogicalTreeHelper.GetChildren(of).OfType<DependencyObject>().SelectMany(c => (c is T one ? new[] { one } : []).Concat(Below<T>(c)));
        async Task Press(string name) { AmbientClick(Field<Button>(name)); await AmbientUntil(() => !window.BusyForVerification); }
        window.SelectTab(AmbientLightDialog.ZonesTab);
        RenderThemeCaptures((FrameworkElement)window.Content, 500, 480, "ambient-light-zones");
        window.SelectTab(AmbientLightDialog.DriverTab);
        RenderThemeCaptures((FrameworkElement)window.Content, 500, 620, "ambient-light-driver");
        check(Below<TextBox>(window.ZonesForVerification).Count() == 1 && Below<TextBlock>(window.ZonesForVerification).Any(t => t.Text == "Panel") && Below<ComboBox>(window.DriverForVerification).Count() == 1,
            "AMB-59 Zones has the zones and their sizes, and Driver the options");
        check(Field<TextBox>("Strip: number of LEDs") is { Text: "3" } && Field<ComboBox>("Order of the colours") is { SelectedIndex: 0 } && Field<CheckBox>("loud") is { IsChecked: true } && Field<TextBox>("Tries") is { Text: "3" }
            && Field<PasswordBox>("access_token") is { Password: "beef" } && Field<TextBlock>("places") != null && Field<TextBox>("Port") is { Text: "80" }, "AMB-59 the window has a control for every option of the driver, and a secret is not shown");
        fake.Take();
        Field<TextBox>("Strip: number of LEDs").Text = "121"; await Press("Strip: set the number of LEDs");
        string wide = window.SaidForVerification;
        Field<TextBox>("Tries").Text = "many"; await Press("Driver: apply");
        string many = window.SaidForVerification;
        Field<TextBox>("Tries").Text = "10"; await Press("Driver: apply");
        check(wide == "Strip takes 0 to 120 LEDs." && many == "Tries: \u201Cmany\u201D is not a number." && window.SaidForVerification?.StartsWith("Tries: from 1 to 9", StringComparison.Ordinal) == true && Field<TextBox>("Tries").Text == "10" && fake.Take().Length == 0,
            $"AMB-59 what does not fit is said, stays to be corrected and is not sent: {wide} {many} {window.SaidForVerification}");
        Field<TextBox>("Tries").Text = "5"; Field<ComboBox>("Order of the colours").SelectedIndex = 1; Field<TextBox>("Port").Text = "8080"; Field<PasswordBox>("access_token").Password = "cafe";
        await Press("Driver: apply");
        var given = fake.Take() is [var only] ? JsonNode.Parse(only) : null;
        check(window.SaidForVerification == null && given.Text("action") == "configuration" && given.At("configuration").Text("order") == "GRB" && given.At("configuration").Whole("tries", 0) == 5 && given.At("configuration").At("net").Whole("port", 0) == 8080 && given.At("configuration").Text("access_token") == "cafe",
            "AMB-59 the options are sent together");
        Field<TextBox>("Strip: number of LEDs").Text = "60"; await Press("Strip: set the number of LEDs");
        bool sized = fake.Take() is [var size] && size.Contains("\"count\":60") && Field<TextBox>("Strip: number of LEDs").Text == "60";
        await Press("Driver: apply");
        check(sized && window.SaidForVerification == null && fake.Take().Length == 1, "AMB-59 after another size the light is read again, so the next change is meant for it");

        // AMB-62: somebody else changes the options while the window is open
        JsonNode Light() => ((JsonArray)fake.Hardware["devices"])[3];
        JsonNode Strip() => ((JsonArray)Light()["zones"])[1];
        fake.Change(_ => (Strip()["schema"], Strip()["configuration"]) = (JsonNode.Parse("""{"type":"object","properties":{"fade":{"title":"Fade","type":"integer"},"depth":{"title":"Depth","type":"integer"}}}"""), JsonNode.Parse("""{"fade":1,"depth":2}""")));
        await Press("Driver: apply"); // reads it again
        JsonNode Sent() => fake.Take() is [.., var last] ? JsonNode.Parse(last).At("configuration") : null;
        Field<ComboBox>("Order of the colours").SelectedIndex = 0;
        fake.Change(_ => Light()["configuration"]["gain"] = 1.1);
        fake.Take(); await Press("Driver: apply");
        var both = Sent();
        Field<TextBox>("Fade").Text = "5";
        fake.Change(_ => Strip()["configuration"]["depth"] = 9);
        await Press("Strip: apply");
        var part = Sent();
        check(window.SaidForVerification == null && both.Text("order") == "RGB" && both.Number("gain") == 1.1 && Field<TextBox>("gain") is { Text: var gain } && gain == 1.1.ToString() && part.Whole("fade", 0) == 5 && part.Whole("depth", 0) == 9 && Strip()["configuration"].Whole("fade", 0) == 5,
            $"AMB-62 only what was changed in the window is set, for a light and a zone: {both?.ToJsonString()} {part?.ToJsonString()}");
        Field<TextBox>("Tries").Text = "7";
        fake.Change(_ => { Light()["configuration"]["tries"] = 2; Light()["configuration"]["loud"] = false; });
        await Press("Driver: apply");
        string clash = window.SaidForVerification;
        bool held = fake.Take().Length == 0 && Field<TextBox>("Tries").Text == "7";
        await Press("Driver: apply");
        var again = Sent();
        check(held && clash?.StartsWith("Tries was changed meanwhile") == true && window.SaidForVerification == null && again.Whole("tries", 0) == 7 && !again.Yes("loud", true), $"AMB-62 the same option changed elsewhere is said and stays to be tried again: {clash} {again?.ToJsonString()}");

        // several at once, in two sections: each is said before it is set, and what waits in the other section stays
        Field<TextBox>("Tries").Text = "4"; Field<TextBox>("Port").Text = "81"; Field<TextBox>("Fade").Text = "8";
        fake.Change(_ => { Light()["configuration"]["tries"] = 6; Light()["configuration"]["net"]["port"] = 99; Strip()["configuration"]["fade"] = 3; });
        await Press("Driver: apply"); string two = window.SaidForVerification;
        await Press("Strip: apply"); string own = window.SaidForVerification;
        bool none = fake.Take().Length == 0;
        await Press("Driver: apply"); var driver = Sent();
        bool waits = Field<TextBox>("Fade").Text == "8" && Field<TextBox>("Tries").Text == "4";
        await Press("Strip: apply"); var strip = Sent();
        check(two?.StartsWith("Tries, Port were changed meanwhile") == true && own?.StartsWith("Fade was changed meanwhile") == true && none && waits && driver.Whole("tries", 0) == 4 && driver.At("net").Whole("port", 0) == 81 && strip.Whole("fade", 0) == 8 && window.SaidForVerification == null,
            $"AMB-62 a conflict that was said lets no other one through, and what waits elsewhere in the window stays: {two} / {own} / {none} {waits} {driver?.ToJsonString()} {strip?.ToJsonString()}");

        // as the program refuses it: not offered while the lights are off, and what was typed stays
        Field<TextBox>("Tries").Text = "8";
        fake.Change(s => s["screen"]["lighting_disabled"] = true); await page.RefreshAsync();
        bool locked = !Field<TextBox>("Tries").IsEnabled && !Field<TextBox>("Strip: number of LEDs").IsEnabled && Below<TextBlock>(window.DriverForVerification).Concat(Below<TextBlock>(window.ZonesForVerification)).Count(t => AmbientShown(t) && t.Text.StartsWith("Not while the lights are off", StringComparison.Ordinal)) == 2;
        fake.Take(); await Press("Driver: apply"); await Press("Strip: set the number of LEDs");
        bool quiet = fake.Take().Length == 0 && window.SaidForVerification?.StartsWith("Not while the lights are off", StringComparison.Ordinal) == true;
        fake.Change(s => s["screen"]["lighting_disabled"] = false); await page.RefreshAsync();
        check(locked && quiet && Field<TextBox>("Tries") is { IsEnabled: true, Text: "8" }, $"AMB-59 sizes and options cannot be set while the program refuses it, and come back as they were: {locked} {quiet}");
    }

    static void VerifyAmbientCanvasMore(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        var map = new AmbientMap();
        map.Load(fake.Read(s => s));
        var canvas = new AmbientMapCanvas(map);
        canvas.Measure(new(664, 400)); canvas.Arrange(new(0, 0, 664, 400));
        void Draw() { canvas.InvalidateVisual(); canvas.Measure(new(664, 400)); canvas.Arrange(new(0, 0, 664, 400)); canvas.UpdateLayout(); }
        Point At(double x, double y) => new(canvas.Picture.X + x * canvas.Picture.Width, canvas.Picture.Y + y * canvas.Picture.Height);
        map.Pick(0, 1); map.Place(new(0.4, 0.4, 0.6, 0.6));
        Draw();
        int lines = canvas.GridLines;
        canvas.Shown = MapShown.Nothing;
        map.Pick(2);
        var picked = map.Picked.ToHashSet(); var box = map.Box;
        canvas.Press(At(0.5, 0.5), ModifierKeys.None); canvas.MoveTo(At(0.7, 0.7)); canvas.Release();
        check(map.Picked.SetEquals(picked) && Equals(map.Box, box), "AMB-39 with only the picture shown a press chooses and moves nothing");
        check(lines == 0 || lines >= (int)Math.Round(1 / map.Grid) - 1, $"AMB-39 the grid has a line for every step that areas snap to: {lines} at {map.Grid}");
    }

    // ---- the run without anybody

    async Task VerifyAmbientExport(string root, Action<bool, string> check)
    {
        check(AmbientExport.Read(["--lights-export", "a", "--allow-unavailable"], out _) is { Unavailable: true, Exercise: false, State: null } && AmbientExport.Read(["--lights-export"], out string first) == null && first.Contains("needs a folder")
            && AmbientExport.Read(["--exercise-editor"], out string second) == null && second.Contains("missing") && AmbientExport.Read(["--lights-export", "a", "--what"], out string third) == null && third.Contains("--what"), "AMB-61 arguments that make no sense are said");
        using var own = new FakeLightProgram(); own.MakeOwn();
        // left alone: one on the network, that was there when it was let go, and one that is plugged in
        own.Change(s => { (s["layout"][1]["enabled"], s["layout"][3]["enabled"]) = (false, false); s["lights"][1]["online"] = true; });
        using var old = new FakeLightProgram(); old.MakeOld();
        string shots = Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 } kept ? kept : Path.Combine(root, "ambient");
        string Told(FakeLightProgram fake, string name) { string folder = Path.Combine(root, "ambient", "told-" + name); fake.Tell(folder); return folder; }
        var before = own.Read(s => s["layout"]);
        long revision = own.Read(s => s["revision"]).GetValue<long>();
        string ownOut = Path.Combine(shots, "export-own"), oldOut = Path.Combine(shots, "export-old"), empty = Path.Combine(root, "ambient", "told-nobody");
        Directory.CreateDirectory(empty);
        var runs = await Task.WhenAll(
            Exported("--lights-export", ownOut, "--lights-state", Told(own, "own"), "--exercise-editor"), Exported("--lights-export", oldOut, "--lights-state", Told(old, "old"), "--allow-unavailable"),
            Exported("--lights-export", Path.Combine(root, "ambient", "none"), "--lights-state", empty), Exported("--lights-export"));
        check(runs[2].Code == AmbientExport.Missing && runs[3].Code == AmbientExport.Wrong && runs[3].Said.Contains("--lights-state"), $"AMB-61 without a light program and with wrong arguments the run says so and ends: {runs[2]}, {runs[3].Code}");
        check(runs[0].Code == AmbientExport.Done && runs[1].Code == AmbientExport.Done, $"AMB-61 the run without anybody ends well with either program: {runs[0]}; {runs[1]}");
        if (runs[0].Code != AmbientExport.Done || runs[1].Code != AmbientExport.Done) return;

        JsonNode mine = JsonNode.Parse(File.ReadAllText(Path.Combine(ownOut, AmbientPictures.FileName))), theirs = JsonNode.Parse(File.ReadAllText(Path.Combine(oldOut, AmbientPictures.FileName)));
        check(mine.Yes("editor_save_roundtrip") && mine.Yes("multi_selection_save_roundtrip") && JsonNode.DeepEquals(before, own.Read(s => s["layout"])) && own.Read(s => s["revision"]).GetValue<long>() == revision + 4,
            $"AMB-61 the light map was changed twice, read back and is as before: {own.Read(s => s["revision"])} after {revision}");
        string[] opened = [.. own.Requests.Where(r => r.Contains("\"command\":\"hardware\"")).Select(r => JsonNode.Parse(r).Text("device")).Distinct().Order()];
        string[] effects = [.. (mine["hardware_views"] as JsonArray).Where(v => v.Text("part") == "Effect").Select(v => v.Text("device"))], shown = [.. (mine["hardware_views"] as JsonArray).Where(v => v.Text("part") == "Device").Select(v => v.Text("device"))];
        check(opened.SequenceEqual(["l1", "l3"]) && effects.SequenceEqual(["l1", "l3"]) && shown.Length == 5, $"AMB-61 the run opens no light: only those that follow the screen are asked for their effects: {string.Join(", ", opened)}; {string.Join(", ", effects)}; {string.Join(", ", shown)}");
        // what a light can show is looked at for its dialog's picture
        string[] beside = [.. old.Requests.Concat(own.Requests.Where(r => !r.Contains("\"command\":\"save\""))).Where(r => !System.Text.RegularExpressions.Regex.IsMatch(r, "^{\"command\":\"hardware\"(,\"device\":\"[^\"]+\")?}$"))];
        check(beside.Length == 0, "AMB-61 nothing else was asked of the programs: " + string.Join(" ", beside.Take(5)));
        foreach (var (name, told) in new[] { ("own", mine), ("old", theirs) })
        {
            string[] files = [.. Paths(told)];
            string[] views = [.. (told["views"] as JsonArray).Select(v => v.Text("page")).Distinct()], states = [.. (told["states"] as JsonArray).Select(v => v.Text("state"))];
            check(files.Length > 40 && files.All(f => new FileInfo(f) is { Exists: true, Length: > 200 }) && new[] { "lights", "map", "day", "devices", "settings", "quick" }.All(views.Contains) && new[] { "offline", "empty", "unavailable", "all-devices" }.All(states.Contains) && told["screen_cycle_views"].AsArray().Count == 5
                && told["tray"].AsArray().Count >= 5, $"AMB-61 {name}: {files.Length} pictures of the pages, states, dialogs and menus: {string.Join(", ", views)}; {string.Join(", ", states)}; {told["tray"].AsArray().Count} menus");
        }
    }

    static IEnumerable<string> Paths(JsonNode of) => of switch
    {
        JsonArray all => all.SelectMany(Paths),
        JsonObject one => one.SelectMany(p => p.Key is "path" or "calendar" && p.Value is JsonValue file ? [file.GetValue<string>()] : Paths(p.Value)),
        _ => [],
    };

    static async Task<(int Code, string Said)> Exported(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var run = Process.Start(start);
        var said = run.StandardError.ReadToEndAsync(); var told = run.StandardOutput.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try { await run.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { run.Kill(entireProcessTree: true); return (-1, "It took longer than five minutes."); }
        await told;
        return (run.ExitCode, (await said).Trim());
    }
}
#endif
