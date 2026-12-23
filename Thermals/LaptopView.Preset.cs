using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Thermals;

// LN-03 (docs/LENOVO.md): the Custom preset card: the preset's name, its limits as sliders within the firmware's ranges, full speed or
// the fan table, and Save, Apply, Import. Edits stay here until Save or Apply.
internal sealed partial class LaptopView
{
    readonly ComboBox presetBox = Combo("Custom preset");
    readonly Button apply = new() { Content = "Apply" }, save = new() { Content = "Save" }, undo = new() { Content = "Undo changes" }, add = new() { Content = "New preset" },
        rename = new() { Content = "Rename" }, copy = new() { Content = "Duplicate" }, remove = new() { Content = "Delete" }, importToolkit = new() { Content = "Import from Legion Toolkit" },
        resetFans = new() { Content = "Reset fan table" };
    readonly ComboBox startFromBox = Combo("Start from mode");
    readonly CheckBox keep = new() { Content = "Keep my preset applied", Margin = new(0, 0, 0, 8), ToolTip = "Writes the preset whenever the laptop enters Custom mode, also with Fn+Q, and after sleep or a restart" },
        fullSpeed = new() { Content = "Fans at full speed", Margin = new(0, 8, 0, 6) };
    readonly WrapPanel presetState = new() { Margin = new(0, 0, 0, 4) };
    readonly StackPanel limitRows = new();
    readonly Dictionary<string, (Slider Slider, TextBlock Text, LaptopLimitInfo Limit)> limitSliders = [];
    readonly FanTableChart fanTable = new() { Height = 170, Margin = new(0, 4, 0, 0) };
    readonly StackPanel presetBody = new();
    readonly Border presetPlan = new();
    string presetPlanFor;
    StackPanel presetCard;
    string limitShape, shownPreset, draftId, draftName, draftBaseStamp;
    bool presetDirty;

#if DEBUG
    internal Slider LimitForVerification(string id) => limitSliders.TryGetValue(id, out var s) ? s.Slider : null;
    internal FanTableChart FanTableForVerification => fanTable;
    internal Button ButtonForVerification(string name) => new[] { apply, save, undo, add, rename, copy, remove, importToolkit }.First(b => (string)b.Content == name);
    internal ComboBox PresetsForVerification => presetBox;
    internal CheckBox KeepForVerification => keep;
    internal string[] PresetChipsForVerification => presetState.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
#endif

    LaptopPresetInfo Shown => info?.Config?.Presets.FirstOrDefault(p => p.Id == draftId) ?? (presetDirty ? null : info?.Config?.ActivePreset);

    static string PresetStamp(LaptopPresetInfo p) => p == null ? "" : p.Id + "|" + p.Name + "|" + string.Join(",", p.Values.OrderBy(v => v.Key).Select(v => v.Key + "=" + v.Value)) + "|" + string.Join(",", p.FanTable ?? []) + "|" + p.FullSpeed;

