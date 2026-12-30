// AMB-63 (docs/AMBILIGHT-PARITY.md): everything about the lights, the warm screen and keep awake that has a name and a value, for the command line,
// the automations and the agents' tools. Each goes the way the page goes, to the light program whose state was read.
using System.Globalization;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

/// Value: as it is now, or Nothing where there is none to read. Takes: what it can be set to, in words. Plan: what a value would do; one it
/// does not take throws ArgumentException, one that cannot be set now InvalidOperationException, and nothing has happened then.
internal sealed record AmbientControl(string Name, string Label, string Value, string Takes, Func<string, Func<Task>> Plan)
{
    internal const string Nothing = "-";
    /// The same with the light's name in place of its id.
    internal string Alias { get; init; }
    /// The values, where they are a list.
    internal string[] Choices { get; init; }
    /// The lengths of time it offers, by the value that sets them.
    internal (string Value, string Name)[] Lengths { get; init; } = [];
    /// The value is what is stored, so setting it again changes nothing. Not so where something is done, or where the value sums up several.
    internal bool Settled { get; init; }
    /// A value it takes as it will be read back.
    internal Func<string, string> Reads { get; init; }
    /// Whether the value is what a text sets, where every sign of it counts.
    internal Func<string, bool> Same { get; init; }
    /// The light program this was read from.
    internal AmbientEndpoint At { get; init; }

    /// Says where the user lives, which programs he uses or how his devices are reached: not told to agents. A name that ends in a point stands for all that begin with it.
    internal bool Private => IsPrivate(Name);
    static readonly string[] Kept = ["screen.place", "screen.left_out", "programs", "program_level.", "network_lights", "option."];
    internal static bool IsPrivate(string name) => name?.Trim() is { } n && Kept.Any(k => k.EndsWith('.') ? n.StartsWith(k, StringComparison.OrdinalIgnoreCase) : n.Equals(k, StringComparison.OrdinalIgnoreCase));
}

internal static partial class AmbientControls
{
    const string OnOff = "on, off";
    internal const string Running = "running";

    /// The light program's state, and what the OpenRGB program tells of its hardware, where its profiles and effects are. only: of this
    /// light program and no other.
    internal static async Task<AmbientControl[]> ReadAsync(AmbientEndpoint only = null)
    {
        var state = await AmbientClient.For(only).StateAsync(effects: true).ConfigureAwait(false);
        return All(state, state is { Own: false } ? await AmbientClient.For(state.At).HardwareAsync().ConfigureAwait(false) : null);
    }

    /// A change that was made: how the control is now, null where that cannot be read. Held: a stored value is what was asked for.
    /// Wrong: it is another one.
    internal sealed record Outcome(AmbientControl Now, bool Held, bool Wrong)
    {
        internal const string Taken = "The light program took the change";
        internal string Say => Held ? "Read back from the light program." : Now == null ? Taken + "; it could not be read back."
            : Now.Private ? Taken + (Wrong ? ", but has another value now." : ".") : Now.Value == AmbientControl.Nothing ? Taken + "." : Wrong ? $"{Taken}, but it says now: {Now.Value}." : $"{Taken}. It says now: {Now.Value}.";
    }

