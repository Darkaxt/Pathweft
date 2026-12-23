// Ported from LenovoLegionToolkit.WPF/Controls/Dashboard/GPUStatusControl.xaml.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Graphics;

internal sealed class GraphicsCardView : Border
{
    readonly IGraphicsCardReader reader;
    readonly IGpuPreferenceStore preferences;
    readonly IGraphicsCardActions actions;
    readonly Func<bool> isHybridMode;
    readonly TextBlock stateText = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock detailText = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    readonly Button closeProgramsButton = new() { Content = "Close programs", Margin = new(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    readonly Button restartCardButton = new() { Content = "Restart card", Visibility = Visibility.Collapsed };
    readonly TextBlock actionStatus = new() { FontSize = 11, Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    readonly StackPanel processList = new() { Margin = new(0, 8, 0, 0) };
    GraphicsCardStatus lastStatus = GraphicsCardStatus.Empty();
    bool busy;

#if DEBUG
    internal Func<string, string, string, string, int> PromptForVerification;
    internal GraphicsCardStatus LastStatusForVerification => lastStatus;
    internal bool CloseButtonVisibleForVerification => closeProgramsButton.Visibility == Visibility.Visible;
    internal bool RestartButtonVisibleForVerification => restartCardButton.Visibility == Visibility.Visible;
    internal string ActionStatusForVerification => actionStatus.Text;
    internal string StateTextForVerification => stateText.Text;
    internal Task CloseProgramsForVerification() => CloseProgramsAsync();
    internal Task RestartCardForVerification() => RestartCardAsync();
#endif

    internal GraphicsCardView(
        IGraphicsCardReader reader = null,
        IGpuPreferenceStore preferences = null,
        IGraphicsCardActions actions = null,
        Func<bool> isHybridMode = null)
    {
        this.preferences = preferences ?? new RegistryGpuPreferenceStore();
        this.reader = reader ?? new NvapiGraphicsCardReader(this.preferences);
        this.actions = actions ?? new SystemGraphicsCardActions();
        this.isHybridMode = isHybridMode ?? (() => true);

        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 10, 0, 6);
        Padding = new Thickness(12, 10, 12, 10);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "Border");
        SetResourceReference(BackgroundProperty, "Surface");

        detailText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        actionStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        closeProgramsButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        restartCardButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(closeProgramsButton, "Close programs using the graphics card");
        AutomationProperties.SetName(restartCardButton, "Restart the graphics card");
        closeProgramsButton.Click += async (_, _) => await CloseProgramsAsync();
        restartCardButton.Click += async (_, _) => await RestartCardAsync();

        var header = new DockPanel { LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(stateText);
        left.Children.Add(detailText);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(closeProgramsButton);
        right.Children.Add(restartCardButton);
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(left);
        header.Children.Add(right);

        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(actionStatus);
        root.Children.Add(processList);
        Child = root;
    }

    internal async Task RefreshAsync(CancellationToken cancel = default)
    {
        var status = await reader.ReadAsync(isHybridMode(), cancel);
        ApplyStatus(status);
    }

    internal void ApplyStatus(GraphicsCardStatus status)
    {
        lastStatus = status ?? GraphicsCardStatus.Empty();
        if (!lastStatus.IsNvidiaLaptop || lastStatus.State == GraphicsCardState.NotFound)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;

        stateText.Text = lastStatus.State switch
        {
            GraphicsCardState.Off => "Graphics card: Off",
            GraphicsCardState.On => "Graphics card: On",
            GraphicsCardState.Active => "Graphics card: Active",
            GraphicsCardState.DisplayConnected => "Graphics card: Display connected",
            _ => "Graphics card: Unknown"
        };
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(lastStatus.PerformanceState) && lastStatus.State != GraphicsCardState.Off)
            parts.Add(lastStatus.PerformanceState);
        if (lastStatus.DisplayConnected)
            parts.Add("Display connected");
        detailText.Text = string.Join(" · ", parts);

        // GPU-02: only in Hybrid mode and with no display on the card.
        bool canControl = lastStatus.HybridMode && !lastStatus.DisplayConnected && lastStatus.State is GraphicsCardState.On or GraphicsCardState.Active;
        closeProgramsButton.Visibility = canControl && lastStatus.Processes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        restartCardButton.Visibility = canControl && !string.IsNullOrEmpty(lastStatus.DeviceId) ? Visibility.Visible : Visibility.Collapsed;
        closeProgramsButton.IsEnabled = !busy;
        restartCardButton.IsEnabled = !busy;

        RebuildProcessList();
    }

    void RebuildProcessList()
    {
        processList.Children.Clear();
        if (lastStatus.Processes.Length == 0) return;

        foreach (var proc in lastStatus.Processes)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = true };
            var combo = new ComboBox { Width = 165, Margin = new Thickness(8, 0, 0, 0) };
            combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
            combo.Items.Add("Let Windows decide");
            combo.Items.Add("Power saving");
            combo.Items.Add("High performance");
            combo.SelectedIndex = (int)proc.Preference;
            combo.IsEnabled = !string.IsNullOrWhiteSpace(proc.ExecutablePath);
            AutomationProperties.SetName(combo, $"Graphics preference for {proc.Name}");
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex < 0 || string.IsNullOrWhiteSpace(proc.ExecutablePath)) return;
                var pref = (GpuPreference)combo.SelectedIndex;
                if (!preferences.Set(proc.ExecutablePath, pref))
                    ShowActionStatus($"Could not save graphics preference for {proc.Name}.");
            };
            DockPanel.SetDock(combo, Dock.Right);
            row.Children.Add(combo);

            var label = new TextBlock
            {
                Text = $"{proc.Name} (PID {proc.Pid})",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            row.Children.Add(label);
            processList.Children.Add(row);
        }
    }

    int Ask(string question, string detail, string okLabel, string cancelLabel)
    {
#if DEBUG
        if (PromptForVerification != null) return PromptForVerification(question, detail, okLabel, cancelLabel);
#endif
        return PromptDialog.Choose(Window.GetWindow(this), question, detail, okLabel, cancelLabel);
    }

    void ShowActionStatus(string text)
    {
        actionStatus.Text = text ?? "";
        actionStatus.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    async Task CloseProgramsAsync()
    {
        if (busy) return;
        busy = true;
        closeProgramsButton.IsEnabled = restartCardButton.IsEnabled = false;
        try
        {
            // Re-read before acting: the card may have gone off or had a display connected since the last read.
            var current = await reader.ReadAsync(isHybridMode(), CancellationToken.None);
            ApplyStatus(current);
            if (current.State == GraphicsCardState.Off) { ShowActionStatus("The graphics card is already off."); return; }
            if (!current.HybridMode || current.DisplayConnected) { ShowActionStatus("A display is connected to the graphics card."); return; }
            if (current.Processes.Length == 0) { ShowActionStatus("No programs are using the graphics card."); return; }

            string names = string.Join(", ", current.Processes.Select(p => p.Name));
            if (Ask("Close programs using the graphics card?", $"Pathweft will ask these programs to close: {names}", "Close programs", "Cancel") != 0)
                return;

            var stillOpen = new List<GraphicsProcessInfo>();
            foreach (var proc in current.Processes)
            {
                var (closed, _) = await actions.CloseProcessPolitelyAsync(proc.Pid, proc.Name, CancellationToken.None);
                if (!closed) stillOpen.Add(proc);
            }

            if (stillOpen.Count > 0)
            {
                string openNames = string.Join(", ", stillOpen.Select(p => p.Name));
                if (Ask("End programs that stayed open?", $"These programs did not close: {openNames}. End them now?", "End programs", "Cancel") == 0)
                {
                    var failed = new List<string>();
                    foreach (var proc in stillOpen)
                    {
                        var (ended, _) = await actions.EndProcessAsync(proc.Pid, proc.Name, CancellationToken.None);
                        if (!ended) failed.Add(proc.Name);
                    }
                    ShowActionStatus(failed.Count == 0 ? "Ended the remaining programs." : $"Could not end: {string.Join(", ", failed)}.");
                }
                else
                {
                    ShowActionStatus($"Left open: {openNames}.");
                }
            }
            else
            {
                ShowActionStatus("Closed the programs using the graphics card.");
            }
            ApplyStatus(await reader.ReadAsync(isHybridMode(), CancellationToken.None));
        }
        finally
        {
            busy = false;
            ApplyStatus(lastStatus);
        }
    }

    async Task RestartCardAsync()
    {
        if (busy) return;
        busy = true;
        closeProgramsButton.IsEnabled = restartCardButton.IsEnabled = false;
        try
        {
            var current = await reader.ReadAsync(isHybridMode(), CancellationToken.None);
            ApplyStatus(current);
            if (current.State == GraphicsCardState.Off) { ShowActionStatus("The graphics card is already off."); return; }
            if (!current.HybridMode || current.DisplayConnected) { ShowActionStatus("A display is connected to the graphics card."); return; }
            if (string.IsNullOrEmpty(current.DeviceId)) { ShowActionStatus("The graphics card device id was not found."); return; }

            if (Ask("Restart the graphics card?", "Pathweft will restart the NVIDIA graphics device through the administrator session.", "Restart card", "Cancel") != 0)
                return;

            var (ok, message) = await actions.RestartCardAsync(current.DeviceId, CancellationToken.None);
            ShowActionStatus(ok ? message : $"Restart failed: {message}");
            ApplyStatus(await reader.ReadAsync(isHybridMode(), CancellationToken.None));
        }
        finally
        {
            busy = false;
            ApplyStatus(lastStatus);
        }
    }
}
