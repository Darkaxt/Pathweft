// AMB-36, AMB-44, AMB-45, AMB-47 (docs/AMBILIGHT-PARITY.md): what the Devices tab asks of a light program beyond AmbientClient's own
// requests, and the OpenRGB program's modes of its lights as Pathweft's effect dialog knows effects. After OfficeHardware.h and
// OfficeHardwarePanel.inc of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47, and OpenRGB's RGBControllerInterface.h.
using System.Globalization;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

/// The OpenRGB program's answer about its hardware. It is large, and is asked for only while the Devices tab is open.
/// Lights: those of the light map; Others: what else the program has found, which nothing sets.
internal sealed record AmbientHardware(bool Detecting, int Percent, string[] Profiles, AmbientOldLight[] Lights, AmbientOldLight[] Others)
{
    /// Null: the answer has no hardware in it.
    internal static AmbientHardware Parse(JsonNode snapshot)
    {
        if (snapshot.At("hardware") is not JsonObject of) return null;
        var mapped = (snapshot.At("layout") as JsonArray ?? []).Select(l => l.Text("id")).Where(id => id is { Length: > 0 }).ToHashSet();
        var all = (of.At("devices") as JsonArray ?? []).Select(d => (Mapped: d.Yes("mapped", true) && mapped.Contains(d.Text("id") ?? ""), Light: AmbientOldLight.Parse(d))).ToArray();
        return new(of.Yes("detecting"), (int)Math.Clamp(of.Number("detection_percent", 0), 0, 100), [.. (of.At("profiles") as JsonArray ?? []).OfType<JsonValue>().Select(p => p.TryGetValue(out string s) ? s : null).OfType<string>()],
            [.. all.Where(l => l.Mapped).Select(l => l.Light with { Mapped = true })], [.. all.Where(l => !l.Mapped).Select(l => l.Light with { Mapped = false })]);
    }
}

/// One light of the OpenRGB program. Own: it shows an effect of its own and not the screen; Shown: that effect as it was chosen;
/// Matrix: its LEDs stand in rows and columns, as keys do.
internal sealed record AmbientOldLight(string Id, string Identity, bool Own, AmbientLightInfo Info, string About, bool Matrix, string[] LedNames, string[] LedColours, JsonObject[] Modes, int Active, JsonObject Shown)
{
    internal bool Mapped { get; init; }
    /// The program's own name for it.
    internal string Name { get; init; } = "";
    /// As AmbientLight.Kind.
    internal string Kind { get; init; }
    internal AmbientZone[] Zones { get; init; } = [];
    /// The driver's options as it describes them, and their values.
    internal JsonNode Schema { get; init; }
    internal JsonNode Configuration { get; init; }
    /// The zone this is about, or -1 for the whole light.
    internal int Zone { get; init; } = -1;
    JsonObject[] Chosen { get; init; } = [];

    // RGBControllerInterface.h: MODE_FLAG_*, MODE_COLORS_*, ZONE_TYPE_MATRIX
    const long HasSpeed = 1 << 0, LeftRight = 1 << 1, UpDown = 1 << 2, LevelUpright = 1 << 3, HasBrightness = 1 << 4, PerLed = 1 << 5, Palette = 1 << 6, RandomColours = 1 << 7, ManualSave = 1 << 8, WholeOnly = 1 << 10, Diagonal = 1 << 11;
    const int ByLed = 1, ByPalette = 2, ByChance = 3, MatrixZone = 2;
    const string EachLed = ":leds";

    /// By the number the program gives a direction, two or four of them for each flag.
    static readonly string[] Ways = ["left", "right", "up", "down", "horizontal", "vertical", "up_left", "up_right", "down_left", "down_right"];

