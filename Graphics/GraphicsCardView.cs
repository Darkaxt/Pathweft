// Ported from LenovoLegionToolkit.WPF/Controls/Dashboard/GPUStatusControl.xaml.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer.GraphicsCards;

internal sealed class GraphicsCardView : Border
{
    readonly IGraphicsCardReader reader;
    readonly IGpuPreferenceStore preferences;
    readonly IGraphicsCardActions actions;
    readonly Func<CancellationToken, Task<bool>> isHybridModeAsync;
    readonly TextBlock stateText = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock detailText = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    readonly Button closeProgramsButton = new() { Content = "Close programs", Margin = new(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    readonly Button restartCardButton = new() { Content = "Restart card", Visibility = Visibility.Collapsed };
    readonly TextBlock actionStatus = new() { FontSize = 11, Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    readonly StackPanel processList = new() { Margin = new(0, 8, 0, 0) };
    readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    GraphicsCardStatus lastStatus = GraphicsCardStatus.Empty();
    bool busy;
    bool refreshing;
    bool activePage;
    GraphicsProcessInfo[] shown = [];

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
        Func<CancellationToken, Task<bool>> isHybridModeAsync = null)
    {
        this.preferences = preferences ?? new RegistryGpuPreferenceStore();
        this.reader = reader ?? new NvapiGraphicsCardReader(this.preferences);
        this.actions = actions ?? new SystemGraphicsCardActions();
        this.isHybridModeAsync = isHybridModeAsync ?? QueryHybridModeAsync;

        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 6, 0, 8);
        Padding = new Thickness(12, 10, 12, 10);
        SetResourceReference(StyleProperty, "AuxiliaryCard");

        SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Palette.E8EEF6");
        detailText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        actionStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        closeProgramsButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        restartCardButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(closeProgramsButton, "Close programs using the graphics card");
        AutomationProperties.SetName(restartCardButton, "Restart the graphics card");
        closeProgramsButton.Click += async (_, _) => await CloseProgramsAsync();
        restartCardButton.Click += async (_, _) => await RestartCardAsync();

        // Side by side when there is room, else the buttons under the state.
        var header = new WrapPanel();
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(stateText);
        left.Children.Add(detailText);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(closeProgramsButton);
        right.Children.Add(restartCardButton);
        header.Children.Add(left);
        header.Children.Add(right);

        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(actionStatus);
        root.Children.Add(processList);
        Child = root;

        pollTimer.Tick += (_, _) => _ = SafeRefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && activePage) StartPolling();
            else pollTimer.Stop();
        };
    }

    internal void SetActive(bool active)
    {
        activePage = active;
        if (active)
        {
            StartPolling();
            _ = SafeRefreshAsync();
        }
        else
        {
            pollTimer.Stop();
            Visibility = Visibility.Collapsed;
        }
    }

    void StartPolling()
    {
        if (!pollTimer.IsEnabled) pollTimer.Start();
    }

    async Task SafeRefreshAsync()
    {
        try { await RefreshAsync(); }
        catch { }
    }

    static async Task<bool> QueryHybridModeAsync(CancellationToken cancel)
    {
        try
        {
            var info = await LaptopClient.StatusAsync(cancel).ConfigureAwait(false);
            string state = info?.Feature("graphics")?.State;
            return state is "hybrid" or "auto";
        }
        catch { return false; }
    }

    internal async Task RefreshAsync(CancellationToken cancel = default)
    {
        if (refreshing) return;
        refreshing = true;
        try
        {
            bool hybrid = await isHybridModeAsync(cancel);
            var status = await reader.ReadAsync(hybrid, cancel);
            ApplyStatus(status);
        }
        finally
        {
            refreshing = false;
        }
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
        if (!string.IsNullOrWhiteSpace(lastStatus.PerformanceState) && lastStatus.State is not (GraphicsCardState.Off or GraphicsCardState.Unknown))
            parts.Add(lastStatus.PerformanceState);
        if (lastStatus.DisplayConnected == true)
            parts.Add("Display connected");
        else if (lastStatus.DisplayConnected == null && lastStatus.State != GraphicsCardState.Off)
            parts.Add("Display state unknown");
        detailText.Text = string.Join(" · ", parts);

        // GPU-02: only in Hybrid mode, confirmed no display connected (DisplayConnected == false), and On or Active.
        bool canControl = lastStatus.HybridMode && lastStatus.DisplayConnected == false && lastStatus.State is GraphicsCardState.On or GraphicsCardState.Active;
        bool hasClosable = lastStatus.Processes.Any(p => !p.IsProtected);
        closeProgramsButton.Visibility = canControl && hasClosable ? Visibility.Visible : Visibility.Collapsed;
        restartCardButton.Visibility = canControl && !string.IsNullOrEmpty(lastStatus.DeviceId) ? Visibility.Visible : Visibility.Collapsed;
        closeProgramsButton.IsEnabled = !busy;
        restartCardButton.IsEnabled = !busy;

        // Only when the list changed: a rebuild takes the keyboard focus from it.
        if (!lastStatus.Processes.SequenceEqual(shown) && !HasOpenPreferenceDropDown())
            RebuildProcessList();
    }

    bool HasOpenPreferenceDropDown()
    {
        foreach (UIElement child in processList.Children)
        {
            if (child is Panel panel)
            {
                foreach (UIElement item in panel.Children)
                    if (item is ComboBox cb && cb.IsDropDownOpen) return true;
            }
        }
        return false;
    }

    void RebuildProcessList()
    {
        processList.Children.Clear();
        shown = [.. lastStatus.Processes];
        if (lastStatus.Processes.Length == 0) return;

        foreach (var proc in lastStatus.Processes)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = true };
            var combo = new ComboBox { Width = 165, Margin = new Thickness(8, 0, 0, 0) };
            combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
            combo.Items.Add("Let Windows decide");
            combo.Items.Add("Power saving");
            combo.Items.Add("High performance");
            int committedIndex = (int)proc.Preference;
            combo.SelectedIndex = committedIndex;
            combo.IsEnabled = !string.IsNullOrWhiteSpace(proc.ExecutablePath);
            AutomationProperties.SetName(combo, $"Graphics preference for {proc.Name}");
            bool reverting = false;
            combo.SelectionChanged += (_, _) =>
            {
                if (reverting || combo.SelectedIndex < 0 || string.IsNullOrWhiteSpace(proc.ExecutablePath)) return;
                int chosen = combo.SelectedIndex;
                var pref = (GpuPreference)chosen;
                if (preferences.Set(proc.ExecutablePath, pref))
                {
                    committedIndex = chosen;
                    if (shown.Count(p => p.ExecutablePath.Equals(proc.ExecutablePath, StringComparison.OrdinalIgnoreCase)) == 1) // else the next look shows it in each row
                        shown = [.. shown.Select(p => p.ExecutablePath.Equals(proc.ExecutablePath, StringComparison.OrdinalIgnoreCase) ? p with { Preference = pref } : p)];
                }
                else
                {
                    reverting = true;
                    combo.SelectedIndex = committedIndex;
                    reverting = false;
                    ShowActionStatus($"Could not save graphics preference for {proc.Name}.");
                }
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
            bool hybrid = await isHybridModeAsync(CancellationToken.None);
            var current = await reader.ReadAsync(hybrid, CancellationToken.None);
            ApplyStatus(current);
            if (current.State == GraphicsCardState.Off) { ShowActionStatus("The graphics card is already off."); return; }
            if (!current.HybridMode || current.DisplayConnected != false) { ShowActionStatus("Cannot close programs while a display may be connected to the graphics card."); return; }
            var closable = current.Processes.Where(p => !p.IsProtected).ToArray();
            if (closable.Length == 0) { ShowActionStatus("No closeable programs are using the graphics card."); return; }

            string names = string.Join(", ", closable.Select(p => $"{p.Name} (PID {p.Pid})"));
            if (Ask("Close programs using the graphics card?", $"Pathweft will ask these programs to close: {names}", "Close programs", "Cancel") != 0)
                return;

            var stillOpen = new List<GraphicsProcessInfo>();
            foreach (var proc in closable)
            {
                var (closed, _) = await actions.CloseProcessPolitelyAsync(proc.Pid, proc.Name, proc.StartTimeUtc, CancellationToken.None);
                if (!closed) stillOpen.Add(proc);
            }

            if (stillOpen.Count > 0)
            {
                string openNames = string.Join(", ", stillOpen.Select(p => $"{p.Name} (PID {p.Pid})"));
                if (Ask("End programs that stayed open?", $"These programs did not close: {openNames}. End them now?", "End programs", "Cancel") == 0)
                {
                    var failed = new List<string>();
                    foreach (var proc in stillOpen)
                    {
                        var (ended, _) = await actions.EndProcessAsync(proc.Pid, proc.Name, proc.StartTimeUtc, CancellationToken.None);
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
            ApplyStatus(await reader.ReadAsync(hybrid, CancellationToken.None));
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
            bool hybrid = await isHybridModeAsync(CancellationToken.None);
            var current = await reader.ReadAsync(hybrid, CancellationToken.None);
            ApplyStatus(current);
            if (current.State == GraphicsCardState.Off) { ShowActionStatus("The graphics card is already off."); return; }
            if (!current.HybridMode || current.DisplayConnected != false) { ShowActionStatus("Cannot restart while a display may be connected to the graphics card."); return; }
            if (string.IsNullOrEmpty(current.DeviceId)) { ShowActionStatus("The graphics card device id was not found."); return; }

            if (Ask("Restart the graphics card?",
                "Pathweft will restart the NVIDIA graphics device through the administrator session. Programs that use the graphics card may fail or close.",
                "Restart card", "Cancel") != 0)
                return;

            current = await reader.ReadAsync(hybrid, CancellationToken.None); // it may have gone off, or got a display, while the question was open
            if (current.State == GraphicsCardState.Off || current.DisplayConnected != false) { ApplyStatus(current); ShowActionStatus("The graphics card changed meanwhile. Nothing was restarted."); return; }

            var (ok, message) = await actions.RestartCardAsync(current.DeviceId, CancellationToken.None);
            ShowActionStatus(ok ? message : $"Restart failed: {message}");
            ApplyStatus(await reader.ReadAsync(hybrid, CancellationToken.None));
        }
        finally
        {
            busy = false;
            ApplyStatus(lastStatus);
        }
    }
}
