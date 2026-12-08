using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FileExplorer;

// MAINT-69: the Windows apps operation queue as a panel: summary with overall progress, one card per operation with a
// state colour and icon, version change, live progress bar and its output on demand. Rows are kept per item and
// updated in place; a 250 ms timer refreshes running rows instead of one UI dispatch per output line.
internal sealed class PackageQueueView
{
    // The card's state line: the state, then the message unless it only repeats the state (MAINT-78).
    internal static string StatusLine(PackageQueueState state, string label, string message)
    {
        message ??= "";
        bool repeats = message.Trim().TrimEnd('.').Equals(label, StringComparison.OrdinalIgnoreCase);
        bool blocked = state is PackageQueueState.BlockedFork or PackageQueueState.BlockedIgnored && message.StartsWith("Blocked:", StringComparison.OrdinalIgnoreCase);
        return message.Length > 0 && !repeats && !blocked ? $"{label} — {message}" : label;
    }

    readonly PackageQueue queue;
    readonly Action<PackageQueueItem> reinstall;
    readonly Dictionary<PackageQueueItem, Row> rows = [];
    readonly StackPanel list = new();
    readonly ScrollViewer scroll;
    readonly TextBlock summary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
    readonly ProgressBar overall = new() { Maximum = 1, Height = 5, Margin = new(0, 8, 0, 8) };
    readonly Button cancelAll, clearFinished, collapse;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool collapsed;

    internal UIElement Root { get; }
    internal int CardCountForVerification => list.Children.Count;
    internal string SummaryForVerification => summary.Text;

