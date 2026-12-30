#if DEBUG
using System.IO;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileExplorer.Ambient;

/// The same fake as Pathweft's own engine answers: a light map, a picture, the lights' own effects and network lights, all made up.
internal sealed partial class FakeLightProgram
{
    internal const string Generation = "1:1";
    static readonly Dictionary<bool, string> pictures = [];
    /// The screen is a wide one, with a picture of its own.
    bool wide;
    internal string Pictured => wide ? "2:1" : Generation;

    /// Which light has been opened for its effects, and what a chosen effect says when it is done.
    internal int Looks;
    internal string EffectError;
    /// Each light was open once, so its effects are known.
    internal bool KnowsEffects = true;
    /// What one of its effects is called.
    internal string WaveName = "Slow wave";
    /// How many looks a light is still held after it was told to let go.
    internal int Lingers;
    readonly Dictionary<string, int> lingering = [];
    /// What the network search finds.
    internal JsonArray Found = [];
    /// The lights a profile would take.
    internal string[] Takes = [];

    /// l1 on the network, l2 on the network and not connected, l3 a keyboard, l4 a mouse, l5 the laptop's keyboard; more are strips.
    internal void MakeOwn(int count = 5)
    {
        SetLights(count);
        wide = false;
        Picture(); // drawn here, not on a thread of the pipe
        Change(s =>
        {
            var levels = (JsonArray)s["intensity"]["devices"];
            JsonArray layout = [], lights = [], online = [], colours = [], used = [];
            for (int i = 0; i < count; i++)
            {
                string id = "l" + (i + 1), name = i switch { 3 => "Desk mouse", 4 => "Laptop keyboard", _ => levels[i].Text("name") };
                levels[i]["name"] = name;
                int leds = i == 3 ? 3 : 8;
                layout.Add((JsonNode)MapEntry(id, name, i, leds));
                bool there = i != 1;
                online.Add(there);
                colours.Add((JsonNode)new JsonArray([.. Enumerable.Range(0, leds).Select(n => (JsonNode)new JsonArray(40 + 25 * n, 90 + 10 * i % 120, 220 - 20 * n))]));
                used.Add(layout[i]["regions"].DeepClone());
                lights.Add((JsonNode)new JsonObject
                {
                    ["id"] = id, ["vendor"] = i switch { 2 => 0x1234, 3 => 0x046D, 4 => 0x4321, _ => null }, ["kind"] = i switch { 2 or 4 => "keyboard", 3 => "mouse", _ => "network" },
                    ["shared"] = i == 4, ["effects"] = i < 4, ["effect"] = null, ["online"] = there, ["error"] = null,
                    ["about"] = i == 0 ? "Lamp by its network control" : "", ["leds"] = leds, ["can_identify"] = there, ["identity"] = there ? "identity of " + id : null, ["info"] = new JsonObject { ["maker"] = i == 0 ? "A maker" : "", ["model"] = i == 0 ? "H0000" : "", ["firmware"] = i == 0 ? "1.02" : "", ["serial"] = "", ["connection"] = i == 0 ? "Network, 192.0.2.7" : "" },
                    ["network"] = i switch
                    {
                        0 => new JsonObject { ["kind"] = "govee", ["address"] = "192.0.2.7", ["model"] = "H0000", ["sections"] = null },
                        1 => new JsonObject { ["kind"] = "nanoleaf", ["address"] = "192.0.2.8", ["model"] = "NL00", ["sections"] = 8 },
                        _ => null,
                    },
                });
            }
            (s["layout"], s["default_layout"], s["lights"], s["online"], s["colors"], s["effective_regions"], s["test_mode"]) = (layout, layout.DeepClone(), lights, online, colours, used, "none");
            s["effect_profiles"] = new JsonArray();
            (s["status"]["mode"], s["status"]["source"], s["status"]["detecting"]) = ("wallpaper", new JsonObject { ["kind"] = "wallpaper", ["name"] = "" }, false);
            var settings = (JsonObject)s["settings"];
            (settings["fullscreen_profiles"], settings["smoothing_mode"]) = (new JsonObject { ["player.exe"] = new JsonObject { ["l1"] = 40 } }, "time");
            var screen = (JsonObject)s["screen"];
            (screen["cycle_seconds"], screen["cycle_state"]) = (75600, "night");
            screen["cycle_times"] = new JsonObject { ["sunrise_start"] = 26400, ["sunrise_end"] = 28800, ["sunset_start"] = 59400, ["sunset_end"] = 61800 };
        });
    }

