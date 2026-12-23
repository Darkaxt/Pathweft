// TUNE-04, TUNE-05, TUNE-06 (docs/TUNING.md): NVIDIA overclocking control for Performance, GPU below GraphicsCardView.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer.Tuning;

internal sealed class GraphicsTuneView : Border
{
    readonly Func<GraphicsTuneState> readState;
    readonly Func<GraphicsTuneLive> readLive;
    readonly Func<string, GraphicsTune, Task> ask;
    readonly Func<DateTime> utcNow;

    readonly CheckBox enableSwitch = new() { Content = "Overclocking", Margin = new Thickness(0, 0, 0, 4) };
    readonly TextBlock noticeText = new() { FontSize = 11, Margin = new Thickness(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly StackPanel optionsPanel = new() { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };

    readonly Grid coreRow;
    readonly Slider coreSlider = new() { TickFrequency = 5, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock coreValue = new() { Width = 68, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    readonly Grid memRow;
    readonly Slider memSlider = new() { TickFrequency = 25, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock memValue = new() { Width = 68, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    readonly Grid voltageModeRow;
    readonly ComboBox voltageMode = new() { DisplayMemberPath = "Text" };
    readonly Grid voltageSliderRow;
    readonly Slider voltageSlider = new() { TickFrequency = 5, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock voltageValue = new() { Width = 68, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    readonly Button tryButton = new() { Content = "Try", Margin = new Thickness(0, 0, 8, 0) };
    readonly Button keepButton = new() { Content = "Keep", Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    readonly Button undoButton = new() { Content = "Undo", Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock trialText = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    readonly TextBlock actualText = new() { FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };

    readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    GraphicsTuneState state = new();
    GraphicsTuneLive live;
    GraphicsTuneRanges ranges = GraphicsTuneRanges.None;
    string problem;
    long rescued;
    int sinceLive;
    bool activePage, updating, reading, seeded, leaving;

#if DEBUG
    internal CheckBox SwitchForVerification => enableSwitch;
    internal Button TryForVerification => tryButton;
    internal Button KeepForVerification => keepButton;
    internal string NoticeForVerification => noticeText.Text;
    internal string ActualForVerification => actualText.Text;
    internal Slider CoreForVerification => coreSlider;
    internal Task AskForVerification(string command) => Ask(command, command == "try" ? ReadDraft() : null);
#endif

    sealed record ModeOption(string Text, int Value);

    internal GraphicsTuneView(
        Func<GraphicsTuneState> readState = null,
        Func<GraphicsTuneLive> readLive = null,
        Func<string, GraphicsTune, Task> ask = null,
        Func<DateTime> utcNow = null)
    {
        this.readState = readState ?? GraphicsTuneSettings.Default.Read;
        this.readLive = readLive ?? GraphicsTuneHost.ReadLive;
        this.ask = ask ?? GraphicsTuneHost.AskAsync;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);

        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 6, 0, 8);
        Padding = new Thickness(12, 10, 12, 10);
        SetResourceReference(StyleProperty, "AuxiliaryCard");
        SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Palette.E8EEF6");

        noticeText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        trialText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        actualText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        tryButton.SetResourceReference(StyleProperty, "Tab");
        keepButton.SetResourceReference(StyleProperty, "Tab");
        undoButton.SetResourceReference(StyleProperty, "Ghost");
        voltageMode.SetResourceReference(StyleProperty, "PreviewClipCombo");

        AutomationProperties.SetName(enableSwitch, "Overclocking");
        AutomationProperties.SetName(coreSlider, "Core offset");
        AutomationProperties.SetName(memSlider, "Memory offset");
        AutomationProperties.SetName(voltageMode, "Voltage");
        AutomationProperties.SetName(voltageSlider, "Voltage level");

        voltageMode.Items.Add(new ModeOption("Driver's choice", 0));
        voltageMode.Items.Add(new ModeOption("Limit", 1));
        voltageMode.Items.Add(new ModeOption("Fixed", 2));
        voltageMode.SelectedIndex = 0;

        coreRow = BuildSliderRow("Core offset", coreSlider, coreValue, v => $"{v:+#;-#;0} MHz");
        memRow = BuildSliderRow("Memory offset", memSlider, memValue, v => $"{v:+#;-#;0} MHz");
        voltageModeRow = BuildChoiceRow("Voltage", voltageMode);
        voltageSliderRow = BuildSliderRow("Voltage level", voltageSlider, voltageValue, v => $"{v} mV");
        voltageSliderRow.Visibility = Visibility.Collapsed;

        voltageMode.SelectionChanged += (_, _) =>
        {
            if (!updating) ShowVoltageRow();
        };

        enableSwitch.Click += (_, _) =>
        {
            if (updating) return;
            bool on = enableSwitch.IsChecked == true;
            optionsPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on || !state.NeedsHelper) return;
            leaving = true;
            _ = Ask("off");
        };

        tryButton.Click += (_, _) => _ = Ask("try", ReadDraft());
        keepButton.Click += (_, _) => _ = Ask("keep");
        undoButton.Click += (_, _) => _ = Ask("undo");

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(tryButton);
        actions.Children.Add(keepButton);
        actions.Children.Add(undoButton);
        actions.Children.Add(trialText);

        optionsPanel.Children.Add(coreRow);
        optionsPanel.Children.Add(memRow);
        optionsPanel.Children.Add(voltageModeRow);
        optionsPanel.Children.Add(voltageSliderRow);
        optionsPanel.Children.Add(actions);
        optionsPanel.Children.Add(actualText);

        var root = new StackPanel();
        root.Children.Add(enableSwitch);
        root.Children.Add(noticeText);
        root.Children.Add(optionsPanel);
        Child = root;

        pollTimer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && activePage) pollTimer.Start();
            else pollTimer.Stop();
        };
    }

    internal void SetActive(bool active)
    {
        activePage = active;
        if (active)
        {
            pollTimer.Start();
            _ = RefreshAsync();
        }
        else
        {
            pollTimer.Stop();
            Visibility = Visibility.Collapsed;
        }
    }

    /// The state every second, the card itself every five.
    internal async Task RefreshAsync()
    {
        if (reading) return;
        reading = true;
        try
        {
            if (live == null || ++sinceLive >= 5) { live = await Task.Run(readLive); sinceLive = 0; }
            Show(readState(), live);
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or System.Runtime.InteropServices.ExternalException) { }
        finally { reading = false; }
    }

    async Task Ask(string command, GraphicsTune tune = null)
    {
        problem = null;
        try { await ask(command, tune); }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { problem = ex.Message; }
        live = null; // what the driver has now is read again
        await RefreshAsync();
    }

    void Show(GraphicsTuneState s, GraphicsTuneLive card)
    {
        if (!activePage) return;
        state = s;
        ranges = card.Ranges ?? GraphicsTuneRanges.None;
        Visibility = card.Card != GraphicsTunerState.Unsupported || s.NeedsHelper || s.Note != null ? Visibility.Visible : Visibility.Collapsed;
        if (Visibility != Visibility.Visible) return;

        updating = true;
        try
        {
            if (leaving && !s.Enabled && s.Trial == null) leaving = false;
            bool on = !leaving && (s.Enabled || s.Trial != null || enableSwitch.IsChecked == true);
            enableSwitch.IsChecked = on;
            optionsPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

            ConfigureSlider(coreRow, coreSlider, ranges.CoreMhz);
            ConfigureSlider(memRow, memSlider, ranges.MemoryMhz);
            voltageModeRow.Visibility = ranges.VoltageMv != null ? Visibility.Visible : Visibility.Collapsed;
            ConfigureSlider(voltageSliderRow, voltageSlider, ranges.VoltageMv);
            if (!seeded && ranges.HasAny)
            {
                seeded = true;
                Draft(s.Trial ?? s.Kept ?? GraphicsTune.Zero);
            }
            ShowVoltageRow();

            string notice = problem ?? (card.OtherProgram is { } other ? $"{other} is running and sets the same values. Close it to overclock here."
                : s.Note ?? (card.Card is GraphicsTunerState.Asleep or GraphicsTunerState.Off ? GraphicsTuneEngine.CardOff : null));
            noticeText.Text = notice ?? "";
            noticeText.Visibility = notice == null ? Visibility.Collapsed : Visibility.Visible;

            bool trial = s.Trial != null;
            tryButton.IsEnabled = card.OtherProgram == null && card.Card == GraphicsTunerState.Ready && ranges.HasAny && !trial;
            keepButton.Visibility = undoButton.Visibility = trialText.Visibility = trial ? Visibility.Visible : Visibility.Collapsed;
            if (trial)
            {
                double left = (new DateTime(s.TrialEndsUtcTicks, DateTimeKind.Utc) - utcNow()).TotalSeconds;
                trialText.Text = $"Goes back in {Math.Max(0, (int)Math.Ceiling(left))} s";
                // The helper that takes it back was ended: a new one does it at its start.
                if (left < -5 && rescued != s.TrialEndsUtcTicks) { rescued = s.TrialEndsUtcTicks; _ = Dispatcher.BeginInvoke(() => _ = Ask("undo")); }
            }
            actualText.Text = FormatActual(card.Current ?? GraphicsTune.Zero);
            actualText.Visibility = card.Card == GraphicsTunerState.Ready ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { updating = false; }
    }

    int Mode => (voltageMode.SelectedItem as ModeOption)?.Value ?? 0;
    void ShowVoltageRow() => voltageSliderRow.Visibility = Mode > 0 && ranges.VoltageMv != null ? Visibility.Visible : Visibility.Collapsed;

    void Draft(GraphicsTune tune)
    {
        if (ranges.CoreMhz != null) coreSlider.Value = tune.CoreMhz;
        if (ranges.MemoryMhz != null) memSlider.Value = tune.MemoryMhz;
        if (ranges.VoltageMv == null) return;
        voltageMode.SelectedIndex = tune.VoltageFixedMv > 0 ? 2 : tune.VoltageLimitMv > 0 ? 1 : 0;
        voltageSlider.Value = Math.Max(tune.VoltageFixedMv, tune.VoltageLimitMv) is > 0 and var mv ? mv : ranges.VoltageMv.Max;
    }

    GraphicsTune ReadDraft()
    {
        int Of(Slider slider, IntRange range) => range == null ? 0 : (int)Math.Round(slider.Value);
        int mv = Mode > 0 ? Of(voltageSlider, ranges.VoltageMv) : 0;
        return new(Of(coreSlider, ranges.CoreMhz), Of(memSlider, ranges.MemoryMhz), Mode == 1 ? mv : 0, Mode == 2 ? mv : 0);
    }

    static string FormatActual(GraphicsTune cur)
    {
        string voltage = cur.VoltageFixedMv > 0 ? $"Fixed {cur.VoltageFixedMv} mV"
            : cur.VoltageLimitMv > 0 ? $"Limit {cur.VoltageLimitMv} mV"
            : "Driver's choice";
        return $"Now: Core {cur.CoreMhz:+#;-#;0} MHz · Memory {cur.MemoryMhz:+#;-#;0} MHz · Voltage {voltage}";
    }

    static void ConfigureSlider(Grid row, Slider slider, IntRange range)
    {
        if (range == null)
        {
            row.Visibility = Visibility.Collapsed;
            return;
        }
        row.Visibility = Visibility.Visible;
        slider.Minimum = range.Min;
        slider.Maximum = range.Max;
        if (slider.Value < range.Min || slider.Value > range.Max)
            slider.Value = Math.Clamp(0, range.Min, range.Max);
    }

    static Grid BuildSliderRow(string label, Slider slider, TextBlock valueText, Func<int, string> format)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(valueText, 2);
        row.Children.Add(slider);
        row.Children.Add(valueText);
        valueText.Text = format((int)Math.Round(slider.Value));
        slider.ValueChanged += (_, _) => valueText.Text = format((int)Math.Round(slider.Value));
        return row;
    }

    static Grid BuildChoiceRow(string label, ComboBox combo)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        return row;
    }
}
