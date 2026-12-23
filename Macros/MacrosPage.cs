// KEY-02 (docs/TOOLKIT.md): Settings, Actions -> Macros UI.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// WPF/Pages/MacroPage.xaml.cs, WPF/Controls/Macro/.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Macros;

internal sealed class MacrosPage : ContentControl
{
    readonly CheckBox enabledBox = new() { Content = "Enable numpad macros", Margin = new(0, 3, 0, 6) };
    readonly ComboBox digitCombo = new() { Width = 140 };
    readonly ComboBox repeatCombo = new() { Width = 80 };
    readonly CheckBox ignoreDelaysBox = new() { Content = "Skip waits between steps", Margin = new(0, 3, 0, 3) };
    readonly CheckBox breakOnKeyBox = new() { Content = "Stop when another key is pressed", Margin = new(0, 3, 0, 3) };
    readonly CheckBox recordClicksBox = new() { Content = "Record mouse clicks", Margin = new(0, 3, 0, 3) };
    readonly CheckBox recordMoveBox = new() { Content = "Record mouse movement", Margin = new(0, 3, 0, 6) };
    readonly Button recordBtn = new() { Content = "Record", Padding = new(10, 4, 10, 4), Margin = new(0, 0, 6, 0) };
    readonly Button clearBtn = new() { Content = "Clear", Padding = new(10, 4, 10, 4) };
    readonly StackPanel stepsPanel = new() { Margin = new(0, 6, 0, 0) };
    readonly MacroRecorder recorder = new();
    bool filling;

    internal MacrosPage()
    {
        Focusable = false;
        AutomationProperties.SetName(this, "Macros");
        digitCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        repeatCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        recordBtn.SetResourceReference(StyleProperty, "Tab");
        clearBtn.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(enabledBox, "Enable numpad macros");
        AutomationProperties.SetName(digitCombo, "Numpad digit");
        AutomationProperties.SetName(repeatCombo, "Repeat count");
        AutomationProperties.SetName(recordBtn, "Record macro");
        AutomationProperties.SetName(clearBtn, "Clear macro");

        for (int i = 0; i <= 9; i++) digitCombo.Items.Add($"Numpad {i}");
        for (int i = 1; i <= 10; i++) repeatCombo.Items.Add(i);
        digitCombo.SelectedIndex = 0;

        enabledBox.Click += (_, _) =>
        {
            var data = MacroStore.Read();
            MacroStore.Write(data with { On = enabledBox.IsChecked == true });
            MacroPlayer.Reload();
        };
        digitCombo.SelectionChanged += (_, _) => LoadSelected();
        repeatCombo.SelectionChanged += (_, _) => SaveOptions();
        ignoreDelaysBox.Click += (_, _) => SaveOptions();
        breakOnKeyBox.Click += (_, _) => SaveOptions();

        recorder.Stopped += recorded => Dispatcher.BeginInvoke(() =>
        {
            recordBtn.Content = "Record";
            if (recorded.Length > 0)
            {
                var data = MacroStore.Read();
                var cur = MacroStore.ForDigit(data, SelectedDigit);
                MacroStore.Write(MacroStore.WithSequence(data, cur with { Steps = recorded }));
                MacroPlayer.Reload();
                LoadSelected();
            }
        });

        recordBtn.Click += (_, _) =>
        {
            if (recorder.IsRecording) { recorder.Stop(); return; }
            recordBtn.Content = "Stop (Esc)";
            recorder.Start(recordClicksBox.IsChecked == true, recordMoveBox.IsChecked == true);
        };
        clearBtn.Click += (_, _) =>
        {
            var data = MacroStore.Read();
            MacroStore.Write(MacroStore.WithSequence(data, new MacroSequence(SelectedDigit, [])));
            MacroPlayer.Reload();
            LoadSelected();
        };

        var topRow = new WrapPanel { Margin = new(0, 0, 0, 6) };
        topRow.Children.Add(digitCombo);
        topRow.Children.Add(new TextBlock { Text = "Repeat:", VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 6, 0) });
        topRow.Children.Add(repeatCombo);

        var buttons = new WrapPanel { Margin = new(0, 4, 0, 4) };
        buttons.Children.Add(recordBtn);
        buttons.Children.Add(clearBtn);

        var root = new StackPanel();
        root.Children.Add(enabledBox);
        root.Children.Add(topRow);
        root.Children.Add(ignoreDelaysBox);
        root.Children.Add(breakOnKeyBox);
        root.Children.Add(recordClicksBox);
        root.Children.Add(recordMoveBox);
        root.Children.Add(buttons);
        root.Children.Add(stepsPanel);
        Content = root;

        Unloaded += (_, _) => recorder.Stop();
        LoadSelected();
    }

    int SelectedDigit => Math.Clamp(digitCombo.SelectedIndex, 0, 9);

    void LoadSelected()
    {
        filling = true;
        var data = MacroStore.Read();
        enabledBox.IsChecked = data.On;
        var seq = MacroStore.ForDigit(data, SelectedDigit);
        repeatCombo.SelectedItem = Math.Clamp(seq.Repeat, 1, 10);
        ignoreDelaysBox.IsChecked = seq.IgnoreDelays;
        breakOnKeyBox.IsChecked = seq.BreakOnKey;
        stepsPanel.Children.Clear();
        for (int i = 0; i < seq.Steps.Length; i++)
        {
            int idx = i;
            var step = seq.Steps[i];
            var row = new Grid { Margin = new(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            row.Children.Add(new TextBlock { Text = step.Describe(), VerticalAlignment = VerticalAlignment.Center });
            var delayBox = new TextBox { Text = step.DelayMs.ToString(CultureInfo.InvariantCulture), Width = 64, Margin = new(8, 0, 6, 0), ToolTip = "Wait before this step (ms)" };
            delayBox.LostFocus += (_, _) =>
            {
                if (int.TryParse(delayBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int ms) && ms >= 0)
                    UpdateStepDelay(idx, Math.Min(ms, 60_000));
            };
            var del = new Button { Content = "Delete", Padding = new(8, 2, 8, 2) };
            del.SetResourceReference(StyleProperty, "Tab");
            del.Click += (_, _) => DeleteStep(idx);

            Grid.SetColumn(delayBox, 1); row.Children.Add(delayBox);
            Grid.SetColumn(del, 2); row.Children.Add(del);
            stepsPanel.Children.Add(row);
        }
        filling = false;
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
        MacroPlayer.Reload();
    }

    void UpdateStepDelay(int index, int delayMs)
    {
        var data = MacroStore.Read();
        var seq = MacroStore.ForDigit(data, SelectedDigit);
        if (index < 0 || index >= seq.Steps.Length) return;
        var arr = (MacroStep[])seq.Steps.Clone();
        arr[index] = arr[index] with { DelayMs = delayMs };
        MacroStore.Write(MacroStore.WithSequence(data, seq with { Steps = arr }));
        MacroPlayer.Reload();
    }

    void DeleteStep(int index)
    {
        var data = MacroStore.Read();
        var seq = MacroStore.ForDigit(data, SelectedDigit);
        if (index < 0 || index >= seq.Steps.Length) return;
        var arr = seq.Steps.Where((_, i) => i != index).ToArray();
        MacroStore.Write(MacroStore.WithSequence(data, seq with { Steps = arr }));
        MacroPlayer.Reload();
        LoadSelected();
    }
}
