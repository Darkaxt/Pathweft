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
    internal string RefuseHardware;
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
            WithZones(((JsonArray)Hardware["devices"])[3]);
        });
    }

    /// Outside the light map: a zone of each kind, one that is sized by hand and has parts, effects by zone, and driver options of every kind.
    static void WithZones(JsonNode light)
    {
        static JsonObject InZone(int zone, JsonObject mode) { mode["zone"] = zone; return mode; }
        JsonObject Zone(int index, string name, int type, int first, int count, params JsonObject[] modes) => new()
        {
            ["index"] = index, ["name"] = name, ["type"] = type, ["first"] = first, ["count"] = count, ["min"] = count, ["max"] = count, ["flags"] = 0, ["matrix_width"] = type == 2 ? 2 : 0, ["matrix_height"] = type == 2 ? 2 : 0,
            ["segments"] = new JsonArray(), ["modes"] = new JsonArray([.. modes.Select(m => (JsonNode)InZone(index, m))]), ["active_mode"] = modes.Length > 0 ? 0 : -1, ["schema"] = null, ["configuration"] = null,
        };
        var strip = Zone(1, "Strip", 1, 1, 3, OldMode(0, "Static", PerLed, colourMode: 1), OldMode(1, "Wave", Speed | LeftRight | RandomColours, (1, 5), colourMode: 3), OldMode(2, "Together", RandomColours | WholeOnly, colourMode: 3));
        (strip["flags"], strip["min"], strip["max"]) = (SizeByHand, 0, 120);
        strip["segments"] = new JsonArray(new JsonObject { ["name"] = "Near", ["first"] = 0, ["count"] = 1 }, new JsonObject { ["name"] = "Far", ["first"] = 1, ["count"] = 2 });
        light["zones"] = new JsonArray(Zone(0, "Logo", 0, 0, 1), strip, Zone(2, "Panel", 2, 4, 4, OldMode(0, "Static", PerLed, colourMode: 1)));
        light["schema"] = JsonNode.Parse("""
            {"type":"object","required":["order"],"properties":{
              "order":{"title":"Order of the colours","enum":["RGB","GRB"]},"loud":{"type":"boolean","default":true},"tries":{"title":"Tries","type":"integer","minimum":1,"maximum":9,"default":3},
              "gain":{"type":"number","minimum":0.5,"maximum":2},"access_token":{"type":"string","minLength":4,"pattern":"^[a-f0-9]+$"},"places":{"type":"array","maxItems":2,"items":{"type":"integer"}},
              "net":{"title":"Network","type":"object","properties":{"port":{"title":"Port","type":"integer","minimum":1,"maximum":65535,"default":80}}}}}
            """);
        light["configuration"] = JsonNode.Parse("""{"order":"RGB","gain":1.5,"access_token":"beef","places":[1,2]}""");
    }

    internal const int WholeOnly = 1 << 10, SizeByHand = 1 << 1;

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
        ["zones"] = new JsonArray(new JsonObject { ["index"] = 0, ["name"] = "All", ["type"] = matrix ? 2 : 1, ["first"] = 0, ["count"] = 8, ["min"] = 8, ["max"] = 8, ["flags"] = 0,
            ["matrix_width"] = matrix ? 4 : 0, ["matrix_height"] = matrix ? 2 : 0, ["segments"] = new JsonArray(), ["modes"] = new JsonArray() }),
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
            case "profile_save": if (profiles.All(p => (string)p != request.Text("name"))) profiles.Add((JsonNode)request.Text("name")); return good(null);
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
                device["owner"] = "hardware";
                if (request["mode"].Whole("zone", -1) < 0) device["active_mode"] = request["mode"]["index"].DeepClone();
                long part = request["mode"].Whole("zone", -1);
                var others = part < 0 ? [] : (device["selection"].At("modes") as JsonArray ?? []).Where(m => m.Whole("zone", -1) >= 0 && m.Whole("zone", -1) != part).Select(m => m.DeepClone());
                device["selection"] = new JsonObject { ["owner"] = "hardware", ["modes"] = new JsonArray([.. others, request["mode"].DeepClone()]) };
                return good(device);
            case "resize" or "configuration":
                if (device.Yes("mapped")) return bad(request.Text("action") == "resize" ? "This hardware geometry is bound to a saved ambience map; edit its sampling areas in Topology" : "Mapped hardware configuration is fixed; sampling remains editable in Topology");
                if (request.Text("action") == "configuration")
                {
                    var of = request.At("zone") == null ? device : (JsonObject)((JsonArray)device["zones"]).First(z => z.Whole("index", -1) == request.Whole("zone", -2));
                    of["configuration"] = request["configuration"].DeepClone();
                    return good(device);
                }
                var zone = (device["zones"] as JsonArray).FirstOrDefault(z => z.Whole("index", -1) == request.Whole("zone", -2));
                if (zone == null || (zone.Whole("flags", 0) & SizeByHand) == 0) return bad("Hardware zone is not resizable");
                if (request.Whole("count", -1) < zone.Whole("min", 0) || request.Whole("count", -1) > zone.Whole("max", 0)) return bad("Invalid native zone size");
                (zone["count"], device["identity"]) = (request["count"].DeepClone(), device.Text("identity") + " resized"); // its number of LEDs is part of it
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
        long zone = mode.Whole("zone", -1);
        var of = zone < 0 ? device : (device["zones"] as JsonArray).FirstOrDefault(z => z.Whole("index", -1) == zone && z["modes"] is JsonArray { Count: > 0 });
        if (of == null) return "Unsupported hardware zone mode";
        if ((of["modes"] as JsonArray).FirstOrDefault(m => m.Whole("index", -1) == mode.Whole("index", -2)) is not { } known || known.Text("name") != mode.Text("name")) return "Native mode changed; refresh hardware details";
        long flags = known.Whole("flags", 0);
        bool Has(int flag) => (flags & flag) != 0;
        if (zone >= 0 && Has(WholeOnly)) return "This mode requires the entire device";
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
        return source == 1 && mode["led_colors"] is JsonArray each && each.Count != (zone < 0 ? ((JsonArray)device["leds"]).Count : of.Whole("count", 0)) ? "LED colours must match hardware geometry" : null;
    }
}
#endif
