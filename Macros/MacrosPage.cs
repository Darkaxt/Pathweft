// KEY-02 (docs/TOOLKIT.md): Settings, Actions -> Macros UI. Virtualising ListView with collapsed mouse-move rows,
// human-readable key names, Clear confirmation, Num Lock hint, and Stop-button hit exclusion during recording.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// WPF/Pages/MacroPage.xaml.cs, WPF/Controls/Macro/.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace FileExplorer.Macros;

internal sealed class MacrosPage : ContentControl
{
    sealed record StepRow(int StartIndex, int Count, string Action, int DelayMs, bool IsMoveGroup);

    readonly CheckBox enabledBox = new() { Content = "Enable numpad macros", Margin = new(0, 3, 0, 2) };
    readonly TextBlock numLockHint = new() { Text = "Numpad macros work while Num Lock is on.", Margin = new(0, 0, 0, 6) };
    readonly ComboBox digitCombo = new() { Width = 160 };
    readonly ComboBox repeatCombo = new() { Width = 160 };
    readonly CheckBox ignoreDelaysBox = new() { Content = "Skip waits between steps", Margin = new(0, 3, 0, 3) };
    readonly CheckBox breakOnKeyBox = new() { Content = "Stop when another key is pressed", Margin = new(0, 3, 0, 3) };
    readonly CheckBox recordClicksBox = new() { Content = "Record mouse clicks", Margin = new(0, 3, 0, 3) };
    readonly CheckBox recordMoveBox = new() { Content = "Record mouse movement", Margin = new(0, 3, 0, 6) };
    readonly Button recordBtn = new() { Content = "Record", Padding = new(10, 4, 10, 4), Margin = new(0, 0, 6, 0) };
    readonly Button clearBtn = new() { Content = "Clear", Padding = new(10, 4, 10, 4), Margin = new(0, 0, 6, 0) };
    readonly Button deleteStepBtn = new() { Content = "Delete step", Padding = new(10, 4, 10, 4), Margin = new(0, 0, 6, 0) };
    readonly TextBox waitBox = new() { Width = 72, Margin = new(0, 0, 6, 0), ToolTip = "Wait before selected step (ms)" };
    readonly Button setWaitBtn = new() { Content = "Set wait", Padding = new(8, 4, 8, 4) };
    readonly TextBlock statusText = new() { Margin = new(0, 4, 0, 4) };
    readonly ListView stepsView = new() { Height = 220, Margin = new(0, 6, 0, 0) };
    readonly MacroRecorder recorder = new();
    readonly StackPanel options = new();
    bool filling;
    int recordingDigit;
    // The Stop button on the screen in pixels, for the recorder's thread, which must never wait for this one.
    volatile int[] stopArea;