    internal static AmbientOldLight Parse(JsonNode of)
    {
        var leds = (of.At("leds") as JsonArray ?? []).ToArray();
        var modes = (of.At("modes") as JsonArray ?? []).OfType<JsonObject>().ToArray();
        bool own = of.Text("owner") == "hardware";
        // while the lights rest the light is in another mode; the choice says what comes back
        JsonObject[] picked = [.. (of.At("selection").At("modes") as JsonArray ?? []).OfType<JsonObject>()];
        var chosen = picked.FirstOrDefault(m => m.Whole("zone", -1) == -1);
        var zones = (of.At("zones") as JsonArray ?? []).Select(AmbientZone.Parse).ToArray();
        int active = (int)Math.Clamp(of.Whole("active_mode", -1), -1, int.MaxValue);
        return new(of.Text("id"), of.Text("identity") ?? "", own,
            new(of.Text("vendor") ?? "", of.Text("native_name") ?? "", of.Text("version") ?? "", of.Text("serial") ?? "", of.Text("location") ?? ""), of.Text("description") ?? "",
            (of.At("zones") as JsonArray ?? []).Any(z => z.Whole("type", 0) == MatrixZone), [.. leds.Select(l => l.Text("name") ?? "")], [.. leds.Select(l => Colour(l.Whole("color", 0)))],
            modes, active, !own || picked.Length > 0 && chosen == null ? null : chosen ?? modes.FirstOrDefault(m => m.Whole("index", -1) == active))
        {
            Name = of.Text("name") ?? "", Kind = of.Text("kind"), Zones = zones, Schema = of.At("schema"), Configuration = of.At("configuration"), Chosen = own ? picked : [],
        };
    }

    /// The zones that can have an effect of their own.
    internal AmbientZone[] ZonesWithEffects => [.. Zones.Where(z => z.Modes.Any(m => !Has(m, WholeOnly)))];

    /// One zone of it, to choose an effect for as for a whole light.
    internal AmbientOldLight Part(AmbientZone zone) => this with
    {
        Zone = zone.Index, Modes = [.. zone.Modes.Where(m => !Has(m, WholeOnly))], Active = zone.Active,
        LedNames = [.. LedNames.Skip(zone.First).Take(zone.Count)], LedColours = [.. LedColours.Skip(zone.First).Take(zone.Count)],
        Shown = !Own ? null : Chosen.FirstOrDefault(m => m.Whole("zone", -1) == zone.Index) ?? (Chosen.Length > 0 && Shown != null ? null : zone.Modes.FirstOrDefault(m => m.Whole("index", -1) == zone.Active)),
    };

