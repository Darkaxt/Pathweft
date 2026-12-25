using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

// LN-16 (docs/LENOVO.md): Settings, Lights page for Windows Dynamic Lighting (HID LampArray) devices.
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Pages/LampArrayRGBKeyboardPage.xaml.cs.
internal sealed class LampsView : ContentControl
{
    const long MaxImportBytes = 1024 * 1024;

    readonly StackPanel page = new();
    readonly WrapPanel chips = new() { Margin = new(0, 0, 0, 8) };
    readonly WrapPanel result = new() { Margin = new(0, 0, 0, 6) };
    readonly StackPanel globalPanel = new() { Margin = new(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    readonly Slider brightnessSlider = new() { Minimum = 0, Maximum = 100, Width = 180, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock brightnessText = new() { Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly Slider speedSlider = new() { Minimum = 10, Maximum = 500, Width = 180, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock speedText = new() { Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox smoothBox = new() { Content = "Smooth changes", Margin = new(0, 4, 0, 0) };
    readonly StackPanel devicesPanel = new();
    readonly DispatcherTimer stateTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Dictionary<string, DispatcherTimer> later = [];

    readonly Dictionary<string, DeviceSection> sections = new(StringComparer.Ordinal);
    LampsStatusInfo status;
    bool filling, pollingState, refreshing;

#if DEBUG
    internal Func<Task<LampsStatusInfo>> StatusForVerification;
    internal Func<string, Task<LampMapInfo>> MapForVerification;
    internal Func<string, Task<LampEffectsInfo>> EffectsForVerification;
    internal Func<string, Task<Color[]>> StateForVerification;
    internal Func<object, Task<LampsAnswer>> SetForVerification;
    internal Func<string, string, Task<LampsAnswer>> FileForVerification;
    internal Func<bool> DynamicLightingOnForVerification;
    internal LampsStatusInfo StatusNowForVerification => status;
    internal Task RefreshNowForVerification() => RefreshAsync();
    internal Task PollNowForVerification() => PollStateAsync();
    internal void SetBrightnessForVerification(int value) => brightnessSlider.Value = value;
#endif

    sealed class DeviceSection
    {
        public string Id;
        public StackPanel Root;
        public WrapPanel StatusChips;
        public CheckBox EnableBox;
        public StackPanel Body;
        public LightMap Map;
        public TextBlock Chosen;
        public void ShowChosen()
        {
            int all = MapInfo?.Lamps.Length ?? 0, some = Map.Selected.Count;
            Chosen.Text = all == 0 ? "" : some == 0 ? "No lights chosen: click one, or drag over several" : $"{some} of {all} lights chosen for the next effect";
        }
        public StackPanel EffectsList;
        public LampMapInfo MapInfo;
        public LampEffectsInfo EffectsInfo;
    }

    internal LampsView()
    {
        Focusable = false;
        Content = page;
        AutomationProperties.SetName(this, "Lights");
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");

        AutomationProperties.SetName(chips, "Dynamic Lighting status");
        page.Children.Add(chips);
        AutomationProperties.SetName(result, "Lights change result");
        page.Children.Add(result);

        BuildGlobalControls();
        page.Children.Add(globalPanel);
        page.Children.Add(devicesPanel);

        stateTimer.Tick += (_, _) => _ = PollStateAsync();
        statusTimer.Tick += (_, _) => _ = RefreshStatusOnlyAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { statusTimer.Start(); _ = RefreshAsync(); }
            else { statusTimer.Stop(); stateTimer.Stop(); }
        };
    }

    void Later(string key, Action action)
    {
        if (later.Remove(key, out var running)) running.Stop();
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        wait.Tick += (_, _) => { wait.Stop(); later.Remove(key); action(); };
        later[key] = wait;
        wait.Start();
    }

    void BuildGlobalControls()
    {
        AutomationProperties.SetName(brightnessSlider, "Brightness");
        AutomationProperties.SetName(speedSlider, "Speed");
        AutomationProperties.SetName(smoothBox, "Smooth changes");

        brightnessSlider.ValueChanged += (_, _) =>
        {
            int val = (int)Math.Round(brightnessSlider.Value);
            brightnessText.Text = $"{val}%";
            if (!filling) Later("brightness", () => _ = SendSetAsync(new { brightness = val }));
        };
        speedSlider.ValueChanged += (_, _) =>
        {
            int val = (int)Math.Round(speedSlider.Value);
            speedText.Text = $"{val}%";
            if (!filling) Later("speed", () => _ = SendSetAsync(new { speed = val }));
        };
        smoothBox.Click += (_, _) =>
        {
            if (!filling) _ = SendSetAsync(new { smooth = smoothBox.IsChecked == true });
        };

        var bRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { brightnessSlider, brightnessText } };
        var sRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { speedSlider, speedText } };
        globalPanel.Children.Add(new TextBlock { Text = "All lights", FontWeight = FontWeights.SemiBold, Margin = new(0, 4, 0, 6) });
        globalPanel.Children.Add(Row("Brightness", bRow));
        globalPanel.Children.Add(Row("Speed", sRow));
        globalPanel.Children.Add(smoothBox);
    }

    static bool IsWindowsDynamicLightingOn()
    {
        try
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Lighting", "AmbientLightingEnabled", 0);
            return v is int i && i == 1;
        }
        catch (Exception) { return false; }
    }

    void UpdateDynamicLightingChip()
    {
        chips.Children.Clear();
#if DEBUG
        bool winOn = DynamicLightingOnForVerification != null ? DynamicLightingOnForVerification() : IsWindowsDynamicLightingOn();
#else
        bool winOn = IsWindowsDynamicLightingOn();
#endif
        if (!winOn) return;
        chips.Children.Add(PerformanceDetailBar.Chip("Windows Dynamic Lighting is on and sets the same lights.", "TransferWarn"));
        var open = new Button { Content = "Windows Dynamic Lighting", Margin = new(6, 0, 0, 0), Padding = new(8, 2, 8, 2) };
        open.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(open, "Open Windows Dynamic Lighting settings");
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:personalization-lighting") { UseShellExecute = true }); }
            catch (Exception ex) { ShowResult("Could not open Windows Settings: " + ex.Message, "RiskHigh"); }
        };
        chips.Children.Add(open);
    }

    async Task RefreshStatusOnlyAsync()
    {
        if (refreshing) return;
        refreshing = true;
        try
        {
            UpdateDynamicLightingChip();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
#if DEBUG
            var s = StatusForVerification != null ? await StatusForVerification() : await LampsClient.StatusAsync(cts.Token);
#else
            var s = await LampsClient.StatusAsync(cts.Token);
#endif
            if (s == null) return;
            status = s;
            ApplyStatus(s);
            UpdatePolling();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
        finally { refreshing = false; }
    }

    async Task RefreshAsync()
    {
        UpdateDynamicLightingChip();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
#if DEBUG
            var s = StatusForVerification != null ? await StatusForVerification() : await LampsClient.StatusAsync(cts.Token);
#else
            var s = await LampsClient.StatusAsync(cts.Token);
#endif
            if (s == null) return;
            status = s;
            ApplyStatus(s);
            foreach (var d in s.Devices.Where(x => x.On))
                await LoadDeviceDetailsAsync(d.Id, cts.Token);
            UpdatePolling();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            ShowResult(ex.Message, "RiskHigh");
        }
    }

    void ApplyStatus(LampsStatusInfo s)
    {
        filling = true;
        try
        {
            bool anyOn = s.Devices.Any(d => d.On);
            globalPanel.Visibility = anyOn ? Visibility.Visible : Visibility.Collapsed;
            if (!brightnessSlider.IsMouseCaptureWithin && !later.ContainsKey("brightness")) { brightnessSlider.Value = s.Brightness; brightnessText.Text = $"{s.Brightness}%"; }
            if (!speedSlider.IsMouseCaptureWithin && !later.ContainsKey("speed")) { speedSlider.Value = s.Speed; speedText.Text = $"{s.Speed}%"; }
            smoothBox.IsChecked = s.Smooth;

            var keep = new HashSet<string>(s.Devices.Select(d => d.Id), StringComparer.Ordinal);
            foreach (var gone in sections.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                devicesPanel.Children.Remove(sections[gone].Root);
                sections.Remove(gone);
            }

            foreach (var d in s.Devices)
            {
                if (!sections.TryGetValue(d.Id, out var sec))
                {
                    sec = BuildDeviceSection(d);
                    sections[d.Id] = sec;
                    devicesPanel.Children.Add(sec.Root);
                }
                sec.StatusChips.Children.Clear();
                if (!d.Connected)
                    sec.StatusChips.Children.Add(PerformanceDetailBar.Chip("Disconnected", "TransferWarn"));
                if (!string.IsNullOrWhiteSpace(d.Error))
                    sec.StatusChips.Children.Add(PerformanceDetailBar.Chip(d.Error, "RiskHigh"));
                sec.EnableBox.IsChecked = d.On;
                sec.Body.Visibility = d.On ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally { filling = false; }
    }

    DeviceSection BuildDeviceSection(LampDeviceInfo d)
    {
        var root = new StackPanel { Margin = new(0, 0, 0, 14) };
        root.Children.Add(new TextBlock { Text = d.Name, FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 4) });
        var statusChips = new WrapPanel { Margin = new(0, 0, 0, 4) };
        AutomationProperties.SetName(statusChips, $"{d.Name} status");
        root.Children.Add(statusChips);

        var enable = new CheckBox { Content = "Set by Pathweft", Margin = new(0, 2, 0, 6) };
        AutomationProperties.SetName(enable, $"Set {d.Name} by Pathweft");
        enable.Click += async (_, _) =>
        {
            if (filling) return;
            if (enable.IsChecked == true)
                try { await Ambient.AmbientOwner.GiveUpAsync(Ambient.AmbientClient.Shared, d); } // AMB-22: one writer
                catch (InvalidOperationException ex) { ShowResult(ex.Message, "RiskHigh"); await RefreshAsync(); return; }
            await SendSetAsync(new { id = d.Id, on = enable.IsChecked == true }, effects: true);
            await RefreshAsync();
        };
        root.Children.Add(enable);

        var body = new StackPanel { Visibility = Visibility.Collapsed };
        var map = new LightMap { Height = 180, Margin = new(0, 4, 0, 6) };
        AutomationProperties.SetName(map, $"{d.Name} lights map");
        body.Children.Add(map);

        var selBar = new WrapPanel { Margin = new(0, 0, 0, 8) };
        selBar.Children.Add(ActionButton("All", $"Select all lights on {d.Name}", () => map.SelectAll()));
        selBar.Children.Add(ActionButton("None", $"Clear light selection on {d.Name}", () => map.SelectNone()));
        selBar.Children.Add(ActionButton("Add effect", $"Add effect for chosen lights on {d.Name}", () => _ = AddEffectAsync(d.Id)));
        selBar.Children.Add(ActionButton("Import", $"Import lighting file for {d.Name}", () => _ = ImportAsync(d.Id)));
        selBar.Children.Add(ActionButton("Export", $"Export lighting file for {d.Name}", () => Export(d.Id)));
        body.Children.Add(selBar);
        var chosen = new TextBlock { FontSize = 11, Margin = new(0, -4, 0, 8) };
        chosen.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        body.Children.Add(chosen);

        var effectsList = new StackPanel();
        AutomationProperties.SetName(effectsList, $"{d.Name} effects");
        body.Children.Add(effectsList);

        root.Children.Add(body);
        AutomationProperties.SetName(root, d.Name);
        var section = new DeviceSection { Id = d.Id, Root = root, StatusChips = statusChips, EnableBox = enable, Body = body, Map = map, Chosen = chosen, EffectsList = effectsList };
        map.SelectionChanged += section.ShowChosen;
        return section;
    }

    async Task LoadDeviceDetailsAsync(string id, CancellationToken cancel)
    {
        if (!sections.TryGetValue(id, out var sec)) return;
#if DEBUG
        var map = MapForVerification != null ? await MapForVerification(id) : await LampsClient.MapAsync(id, cancel);
        var eff = EffectsForVerification != null ? await EffectsForVerification(id) : await LampsClient.EffectsAsync(id, cancel);
#else
        var map = await LampsClient.MapAsync(id, cancel);
        var eff = await LampsClient.EffectsAsync(id, cancel);
#endif
        if (map != null)
        {
            sec.MapInfo = map;
            sec.Map.SetSpots(BuildSpots(map.Lamps), new Rect(0, 0, map.Width, map.Height));
            sec.ShowChosen();
        }
        if (eff != null)
        {
            sec.EffectsInfo = eff;
            RenderEffects(sec);
        }
    }

    /// LN-18: every light at one size, from the two nearest ones (4..18 mm), centred on its position.
    internal static List<LightSpot> BuildSpots(LampPointInfo[] lamps)
    {
        double nearest = double.MaxValue;
        for (int i = 0; i < lamps.Length; i++)
            for (int j = i + 1; j < lamps.Length; j++)
            {
                double dx = lamps[i].X - lamps[j].X, dy = lamps[i].Y - lamps[j].Y, dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 0.1 && dist < nearest) nearest = dist;
            }
        double size = nearest < double.MaxValue ? Math.Clamp(nearest * 0.85, 4, 18) : 12;
        return lamps.Select(l => new LightSpot(l.N, l.X - size / 2, l.Y - size / 2, size, size, KeyLabel(l.Key))).ToList();
    }

    /// HID Keyboard/Keypad usage code (Page 0x07) to short key label.
    static string KeyLabel(int usage) => usage switch
    {
        >= 0x04 and <= 0x1D => ((char)('A' + (usage - 0x04))).ToString(),
        >= 0x1E and <= 0x26 => ((char)('1' + (usage - 0x1E))).ToString(),
        0x27 => "0",
        0x28 => "Enter",
        0x29 => "Esc",
        0x2A => "Bksp",
        0x2B => "Tab",
        0x2C => "Space",
        0x2D => "-",
        0x2E => "=",
        0x2F => "[",
        0x30 => "]",
        0x31 => "\\",
        0x33 => ";",
        0x34 => "'",
        0x35 => "`",
        0x36 => ",",
        0x37 => ".",
        0x38 => "/",
        0x39 => "Caps",
        >= 0x3A and <= 0x45 => "F" + (usage - 0x39),
        0x46 => "PrtSc",
        0x47 => "ScrLk",
        0x48 => "Pause",
        0x49 => "Ins",
        0x4A => "Home",
        0x4B => "PgUp",
        0x4C => "Del",
        0x4D => "End",
        0x4E => "PgDn",
        0x4F => "→",
        0x50 => "←",
        0x51 => "↓",
        0x52 => "↑",
        0xE0 or 0xE4 => "Ctrl",
        0xE1 or 0xE5 => "Shift",
        0xE2 or 0xE6 => "Alt",
        0xE3 or 0xE7 => "Win",
        _ => null,
    };

    void RenderEffects(DeviceSection sec)
    {
        sec.EffectsList.Children.Clear();
        if (sec.EffectsInfo == null) return;
        for (int i = 0; i < sec.EffectsInfo.Effects.Length; i++)
        {
            int idx = i;
            var e = sec.EffectsInfo.Effects[i];
            sec.EffectsList.Children.Add(EffectRow(sec, e, $"{e.Lamps?.Length ?? 0} lights", isRest: false, idx));
        }
        sec.EffectsList.Children.Add(EffectRow(sec, sec.EffectsInfo.Rest, "All other lights", isRest: true, -1));
    }

    Border EffectRow(DeviceSection sec, LampEffectItem e, string countText, bool isRest, int index)
    {
        var border = new Border { BorderThickness = new(1), CornerRadius = new(6), Padding = new(8, 6, 8, 6), Margin = new(0, 0, 0, 6), Cursor = Cursors.Hand };
        border.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        border.MouseLeftButtonDown += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject dep && FindParentButton(dep) != null) return;
            if (!isRest) sec.Map.Select(e.Lamps ?? []);
            else if (sec.MapInfo != null && sec.EffectsInfo != null)
            {
                var used = new HashSet<int>(sec.EffectsInfo.Effects.SelectMany(x => x.Lamps ?? []));
                sec.Map.Select(sec.MapInfo.Lamps.Select(l => l.N).Where(n => !used.Contains(n)));
            }
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = LampsClient.EffectName(e.Type), FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        foreach (string hex in (e.Colours ?? []).Take(6))
        {
            left.Children.Add(new Border
            {
                Width = 14, Height = 14, CornerRadius = new(3), Margin = new(0, 0, 4, 0),
                Background = new SolidColorBrush(LampsClient.ParseHex(hex)),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        left.Children.Add(new TextBlock { Text = countText, Opacity = 0.75, Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        grid.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(ActionButton("Edit", $"Edit {LampsClient.EffectName(e.Type)} effect", () => _ = EditEffectAsync(sec.Id, isRest, index)));
        if (!isRest)
            right.Children.Add(ActionButton("Delete", $"Delete {LampsClient.EffectName(e.Type)} effect", () => _ = DeleteEffectAsync(sec.Id, index)));
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        border.Child = grid;
        return border;
    }

    static Button FindParentButton(DependencyObject obj)
    {
        while (obj != null)
        {
            if (obj is Button b) return b;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return null;
    }

    async Task AddEffectAsync(string id)
    {
        if (!sections.TryGetValue(id, out var sec) || sec.EffectsInfo == null) return;
        var chosen = sec.Map.Selected.OrderBy(n => n).ToArray();
        if (chosen.Length == 0) { ShowResult("Select at least one light first.", "TransferWarn"); return; }
        var choice = LightEffectDialog.Choose(Window.GetWindow(this), "Add effect", LampsClient.EffectKinds, new("static", 0, "right", ["FFFFFF"], false, false));
        if (choice == null) return;
        var next = sec.EffectsInfo.Effects.Append(new LampEffectItem(choice.Type, choice.Colours, choice.Direction, chosen)).ToArray();
        await SaveEffectsAsync(id, next, sec.EffectsInfo.Rest);
    }

    async Task EditEffectAsync(string id, bool isRest, int index)
    {
        if (!sections.TryGetValue(id, out var sec) || sec.EffectsInfo == null) return;
        var cur = isRest ? sec.EffectsInfo.Rest : sec.EffectsInfo.Effects[index];
        var choice = LightEffectDialog.Choose(Window.GetWindow(this), "Edit effect", LampsClient.EffectKinds,
            new(cur.Type, 0, cur.Direction ?? "right", cur.Colours ?? ["FFFFFF"], false, false));
        if (choice == null) return;
        if (isRest)
        {
            await SaveEffectsAsync(id, sec.EffectsInfo.Effects, new(choice.Type, choice.Colours, choice.Direction, null));
        }
        else
        {
            var next = sec.EffectsInfo.Effects.ToArray();
            next[index] = new(choice.Type, choice.Colours, choice.Direction, cur.Lamps);
            await SaveEffectsAsync(id, next, sec.EffectsInfo.Rest);
        }
    }

    async Task DeleteEffectAsync(string id, int index)
    {
        if (!sections.TryGetValue(id, out var sec) || sec.EffectsInfo == null) return;
        var next = sec.EffectsInfo.Effects.Where((_, i) => i != index).ToArray();
        await SaveEffectsAsync(id, next, sec.EffectsInfo.Rest);
    }

    async Task SaveEffectsAsync(string id, LampEffectItem[] effects, LampEffectItem rest)
    {
        await SendSetAsync(new
        {
            id,
            effects = effects.Select(e => new { type = e.Type, colours = e.Colours, direction = e.Direction, lamps = e.Lamps }).ToArray(),
            rest = new { type = rest.Type, colours = rest.Colours, direction = rest.Direction },
        }, effects: true);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await LoadDeviceDetailsAsync(id, cts.Token);
    }

    async Task ImportAsync(string id)
    {
        var dlg = new OpenFileDialog { Title = "Import lighting settings", Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var fi = new FileInfo(dlg.FileName);
            if (fi.Length > MaxImportBytes)
            {
                ShowResult("The selected file is larger than 1 MB.", "RiskHigh");
                return;
            }
            string text = File.ReadAllText(dlg.FileName);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
#if DEBUG
            var ans = FileForVerification != null ? await FileForVerification(id, text) : await LampsClient.FileAsync(id, text, cts.Token);
#else
            var ans = await LampsClient.FileAsync(id, text, cts.Token);
#endif
            string tone = !ans.Ok || ans.Outcome is "refused" or "failed" ? "RiskHigh"
                : ans.Message.Contains("left out", StringComparison.OrdinalIgnoreCase) ? "TransferWarn"
                : "NetworkAllowed";
            ShowResult(string.IsNullOrEmpty(ans.Message) ? "Imported." : ans.Message, tone);
            if (ans.Ok)
            {
#if DEBUG
                if (FileForVerification == null)
#endif
                    _ = LightScreen.NoteAsync(CancellationToken.None);
            }
            await RefreshAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            ShowResult(ex.Message, "RiskHigh");
        }
    }

    void Export(string id)
    {
        if (!sections.TryGetValue(id, out var sec) || sec.EffectsInfo == null || status == null) return;
        var dlg = new SaveFileDialog { Title = "Export lighting settings", Filter = "JSON files (*.json)|*.json", FileName = "lights.json" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var payload = new
            {
                brightness = status.Brightness,
                speed = status.Speed,
                smooth = status.Smooth,
                effects = sec.EffectsInfo.Effects.Select(e => new { type = e.Type, colours = e.Colours, direction = e.Direction, lamps = e.Lamps }).ToArray(),
                rest = new { type = sec.EffectsInfo.Rest.Type, colours = sec.EffectsInfo.Rest.Colours, direction = sec.EffectsInfo.Rest.Direction },
            };
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            ShowResult("Exported.", "NetworkAllowed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowResult(ex.Message, "RiskHigh"); }
    }

    /// effects: the effects in use change, so the helper is told whether one shows the screen (LN-14).
    async Task SendSetAsync(object fields, bool effects = false)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
#if DEBUG
            var ans = SetForVerification != null ? await SetForVerification(fields) : await LampsClient.SetAsync(fields, cts.Token);
#else
            var ans = await LampsClient.SetAsync(fields, cts.Token);
#endif
            if (!ans.Ok || ans.Outcome is "refused" or "failed")
                ShowResult(string.IsNullOrEmpty(ans.Message) ? "The change was refused." : ans.Message, "RiskHigh");
            else
            {
                if (!string.IsNullOrEmpty(ans.Message)) ShowResult(ans.Message, "NetworkAllowed");
#if DEBUG
                if (SetForVerification != null) return;
#endif
                if (effects) await LightScreen.NoteAsync(cts.Token);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            ShowResult(ex.Message, "RiskHigh");
        }
    }

    void UpdatePolling()
    {
        bool active = IsVisible && status?.Devices.Any(d => d.On) == true;
        if (active && !stateTimer.IsEnabled) stateTimer.Start();
        else if (!active && stateTimer.IsEnabled) stateTimer.Stop();
    }

    async Task PollStateAsync()
    {
        if (pollingState || status == null) return;
        pollingState = true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            foreach (var d in status.Devices.Where(x => x.On))
            {
                if (!sections.TryGetValue(d.Id, out var sec)) continue;
#if DEBUG
                var colours = StateForVerification != null ? await StateForVerification(d.Id) : await LampsClient.StateAsync(d.Id, cts.Token);
#else
                var colours = await LampsClient.StateAsync(d.Id, cts.Token);
#endif
                if (colours == null) continue;
                var map = new Dictionary<int, Color>(colours.Length);
                for (int i = 0; i < colours.Length; i++) map[i] = colours[i];
                sec.Map.SetColours(map);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
        finally { pollingState = false; }
    }

    void ShowResult(string message, string tone)
    {
        result.Children.Clear();
        if (!string.IsNullOrWhiteSpace(message))
            result.Children.Add(PerformanceDetailBar.Chip(message, tone));
    }

    static Button ActionButton(string text, string name, Action click)
    {
        var b = new Button { Content = text, Margin = new(0, 0, 6, 4), Padding = new(8, 3, 8, 3) };
        b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    static Grid Row(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }
}
