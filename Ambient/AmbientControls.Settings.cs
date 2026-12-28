// AMB-63 (docs/AMBILIGHT-PARITY.md): the settings of the lights and the warm screen by name, in the page's words, ranges and units.
using System.Globalization;
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

internal static partial class AmbientControls
{
    /// A number as the page shows it: Scale times the stored one.
    sealed record Setting(string Key, string Label, double Least, double Most, double Otherwise, double Scale = 1, bool Whole = false, string Unit = "");

    static readonly Setting[] Numbers =
    [
        new("fps", "Updates per second", 1, 60, 15, Whole: true),
        new("saturation", "Colour strength", 0, 250, 1, 100, Unit: "%"),
        new("brightness", "Brightness of the lights", 0, 200, 1, 100, Unit: "%"),
        new("depth", "Depth of the band", 0.1, 50, 10, Unit: "%"),
        new("adaptive_min", "Thinnest band", 0.1, 50, 3, Unit: "%"),
        new("adaptive_max", "Deepest band", 0.1, 50, 20, Unit: "%"),
        new("blur", "Blur the picture", 0, 10, 0, Unit: "%"),
        new("min_luminance", "Never darker than (of 255)", 0, 255, 0),
        new("smoothing_ms", "Smooth changes", 0, 2000, 140, Whole: true, Unit: " ms"),
        new("ema_alpha", "Share of the new picture", 5, 100, 0.35, 100, Unit: "%"),
        new("scene_cut", "Change at once from a step of (255: never)", 0, 255, 255),
        new("standby_brightness", "Brightness of the standby effect", 0, 100, 0.15, 100, Unit: "%"),
        new("effect_center_x", "Middle of the turning colours, from the left", 0, 100, 0.5, 100, Unit: "%"),
        new("effect_center_y", "Middle of the turning colours, from the top", 0, 100, 0.5, 100, Unit: "%"),
    ];

    static IEnumerable<AmbientControl> Output(AmbientClient client, AmbientState state)
    {
        AmbientControl Pick(string key, string label, AmbientSettings.Choice[] choices)
            => Of("output." + key, label, state.Settings.Text(key) ?? choices[0].Id, [.. choices.Select(c => (c.Id, (Func<Task>)(() => client.SaveOutputAsync(key, c.Id))))])
                with { Settled = true, Takes = string.Join(", ", choices.Select(c => $"{c.Id} ({c.Name})")) };
        yield return Flag("output.enabled", "Lights follow the screen", state.Settings.Yes("enabled", true), on => client.SaveOutputAsync("enabled", on));
        yield return Number("output.fullscreen_intensity", "Level in fullscreen programs", Math.Round(state.Levels.Fullscreen), 0, 100, true, n => client.SaveOutputAsync("fullscreen_intensity", n));
        yield return Pick("strategy", "Colour of a light", AmbientSettings.Strategies);
        yield return Pick("smoothing_mode", "How changes are smoothed", AmbientSettings.Smoothing);
        yield return Pick("standby", "Standby effect", AmbientSettings.Standby);
        yield return Flag("output.black_bar_detect", "Leave out black bars around a film", state.Settings.Yes("black_bar_detect"), on => client.SaveOutputAsync("black_bar_detect", on));
        yield return Flag("output.follow_display_brightness", "Dim with the display", state.Settings.Yes("follow_display_brightness", true), on => client.SaveOutputAsync("follow_display_brightness", on));
        foreach (var one in Numbers)
            yield return Number("output." + one.Key, one.Label, state.Settings.Number(one.Key, one.Otherwise) * one.Scale, one.Least, one.Most, one.Whole, n => client.SaveOutputAsync(o =>
            {
                double stored = Math.Round(n / one.Scale, 6);
                o[one.Key] = one.Whole ? JsonValue.Create((int)n) : JsonValue.Create(stored);
                // the thinnest band is never above the deepest one
                if (one.Key == "adaptive_min" && o.Number("adaptive_max", 20) < stored) o["adaptive_max"] = stored;
                if (one.Key == "adaptive_max" && o.Number("adaptive_min", 3) > stored) o["adaptive_min"] = stored;
            }), one.Unit);
    }

    static JsonObject Part(JsonObject settings, string name) => settings[name] as JsonObject ?? (JsonObject)(settings[name] = new JsonObject());

