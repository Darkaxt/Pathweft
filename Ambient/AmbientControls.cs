// AMB-63 (docs/AMBILIGHT-PARITY.md): everything about the lights, the warm screen and keep awake that has a name and a value, for the command line,
// the automations and the agents' tools. Each goes the way the page goes, to the light program whose state was read.
using System.Globalization;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

/// Value: as it is now, or Nothing where there is none to read. Takes: what it can be set to, in words. Plan: what a value would do; one it
/// does not take throws ArgumentException, and nothing has happened then.
internal sealed record AmbientControl(string Name, string Label, string Value, string Takes, Func<string, Func<Task>> Plan)
{
    internal const string Nothing = "-";
    /// The same with the light's name in place of its id.
    internal string Alias { get; init; }
    /// The values, where they are a list.
    internal string[] Choices { get; init; }
    /// Says where the user lives: not told to agents.
    internal bool Private { get; init; }
}

internal static partial class AmbientControls
{
    const string OnOff = "on, off";
    internal const string Running = "running";

    /// The light program's state, and what the OpenRGB program tells of its hardware, where its profiles and effects are.
    internal static async Task<AmbientControl[]> ReadAsync()
    {
        var state = await AmbientClient.Shared.StateAsync().ConfigureAwait(false);
        return All(state, state is { Own: false } ? await AmbientClient.For(state.At).HardwareAsync().ConfigureAwait(false) : null);
    }

    /// Without a light program there is only its start.
    internal static AmbientControl[] All(AmbientState state, AmbientHardware hardware = null)
    {
        AmbientControl running = Of(Running, "The lights' program", state != null ? "on" : "off", ("on", StartAsync), ("off", () => AmbientEnd.EndAsync()));
        if (state == null) return [running];
        var client = AmbientClient.For(state.At);
        var doing = new AmbientControl("doing", "What the lights do now", state.Doing, "", _ => throw new ArgumentException("doing can only be read."));
        return [running, doing, .. Lights(client, state, hardware), .. EachLight(client, state, hardware), .. Output(client, state), .. Screen(client, state), .. Awake(client, state)];
    }

