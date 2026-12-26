using System.Globalization;
using System.Text.Json;
using System.Windows.Media;

namespace FileExplorer.Thermals;

// LN-16 (docs/LENOVO.md): Dynamic Lighting (HID LampArray) client over the hardware service's pipe.
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Controllers/LampArrayController.cs, Pages/LampArrayRGBKeyboardPage.xaml.cs.
internal static class LampsClient
{
    static readonly (string Id, string Name)[] FourDirs =
    [
        ("right", "Left to right"), ("left", "Right to left"), ("down", "Top to bottom"), ("up", "Bottom to top"),
    ];

    internal static readonly LightEffectKind[] EffectKinds =
    [
        new("static", "Static", LightColours.One),
        new("breathing", "Breathing", LightColours.One),
        new("wave", "Wave", LightColours.Several, Directions: FourDirs),
        new("rainbow", "Rainbow", LightColours.None),
        new("rainbow_wave", "Rainbow wave", LightColours.None, Directions: FourDirs),
        new("spiral_rainbow", "Spiral rainbow", LightColours.None),
        new("meteor", "Meteor", LightColours.One),
        new("ripple", "Ripple", LightColours.One),
        new("sparkle", "Sparkle", LightColours.One),
        new("gradient", "Gradient", LightColours.Several, Directions: FourDirs),
        new("screen", "Screen colours", LightColours.None),
    ];

    internal static string EffectName(string type) => EffectKinds.FirstOrDefault(k => k.Id == type)?.Name ?? type ?? "Static";

    internal static NetworkClient Pipe => LaptopClient.Pipe;

    /// What the service answers when it has nothing that writes to lights on this PC.
    internal const string NoSuchPart = "unknown op";

