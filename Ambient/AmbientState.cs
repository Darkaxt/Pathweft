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

/// What an older OpenRGB program's hardware record says of a light's LEDs, for its sign.
internal readonly record struct AmbientLightLeds(bool Matrix, int Count, string Kind = null);

/// Night: the light's own level at night, or null when it follows the screen.
internal sealed record AmbientLight(string Id, string Name, bool Online, double Level, double? Night)
{
    /// "keyboard", "mouse", "strip" or "lamp"; null: the program does not tell.
    internal string Kind { get; init; }
    /// From the hardware record of an older OpenRGB program, when the snapshot did not tell Kind.
    internal AmbientLightLeds? Leds { get; init; }
}

internal sealed record AmbientLevels(double All, double Fullscreen, double? NightNow, AmbientLight[] Lights)
{
    internal static AmbientLevels Parse(JsonNode root) => new(root.Number("master", 100), root.Number("fullscreen", 100), root.Number("night_weight"),
        (root.At("devices") as JsonArray ?? []).Where(d => d.Text("id") is { Length: > 0 })
            .Select(d => new AmbientLight(d.Text("id"), d.Text("name") is { Length: > 0 } name ? name : d.Text("id"), d.Yes("online"), d.Number("value", 100), d.Number("night")) { Kind = d.Text("kind") })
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
        root.Text("sunrise"), root.Text("sunset"), root.Text("error"), root.Whole("revision", 0), root.At("settings") as JsonObject ?? [])
    {
        ShortcutError = root.Text("hotkey_error"), Displays = (int)Math.Clamp(root.Whole("display_count", 0), 0, 64), Hdr = (int)Math.Clamp(root.Whole("hdr_displays", 0), 0, 64),
        HdrFixed = (int)Math.Clamp(root.Whole("hdr_fixed_displays", 0), 0, 64), ColoursSet = root.At("gamma_valid") == null ? null : root.Yes("gamma_valid"), Night = root.Number("night_weight"),
        Told = root, Imported = root.Yes("imported"), TemperatureOffset = root.Number("temperature_offset", 0), BrightnessOffset = root.Number("brightness_offset", 0),
    };

    /// AMB-42: the shortcuts Windows did not give; how many displays there are, how many of them show HDR and take only the
    /// brightness, and how many follow their own backlight; whether the displays have the colours that were set.
    internal string ShortcutError { get; init; }
    internal int Displays { get; init; }
    internal int Hdr { get; init; }
    internal int HdrFixed { get; init; }
    internal bool? ColoursSet { get; init; }
    /// Its settings came from LightBulb.
    internal bool Imported { get; init; }
    /// The answer itself, for the day's ring.
    internal JsonNode Told { get; init; }
    /// 0 by day to 1 at night.
    internal double? Night { get; init; }
    internal double TemperatureOffset { get; init; }
    internal double BrightnessOffset { get; init; }
    /// 6600 K is the screen as it is: nothing is warmed.
    internal bool Warms => Math.Abs(Temperature - 6600) >= 1;

    internal string Say => !Managed ? "Not used" : Pause.Active ? Pause.Say("")
        : PausedBy == "fullscreen-application" ? "Waits for the fullscreen program" : PausedBy != "" ? "Waits for a program you left out"
        : Warms ? $"{Temperature:0} K, {Brightness * 100:0}%" : $"{Brightness * 100:0}%";
}

/// AMB-23: how a light on the local network is known.
internal sealed record AmbientNetworkLight(string Kind, string Address, string Model, int Sections)
{
    internal static AmbientNetworkLight Parse(JsonNode n) => new(n.Text("kind") ?? "", n.Text("address") ?? "", n.Text("model") ?? "", (int)Math.Clamp(n.Whole("sections", 0), 0, 255));
}