    internal PackageQueueView(PackageQueue queue, Action<PackageQueueItem> reinstall)
    {
        this.queue = queue;
        this.reinstall = reinstall;
        summary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(overall, "Overall queue progress");

        var header = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        cancelAll = Small("Cancel all", queue.CancelAll);
        clearFinished = Small("Clear finished", queue.ClearFinished);
        collapse = Small("Hide", () => { collapsed = !collapsed; Sync(); });
        buttons.Children.Add(cancelAll);
        buttons.Children.Add(clearFinished);
        buttons.Children.Add(collapse);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new TextBlock { Text = "Operation queue", FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(summary);
        header.Children.Add(title);

        scroll = new ScrollViewer { Content = list, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(overall);
        root.Children.Add(scroll);
        Root = root;
        timer.Tick += (_, _) => Tick();
    }

    static Button Small(string text, Action click)
    {
        var b = new Button { Content = text, MinHeight = 24, Padding = new(10, 1, 10, 1), Margin = new(4, 0, 0, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
        b.Click += (_, _) => click();
        return b;
    }

    // Structural update: rows added or removed, states changed. Runs on the UI thread.
    internal void Sync()
    {
        var items = queue.Items.ToArray();
        foreach (var gone in rows.Keys.Except(items).ToArray()) rows.Remove(gone);
        list.Children.Clear();
        // Running first, then waiting and queued in order, then finished (newest first).
        foreach (var item in items.Where(i => i.CanCancel).OrderBy(i => i.State == PackageQueueState.Running ? 0 : 1)
            .Concat(items.Where(i => !i.CanCancel).Reverse()))
        {
            if (!rows.TryGetValue(item, out var row)) rows[item] = row = new Row(this, item);
            row.Update();
            list.Children.Add(row.Card);
        }
        scroll.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        collapse.Content = collapsed ? "Show" : "Hide";
        UpdateSummary(items);
        bool active = items.Any(i => i.State is PackageQueueState.Running or PackageQueueState.WaitingForInstaller or PackageQueueState.WaitingForApp);
        if (active) timer.Start(); else timer.Stop();
    }

    void Tick()
    {
        foreach (var (item, row) in rows)
            if (item.State is PackageQueueState.Running or PackageQueueState.WaitingForInstaller or PackageQueueState.WaitingForApp) row.Update();
        UpdateSummary(queue.Items.ToArray());
    }

    void UpdateSummary(PackageQueueItem[] items)
    {
        int running = items.Count(i => i.State is PackageQueueState.Running or PackageQueueState.WaitingForInstaller);
        int queued = items.Count(i => i.State == PackageQueueState.Queued);
        int waiting = items.Count(i => i.State == PackageQueueState.WaitingForApp);
        int done = items.Count(i => i.State is PackageQueueState.Succeeded or PackageQueueState.RestartRequired);
        int failed = items.Count(i => i.State == PackageQueueState.Failed);
        int other = items.Length - running - queued - waiting - done - failed;
        var parts = new List<string>();
        if (running > 0) parts.Add($"{running} running");
        if (queued > 0) parts.Add($"{queued} queued");
        if (waiting > 0) parts.Add($"{waiting} waiting for an app to close");
        if (done > 0) parts.Add($"{done} done");
        if (failed > 0) parts.Add($"{failed} failed");
        if (other > 0) parts.Add($"{other} skipped or cancelled");
        summary.Text = string.Join(" · ", parts);
        double finished = items.Count(i => !i.CanCancel) + items.Where(i => i.State == PackageQueueState.Running).Sum(i => i.Progress ?? 0);
        overall.Value = items.Length == 0 ? 0 : finished / items.Length;
        overall.SetResourceReference(Control.ForegroundProperty, failed > 0 ? "TransferError" : running + queued + waiting == 0 ? "NetworkAllowed" : "Accent");
        cancelAll.Visibility = running + queued + waiting > 0 ? Visibility.Visible : Visibility.Collapsed;
        clearFinished.Visibility = items.Length > running + queued + waiting ? Visibility.Visible : Visibility.Collapsed;
    }

    static (string Brush, string Glyph) Look(PackageQueueState state) => state switch
    {
        PackageQueueState.Running => ("Accent", "\uE895"),
        PackageQueueState.WaitingForInstaller or PackageQueueState.WaitingForApp => ("TransferWarn", "\uE916"),
        PackageQueueState.Succeeded => ("NetworkAllowed", "\uE73E"),
        PackageQueueState.RestartRequired => ("TransferWarn", "\uE72C"),
        PackageQueueState.Failed => ("TransferError", "\uE783"),
        PackageQueueState.BlockedFork or PackageQueueState.BlockedIgnored => ("TransferWarn", "\uE72E"),
        PackageQueueState.Cancelled => ("Muted", "\uE711"),
        _ => ("Muted", "\uE823"),
    };

    sealed class Row
    {
        readonly PackageQueueView owner;
        readonly PackageQueueItem item;
        readonly Border stripe = new() { Width = 3, CornerRadius = new(1.5), Margin = new(0, 0, 10, 0) };
        readonly TextBlock icon = new() { FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, Width = 22, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock name = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock detail = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        readonly ProgressBar bar = new() { Maximum = 1, Height = 5, Width = 180, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock percent = new() { Width = 42, FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly Button outputToggle;
        readonly TextBox output = new()
        {
            IsReadOnly = true, MaxHeight = 140, Margin = new(35, 6, 0, 0), Padding = new(8, 6, 8, 6), BorderThickness = new(0),
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new("Cascadia Mono, Consolas"), FontSize = 11.5,
            Visibility = Visibility.Collapsed,
        };
        readonly DoubleAnimation pulse = new(0.35, 1, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        bool pulsing;
        PackageQueueState shownState = (PackageQueueState)(-1);
        PackageResolution shownResolution;
        int shownOutput = -1;
        bool showOutput;

        internal Border Card { get; }

        internal Row(PackageQueueView owner, PackageQueueItem item)
        {
            this.owner = owner;
            this.item = item;
            detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            percent.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            output.SetResourceReference(Control.BackgroundProperty, "Palette.0AFFFFFF");
            output.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
            AutomationProperties.SetName(bar, item.PackageName + " progress");
            AutomationProperties.SetName(output, item.PackageName + " output");
            outputToggle = Small("Output", () => { showOutput = !showOutput; shownOutput = -1; Update(); });

            // MAINT-81: the card describes the operation the owner started, through its follow-up steps.
            var shown = item.Shown;
            string target = !string.IsNullOrWhiteSpace(shown.Options.Version) ? shown.Options.Version : shown.Entry.NewVersion ?? "";
            string versions = shown.Operation switch
            {
                PackageOperationKind.Update when target.Length > 0 => $"{Or(shown.InstalledVersion)} → {target}",
                PackageOperationKind.Install when target.Length > 0 => target,
                _ => shown.InstalledVersion,
            };
            name.Text = item.PackageName;
            detail.Text = string.Join(" · ", new[] { item.ManagerName, shown.ActionLabel, versions }.Where(s => !string.IsNullOrWhiteSpace(s)));

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(name);
            text.Children.Add(detail);
            text.Children.Add(status);
            var progress = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            progress.Children.Add(percent);
            progress.Children.Add(bar);

            var line = new Grid();
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MinWidth = 160 });
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(icon, 1); Grid.SetColumn(text, 2); Grid.SetColumn(progress, 3); Grid.SetColumn(actions, 4);
            line.Children.Add(stripe); line.Children.Add(icon); line.Children.Add(text); line.Children.Add(progress); line.Children.Add(actions);

            var body = new StackPanel();
            body.Children.Add(line);
            body.Children.Add(output);
            Card = new Border { Child = body, CornerRadius = new(6), Padding = new(8, 7, 8, 7), Margin = new(0, 0, 0, 4) };
            Card.SetResourceReference(Border.BackgroundProperty, "Palette.0AFFFFFF");
        }

        static string Or(string version) => string.IsNullOrWhiteSpace(version) ? "unknown" : version;

        internal void Update()
        {
            var state = item.State;
            if (state != shownState || item.Resolution != shownResolution)
            {
                var (brush, glyph) = Look(state);
                stripe.SetResourceReference(Border.BackgroundProperty, brush);
                icon.SetResourceReference(TextBlock.ForegroundProperty, brush);
                status.SetResourceReference(TextBlock.ForegroundProperty, state is PackageQueueState.Queued or PackageQueueState.Cancelled ? "Muted" : brush);
                bar.SetResourceReference(Control.ForegroundProperty, brush);
                icon.Text = glyph;
                BuildActions();
                shownState = state;
                shownResolution = item.Resolution;
            }

            string line = StatusLine(state, item.StateLabel, item.Message);
            status.Text = item.Step.Length > 0 && state is not (PackageQueueState.Succeeded or PackageQueueState.RestartRequired) ? item.Step + " · " + line : line;

            bool running = state == PackageQueueState.Running;
            double? value = state switch
            {
                PackageQueueState.Succeeded or PackageQueueState.RestartRequired => 1,
                PackageQueueState.Running => item.Progress,
                PackageQueueState.Failed or PackageQueueState.Cancelled => item.Progress ?? 0,
                _ => 0,
            };
            bool indeterminate = running && value == null || state is PackageQueueState.WaitingForInstaller or PackageQueueState.WaitingForApp;
            bar.Value = indeterminate ? 1 : value ?? 0;
            percent.Text = running && value is { } v ? $"{v * 100:0}%" : "";
            // indeterminate progress pulses the bar; BeginAnimation(null) hands Opacity back to the local value
            if (indeterminate) { if (!pulsing) bar.BeginAnimation(UIElement.OpacityProperty, pulse); pulsing = true; }
            else { if (pulsing) bar.BeginAnimation(UIElement.OpacityProperty, null); pulsing = false; bar.Opacity = state == PackageQueueState.Queued ? 0.5 : 1; }

            outputToggle.Visibility = string.IsNullOrWhiteSpace(item.Output) ? Visibility.Collapsed : Visibility.Visible;
            outputToggle.Content = showOutput ? "Hide output" : "Output";
            output.Visibility = showOutput ? Visibility.Visible : Visibility.Collapsed;
            if (showOutput && shownOutput != item.OutputVersion)
            {
                shownOutput = item.OutputVersion;
                output.Text = item.Output.TrimEnd();
                output.ScrollToEnd();
            }
        }

        // MAINT-71: the package needs an install folder; retry with the folder the owner picks.
        void ChooseLocation()
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Install " + item.PackageName + " into" };
            if (pick.ShowDialog(Window.GetWindow(owner.Root)) == true) owner.queue.Retry(item, location: pick.FolderName);
        }

        void BuildActions()
        {
            actions.Children.Clear();
            actions.Children.Add(outputToggle);
            if (item.Resolution == PackageResolution.Reinstall)
                actions.Children.Add(Small("Uninstall, then install", () => owner.reinstall(item)));
            if (item.Resolution == PackageResolution.ChooseLocation)
                actions.Children.Add(Small("Choose folder, then install", ChooseLocation));
            // MAINT-74: the failed update left the app uninstalled.
            if (item.Resolution == PackageResolution.InstallMissing)
                actions.Children.Add(Small(item.Entry.NewVersion.Length > 0 ? "Install " + item.Entry.NewVersion : "Install", () => owner.queue.InstallMissing(item)));
            // MAINT-75: the app is running.
            if (item.Resolution == PackageResolution.AppInUse)
            {
                actions.Children.Add(Small("Close, update and reopen", () => owner.queue.UpdateWithApp(item, PackageAppAction.CloseAndReopen)));
                actions.Children.Add(Small("Update when it closes", () => owner.queue.UpdateWithApp(item, PackageAppAction.WaitForClose)));
            }
            if (item.CanCancel) actions.Children.Add(Small("Cancel", () => owner.queue.Cancel(item)));
            if (item.CanRetry && item.Resolution is not (PackageResolution.InstallMissing or PackageResolution.AppInUse))
            {
                actions.Children.Add(Small("Retry", () => owner.queue.Retry(item)));
                if (item.RetryAsAdmin) actions.Children.Add(Small("Retry as administrator", () => owner.queue.Retry(item, asAdmin: true)));
                if (item.RetryInteractive) actions.Children.Add(Small("Retry interactive", () => owner.queue.Retry(item, interactive: true)));
                if (item.RetrySkipHash) actions.Children.Add(Small("Retry skipping hash", () => owner.queue.Retry(item, skipHash: true)));
            }
        }
    }
}
