// LN-12, LN-14 (docs/LENOVO.md): the Keyboard lights window for per-key RGB keyboards.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

/// Editor for the six per-key keyboard lighting profiles, live colours and effect list.
internal sealed class KeyboardLightsWindow : Window
{
    readonly Button[] profileButtons = new Button[6];
    readonly Slider brightnessSlider = new() { Minimum = 0, Maximum = 9, TickFrequency = 1, IsSnapToTickEnabled = true, Width = 140, VerticalAlignment = VerticalAlignment.Center };
    readonly LightMap map = new() { Margin = new(0, 6, 0, 6) };
    readonly ComboBox keyLayoutCombo = new() { DisplayMemberPath = "Name", Width = 110 };
    readonly FrameworkElement keyLayoutLabel;
    readonly ListBox effectsList = new() { MinHeight = 110, MaxHeight = 200, Margin = new(0, 4, 0, 6), Background = Brushes.Transparent, BorderThickness = new(1), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    readonly WrapPanel resultPanel = new() { Margin = new(0, 4, 0, 0) };
    readonly DispatcherTimer stateTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer brightDebounce = new() { Interval = TimeSpan.FromMilliseconds(350) };

    KeyboardLightMap lightMap;
    LightSpot[] spots = [];
    int activeProfile = 1;
    string revision;
    List<KeyboardLightEffect> effects = [];
    bool filling, pollingState, pollingStatus, closed;

    sealed record Choice(string Id, string Name);
    static readonly Choice[] KeyLayouts = [new("ansi", "ANSI"), new("iso", "ISO"), new("jis", "JIS")];

#if DEBUG
    internal Func<string, string[], int> ChooseForVerification;
    internal Func<string, LightEffectKind[], LightEffectChoice, LightEffectChoice> PickEffectForVerification;
    internal LightMap MapForVerification => map;
    internal string ResultForVerification => string.Join("; ", resultPanel.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text));
    internal KeyboardLightEffect[] EffectsForVerification => [.. effects];
    internal int ProfileForVerification => activeProfile;
#endif