    static IEnumerable<AmbientControl> Screen(AmbientClient client, AmbientState state)
    {
        var screen = state.Screen;
        bool warm = screen.Managed && !screen.Pause.Active;
        yield return Pause("warm_screen", "Warm screen", screen.Pause, warm,
            async () => (await NowAsync(client).ConfigureAwait(false)).Screen is { Managed: true, Pause.Active: false }, () => WarmAsync(client), (mode, minutes) => client.PauseAsync("screen", mode, minutes));
        yield return Flag("warm_screen_used", "Warm and dim the screen at night", screen.Managed, client.ManageScreenAsync);
        yield return Of("warm_screen_adjust", "Warmer, cooler, brighter or dimmer for now", screen.Adjusted ? "adjusted" : "schedule",
            [.. AmbientPage.ScreenSteps.Select(step => (step.Label.ToLowerInvariant(), (Func<Task>)(() => client.OffsetAsync(step.Name, step.Delta)))), ("schedule", () => client.ScreenAsync("offset_reset"))]);
        yield return Flag("screen.preview", "Preview a day", screen.Preview, async on =>
        {
            // the light program only turns it over, and ends it by itself
            if ((await NowAsync(client).ConfigureAwait(false)).Screen.Preview != on) await client.ScreenAsync("preview").ConfigureAwait(false);
        }) with { Settled = false };
        foreach (string part in new[] { "Day", "Night" })
        {
            string of = part + "Configuration", name = "screen." + part.ToLowerInvariant();
            yield return Number(name + "_temperature", part + " colour temperature", screen.Settings.At(of).Number("Temperature", 6600), 500, 20000, false, n => client.SaveScreenAsync(s => Part(s, of)["Temperature"] = n), " K");
            yield return Number(name + "_brightness", part + " brightness", screen.Settings.At(of).Number("Brightness", 1) * 100, 10, 100, false, n => client.SaveScreenAsync(s => Part(s, of)["Brightness"] = Math.Round(n / 100, 6)), "%");
        }
        AmbientControl Option(string name, string label, string key) => Flag("screen." + name, label, screen.Settings.Yes(key), on => client.SaveScreenAsync(s => s[key] = on));
        yield return Option("fixed_times", "Sunrise and sunset at fixed times", "IsManualSunriseSunsetEnabled");
        yield return Hour("sunrise", "Sunrise", "ManualSunriseTime");
        yield return Hour("sunset", "Sunset", "ManualSunsetTime");
        yield return Place(client, screen);
        double Minutes() => TimeSpan.TryParse(screen.Settings.Text("ConfigurationTransitionDuration"), CultureInfo.InvariantCulture, out var t) ? t.TotalMinutes : 40;
        yield return Number("screen.change_minutes", "Length of the change", Minutes(), 0, 180, true, n => client.SaveScreenAsync(s => s["ConfigurationTransitionDuration"] = TimeSpan.FromMinutes(n).ToString("hh\\:mm\\:ss")), " minutes");
        yield return Number("screen.change_by_daylight", "Part of the change by daylight", screen.Settings.Number("ConfigurationTransitionOffset", 0) * 100, 0, 100, false, n => client.SaveScreenAsync(s => s["ConfigurationTransitionOffset"] = Math.Round(n / 100, 6)), "%");
        yield return Option("smooth", "Smooth changes", "IsConfigurationSmoothingEnabled");
        double Seconds() => TimeSpan.TryParse(screen.Settings.Text("ConfigurationSmoothingMaxDuration"), CultureInfo.InvariantCulture, out var t) ? t.TotalSeconds : 5;
        yield return Number("screen.smooth_seconds", "Longest smooth change", Seconds(), 0, 60, true, n => client.SaveScreenAsync(s => s["ConfigurationSmoothingMaxDuration"] = TimeSpan.FromSeconds(n).ToString("hh\\:mm\\:ss")), " seconds");
        yield return Option("pause_in_fullscreen", "Pause in fullscreen programs", "IsPauseWhenFullScreenEnabled");
        yield return Option("day_while_paused", "Day colours while paused", "IsDefaultToDayConfigurationEnabled");
        yield return Option("check_colours", "Set again when another program changes the screen's colours", "IsGammaPollingEnabled");
        yield return Option("leave_out_programs", "Wait for the programs that are left out", "IsApplicationWhitelistEnabled");

        AmbientControl Hour(string name, string label, string key) => new("screen." + name, label,
            TimeSpan.TryParse(screen.Settings.Text(key), CultureInfo.InvariantCulture, out var now) ? now.ToString("hh\\:mm") : AmbientControl.Nothing, "a time like 07:30", text =>
                TimeSpan.TryParseExact(text.Trim(), Clock, CultureInfo.InvariantCulture, out var t) ? () => client.SaveScreenAsync(s => s[key] = t.ToString("hh\\:mm\\:ss"))
                : throw new ArgumentException($"screen.{name} takes: a time like 07:30")) { Settled = true, Reads = text => TimeSpan.TryParseExact(text.Trim(), Clock, CultureInfo.InvariantCulture, out var t) ? t.ToString("hh\\:mm") : text };
    }

    /// Both together: one without the other is no place.
    static AmbientControl Place(AmbientClient client, AmbientScreen screen)
    {
        const string takes = "latitude, longitude, like 48.86, 2.35";
        static string Exact(double n) => n.ToString("0.##############", CultureInfo.InvariantCulture); // as it was given: a few digits more or less are another place
        var now = screen.Settings.At("Location");
        return new("screen.place", "Place for sunrise and sunset", now.Number("Latitude") is { } north && now.Number("Longitude") is { } east ? $"{Exact(north)}, {Exact(east)}" : AmbientControl.Nothing, takes, text =>
        {
            if (text.Split(',') is not [var a, var b] || Amount(a, -90, 90, false) is not { } latitude || Amount(b, -180, 180, false) is not { } longitude) throw new ArgumentException("screen.place takes: " + takes);
            return () => client.SaveScreenAsync(s => (Part(s, "Location")["Latitude"], Part(s, "Location")["Longitude"]) = (latitude, longitude));
        }) { Settled = true, Reads = text => string.Join(", ", text.Split(',').Select(p => Amount(p, -180, 180, false) is { } n ? Exact(n) : p)) };
    }
}