    /// The program keeps a colour as blue, green, red from the highest byte down.
    static string Colour(long bgr) => $"{bgr & 0xFF:X2}{bgr >> 8 & 0xFF:X2}{bgr >> 16 & 0xFF:X2}";
    static long Colour(string rgb) => long.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long v) ? (v & 0xFF) << 16 | v & 0xFF00 | v >> 16 & 0xFF : 0;

    static bool Has(JsonNode mode, long flag) => (mode.Whole("flags", 0) & flag) != 0;
    static (long From, long To) Range(JsonNode mode, string of) => (mode.Whole(of + "_min", 0), mode.Whole(of + "_max", 0));

    /// How many values lie from one end to the other. Some lights count a speed as a time: there the lower end of the speed is the higher number.
    static int Span((long From, long To) range) => (int)Math.Min(Math.Abs(range.To - range.From), int.MaxValue - 1);

    /// Speed: step 1 is the light's slowest value, whichever way it counts.
    static long SpeedOf((long From, long To) range, int step) => range.From + (range.To < range.From ? -1 : 1) * Math.Clamp(step - 1L, 0, Span(range));
    static int StepOf((long From, long To) range, long speed) => 1 + (int)Math.Clamp(range.To < range.From ? range.From - speed : speed - range.From, 0, Span(range));

    /// Brightness keeps the light's own numbers; where they run the other way they are mirrored, so that more is brighter. Its own inverse.
    static long Mirrored((long From, long To) range, long level) => range.To < range.From ? Math.Clamp(range.From + range.To - level, range.To, range.From) : Math.Clamp(level, range.From, range.To);

    static string[] WaysOf(JsonNode mode) => [.. Ways.Where((_, i) => Has(mode, i < 2 ? LeftRight : i < 4 ? UpDown : i < 6 ? LevelUpright : Diagonal))];

    static string Number(JsonNode mode) => mode.Whole("index", -1).ToString(CultureInfo.InvariantCulture);

    /// A mode that takes a palette or random colours and also a colour for each LED is two effects here.
    internal LightEffectKind[] Kinds => [.. Modes.SelectMany(KindsOf)];

    IEnumerable<LightEffectKind> KindsOf(JsonObject mode)
    {
        string id = Number(mode), name = mode.Text("name") is { Length: > 0 } said ? said : "Effect " + id;
        bool each = Has(mode, PerLed) && LedNames.Length > 0, palette = Has(mode, Palette), random = Has(mode, RandomColours);
        var (least, most) = Range(mode, "colors");
        var (dimmest, brightest) = Range(mode, "brightness");
        int span = Has(mode, HasSpeed) ? Span(Range(mode, "speed")) : 0;
        bool level = Has(mode, HasBrightness) && dimmest != brightest;
        var ways = WaysOf(mode).Select(AmbientEffects.Direction).ToArray();
        var kind = new LightEffectKind(id, name, LightColours.None, Speed: span > 0, Directions: ways.Length == 0 ? null : ways, Speeds: span > 0 ? span + 1 : 0,
            Brightness: level ? (int)Math.Clamp(Math.Max(dimmest, brightest), 0, int.MaxValue) : 0, Dimmest: level ? (int)Math.Clamp(Math.Min(dimmest, brightest), 0, int.MaxValue) : 1);
        if (palette || random || !Has(mode, PerLed))
            yield return kind with
            {
                Colours = !palette || most <= 0 ? LightColours.None : most == 1 && least > 0 ? LightColours.One : least >= most ? LightColours.Exactly : LightColours.Several,
                Count = palette ? (int)Math.Clamp(most, 0, ushort.MaxValue) : 0, Least = (int)Math.Clamp(least, 0, ushort.MaxValue), // more cannot be sent
                Random = palette && random,
            };
        // "Direct" is OpenRGB's word for it
        if (each) yield return kind with { Id = id + EachLed, Leds = LedNames.Length, Name = name == "Direct" ? AmbientEffects.EachLed : palette || random ? name + ", a colour for each LED" : name };
    }

    JsonObject Mode(string kind) => Modes.FirstOrDefault(m => Number(m) == kind.Split(':')[0]);

    /// The name of the effect it shows, or null while it shows the screen.
    internal string ShownName => Shown == null ? Own && Zone < 0 && Chosen.Length > 0 ? "a different one in each zone" : null : Kinds.FirstOrDefault(k => k.Id == ShownKind)?.Name ?? Shown.Text("name");

    string ShownKind => Number(Shown) + (Shown.Whole("color_mode", 0) == ByLed ? EachLed : "");

    /// The effect it shows, as the dialog begins with it; null while it shows the screen.
    internal LightEffectChoice Now
    {
        get
        {
            if (Shown == null || Kinds.FirstOrDefault(k => k.Id == ShownKind) is not { } kind) return null;
            long way = Shown.Whole("direction", 0);
            string[] Read(string key) => [.. (Shown.At(key) as JsonArray ?? []).Select(c => Colour(long.TryParse(c?.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : 0L))];
            return new(kind.Id, kind.Speed ? StepOf(Range(Shown, "speed"), Shown.Whole("speed", 0)) : 0, way >= 0 && way < Ways.Length && kind.Directions != null ? Ways[way] : null, Read("colors"),
                kind.Random && Shown.Whole("color_mode", 0) == ByChance, false, kind.Brightness > 0 ? (int)Mirrored(Range(Shown, "brightness"), Shown.Whole("brightness", 0)) : 0,
                kind.Leds > 0 ? Read("led_colors") is { Length: > 0 } own ? own : LedColours : null);
        }
    }

    /// The mode as the program takes it: its own description with what was chosen in it.
    internal JsonObject Write(LightEffectChoice choice)
    {
        if (Mode(choice.Type) is not { } known) throw new InvalidOperationException("The light does not have this effect any more.");
        var mode = (JsonObject)known.DeepClone();
        if (Has(mode, HasSpeed)) mode["speed"] = SpeedOf(Range(mode, "speed"), choice.Speed);
        if (Has(mode, HasBrightness) && Range(mode, "brightness") is var levels && levels.From != levels.To) mode["brightness"] = Mirrored(levels, choice.Brightness);
        if (WaysOf(mode) is { Length: > 0 } ways) mode["direction"] = Array.IndexOf(Ways, ways.Contains(choice.Direction) ? choice.Direction : ways[0]);
        if (choice.Type.EndsWith(EachLed, StringComparison.Ordinal))
        {
            mode["color_mode"] = ByLed;
            mode["led_colors"] = List(choice.Leds ?? LedColours);
        }
        else if (Has(mode, RandomColours) && (choice.Random || !Has(mode, Palette))) mode["color_mode"] = ByChance;
        else if (Has(mode, Palette))
        {
            mode["color_mode"] = ByPalette;
            mode["colors"] = List(choice.Colours ?? []);
        }
        return mode;
    }

    static JsonArray List(string[] colours) => new([.. colours.Select(c => (JsonNode)Colour(c))]);

    /// The mode it is in, where that one is written into the light's memory only when it is told to; otherwise null.
    internal JsonObject Keepable => Own && Zone < 0 && Shown != null && Modes.FirstOrDefault(m => m.Whole("index", -1) == Active) is { } mode && Has(mode, ManualSave) && Number(mode) == Number(Shown) ? mode : null;
}

