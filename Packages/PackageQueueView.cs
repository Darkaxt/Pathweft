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
    // #50 item 6 (MAINT-101): the summary is count chips in their state colours over a bar with one segment per state.
    readonly WrapPanel summary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 2, 0, 0) };
    readonly Grid overall = new() { Height = 5, Margin = new(0, 8, 0, 8) };
    readonly Button cancelAll, clearFinished, collapse;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool collapsed;
    string shownCounts;

    internal UIElement Root { get; }
    internal int CardCountForVerification => list.Children.Count;
    internal string SummaryForVerification => string.Join(" · ", summary.Children.OfType<Border>().Select(c => ((TextBlock)c.Child).Text));
    internal string[] SummaryTonesForVerification => summary.Children.OfType<Border>().Select(c => (string)c.Tag).ToArray();
    internal string[] BarSegmentsForVerification => overall.Children.OfType<Border>().Select(b => (string)b.Tag).ToArray();
    internal Row RowForVerification(PackageQueueItem item) => rows.TryGetValue(item, out var row) ? row : null;

    internal PackageQueueView(PackageQueue queue, Action<PackageQueueItem> reinstall)
    {
        this.queue = queue;
        this.reinstall = reinstall;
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
    bool retired;

    /// Audit issue 141: the window closed; the timer stops and later renders do nothing.
    internal void Retire() { retired = true; timer.Stop(); }

    internal void Sync()
    {
        if (retired) return;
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
        if (retired) { timer.Stop(); return; }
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
        var counts = new (int Count, string Text, string Tone)[]
        {
            (running, "running", "Accent"), (queued, "queued", "Muted"), (waiting, "waiting for an app", "TransferWarn"),
            (done, "done", "NetworkAllowed"), (failed, "failed", "TransferError"), (other, "skipped or cancelled", "Muted"),
        };
        string key = string.Join("|", counts.Select(c => c.Count));
        if (key != shownCounts)
        {
            shownCounts = key;
            summary.Children.Clear();
            foreach (var (count, text, tone) in counts)
                if (count > 0) summary.Children.Add(MaintenanceDialogParts.Pill($"{count:N0} {text}", tone));
        }
        // Finished operations fill their state's segment, running ones the blue segment by their progress; the rest is the track.
        double runningDone = items.Where(i => i.State == PackageQueueState.Running).Sum(i => i.Progress ?? 0);
        var segments = new (double Weight, string Tone)[]
        {
            (done, "NetworkAllowed"), (failed, "TransferError"), (other, "Muted"), (runningDone, "Accent"),
            (items.Length - done - failed - other - runningDone, "Palette.14FFFFFF"),
        };
        overall.Children.Clear();
        overall.ColumnDefinitions.Clear();
        foreach (var (weight, tone) in segments)
        {
            if (weight <= 0) continue;
            overall.ColumnDefinitions.Add(new() { Width = new GridLength(weight, GridUnitType.Star) });
            var part = new Border { CornerRadius = new(2.5), Margin = new(0, 0, 1, 0), Tag = tone };
            part.SetResourceReference(Border.BackgroundProperty, tone);
            Grid.SetColumn(part, overall.ColumnDefinitions.Count - 1);
            overall.Children.Add(part);
        }
        overall.ToolTip = items.Length == 0 ? null : $"{items.Length - running - queued - waiting:N0} of {items.Length:N0} finished";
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

    internal sealed class Row
    {
        readonly PackageQueueView owner;
        readonly PackageQueueItem item;
        readonly Border stripe = new() { Width = 3, CornerRadius = new(1.5), Margin = new(0, 0, 10, 0) };
        readonly TextBlock icon = new() { FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, Width = 22, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock name = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        // #50 item 6: manager, action and version change as chips, as the confirm dialog shows them; the follow-up step as its own chip.
        readonly WrapPanel detail = new() { Margin = new(0, 3, 0, 0) };
        readonly Border stepChip = MaintenanceDialogParts.Pill("", "Accent");
        // #50 item 7 (MAINT-102): the running apps as chips with +N, and a pulsing dot while the update waits for them to close.
        readonly WrapPanel apps = new() { Margin = new(0, 3, 0, 0), Visibility = Visibility.Collapsed };
        readonly System.Windows.Shapes.Ellipse waitDot = new() { Width = 8, Height = 8, Margin = new(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        readonly DoubleAnimation dotPulse = new(0.3, 1, TimeSpan.FromMilliseconds(800)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        string shownApps;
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
            waitDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TransferWarn");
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
            foreach (var (chip, tone) in new[] { (item.ManagerName, "Muted"), (shown.ActionLabel, "Muted"), (versions, "Accent") })
                if (!string.IsNullOrWhiteSpace(chip)) detail.Children.Add(MaintenanceDialogParts.Pill(chip, tone));
            detail.Children.Add(stepChip);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(name);
            text.Children.Add(detail);
            text.Children.Add(apps);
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

            status.Text = StatusLine(state, item.StateLabel, item.Message);
            bool stepShown = item.Step.Length > 0 && state is not (PackageQueueState.Succeeded or PackageQueueState.RestartRequired);
            stepChip.Visibility = stepShown ? Visibility.Visible : Visibility.Collapsed;
            if (stepShown) ((TextBlock)stepChip.Child).Text = item.Step;
            UpdateApps(state);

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

        internal string[] DetailChipsForVerification => detail.Children.OfType<Border>().Where(c => c.Visibility == Visibility.Visible).Select(c => ((TextBlock)c.Child).Text).ToArray();
        internal string[] AppChipsForVerification => apps.Visibility == Visibility.Visible ? apps.Children.OfType<Border>().Select(c => ((TextBlock)c.Child).Text).ToArray() : [];
        internal bool WaitDotForVerification => apps.Visibility == Visibility.Visible && waitDot.Visibility == Visibility.Visible;
        internal string[] ActionsForVerification => actions.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible).Select(b => b.Content as string).ToArray();
        internal string StatusForVerification => status.Text;

        void UpdateApps(PackageQueueState state)
        {
            bool waiting = state == PackageQueueState.WaitingForApp;
            IReadOnlyList<string> names = state is PackageQueueState.Succeeded or PackageQueueState.RestartRequired or PackageQueueState.Cancelled ? [] : item.AppList;
            string key = waiting + "|" + string.Join("|", names);
            if (key == shownApps) return;
            shownApps = key;
            apps.Children.Clear();
            apps.Visibility = names.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (names.Count == 0) { waitDot.BeginAnimation(UIElement.OpacityProperty, null); return; }
            apps.Children.Add(waitDot);
            waitDot.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
            waitDot.BeginAnimation(UIElement.OpacityProperty, waiting ? dotPulse : null);
            foreach (string app in names.Take(3)) apps.Children.Add(MaintenanceDialogParts.Pill(app, "TransferWarn"));
            if (names.Count > 3)
            {
                var more = MaintenanceDialogParts.Pill($"+{names.Count - 3}", "Muted");
                more.ToolTip = string.Join(", ", names.Skip(3));
                apps.Children.Add(more);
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
            // MAINT-102: while waiting for the app, close it now or leave the update for later.
            if (item.State == PackageQueueState.WaitingForApp)
            {
                actions.Children.Add(Small("Close and update", () => owner.queue.CloseNow(item)));
                actions.Children.Add(Small("Update later", () => owner.queue.Cancel(item)));
            }
            else if (item.CanCancel) actions.Children.Add(Small("Cancel", () => owner.queue.Cancel(item)));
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