    internal MacrosPage()
    {
        Focusable = false;
        AutomationProperties.SetName(this, "Macros");
        numLockHint.SetResourceReference(TextBlock.StyleProperty, "Hint");
        statusText.SetResourceReference(TextBlock.StyleProperty, "Hint");
        digitCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        repeatCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        recordBtn.SetResourceReference(StyleProperty, "Tab");
        clearBtn.SetResourceReference(StyleProperty, "Tab");
        deleteStepBtn.SetResourceReference(StyleProperty, "Tab");
        setWaitBtn.SetResourceReference(StyleProperty, "Tab");
        waitBox.Styled(narrow: true);
        AutomationProperties.SetName(waitBox, "Wait before the selected step in milliseconds");
        AutomationProperties.SetName(enabledBox, "Enable numpad macros");
        AutomationProperties.SetName(digitCombo, "Numpad digit");
        AutomationProperties.SetName(repeatCombo, "Repeat count");
        AutomationProperties.SetName(recordBtn, "Record macro");
        AutomationProperties.SetName(clearBtn, "Clear macro");
        AutomationProperties.SetName(stepsView, "Macro steps");

        for (int i = 0; i <= 9; i++) digitCombo.Items.Add($"Numpad {i}");
        for (int i = 1; i <= 10; i++) repeatCombo.Items.Add(i);
        digitCombo.SelectedIndex = 0;

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Step", Width = 260, DisplayMemberBinding = new Binding(nameof(StepRow.Action)) });
        grid.Columns.Add(new GridViewColumn { Header = "Wait (ms)", Width = 80, DisplayMemberBinding = new Binding(nameof(StepRow.DelayMs)) });
        stepsView.View = grid;
        VirtualizingPanel.SetIsVirtualizing(stepsView, true);
        VirtualizingPanel.SetVirtualizationMode(stepsView, VirtualizationMode.Recycling);

        enabledBox.Click += (_, _) =>
        {
            bool on = enabledBox.IsChecked == true;
            var data = MacroStore.Read();
            MacroStore.Write(data with { On = on });
            ShowOptions(on);
            if (on && !Agent.IsReady)
                _ = Agent.ApplyAsync(Environment.ProcessPath);
        };
        digitCombo.SelectionChanged += (_, _) => LoadSelected();
        repeatCombo.SelectionChanged += (_, _) => SaveOptions();
        ignoreDelaysBox.Click += (_, _) => SaveOptions();
        breakOnKeyBox.Click += (_, _) => SaveOptions();
        stepsView.SelectionChanged += (_, _) =>
        {
            if (stepsView.SelectedItem is StepRow r)
                waitBox.Text = r.DelayMs.ToString(CultureInfo.InvariantCulture);
        };

        recorder.IsStopTarget = IsPointOnRecordButton;
        recorder.Stopped += (recorded, hitLimit) => Dispatcher.BeginInvoke(() =>
        {
            recordBtn.Content = "Record";
            stopArea = null;
            foreach (var control in WhileIdle) control.IsEnabled = true;
            statusText.Text = hitLimit ? $"Stopped at the {MacroStep.MaxSteps:N0} step limit." : "";
            if (recorded.Length > 0)
            {
                var data = MacroStore.Read();
                var cur = MacroStore.ForDigit(data, recordingDigit);
                MacroStore.Write(MacroStore.WithSequence(data, cur with { Steps = recorded }));
                LoadSelected();
            }
        });

        recordBtn.Click += (_, _) =>
        {
            if (recorder.IsRecording) { recorder.Stop(); return; }
            statusText.Text = "";
            recordBtn.Content = "Stop (Esc)";
            recordingDigit = SelectedDigit;
            foreach (var control in WhileIdle) control.IsEnabled = false;
            FindStopArea();
            if (!recorder.Start(recordClicksBox.IsChecked == true, recordMoveBox.IsChecked == true))
                Dispatcher.BeginInvoke(() => statusText.Text = "Windows refused to record the keyboard.");
        };
        // While recording, Enter and Space are part of the macro and do not press Stop.
        recordBtn.PreviewKeyDown += (_, e) => e.Handled = recorder.IsRecording;
        LayoutUpdated += (_, _) => { if (recorder.IsRecording) FindStopArea(); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) recorder.Stop(); };
        clearBtn.Click += (_, _) =>
        {
            if (PromptDialog.Choose(Window.GetWindow(this), "Clear this macro?", $"Remove all steps for Numpad {SelectedDigit}?", "Clear", "Cancel") != 0)
                return;
            var data = MacroStore.Read();
            MacroStore.Write(MacroStore.WithSequence(data, new MacroSequence(SelectedDigit, [])));
            LoadSelected();
        };
        deleteStepBtn.Click += (_, _) => DeleteSelectedRow();
        setWaitBtn.Click += (_, _) => UpdateSelectedWait();

        var buttons = new WrapPanel { Margin = new(0, 4, 0, 4) };
        buttons.Children.Add(recordBtn);
        buttons.Children.Add(clearBtn);
        buttons.Children.Add(deleteStepBtn);
        buttons.Children.Add(waitBox);
        buttons.Children.Add(setWaitBtn);

        var root = new StackPanel();
        root.Children.Add(enabledBox);
        root.Children.Add(options);
        options.Children.Add(numLockHint);
        options.Children.Add(ChoiceRow("Numpad key", digitCombo));
        options.Children.Add(ChoiceRow("Repeat", repeatCombo));
        options.Children.Add(ignoreDelaysBox);
        options.Children.Add(breakOnKeyBox);
        options.Children.Add(recordClicksBox);
        options.Children.Add(recordMoveBox);
        options.Children.Add(buttons);
        options.Children.Add(statusText);
        options.Children.Add(stepsView);
        Content = root;