/// Something is not as it was when a change was chosen, so the change was not made. Now: the light as it is; Options: those that are
/// different, all of them, with the values they have; Again: the same change can be made on what is there now.
internal sealed class AmbientChangedException(string message, AmbientOldLight now, (string Key, JsonNode Value)[] options = null, bool again = true) : InvalidOperationException(message)
{
    internal AmbientOldLight Now => now;
    internal (string Key, JsonNode Value)[] Options => options ?? [];
    internal bool Again => again;
}

/// The Devices tab's requests.
internal static class AmbientHardwareRequests
{
    /// Null: the program tells nothing of its hardware.
    internal static async Task<AmbientHardware> HardwareAsync(this AmbientClient client)
    {
        var (root, at) = await client.LookAsync(new() { ["command"] = "snapshot", ["hardware"] = true }).ConfigureAwait(false);
        if (root == null) throw new InvalidOperationException(AmbientClient.NotAnswering);
        var hardware = AmbientHardware.Parse(root);
        if (hardware != null) AmbientClient.RememberSigns(at, hardware);
        return hardware;
    }

    /// Looks for the lights again, with either program.
    internal static Task RescanAsync(this AmbientClient client) => SendAsync(client, new() { ["command"] = "hardware", ["action"] = "rescan" });

    /// AMB-62: the same light as it is now; another one in its place is refused.
    internal static async Task<AmbientOldLight> ThereAsync(this AmbientClient client, AmbientOldLight light)
    {
        var all = await client.HardwareAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(AmbientClient.NotAnswering);
        var there = all.Lights.Concat(all.Others).FirstOrDefault(l => l.Id == light.Id) ?? throw new InvalidOperationException("The light is not there any more. Nothing was changed.");
        return there.Identity == light.Identity ? there : throw new AmbientChangedException("Another light is there now than the one this was chosen for. Nothing was changed.", there);
    }

    /// The OpenRGB program makes a file of a profile's name, and Windows does not tell such names apart by capital letters.
    internal static StringComparer Alike(bool own) => own ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// AMB-62: saves what the lights show. replace: in place of the profile that was there when this was chosen, else as a new one. Where that
    /// is not so any more it is said, and nothing is saved.
    internal static async Task SaveProfileAsync(this AmbientClient client, string name, bool replace)
    {
        var state = await client.StateAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(AmbientClient.NotAnswering);
        string[] now = state.Own ? state.EffectProfiles : (await client.HardwareAsync().ConfigureAwait(false))?.Profiles;
        if ((now?.Contains(name, replace ? StringComparer.Ordinal : Alike(state.Own)) == true) != replace)
            throw new InvalidOperationException(replace ? $"The profile {name} is not there any more. Nothing was saved." : $"There is a profile {name} already. Nothing was saved.");
        await client.ProfileAsync("save", name, state.Own ? replace : null).ConfigureAwait(false); // Pathweft's engine looks once more
    }