    /// By its name, or with the name of a light in place of its id.
    internal static AmbientControl Find(AmbientControl[] all, string name)
    {
        name = name.Trim();
        if (all.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
        var named = all.Where(c => name.Equals(c.Alias, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (named.Length == 1) return named[0];
        if (named.Length > 1) throw new ArgumentException($"More than one light is named so. Use one of: {string.Join(", ", named.Select(c => c.Name))}");
        if (all.Length == 1) throw new InvalidOperationException(AmbientEnd.Is ? AmbientEnd.Said : AmbientClient.NotRunning);
        throw new ArgumentException($"Unknown name \"{name}\". It is one of: {string.Join(", ", all.Select(c => c.Name))}");
    }

    /// What stands in the way of the lights, and only that: switched off in Settings, paused, or all at level 0.
    internal static async Task LightAsync(AmbientClient client, AmbientState state, int level = 100)
    {
        if (!state.Settings.Yes("enabled", true)) await client.SaveOutputAsync("enabled", true).ConfigureAwait(false);
        if (state.Screen.Lights.Active) await client.PauseAsync("lighting", "enable").ConfigureAwait(false);
        if (state.Levels.All <= 0) await client.LevelAsync(null, level).ConfigureAwait(false);
    }

    static async Task StartAsync()
    {
        await AmbientEnd.StartAsync().ConfigureAwait(false);
        if (await AmbientClient.Shared.StateAsync().ConfigureAwait(false) == null) throw new InvalidOperationException("Pathweft does not have the lights. Give them to it on the page Ambient lights first.");
    }

    // ---- values

    static AmbientControl Of(string name, string label, string value, params (string Value, Func<Task> Set)[] choices)
        => new(name, label, value ?? AmbientControl.Nothing, string.Join(", ", choices.Select(c => c.Value)), text => Known(choices, text)?.Set ?? throw Takes(name, choices.Select(c => c.Value)))
        { Choices = [.. choices.Select(c => c.Value)] };

    static (string Value, Func<Task> Set)? Known((string Value, Func<Task> Set)[] choices, string text)
        => choices.Where(c => c.Value.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)).Select(c => ((string, Func<Task>)?)c).FirstOrDefault();

    static ArgumentException Takes(string name, IEnumerable<string> values) => new($"{name} takes: {(string.Join(", ", values) is { Length: > 0 } all ? all : "nothing yet, there is none")}");

    static AmbientControl Flag(string name, string label, bool now, Func<bool, Task> set) => Of(name, label, now ? "on" : "off", ("on", () => set(true)), ("off", () => set(false)));

    static AmbientControl Number(string name, string label, double now, double least, double most, bool whole, Func<double, Task> set, string unit = "")
    {
        string takes = $"{Say(least)} to {Say(most)}{unit}";
        return new(name, label, Say(now), takes, text => Amount(text, least, most, whole) is { } n ? () => set(n) : throw new ArgumentException($"{name} takes: {takes}"));
    }

    static string Say(double n) => n.ToString("0.####", CultureInfo.InvariantCulture);

    static double? Amount(string text, double least, double most, bool whole)
        => double.TryParse(text.Trim().TrimEnd('%'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) && n >= least && n <= most && (!whole || n == Math.Floor(n)) ? n : null;

    internal const string Moment = "yyyy-MM-dd HH:mm";
    static string At(DateTime t) => t.ToString(Moment, CultureInfo.InvariantCulture);

    /// On, off until it is switched on again, until sunrise, or for one of the page's lengths.
    static AmbientControl Pause(string name, string label, AmbientPause pause, bool on, Func<Task> turnOn, Func<string, int, Task> turnOff)
    {
        Func<Task> off = () => turnOff("forever", 0);
        (string, Func<Task>)[] choices = [("on", turnOn), ("off", off), ("toggle", on ? off : turnOn), ("sunrise", () => turnOff("sunrise", 0)),
            .. AmbientPage.PauseMinutes.Select(m => (m.ToString(CultureInfo.InvariantCulture), (Func<Task>)(() => turnOff("duration", m))))];
        return Of(name, label, pause.Sunrise ? "sunrise" : pause is { Active: true, Until: { } t } ? "off until " + At(t) : on ? "on" : "off", choices) with
            { Takes = "on, off, toggle, sunrise (off until then), or off for so many minutes: " + string.Join(", ", AmbientPage.PauseMinutes) };
    }

    // ---- the lights together

    static IEnumerable<AmbientControl> Lights(AmbientClient client, AmbientState state, AmbientHardware hardware)
    {
        yield return Pause("lights", "Ambient lights", state.Screen.Lights, state.Lit, () => LightAsync(client, state), (mode, minutes) => client.PauseAsync("lighting", mode, minutes));
        yield return Number("level", "Level of all lights", Math.Round(state.Levels.All), 0, 100, true, n => client.LevelAsync(null, (int)n));
        yield return Of("ready_made", "Ready-made values for colours and smoothing", null, [.. AmbientSettings.ReadyMadeNames.Select(n => (n, (Func<Task>)(() => client.SaveOutputAsync(o =>
        {
            foreach (var (key, value) in AmbientSettings.ReadyMadeValues(n).ToArray()) o[key] = value?.DeepClone();
        }))))]);
        string[] profiles = state.Own ? state.EffectProfiles ?? [] : hardware?.Profiles ?? [];
        yield return Of("profile", "Profile of the lights' own effects", null, [.. profiles.Select(p => (p, (Func<Task>)(() => state.Own ? client.LoadProfileAsync(p) : client.ProfileAsync("load", p))))]);
        yield return Of("look_again", "Look again for the lights or the picture", null, ("lights", () => client.RescanAsync()), ("picture", client.RecoverAsync));
        (string, Func<Task>) Found(string id, string device) => (id, async () =>
        {
            await client.IdentifyAsync(device).ConfigureAwait(false);
            if (!state.Own) await Task.Delay(TimeSpan.FromSeconds(2.2)).ConfigureAwait(false); // the OpenRGB program ends it with the connection
        });
        yield return Of("identify", "Light up to be found", null, [Found("all", null), .. state.Levels.Lights.Where(l => l.Online).Select(l => Found(l.Id, l.Id))]);
    }

    // ---- one light

    static IEnumerable<AmbientControl> EachLight(AmbientClient client, AmbientState state, AmbientHardware hardware)
    {
        foreach (var light in state.Levels.Lights)
        {
            string id = light.Id, called = light.Name + (light.Online ? "" : " (not connected)");
            var old = hardware?.Lights.FirstOrDefault(l => l.Id == id);
            AmbientControl Named(string what, AmbientControl control) => control with { Alias = $"{what}.{light.Name}" };
            yield return Named("level", Number("level." + id, called + ": level", Math.Round(light.Level), 0, 100, true, n => client.LevelAsync(id, (int)n)));
            string night = "night_level." + id;
            yield return Named("night_level", new(night, called + ": level at night", light.Night is { } n ? Say(Math.Round(n)) : "screen", "0 to 100, or screen to follow the warm screen", text =>
                text.Trim().Equals("screen", StringComparison.OrdinalIgnoreCase) ? () => client.NightLevelAsync(id, null)
                : Amount(text, 0, 100, true) is { } level ? () => client.NightLevelAsync(id, (int)level) : throw new ArgumentException($"{night} takes: 0 to 100, screen")));
            var place = (state.Layout as JsonArray)?.FirstOrDefault(l => l.Text("id") == id);
            if (place != null)
                yield return Named("follows", Flag("follows." + id, called + ": follows the screen", state.Follows(id) && old is not { Own: true }, async on =>
                {
                    await client.EnableLightAsync(id, on).ConfigureAwait(false);
                    if (on && old is { Own: true }) await client.GiveBackAsync(old).ConfigureAwait(false);
                }));
            foreach (var group in place.At("groups") as JsonArray ?? [])
                if (group.At("id")?.ToString() is { Length: > 0 } part)
                    yield return Flag($"follows.{id}.{part}", $"{called}, {group.Text("name")}: follows the screen", group.Yes("enabled", true), on => client.EnableGroupAsync(id, part, on))
                        with { Alias = $"follows.{light.Name}.{group.Text("name")}" };
            if (state.Device(id) is { Effects: true } device) yield return Named("effect", OwnEffect(client, state, device, called));
            else if (old != null) foreach (var one in OldEffects(client, old, light.Name, called)) yield return one;
        }
        foreach (var light in hardware?.Others ?? []) // not in the light map
            foreach (var one in OldEffects(client, light, light.Name, light.Name)) yield return one;
    }

    /// Of the whole light and of each zone that can have one.
    static IEnumerable<AmbientControl> OldEffects(AmbientClient client, AmbientOldLight light, string name, string called)
    {
        if (light.Kinds.Length > 0) yield return OldEffect(client, light, "effect." + light.Id, called) with { Alias = "effect." + name };
        foreach (var zone in light.ZonesWithEffects)
            yield return OldEffect(client, light.Part(zone), $"effect.{light.Id}.{zone.Index}", $"{called}, {zone.Name}") with { Alias = $"effect.{name}.{zone.Name}" };
    }

    const string EffectTakes = "the name of an effect it has, with colours if it takes them: Name: FF0000, 00FF00";

    static AmbientControl OwnEffect(AmbientClient client, AmbientState state, AmbientDevice device, string called) => new("effect." + device.Id, called + ": effect of its own",
        state.Follows(device.Id) ? AmbientControl.Nothing : device.Effect.Text("id") ?? AmbientControl.Nothing, EffectTakes, text =>
        {
            NotEmpty("effect." + device.Id, text);
            return async () =>
            {
                // the light is opened for this, which takes a moment
                var now = await AmbientDevicesTab.UntilAsync(client, device.Id, e => e.Kinds != null).ConfigureAwait(false);
                if (now.Kinds is not { Length: > 0 } kinds) throw new InvalidOperationException(now.Error is { Length: > 0 } why ? AmbientClient.Sentence(why) : "The light does not answer.");
                var choice = Choose(kinds, AmbientEffects.Choice(now.Chosen), text);
                var fresh = await client.StateAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(AmbientClient.NotAnswering);
                await AmbientOwner.TakeAsync(fresh, [device.Id]).ConfigureAwait(false); // AMB-22: one writer
                await client.EffectsAsync(device.Id, AmbientEffects.Write(choice), fresh.Device(device.Id)?.Identity).ConfigureAwait(false);
                bool dark = !fresh.Lit || fresh.Status?.RestSay != null; // it is kept then, and shown when they come back
                var after = await AmbientDevicesTab.UntilAsync(client, device.Id, e => !e.Busy || dark).ConfigureAwait(false);
                if (after.Error is { Length: > 0 } error) throw new InvalidOperationException(AmbientClient.Sentence(error));
                if (after.Busy && !dark) throw new InvalidOperationException("The light has not taken the effect yet.");
            };
        });

    static AmbientControl OldEffect(AmbientClient client, AmbientOldLight light, string name, string called) => new(name, called + ": effect of its own",
        light.ShownName ?? AmbientControl.Nothing, EffectTakes + ". It has: " + string.Join(", ", ByName(light.Kinds).Select(k => k.Name)), text =>
        {
            NotEmpty(name, text);
            var choice = Choose(light.Kinds, light.Now, text);
            return () => client.ShowOldAsync(light, choice);
        });

    static void NotEmpty(string name, string text) { if (text.Trim().Length == 0) throw new ArgumentException($"{name} takes: {EffectTakes}"); }

    /// A colour for each LED is chosen by eye on the page, and kept there in a profile, which has a name.
    static IEnumerable<LightEffectKind> ByName(LightEffectKind[] kinds) => kinds.Where(k => k.Leds == 0);

    /// As the page's dialog begins with an effect: the last choice of the same one, else a middle speed, full brightness, and random colours where it has them.
    internal static LightEffectChoice Choose(LightEffectKind[] kinds, LightEffectChoice now, string text)
    {
        LightEffectKind Kind(string name) => ByName(kinds).FirstOrDefault(k => k.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) || k.Id.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        string[] colours = [];
        var kind = Kind(text);
        if (kind == null && text.LastIndexOf(':') is > 0 and var at && (kind = Kind(text[..at])) != null)
        {
            colours = [.. text[(at + 1)..].Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(c => c.TrimStart('#').ToUpperInvariant())];
            if (colours.Length == 0 || colours.Any(c => c.Length != 6 || !c.All(char.IsAsciiHexDigit))) throw new ArgumentException("A colour is six digits like FF8000.");
            if (colours.Length > kind.MostColours) throw new ArgumentException(kind.MostColours == 0 ? $"{kind.Name} takes no colours." : $"{kind.Name} takes at most {kind.MostColours} colours.");
        }
        if (kind == null) throw new ArgumentException("The light has no such effect. It has: " + string.Join(", ", ByName(kinds).Select(k => k.Name)));
        var start = now?.Type == kind.Id ? now : new(kind.Id, (kind.Steps + 1) / 2, kind.Directions?.FirstOrDefault().Id, [], kind.Random, false, kind.Brightness);
        if (colours.Length > 0) start = start with { Colours = colours, Random = false };
        if (start.Random || start.Colours.Length >= kind.LeastColours) return start;
        return start with { Colours = [.. start.Colours, .. Enumerable.Repeat(start.Colours.LastOrDefault() ?? "FFFFFF", kind.LeastColours - start.Colours.Length)] };
    }

    // ---- keep awake

    static IEnumerable<AmbientControl> Awake(AmbientClient client, AmbientState state)
    {
        var awake = state.Awake;
        const string takes = "off, automatic, always, a number of minutes, or until when: " + Moment;
        yield return new("awake", "Keep the PC awake", awake.Mode switch { "indefinite" => "always", "interval" or "expiration" when awake.Until is { } t => At(t), var mode => mode }, takes, text =>
        {
            switch (text.Trim().ToLowerInvariant())
            {
                case "off": return () => client.AwakeAsync("off");
                case "automatic": return () => client.AwakeAsync("automatic");
                case "always": return () => client.AwakeAsync("indefinite");
            }
            if (Amount(text, 1, 1_000_000, true) is { } minutes) return () => client.AwakeAsync("interval", (long)minutes * 60);
            if (DateTime.TryParseExact(text.Trim(), Moment, CultureInfo.InvariantCulture, DateTimeStyles.None, out var until))
                return () => client.AwakeAsync("expiration", until: new DateTimeOffset(until).ToUnixTimeMilliseconds());
            throw new ArgumentException("awake takes: " + takes);
        });
        yield return Flag("awake_display", "Keep the screen on too", awake.KeepDisplay || awake.Mode == "automatic", client.KeepDisplayAsync);
    }
}
