// AMB-05, AMB-48, AMB-54 (docs/AMBILIGHT-PARITY.md): shared menu choices for Lights, Warm screen and Keep awake,
// used by the Lights page and both notification-area menus so the same choices and ticks appear everywhere.
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace FileExplorer.Ambient;

internal sealed record AmbientMenuEntry(
    string Text,
    Action Click = null,
    bool Marked = false,
    bool Enabled = true,
    bool StaysOpen = false,
    AmbientMenuEntry[] Children = null,
    bool Separator = false);

internal static class AmbientMenus
{
    internal static readonly int[] PauseMinutes = [1, 5, 15, 30, 60, 180, 360, 720, 1440];
    internal static readonly (string Label, string Name, double Delta)[] ScreenSteps =
        [("Warmer", "temperature_offset", -100), ("Cooler", "temperature_offset", 100), ("Brighter", "brightness_offset", 0.05), ("Dimmer", "brightness_offset", -0.05)];

    internal static string Span(int minutes) => minutes switch
    {
        1 => "For 1 minute", < 60 => $"For {minutes} minutes", 60 => "For 1 hour", < 1440 => $"For {minutes / 60} hours", _ => "For a day",
    };

    static AmbientMenuEntry Sep() => new("", Separator: true);

    static void AddPause(List<AmbientMenuEntry> items, string what, AmbientPause pause, Action<Func<AmbientClient, Task>> run)
    {
        if (pause.Active)
        {
            items.Add(new("Turn on", () => run(c => c.PauseAsync(what, "enable"))));
            items.Add(Sep());
        }
        items.Add(new("Turn off until turned on again", () => run(c => c.PauseAsync(what, "forever")), Marked: pause is { Active: true, Until: null, Sunrise: false }));
        items.Add(new("Turn off until sunrise", () => run(c => c.PauseAsync(what, "sunrise")), Marked: pause.Sunrise));
        var spans = PauseMinutes.Select(minutes => new AmbientMenuEntry(Span(minutes), () => run(c => c.PauseAsync(what, "duration", minutes)))).ToArray();
        items.Add(new("Turn off for a time", Children: spans));
    }

    internal static AmbientMenuEntry[] Lights(AmbientState state, Action<Func<AmbientClient, Task>> run, Action end, Action openPage = null)
    {
        if (state == null) return [];
        List<AmbientMenuEntry> items = [];
        if (openPage != null)
        {
            items.Add(new("Open the Lights page", openPage));
            items.Add(Sep());
        }
        if (!state.Settings.Yes("enabled", true)) items.Add(new("Turn on", () => run(c => c.SaveOutputAsync("enabled", true))));
        else AddPause(items, "lighting", state.Screen.Lights, run);
        if (end != null)
        {
            items.Add(Sep());
            items.Add(new(AmbientEnd.End, end));
        }
        return [.. items];
    }

    internal static AmbientMenuEntry[] Screen(AmbientState state, Action<Func<AmbientClient, Task>> run)
    {
        if (state?.Screen is not { } screen) return [];
        List<AmbientMenuEntry> items = [];
        if (!screen.Managed) { items.Add(new("Use it", () => run(AmbientControls.WarmAsync))); return [.. items]; }
        AddPause(items, "screen", screen.Pause, run);
        items.Add(Sep());
        foreach (var (text, name, delta) in ScreenSteps)
            items.Add(new(text, () => run(c => c.OffsetAsync(name, delta)), StaysOpen: true));
        items.Add(new("Back to the schedule", () => run(c => c.ScreenAsync("offset_reset")), Enabled: screen.Adjusted));
        return [.. items];
    }

    internal static AmbientMenuEntry[] ScreenPauses(AmbientState state, Action<Func<AmbientClient, Task>> run)
    {
        if (state?.Screen is not { Managed: true } screen) return [];
        List<AmbientMenuEntry> items = [];
        AddPause(items, "screen", screen.Pause, run);
        return [.. items];
    }

    internal static AmbientMenuEntry[] Awake(AmbientState state, Action<Func<AmbientClient, Task>> run, Action askUntil)
    {
        if (state?.Awake is not { } awake) return [];
        List<AmbientMenuEntry> items = [];
        items.Add(new("Automatic (a program is maximised or fullscreen)", () => run(c => c.AwakeAsync("automatic")), Marked: awake.Mode == "automatic"));
        if (awake.Intervals.Length > 0)
        {
            var spans = awake.Intervals.Select(span => new AmbientMenuEntry(span.Label, () => run(c => c.AwakeAsync("interval", span.Seconds)), Marked: awake.Mode == "interval" && awake.Seconds == span.Seconds)).ToArray();
            items.Add(new("For a time", Marked: awake.Mode == "interval", Children: spans));
        }
        items.Add(new("Until a time or a date\u2026", askUntil, Marked: awake.Mode == "expiration"));
        items.Add(new("Always", () => run(c => c.AwakeAsync("indefinite")), Marked: awake.Mode == "indefinite"));
        items.Add(new("Off (Windows' power plan decides)", () => run(c => c.AwakeAsync("off")), Marked: awake.Mode == "off"));
        items.Add(Sep());
        items.Add(new("Keep the screen on too", () => run(c => c.KeepDisplayAsync(!awake.KeepDisplay)), Marked: awake.KeepDisplay || awake.Mode == "automatic", Enabled: awake.Mode is not ("automatic" or "off")));
        return [.. items];
    }

    /// What it does now, or its error: the line under the choices in the notification area, where nothing else says it.
    internal static AmbientMenuEntry[] AwakeTold(AmbientState state) => state?.Awake == null ? [] : [Sep(), new(state.AwakeTold, Enabled: false)];

    internal static ContextMenu Wpf(AmbientMenuEntry[] entries)
    {
        var menu = new ContextMenu();
        FillWpf(menu.Items, entries);
        return menu;
    }

    static void FillWpf(ItemCollection target, AmbientMenuEntry[] entries)
    {
        foreach (var entry in entries)
        {
            if (entry.Separator) { target.Add(new Separator()); continue; }
            var item = new MenuItem { Header = entry.Text.Replace("_", "__"), IsCheckable = false, IsChecked = entry.Marked, IsEnabled = entry.Enabled, StaysOpenOnClick = entry.StaysOpen };
            if (entry.Click != null) item.Click += (_, _) => entry.Click();
            if (entry.Children is { Length: > 0 }) FillWpf(item.Items, entry.Children);
            target.Add(item);
        }
    }

    internal static void FillForms(Forms.ToolStripItemCollection target, AmbientMenuEntry[] entries)
    {
        foreach (var entry in entries)
        {
            if (entry.Separator) { target.Add(new Forms.ToolStripSeparator()); continue; }
            var item = new Forms.ToolStripMenuItem(entry.Text) { Checked = entry.Marked, Enabled = entry.Enabled };
            if (entry.Click != null) item.Click += (_, _) => entry.Click();
            if (entry.Children is { Length: > 0 }) FillForms(item.DropDownItems, entry.Children);
            target.Add(item);
        }
    }
}