    void BuildPreset()
    {
        var tools = new WrapPanel();
        presetBox.MinWidth = 180; presetBox.Margin = new(0, 0, 8, 6);
        Picked(presetBox, id => _ = PickPreset(id));
        tools.Children.Add(presetBox);
        foreach (var b in new[] { apply, save, undo, add, rename, copy, remove, importToolkit })
        {
            b.SetResourceReference(StyleProperty, "AuxiliaryAction");
            b.Margin = new(0, 0, 8, 6);
            AutomationProperties.SetName(b, (string)b.Content);
            tools.Children.Add(b);
        }
        apply.ToolTip = "Saves the preset and writes it to the laptop; it must be in Custom mode";
        save.ToolTip = "Keeps the changes without writing them to the laptop";
        importToolkit.ToolTip = "Adds the presets saved in Lenovo Legion Toolkit";
        apply.Click += (_, _) => _ = ApplyPreset();
        save.Click += (_, _) => _ = SaveDraft(Edited());
        undo.Click += (_, _) => { presetDirty = false; shownPreset = null; draftId = null; if (info != null) Show(info); };
        add.Click += (_, _) => _ = NewPreset(null);
        copy.Click += (_, _) => _ = NewPreset(Edited());
        rename.Click += (_, _) => _ = RenamePreset();
        remove.Click += (_, _) => { if (Shown is { } p && Choose($"Delete the preset \"{p.Name}\"?", "The laptop keeps the values it has now.", "Delete", "Cancel") == 0) { presetDirty = false; draftId = null; _ = DeletePreset(p.Id); } };
        importToolkit.Click += (_, _) => _ = ImportPresets();
        Switched(keep, "keep_preset");
        AutomationProperties.SetName(fullSpeed, "Fans at full speed");
        fullSpeed.Click += (_, _) => { fanTable.IsEnabled = fullSpeed.IsChecked != true; Edit(); };
        fanTable.Changed += Edit;
        resetFans.SetResourceReference(StyleProperty, "AuxiliaryAction");
        resetFans.Margin = new(0, 6, 8, 4);
        AutomationProperties.SetName(resetFans, "Reset fan table to default");
        resetFans.Click += (_, _) =>
        {
            // MODE-02: donor GetDefaultFanTableAsync() is [1..10].
            fanTable.Set([1, 2, 3, 4, 5, 6, 7, 8, 9, 10], info?.FanMinimum ?? LaptopInfo.None.FanMinimum ?? [1, 1, 1, 1, 1, 1, 1, 1, 3, 5], info?.Fans ?? []);
            Edit();
        };
        startFromBox.MinWidth = 150; startFromBox.Margin = new(0, 6, 8, 4);
        startFromBox.Visibility = Visibility.Collapsed;
        Picked(startFromBox, mode => { if (!string.IsNullOrEmpty(mode)) { _ = LoadModeDefaults(mode); startFromBox.SelectedIndex = 0; } });
        var presetExtras = new WrapPanel();
        presetExtras.Children.Add(startFromBox);
        presetExtras.Children.Add(resetFans);
        AutomationProperties.SetName(presetState, "Preset state");
        presetBody.Children.Add(limitRows); presetBody.Children.Add(presetPlan); presetBody.Children.Add(presetExtras); presetBody.Children.Add(fullSpeed); presetBody.Children.Add(fanTable);
        var panel = new StackPanel();
        panel.Children.Add(tools); panel.Children.Add(keep); panel.Children.Add(presetState); panel.Children.Add(presetBody);
        presetCard = Section("Custom mode", panel);
        page.Children.Add(presetCard);
    }

    void Edit() { if (filling) return; presetDirty = true; PresetButtons(); }

    async Task LoadModeDefaults(string mode)
    {
        try
        {
            var answer = await LaptopClient.PresetAsync(new { action = "defaults", mode }, CancellationToken.None);
            if (answer == null || !answer.Done || answer.Values == null)
            {
                Say(answer?.Message ?? "Could not read mode defaults.", "RiskHigh");
                return;
            }
            filling = true;
            try
            {
                foreach (var (id, v) in answer.Values)
                {
                    if (limitSliders.TryGetValue(id, out var entry))
                        entry.Slider.Value = Math.Clamp(v, entry.Slider.Minimum, entry.Slider.Maximum);
                }
            }
            finally { filling = false; }
            Edit();
        }
        catch (Exception ex)
        {
            Say("Could not read mode defaults: " + ex.Message, "RiskHigh");
        }
    }

