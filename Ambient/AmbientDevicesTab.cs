// AMB-22, AMB-28 (docs/AMBILIGHT.md): the Devices tab of the Lights page: every light, whether it is there, whether it follows the
// screen, and what it shows when it does not.
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed class AmbientDevicesTab : DockPanel
{
    const int Logitech = 0x046D;
    const string Stored = "stored";

    internal sealed class LightCard
    {
        internal string Id;
        internal Border Root;
        internal TextBlock Name, State;
        internal CheckBox Follows;
        internal Button Effect, Keyboard, Identify;
        internal ContentControl Note;
    }

    readonly Func<AmbientClient> client;
    readonly Func<Task> refresh;
    readonly Dictionary<string, LightCard> cards = [];
    readonly Dictionary<(string Light, string Effect), string> names = [];
    readonly WrapPanel body = new();
    readonly Button all = Command("Identify all", "Identify all lights");
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly DispatcherTimer look = new() { Interval = TimeSpan.FromSeconds(5) };
    AmbientState state;
    LampDeviceInfo[] lamps = [];
    bool hub, looking;
    int busy;

    internal AmbientDevicesTab(Func<AmbientClient> client, Func<Task> refresh)
    {
        (this.client, this.refresh) = (client, refresh);
        AutomationProperties.SetName(this, "Devices");
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        all.Margin = new(0, 0, 0, 8);
        all.HorizontalAlignment = HorizontalAlignment.Left;
        all.Click += (_, _) => _ = RunAsync(c => c.IdentifyAsync(null));
        SetDock(all, Dock.Top); SetDock(message, Dock.Bottom);
        Children.Add(all); Children.Add(message);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        // as many cards side by side as fit, all of one width
        scroll.SizeChanged += (_, e) =>
        {
            double room = Math.Max(0, e.NewSize.Width - 14);
            body.ItemWidth = Math.Floor(room / Math.Max(1, Math.Floor(room / 290)));
        };
        Children.Add(scroll);
        look.Tick += (_, _) => _ = LookAsync();
        IsVisibleChanged += (_, _) => { if (IsVisible) { look.Start(); _ = LookAsync(); } else look.Stop(); };
    }

#if DEBUG
    internal LightCard CardForVerification(string id) => cards.GetValueOrDefault(id);
    internal string MessageForVerification => message.Visibility == Visibility.Visible ? message.Text : null;
    internal bool QuietForVerification => busy == 0 && !looking;
    internal Button AllForVerification => all;
    internal Func<string, LightEffectKind[], LightEffectChoice, LightEffectChoice> PickForVerification;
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

    LightCard NewCard(string id, string name)
    {
        var card = new LightCard
        {
            Id = id, Name = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, State = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 1, 0, 4) },
            Follows = new() { Content = "Follows the screen", Margin = new(0, 2, 0, 6) }, Effect = Command("Effect\u2026", name + ": choose its own effect"), Keyboard = Command("Edit effects", name + ": edit its effects"),
            Identify = Command("Identify", "Identify " + name), Note = new() { Focusable = false },
        };
        card.State.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(card.Follows, name + " follows the screen");
        card.Follows.Click += (_, _) => { bool on = card.Follows.IsChecked == true; _ = RunAsync(c => c.EnableLightAsync(id, on), look: true); };
        card.Identify.Click += (_, _) => _ = RunAsync(c => c.IdentifyAsync(id));
        card.Identify.ToolTip = "Shows the light for two seconds";
        card.Effect.Click += (_, _) => _ = RunAsync(c => ChooseAsync(c, card));
        card.Keyboard.Click += (_, _) => _ = RunAsync(_ => EditKeyboardAsync());
        card.Root = new Border
        {
            Margin = new(0, 0, 10, 10),
            Child = new StackPanel { Children = { card.Name, card.State, card.Follows, new WrapPanel { Children = { card.Effect, card.Keyboard, card.Identify } }, card.Note } },
        };
        card.Root.SetResourceReference(StyleProperty, "AuxiliaryCard");
        AutomationProperties.SetName(card.Root, name);
        return card;
    }

    /// The page has read the state.
    internal void Show(AmbientState now)
    {
        state = now;
        var lights = now?.Levels.Lights ?? [];
        foreach (string gone in cards.Keys.Except(lights.Select(l => l.Id)).ToArray()) { body.Children.Remove(cards[gone].Root); cards.Remove(gone); }
        foreach (var light in lights)
        {
            if (!cards.TryGetValue(light.Id, out var card)) body.Children.Add((cards[light.Id] = card = NewCard(light.Id, light.Name)).Root);
            var device = now.Device(light.Id);
            bool there = device?.Online ?? light.Online, follows = now.Follows(light.Id);
            bool unasked = !there && !follows && device is { Network: not null }; // it would have to be taken over to be asked
            card.Name.Text = light.Name;
            card.Name.ToolTip = light.Name;
            card.Name.SetResourceReference(TextBlock.ForegroundProperty, there || unasked ? "Palette.E8EEF6" : "Muted");
            card.State.Text = there || unasked ? Shows(device, light.Id, follows) : "Not connected";
            card.State.ToolTip = card.State.Text;
            if (busy == 0) card.Follows.IsChecked = follows;
            // an effect of its own can be chosen while nobody else drives the light
            card.Effect.Visibility = !follows && device is { Effects: true } && (there || unasked) && !lamps.Any(l => AmbientOwner.Same(l, device)) ? Visibility.Visible : Visibility.Collapsed;
            card.Keyboard.Visibility = !follows && there && device is { Shared: true } ? Visibility.Visible : Visibility.Collapsed;
            card.Identify.Visibility = there && follows ? Visibility.Visible : Visibility.Collapsed;
            card.Effect.IsEnabled = busy == 0;
            string note = device?.Error is { Length: > 0 } error ? AmbientClient.Sentence(error) : there && hub && device is { Vendor: Logitech, Kind: "mouse" } ? "G HUB runs and changes this mouse's colours" : null;
            if ((string)card.Note.Tag != note)
            {
                card.Note.Tag = note;
                card.Note.Content = note == null ? null : Chip(note);
            }
        }
        all.Visibility = lights.Any(l => l.Online && now.Follows(l.Id)) ? Visibility.Visible : Visibility.Collapsed;
    }

    static Border Chip(string text)
    {
        var chip = PerformanceDetailBar.Chip(text, "TransferWarn");
        ((TextBlock)chip.Child).TextWrapping = TextWrapping.Wrap;
        chip.Margin = new(0, 8, 0, 0);
        return chip;
    }

    string Shows(AmbientDevice device, string id, bool follows)
    {
        if (follows) return "Shows the screen's colours";
        if (device == null) return "Left alone";
        if (lamps.Any(l => AmbientOwner.Same(l, device))) return "Shows Pathweft's own effects";
        return device.Effect.Text("id") is { Length: > 0 } effect && effect != Stored ? "Shows " + (names.TryGetValue((id, effect), out string name) ? name : Readable(effect)) : "Shows what is stored in it";
    }

    /// The engine tells an effect's name only while the light is open.
    internal static string Readable(string id) => id.Contains('_') || id.All(c => !char.IsUpper(c)) ? (char.ToUpperInvariant(id[0]) + id[1..]).Replace('_', ' ') : id;

    // ---- what is done

    async Task RunAsync(Func<AmbientClient, Task> change, bool look = false)
    {
        busy++;
        string said = null;
        try { await change(state?.At is { } at ? AmbientClient.For(at) : client()); } // the one whose lights are shown
        catch (InvalidOperationException error) { said = error.Message; }
        finally { busy--; }
        message.Text = said ?? "";
        message.Visibility = said == null ? Visibility.Collapsed : Visibility.Visible;
        await refresh();
        if (look) await LookAsync();
        else Show(state);
    }

    /// The light is opened for this, which takes a moment, and stays open while the dialog is there.
    async Task ChooseAsync(AmbientClient engine, LightCard card)
    {
        var now = await UntilAsync(engine, card.Id, e => e.Kinds != null);
        if (now.Kinds is not { Length: > 0 } kinds) throw new InvalidOperationException(now.Error is { Length: > 0 } why ? AmbientClient.Sentence(why) : "The light does not answer.");
        foreach (var kind in kinds) names[(card.Id, kind.Id)] = kind.Name;
        var open = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        open.Tick += async (_, _) => { try { await engine.EffectsAsync(card.Id); } catch (InvalidOperationException) { } }; // Apply says what is wrong
        open.Start();
        LightEffectChoice choice;
        try { choice = Pick(card.Name.Text, kinds, AmbientEffects.Choice(now.Chosen)); }
        finally { open.Stop(); }
        if (choice == null) return;
        await engine.EffectsAsync(card.Id, AmbientEffects.Write(choice));
        now = await UntilAsync(engine, card.Id, e => !e.Busy);
        if (now.Error is { Length: > 0 } error) throw new InvalidOperationException(AmbientClient.Sentence(error));
        if (now.Busy) throw new InvalidOperationException("The light has not taken the effect yet.");
    }

    static async Task<AmbientEffects> UntilAsync(AmbientClient engine, string id, Func<AmbientEffects, bool> done)
    {
        for (var clock = Stopwatch.StartNew(); ; await Task.Delay(200))
            if (await engine.EffectsAsync(id) is var now && (done(now) || clock.Elapsed > TimeSpan.FromSeconds(8))) return now;
    }

    LightEffectChoice Pick(string title, LightEffectKind[] kinds, LightEffectChoice now)
    {
#if DEBUG
        if (PickForVerification != null) return PickForVerification(title, kinds, now);
#endif
        return LightEffectDialog.Choose(Window.GetWindow(this), title, kinds, now);
    }

    /// The laptop's keyboard has Pathweft's own effects, with a window of their own.
    async Task EditKeyboardAsync()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        LaptopInfo laptop;
        try { laptop = await LaptopClient.StatusAsync(cancel.Token); }
        catch (OperationCanceledException) { laptop = null; }
        if (laptop?.Keyboard is not { Kind: "keys" } keyboard) throw new InvalidOperationException("The hardware service does not find the keyboard.");
        new KeyboardLightsWindow(Window.GetWindow(this), keyboard.Profile, keyboard.Brightness).ShowDialog();
    }

    /// Who else has a hand in the lights: Pathweft's own effects, and G HUB.
    async Task LookAsync()
    {
        if (looking || state is not { Own: true }) return;
        looking = true;
        try
        {
            bool mouse = state.Devices.Any(d => d is { Vendor: Logitech, Kind: "mouse" });
            (lamps, hub) = (await AmbientOwner.LampsOnAsync(), mouse && await Task.Run(HubRuns));
        }
        finally { looking = false; }
        Show(state);
    }

    bool HubRuns()
    {
#if DEBUG
        if (HubForVerification != null) return HubForVerification();
#endif
        int session = Process.GetCurrentProcess().SessionId;
        bool here = false;
        foreach (string name in new[] { "lghub", "lghub_agent" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                    try { here |= process.SessionId == session; }
                    catch (InvalidOperationException) { } // ended meanwhile
        return here;
    }
}
