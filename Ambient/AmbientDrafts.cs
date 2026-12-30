// AMB-52, AMB-62 (docs/AMBILIGHT-PARITY.md, "Drafts"): the two drafts of the lights, one for the light map with the output settings and
// one for the warm screen. The page, its tabs and Settings show the same ones. Used on the window's thread only.
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

internal sealed class AmbientDrafts
{
    const string Unreadable = "The light map could not be read.";
    const string Successor = "Another light program runs now than the one these changes were made for. Discard them to see what it has.";

    internal static AmbientDrafts Shared { get; } = new();
#if DEBUG
    /// The pages keep the same drafts, without anything in them.
    internal static void RenewForVerification()
    {
        Shared.Output.Discard(); Shared.Screen.Discard(); Shared.Map.Discard();
        (Shared.source, Shared.taken, Shared.revision, Shared.screenRevision) = (null, false, 0, 0);
        Shared.Tell();
    }
#endif

    internal AmbientMap Map { get; } = new();
    internal AmbientValues Output { get; } = new();
    internal AmbientValues Screen { get; } = new();

    AmbientEndpoint source; // the light program they were read from; a draft stays with it
    bool taken; // another one answers now
    long revision, screenRevision; // the newest that were read: an answer that took longer is older

    AmbientDrafts() => Map.Edited += Tell;

    /// Something is to be shown anew.
    internal event Action Edited;
    void Tell() => Edited?.Invoke();

    internal bool LightsChanged => Map.Changed || Output.Changed;
    internal bool ScreenChanged => Screen.Changed;
    internal bool Changed => LightsChanged || ScreenChanged;
    /// Goes up with each change made here, not with what the light program tells.
    internal int Edits => Map.Edits + Output.Edits + Screen.Edits;
    internal bool Saving { get; private set; }
    /// Goes up with each save: what was asked for before one says nothing about what is there after it.
    internal int Saves { get; private set; }
    internal bool IsOf(AmbientEndpoint at) => source == null || source == at;
    /// What the light program told could not be understood.
    internal string Unread { get; private set; }
    /// The light program answers. Without that nothing can be saved.
    internal bool Answers { get; private set; } = true;
    /// A page has asked for the state and got none.
    internal void Lost() { if (Answers) { Answers = false; Tell(); } }

    /// Sunrise by the place needs the place.
    internal string ScreenWrong => !ScreenChanged || Screen.Now.Yes("IsManualSunriseSunsetEnabled", true) || Screen.Now.At("Location") is { } place && place.Number("Latitude") != null && place.Number("Longitude") != null
        ? null : "Enter the latitude and longitude of your place, or keep sunrise and sunset at fixed times.";

    /// The state as it would be with both drafts saved, for the rows that edit them. What counts at once stays as it is.
    internal AmbientState Over(AmbientState state)
    {
        if (state == null || source == null) return state;
        var settings = Output.Now;
        if (state.Settings.At("enabled") is { } on && !JsonNode.DeepEquals(on, settings.At("enabled")))
        {
            settings = (JsonObject)settings.DeepClone();
            settings["enabled"] = on.DeepClone();
        }
        return state with
        {
            Settings = settings, Screen = state.Screen with { Settings = Screen.Now },
            Levels = state.Levels with { Fullscreen = settings.Number("fullscreen_intensity") ?? state.Levels.Fullscreen },
        };
    }

    /// Why the draft cannot be saved, or null.
    internal string LightsHeld => !LightsChanged ? null : taken ? Successor : Held([.. Map.Elsewhere, .. Output.Elsewhere.Select(Name)]);
    internal string ScreenHeld => !ScreenChanged ? null : taken ? Successor : Held([.. Screen.Elsewhere.Select(Name)]);
    /// It can be saved over what was changed elsewhere, when that is wanted.
    internal bool CanInsist => !taken;
    /// Undo cannot bring everything back.
    internal bool LosesLights => LightsHeld != null || Output.Changed;