    void PresetButtons()
    {
        var p = Shown;
        bool hasDraft = p != null || presetDirty && draftId != null;
        bool held = info?.Holder != null, custom = info?.Mode == "custom";
        save.Visibility = undo.Visibility = presetDirty ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in new[] { rename, copy, remove }) b.Visibility = p != null ? Visibility.Visible : Visibility.Collapsed;
        apply.Visibility = presetBody.Visibility = keep.Visibility = hasDraft ? Visibility.Visible : Visibility.Collapsed;
        apply.IsEnabled = custom && !held;
        importToolkit.Visibility = LaptopClient.ToolkitPresets is { } file && File.Exists(file) ? Visibility.Visible : Visibility.Collapsed;
        presetState.Children.Clear();
        if (!hasDraft) return;
        void Chip(string text, string tone) => presetState.Children.Add(PerformanceDetailBar.Chip(text, tone));
        if (presetDirty) Chip("Not saved", "TransferWarn");
        if (presetDirty && p == null) Chip("Deleted elsewhere", "TransferWarn");
        if (presetDirty && info?.Config?.ActivePreset is { } active && active.Id != draftId) Chip("Active: " + active.Name, "Muted");
        switch (info.PresetState)
        {
            case "applied": Chip("In the laptop", "NetworkAllowed"); break;
            case "partial":
                if (info.PresetFailed.Length > 0) Chip("In the laptop, except " + string.Join(", ", info.PresetFailed.Select(LaptopClient.LimitName)), "RiskHigh");
                if (info.PresetUnverified is { Length: > 0 } unv) Chip("Set; " + string.Join(", ", unv.Select(LaptopClient.LimitName)) + " could not be checked", "TransferWarn");
                if (info.PresetFailed.Length == 0 && (info.PresetUnverified == null || info.PresetUnverified.Length == 0)) Chip("Partly in the laptop", "TransferWarn");
                break;
            case "held": Chip("Waits until " + info.Holder + " is closed", "TransferWarn"); break;
            case "outside_custom": Chip("Used in Custom mode", "Muted"); break;
            default: Chip("Not in the laptop yet", "Muted"); break;
        }
    }

    void ShowPreset()
    {
        presetCard.Visibility = info.PresetsSupported ? Visibility.Visible : Visibility.Collapsed;
        if (!info.PresetsSupported) return;
        BuildLimits();
        var c = info.Config;
        if (!presetDirty) draftId = c.ActivePreset?.Id;
        var names = c.Presets.Select(p => new Choice(p.Id, p.Name)).ToArray();
        if (!presetBox.IsDropDownOpen) Fill(presetBox, names, draftId ?? c.ActivePreset?.Id);
        presetBox.Visibility = names.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        keep.IsChecked = c.KeepPreset;
        var defModes = info.DefaultModes ?? [];
        if (defModes.Length > 0)
        {
            var choices = new List<Choice> { new("", "Start from...") };
            foreach (string m in defModes) choices.Add(new(m, LaptopClient.ModeName(m) + " defaults"));
            if (!startFromBox.IsDropDownOpen) Fill(startFromBox, choices, "");
            startFromBox.Visibility = Visibility.Visible;
        }
        else
        {
            startFromBox.Visibility = Visibility.Collapsed;
        }
        var preset = Shown;
        string stamp = PresetStamp(preset);
        if (preset != null && !presetDirty && stamp != shownPreset)
        {
            shownPreset = stamp;
            draftId = preset.Id;
            draftName = preset.Name;
            draftBaseStamp = stamp;
            foreach (var (id, row) in limitSliders)
                SetLimit(row, preset.Values.TryGetValue(id, out int v) ? v : row.Limit.Default ?? row.Limit.Value);
            fullSpeed.IsChecked = preset.FullSpeed;
            fanTable.Set(preset.FanTable ?? info.FanTable ?? [1, 2, 3, 4, 5, 6, 7, 8, 9, 10], info.FanMinimum, info.Fans);
            fanTable.IsEnabled = !preset.FullSpeed;
        }
        if (presetPlanFor != draftId)
        {
            presetPlanFor = draftId;
            presetPlan.Child = draftId == null ? null : modePlans.CreatePresetPlanRow(draftId);
        }
        fanTable.Visibility = info.Fans.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        fullSpeed.Visibility = info.FullSpeed != null ? Visibility.Visible : Visibility.Collapsed;
        PresetButtons();
    }

    void BuildLimits()
    {
        string shape = string.Join("|", info.Limits.Select(l => $"{l.Id}:{l.Min}:{l.Max}:{l.Step}:{string.Join(",", l.Steps)}"));
        if (shape == limitShape) return;
        limitShape = shape; shownPreset = null;
        limitRows.Children.Clear(); limitSliders.Clear();
        foreach (var known in LaptopClient.Limits)
        {
            if (info.Limits.FirstOrDefault(l => l.Id == known.Id) is not { } limit) continue;
            bool list = limit.Steps.Length > 0;
            var slider = new Slider { Minimum = list ? 0 : limit.Min, Maximum = list ? limit.Steps.Length - 1 : limit.Max, TickFrequency = list ? 1 : limit.Step, IsSnapToTickEnabled = true, SmallChange = list ? 1 : limit.Step, Width = 170, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(slider, known.Name);
            var text = new TextBlock { MinWidth = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            var both = new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, text } };
            var row = Row(known.Name, both, known.Tip + (limit.Default is int d ? $". The firmware's default is {d}{known.Unit}" : ""));
                        limitSliders[known.Id] = (slider, text, limit);
            slider.ValueChanged += (_, _) => { text.Text = Value(slider, limit) + known.Unit; Edit(); };
            limitRows.Children.Add(row);
        }
    }

    static int Value(Slider slider, LaptopLimitInfo limit) => limit.Steps.Length > 0 ? limit.Steps[Math.Clamp((int)slider.Value, 0, limit.Steps.Length - 1)] : (int)slider.Value;
    static void SetLimit((Slider Slider, TextBlock Text, LaptopLimitInfo Limit) row, int value)
    {
        row.Slider.Value = row.Limit.Steps.Length > 0 ? Array.IndexOf(row.Limit.Steps, row.Limit.Steps.MinBy(s => Math.Abs(s - value))) : value;
        string unit = LaptopClient.Limits.First(l => l.Id == row.Limit.Id).Unit;
        row.Text.Text = Value(row.Slider, row.Limit) + unit;
    }

    LaptopPresetInfo Edited() => new(draftId ?? Shown?.Id, draftName ?? Shown?.Name ?? "Custom", limitSliders.ToDictionary(l => l.Key, l => Value(l.Value.Slider, l.Value.Limit)), info.Fans.Length > 0 ? fanTable.Levels : null, fullSpeed.IsChecked == true);

    Task<LaptopAnswer> Preset(object fields) => Change(cancel => LaptopClient.PresetAsync(fields, cancel));

    async Task DeletePreset(string id)
    {
        if ((await Preset(new { action = "delete", id }))?.Done == true) modePlans.Forget(id);
    }

    void RestorePresetSelection()
    {
        filling = true;
        try { presetBox.SelectedItem = presetBox.Items.Cast<Choice>().FirstOrDefault(c => c.Id == draftId); }
        finally { filling = false; }
    }

    async Task PickPreset(string id)
    {
        if (id == draftId) return;
        if (presetDirty)
        {
            int choice = Choose($"Save changes to \"{draftName ?? "Custom"}\"?", "You have unsaved changes to this preset.", "Save", "Discard", "Cancel");
            if (choice == 0) { if (await SaveDraft(Edited()) == null) { RestorePresetSelection(); return; } }
            else if (choice == 1) { presetDirty = false; shownPreset = null; }
            else { RestorePresetSelection(); return; }
        }
        draftId = id;
        string rev = info?.Config?.Presets.FirstOrDefault(x => x.Id == id)?.Revision;
        await Preset(new { action = "choose", id, revision = rev });
    }

    async Task<LaptopPresetInfo> SaveDraft(LaptopPresetInfo p)
    {
        if (p.Id != null)
        {
            var current = info?.Config?.Presets.FirstOrDefault(x => x.Id == p.Id);
            if (current == null || PresetStamp(current) != draftBaseStamp)
            {
                string title = current == null ? $"\"{p.Name}\" was deleted elsewhere." : $"\"{p.Name}\" changed elsewhere.";
                string detail = current == null ? "Save your changes as a new preset?" : "Overwrite it with your changes?";
                int choice = Choose(title, detail, "Save", "Discard", "Cancel");
                if (choice == 1) { presetDirty = false; shownPreset = null; draftId = null; if (info != null) Show(info); return null; }
                if (choice != 0) return null;
            }
        }
        return await SavePreset(p);
    }

    async Task<LaptopPresetInfo> SavePreset(LaptopPresetInfo p, bool keepDirty = false)
    {
        var answer = await Preset(new { action = "save", preset = new { id = p.Id, name = p.Name, values = p.Values, fan_table = p.FanTable, full_speed = p.FullSpeed } });
        if (answer?.Done != true) return null;
        var saved = answer.Info?.Config?.Presets.FirstOrDefault(x => x.Id == p.Id) ?? answer.Info?.Config?.ActivePreset;
        if (saved != null) { draftId = saved.Id; draftName = saved.Name; draftBaseStamp = PresetStamp(saved); }
        if (!keepDirty) { presetDirty = false; shownPreset = null; }
        if (answer.Info != null) Show(answer.Info);
        return saved;
    }

    async Task ApplyPreset()
    {
        string targetId = draftId ?? Shown?.Id;
        if (targetId == null) return;
        string targetRev = Shown?.Revision;
        if (presetDirty)
        {
            var saved = await SaveDraft(Edited());
            if (saved == null) return;
            targetId = saved.Id;
            targetRev = saved.Revision;
        }
        await Preset(new { action = "apply", id = targetId, revision = targetRev });
    }

    string AskName(string title, string name)
    {
#if DEBUG
        if (AskForVerification != null) return AskForVerification(title, name);
#endif
        return PromptDialog.Ask(Window.GetWindow(this), title, "Preset name", name, "OK", selectAll: true);
    }

    /// A new preset: a copy of the one given, or the values in the laptop now.
    async Task NewPreset(LaptopPresetInfo source)
    {
        if (info == null || AskName("New preset", source == null ? "Custom" : source.Name + " copy") is not { } name) return;
        await SavePreset(source == null
            ? new(null, name, info.Limits.ToDictionary(l => l.Id, l => l.Value), info.FanTable, info.FullSpeed == true)
            : source with { Id = null, Name = name });
    }

    async Task RenamePreset()
    {
        if (Shown is not { } p || AskName("Rename preset", draftName ?? p.Name) is not { } name || name == (draftName ?? p.Name)) return;
        await SavePreset(p with { Name = name }, keepDirty: presetDirty);
    }

    async Task ImportPresets()
    {
        string text;
        try { text = await File.ReadAllTextAsync(LaptopClient.ToolkitPresets); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say("The toolkit's presets could not be read: " + ex.Message, "RiskHigh"); return; }
        await Preset(new { action = "import", text });
    }
}

