// AMB-44 (docs/AMBILIGHT-PARITY.md): one light on the Devices tab: its sign, name and switch, what it shows in words, its groups, its
// commands and what it says of itself. A command that cannot be carried out now is not there.
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientDevicesTab
{
    internal sealed class LightCard
    {
        internal string Id;
        internal bool Mapped;
        internal Border Root;
        internal TextBlock Sign, Name, State;
        internal CheckBox Follows;
        internal WrapPanel Groups;
        internal Button Map, Hardware, Effect, Keyboard, Identify, Keep, SetUp, Details;
        /// Label and value in turn, one row each.
        internal Grid Facts;
        /// The zones or groups, a line each.
        internal Grid Parts;
        internal ContentControl Note;
        /// What the line under its name says after the number of LEDs.
        internal string Says;
    }

    LightCard NewCard(string id, string name, bool mapped = true)
    {
        var card = new LightCard
        {
            Id = id, Mapped = mapped, Sign = Words("", 18), Name = Words(name, 13), State = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 6) },
            Follows = new() { Content = "Follows the screen", VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) }, Groups = new() { Margin = new(0, 0, 0, 4) },
            Map = Command("Show on the map", name + ": show on the light map"), Hardware = Command("Hardware\u2026", name + ": device, effect, zones and driver"), Effect = Command("Effect\u2026", name + ": choose its own effect"), Keyboard = Command("Edit effects", name + ": edit its effects"),
            Identify = Command("Identify", "Identify " + name), Keep = Command("Keep in the light", name + ": write the effect into its memory"), Details = Command("Details", name + ": details"),
            SetUp = Command("Set up\u2026", name + ": sizes and options of its driver"), Parts = new() { Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed },
            Facts = new() { Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed }, Note = new() { Focusable = false },
        };
        card.Sign.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        card.Sign.Margin = new(0, 0, 10, 0);
        card.Name.FontWeight = FontWeights.SemiBold;
        card.State.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(card.Follows, name + " follows the screen");
        ToolTipService.SetShowOnDisabled(card.Follows, true);
        card.Facts.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        card.Facts.ColumnDefinitions.Add(new());

        card.Follows.Click += (_, _) => Follow(id, null, card.Follows.IsChecked == true);
        card.Map.Click += (_, _) => showOnMap(id, null);
        card.Hardware.Click += (_, _) => _ = RunAsync(c => OpenHardwareAsync(c, card, initialTab: 0));
        card.SetUp.Click += (_, _) => _ = RunAsync(c => SetUpAsync(c, card));
        card.Effect.Click += (_, _) => _ = RunAsync(c => ChooseAsync(c, card));
        card.Keyboard.Click += (_, _) => _ = RunAsync(_ => EditKeyboardAsync(id));
        card.Identify.Click += (_, _) => _ = RunAsync(c => c.IdentifyAsync(id));
        card.Identify.ToolTip = "Shows the light for two seconds";
        card.Keep.Click += (_, _) => _ = RunAsync(c => OldLight(id) is { } light ? c.KeepAsync(light) : throw new InvalidOperationException("The light is not connected."));
        card.Keep.ToolTip = "Writes the effect into the light's own memory";
        card.Details.Click += (_, _) =>
        {
            bool open = card.Facts.Visibility != Visibility.Visible;
            Shown(card.Facts, open);
            Shown(card.Parts, open && card.Parts.Children.Count > 0);
            card.Details.Tag = open ? "on" : null;
            AutomationProperties.SetItemStatus(card.Details, open ? "Open" : "");
        };

        var title = new DockPanel();
        SetDock(card.Sign, Dock.Left); SetDock(card.Follows, Dock.Right);
        title.Children.Add(card.Sign); title.Children.Add(card.Follows); title.Children.Add(card.Name);
        var commands = new WrapPanel { Margin = new(-10, 0, 0, 0) }; // their words begin where the lines above do
        foreach (var button in new[] { card.Map, card.Hardware, card.Effect, card.Keyboard, card.Identify, card.Keep, card.SetUp }) commands.Children.Add(button);
        card.Root = new Border { Margin = new(0, 0, 10, 10), Child = new StackPanel { Children = { title, card.State, card.Groups, commands, card.Facts, card.Parts, card.Note } } };
        card.Root.SetResourceReference(StyleProperty, "AuxiliaryCard");
        AutomationProperties.SetName(card.Root, name);
        return card;
    }

    /// Whether the light is there.
    bool ShowCard(LightCard card, AmbientLight light)
    {
        var (device, old) = (state.Device(light.Id), OldLight(light.Id));
        bool there = device?.Online ?? light.Online, followed = state.Follows(light.Id), follows = Follows(light.Id);
        bool unasked = !there && !followed && device is { Network: not null }; // it would have to be taken over to be asked
        bool here = there || unasked;
        bool pathweft = device != null && lamps.Any(l => AmbientOwner.Same(l, device)); // Pathweft's own effects have it

        var (glyph, kind) = Sign(light, device);
        (card.Sign.Text, card.Sign.ToolTip) = (glyph, kind);
        AutomationProperties.SetName(card.Sign, kind);
        (card.Name.Text, card.Name.ToolTip) = (light.Name, light.Name);
        foreach (var words in new[] { card.Sign, card.Name }) words.SetResourceReference(TextBlock.ForegroundProperty, here ? "Palette.E8EEF6" : "Muted");
        int leds = Leds(light.Id);
        string unsaved = Mapped(light.Id) != followed ? "Not saved yet" : null;
        card.Says = Joined(here ? Shows(light, device, old, followed, pathweft) : "Not connected", unsaved);
        card.State.Text = Joined(leds == 0 ? null : leds == 1 ? "1 LED" : $"{leds} LEDs", card.Says);

        if (busy == 0) card.Follows.IsChecked = follows;
        card.Follows.IsEnabled = !(Refuses && old is { Own: true });
        card.Follows.ToolTip = card.Follows.IsEnabled ? null : "Not while the lights are off, resting, tested or looked for";
        ShowGroups(card, light.Id);

        Shown(card.Hardware, true);
        Shown(card.Effect, !pathweft && (state.Own ? here && device is { Effects: true } && (device.CanIdentify != null || !followed) : there && old != null && HasEffects(old) && !Refuses));
        Shown(card.Keyboard, there && device is { Shared: true });
        Shown(card.Identify, here && CanIdentify(light));
        Shown(card.Keep, there && old?.Keepable != null && !Refuses);
        foreach (var button in new[] { card.Hardware, card.Effect, card.Keyboard, card.Keep }) button.IsEnabled = busy == 0;
        Shown(card.SetUp, false);
        ShowFacts(card, device?.Info ?? old?.Info, old, Groups(light.Id));

        string note = device?.Error is { Length: > 0 } error ? AmbientClient.Sentence(error) : there && hub && device is { Vendor: Logitech, Kind: "mouse" } ? "G HUB runs and changes this mouse's colours" : null;
        if ((string)card.Note.Tag != note)
        {
            card.Note.Tag = note;
            card.Note.Content = note == null ? null : Chip(note);
        }
        return here;
    }

    static string Joined(params string[] parts) => string.Join(" \u00B7 ", parts.Where(p => !string.IsNullOrEmpty(p)));

    static bool HasEffects(AmbientOldLight old) => old.Kinds.Length > 0 || old.ZonesWithEffects.Length > 0;

    /// AMB-59: a light the OpenRGB program has found and that is not in the light map. Nothing but what is chosen here sets it.
    void ShowOther(LightCard card, AmbientOldLight old)
    {
        var (glyph, kind) = Sign(new(old.Id, old.Name, true, 100, null) { Kind = old.Kind, Leds = new(old.Matrix, old.LedNames.Length, old.Kind) }, null);
        (card.Sign.Text, card.Sign.ToolTip) = (glyph, kind);
        AutomationProperties.SetName(card.Sign, kind);
        (card.Name.Text, card.Name.ToolTip) = (old.Name, old.Name);
        foreach (var words in new[] { card.Sign, card.Name }) words.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        int leds = old.LedNames.Length;
        card.Says = old.Own ? "Shows its own effect: " + (old.ShownName ?? "not known") : "";
        card.State.Text = Joined(leds == 1 ? "1 LED" : $"{leds} LEDs", card.Says);
        foreach (var part in new UIElement[] { card.Follows, card.Groups, card.Map, card.Keyboard, card.Identify }) Shown(part, false);
        Shown(card.Hardware, true);
        Shown(card.Effect, HasEffects(old) && !Refuses);
        Shown(card.Keep, old.Keepable != null && !Refuses);
        Shown(card.SetUp, AmbientDriverWindow.Has(old) && !Refuses);
        foreach (var button in new[] { card.Hardware, card.Effect, card.Keep, card.SetUp }) button.IsEnabled = busy == 0;
        ShowFacts(card, old.Info, old, []);
    }

    static Border Chip(string text)
    {
        var chip = PerformanceDetailBar.Chip(text, "Palette.E8EEF6"); // the words say it, not a colour
        ((TextBlock)chip.Child).TextWrapping = TextWrapping.Wrap;
        chip.Margin = new(0, 8, 0, 0);
        return chip;
    }

    /// The LEDs of a mouse can stand in rows and columns too, but there are only a few.
    const int FewestKeys = 17;

    /// Segoe Fluent Icons, and the same in words. An older OpenRGB program does not tell what a light is: its name and its LEDs have to.
    internal static (string Glyph, string Kind) Sign(AmbientLight light, AmbientDevice device)
    {
        bool Called(params string[] words) => words.Any(w => light.Name.Contains(w, StringComparison.OrdinalIgnoreCase));
        string told = light.Kind is { Length: > 0 } ? light.Kind : light.Leds?.Kind;
        string kind = device?.Kind is "keyboard" or "mouse" ? device.Kind : told is "keyboard" or "mouse" or "strip" or "lamp" ? told
            : Called("keyboard") ? "keyboard" : Called("mouse") ? "mouse" : Called("strip", "neon", "rope") ? "strip" : Called("lamp", "bulb", "bar") ? "lamp"
            : light.Leds is { Matrix: true } leds ? leds.Count < FewestKeys ? "mouse" : "keyboard" : device?.Network is { Sections: > 0 } || device == null && light.Leds is { Count: > 3 } ? "strip" : "lamp";
        return kind switch { "keyboard" => ("\uE765", "Keyboard"), "mouse" => ("\uE962", "Mouse"), "strip" => ("\uE781", "Light strip"), _ => ("\uEA80", "Lamp") };
    }

    // ---- what it shows, in words

    /// followed: as it is saved. Null: not known yet.
    string Shows(AmbientLight light, AmbientDevice device, AmbientOldLight old, bool followed, bool pathweft)
    {
        if (pathweft && !followed) return "Shows Pathweft's own effects";
        string effect = old is { Own: true } ? old.ShownName ?? "not known"
            : !followed && device?.Effect.Text("id") is { Length: > 0 } id && id != Stored ? names.TryGetValue((light.Id, id), out string name) ? name : Readable(id) : null;
        // what is stored in a light that is left alone does not go dark with the others
        if (followed || effect != null || !state.Own)
        {
            if (Darkness() is { } why) return "Dark: " + why;
            if (state.Testing is not (null or "" or "none")) return "A test is running";
        }
        // the OpenRGB program leaves the light's own level out of an effect; the map's groups are for the screen's colours alone
        if ((followed || effect != null && state.Own) && (Darkness(light, groups: followed) ?? (device?.Dark == true ? "" : null)) is { } own) return own == "" ? "Dark" : "Dark: " + own;
        if (effect != null) return "Shows its own effect: " + effect;
        if (!state.Own && Old == null) return null;
        if (followed) return "Shows the screen's colours";
        return state.Own ? "Shows what is stored in it" : "Dark: it does not follow the screen";
    }

    /// Why all lights are dark, or null.
    string Darkness()
    {
        if (Rests) return state.Status.RestSay;
        if (state.Lit) return null;
        if (state.Screen.Lights is { Active: true } pause) return pause.Until is { } end ? "the lights are off until " + AmbientState.When(end) : "the lights are off";
        return state.Settings.Yes("enabled", true) ? "all lights are at level 0" : "the lights are off in Settings";
    }

    /// Why this light is dark while the others are not, or null.
    string Darkness(AmbientLight light, bool groups)
    {
        if (light.Level <= 0) return "its level is 0";
        if (light.Night is <= 0 && state.Levels.NightNow is >= 1) return "its level at night is 0";
        if (state.Status is { Fullscreen: true } status && (state.Settings.At("fullscreen_profiles").At(status.FullscreenProgram).Number(light.Id) ?? state.Levels.Fullscreen) <= 0) return "its level for the fullscreen program is 0";
        return groups && Groups(light.Id) is { Length: > 0 } all && all.All(g => !g.Yes("enabled", true)) ? "its groups are switched off" : null;
    }

    /// The engine tells an effect's name only while the light is open.
    internal static string Readable(string id) => id == "leds" ? AmbientEffects.EachLed : id.Contains('_') || id.All(c => !char.IsUpper(c)) ? (char.ToUpperInvariant(id[0]) + id[1..]).Replace('_', ' ') : id;

    // ---- groups and details

    JsonNode[] Groups(string id) => [.. ((state.Layout as JsonArray)?.FirstOrDefault(l => l.Text("id") == id).At("groups") as JsonArray ?? []).Where(g => g.At("id") != null)];

    /// A switch for each, and the way to its place in the map.
    void ShowGroups(LightCard card, string light)
    {
        var groups = Groups(light);
        Shown(card.Groups, groups.Length > 0);
        if (card.Groups.Visibility != Visibility.Visible) return;
        string now = string.Join("\n", groups.Select(g => g.At("id") + "\t" + g.Text("name")));
        if ((string)card.Groups.Tag != now)
        {
            card.Groups.Tag = now;
            card.Groups.Children.Clear();
            foreach (var group in groups)
            {
                string id = group.At("id").ToString(), name = group.Text("name") ?? id;
                var box = new CheckBox { Content = name, Tag = id, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(box, $"{card.Name.Text}, {name}: follows the screen");
                box.Click += (_, _) => Follow(light, id, box.IsChecked == true);
                var place = new Button { Content = "\uE707", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, Width = 26, Height = 26, Padding = new(0), ToolTip = "Show it on the light map" };
                place.SetResourceReference(StyleProperty, "Ghost");
                AutomationProperties.SetName(place, $"{card.Name.Text}, {name}: show on the light map");
                place.Click += (_, _) => showOnMap(light, id);
                card.Groups.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 10, 2), Children = { box, place } });
            }
        }
        if (busy > 0) return;
        for (int i = 0; i < groups.Length; i++)
            ((CheckBox)((Panel)card.Groups.Children[i]).Children[0]).IsChecked = Mapped(light, groups[i].At("id").ToString());
    }

    /// The zones of the light with what they are, or its groups where the program knows no zones.
    static void ShowParts(LightCard card, AmbientOldLight old, JsonNode[] groups)
    {
        List<string[]> lines = [];
        foreach (var zone in old?.Zones ?? [])
        {
            lines.Add([zone.Name, zone.Kind, (zone.First + 1).ToString(), zone.Count.ToString(), zone.Grid]);
            foreach (var part in zone.Parts) lines.Add(["   " + part.Name, "Part", (zone.First + part.First + 1).ToString(), part.Count.ToString(), ""]);
        }
        if (lines.Count == 0) foreach (var group in groups) lines.Add([group.Text("name") ?? "", "Group", (group.Whole("first", 0) + 1).ToString(), group.Whole("count", 0).ToString(), ""]);
        string now = string.Join("\n", lines.Select(l => string.Join("\t", l)));
        if ((string)card.Parts.Tag == now) return;
        card.Parts.Tag = now;
        card.Parts.Children.Clear(); card.Parts.RowDefinitions.Clear(); card.Parts.ColumnDefinitions.Clear();
        if (lines.Count > 0) lines.Insert(0, ["Name", "Kind", "First LED", "LEDs", lines.Any(l => l[4] != "") ? "Size" : ""]);
        for (int c = 0; c < 5; c++) card.Parts.ColumnDefinitions.Add(new() { Width = c == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        for (int r = 0; r < lines.Count; r++)
        {
            card.Parts.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (int c = 0; c < 5; c++)
            {
                var cell = new TextBlock { Text = lines[r][c], FontSize = 11.5, Margin = new(c == 0 ? 0 : 12, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = c is 2 or 3 ? TextAlignment.Right : TextAlignment.Left };
                cell.SetResourceReference(TextBlock.ForegroundProperty, r == 0 ? "Muted" : "Palette.E8EEF6");
                Grid.SetRow(cell, r); Grid.SetColumn(cell, c);
                card.Parts.Children.Add(cell);
            }
        }
        Shown(card.Parts, lines.Count > 0 && card.Facts.Visibility == Visibility.Visible);
    }

    internal (string Label, string Value)[] FactsOf(LightCard card, AmbientLightInfo info, AmbientOldLight old, JsonNode[] groups, int leds = 0, string stateText = null)
    {
        static string Many(int n) => n == 0 ? null : n.ToString(System.Globalization.CultureInfo.CurrentCulture);
        string about = old?.About ?? info?.About, held = card.Mapped && old != null && AmbientDriverWindow.Has(old) ? "Fixed while it is in the light map" : null;
        return [.. new[] { ("State", stateText), ("LEDs", Many(leds)), ("Maker", info?.Maker), ("Model", info?.Model), ("Description", about), ("Firmware", info?.Firmware), ("Serial number", info?.Serial), ("Connection", info?.Connection), ("Groups", Many(groups.Length)), ("Zones", Many(old?.Zones.Length ?? 0)), ("Size and options", held) }.Where(f => !string.IsNullOrWhiteSpace(f.Item2))];
    }

    /// Read-only boxes, so that each can be marked and copied; made anew only when something else is said, which keeps what is marked.
    void ShowFacts(LightCard card, AmbientLightInfo info, AmbientOldLight old, JsonNode[] groups)
    {
        ShowParts(card, old, groups);
        var facts = FactsOf(card, info, old, groups);
        Shown(card.Details, facts.Length > 0);
        if (facts.Length == 0) { Shown(card.Facts, false); Shown(card.Parts, false); card.Details.Tag = null; }
        string now = string.Join("\n", facts.Select(f => f.Label + "\t" + f.Value));
        if ((string)card.Facts.Tag == now) return;
        card.Facts.Tag = now;
        card.Facts.Children.Clear(); card.Facts.RowDefinitions.Clear();
        for (int i = 0; i < facts.Length; i++)
        {
            card.Facts.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var label = new TextBlock { Text = facts[i].Label, FontSize = 11.5, Margin = new(0, 2, 12, 2) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var value = new TextBox { Text = facts[i].Value, FontSize = 11.5, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(0), Margin = new(0, 2, 0, 2) };
            value.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
            AutomationProperties.SetName(value, facts[i].Label);
            Grid.SetRow(label, i); Grid.SetRow(value, i); Grid.SetColumn(value, 1);
            card.Facts.Children.Add(label); card.Facts.Children.Add(value);
        }
    }
}