    /// A whole desk before a wide screen: a light of each kind that has a picture or a sign, with one to four groups, three of them connected.
    /// wider: else the screen is an ordinary one of 16 to 9, and the names are longer.
    internal void MakeDesk(bool wider = true)
    {
        MakeOwn(7);
        wide = wider;
        Picture(wider);
        (string Name, string Kind, bool There, (string Name, int Leds)[] Groups)[] desk =
        [
            ("Wireless mouse", "mouse", true, [("Logo", 6)]), ("Shelf strip", "network", false, [("Left", 5), ("Top", 8), ("Right", 5), ("Bottom", 6)]),
            ("Laptop keyboard", "keyboard", true, [("Keys", 96), ("Front", 5)]), ("Tower light bars", "network", false, [("Left bar", 8), ("Right bar", 8)]),
            ("Office keyboard", "keyboard", true, [("Keys", 24), ("Light bar", 12), ("Logo", 2)]), ("Desk edge strip", "network", false, [("Edge", 40)]), ("Reading lamp in the corner", "network", false, [("Bulb", 1)]),
        ];
        if (!wider) (desk[0].Name, desk[2].Name, desk[4].Name, desk[5].Name) = ("Wireless mouse with charging pad", "Laptop keyboard and light bar", "Office keyboard HE ISO (cable)", "Strip under the edge of the desk");
        Change(s =>
        {
            JsonArray online = [], colours = [], used = [];
            for (int i = 0; i < desk.Length; i++)
            {
                var (name, kind, there, groups) = desk[i];
                int leds = groups.Sum(g => g.Leds), first = 0;
                var entry = MapEntry("l" + (i + 1), name, i, leds);
                var parts = new JsonArray();
                foreach (var (group, count) in groups) { parts.Add(Group(parts.Count.ToString(), group, first, count)); first += count; }
                entry["groups"] = parts;
                if (i == 2) // six rows of keys over the middle of the picture, and a row under them
                    entry["regions"] = new JsonArray([.. Enumerable.Range(0, leds).Select(n => n < 96 ? (X: 0.25 + n % 16 / 32.0, Y: 0.35 + n / 16 * 0.09, W: 1 / 32.0, H: 0.09) : (X: 0.25 + (n - 96) / 10.0, Y: 0.91, W: 0.1, H: 0.06))
                        .Select(r => (JsonNode)new JsonArray(r.X, r.Y, r.X + r.W, r.Y + r.H))]);
                if (leds == 1) entry["regions"] = new JsonArray(new JsonArray(0.02, 0.68, 0.16, 0.94));
                s["layout"][i] = entry;
                (s["intensity"]["devices"][i]["name"], s["intensity"]["devices"][i]["online"]) = (name, there);
                var light = s["lights"][i];
                bool shared = i == 2, network = kind == "network";
                (light["kind"], light["online"], light["leds"], light["shared"], light["effects"], light["can_identify"], light["about"]) = (kind, there, leds, shared, !shared, there, "");
                (light["vendor"], light["identity"]) = (network ? (int?)null : kind == "mouse" ? 0x046D : shared ? 0x4321 : 0x1234, there ? "identity of l" + (i + 1) : null);
                light["network"] = network ? new JsonObject { ["kind"] = "govee", ["address"] = "192.0.2." + (20 + i), ["model"] = "H0000", ["sections"] = null } : null;
                light["info"] = new JsonObject { ["maker"] = "A maker", ["model"] = "Model of the " + name.ToLowerInvariant(), ["firmware"] = "1.02", ["serial"] = "", ["connection"] = network ? "Network, 192.0.2." + (20 + i) : "USB" };
                online.Add(there);
                colours.Add((JsonNode)new JsonArray([.. Enumerable.Range(0, leds).Select(n => (JsonNode)new JsonArray(40 + 180 * n / leds, 90 + 10 * i, 220 - 160 * n / leds))]));
                used.Add(entry["regions"].DeepClone());
            }
            (s["online"], s["colors"], s["effective_regions"], s["default_layout"]) = (online, colours, used, s["layout"].DeepClone());
            var status = (JsonObject)s["status"];
            (status["output_fps"], status["device_submissions"], status["display_brightness_factor"], status["display_brightness_error"]) = (14.5, 1234567, 0.85, "");
        });
    }

