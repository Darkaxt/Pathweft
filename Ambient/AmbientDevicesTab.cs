// AMB-22, AMB-28 (docs/AMBILIGHT.md), AMB-36, AMB-44, AMB-45, AMB-47 (docs/AMBILIGHT-PARITY.md): the Devices tab of the Lights page:
// every light, whether it is there and what it shows, the search for lights and the profiles, with Pathweft's own engine and with the
// OpenRGB program. The cards are in AmbientDevicesTab.Card.cs.
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientDevicesTab : DockPanel
{
    const int Logitech = 0x046D;
    const string Stored = "stored", Beside = "\0"; // Beside: before the id of a card for a light outside the map
    const int MostCards = 4;
    const double LeastCard = 310; // with the room beside it

    readonly Func<AmbientClient> client;
    readonly Func<Task> refresh;
    readonly Action<string, string> showOnMap;
    readonly AmbientDrafts drafts = AmbientDrafts.Shared;
    readonly Dictionary<string, LightCard> cards = [];
    readonly Dictionary<(string Light, string Effect), string> names = [];
    readonly WrapPanel here = new() { HorizontalAlignment = HorizontalAlignment.Left }, others = new() { HorizontalAlignment = HorizontalAlignment.Left }, away = new() { HorizontalAlignment = HorizontalAlignment.Left };
    readonly ScrollViewer scroll;
    readonly Button all = Command("Identify all", "Identify all lights"), again = Command("Look again", "Look again for lights"), profiles = Command("Profiles \u25BE", "Profiles of the lights");
    readonly TextBlock totals = Words("", 12), othersHeading = Words("Not in the light map", 12), awayHeading = Words("Not connected", 12), none = Words("No lights were found", 13);
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly DispatcherTimer look = new() { Interval = TimeSpan.FromSeconds(5) };
    AmbientState state;
    LampDeviceInfo[] lamps = [];
    /// The OpenRGB program's hardware, and the program that told it.
    AmbientHardware hardware;
    AmbientEndpoint hardwareOf, lookedAt;
    bool hub, looking, lookMore;
    int busy;

    internal AmbientDevicesTab(Func<AmbientClient> client, Func<Task> refresh, Action<string, string> showOnMap)
    {
        (this.client, this.refresh, this.showOnMap) = (client, refresh, showOnMap);
        AutomationProperties.SetName(this, "Devices");
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        totals.Margin = new(0, 0, 14, 0);
        all.Click += (_, _) => _ = RunAsync(c => c.IdentifyAsync(null));
        again.Click += (_, _) => _ = RunAsync(c => c.RescanAsync(), look: true);
        profiles.Click += (_, _) => ProfilesMenu().IsOpen = true;
        ToolTipService.SetShowOnDisabled(profiles, true);
        var head = new WrapPanel { Margin = new(0, 0, 0, 8), Children = { totals, all, again, profiles } };
        foreach (var heading in new[] { othersHeading, awayHeading }) (heading.Margin, heading.FontWeight) = (new(0, 6, 0, 6), FontWeights.SemiBold);
        none.Margin = new(0, 8, 0, 8);
        SetDock(head, Dock.Top); SetDock(message, Dock.Bottom);
        Children.Add(head); Children.Add(message);
        scroll = new() { Content = new StackPanel { Children = { none, here, othersHeading, others, awayHeading, away } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        scroll.SizeChanged += (_, _) => Widen();
        Children.Add(scroll);
        look.Tick += (_, _) => { if (Window.GetWindow(this)?.WindowState != WindowState.Minimized) _ = LookAsync(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) { look.Start(); _ = LookAsync(); } else look.Stop(); };
    }

#if DEBUG
    internal LightCard CardForVerification(string id) => cards.GetValueOrDefault(id);
    internal string MessageForVerification => message.Visibility == Visibility.Visible ? message.Text : null;
    internal bool QuietForVerification => busy == 0 && !looking;
    internal Button AllForVerification => all;
    internal Button AgainForVerification => again;
    internal Button ProfilesForVerification => profiles;
    internal string TotalsForVerification => totals.Text;
    internal (WrapPanel Here, WrapPanel Away) PanelsForVerification => (here, away);
    internal ContextMenu MenuForVerification() => ProfilesMenu();
    /// said: why the last choice was refused.
    internal Func<string, LightEffectPart[], string, (int Part, LightEffectChoice Choice)?> PickForVerification;
    internal WrapPanel OthersForVerification => others;
    internal bool NoneForVerification => none.Visibility == Visibility.Visible;
    internal Action<AmbientDriverWindow> DriverForVerification;
    /// The name a profile is saved under.
    internal Func<string> NameForVerification;
    internal Func<bool> HubForVerification;
    internal Action<AmbientLightDialog> HardwareDialogForVerification;
    internal Task LookForVerification() => LookAsync();
#endif

    static Button Command(string text, string name)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(0, 0, 6, 0) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, name);
        return button;
    }

    static TextBlock Words(string text, double size)
    {
        var words = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return words;
    }

    // ---- what is known

    /// The OpenRGB program's hardware, when that is the program that answers now.
    AmbientHardware Old => state is { Own: false } && hardwareOf == state.At ? hardware : null;
    AmbientOldLight OldLight(string id) => Old?.Lights.FirstOrDefault(l => l.Id == id);

    bool Rests => state.Status?.Rest is { Length: > 0 };

    /// The OpenRGB program changes nothing of the lights' own while they rest, are off or are being calibrated, and while it looks for them.
    bool Refuses => state is { Own: false } && (Rests || state.Screen.Lights.Active || state.Testing == "calibration" || Old?.Detecting == true);

    /// As the draft of the light map has it, which is the map itself while nothing is changed.
    bool Mapped(string id, string group = null) => drafts.IsOf(state.At) && drafts.Map.Enabled(id, group) is { } drafted ? drafted
        : group == null ? state.Follows(id) : Groups(id).FirstOrDefault(g => g.At("id").ToString() == group).Yes("enabled", true);

    /// Whether the light is to follow the screen.
    bool Follows(string id) => Mapped(id) && OldLight(id) is not { Own: true };

    /// An engine that does not say it identifies the lights that follow the screen.
    bool CanIdentify(AmbientLight light) => state.Own ? state.Device(light.Id) is { } device && (device.CanIdentify ?? device.Online && state.Follows(light.Id)) : light.Online && !Rests && !state.Screen.Lights.Active && state.Levels.All > 0;

    // ---- showing

    /// The page has read the state.
    internal void Show(AmbientState now)
    {
        state = now;
        var lights = now?.Levels.Lights ?? [];
        var beside = Old?.Others ?? [];
        foreach (string gone in cards.Keys.Except(lights.Select(l => l.Id)).Except(beside.Select(l => Beside + l.Id)).ToArray()) cards.Remove(gone);
        List<UIElement> there = [], missing = [], unmapped = [];
        foreach (var light in lights)
        {
            if (!cards.TryGetValue(light.Id, out var card)) cards[light.Id] = card = NewCard(light.Id, light.Name);
            (ShowCard(card, light) ? there : missing).Add(card.Root);
        }
        foreach (var light in beside)
        {
            if (!cards.TryGetValue(Beside + light.Id, out var card)) cards[Beside + light.Id] = card = NewCard(light.Id, light.Name, mapped: false);
            ShowOther(card, light);
            unmapped.Add(card.Root);
        }
        var moved = new (WrapPanel Panel, List<UIElement> Roots)[] { (here, there), (others, unmapped), (away, missing) }.Where(p => !p.Panel.Children.Cast<UIElement>().SequenceEqual(p.Roots)).ToArray();
        foreach (var (panel, _) in moved) panel.Children.Clear(); // all first: a light that came or went stands in another one now
        foreach (var (panel, roots) in moved)
            foreach (var root in roots) panel.Children.Add(root);
        if (moved.Length > 0) Widen();
        Shown(awayHeading, missing.Count > 0);
        Shown(othersHeading, unmapped.Count > 0);
        Shown(none, now != null && lights.Length == 0 && unmapped.Count == 0 && (now.Own || Old is { Detecting: false }));
        ShowHead(lights);
        if (IsVisible && !looking && now != null && lookedAt != now.At) _ = LookAsync(); // another program than the one looked at last
    }

    static void Shown(UIElement part, bool shown) => part.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    /// At most four side by side; fewer lights than that share the width.
    void Widen()
    {
        double room = Math.Max(0, scroll.ActualWidth - 14);
        int side = Math.Clamp((int)(room / LeastCard), 1, MostCards);
        double width = Math.Min(Math.Floor(room / Math.Min(side, Math.Max(1, new[] { here, others, away }.Max(p => p.Children.Count)))), 560);
        foreach (var panel in new[] { here, others, away })
        {
            panel.ItemWidth = width;
            panel.MaxWidth = panel.ItemWidth * MostCards;
        }
    }

    void ShowHead(AmbientLight[] lights)
    {
        int leds = lights.Sum(l => Leds(l.Id));
        totals.Text = state == null ? "" : (lights.Length == 1 ? "1 light, " : $"{lights.Length} lights, ") + (leds == 1 ? "1 LED" : $"{leds} LEDs")
            + (Old?.Others.Length is > 0 and var beside ? $", and {beside} not in the light map" : "");
        Shown(all, lights.Any(CanIdentify));
        bool searching = state is { Own: true } ? state.Status is { Detecting: true } : Old is { Detecting: true };
        again.Content = searching ? $"Looking, {(state.Own ? state.Status.DetectionPercent : Old.Percent)}%" : "Look again";
        again.IsEnabled = !searching && busy == 0;
        Shown(again, state != null && (!state.Own || state.Status.Finds));
        Shown(profiles, ProfileNames != null);
        profiles.IsEnabled = busy == 0 && state != null && !Refuses;
        profiles.ToolTip = profiles.IsEnabled || busy > 0 ? "Which lights follow the screen, and what the others show" : "Not while the lights are off, resting, tested or looked for";
    }

    int Leds(string id) => state.Device(id) is { Leds: > 0 } device ? device.Leds : state.Leds(id);

    // ---- what is done

    /// look: also asks again who has the lights; the OpenRGB program is asked after every change.
    async Task RunAsync(Func<AmbientClient, Task> change, bool look = false)
    {
        busy++;
        string said = null;
        try { await change(state?.At is { } at ? AmbientClient.For(at) : client()); } // the one whose lights are shown
        catch (InvalidOperationException error) { said = error.Message; }
        finally { busy--; }
        message.Text = said ?? "";
        Shown(message, said != null);
        await refresh();
        if (look || state is { Own: false }) await LookAsync();
        else Show(state);
    }

    /// group null: the whole light. The switch belongs to the draft of the light map; an effect of the light's own ends at once.
    void Follow(string id, string group, bool on)
    {
        if (drafts.IsOf(state.At) && drafts.Map.Enabled(id, group) is { } now && now != on) drafts.Map.Enable(id, group, on);
        if (group == null && on && OldLight(id) is { Own: true } own) _ = RunAsync(c => c.GiveBackAsync(own), look: true);
        else Show(state);
    }

    /// Pathweft's engine takes a light off the map for an effect of its own, which a draft with that light in it would undo.
    static void KeepDraft(bool changesMap)
    {
        if (changesMap) throw new InvalidOperationException("The light map has changes that are not saved. Save or discard them first.");
    }

    /// The light is opened for this, which takes a moment, and stays open while the dialog is there.
    async Task ChooseAsync(AmbientClient engine, LightCard card)
    {
        if (state is not { Own: true }) { await ChooseOldAsync(engine, card); return; }
        KeepDraft(state.Follows(card.Id) && drafts.Map.Holds(card.Id));
        var parts = await OwnPartsAsync(engine, card);
        string identity = (await engine.StateAsync())?.Device(card.Id)?.Identity; // known once the light is open
        var open = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        open.Tick += async (_, _) => { try { await engine.EffectsAsync(card.Id); } catch (InvalidOperationException) { } }; // Apply says what is wrong
        open.Start();
        try
        {
            await PickAsync(card, engine, () => Task.FromResult(parts), async (_, choice) =>
            {
                if (await engine.StateAsync() is not { } fresh) throw new InvalidOperationException(AmbientClient.NotAnswering);
                string there = fresh.Device(card.Id)?.Identity, meant = identity;
                identity = there ?? meant; // the next Apply means the one that is there now
                if (there != null && meant != null && there != meant) throw new InvalidOperationException("Another light is there now than the one this was chosen for. Apply it again if it is meant for this one.");
                await AmbientOwner.TakeAsync(fresh, [card.Id]); // AMB-22: one writer
                await engine.EffectsAsync(card.Id, AmbientEffects.Write(choice), identity);
                // while the lights are dark it is kept, and shown when they come back
                bool dark = Darkness() != null;
                var after = await UntilAsync(engine, card.Id, e => !e.Busy || dark);
                if (after.Error is { Length: > 0 } error) throw new InvalidOperationException(AmbientClient.Sentence(error));
                if (after.Busy && !dark) throw new InvalidOperationException("The light has not taken the effect yet.");
            });
        }
        finally { open.Stop(); }
    }

    async Task<LightEffectPart[]> OwnPartsAsync(AmbientClient engine, LightCard card)
    {
        var now = await UntilAsync(engine, card.Id, e => e.Kinds != null);
        if (now.Kinds is not { Length: > 0 } kinds) throw new InvalidOperationException(now.Error is { Length: > 0 } why ? AmbientClient.Sentence(why) : "The light does not answer.");
        foreach (var kind in kinds) names[(card.Id, kind.Id)] = kind.Name;
        return [new("", kinds, AmbientEffects.Choice(now.Chosen), MapLeds(card.Id, null, null))];
    }

    async Task ChooseOldAsync(AmbientClient program, LightCard card)
    {
        AmbientOldLight[] targets = [];
        await PickAsync(card, program, async () =>
        {
            (targets, var parts) = await OldPartsAsync(program, card);
            return parts;
        }, (part, choice) => program.ShowOldAsync(targets[part], choice));
    }

    /// All of the light, then its zones. Read now: it may be another one than five seconds ago.
    async Task<(AmbientOldLight[] Targets, LightEffectPart[] Parts)> OldPartsAsync(AmbientClient program, LightCard card)
    {
        var all = await program.HardwareAsync();
        var light = (card.Mapped ? all?.Lights : all?.Others)?.FirstOrDefault(l => l.Id == card.Id) ?? throw new InvalidOperationException("The light is not connected.");
        var zones = light.ZonesWithEffects;
        AmbientOldLight[] targets = [.. light.Kinds.Length > 0 ? new[] { light } : [], .. zones.Select(light.Part)];
        if (targets.Length == 0) throw new InvalidOperationException("The light has no effects of its own.");
        var spots = MapLeds(card.Id, light.LedNames, light.LedColours);
        return (targets, [.. targets.Select(t => t.Zone < 0 ? new LightEffectPart("The whole light", t.Kinds, t.Now, spots) : zones.First(z => z.Index == t.Zone) is var zone
            ? new LightEffectPart(zone.Name, t.Kinds, t.Now, new([.. spots.Spots.Where(s => s.Id >= zone.First && s.Id < zone.First + zone.Count).Select(s => s with { Id = s.Id - zone.First })], t.LedNames, t.LedColours)) : null)]);
    }

    /// AMB-62: what was refused is said, and what was chosen stays to be tried again.
    async Task PickAsync(LightCard card, AmbientClient program, Func<Task<LightEffectPart[]>> read, Func<int, LightEffectChoice, Task> apply)
    {
        string said = null, called = null;
        (int Part, LightEffectChoice Choice)? tried = null;
        while (true)
        {
            var parts = await read();
            if (tried is { } last && last.Part < parts.Length)
            {
                // the same effect, also where it has another number now
                var kinds = parts[last.Part].Kinds;
                var same = kinds.FirstOrDefault(k => k.Id == last.Choice.Type && k.Name == called) ?? kinds.FirstOrDefault(k => k.Name == called) ?? kinds.FirstOrDefault(k => k.Id == last.Choice.Type);
                parts[last.Part] = parts[last.Part] with { Now = last.Choice with { Type = same?.Id ?? last.Choice.Type } };
            }
            if (Pick(card, program, parts, tried?.Part ?? 0, said) is not { } picked) { if (said != null) throw new InvalidOperationException(said); return; }
            try { await apply(picked.Part, picked.Choice); return; }
            catch (InvalidOperationException error) { (said, tried, called) = (error.Message, picked, parts[picked.Part].Kinds.FirstOrDefault(k => k.Id == picked.Choice.Type)?.Name); }
        }
    }

    internal static async Task<AmbientEffects> UntilAsync(AmbientClient engine, string id, Func<AmbientEffects, bool> done)
    {
        for (var clock = Stopwatch.StartNew(); ; await Task.Delay(200))
            if (await engine.EffectsAsync(id) is var now && (done(now) || clock.Elapsed > TimeSpan.FromSeconds(8))) return now;
    }

    /// Opens the unified light dialog on Device (0) or Effect (1).
    async Task OpenHardwareAsync(AmbientClient program, LightCard card, int initialTab)
    {
        if (initialTab == 1) { await ChooseAsync(program, card); return; }
        var device = state.Device(card.Id);
        var old = Old is { } all ? (card.Mapped ? all.Lights : all.Others).FirstOrDefault(l => l.Id == card.Id) : null;
        var groups = card.Mapped ? Groups(card.Id) : [];
        int leds = card.Mapped ? Leds(card.Id) : old?.LedNames.Length ?? 0;
        var facts = FactsOf(card, device?.Info ?? old?.Info, old, groups, leds, card.State.Text);
        LightEffectPart[] parts = [];
        AmbientOldLight[] targets = [];
        try
        {
            if (state is { Own: true } && device is { Online: true, Effects: true }) parts = await OwnPartsAsync(program, card);
            else if (state is { Own: false } && old != null && HasEffects(old) && !Refuses) (targets, parts) = await OldPartsAsync(program, card);
        }
        catch (InvalidOperationException) { } // Device, Zones and Driver still open even when effects cannot be read
        var dialog = new AmbientLightDialog(Window.GetWindow(this), card.Name.Text, facts, parts, 0, null, program, old, groups, card.Mapped, initialTab, leds);
#if DEBUG
        if (HardwareDialogForVerification != null) { HardwareDialogForVerification(dialog); return; }
#endif
        if (dialog.ShowDialog() == true && dialog.ChosenEffect is { } picked)
        {
            if (state is { Own: true })
            {
                KeepDraft(state.Follows(card.Id) && drafts.Map.Holds(card.Id));
                string identity = (await program.StateAsync())?.Device(card.Id)?.Identity;
                await AmbientOwner.TakeAsync(state, [card.Id]);
                await program.EffectsAsync(card.Id, AmbientEffects.Write(picked.Choice), identity);
            }
            else if (picked.Part < targets.Length) await program.ShowOldAsync(targets[picked.Part], picked.Choice);
        }
    }

    (int Part, LightEffectChoice Choice)? Pick(LightCard card, AmbientClient program, LightEffectPart[] parts, int first, string said)
    {
#if DEBUG
        if (PickForVerification != null) return PickForVerification(card.Name.Text, parts, said);
#endif
        var device = state.Device(card.Id);
        var old = Old is { } all ? (card.Mapped ? all.Lights : all.Others).FirstOrDefault(l => l.Id == card.Id) : null;
        var groups = card.Mapped ? Groups(card.Id) : [];
        int leds = card.Mapped ? Leds(card.Id) : old?.LedNames.Length ?? 0;
        var facts = FactsOf(card, device?.Info ?? old?.Info, old, groups, leds, card.State.Text);
        var dialog = new AmbientLightDialog(Window.GetWindow(this), card.Name.Text, facts, parts, first, said, program, old, groups, card.Mapped, initialTab: 1, totalLeds: leds);
        return dialog.ShowDialog() == true ? dialog.ChosenEffect : null;
    }

    /// The light's LEDs as they lie in the light map, in the proportions of a wide screen.
    LightLeds MapLeds(string id, string[] called, string[] shown)
    {
        var light = (state.Layout as JsonArray)?.FirstOrDefault(l => l.Text("id") == id);
        var spots = (light.At("regions") as JsonArray ?? []).Select((r, i) => r is JsonArray { Count: >= 4 } a
            ? new LightSpot(i, (double)a[0] * 160, (double)a[1] * 90, ((double)a[2] - (double)a[0]) * 160, ((double)a[3] - (double)a[1]) * 90, (i + 1).ToString()) : null).OfType<LightSpot>().ToArray();
        called ??= [.. (light.At("led_names") as JsonArray ?? []).Select(n => n?.ToString() ?? "")];
        return new(spots, called, shown);
    }

    /// The laptop's keyboard has Pathweft's own effects, with a window of their own.
    async Task EditKeyboardAsync(string id)
    {
        KeepDraft(state.Follows(id) && drafts.Map.Holds(id));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        LaptopInfo laptop;
        try { laptop = await LaptopClient.StatusAsync(cancel.Token); }
        catch (OperationCanceledException) { laptop = null; }
        if (laptop?.Keyboard is not { Kind: "keys" } keyboard) throw new InvalidOperationException("The hardware service does not find the keyboard.");
        new KeyboardLightsWindow(Window.GetWindow(this), keyboard.Profile, keyboard.Brightness).ShowDialog();
    }

    // ---- profiles

    /// Null: the program that answers has none.
    string[] ProfileNames => state is { Own: true } ? state.EffectProfiles : Old?.Profiles;

    ContextMenu ProfilesMenu()
    {
        var menu = new ContextMenu { PlacementTarget = profiles, Placement = PlacementMode.Bottom };
        string[] known = ProfileNames ?? [];
        static MenuItem Item(string text, Action click)
        {
            var item = new MenuItem { Header = text.Replace("_", "__") };
            if (click != null) item.Click += (_, _) => click();
            return item;
        }
        void Send(string what, string name) => _ = RunAsync(c =>
        {
            bool takes = what == "load" && state.Own;
            KeepDraft(takes && drafts.Map.Changed);
            return takes ? c.LoadProfileAsync(name) : c.ProfileAsync(what, name);
        }, look: true);
        foreach (string name in known) menu.Items.Add(Item(name, () => Send("load", name)));
        if (known.Length > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item("Save as\u2026", () => { if (AskName(known) is { } save) _ = RunAsync(c => c.SaveProfileAsync(save.Name, save.Replace), look: true); }));
        if (known.Length > 0 && state is { Own: true }) // the OpenRGB program does not remove any
        {
            var remove = Item("Remove", null);
            foreach (string name in known) remove.Items.Add(Item(name, () => Send("remove", name)));
            menu.Items.Add(remove);
        }
        return menu;
    }

    /// Replace: there is one of that name, and it was said that it may go.
    (string Name, bool Replace)? AskName(string[] known)
    {
        string Known(string name) => known.FirstOrDefault(k => k == name) ?? known.FirstOrDefault(k => AmbientHardwareRequests.Alike(state is { Own: true }).Equals(k, name));
#if DEBUG
        if (NameForVerification != null) return Known(NameForVerification()) is { } one ? (one, true) : (NameForVerification(), false);
#endif
        var owner = Window.GetWindow(this);
        string name = "", why = null;
        while (true)
        {
            if (PromptDialog.Ask(owner, "Save the lights as a profile", why ?? "Name", name, "Save", true) is not { } typed) return null;
            name = typed.Trim();
            if ((why = NameWrong(name, state is { Own: true })) == null) break;
        }
        if (Known(name) is not { } there) return (name, false);
        return PromptDialog.Choose(owner, $"Replace the profile {there}?", null, "Replace", "Cancel") == 0 ? (there, true) : null;
    }

    /// The OpenRGB program makes a file of that name.
    internal static string NameWrong(string name, bool own) => name.Length == 0 ? "A name is needed"
        : own ? name.Length > 100 ? "A name of at most 100 letters" : null
        : System.Text.Encoding.UTF8.GetByteCount(name) > 100 ? "A shorter name" : name.IndexOfAny([.. "\\/:*?\"<>|."]) >= 0 ? "A name without \\ / : * ? \" < > | and points" : null;

    /// The sizes of its zones and its driver's options, for a light outside the map.
    async Task SetUpAsync(AmbientClient program, LightCard card)
    {
        if ((await program.HardwareAsync())?.Others.FirstOrDefault(l => l.Id == card.Id) is not { } light) throw new InvalidOperationException("The light is not connected.");
        var window = new AmbientDriverWindow(Window.GetWindow(this), program, light, card.Name.Text);
#if DEBUG
        if (DriverForVerification != null) { DriverForVerification(window); return; }
#endif
        window.ShowDialog();
    }

    // ---- who else has a hand in the lights

    /// Pathweft's own effects and G HUB beside Pathweft's engine; what the OpenRGB program says of its hardware.
    async Task LookAsync()
    {
        if (looking) { lookMore = true; return; }
        if (state == null) return;
        looking = true;
        try { do { lookMore = false; await LookOnceAsync(); } while (lookMore); }
        finally { looking = false; }
        Show(state);
    }

    async Task LookOnceAsync()
    {
        if (state is not { } now) return;
        lookedAt = now.At;
        if (now.Own)
        {
            bool mouse = now.Devices.Any(d => d is { Vendor: Logitech, Kind: "mouse" });
            (lamps, hub) = (await AmbientOwner.LampsOnAsync(), mouse && await Task.Run(HubRuns));
            return;
        }
        lamps = [];
        hub = false;
        try
        {
            var read = await AmbientClient.For(now.At).HardwareAsync();
            (hardware, hardwareOf) = (read, now.At);
        }
        catch (InvalidOperationException) { } // the page says that the program does not answer
    }

    bool HubRuns()
    {
#if DEBUG
        if (HubForVerification != null) return HubForVerification();
#endif
        int session = Process.GetCurrentProcess().SessionId;
        bool runs = false;
        foreach (string name in new[] { "lghub", "lghub_agent" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                    try { runs |= process.SessionId == session; }
                    catch (InvalidOperationException) { } // ended meanwhile
        return runs;
    }
}