    /// Whether there certainly is no hardware service; one that is only slow to answer still has its pipe.
    internal static bool NoService()
    {
        try { return !System.IO.Directory.EnumerateFiles(@"\\.\pipe\").Any(name => name.EndsWith("\\" + Pipe.PipeName, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { return false; }
    }

    internal static async Task<LampsStatusInfo> StatusAsync(CancellationToken cancel)
        => await Pipe.RequestAsync("lamps_status", new { }, cancel).ConfigureAwait(false) is { } root ? LampsStatusInfo.Parse(root) : null;

    internal static async Task<LampMapInfo> MapAsync(string id, CancellationToken cancel)
        => await Pipe.RequestAsync("lamps_get", new { id, get = "map" }, cancel).ConfigureAwait(false) is { } root ? LampMapInfo.Parse(root) : null;

    internal static async Task<LampEffectsInfo> EffectsAsync(string id, CancellationToken cancel)
        => await Pipe.RequestAsync("lamps_get", new { id, get = "effects" }, cancel).ConfigureAwait(false) is { } root ? LampEffectsInfo.Parse(root) : null;

    internal static async Task<Color[]> StateAsync(string id, CancellationToken cancel)
    {
        if (await Pipe.RequestAsync("lamps_get", new { id, get = "state" }, cancel).ConfigureAwait(false) is not { } root) return null;
        if (!root.TryGetProperty("colours", out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        return arr.EnumerateArray().Select(ParseColour).ToArray();
    }

    internal static async Task<LampsAnswer> SetAsync(object fields, CancellationToken cancel)
        => LampsAnswer.Parse(await Pipe.RequestAsync("lamps_set", fields, cancel).ConfigureAwait(false));

    internal static async Task<LampsAnswer> FileAsync(string id, string text, CancellationToken cancel)
        => LampsAnswer.Parse(await Pipe.RequestAsync("lamps_file", new { id, text }, cancel).ConfigureAwait(false));

    internal static Color ParseColour(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String && el.GetString() is { } s) return ParseHex(s);
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v))
            return Color.FromRgb((byte)((v >> 16) & 0xFF), (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF));
        return Colors.Black;
    }

    internal static Color ParseHex(string hex)
    {
        string s = (hex ?? "").Trim().TrimStart('#');
        if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
            return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return Colors.White;
    }
}

internal sealed record LampDeviceInfo(string Id, string Name, string Kind, int Lamps, bool On, bool Connected, string Error, int Vendor = 0, bool? Held = false)
{
    /// The service did not say who made it. Held: the service may still write to it; null: it did not say.
    internal const int NotSaid = -1;
}

internal sealed record LampsStatusInfo(LampDeviceInfo[] Devices, int Brightness, int Speed, bool Smooth)
{
    internal static LampsStatusInfo Parse(JsonElement root)
    {
        var list = new List<LampDeviceInfo>();
        if (root.TryGetProperty("devices", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var d in arr.EnumerateArray())
            {
                if (d.ValueKind != JsonValueKind.Object) continue;
                list.Add(new(
                    d.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    d.TryGetProperty("name", out var nm) ? nm.GetString() ?? "Light device" : "Light device",
                    d.TryGetProperty("kind", out var k) ? k.GetString() ?? "other" : "other",
                    d.TryGetProperty("lamps", out var l) && l.TryGetInt32(out int lc) ? lc : 0,
                    d.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True,
                    d.TryGetProperty("connected", out var c) && c.ValueKind == JsonValueKind.True,
                    d.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null,
                    d.TryGetProperty("vendor", out var v) && v.TryGetInt32(out int vendor) ? vendor : LampDeviceInfo.NotSaid,
                    d.TryGetProperty("held", out var h) && (h.ValueKind is JsonValueKind.True or JsonValueKind.False) ? h.ValueKind == JsonValueKind.True : null));
            }
        }
        int brightness = root.TryGetProperty("brightness", out var b) && b.TryGetInt32(out int bv) ? bv : 100;
        int speed = root.TryGetProperty("speed", out var sp) && sp.TryGetInt32(out int sv) ? sv : 100;
        bool smooth = !root.TryGetProperty("smooth", out var sm) || sm.ValueKind != JsonValueKind.False;
        return new(list.ToArray(), brightness, speed, smooth);
    }
}

internal sealed record LampPointInfo(int N, double X, double Y, int Key);

internal sealed record LampMapInfo(double Width, double Height, LampPointInfo[] Lamps)
{
    internal static LampMapInfo Parse(JsonElement root)
    {
        double w = root.TryGetProperty("width", out var we) && we.TryGetDouble(out double wv) ? wv : 100;
        double h = root.TryGetProperty("height", out var he) && he.TryGetDouble(out double hv) ? hv : 50;
        var lamps = new List<LampPointInfo>();
        if (root.TryGetProperty("lamps", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in arr.EnumerateArray())
            {
                if (l.ValueKind != JsonValueKind.Object) continue;
                lamps.Add(new(
                    l.TryGetProperty("n", out var ne) && ne.TryGetInt32(out int n) ? n : 0,
                    l.TryGetProperty("x", out var xe) && xe.TryGetDouble(out double x) ? x : 0,
                    l.TryGetProperty("y", out var ye) && ye.TryGetDouble(out double y) ? y : 0,
                    l.TryGetProperty("key", out var ke) && ke.TryGetInt32(out int k) ? k : 0));
            }
        }
        return new(w, h, lamps.ToArray());
    }
}

internal sealed record LampEffectItem(string Type, string[] Colours, string Direction, int[] Lamps);

internal sealed record LampEffectsInfo(LampEffectItem[] Effects, LampEffectItem Rest)
{
    internal static LampEffectsInfo Parse(JsonElement root)
    {
        var list = new List<LampEffectItem>();
        if (root.TryGetProperty("effects", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Object) list.Add(ParseOne(e, withLamps: true));
        var rest = root.TryGetProperty("rest", out var r) && r.ValueKind == JsonValueKind.Object
            ? ParseOne(r, withLamps: false)
            : new LampEffectItem("static", ["FFFFFF"], null, null);
        return new(list.ToArray(), rest);
    }

    static LampEffectItem ParseOne(JsonElement e, bool withLamps)
    {
        string type = e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : "static";
        string[] colours = e.TryGetProperty("colours", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray()
            : [];
        string dir = e.TryGetProperty("direction", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        int[] lamps = withLamps && e.TryGetProperty("lamps", out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray()
            : null;
        return new(type, colours, dir, lamps);
    }
}

internal sealed record LampsAnswer(bool Ok, string Outcome, string Message)
{
    internal static LampsAnswer Parse(JsonElement? root)
    {
        if (root is not { ValueKind: JsonValueKind.Object } r) return new(false, "failed", "The hardware service did not answer.");
        bool ok = r.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        string outcome = r.TryGetProperty("outcome", out var oc) && oc.ValueKind == JsonValueKind.String ? oc.GetString() : (ok ? "applied" : "failed");
        string msg = r.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "";
        return new(ok && outcome is "applied" or "saved", outcome, msg);
    }
}