        Unloaded += (_, _) => recorder.Stop();
        LoadSelected();
    }

    /// Everything else follows the switch.
    void ShowOptions(bool on)
    {
        if (!on) recorder.Stop();
        options.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    static Grid ChoiceRow(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    bool IsPointOnRecordButton(int screenX, int screenY)
    {
        return stopArea is { } a && screenX >= a[0] && screenY >= a[1] && screenX <= a[2] && screenY <= a[3];
    }

    Control[] WhileIdle => [digitCombo, repeatCombo, ignoreDelaysBox, breakOnKeyBox, recordClicksBox, recordMoveBox, clearBtn, deleteStepBtn, setWaitBtn];

    void FindStopArea()
    {
        if (!recordBtn.IsVisible || PresentationSource.FromVisual(recordBtn) == null) { stopArea = null; return; }
        if (window == null && (window = Window.GetWindow(this)) != null) window.LocationChanged += (_, _) => { if (recorder.IsRecording) FindStopArea(); };
        var from = recordBtn.PointToScreen(new Point(0, 0));
        var to = recordBtn.PointToScreen(new Point(recordBtn.ActualWidth, recordBtn.ActualHeight));
        stopArea = [(int)from.X, (int)from.Y, (int)to.X, (int)to.Y];
    }
    Window window;

    int SelectedDigit => Math.Clamp(digitCombo.SelectedIndex, 0, 9);

    void LoadSelected()
    {
        filling = true;
        var data = MacroStore.Read();
        enabledBox.IsChecked = data.On;
        ShowOptions(data.On);
        var seq = MacroStore.ForDigit(data, SelectedDigit);
        repeatCombo.SelectedItem = Math.Clamp(seq.Repeat, 1, 10);
        ignoreDelaysBox.IsChecked = seq.IgnoreDelays;
        breakOnKeyBox.IsChecked = seq.BreakOnKey;
        stepsView.ItemsSource = CollapseRows(seq.Steps);
        filling = false;
    }

    static List<StepRow> CollapseRows(MacroStep[] steps)
    {
        var rows = new List<StepRow>();
        int i = 0;
        while (i < steps.Length)
        {
            if (steps[i].Kind == MacroEventKind.MouseMove)
            {
                int start = i, delay = steps[i].DelayMs;
                while (i < steps.Length && steps[i].Kind == MacroEventKind.MouseMove) i++;
                int count = i - start;
                rows.Add(new StepRow(start, count, $"Mouse movement ({count})", delay, true));
            }
            else
            {
                rows.Add(new StepRow(i, 1, steps[i].Describe(), steps[i].DelayMs, false));
                i++;
            }
        }
        return rows;
    }

    void SaveOptions()
    {
        if (filling) return;
        var data = MacroStore.Read();
        var seq = MacroStore.ForDigit(data, SelectedDigit);
        int rep = repeatCombo.SelectedItem is int r ? r : 1;
        MacroStore.Write(MacroStore.WithSequence(data, seq with
        {
            Repeat = rep,
            IgnoreDelays = ignoreDelaysBox.IsChecked == true,
            BreakOnKey = breakOnKeyBox.IsChecked == true,
        }));
    }

    void UpdateSelectedWait()
    {
        if (stepsView.SelectedItem is not StepRow row) return;
        if (!int.TryParse(waitBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int ms)) return;
        var data = MacroStore.Read();
        var seq = MacroStore.ForDigit(data, SelectedDigit);
        if (row.StartIndex < 0 || row.StartIndex >= seq.Steps.Length) return;
        var arr = (MacroStep[])seq.Steps.Clone();
        arr[row.StartIndex] = arr[row.StartIndex] with { DelayMs = Math.Clamp(ms, 0, MacroStep.MaxDelayMs) };
        MacroStore.Write(MacroStore.WithSequence(data, seq with { Steps = arr }));
        LoadSelected();
    }

    void DeleteSelectedRow()
    {
        if (stepsView.SelectedItem is not StepRow row) return;
        var data = MacroStore.Read();
        var seq = MacroStore.ForDigit(data, SelectedDigit);
        var arr = seq.Steps.Where((_, i) => i < row.StartIndex || i >= row.StartIndex + row.Count).ToArray();
        MacroStore.Write(MacroStore.WithSequence(data, seq with { Steps = arr }));
        LoadSelected();
    }
}