    internal KeyboardLightsWindow(Window owner, int initialProfile = 1, int initialBrightness = 5)
    {
        Owner = owner; Title = "Keyboard lights"; Width = 760; MinWidth = 640; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false; Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 12;
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var root = new Grid { Background = MainWindow.Tint() };
        var panel = new StackPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        root.Children.Add(panel); Content = root;
        AuxiliaryWindows.Prepare(this, root);

        // Top bar: 6 profiles + backlight slider
        var topBar = new DockPanel { Margin = new(0, 0, 0, 6) };
        var brightBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brightBox.Children.Add(new TextBlock { Text = "Backlight", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        AutomationProperties.SetName(brightnessSlider, "Keyboard backlight");
        brightnessSlider.Value = Math.Clamp(initialBrightness, 0, 9);
        brightnessSlider.ValueChanged += (_, _) => { if (!filling) { brightDebounce.Stop(); brightDebounce.Start(); } };
        brightDebounce.Tick += (_, _) => { brightDebounce.Stop(); Run(SendBrightnessAsync((int)brightnessSlider.Value)); };
        brightBox.Children.Add(brightnessSlider);
        DockPanel.SetDock(brightBox, Dock.Right);
        topBar.Children.Add(brightBox);

        var profBar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 6; i++)
        {
            int p = i + 1;
            var b = new Button { Content = "Profile " + p, FontSize = 12, Padding = new(10, 4, 10, 4) };
            b.SetResourceReference(StyleProperty, "Tab");
            AutomationProperties.SetName(b, "Profile " + p);
            b.Click += (_, _) => Run(SwitchProfileAsync(p));
            profileButtons[i] = b;
            profBar.Children.Add(b);
        }
        topBar.Children.Add(profBar);
        panel.Children.Add(topBar);

        // LightMap + selection/layout toolbar
        panel.Children.Add(map);
        var mapBar = new DockPanel { Margin = new(0, 0, 0, 8) };
        var layoutBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        keyLayoutLabel = new TextBlock { Text = "Layout", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        keyLayoutCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(keyLayoutCombo, "Key layout");
        foreach (var l in KeyLayouts) keyLayoutCombo.Items.Add(l);
        keyLayoutCombo.SelectionChanged += (_, _) =>
        {
            if (filling || keyLayoutCombo.SelectedItem is not Choice c) return;
            ThermalsSettings.Set(ThermalsSettings.KeyLayoutKey, c.Id);
            RebuildSpots();
        };
        layoutBox.Children.Add(keyLayoutLabel);
        layoutBox.Children.Add(keyLayoutCombo);
        DockPanel.SetDock(layoutBox, Dock.Right);
        mapBar.Children.Add(layoutBox);

        var selBar = new StackPanel { Orientation = Orientation.Horizontal };
        var allBtn = ActionButton("All", "Select all lights", () => map.SelectAll());
        var noneBtn = ActionButton("None", "Clear selection", () => map.SelectNone());
        noneBtn.Margin = new(6, 0, 0, 0);
        selBar.Children.Add(allBtn); selBar.Children.Add(noneBtn);
        mapBar.Children.Add(selBar);
        panel.Children.Add(mapBar);

        // Effects list header + list
        var effHead = new DockPanel { Margin = new(0, 2, 0, 4) };
        var addBtn = ActionButton("Add effect", "Add effect", () => Run(AddEffectAsync()));
        DockPanel.SetDock(addBtn, Dock.Right);
        effHead.Children.Add(addBtn);
        effHead.Children.Add(new TextBlock { Text = "Effects", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(effHead);

        effectsList.SetResourceReference(BorderBrushProperty, "CardBorder");
        AutomationProperties.SetName(effectsList, "Profile effects");
        effectsList.SelectionChanged += (_, _) =>
        {
            if (filling || effectsList.SelectedIndex < 0 || effectsList.SelectedIndex >= effects.Count) return;
            var eff = effects[effectsList.SelectedIndex];
            if (KeyboardLightsClient.IsAllLights(eff.Type) || eff.Keys.Length == 0) map.SelectAll();
            else map.Select(eff.Keys);
        };
        panel.Children.Add(effectsList);

        // Bottom bar: Import, Export, Reset this profile
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 4, 0, 0) };
        foot.Children.Add(ActionButton("Import", "Import profile file", () => Run(ImportAsync())));
        var exp = ActionButton("Export", "Export profile file", Export); exp.Margin = new(6, 0, 0, 0); foot.Children.Add(exp);
        var rst = ActionButton("Reset this profile", "Reset this profile", () => Run(ResetProfileAsync())); rst.Margin = new(6, 0, 0, 0); foot.Children.Add(rst);
        panel.Children.Add(foot);
        AutomationProperties.SetName(resultPanel, "Keyboard lights result");
        panel.Children.Add(resultPanel);

        activeProfile = Math.Clamp(initialProfile, 1, 6);
        UpdateProfileTabs();

        stateTimer.Tick += (_, _) => _ = PollStateAsync();
        statusTimer.Tick += (_, _) => _ = PollStatusAsync();
        IsVisibleChanged += (_, _) => SyncTimers();
        StateChanged += (_, _) => SyncTimers();
        Loaded += (_, _) => { SyncTimers(); Run(LoadInitialAsync()); };
        Closed += (_, _) => { closed = true; stateTimer.Stop(); statusTimer.Stop(); brightDebounce.Stop(); };
    }

    /// A button's work: what the service refuses or does not answer is shown.
    async void Run(Task work)
    {
        try { await work; }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException)
        {
            if (!closed) Say(ex is OperationCanceledException ? "The hardware service did not answer; the change may or may not have been made." : ex.Message, "RiskHigh");
        }
    }

    static Button ActionButton(string text, string name, Action click)
    {
        var b = new Button { Content = text };
        b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    void SyncTimers()
    {
        bool active = !closed && IsVisible && WindowState != WindowState.Minimized;
        if (active) { if (!stateTimer.IsEnabled) stateTimer.Start(); if (!statusTimer.IsEnabled) statusTimer.Start(); }
        else { stateTimer.Stop(); statusTimer.Stop(); }
    }

    internal async Task LoadInitialAsync()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        lightMap = await KeyboardLightsClient.MapAsync(cancel.Token);
        ApplyMap();
        await LoadProfileAsync(activeProfile);
    }

    void ApplyMap()
    {
        filling = true;
        try
        {
            string layout = lightMap?.Layout ?? "keyboard";
            bool showKeyChoice = layout is not ("zones24" or "zone1");
            keyLayoutLabel.Visibility = keyLayoutCombo.Visibility = showKeyChoice ? Visibility.Visible : Visibility.Collapsed;
            string saved = ThermalsSettings.Read().KeyLayout;
            string keys = saved.Length > 0 ? saved : lightMap?.Keys ?? "ansi";
            keyLayoutCombo.SelectedItem = KeyLayouts.FirstOrDefault(k => k.Id == keys) ?? KeyLayouts[0];
        }
        finally { filling = false; }
        RebuildSpots();
    }

    void RebuildSpots()
    {
        string layout = lightMap?.Layout ?? "keyboard";
        string keys = (keyLayoutCombo.SelectedItem as Choice)?.Id ?? lightMap?.Keys ?? "ansi";
        var present = lightMap?.AllCodes();
        spots = KeyboardLayouts.Build(layout, keys, present is { Count: > 0 } ? present : null);
        map.SetSpots(spots);
    }

    void UpdateProfileTabs()
    {
        for (int i = 0; i < 6; i++) profileButtons[i].Tag = i + 1 == activeProfile ? "on" : null;
    }

    internal async Task LoadProfileAsync(int profile)
    {
        activeProfile = Math.Clamp(profile, 1, 6);
        UpdateProfileTabs();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var p = await KeyboardLightsClient.ProfileAsync(activeProfile, cancel.Token);
        if (p == null) { Say("Could not read the keyboard profile.", "RiskHigh"); return; }
        revision = p.Revision;
        effects = [.. p.Effects];
        RebuildEffectsList();
        // One set in Lenovo Legion Toolkit is found here.
        if (effects.Any(e => e.Type == "screen") && !ThermalsSettings.Read().LightScreen) await LightScreen.NoteAsync(cancel.Token);
    }

    void RebuildEffectsList()
    {
        filling = true;
        try
        {
            effectsList.Items.Clear();
            for (int i = 0; i < effects.Count; i++)
            {
                int idx = i;
                var e = effects[i];
                var row = new DockPanel { Margin = new(2, 3, 2, 3) };
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var edit = SmallBtn("Edit", $"Edit effect {idx + 1}", () => Run(EditEffectAsync(idx)));
                var del = SmallBtn("Delete", $"Delete effect {idx + 1}", () => Run(DeleteEffectAsync(idx)));
                var up = SmallBtn("↑", $"Move effect {idx + 1} up", () => Run(MoveEffectAsync(idx, -1)));
                var down = SmallBtn("↓", $"Move effect {idx + 1} down", () => Run(MoveEffectAsync(idx, 1)));
                up.IsEnabled = idx > 0;
                down.IsEnabled = idx < effects.Count - 1;
                foreach (var b in new[] { edit, del, up, down }) { b.Margin = new(4, 0, 0, 0); btns.Children.Add(b); }
                DockPanel.SetDock(btns, Dock.Right);
                row.Children.Add(btns);

                var info = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                string name = KeyboardLightsClient.KindOf(e.Type)?.Name ?? e.Type;
                info.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
                if (e.Random)
                {
                    info.Children.Add(new TextBlock { Text = "Random", Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
                }
                else if (e.Colours is { Length: > 0 })
                {
                    foreach (string hex in e.Colours.Take(8))
                        info.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new(3), Margin = new(0, 0, 3, 0), Background = new SolidColorBrush(LightStripPreview.Hex(hex)) });
                    info.Children.Add(new Border { Width = 5 });
                }
                string keyText = KeyboardLightsClient.IsAllLights(e.Type) || e.Keys.Length == 0 ? "All lights" : $"{e.Keys.Length} keys";
                info.Children.Add(new TextBlock { Text = keyText, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(info);
                effectsList.Items.Add(row);
            }
        }
        finally { filling = false; }
    }

    static Button SmallBtn(string text, string name, Action click)
    {
        var b = new Button { Content = text, Padding = new(6, 2, 6, 2), FontSize = 11 };
        b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    LightEffectChoice PickEffect(string title, LightEffectChoice initial)
    {
        var kinds = KeyboardLightsClient.AllowedKinds(lightMap?.Types);
#if DEBUG
        if (PickEffectForVerification != null) return PickEffectForVerification(title, kinds, initial);
#endif
        return LightEffectDialog.Choose(this, title, kinds, initial);
    }

    static LightEffectChoice ToChoice(KeyboardLightEffect e) =>
        new(e.Type, e.Speed, e.Type == "spiral_rainbow" ? e.Turn : e.Direction, e.Colours, e.Random, e.Boost);

    KeyboardLightEffect FromChoice(LightEffectChoice c, int[] keys)
    {
        string dir = c.Type == "spiral_rainbow" ? "none" : c.Direction ?? "none";
        string turn = c.Type == "spiral_rainbow" ? c.Direction ?? "none" : "none";
        int[] targetKeys = KeyboardLightsClient.IsAllLights(c.Type) ? []
            : KeyboardLightsClient.IsWholeKeyboard(c.Type) ? spots.Select(s => s.Id).Where(id => id < 0x100).ToArray() // the keys, not the lights around them
            : keys;
        return new(c.Type, c.Speed, dir, turn, c.Colours ?? [], c.Random, c.Boost, targetKeys);
    }

    /// The profile an edit is started on. The keyboard's own key can switch it while a dialog is open.
    (int Profile, string Revision, List<KeyboardLightEffect> Effects) Started() => (activeProfile, revision, effects.ToList());

    bool Changed((int Profile, string Revision, List<KeyboardLightEffect> Effects) started)
    {
        if (started.Profile == activeProfile && started.Revision == revision) return false;
        Say("The profile changed meanwhile; nothing was written.", "TransferWarn");
        return true;
    }

    internal async Task AddEffectAsync()
    {
        var started = Started();
        int[] keys = map.Selected.Count > 0 ? map.Selected.ToArray() : spots.Select(s => s.Id).ToArray();
        var choice = PickEffect("Add effect", null);
        if (choice == null || Changed(started)) return;
        var next = started.Effects;
        next.Add(FromChoice(choice, keys));
        await CommitProfileAsync(next);
    }

    internal async Task EditEffectAsync(int index)
    {
        if (index < 0 || index >= effects.Count) return;
        var started = Started();
        var cur = effects[index];
        var choice = PickEffect("Edit effect", ToChoice(cur));
        if (choice == null || Changed(started)) return;
        var next = started.Effects;
        next[index] = FromChoice(choice, cur.Keys);
        await CommitProfileAsync(next);
    }

    internal async Task DeleteEffectAsync(int index)
    {
        if (index < 0 || index >= effects.Count) return;
        var next = effects.ToList();
        next.RemoveAt(index);
        await CommitProfileAsync(next);
    }

    internal async Task MoveEffectAsync(int index, int delta)
    {
        int to = index + delta;
        if (index < 0 || index >= effects.Count || to < 0 || to >= effects.Count) return;
        var next = effects.ToList();
        (next[index], next[to]) = (next[to], next[index]);
        await CommitProfileAsync(next);
    }

    /// AMB-22: one writer. False: the ambient lights keep the keyboard, and why is said.
    async Task<bool> GivenUpAsync()
    {
        try { await Ambient.AmbientOwner.GiveUpKeyboardAsync(Ambient.AmbientClient.Shared); return true; }
        catch (InvalidOperationException error)
        {
            Say(error.Message, "RiskHigh");
            await LoadProfileAsync(activeProfile);
            return false;
        }
    }

    async Task CommitProfileAsync(List<KeyboardLightEffect> next)
    {
        if (!await GivenUpAsync()) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var answer = await KeyboardLightsClient.WriteProfileAsync(activeProfile, [.. next], revision, cancel.Token);
        if (answer == null)
        {
            Say("The hardware service did not answer.", "RiskHigh");
            await LoadProfileAsync(activeProfile);
            return;
        }
        if (!answer.Done)
        {
            Say(answer.Message ?? "The keyboard refused the change.", answer.Outcome == "failed" ? "RiskHigh" : "TransferWarn");
            await LoadProfileAsync(activeProfile);
            return;
        }
        Say(answer.Message ?? "Applied", "NetworkAllowed");
        bool screen = effects.Concat(next).Any(e => e.Type == "screen");
        await LoadProfileAsync(activeProfile);
        if (screen) await LightScreen.NoteAsync(cancel.Token); // LN-14: the helper reads the screen only while an effect shows it
    }

    async Task SwitchProfileAsync(int profile)
    {
        if (!await GivenUpAsync()) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = await KeyboardLightsClient.SetKeyboardAsync(new { profile }, cancel.Token);
        if (answer is { Done: false }) Say(answer.Message ?? "Refused", "TransferWarn");
        await LoadProfileAsync(profile);
    }

    async Task SendBrightnessAsync(int level)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = await KeyboardLightsClient.SetKeyboardAsync(new { brightness = level }, cancel.Token);
        if (answer is { Done: false }) Say(answer.Message ?? "Refused", "TransferWarn");
    }

    internal async Task ResetProfileAsync()
    {
        var started = Started();
        int choice =
#if DEBUG
            ChooseForVerification != null ? ChooseForVerification($"Reset keyboard light profile {activeProfile}?", ["Reset", "Cancel"]) :
#endif
            PromptDialog.Choose(this, $"Reset keyboard light profile {activeProfile}?", "Its effects are replaced by the factory ones.", "Reset", "Cancel");
        if (choice != 0 || Changed(started) || !await GivenUpAsync()) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = await KeyboardLightsClient.SetKeyboardAsync(new { reset_profile = activeProfile }, cancel.Token);
        if (effects.Any(e => e.Type == "screen")) await LightScreen.NoteAsync(cancel.Token);
        Say(answer?.Done == true ? "Profile reset" : answer?.Message ?? "Refused", answer?.Done == true ? "NetworkAllowed" : "TransferWarn");
        await LoadProfileAsync(activeProfile);
    }

    async Task ImportAsync()
    {
        var started = Started();
        var dlg = new OpenFileDialog { Title = "Import keyboard light profile", Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        var (imported, error) = LightProfileFile.ReadFile(dlg.FileName);
        if (error != null) { Say(error, "RiskHigh"); return; }
        if (Changed(started)) return;
        await CommitProfileAsync([.. imported]);
    }

    void Export()
    {
        var shown = effects.ToArray(); // as named in the dialog
        var dlg = new SaveFileDialog { Title = "Export keyboard light profile", Filter = "JSON files (*.json)|*.json", FileName = $"profile-{activeProfile}.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, LightProfileFile.Format(shown));
            Say("Exported", "NetworkAllowed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(ex.Message, "RiskHigh"); }
    }

    internal async Task PollStateAsync()
    {
        if (pollingState || closed || !IsVisible || WindowState == WindowState.Minimized) return;
        pollingState = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (await KeyboardLightsClient.StateAsync(cancel.Token) is { } cols && !closed)
                map.SetColours(cols);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
        finally { pollingState = false; }
    }

    async Task PollStatusAsync()
    {
        if (pollingStatus || closed || !IsVisible || WindowState == WindowState.Minimized) return;
        pollingStatus = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (await KeyboardLightsClient.ActiveAsync(cancel.Token) is { } now && !closed)
            {
                if (!brightnessSlider.IsMouseCaptureWithin && !brightDebounce.IsEnabled)
                {
                    filling = true;
                    try { brightnessSlider.Value = Math.Clamp(now.Brightness, 0, 9); }
                    finally { filling = false; }
                }
                if (now.Profile is >= 1 and <= 6 && now.Profile != activeProfile) await LoadProfileAsync(now.Profile);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
        finally { pollingStatus = false; }
    }

    void Say(string text, string tone)
    {
        resultPanel.Children.Clear();
        if (!string.IsNullOrEmpty(text)) resultPanel.Children.Add(PerformanceDetailBar.Chip(text, tone));
    }
}
