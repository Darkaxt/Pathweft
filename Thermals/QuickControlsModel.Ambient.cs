// AMB-30 (docs/AMBIENT.md): the tiles of the ambient lights, the warm screen and keep awake, there only while the light program runs.
using FileExplorer.Ambient;

namespace FileExplorer.Thermals;

/// A slider among a tile's choices, 0 to 100.
internal sealed record QuickControlLevel(string Id, string Label, int Value, Func<int, Task> SetAsync);

/// A line with a time to type among a tile's choices.
internal sealed record QuickControlTime(string Label, bool Selected, Func<DateTime, CancellationToken, Task> ApplyAsync)
{
    /// The next time the clock shows this, today or tomorrow; null for words that are no time.
    internal static DateTime? Next(string typed, DateTime now)
    {
        if (!TimeOnly.TryParse(typed?.Trim(), out var time)) return null;
        var today = now.Date + time.ToTimeSpan();
        return today > now ? today : today.AddDays(1);
    }
}

internal sealed partial class QuickControlsController
{
    /// The panel's other tiles don't wait longer than this for the light program; a later answer is shown at the next look.
    internal static TimeSpan AmbientPatience = TimeSpan.FromMilliseconds(500);

    AmbientState ambient;
    bool ambientSilent;
    Task ambientRead = Task.CompletedTask;
    int ambientChanges, ambientAsked; // a state asked for before a change must not be shown after it
    int litLevel = 100;

    async Task RefreshAmbientAsync()
    {
        if (ambientRead.IsCompleted || ambientAsked != ambientChanges) ambientRead = ReadAmbientAsync(ambientAsked = ambientChanges);
        await Task.WhenAny(ambientRead, Task.Delay(AmbientPatience));
    }

    async Task ReadAmbientAsync(int asked)
    {
        AmbientState state = null;
        bool silent = false;
        try { state = await AmbientClient.Shared.StateAsync(); }
        catch (InvalidOperationException) { silent = true; }
        if (asked != ambientChanges) return;
        ambientSilent = silent;
        if (silent) return; // it runs but did not answer: its tiles stay, unavailable
        ambient = state;
        if (state?.Levels.All > 0) litLevel = (int)Math.Round(state.Levels.All);
    }

    /// The change goes to the light program whose state was shown, never to one that has taken its place.
    async Task ChangeAmbientAsync(AmbientEndpoint at, Func<AmbientClient, Task> change)
    {
        ambientChanges++;
        try { await change(AmbientClient.For(at)); }
        finally { ambientChanges++; }
    }

    void AddAmbientTiles(List<QuickControlTile> all, QuickControlsSnapshot s)
    {
        if (s.Ambient is not { } state) return;
        var at = state.At;
        QuickControlChoice Choice(string id, string label, bool selected, Func<AmbientClient, Task> change) => new(id, label, selected, _ => ChangeAmbientAsync(at, change));
        QuickControlLevel Level(string device, string label, double value)
            => new(device ?? "", label, (int)Math.Round(Math.Clamp(value, 0, 100)), level => ChangeAmbientAsync(at, c => c.LevelAsync(device, level)));
        // the times can also be chosen while it is off: they then count from now
        QuickControlChoice[] PauseChoices(string what, AmbientPause pause, bool on, Func<AmbientClient, Task> turnOn) =>
        [
            Choice("on", "On", on, turnOn),
            Choice("forever", "Off until turned on again", pause is { Active: true, Until: null, Sunrise: false }, c => c.PauseAsync(what, "forever")),
            Choice("sunrise", "Off until sunrise", pause.Sunrise, c => c.PauseAsync(what, "sunrise")),
            .. AmbientPage.PauseMinutes.Select(minutes => Choice("off." + minutes, "Off " + char.ToLowerInvariant(AmbientPage.Span(minutes)[0]) + AmbientPage.Span(minutes)[1..], false, c => c.PauseAsync(what, "duration", minutes))),
        ];
        QuickControlTile Tile(string id, string glyph, string label, string says, bool on, Func<AmbientClient, Task> toggle, QuickControlChoice[] choices)
            => new(id, glyph, label, says, Available: true, Active: on, Unavailable: s.AmbientSilent, UnavailableReason: s.AmbientSilent ? AmbientClient.NotAnswering : null,
                ToggleAsync: _ => ChangeAmbientAsync(at, toggle), Choices: choices, Source: at);

        all.Add(Tile("ambient.lights", "\uEA80", "Ambient lights", state.Levels.All > 0 || state.LightsSay != "On" ? state.LightsSay : "Level 0", state.Lit,
            c => state.Lit ? c.PauseAsync("lighting", "forever") : LightAsync(c, state), PauseChoices("lighting", state.Screen.Lights, state.Lit, c => LightAsync(c, state))) with
        {
            Levels = [Level(null, "All lights", state.Levels.All), .. state.Levels.Lights.Where(l => l.Online).Select(l => Level(l.Id, l.Name, l.Level))],
        });

        var screen = state.Screen;
        bool warm = screen.Managed && !screen.Pause.Active;
        Task Warm(AmbientClient c) => screen.Managed ? c.PauseAsync("screen", "enable") : c.ManageScreenAsync(true);
        all.Add(Tile("ambient.screen", "\uE793", "Warm screen", screen.Say, warm, c => warm ? c.PauseAsync("screen", "forever") : Warm(c),
            !screen.Managed ? null : [
                .. warm ? AmbientPage.ScreenSteps.Select(step => Choice(step.Label, step.Label, false, c => c.OffsetAsync(step.Name, step.Delta))) : [],
                .. warm && screen.Adjusted ? new[] { Choice("schedule", "Back to the schedule", false, c => c.ScreenAsync("offset_reset")) } : [],
                .. PauseChoices("screen", screen.Pause, warm, Warm)]) with { Says = warm ? screen.Say : null });

        var awake = state.Awake;
        all.Add(Tile("ambient.awake", "\uEC32", "Keep awake", awake.Say, awake.Mode != "off", c => c.AwakeAsync(awake.Mode == "off" ? "automatic" : "off"),
            [
                Choice("automatic", "Automatic, by maximised programs", awake.Mode == "automatic", c => c.AwakeAsync("automatic")),
                Choice("always", "Always", awake.Mode == "indefinite", c => c.AwakeAsync("indefinite")),
                .. awake.Intervals.Select(span => Choice("for." + span.Seconds, "For " + span.Label, awake.Mode == "interval" && awake.Seconds == span.Seconds, c => c.AwakeAsync("interval", span.Seconds))),
                Choice("off", "Off", awake.Mode == "off", c => c.AwakeAsync("off")),
                // automatic decides this itself, and off keeps nothing on
                .. awake.Mode is "automatic" or "off" ? [] : new[] { Choice("display", "Keep the screen on too", awake.KeepDisplay, c => c.KeepDisplayAsync(!awake.KeepDisplay)) },
            ]) with
        {
            Time = new("Until", awake.Mode == "expiration", (until, _) => ChangeAmbientAsync(at, c => c.AwakeAsync("expiration", until: new DateTimeOffset(until).ToUnixTimeMilliseconds()))),
        });
    }

    /// What stands in the way of the lights, and only that: switched off in Settings, paused, or all at level 0.
    async Task LightAsync(AmbientClient client, AmbientState state)
    {
        if (!state.Settings.Yes("enabled", true)) await client.SaveOutputAsync("enabled", true);
        if (state.Screen.Lights.Active) await client.PauseAsync("lighting", "enable");
        if (state.Levels.All <= 0) await client.LevelAsync(null, litLevel);
    }
}