/// LN-03: the preset's fan table as ten bars, one per temperature step of the firmware; drag a bar or use the arrow keys. A bar keeps between
/// its neighbours and never goes below the firmware's lowest level there.
internal sealed class FanTableChart : FrameworkElement
{
    const double Head = 20, Axis = 18;
    int[] levels = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10], minimum = [1, 1, 1, 1, 1, 1, 1, 1, 3, 5];
    LaptopFanInfo[] fans = [];
    int? dragging, hover;
    int focus;
    internal event Action Changed;
    internal int[] Levels => [.. levels];

    internal FanTableChart()
    {
        Focusable = true; Cursor = Cursors.Hand; MaxWidth = 980; HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(this, "Fan table"); ToolTip = "Drag a bar, or use the arrow keys: how fast the fans run from each temperature on";
        IsEnabledChanged += (_, _) => { Opacity = IsEnabled ? 1 : 0.45; };
        GotKeyboardFocus += (_, _) => InvalidateVisual(); LostKeyboardFocus += (_, _) => InvalidateVisual();
    }

    internal void Set(int[] table, int[] lowest, LaptopFanInfo[] fanRows)
    {
        if (dragging != null) return;
        levels = [.. table]; minimum = lowest; fans = fanRows;
        InvalidateVisual();
    }

    internal void Move(int step, int level)
    {
        int low = Math.Max(minimum[step], step > 0 ? levels[step - 1] : 1), high = step < 9 ? levels[step + 1] : 10;
        level = Math.Clamp(level, low, Math.Max(low, high));
        if (levels[step] == level) return;
        levels[step] = level;
        InvalidateVisual(); Changed?.Invoke();
    }

    double Slot => ActualWidth / 10;
    int? At(Point p) => p.X >= 0 && p.X < ActualWidth ? (int)(p.X / Slot) : null;
    int Level(double y) => (int)Math.Round((ActualHeight - Axis - y) / Math.Max(1, ActualHeight - Axis - Head) * 10);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (At(e.GetPosition(this)) is not int i) return;
        dragging = focus = i; Focus(); CaptureMouse(); Move(i, Level(e.GetPosition(this).Y)); e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging is int i && e.LeftButton == MouseButtonState.Pressed) { Move(i, Level(e.GetPosition(this).Y)); return; }
        int? now = At(e.GetPosition(this));
        if (now != hover) { hover = now; InvalidateVisual(); }
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { base.OnMouseLeftButtonUp(e); if (dragging != null) { dragging = null; ReleaseMouseCapture(); InvalidateVisual(); } }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (dragging == null && hover != null) { hover = null; InvalidateVisual(); } }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Left: focus = Math.Max(0, focus - 1); break;
            case Key.Right: focus = Math.Min(9, focus + 1); break;
            case Key.Up: Move(focus, levels[focus] + 1); break;
            case Key.Down: Move(focus, levels[focus] - 1); break;
            default: return;
        }
        e.Handled = true; InvalidateVisual();
    }

    /// "CPU 60°C, GPU 52°C: 3,100 and 3,000 RPM" for one step.
    internal string Describe(int step)
    {
        string N(int n) => n.ToString("N0", CultureInfo.CurrentCulture);
        string Name(LaptopFanInfo f) => f.Id switch { 1 => "CPU", 2 => "GPU", _ => "Fan " + f.Id };
        var known = fans.Where(f => f.Levels != null).ToArray();
        string temps = string.Join(", ", known.Where(f => f.Points != null).Select(f => $"{Name(f)} {f.Points[step]}°C"));
        return (temps.Length > 0 ? "From " + temps + ": " : "") + (known.Length > 0 ? string.Join(" and ", known.Select(f => N(f.Levels[levels[step] - 1]))) + " RPM" : "Level " + levels[step]);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 200 || ActualHeight < 80) return;
        Brush Find(string key, Brush other) => TryFindResource(key) as Brush ?? other;
        var accent = Find("Accent", Brushes.SteelBlue); var muted = Find("Muted", Brushes.Gray); var ink = Find("Palette.E8EEF6", Brushes.White);
        double bottom = ActualHeight - Axis, height = bottom - Head;
        var grid = new Pen(NetworkChart.Tint(muted, 0x2A), 1);
        for (int l = 0; l <= 10; l += 5) dc.DrawLine(grid, new(0, bottom - height * l / 10), new(ActualWidth, bottom - height * l / 10));
        var points = fans.FirstOrDefault(f => f.Points != null)?.Points;
        for (int i = 0; i < 10; i++)
        {
            bool on = i == (dragging ?? hover) || IsKeyboardFocused && i == focus;
            double x = i * Slot + Slot * 0.14, w = Slot * 0.72, h = height * levels[i] / 10;
            dc.DrawRoundedRectangle(NetworkChart.Tint(accent, (byte)(on ? 0xB0 : 0x66)), new Pen(accent, on ? 2 : 1), new Rect(x, bottom - h, w, h), 4, 4);
            string label = points != null ? points[i] + "°C" : (i + 1).ToString(CultureInfo.CurrentCulture);
            NetworkChart.DrawText(this, dc, label, new(i * Slot + (Slot - NetworkChart.MeasureText(this, label, 10)) / 2, bottom + 3), muted, 10);
        }
        string head = Describe(dragging ?? hover ?? focus);
        NetworkChart.DrawText(this, dc, head, new(Math.Max(0, (ActualWidth - NetworkChart.MeasureText(this, head, 12)) / 2), 1), ink, 12);
    }
}