    static string Held(string[] names) => names.Length == 0 ? null
        : $"Changed elsewhere too: {string.Join(", ", names.Distinct().Take(4))}{(names.Length > 4 ? $" and {names.Length - 4} more" : "")}. Discard your changes, or save them all the same.";

    /// A setting as its row in Settings calls it.
    static string Name(string key)
    {
        string[] parts = key.Split('/');
        if (parts[0] == "fullscreen_profiles" && parts.Length > 1) return "the levels in " + parts[1];
        if (parts.Length > 1 && parts[0] is "DayConfiguration" or "NightConfiguration") return (parts[0][0] == 'D' ? "Day" : "Night") + (parts[1] == "Temperature" ? " colour temperature" : " brightness");
        if (Names.TryGetValue(parts[^1], out string said) || Names.TryGetValue(parts[0], out said)) return said;
        return parts[0].EndsWith("HotKey", StringComparison.Ordinal) ? "a shortcut" : key;
    }

    static readonly Dictionary<string, string> Names = new()
    {
        ["enabled"] = "Lights follow the screen", ["strategy"] = "Colour of a light", ["depth"] = "Depth of the band", ["adaptive_min"] = "Thinnest band", ["adaptive_max"] = "Deepest band",
        ["saturation"] = "Colour strength", ["brightness"] = "Brightness", ["min_luminance"] = "Never darker than", ["blur"] = "Blur the picture", ["black_bar_detect"] = "Leave out black bars around a film",
        ["fps"] = "Updates per second", ["smoothing_mode"] = "How changes are smoothed", ["smoothing_ms"] = "Smooth changes", ["ema_alpha"] = "Share of the new picture", ["scene_cut"] = "Change at once from a step of",
        ["standby"] = "Standby effect", ["standby_brightness"] = "Brightness of the standby effect", ["effect_center_x"] = "Middle of the standby effect", ["effect_center_y"] = "Middle of the standby effect",
        ["follow_display_brightness"] = "Dim with the display", ["fullscreen_profiles"] = "Levels in fullscreen programs", ["monitor"] = "Screen", ["fullscreen_intensity"] = "Level in fullscreen programs",
        ["IsManualSunriseSunsetEnabled"] = "Sunrise and sunset at fixed times", ["ManualSunriseTime"] = "Sunrise", ["ManualSunsetTime"] = "Sunset", ["Location"] = "Latitude and longitude",
        ["ConfigurationTransitionDuration"] = "Length of the change", ["ConfigurationTransitionOffset"] = "Part of the change by daylight", ["ConfigurationSmoothingMaxDuration"] = "Longest smooth change",
        ["IsConfigurationSmoothingEnabled"] = "Smooth changes", ["IsPauseWhenFullScreenEnabled"] = "Pause in fullscreen programs", ["IsApplicationWhitelistEnabled"] = "Pause for chosen programs",
        ["WhitelistedApplications"] = "Programs the warm screen pauses for", ["IsDefaultToDayConfigurationEnabled"] = "Day colours while paused", ["IsGammaPollingEnabled"] = "Set again when another program changes the screen's colours",
    };

    /// False: another light program answers than the one the draft was made for.
    internal bool Load(AmbientState state) => Load(state.Root, state.At);

    internal bool Load(JsonNode root, AmbientEndpoint at)
    {
        if (!Answers) { Answers = true; Tell(); }
        if (Saving) return true;
        long read = root.Whole("revision", 0), readScreen = root.At("screen").Whole("revision", 0);
        if (at == source && !taken && (read < revision || readScreen < screenRevision)) return true;
        if (Changed && source != null && at != source)
        {
            if (!taken) { taken = true; Tell(); }
            return false;
        }
        var before = (LightsHeld, ScreenHeld);
        if (at != source) Map.Forget();
        (source, taken) = (at, false);
        try { Take(root); }
        catch (InvalidOperationException) { return false; }
        finally { if (before != (LightsHeld, ScreenHeld)) Tell(); } // what kept a draft from being saved has come or gone
        return true;
    }