    /// what: save, load or remove; the OpenRGB program has no remove.
    /// replace, for Pathweft's engine: a save only takes a profile that is there (true) or a new name (false).
    internal static Task ProfileAsync(this AmbientClient client, string what, string name, bool? replace = null)
    {
        var request = new JsonObject { ["command"] = "hardware", ["action"] = "profile_" + what, ["name"] = name };
        if (replace is { } only) request["replace"] = only;
        return SendAsync(client, request);
    }

    /// AMB-22, AMB-47: a profile of Pathweft's own engine. The lights it takes are let go of by Pathweft's own effects first.
    internal static async Task LoadProfileAsync(this AmbientClient client, string name)
    {
        var would = await client.AskAsync(new() { ["command"] = "hardware", ["action"] = "profile_load", ["name"] = name, ["check"] = true }).ConfigureAwait(false);
        if (would == null || await client.StateAsync().ConfigureAwait(false) is not { } state) throw new InvalidOperationException(AmbientClient.NotAnswering);
        if (would.At("lights") is not JsonArray lights) throw new InvalidOperationException("The light engine did not say which lights the profile takes. Nothing was changed.");
        await AmbientOwner.TakeAsync(state, lights.Select(l => l?.ToString())).ConfigureAwait(false);
        await client.ProfileAsync("load", name).ConfigureAwait(false);
    }

    /// AMB-36: an effect of its own for a light of the OpenRGB program, which then no longer follows the screen.
    internal static Task ShowOldAsync(this AmbientClient client, AmbientOldLight light, LightEffectChoice choice)
    {
        var request = For(light, "mode");
        request["mode"] = light.Write(choice);
        return SendAsync(client, request);
    }

    /// Gives a light of the OpenRGB program back to the screen.
    internal static Task GiveBackAsync(this AmbientClient client, AmbientOldLight light) => SendAsync(client, For(light, "ambience"));

    /// Writes the effect it shows into the light's own memory.
    internal static Task KeepAsync(this AmbientClient client, AmbientOldLight light)
    {
        var mode = light.Keepable ?? throw new InvalidOperationException("The light keeps this effect by itself or not at all.");
        var request = For(light, "save_mode");
        (request["mode"], request["name"]) = (mode["index"].DeepClone(), mode["name"].DeepClone());
        return SendAsync(client, request);
    }

    internal static JsonObject For(AmbientOldLight light, string action) => new() { ["command"] = "hardware", ["action"] = action, ["device"] = light.Id, ["identity"] = light.Identity };

    internal static async Task SendAsync(AmbientClient client, JsonObject request)
    {
        if (await client.AskAsync(request).ConfigureAwait(false) == null) throw new InvalidOperationException(AmbientClient.NotAnswering);
    }

    /// AMB-44: whether a group of a light's LEDs follows the screen, as EnableLightAsync does it for the whole light.
    internal static async Task EnableGroupAsync(this AmbientClient client, string light, string group, bool on)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (await client.StateAsync().ConfigureAwait(false) is not { } state) throw new InvalidOperationException(AmbientClient.NotAnswering);
            var layout = state.Layout.DeepClone() as JsonArray;
            var groups = layout?.FirstOrDefault(l => l.Text("id") == light).At("groups") as JsonArray;
            if (groups?.FirstOrDefault(g => g.At("id")?.ToString() == group) is not JsonObject of) throw new InvalidOperationException("This group is not in the light map.");
            of["enabled"] = on;
            try { await AmbientClient.For(state.At).SaveMapAsync(state.Layout, layout).ConfigureAwait(false); return; }
            catch (InvalidOperationException error) when (error.Message.Contains("changed elsewhere", StringComparison.Ordinal))
            {
                if (attempt > 0) throw new InvalidOperationException("The light map is being changed elsewhere. Try again in a moment.", error);
            }
        }
    }
}
