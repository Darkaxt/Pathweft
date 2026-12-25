// AMB-03, AMB-04, AMB-06 (docs/AMBIENT.md): the light program's snapshot. A value that is missing or of another kind reads as
// its default: an answer of a newer or older plugin never breaks the panel.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

internal static class AmbientJson
{
    internal static JsonNode At(this JsonNode node, string key) => node is JsonObject o && o.TryGetPropertyValue(key, out var value) ? value : null;
    internal static string Text(this JsonNode node, string key) => node.At(key) is JsonValue v && v.TryGetValue(out string s) ? s : null;
    internal static bool Yes(this JsonNode node, string key, bool otherwise = false) => node.At(key) is JsonValue v && v.TryGetValue(out bool b) ? b : otherwise;
    /// Through the text: a JsonValue made in code answers TryGetValue only for its own number type.
    internal static double? Number(this JsonNode node, string key) => node.At(key) is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null;
    internal static double Number(this JsonNode node, string key, double otherwise) => node.Number(key) ?? otherwise;
    internal static long Whole(this JsonNode node, string key, long otherwise) => node.Number(key) is { } d && Math.Abs(d) < 9e15 ? (long)d : otherwise;
}

/// Night: the light's own level at night, or null when it follows the screen.
internal sealed record AmbientLight(string Id, string Name, bool Online, double Level, double? Night);

internal sealed record AmbientLevels(double All, double Fullscreen, double? NightNow, AmbientLight[] Lights)
{
    internal static AmbientLevels Parse(JsonNode root) => new(root.Number("master", 100), root.Number("fullscreen", 100), root.Number("night_weight"),
        (root.At("devices") as JsonArray ?? []).Where(d => d.Text("id") is { Length: > 0 })
            .Select(d => new AmbientLight(d.Text("id"), d.Text("name") is { Length: > 0 } name ? name : d.Text("id"), d.Yes("online"), d.Number("value", 100), d.Number("night")))
            .DistinctBy(d => d.Id).ToArray());
}

/// Until: null while off without an end. Sunrise: it ends at sunrise, whenever that is.
internal sealed record AmbientPause(bool Active, DateTime? Until, bool Sunrise = false)
{
    internal static AmbientPause Parse(JsonNode pause, bool active)
        => new(active, active && pause.Whole("until", 0) is > 0 and < 253402300799000 and var ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null, active && pause.Text("kind") == "sunrise");

    internal string Say(string on) => !Active ? on : Until is { } t ? "Off until " + AmbientState.When(t) : "Off";
}

internal sealed record AmbientScreen(bool Managed, AmbientPause Lights, AmbientPause Pause, string PausedBy, double Temperature, double Brightness, bool Adjusted,
    bool Preview, string Sunrise, string Sunset, string Error, long Revision, JsonObject Settings)
{
    internal static AmbientScreen Parse(JsonNode root) => new(root.Yes("managed"),
        AmbientPause.Parse(root.At("lighting_pause"), root.Yes("lighting_disabled")), AmbientPause.Parse(root.At("screen_pause"), root.Yes("screen_disabled")),
        root.Text("automatic_pause") ?? "", root.Number("temperature", 6600), root.Number("brightness", 1),
        root.Number("temperature_offset", 0) != 0 || root.Number("brightness_offset", 0) != 0, root.Yes("preview"),
        root.Text("sunrise"), root.Text("sunset"), root.Text("error"), root.Whole("revision", 0), root.At("settings") as JsonObject ?? []);

    internal string Say => !Managed ? "Not used" : Pause.Active ? Pause.Say("")
        : PausedBy == "fullscreen-application" ? "Waits for the fullscreen program" : PausedBy != "" ? "Waits for a program you left out"
        : $"{Temperature:0} K, {Brightness * 100:0}%";
}

internal sealed record AmbientInterval(string Label, long Seconds);

internal sealed record AmbientAwake(string Mode, bool KeepDisplay, DateTime? Until, long Seconds, AmbientInterval[] Intervals, string Error)
{
    internal static AmbientAwake Parse(JsonNode root) => new(root.Text("mode") ?? "off", root.Yes("keep_screen_on"),
        root.Whole("until_ms", 0) is > 0 and < 253402300799000 and var ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null, root.Whole("interval_seconds", 0),
        (root.At("intervals") as JsonArray ?? []).Where(i => i.Text("label") is { Length: > 0 } && i.Whole("seconds", 0) > 0)
            .Select(i => new AmbientInterval(i.Text("label"), i.Whole("seconds", 0))).ToArray(), root.Text("error"));

    internal string Say => Mode switch
    {
        "automatic" => "Automatic",
        "indefinite" => "Always",
        "interval" or "expiration" => Until is { } t ? "Until " + AmbientState.When(t) : "On",
        _ => "Off",
    };
}

internal sealed record AmbientState(long Revision, JsonObject Settings, JsonNode Layout, AmbientLevels Levels, AmbientScreen Screen, AmbientAwake Awake)
{
    internal static AmbientState Parse(JsonNode root) => new(root.Whole("revision", 0), root.At("settings") as JsonObject ?? [], root.At("layout") ?? new JsonArray(),
        AmbientLevels.Parse(root.At("intensity")), AmbientScreen.Parse(root.At("screen")), AmbientAwake.Parse(root.At("status").At("awake")));

    /// The lights show the screen's colours now.
    internal bool Lit => !Screen.Lights.Active && Settings.Yes("enabled", true) && Levels.All > 0;

    internal string LightsSay => Screen.Lights.Active ? Screen.Lights.Say("") : !Settings.Yes("enabled", true) ? "Off in Settings" : "On";

    internal static string When(DateTime t) => t.Date == DateTime.Today ? t.ToString("t") : t.Date == DateTime.Today.AddDays(1) ? "tomorrow " + t.ToString("t") : t.ToString("g");
}