/// AMB-22, AMB-28: what Pathweft's own engine tells of a light beyond its level. Vendor and Kind find it among Windows' Dynamic
/// Lighting devices; Held: the engine writes to it or will; Shared: it is the laptop's keyboard, which has Pathweft's own effects; Effects: it has effects of its own.
/// CanIdentify: null: an engine from before that was told. Dark: it is dark now, whatever for; null: not told.
/// AMB-62: Identity: another one says that another light is at its place now.
internal sealed record AmbientDevice(string Id, int Vendor, string Kind, bool Shared, bool Effects, JsonNode Effect, bool Online, string Error, AmbientNetworkLight Network, bool Held = false,
    int Leds = 0, AmbientLightInfo Info = null, bool? CanIdentify = null, bool? Dark = null, string Identity = null)
{
    /// What it can show by itself; null: not asked for, or not known before the light is opened.
    internal Thermals.LightEffectKind[] Kinds { get; init; }

    internal static AmbientDevice[] Parse(JsonNode of) => of is not JsonArray all ? null : [.. all.Where(d => d.Text("id") is { Length: > 0 }).Select(d => new AmbientDevice(
        d.Text("id"), (int)Math.Clamp(d.Whole("vendor", 0), 0, 0xFFFF), d.Text("kind") ?? "", d.Yes("shared"), d.Yes("effects"), d.At("effect"), d.Yes("online"), d.Text("error"),
        d.At("network") is JsonObject n ? AmbientNetworkLight.Parse(n) : null, d.Yes("held"),
        (int)Math.Clamp(d.Whole("leds", 0), 0, 100_000), AmbientLightInfo.Parse(d.At("info"), d.Text("about")),
        d.At("can_identify") == null ? null : d.Yes("can_identify"), d.At("dark") == null ? null : d.Yes("dark"), d.Text("identity")) { Kinds = AmbientEffects.KindsOf(d.At("kinds")) })];
}

/// AMB-44: what a light says of itself; an empty text where it says nothing.
internal sealed record AmbientLightInfo(string Maker, string Model, string Firmware, string Serial, string Connection, string About = null)
{
    internal static AmbientLightInfo Parse(JsonNode of, string about) => of is not JsonObject ? null
        : new(of.Text("maker") ?? "", of.Text("model") ?? "", of.Text("firmware") ?? "", of.Text("serial") ?? "", of.Text("connection") ?? "", about);
}

