#if DEBUG
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

/// The same fake as the OpenRGB program answers about its hardware (OfficeHardware.h), with made-up lights. A mode is checked as strictly
/// as there, so that a request it would refuse is refused here too.
internal sealed partial class FakeLightProgram
{
    internal const int Speed = 1 << 0, LeftRight = 1 << 1, UpDown = 1 << 2, LevelUpright = 1 << 3, Brightness = 1 << 4, PerLed = 1 << 5, Palette = 1 << 6, RandomColours = 1 << 7, ManualSave = 1 << 8, Diagonal = 1 << 11;

    /// Null: the program tells nothing of its hardware.
    internal JsonObject Hardware;
    internal int HardwareLooks;

    /// l1 a lamp with every kind of mode, l2 not connected, l3 a keyboard, l4 a strip. One lamp is there a second time and not in the light map.
    internal void MakeOld()
    {
        SetLights(4);
        Change(s =>
        {
            var levels = (JsonArray)s["intensity"]["devices"];
            levels[3]["name"] = "Wall strip";
            s["layout"] = new JsonArray([.. Enumerable.Range(0, 4).Select(i => (JsonNode)MapEntry("l" + (i + 1), levels[i].Text("name"), i, 8))]);
            (s["default_layout"], s["online"], s["test_mode"]) = (s["layout"].DeepClone(), new JsonArray(true, false, true, true), "none");
            Hardware = new()
            {
                ["detecting"] = false, ["detection_percent"] = 100, ["detection_status"] = "", ["profiles"] = new JsonArray("Evening"),
                ["devices"] = new JsonArray(
                    OldDevice("l1", true, false, OldMode(0, "Direct", PerLed, colourMode: 1), OldMode(1, "Breathing", Speed | Brightness | Palette | RandomColours | ManualSave, (0, 9), (0, 255), (1, 4), 2),
                        OldMode(2, "Wave", Speed | LeftRight | LevelUpright | Diagonal | RandomColours, (20000, 1000), colourMode: 3), OldMode(3, "Static", PerLed | Palette | Brightness, brightness: (100, 0), colours: (2, 2), colourMode: 2)),
                    OldDevice("l3", true, true, OldMode(0, "Direct", PerLed, colourMode: 1), OldMode(1, "Rainbow", 0)),
                    OldDevice("l4", true, false),
                    OldDevice("native-1", false, false, OldMode(0, "Direct", PerLed, colourMode: 1))),
            };
        });
    }

    internal static JsonObject OldMode(int index, string name, int flags, (int From, int To) speed = default, (int From, int To) brightness = default, (int From, int To) colours = default, int colourMode = 0) => new()
    {
        ["index"] = index, ["zone"] = -1, ["name"] = name, ["flags"] = flags, ["speed"] = speed.From, ["speed_min"] = speed.From, ["speed_max"] = speed.To, ["brightness"] = brightness.To,
        ["brightness_min"] = brightness.From, ["brightness_max"] = brightness.To, ["direction"] = 0, ["color_mode"] = colourMode, ["colors_min"] = colours.From, ["colors_max"] = colours.To,
        ["colors"] = new JsonArray([.. Enumerable.Repeat(0, colours.From).Select(c => (JsonNode)c)]),
    };

    internal static JsonObject OldDevice(string id, bool mapped, bool matrix, params JsonObject[] modes) => new()
    {
        ["id"] = id, ["identity"] = "identity of " + id, ["name"] = "Light " + id, ["native_name"] = "Model of " + id, ["vendor"] = "A maker", ["description"] = "", ["version"] = "2.1", ["serial"] = "", ["location"] = "HID: made up",
        ["mapped"] = mapped, ["owner"] = mapped ? "ambience" : "unmanaged", ["selection"] = new JsonObject(), ["active_mode"] = 0, ["modes"] = new JsonArray([.. modes]),
        ["leds"] = new JsonArray([.. Enumerable.Range(1, 8).Select(n => (JsonNode)new JsonObject { ["name"] = "Key " + n, ["color"] = 0x0000FF })]), // red
        ["zones"] = new JsonArray(new JsonObject { ["index"] = 0, ["name"] = "All", ["type"] = matrix ? 2 : 1, ["modes"] = new JsonArray() }),
    };