    /// Makes the change and reads it back from the light program that took it. change: as it was planned before.
    internal static async Task<Outcome> SetAsync(AmbientControl control, string wanted, Func<Task> change = null)
    {
        await (change ?? control.Plan(wanted))().ConfigureAwait(false);
        for (int look = 0; ; look++)
        {
            AmbientControl now;
            // whether a light program runs is asked of any
            try { now = (await ReadAsync(control.Name == Running ? null : control.At).ConfigureAwait(false)).FirstOrDefault(c => c.Name == control.Name); }
            catch (InvalidOperationException) { now = null; }
            if (now is not { Settled: true }) return new(now, false, false);
            if (Is(now, wanted)) return new(now, true, false);
            if (look == 4) return new(now, false, control.Settled);
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    /// Whether a stored value is the one that is wanted.
    internal static bool Is(AmbientControl c, string wanted)
    {
        static string Bare(string text) => text.Replace(" ", "").TrimEnd('%');
        static double? Number(string text) => double.TryParse(Bare(text), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) ? n : null;
        if (c.Same != null) return c.Same(wanted);
        wanted = c.Reads?.Invoke(wanted) ?? wanted;
        return string.Equals(Bare(c.Value), Bare(wanted), StringComparison.OrdinalIgnoreCase) || Number(c.Value) is { } a && a == Number(wanted);
    }

    /// Without a light program there is only its start.
    internal static AmbientControl[] All(AmbientState state, AmbientHardware hardware = null)
    {
        AmbientControl running = Of(Running, "The lights' program", state != null ? "on" : "off", ("on", StartAsync), ("off", null));
        var turn = running.Plan;
        running = running with { Plan = text =>
        {
            if (turn(text) is { } start) return start;
            var meant = AmbientEnd.Now;
            return () => AmbientEnd.EndAsync(first: () => StillAsync(state?.At), only: meant);
        } };
        if (state == null) return [running];
        var client = AmbientClient.For(state.At);
        var doing = new AmbientControl("doing", "What the lights do now", state.Doing, "", _ => throw new ArgumentException("doing can only be read."));
        AmbientControl[] all = [running, doing, .. Lights(client, state, hardware), .. EachLight(client, state, hardware), .. Output(client, state), .. Programs(client, state), .. Screen(client, state), .. ScreenLists(client, state),
            .. Awake(client, state), .. Network(client, state), .. OwnSwitches()];
        return [.. all.Select(c => c with { At = state.At })];
    }

    /// Who asked for the end meant this light program.
    static async Task StillAsync(AmbientEndpoint meant)
    {
        if (await AmbientClient.Shared.WhoAsync().ConfigureAwait(false) != meant) throw new InvalidOperationException("Another light program is there now than when this was chosen. Nothing was ended.");
    }

    /// What was planned may run much later, after somebody has looked at it: how things are is read again then.
    static async Task<AmbientState> NowAsync(AmbientClient client) => await client.StateAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(AmbientClient.NotAnswering);

    /// By its name, or with the name of a light in place of its id.
    internal static AmbientControl Find(AmbientControl[] all, string name)
    {
        if (Named(all, name.Trim(), c => c.Name, c => c.Alias, many => $"More than one light is named so. Use one of: {string.Join(", ", many.Select(c => c.Name))}") is { } one) return one;
        if (all.Length == 1) throw new InvalidOperationException(AmbientEnd.Is ? AmbientEnd.Said : AmbientClient.NotRunning);
        throw new ArgumentException($"Unknown name \"{name}\". It is one of: {string.Join(", ", all.Select(c => c.Name))}");
    }

    /// The one of this id or name: as it is written, else the only one that differs just in capital letters.
    static T Named<T>(IReadOnlyCollection<T> all, string text, Func<T, string> id, Func<T, string> name, Func<T[], string> many) where T : class
    {
        foreach (var how in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
            foreach (var by in new[] { id, name })
                switch (all.Where(one => text.Equals(by(one), how)).ToArray())
                {
                    case []: break;
                    case [var one]: return one;
                    case var more: throw new ArgumentException(many(more));
                }
        return null;
    }

    /// What stands in the way of the lights, and only that: switched off in Settings, paused, or all at level 0.
    internal static async Task LightAsync(AmbientClient client, AmbientState state, int level = 100)
    {
        if (!state.Settings.Yes("enabled", true)) await client.SaveOutputAsync("enabled", true).ConfigureAwait(false);
        if (state.Screen.Lights.Active) await client.PauseAsync("lighting", "enable").ConfigureAwait(false);
        if (state.Levels.All <= 0) await client.LevelAsync(null, level).ConfigureAwait(false);
    }

    /// The warm screen on, whatever stands in its way: it is not used, or paused, or both.
    internal static async Task WarmAsync(AmbientClient client)
    {
        var state = await NowAsync(client).ConfigureAwait(false);
        if (state.Screen.Pause.Active) await client.PauseAsync("screen", "enable").ConfigureAwait(false);
        if (!state.Screen.Managed) await client.ManageScreenAsync(true).ConfigureAwait(false);
    }

    static async Task StartAsync()
    {
        await AmbientEnd.StartAsync().ConfigureAwait(false);
        if (await AmbientClient.Shared.StateAsync().ConfigureAwait(false) == null) throw new InvalidOperationException("Pathweft does not have the lights. Give them to it on the page Ambient lights first.");
    }

    // ---- values

    static AmbientControl Of(string name, string label, string value, params (string Value, Func<Task> Set)[] choices)
        => new(name, label, value ?? AmbientControl.Nothing, string.Join(", ", choices.Select(c => c.Value)), text => Known(name, choices, text) is { } one ? one.Set : throw Takes(name, choices.Select(c => c.Value)))
        { Choices = [.. choices.Select(c => c.Value)] };

    /// As it is written, else the only one that differs just in capital letters.
    static (string Value, Func<Task> Set)? Known(string name, (string Value, Func<Task> Set)[] choices, string text)
    {
        foreach (var one in choices) if (one.Value == text) return one;
        var near = choices.Where(c => c.Value.Trim() == text.Trim()).ToArray();
        if (near.Length == 0) near = [.. choices.Where(c => c.Value.Trim().Equals(text.Trim(), StringComparison.OrdinalIgnoreCase))];
        return near.Length > 1 ? throw new ArgumentException($"{name} has more than one of that name. Write it exactly: {string.Join(", ", near.Select(c => c.Value))}") : near.Length == 1 ? near[0] : null;
    }

    static ArgumentException Takes(string name, IEnumerable<string> values) => new($"{name} takes: {(string.Join(", ", values) is { Length: > 0 } all ? all : "nothing yet, there is none")}");

    static AmbientControl Flag(string name, string label, bool now, Func<bool, Task> set) => Of(name, label, now ? "on" : "off", ("on", () => set(true)), ("off", () => set(false))) with { Settled = true };

    static AmbientControl Number(string name, string label, double now, double least, double most, bool whole, Func<double, Task> set, string unit = "")
    {
        string takes = $"{Say(least)} to {Say(most)}{unit}";
        return new(name, label, Say(now), takes, text => Amount(text, least, most, whole) is { } n ? () => set(n) : throw new ArgumentException($"{name} takes: {takes}")) { Settled = true, Reads = text => Amount(text, least, most, whole) is { } n ? Say(n) : text };
    }

    static string Say(double n) => n.ToString("0.####", CultureInfo.InvariantCulture);

    static double? Amount(string text, double least, double most, bool whole)
        => double.TryParse(text.Trim().TrimEnd('%'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) && n >= least && n <= most && (!whole || n == Math.Floor(n)) ? n : null;

    internal const string Moment = "yyyy-MM-dd HH:mm";
    static string At(DateTime t) => t.ToString(Moment, CultureInfo.InvariantCulture);

    /// On, off until it is switched on again, until sunrise, or for one of the page's lengths.
    static AmbientControl Pause(string name, string label, AmbientPause pause, bool on, Func<Task<bool>> isOn, Func<Task> turnOn, Func<string, int, Task> turnOff)
    {
        Func<Task> off = () => turnOff("forever", 0), other = async () => await (await isOn().ConfigureAwait(false) ? off() : turnOn()).ConfigureAwait(false);
        (string, Func<Task>)[] choices = [("on", turnOn), ("off", off), ("toggle", other), ("sunrise", () => turnOff("sunrise", 0)),
            .. AmbientPage.PauseMinutes.Select(m => (m.ToString(CultureInfo.InvariantCulture), (Func<Task>)(() => turnOff("duration", m))))];
        return Of(name, label, pause.Sunrise ? "sunrise" : pause is { Active: true, Until: { } t } ? "off until " + At(t) : on ? "on" : "off", choices) with
            { Takes = "on, off, toggle, sunrise (off until then), or off for so many minutes: " + string.Join(", ", AmbientPage.PauseMinutes) };
    }

    // ---- the lights together

    static IEnumerable<AmbientControl> Lights(AmbientClient client, AmbientState state, AmbientHardware hardware)
    {
        yield return Pause("lights", "Ambient lights", state.Screen.Lights, state.Lit, async () => (await NowAsync(client).ConfigureAwait(false)).Lit, async () => await LightAsync(client, await NowAsync(client).ConfigureAwait(false)).ConfigureAwait(false), (mode, minutes) => client.PauseAsync("lighting", mode, minutes));
        yield return Number("level", "Level of all lights", Math.Round(state.Levels.All), 0, 100, true, n => client.LevelAsync(null, (int)n));
        yield return Of("ready_made", "Ready-made values for colours and smoothing", null, [.. AmbientSettings.ReadyMadeNames.Select(n => (n, (Func<Task>)(() => client.SaveOutputAsync(o =>
        {
            foreach (var (key, value) in AmbientSettings.ReadyMadeValues(n).ToArray()) o[key] = value?.DeepClone();
        }))))]);
        foreach (var one in Profiles(client, state, hardware)) yield return one;
        yield return Of("look_again", "Look again for the lights or the picture", null, ("lights", () => client.RescanAsync()), ("picture", client.RecoverAsync));
        (string, Func<Task>) Found(string id, string device) => (id, async () =>
        {
            await client.IdentifyAsync(device).ConfigureAwait(false);
            await Task.Delay(AmbientTest.Look).ConfigureAwait(false); // it ends with the connection, and this one with the command line
        });
        yield return Of("identify", "Light up to be found", null, [Found("all", null), .. state.Levels.Lights.Where(l => l.Online).Select(l => Found(l.Id, l.Id))]);
    }

    // ---- one light

    static IEnumerable<AmbientControl> EachLight(AmbientClient client, AmbientState state, AmbientHardware hardware)
    {
        foreach (var light in state.Levels.Lights)
        {
            string id = light.Id, called = light.Name + (state.Away(light) ? " (not connected)" : "");
            var old = hardware?.Lights.FirstOrDefault(l => l.Id == id);
            AmbientControl Named(string what, AmbientControl control) => control with { Alias = $"{what}.{light.Name}" };
            yield return Named("level", Number("level." + id, called + ": level", Math.Round(light.Level), 0, 100, true, n => client.LevelAsync(id, (int)n)));
            string night = "night_level." + id;
            yield return Named("night_level", new(night, called + ": level at night", light.Night is { } n ? Say(Math.Round(n)) : "screen", "0 to 100, or screen to follow the warm screen", text =>
                text.Trim().Equals("screen", StringComparison.OrdinalIgnoreCase) ? () => client.NightLevelAsync(id, null)
                : Amount(text, 0, 100, true) is { } level ? () => client.NightLevelAsync(id, (int)level) : throw new ArgumentException($"{night} takes: 0 to 100, screen")) { Settled = true });
            var place = (state.Layout as JsonArray)?.FirstOrDefault(l => l.Text("id") == id);
            if (place != null)
                yield return Named("follows", Flag("follows." + id, called + ": follows the screen", state.Follows(id) && old is not { Own: true }, async on =>
                {
                    await client.EnableLightAsync(id, on).ConfigureAwait(false);
                    // the light that was looked at: another one in its place is refused
                    if (on && old != null && (await client.HardwareAsync().ConfigureAwait(false))?.Lights.FirstOrDefault(l => l.Id == id) is { Own: true }) await client.GiveBackAsync(old).ConfigureAwait(false);
                }) with { Settled = old is not { Own: true } });
            foreach (var group in place.At("groups") as JsonArray ?? [])
                if (group.At("id")?.ToString() is { Length: > 0 } part)
                    yield return Flag($"follows.{id}.{part}", $"{called}, {group.Text("name")}: follows the screen", group.Yes("enabled", true), on => client.EnableGroupAsync(id, part, on))
                        with { Alias = $"follows.{light.Name}.{group.Text("name")}" };
            if (state.Device(id) is { Effects: true } device) foreach (var one in OwnEffects(client, state, device, light.Name, called)) yield return one;
            else if (old != null) foreach (var one in OldEffects(client, old, light.Name, called)) yield return one;
            yield return Named("program_level", ProgramLevel(client, state, id, called));
        }
        foreach (var light in hardware?.Others ?? []) // not in the light map
            foreach (var one in OldEffects(client, light, light.Name, light.Name).Concat(Driver(client, light))) yield return one;
    }

    // ---- keep awake

    static IEnumerable<AmbientControl> Awake(AmbientClient client, AmbientState state)
    {
        var awake = state.Awake;
        const string takes = "off, automatic, always, a number of minutes, hours:minutes like 1:30, or until when: until 23:30, or " + Moment;
        yield return new("awake", "Keep the PC awake", awake.Mode switch { "indefinite" => "always", "interval" or "expiration" when awake.Until is { } t => At(t), var mode => mode }, takes, text =>
        {
            text = text.Trim().ToLowerInvariant();
            switch (text)
            {
                case "off": return () => client.AwakeAsync("off");
                case "automatic": return () => client.AwakeAsync("automatic");
                case "always": return () => client.AwakeAsync("indefinite");
            }
            if (Amount(text, 0.01, 1_000_000, false) is { } minutes) return () => client.AwakeAsync("interval", Math.Max(1, (long)Math.Round(minutes * 60)));
            if (AmbientSettings.Interval(text) is { } span) return () => client.AwakeAsync("interval", span.Seconds);
            Task Until(DateTime when) => client.AwakeAsync("expiration", until: new DateTimeOffset(when).ToUnixTimeMilliseconds());
            string end = text.StartsWith("until ", StringComparison.Ordinal) ? text[6..].Trim() : text;
            if (end != text && TimeSpan.TryParseExact(end, Clock, CultureInfo.InvariantCulture, out var clock)) // the next time the clock shows it
                return () => Until(DateTime.Today + clock > DateTime.Now ? DateTime.Today + clock : DateTime.Today.AddDays(1) + clock);
            if (DateTime.TryParseExact(end, Moment, CultureInfo.InvariantCulture, DateTimeStyles.None, out var until)) return () => Until(until);
            throw new ArgumentException("awake takes: " + takes);
        }) { Lengths = [.. awake.Intervals.Select(i => (Minutes(i), i.Label))] };

        // automatic decides this itself, and off keeps nothing on
        const string fixedNow = "The screen can be kept on only while the PC is kept awake always or for a time.";
        static bool Fits(AmbientState s) => s.Awake.Mode is not ("automatic" or "off");
        AmbientControl display = Flag("awake_display", "Keep the screen on too", awake.KeepDisplay || awake.Mode == "automatic", async on =>
        {
            if (!Fits(await NowAsync(client).ConfigureAwait(false))) throw new InvalidOperationException(fixedNow);
            await client.KeepDisplayAsync(on).ConfigureAwait(false);
        });
        yield return display with
        {
            Settled = Fits(state), Takes = OnOff + "; while the PC is kept awake always or for a time",
            Plan = text => display.Plan(text) is { } set && Fits(state) ? set : throw new InvalidOperationException(fixedNow),
        };
        if (!state.Own) yield break; // the OpenRGB program has fixed ones
        yield return new("awake_times", "Times to keep awake for, to choose from", string.Join(", ", awake.Intervals.Select(Minutes)), "minutes or hours:minutes, with commas between them, like 30, 1:30", text =>
        {
            var next = text.Split(',').Select(p => awake.Intervals.FirstOrDefault(i => Minutes(i) == p.Trim()) ?? AmbientSettings.Interval(p)).ToArray(); // one that is there keeps its name
            if (next.Contains(null)) throw new ArgumentException("awake_times takes: times from 1 minute to 7 days, with commas between them, like 30, 1:30");
            return () => client.IntervalsAsync(next.DistinctBy(i => i.Seconds).OrderBy(i => i.Seconds));
        }) { Settled = true, Reads = text => string.Join(", ", text.Split(',').Select(p => awake.Intervals.FirstOrDefault(i => Minutes(i) == p.Trim()) ?? AmbientSettings.Interval(p)).OfType<AmbientInterval>().DistinctBy(i => i.Seconds).OrderBy(i => i.Seconds).Select(Minutes)) };
    }

    static readonly string[] Clock = ["hh\\:mm", "h\\:mm"];
    static string Minutes(AmbientInterval of) => Say(of.Seconds / 60.0);
}