/// AMB-37: how the lights are doing. Mode: where the picture comes from; Rest: why they are dark; DisplayFactor: the share the display's
/// brightness leaves them, null when it could not be read.
internal sealed record AmbientStatus(string Mode, string Rest, string Source, bool Fullscreen, string FullscreenProgram, bool FullscreenProfile, double? Rate, long Sent, double? DisplayFactor,
    string DisplayError, string CaptureError, string LightsError, string LogError, bool Detecting, int DetectionPercent, bool KeepsPc, bool KeepsScreen)
{
    internal static AmbientStatus Parse(JsonNode root) => new(root.Text("mode") ?? "", root.Text("rest_reason") ?? "", root.At("source").Text("name") ?? "",
        root.Yes("fullscreen_active"), root.Text("fullscreen_executable") ?? "", root.Yes("fullscreen_profile"), root.Number("output_fps"), root.Whole("device_submissions", 0),
        root.Text("display_brightness_error") is { Length: > 0 } ? null : root.Number("display_brightness_factor"), root.Text("display_brightness_error") ?? "",
        root.Text("error") ?? "", root.Text("controller_error") ?? "", root.Text("diagnostic_error") ?? "", root.Yes("detecting"), (int)Math.Clamp(root.Number("detection_percent", 0), 0, 100),
        root.At("awake").Yes("system_required"), root.At("awake").Yes("display_required"))
    {
        SourceKind = root.At("source").Text("kind") ?? "", Finds = root.At("detecting") != null,
        DisplayCounts = root.Number("display_brightness_factor"), DisplayRead = root.At("display_brightness_valid") == null ? null : root.Yes("display_brightness_valid"),
    };

    /// Pathweft's own engine says here what the picture is from; its Mode is the way it is taken. The OpenRGB program says it in Mode.
    internal string SourceKind { get; init; }
    /// It can look for lights again.
    internal bool Finds { get; init; }
    /// The share that counts now, also while the brightness cannot be read; and whether it was ever read, null: not told.
    internal double? DisplayCounts { get; init; }
    internal bool? DisplayRead { get; init; }

    /// AMB-56: what the display's brightness does to the lights, and whether that is read now, was read last, or never.
    internal string DisplaySay
    {
        get
        {
            string dims = DisplayCounts is { } share ? $"Dims the lights to {share * 100:0.0}%" : null;
            if (DisplayError == "") return DisplayRead == false ? "Waits for the display to tell its brightness" : dims;
            return DisplayRead == false || dims == null ? "The display's brightness cannot be read, so it does not dim the lights: " + DisplayError
                : $"{dims}, as it was read last. It cannot be read now: {DisplayError}";
        }
    }

    /// Why the lights are dark, in words; null: they are not at rest.
    internal string RestSay => Rest switch
    {
        "" => null,
        "session-locked" => "the PC is locked",
        "power-suspended" => "the PC sleeps",
        "display-asleep" => "the display is off",
        "automatic-screensaver" => "the screen saver runs",
        "secure-desktop" => "Windows shows its secure screen",
        "monitor-disconnected" => "the display is not connected",
        "awaiting-user-input" => "nobody has touched the PC since it woke up",
        var other => other.Replace('-', ' '),
    };

    /// Where the colours come from.
    internal string Follows
    {
        get
        {
            string program = Source != "" ? Source : FullscreenProgram;
            return (SourceKind != "" ? SourceKind : Mode) switch
            {
                "fullscreen" => (program == "" ? "A fullscreen program" : program + ", fullscreen") + (FullscreenProfile ? ", with levels of its own" : ""),
                "maximized" => Source == "" ? "A maximised program" : Source + ", maximised",
                "wallpaper" => "The wallpaper",
                _ => null,
            };
        }
    }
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

internal sealed record AmbientState(long Revision, JsonObject Settings, JsonNode Layout, AmbientLevels Levels, AmbientScreen Screen, AmbientAwake Awake, AmbientDevice[] Devices = null, string Testing = null,
    AmbientStatus Status = null, string[] EffectProfiles = null)
{
    /// Everything the light program tells of itself, as it came.
    internal JsonNode StatusTold { get; init; }

    /// AMB-37: what the lights do now, in a few words.
    internal string Doing => Testing switch
    {
        "calibration" => "They show where each LED is",
        "standby" => "They show the standby effect",
        "identify" => "They light up to be found",
        _ when Screen.Lights.Active || !Settings.Yes("enabled", true) => LightsSay,
        _ when Status?.RestSay is { } why => "Dark: " + why,
        _ when Levels.All <= 0 => "Dark: all lights are at level 0",
        _ when Status?.Mode == "waiting" => "They wait for a picture",
        _ when Status?.Mode == "stopped" => "Stopped",
        _ => "On",
    };

    /// AMB-64: network lights of the settings whose key is not on this PC, by id.
    internal (string Id, AmbientNetworkLight Light)[] Unpaired => [.. (Root.At("unpaired") as JsonArray ?? []).Where(l => l.Text("id") is { Length: > 0 }).Select(l => (l.Text("id"), AmbientNetworkLight.Parse(l)))];

    /// The light program that said this.
    internal AmbientEndpoint At { get; init; }
    /// The answer itself, for the drafts. Only to be read.
    internal JsonNode Root { get; init; }

    /// The answer comes from Pathweft's own engine, not from the OpenRGB light program.
    internal bool Own => Devices != null;

    internal AmbientDevice Device(string id) => Devices?.FirstOrDefault(d => d.Id == id);

    /// It is not connected. A network light that is left alone is not asked, so that is not said of it.
    internal bool Away(AmbientLight light) => Device(light.Id) is { } device ? !device.Online && (device.Network == null || Follows(light.Id)) : !light.Online;

    /// AMB-22: switched on for Ambilight in the light map.
    internal bool Follows(string id) => (Layout as JsonArray)?.FirstOrDefault(l => l.Text("id") == id) is { } light && light.Yes("enabled", true);

    /// AMB-43: until when, and what is kept on.
    internal string AwakeSay => Awake.Say + (Awake.Mode == "off" || Status == null ? "" : Status.KeepsScreen ? ": the PC and the screen stay on" : Status.KeepsPc ? ": the PC stays on"
        : Awake.Mode == "automatic" ? ": no program needs it now" : "");

    /// The error in its place: it does not work as it says then.
    internal string AwakeTold => string.IsNullOrEmpty(Awake.Error) ? AwakeSay : Awake.Error;

    /// How many LEDs it has in the light map.
    internal int Leds(string id) => ((Layout as JsonArray)?.FirstOrDefault(l => l.Text("id") == id).At("regions") as JsonArray)?.Count ?? 0;

    internal static AmbientState Parse(JsonNode root) => new(root.Whole("revision", 0), root.At("settings") as JsonObject ?? [], root.At("layout") ?? new JsonArray(),
        AmbientLevels.Parse(root.At("intensity")), AmbientScreen.Parse(root.At("screen")), AmbientAwake.Parse(root.At("status").At("awake")), AmbientDevice.Parse(root.At("lights")), root.Text("test_mode"),
        AmbientStatus.Parse(root.At("status")), root.At("effect_profiles") is JsonArray names ? [.. names.OfType<JsonValue>().Select(n => n.TryGetValue(out string s) ? s : null).OfType<string>()] : null) { StatusTold = root.At("status")?.DeepClone(), Root = root };

    /// The lights show the screen's colours now.
    internal bool Lit => !Screen.Lights.Active && Settings.Yes("enabled", true) && Levels.All > 0;

    internal string LightsSay => Screen.Lights.Active ? Screen.Lights.Say("") : !Settings.Yes("enabled", true) ? "Off in Settings" : "On";

    internal static string When(DateTime t) => t.Date == DateTime.Today ? t.ToString("t") : t.Date == DateTime.Today.AddDays(1) ? "tomorrow " + t.ToString("t") : t.ToString("g");
}