    JsonNode WithHardware()
    {
        HardwareLooks++;
        var all = (JsonObject)State.DeepClone();
        all["hardware"] = Hardware.DeepClone();
        return all;
    }

    JsonObject AnswerOld(string command, JsonObject request, Func<JsonNode, JsonObject> good, Func<string, JsonObject> bad)
    {
        if (command is "identify" or "identify_all") return good(null);
        if (command != "hardware" || Hardware == null) return null;
        var profiles = (JsonArray)Hardware["profiles"];
        switch (request.Text("action"))
        {
            case "rescan": (Hardware["detecting"], Hardware["detection_percent"]) = (true, 40); return good(null);
            case "profile_save": profiles.Add((JsonNode)request.Text("name")); return good(null);
            case "profile_load": return profiles.Any(p => (string)p == request.Text("name")) ? good(null) : bad("Native profile no longer exists");
        }
        if (((JsonArray)Hardware["devices"]).FirstOrDefault(d => d.Text("id") == request.Text("device")) is not JsonObject device) return bad("Device is offline or discovery is in progress");
        if (request.Text("identity") != device.Text("identity")) return bad("Device identity or geometry changed; refresh hardware details");
        if (State["screen"].Yes("lighting_disabled")) return bad("End temporary tests and resume lighting before changing hardware settings");
        switch (request.Text("action"))
        {
            case "ambience": (device["owner"], device["selection"], device["active_mode"]) = ("ambience", new JsonObject(), 0); return good(device);
            case "mode":
                if (Fault(device, request["mode"]) is { } fault) return bad(fault);
                (device["owner"], device["active_mode"]) = ("hardware", request["mode"]["index"].DeepClone());
                device["selection"] = new JsonObject { ["owner"] = "hardware", ["modes"] = new JsonArray(request["mode"].DeepClone()) };
                return good(device);
            case "save_mode":
                var now = device["modes"][(int)device["active_mode"]];
                return device.Text("owner") == "hardware" && request.Whole("mode", -1) == now.Whole("index", 0) && request.Text("name") == now.Text("name") && (now.Whole("flags", 0) & ManualSave) != 0
                    ? good(device) : bad("Apply this native mode before saving it to device memory");
            default: return bad("Unknown hardware action"); // profile_remove among them
        }
    }

    /// validateMode of OfficeHardware.h. A range whose lower end is the higher number admits nothing there.
    static string Fault(JsonNode device, JsonNode mode)
    {
        if ((device["modes"] as JsonArray).FirstOrDefault(m => m.Whole("index", -1) == mode.Whole("index", -2)) is not { } known || known.Text("name") != mode.Text("name")) return "Native mode changed; refresh hardware details";
        long flags = known.Whole("flags", 0);
        bool Has(int flag) => (flags & flag) != 0;
        bool Outside(string what) => mode.Whole(what, -1) < known.Whole(what + "_min", 0) || mode.Whole(what, -1) > known.Whole(what + "_max", 0);
        if (Has(Speed) && Outside("speed")) return "Speed is outside the driver's supported range";
        if (Has(Brightness) && Outside("brightness")) return "Brightness is outside the driver's supported range";
        if (Has(LeftRight | UpDown | LevelUpright | Diagonal))
        {
            long way = mode.Whole("direction", -1);
            if (way is < 0 or > 9 || !Has(way < 2 ? LeftRight : way < 4 ? UpDown : way < 6 ? LevelUpright : Diagonal)) return "Unsupported mode direction";
        }
        if (!Has(PerLed | Palette | RandomColours)) return null;
        long source = mode.Whole("color_mode", 0);
        if (source is < 1 or > 3 || !Has(source == 1 ? PerLed : source == 2 ? Palette : RandomColours)) return "Unsupported colour source";
        if (source == 2 && (mode["colors"] is not JsonArray colours || colours.Count < known.Whole("colors_min", 0) || colours.Count > known.Whole("colors_max", 0))) return "Unsupported colour count";
        return source == 1 && mode["led_colors"] is JsonArray each && each.Count != ((JsonArray)device["leds"]).Count ? "LED colours must match hardware geometry" : null;
    }
}
#endif
