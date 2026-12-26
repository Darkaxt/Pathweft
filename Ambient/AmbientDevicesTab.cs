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
    const string Stored = "stored";
    const int MostCards = 4;
    const double LeastCard = 310; // with the room beside it

    readonly Func<AmbientClient> client;
    readonly Func<Task> refresh;
    readonly IAmbientDraft draft;
    readonly Dictionary<string, LightCard> cards = [];
    readonly Dictionary<(string Light, string Effect), string> names = [];
    readonly WrapPanel here = new() { HorizontalAlignment = HorizontalAlignment.Left }, away = new() { HorizontalAlignment = HorizontalAlignment.Left };
    readonly ScrollViewer scroll;
    readonly Button all = Command("Identify all", "Identify all lights"), again = Command("Look again", "Look again for lights"), profiles = Command("Profiles \u25BE", "Profiles of the lights");
    readonly TextBlock totals = Words("", 12), awayHeading = Words("Not connected", 12);
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly DispatcherTimer look = new() { Interval = TimeSpan.FromSeconds(5) };
    AmbientState state;
    LampDeviceInfo[] lamps = [];
    /// The OpenRGB program's hardware, and the program that told it.
    AmbientHardware hardware;
    AmbientEndpoint hardwareOf, lookedAt;
    bool hub, looking, lookMore;
    int busy;

    internal AmbientDevicesTab(Func<AmbientClient> client, Func<Task> refresh, IAmbientDraft draft)
    {
        (this.client, this.refresh, this.draft) = (client, refresh, draft);
        AutomationProperties.SetName(this, "Devices");
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        totals.Margin = new(0, 0, 14, 0);
        all.Click += (_, _) => _ = RunAsync(c => c.IdentifyAsync(null));
        again.Click += (_, _) => _ = RunAsync(c => c.RescanAsync(), look: true);
        profiles.Click += (_, _) => ProfilesMenu().IsOpen = true;
        ToolTipService.SetShowOnDisabled(profiles, true);
        var head = new WrapPanel { Margin = new(0, 0, 0, 8), Children = { totals, all, again, profiles } };
        awayHeading.Margin = new(0, 6, 0, 6);
        awayHeading.FontWeight = FontWeights.SemiBold;
        SetDock(head, Dock.Top); SetDock(message, Dock.Bottom);
        Children.Add(head); Children.Add(message);
        scroll = new() { Content = new StackPanel { Children = { here, awayHeading, away } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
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
    internal Func<string, LightEffectKind[], LightEffectChoice, LightLeds, LightEffectChoice> PickForVerification;
    /// The name a profile is saved under.
    internal Func<string> NameForVerification;
    internal Func<bool> HubForVerification;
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

    /// Whether the light is to follow the screen, a draft of the light map included.
    bool Follows(string id) => (draft.Changed ? draft.Enabled(id, null) : state.Follows(id)) && OldLight(id) is not { Own: true };

    /// An engine that does not say it identifies the lights that follow the screen.
    bool CanIdentify(AmbientLight light) => state.Own ? state.Device(light.Id) is { } device && (device.CanIdentify ?? device.Online && state.Follows(light.Id)) : light.Online && !Rests && !state.Screen.Lights.Active && state.Levels.All > 0;

    // ---- showing

    /// The page has read the state.
    internal void Show(AmbientState now)
    {
        state = now;
        var lights = now?.Levels.Lights ?? [];
        foreach (string gone in cards.Keys.Except(lights.Select(l => l.Id)).ToArray()) cards.Remove(gone);
        List<UIElement> there = [], missing = [];
        foreach (var light in lights)
        {
            if (!cards.TryGetValue(light.Id, out var card)) cards[light.Id] = card = NewCard(light.Id, light.Name);
            (ShowCard(card, light) ? there : missing).Add(card.Root);
        }
        if (!here.Children.Cast<UIElement>().SequenceEqual(there) || !away.Children.Cast<UIElement>().SequenceEqual(missing))
        {
            here.Children.Clear(); away.Children.Clear();
            foreach (var root in there) here.Children.Add(root);
            foreach (var root in missing) away.Children.Add(root);
            Widen();
        }
        Shown(awayHeading, missing.Count > 0);
        ShowHead(lights);
        if (IsVisible && !looking && now != null && lookedAt != now.At) _ = LookAsync(); // another program than the one looked at last
    }

    static void Shown(UIElement part, bool shown) => part.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    /// At most four side by side; fewer lights than that share the width.
    void Widen()
    {
        double room = Math.Max(0, scroll.ActualWidth - 14);
        int side = Math.Clamp((int)(room / LeastCard), 1, MostCards);
        double width = Math.Min(Math.Floor(room / Math.Min(side, Math.Max(1, Math.Max(here.Children.Count, away.Children.Count)))), 560);
        foreach (var panel in new[] { here, away })
        {
            panel.ItemWidth = width;
            panel.MaxWidth = panel.ItemWidth * MostCards;
        }
    }

    void ShowHead(AmbientLight[] lights)
    {
        int leds = lights.Sum(l => Leds(l.Id));
        totals.Text = state == null ? "" : (lights.Length == 1 ? "1 light, " : $"{lights.Length} lights, ") + (leds == 1 ? "1 LED" : $"{leds} LEDs");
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

    /// group null: the whole light. With a draft of the light map open the switch belongs to it; a second save would be in its way.
    void Follow(string id, string group, bool on)
    {
        bool joins = draft.Changed, already = state.Follows(id);
        var own = group == null && on && OldLight(id) is { Own: true } light ? light : null; // has an effect of its own: that ends
        if (joins && own == null)
        {
            if (draft.Enabled(id, group) != on) draft.Enable(id, group, on);
            Show(state);
            return;
        }
        _ = RunAsync(async c =>
        {
            KeepDraft(own != null); // the effect would be gone although the draft is discarded
            if (own != null) await c.GiveBackAsync(own);
            if (own != null && already) return;
            await (group == null ? c.EnableLightAsync(id, on) : c.EnableGroupAsync(id, group, on));
        }, look: true);
    }

    /// Pathweft's engine takes a light off the map for an effect of its own. A draft was begun on the map as it is, and could then no
    /// longer be saved.
    void KeepDraft(bool changesMap)
    {
        if (changesMap && draft.Changed) throw new InvalidOperationException("The light map has changes that are not saved. Save or discard them first.");
    }

    /// The light is opened for this, which takes a moment, and stays open while the dialog is there.
    async Task ChooseAsync(AmbientClient engine, LightCard card)
    {
        if (state is not { Own: true }) { await ChooseOldAsync(engine, card); return; }
        KeepDraft(state.Follows(card.Id));
        var now = await UntilAsync(engine, card.Id, e => e.Kinds != null);
        if (now.Kinds is not { Length: > 0 } kinds) throw new InvalidOperationException(now.Error is { Length: > 0 } why ? AmbientClient.Sentence(why) : "The light does not answer.");
        foreach (var kind in kinds) names[(card.Id, kind.Id)] = kind.Name;
        var open = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        open.Tick += async (_, _) => { try { await engine.EffectsAsync(card.Id); } catch (InvalidOperationException) { } }; // Apply says what is wrong
        open.Start();
        LightEffectChoice choice;
        try { choice = Pick(card.Name.Text, kinds, AmbientEffects.Choice(now.Chosen), MapLeds(card.Id, null, null)); }
        finally { open.Stop(); }
        if (choice == null) return;
        if (await engine.StateAsync() is not { } fresh) throw new InvalidOperationException(AmbientClient.NotAnswering);
        await AmbientOwner.TakeAsync(fresh, [card.Id]); // AMB-22: one writer
        await engine.EffectsAsync(card.Id, AmbientEffects.Write(choice));
        // while the lights are dark it is kept, and shown when they come back
        bool dark = Darkness() != null;
        now = await UntilAsync(engine, card.Id, e => !e.Busy || dark);
        if (now.Error is { Length: > 0 } error) throw new InvalidOperationException(AmbientClient.Sentence(error));
        if (now.Busy && !dark) throw new InvalidOperationException("The light has not taken the effect yet.");
    }

    async Task ChooseOldAsync(AmbientClient program, LightCard card)
    {
        // read now: the light may be another one than five seconds ago
        if ((await program.HardwareAsync())?.Lights.FirstOrDefault(l => l.Id == card.Id) is not { } light) throw new InvalidOperationException("The light is not connected.");
        if (light.Kinds is not { Length: > 0 } kinds) throw new InvalidOperationException("The light has no effects of its own.");
        if (Pick(card.Name.Text, kinds, light.Now, MapLeds(card.Id, light.LedNames, light.LedColours)) is { } choice) await program.ShowOldAsync(light, choice);
    }

    static async Task<AmbientEffects> UntilAsync(AmbientClient engine, string id, Func<AmbientEffects, bool> done)
    {
        for (var clock = Stopwatch.StartNew(); ; await Task.Delay(200))
            if (await engine.EffectsAsync(id) is var now && (done(now) || clock.Elapsed > TimeSpan.FromSeconds(8))) return now;
    }

    LightEffectChoice Pick(string title, LightEffectKind[] kinds, LightEffectChoice now, LightLeds leds)
    {
#if DEBUG
        if (PickForVerification != null) return PickForVerification(title, kinds, now, leds);
#endif
        return LightEffectDialog.Choose(Window.GetWindow(this), title, kinds, now, leds);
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
        KeepDraft(state.Follows(id));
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
            KeepDraft(takes);
            return takes ? c.LoadProfileAsync(name) : c.ProfileAsync(what, name);
        }, look: true);
        foreach (string name in known) menu.Items.Add(Item(name, () => Send("load", name)));
        if (known.Length > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item("Save as\u2026", () => { if (AskName(known) is { } name) Send("save", name); }));
        if (known.Length > 0 && state is { Own: true }) // the OpenRGB program does not remove any
        {
            var remove = Item("Remove", null);
            foreach (string name in known) remove.Items.Add(Item(name, () => Send("remove", name)));
            menu.Items.Add(remove);
        }
        return menu;
    }

    string AskName(string[] known)
    {
#if DEBUG
        if (NameForVerification != null) return NameForVerification();
#endif
        var owner = Window.GetWindow(this);
        if (PromptDialog.Ask(owner, "Save the lights as a profile", "Name", "", "Save", true) is not { } name) return null;
        return known.Contains(name) && PromptDialog.Choose(owner, $"Replace the profile {name}?", null, "Replace", "Cancel") != 0 ? null : name;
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