    void Take(JsonNode root)
    {
        try { Map.Load(root); Unread = null; }
        catch (Exception error) when (error is InvalidOperationException or FormatException or ArgumentOutOfRangeException or InvalidCastException or NullReferenceException)
        {
            Unread = Unreadable;
            throw new InvalidOperationException(Unreadable, error);
        }
        Output.Load(root.At("settings") as JsonObject ?? []);
        Screen.Load(root.At("screen").At("settings") as JsonObject ?? []);
        (revision, screenRevision) = (root.Whole("revision", 0), root.At("screen").Whole("revision", 0));
    }

    internal void ChangeOutput(Action<JsonObject> what) { Output.Change(what); Tell(); }
    internal void ChangeOutput(string key, JsonNode value) => ChangeOutput(all => all[key] = value?.DeepClone());
    internal void ChangeScreen(Action<JsonObject> what) { Screen.Change(what); Tell(); }

    internal void DiscardLights()
    {
        bool lost = LightsHeld != null;
        Output.Discard();
        Map.Discard(keep: !lost);
        Tell();
    }

    internal void DiscardScreen() { Screen.Discard(); Tell(); }

    /// The light map and the output settings in one request. insist: also over what was changed elsewhere.
    internal Task SaveLightsAsync(bool insist = false) => SaveAsync(insist, () => LightsChanged, () => LightsHeld, () => { Map.Insist(); Output.Insist(); }, async (client, root, at) =>
    {
        var state = AmbientState.Parse(root) with { At = at };
        bool map = Map.Changed;
        var (settings, layout) = (Output.Send(), map ? Map.Send() : root.At("layout")?.DeepClone() as JsonArray ?? []);
        // Pathweft's own effects let go of a light before it follows the screen
        await AmbientOwner.TakeAsync(state, layout.Where(l => l.Yes("enabled", true)).Select(l => l.Text("id")).Where(id => !state.Follows(id)));
        var saved = await client.AskAsync(new() { ["command"] = "save", ["revision"] = state.Revision, ["settings"] = settings.DeepClone(), ["layout"] = layout }) ?? throw new InvalidOperationException(AmbientClient.NotAnswering);
        Output.Accept(settings);
        if (map) Map.Accept(saved);
        return saved.At("settings") == null ? null : saved;
    });

    internal Task SaveScreenAsync(bool insist = false) => SaveAsync(insist, () => ScreenChanged, () => ScreenHeld, Screen.Insist, async (client, root, at) =>
    {
        var settings = Screen.Send();
        _ = await client.AskAsync(new() { ["command"] = "screen", ["action"] = "save", ["revision"] = root.At("screen").Whole("revision", 0), ["settings"] = settings.DeepClone() }) ?? throw new InvalidOperationException(AmbientClient.NotAnswering);
        Screen.Accept(settings);
        return null;
    });

    /// Read, compared and written with one and the same light program; a level moved in between only makes it look again.
    async Task SaveAsync(bool insist, Func<bool> changed, Func<string> held, Action over, Func<AmbientClient, JsonNode, AmbientEndpoint, Task<JsonNode>> write)
    {
        if (Saving || !changed()) return;
        var client = AmbientClient.For(source);
        (Saving, Saves) = (true, Saves + 1);
        Tell();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                var (root, at) = await client.LookAsync(new() { ["command"] = "snapshot" });
                if (root == null) throw new InvalidOperationException(AmbientClient.NotAnswering);
                if (taken || source != null && at != source) { taken = true; throw new InvalidOperationException(Successor); }
                Take(root);
                if (insist) over();
                if (held() is { } why) throw new InvalidOperationException(why);
                try
                {
                    if (await write(client, root, at) is { } now) Take(now);
                    return;
                }
                catch (InvalidOperationException error) when (attempt < 3 && error.Message.Contains("changed in another", StringComparison.OrdinalIgnoreCase)) { }
            }
        }
        finally { (Saving, Saves) = (false, Saves + 1); Tell(); }
    }
}