    static JsonObject MapEntry(string id, string name, int at, int leds)
    {
        // rows around the edges of the picture, one inside the other
        double depth = 0.06, far = 0.02 + at % 5 * 0.09;
        var regions = Enumerable.Range(0, leds).Select(n => (double)n / leds).Select(p => (JsonNode)new JsonArray(p, far, p + 1.0 / leds, far + depth));
        var groups = leds < 8 ? new JsonArray(Group("0", "All", 0, leds)) : new JsonArray(Group("0", "Left half", 0, leds / 2), Group("1", "Right half", leds / 2, leds - leds / 2));
        return new()
        {
            ["id"] = id, ["name"] = name, ["enabled"] = true, ["regions"] = new JsonArray([.. regions]), ["led_names"] = new JsonArray([.. Enumerable.Range(1, leds).Select(n => (JsonNode)$"Light {n}")]),
            ["groups"] = groups, ["a_later_value"] = new JsonObject { ["y"] = 2.5 },
        };
    }

    static JsonNode Group(string id, string name, int first, int count) => new JsonObject { ["id"] = id, ["name"] = name, ["first"] = first, ["count"] = count, ["enabled"] = true };

    static string Picture(bool wide = false)
    {
        lock (pictures) if (pictures.TryGetValue(wide, out string before)) return before;
        int across = wide ? 420 : 320;
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x20, 0x40, 0x70), Color.FromRgb(0x90, 0x50, 0x30), 30), null, new Rect(0, 0, across, 180));
        var bitmap = new RenderTargetBitmap(across, 180, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var to = new MemoryStream();
        png.Save(to);
        lock (pictures) return pictures[wide] = Convert.ToBase64String(to.ToArray());
    }

    JsonNode Snapshot(JsonObject request)
    {
        if (request.Yes("hardware") && Hardware != null) return WithHardware();
        foreach (var light in State["lights"] as JsonArray ?? [])
        {
            string id = light.Text("id");
            bool follows = (State["layout"] as JsonArray)?.FirstOrDefault(l => l.Text("id") == id).Yes("enabled") == true;
            if (follows) lingering[id] = Lingers;
            light["held"] = follows || lingering.TryGetValue(id, out int left) && left > 0;
            if (!follows && lingering.TryGetValue(id, out left)) lingering[id] = left - 1;
        }
        if (request.Yes("effects") && KnowsEffects && State["lights"] != null)
        {
            var told = (JsonObject)State.DeepClone();
            foreach (var light in (JsonArray)told["lights"]) if (light.Yes("effects")) light["kinds"] = Kinds(light);
            return told;
        }
        if (!request.Yes("preview") || State["lights"] == null) return State;
        var all = (JsonObject)State.DeepClone();
        bool known = request.Text("preview_generation") == Pictured;
        (all["preview_png"], all["preview_generation"], all["preview_error"]) = (known ? "" : Picture(wide), Pictured, State.Text("preview_error") ?? "");
        return all;
    }

    /// A light of the settings that waited to be paired.
    JsonObject Paired(string id, Func<JsonNode, JsonObject> good)
    {
        var waits = (JsonArray)State["unpaired"];
        waits.Remove(waits.First(l => l.Text("id") == id));
        return good(new JsonObject { ["id"] = id });
    }

    JsonArray Kinds(JsonNode light) => new JsonArray(
        new JsonObject { ["id"] = "stored", ["name"] = "As stored in the light", ["speed"] = false, ["speeds"] = 0, ["brightness"] = 0, ["colours"] = 0, ["random"] = false, ["leds"] = 0, ["directions"] = new JsonArray() },
        new JsonObject { ["id"] = "slow_wave", ["name"] = WaveName, ["speed"] = true, ["speeds"] = 3, ["brightness"] = 3, ["colours"] = 2, ["random"] = true, ["leds"] = 0, ["directions"] = new JsonArray("left", "out") },
        new JsonObject { ["id"] = "pulse", ["name"] = "Pulse", ["speed"] = true, ["speeds"] = 10, ["brightness"] = 100, ["colours"] = 3, ["random"] = false, ["leds"] = 0, ["directions"] = new JsonArray("horizontal", "vertical", "up_left") },
        new JsonObject { ["id"] = "leds", ["name"] = "A colour for each LED", ["speed"] = false, ["speeds"] = 0, ["brightness"] = 100, ["colours"] = 0, ["random"] = false, ["leds"] = light.Whole("leds", 0), ["directions"] = new JsonArray() });

    /// Null: not one of the own engine's commands.
    JsonObject AnswerOwn(string command, JsonObject request, NamedPipeServerStream from, Func<JsonNode, JsonObject> good, Func<string, JsonObject> bad)
    {
        if (State["lights"] is not JsonArray lights) return AnswerOld(command, request, good, bad);
        JsonNode Light(string id) => lights.FirstOrDefault(l => l.Text("id") == id);
        switch (command, request.Text("action"))
        {
            case ("identify" or "identify_all", _): return good(null);
            case ("calibrate" or "preview_standby", _):
                State["test_mode"] = command == "calibrate" ? "calibration" : "standby";
                tester = request.Yes("numbered") ? null : from;
                return good(new JsonObject { ["accepted"] = true, ["test"] = ++Test });
            case ("stop_test", _):
                if (request.At("test") == null || request.Whole("test", 0) == Test) State["test_mode"] = "none";
                return good(null);
            case ("awake", "intervals"): State["status"]["awake"]["intervals"] = request["intervals"].DeepClone(); return good(State["status"]["awake"]);
            case ("hardware", "let_go"):
                if (Light(request.Text("device")) is not { } gives) return bad("unknown light");
                gives["effect"] = null;
                return good(null);
            case ("hardware", "rescan"): (State["status"]["detecting"], State["status"]["detection_percent"]) = (true, 40); return good(null);
            case ("hardware", "profile_save" or "profile_load" or "profile_remove"):
                var profiles = (JsonArray)State["effect_profiles"];
                var named = profiles.FirstOrDefault(p => (string)p == request.Text("name"));
                if (request.At("replace") != null && request.Yes("replace") != (named != null)) return bad("this profile is not known");
                if (request.Text("action") == "profile_save") { if (named == null) profiles.Add((JsonNode)request.Text("name")); return good(null); }
                if (named == null) return bad("there is no such profile");
                if (request.Yes("check")) return good(new JsonObject { ["lights"] = new JsonArray([.. Takes.Select(id => (JsonNode)id)]) });
                if (request.Text("action") == "profile_remove") profiles.Remove(named);
                return good(null);
            case ("hardware", _):
                if (Light(request.Text("device")) is not { } light) return bad("unknown light");
                if (request["effect"] is { } effect)
                {
                    if (request.Text("identity") is { } meant && light.Text("identity") is { } now && meant != now) return bad("another light is there now than the one this was chosen for");
                    light["effect"] = effect.DeepClone();
                    var place = ((JsonArray)State["layout"]).First(l => l.Text("id") == request.Text("device"));
                    if (place.Yes("enabled")) (place["enabled"], State["revision"]) = (false, State.Whole("revision", 0) + 1); // in one step
                }
                bool open = ++Looks > 1; // it takes a moment
                return good(new JsonObject
                {
                    ["online"] = open, ["chosen"] = light["effect"]?.DeepClone(), ["busy"] = false, ["error"] = light["effect"] == null ? null : EffectError,
                    ["effects"] = !open ? null : Kinds(light),
                });
            case ("network", "find"): return good(new JsonObject { ["found"] = Found.DeepClone() });
            case ("network", "add"): return request.Text("address") == "192.0.2.99" ? bad("no light answers at this address") : request.At("device") != null ? Found.FirstOrDefault(f => f.Text("again") == request.Text("device")) is { } moved && moved.Text("address") != request.Text("address") ? bad("another light answers at this address than the one that was added") : Paired(request.Text("device"), good) : good(new JsonObject { ["id"] = "new" });
            case ("network", "remove"):
                foreach (var gone in (State["unpaired"] as JsonArray ?? []).Where(l => l.Text("id") == request.Text("device")).ToArray()) ((JsonArray)State["unpaired"]).Remove(gone);
                foreach (var gone in lights.Where(l => l.Text("id") == request.Text("device")).ToArray()) lights.Remove(gone); return good(null);
            default: return null;
        }
    }
}
#endif
