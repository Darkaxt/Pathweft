using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-91, NET-92, NET-93: Settings > Network recording.
internal sealed class NetworkRecordingPage : ContentControl
{
    sealed record ProgramGroup(string Target, string Name, string Path, long[] Ids);
    sealed record HistoryField(string Key, string Label, TextBox Box);

    static readonly string[] ClearPeriods = ["The last hour", "The last day", "A period you choose…", "Everything"];
    static readonly (string Key, string Label)[] HistorySpecs =
    [
        ("fine_days", "Per connection (days)"),
        ("minute_hours", "Per minute (hours)"),
        ("hour_days", "Per hour (days)"),
        ("day_days", "Per day (days)"),
        ("size_cap_mb", "Size limit (MB)"),
    ];

    internal static event Action HistoryCleared;

#if DEBUG
    internal static Func<string, string, bool> ConfirmForVerification;
    internal static Func<(DateTimeOffset, DateTimeOffset)?> PeriodForVerification;
    internal static TimeSpan ClearPollIntervalForVerification = TimeSpan.FromSeconds(2);
#endif

    readonly NetworkClient client;
    readonly TextBlock errorText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    readonly StackPanel serviceNotRecorded = new();
    readonly StackPanel serviceHistory = new();
    readonly StackPanel serviceClear = new();
    readonly CheckBox excludeLocalBox = new() { Content = "Leave out traffic inside the local network", Margin = new(0, 3, 0, 6) };
    readonly StackPanel excludedList = new() { Margin = new(0, 0, 0, 4) };
    readonly Button addExcludedButton = new() { Content = "Leave out a program…", MaxWidth = 240, Padding = new(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 2, 0, 6) };
    readonly TextBlock leftOutSinceText = new() { Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    readonly CheckBox reverseDnsBox = new() { Content = "Read device names by reverse DNS", Margin = new(0, 4, 0, 10) };
    readonly HistoryField[] historyFields;
    readonly Button resetHistoryButton = new() { Content = "Use the standard values", MaxWidth = 240, Padding = new(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 6) };
    readonly TextBlock sizeInUseText = new() { Margin = new(0, 0, 0, 10), Visibility = Visibility.Collapsed };
    readonly ComboBox clearPeriodCombo = new();
    readonly ComboBox clearProgramCombo = new() { DisplayMemberPath = "Name" };
    readonly Button clearButton = new() { Content = "Clear…", Padding = new(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 4) };
    readonly TextBlock clearedText = new() { Margin = new(0, 2, 0, 0), Visibility = Visibility.Collapsed };

    NetworkOptions options;
    ProgramGroup[] programs = [];
    bool filling, clearing;
    readonly HashSet<string> committing = new(StringComparer.Ordinal);
    long generation;

    internal NetworkRecordingPage(NetworkClient client = null)
    {
        this.client = client ?? NetworkClient.Shared;
        Focusable = false;
        AutomationProperties.SetName(this, "Network recording");

        errorText.SetResourceReference(TextBlock.ForegroundProperty, "RiskCaution");
        leftOutSinceText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        sizeInUseText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        clearedText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        addExcludedButton.SetResourceReference(StyleProperty, "Tab");
        resetHistoryButton.SetResourceReference(StyleProperty, "Tab");
        clearButton.SetResourceReference(StyleProperty, "Tab");
        clearPeriodCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        clearProgramCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");

        AutomationProperties.SetName(excludeLocalBox, "Leave out traffic inside the local network");
        AutomationProperties.SetName(addExcludedButton, "Leave out a program");
        AutomationProperties.SetName(reverseDnsBox, "Read device names by reverse DNS");
        AutomationProperties.SetName(resetHistoryButton, "Use the standard values");
        AutomationProperties.SetName(clearPeriodCombo, "Period to clear");
        AutomationProperties.SetName(clearProgramCombo, "Program to clear");
        AutomationProperties.SetName(clearButton, "Clear history");

        foreach (var label in ClearPeriods) clearPeriodCombo.Items.Add(label);
        clearPeriodCombo.SelectedIndex = 0;

        excludeLocalBox.Click += async (_, _) => await ToggleExcludeLocalAsync();
        addExcludedButton.Click += async (_, _) => await PickExcludedProgramAsync();
        reverseDnsBox.Click += (_, _) =>
        {
            if (filling) return;
            NetworkPrefs.Shared.ReverseDns = reverseDnsBox.IsChecked == true;
            NetworkPrefs.Shared.Save();
        };
        resetHistoryButton.Click += async (_, _) => await ResetHistoryAsync();
        clearButton.Click += async (_, _) => await ClearHistoryAsync();

        serviceNotRecorded.Children.Add(SectionHead("Not recorded", 0));
        serviceNotRecorded.Children.Add(excludeLocalBox);
        serviceNotRecorded.Children.Add(excludedList);
        serviceNotRecorded.Children.Add(addExcludedButton);
        serviceNotRecorded.Children.Add(leftOutSinceText);

        serviceHistory.Children.Add(SectionHead("How long history is kept", 4));
        historyFields = HistorySpecs.Select(s =>
        {
            var box = new TextBox().Styled(true);
            AutomationProperties.SetName(box, s.Label);
            var field = new HistoryField(s.Key, s.Label, box);
            box.LostFocus += async (_, _) => await CommitHistoryAsync(field);
            box.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await CommitHistoryAsync(field);
            };
            serviceHistory.Children.Add(ChoiceRow(s.Label, box));
            return field;
        }).ToArray();
        serviceHistory.Children.Add(resetHistoryButton);
        serviceHistory.Children.Add(sizeInUseText);

        serviceClear.Children.Add(SectionHead("Clear history", 4));
        serviceClear.Children.Add(ChoiceRow("Period", clearPeriodCombo));
        serviceClear.Children.Add(ChoiceRow("Program", clearProgramCombo));
        serviceClear.Children.Add(clearButton);
        serviceClear.Children.Add(clearedText);

        var root = new StackPanel();
        root.Children.Add(errorText);
        root.Children.Add(serviceNotRecorded);
        root.Children.Add(reverseDnsBox);
        root.Children.Add(serviceHistory);
        root.Children.Add(serviceClear);
        Content = root;

        SyncLocalPrefs();
        SetServiceEnabled(false);
        Loaded += (_, _) => NetworkPrefs.Changed += OnPrefsChanged;
        Unloaded += (_, _) => NetworkPrefs.Changed -= OnPrefsChanged;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _ = RefreshAsync();
        };
    }

    static TextBlock SectionHead(string text, double top) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new(0, top, 0, 4) };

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

    void OnPrefsChanged() => Dispatcher.BeginInvoke(SyncLocalPrefs);

    void SyncLocalPrefs()
    {
        filling = true;
        reverseDnsBox.IsChecked = NetworkPrefs.Shared.ReverseDns;
        filling = false;
    }

    void SetError(string message)
    {
        errorText.Text = message ?? "";
        errorText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetServiceEnabled(bool enabled)
    {
        serviceNotRecorded.IsEnabled = enabled;
        serviceHistory.IsEnabled = enabled;
        serviceClear.IsEnabled = enabled;
        clearButton.IsEnabled = enabled && !clearing;
    }

    internal async Task RefreshAsync()
    {
        long seq = Interlocked.Increment(ref generation);
        SyncLocalPrefs();
        try
        {
            var opts = await NetworkOptions.ReadAsync(client, CancellationToken.None);
            if (seq != Volatile.Read(ref generation)) return;
            if (opts == null)
            {
                SetServiceEnabled(false);
                SetError(client.LastError ?? "The network monitor service is not running.");
                return;
            }
            var appsAnswer = await client.RequestAsync("apps", null, CancellationToken.None);
            var healthAnswer = await client.RequestAsync("health", null, CancellationToken.None);
            if (seq != Volatile.Read(ref generation)) return;
            if (appsAnswer is { } a) programs = GroupPrograms(NetworkIdentity.Parse(a).Apps);
            ApplyOptions(opts);
            ApplyHealth(healthAnswer);
            SetServiceEnabled(true);
            SetError(null);
        }
        catch (InvalidOperationException error)
        {
            if (seq != Volatile.Read(ref generation)) return;
            SetError(error.Message);
        }
    }

    static ProgramGroup[] GroupPrograms(NetworkIdentity[] apps) =>
        apps.Where(a => a.Kind is "app" or "service")
            .GroupBy(a => a.Target, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.OrderByDescending(x => x.FirstSeen).First();
                return new ProgramGroup(g.Key, first.Name, first.Path ?? first.Key, g.Select(x => x.Id).Distinct().OrderBy(id => id).ToArray());
            })
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .GroupBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(g => g.Count() == 1 ? g : g.Select(p => p with { Name = $"{p.Name} ({p.Path})" }))
            .ToArray();

    void ApplyOptions(NetworkOptions next)
    {
        options = next;
        filling = true;
        try
        {
            excludeLocalBox.IsChecked = next.ExcludeLocal;
            RebuildExcludedList(next.ExcludedApps);
            if (next.LeftOutSince is { } since)
            {
                string date = DateTimeOffset.FromUnixTimeSeconds(since).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
                leftOutSinceText.Text = $"Left out since {date}: totals do not contain it";
                leftOutSinceText.Visibility = Visibility.Visible;
            }
            else leftOutSinceText.Visibility = Visibility.Collapsed;

            foreach (var f in historyFields)
            {
                if (next.Limits.TryGetValue(f.Key, out var lim)) f.Box.ToolTip = $"{lim.Low} to {lim.High}";
                if (!f.Box.IsKeyboardFocusWithin && next.History.TryGetValue(f.Key, out long val))
                    f.Box.Text = val.ToString(CultureInfo.InvariantCulture);
            }
            RebuildProgramCombo();
        }
        finally { filling = false; }
    }

    void RebuildExcludedList(long[] excludedIds)
    {
        excludedList.Children.Clear();
        if (excludedIds.Length == 0) return;
        var set = excludedIds.ToHashSet();
        var shown = new HashSet<long>();
        foreach (var group in programs)
        {
            if (!group.Ids.Any(set.Contains)) continue;
            foreach (long id in group.Ids) shown.Add(id);
            excludedList.Children.Add(ExcludedRow(group.Name, group.Path, group.Ids));
        }
        foreach (long id in excludedIds.Where(id => !shown.Contains(id)))
            excludedList.Children.Add(ExcludedRow($"Program #{id}", null, [id]));
    }

    Grid ExcludedRow(string name, string path, long[] ids)
    {
        var row = new Grid { Margin = new(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 0, 8, 0) };
        if (!string.IsNullOrEmpty(path)) label.ToolTip = path;
        var remove = new Button { Content = "Record again", Padding = new(8, 3, 8, 3), VerticalAlignment = VerticalAlignment.Center };
        remove.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(remove, $"Record {name} again");
        remove.Click += async (_, _) => await RemoveExcludedIdsAsync(ids);
        row.Children.Add(label);
        Grid.SetColumn(remove, 1);
        row.Children.Add(remove);
        return row;
    }

    void RebuildProgramCombo()
    {
        string selectedTarget = (clearProgramCombo.SelectedItem as ProgramGroup)?.Target;
        clearProgramCombo.Items.Clear();
        var all = new ProgramGroup("", "All programs", null, []);
        clearProgramCombo.Items.Add(all);
        ProgramGroup restore = all;
        foreach (var p in programs)
        {
            clearProgramCombo.Items.Add(p);
            if (selectedTarget != null && string.Equals(p.Target, selectedTarget, StringComparison.OrdinalIgnoreCase)) restore = p;
        }
        clearProgramCombo.SelectedItem = restore;
    }

    void ApplyHealth(JsonElement? health)
    {
        if (health is not { } root || !root.TryGetProperty("store", out var store) || store.ValueKind != JsonValueKind.Object)
        {
            sizeInUseText.Visibility = Visibility.Collapsed;
            return;
        }
        long used = NetworkTraffic.Long(store, "used_bytes");
        long file = NetworkTraffic.Long(store, "file_bytes");
        long perDay = NetworkTraffic.Long(store, "bytes_per_day_estimate");
        string text = $"In use: {MainWindow.Fmt(used)}";
        if (file > 0 && file != used) text += $" ({MainWindow.Fmt(file)} on disk)";
        if (perDay > 0) text += $", about {MainWindow.Fmt(perDay)} a day";
        sizeInUseText.Text = text;
        sizeInUseText.Visibility = Visibility.Visible;
    }

    async Task ToggleExcludeLocalAsync()
    {
        if (filling || options == null) return;
        bool want = excludeLocalBox.IsChecked == true;
        long seq = Interlocked.Increment(ref generation);
        try
        {
            var next = await NetworkOptions.SetAsync(client, new { exclude_local = want }, CancellationToken.None);
            if (seq != Volatile.Read(ref generation)) return;
            ApplyOptions(next);
            SetError(null);
        }
        catch (InvalidOperationException error)
        {
            if (seq != Volatile.Read(ref generation)) return;
            filling = true; excludeLocalBox.IsChecked = options.ExcludeLocal; filling = false;
            SetError(error.Message);
        }
    }

    async Task PickExcludedProgramAsync()
    {
        if (options == null) return;
        var current = options.ExcludedApps.ToHashSet();
        var choices = programs.Where(p => !p.Ids.All(current.Contains)).ToArray();
        var chosen = ProgramPickerDialog.Ask(Window.GetWindow(this), choices);
        if (chosen != null) await AddExcludedIdsAsync(chosen.Ids);
    }

    async Task AddExcludedIdsAsync(long[] ids)
    {
        if (options == null) return;
        var nextIds = options.ExcludedApps.Concat(ids).Distinct().OrderBy(id => id).ToArray();
        await SetExcludedAppsAsync(nextIds);
    }

    async Task RemoveExcludedIdsAsync(long[] ids)
    {
        if (options == null) return;
        var drop = ids.ToHashSet();
        var nextIds = options.ExcludedApps.Where(id => !drop.Contains(id)).ToArray();
        await SetExcludedAppsAsync(nextIds);
    }

    async Task SetExcludedAppsAsync(long[] nextIds)
    {
        long seq = Interlocked.Increment(ref generation);
        try
        {
            var next = await NetworkOptions.SetAsync(client, new { excluded_apps = nextIds }, CancellationToken.None);
            if (seq != Volatile.Read(ref generation)) return;
            ApplyOptions(next);
            SetError(null);
        }
        catch (InvalidOperationException error)
        {
            if (seq != Volatile.Read(ref generation)) return;
            SetError(error.Message);
        }
    }

    async Task CommitHistoryAsync(HistoryField field)
    {
        // Enter commits, and leaving the box while that runs would ask again.
        if (!committing.Add(field.Key)) return;
        try { await CommitHistoryValueAsync(field); }
        finally { committing.Remove(field.Key); }
    }

    async Task CommitHistoryValueAsync(HistoryField field)
    {
        if (filling || options == null) return;
        if (!options.History.TryGetValue(field.Key, out long current)) return;
        string raw = field.Box.Text.Trim();
        bool limited = options.Limits.TryGetValue(field.Key, out var lim);
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) || limited && (value < lim.Low || value > lim.High))
        {
            field.Box.Text = current.ToString(CultureInfo.InvariantCulture);
            SetError(limited ? $"{field.Label}: enter a number from {lim.Low} to {lim.High}." : $"{field.Label}: enter a whole number.");
            return;
        }
        if (value == current) return;
        if (value < current && !Confirm($"{field.Label}: {value} instead of {current}?", "Older rows will be deleted at the service's next clean-up.", "Keep less"))
        {
            field.Box.Text = current.ToString(CultureInfo.InvariantCulture);
            return;
        }
        long seq = Interlocked.Increment(ref generation);
        try
        {
            var change = new Dictionary<string, object> { [field.Key] = value };
            var next = await NetworkOptions.SetAsync(client, new { history = change }, CancellationToken.None);
            if (seq != Volatile.Read(ref generation)) return;
            ApplyOptions(next);
            if (next.History.TryGetValue(field.Key, out long applied)) field.Box.Text = applied.ToString(CultureInfo.InvariantCulture);
            SetError(null);
        }
        catch (InvalidOperationException error)
        {
            if (seq != Volatile.Read(ref generation)) return;
            field.Box.Text = current.ToString(CultureInfo.InvariantCulture);
            SetError(error.Message);
        }
    }

    async Task ResetHistoryAsync()
    {
        if (options == null) return;
        // The service does not report the base config values separately, so always ask before resetting.
        if (!Confirm("Use the standard history limits?", "Any shorter limit deletes older rows at the service's next clean-up.", "Keep less")) return;
        long seq = Interlocked.Increment(ref generation);
        try
        {
            var change = HistorySpecs.ToDictionary(s => s.Key, _ => (object)null);
            var next = await NetworkOptions.SetAsync(client, new { history = change }, CancellationToken.None);
            if (seq != Volatile.Read(ref generation)) return;
            ApplyOptions(next);
            foreach (var f in historyFields)
                if (next.History.TryGetValue(f.Key, out long v)) f.Box.Text = v.ToString(CultureInfo.InvariantCulture);
            SetError(null);
        }
        catch (InvalidOperationException error)
        {
            if (seq != Volatile.Read(ref generation)) return;
            SetError(error.Message);
        }
    }

    async Task ClearHistoryAsync()
    {
        if (clearing || options == null) return;
        var now = DateTimeOffset.UtcNow;
        long start, end;
        bool everything = false;
        switch (clearPeriodCombo.SelectedIndex)
        {
            case 0: start = now.AddHours(-1).ToUnixTimeSeconds(); end = now.ToUnixTimeSeconds(); break;
            case 1: start = now.AddDays(-1).ToUnixTimeSeconds(); end = now.ToUnixTimeSeconds(); break;
            case 2:
                var chosen = AskPeriod(now.AddDays(-1), now);
                if (chosen == null) return;
                start = chosen.Value.From.ToUnixTimeSeconds(); end = chosen.Value.To.ToUnixTimeSeconds();
                break;
            default: start = 0; end = now.ToUnixTimeSeconds(); everything = true; break;
        }

        var selectedProgram = clearProgramCombo.SelectedItem as ProgramGroup;
        long[] targetIds = selectedProgram is { Ids.Length: > 0 } ? selectedProgram.Ids : null;
        string programText = targetIds != null ? selectedProgram.Name : "all programs";

        JsonElement? periodAnswer;
        try { periodAnswer = await client.RequestAsync("clear_period", new { start, end }, CancellationToken.None); }
        catch (InvalidOperationException error) { SetError(error.Message); return; }
        if (periodAnswer is not { } pa) { SetServiceEnabled(false); SetError(client.LastError ?? "The network monitor service is not running."); return; }
        if (pa.TryGetProperty("running", out var runningProp) && runningProp.ValueKind == JsonValueKind.True)
        {
            SetError("History is still being cleared; try again in a moment.");
            return;
        }
        long realStart = NetworkTraffic.Long(pa, "start"), realEnd = NetworkTraffic.Long(pa, "end");
        string periodText = everything ? "everything recorded until now"
            : PerformancePanel.PeriodText(DateTimeOffset.FromUnixTimeSeconds(realStart), DateTimeOffset.FromUnixTimeSeconds(realEnd));

        if (!Confirm($"Clear {periodText} for {programText}?", "The list of programs and their names stays. This cannot be undone.", "Clear"))
            return;

        clearing = true;
        clearButton.IsEnabled = false;
        clearButton.Content = "Clearing…";
        clearedText.Visibility = Visibility.Collapsed;
        SetError(null);
        try
        {
            if (targetIds == null)
                await RunOneClearAsync(realStart, realEnd, null);
            else
                foreach (long id in targetIds) await RunOneClearAsync(realStart, realEnd, id);

            clearedText.Text = $"Cleared {periodText} for {programText}.";
            clearedText.Visibility = Visibility.Visible;
            var healthAnswer = await client.RequestAsync("health", null, CancellationToken.None);
            ApplyHealth(healthAnswer);
            HistoryCleared?.Invoke();
        }
        catch (InvalidOperationException error) { SetError(error.Message); }
        finally
        {
            clearing = false;
            clearButton.Content = "Clear…";
            clearButton.IsEnabled = serviceClear.IsEnabled;
        }
    }

    async Task RunOneClearAsync(long start, long end, long? appId)
    {
        object req = appId is { } id ? new { start, end, app = id, confirmed = true } : new { start, end, confirmed = true };
        try
        {
            if (await client.RequestAsync("clear", req, CancellationToken.None) == null)
                throw new InvalidOperationException(client.LastError ?? "The network monitor service is not running.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("did not answer in time", StringComparison.OrdinalIgnoreCase))
        {
            // An unacknowledged submission may have run, but global idle cannot prove that it did.
            throw new InvalidOperationException("The clear request was not acknowledged. Its outcome is unknown.", error);
        }
        await WaitForClearDoneAsync(start, end);
    }

    async Task WaitForClearDoneAsync(long start, long end)
    {
        TimeSpan interval =
#if DEBUG
            ClearPollIntervalForVerification;
#else
            TimeSpan.FromSeconds(2);
#endif
        for (int i = 0; i < 600; i++)
        {
            var poll = await client.RequestAsync("clear_period", new { start, end }, CancellationToken.None);
            if (poll is not { } p || !p.TryGetProperty("running", out var r)
                || r.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidOperationException("Could not confirm whether history was cleared.");
            if (r.ValueKind == JsonValueKind.False) return;
            await Task.Delay(interval);
        }
        throw new InvalidOperationException("History is still being cleared.");
    }

    bool Confirm(string question, string detail, string acceptLabel)
    {
#if DEBUG
        if (ConfirmForVerification != null) return ConfirmForVerification(question, detail);
#endif
        return PromptDialog.Choose(Window.GetWindow(this), question, detail, acceptLabel, "Cancel") == 0;
    }

    (DateTimeOffset From, DateTimeOffset To)? AskPeriod(DateTimeOffset from, DateTimeOffset to)
    {
#if DEBUG
        if (PeriodForVerification != null) return PeriodForVerification();
#endif
        return NetworkPeriodDialog.Ask(Window.GetWindow(this), "Clear a period", "Next", from, to);
    }

    // ContextMenu-free searchable program picker, in the look of NetworkPeriodDialog.
    sealed class ProgramPickerDialog : Window
    {
        readonly ProgramGroup[] all;
        readonly TextBox search;
        readonly ListBox list = new() { Height = 260, Margin = new(0, 8, 0, 0), BorderThickness = new(0), Background = Brushes.Transparent };
        readonly Button accept;
        ProgramGroup chosen;

        internal static ProgramGroup Ask(Window owner, ProgramGroup[] items)
        {
            var dialog = new ProgramPickerDialog(owner, items);
#if DEBUG
            HiddenTrialPresentation.Prepare(dialog);
#endif
            return dialog.ShowDialog() == true ? dialog.chosen : null;
        }

        ProgramPickerDialog(Window owner, ProgramGroup[] items)
        {
            all = items;
            Title = "Leave out a program"; Width = 400; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Background = Brushes.Transparent;
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen; Owner = owner;
            FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 12; SetResourceReference(ForegroundProperty, "Palette.E8EEF6");

            search = new TextBox().Styled();
            AutomationProperties.SetName(search, "Search programs");
            search.TextChanged += (_, _) => Filter();

            list.DisplayMemberPath = "Name";
            AutomationProperties.SetName(list, "Programs");
            list.SelectionChanged += (_, _) => { chosen = list.SelectedItem as ProgramGroup; accept.IsEnabled = chosen != null; };
            list.MouseDoubleClick += (_, _) => { if (chosen != null) DialogResult = true; };

            var panel = new StackPanel(); panel.SetResourceReference(MarginProperty, "AuxiliaryMargin");
            panel.Children.Add(new TextBlock { Text = "Leave out a program", FontSize = 14, Margin = new(0, 0, 0, 10) });
            panel.Children.Add(search);
            panel.Children.Add(list);

            accept = new() { Content = "Leave out", IsDefault = true, Tag = "on", IsEnabled = false, Margin = new(6, 0, 0, 0) };
            accept.SetResourceReference(StyleProperty, "AuxiliaryAction");
            accept.Click += (_, _) => { if (chosen != null) DialogResult = true; };
            var cancel = new Button { Content = "Cancel", IsCancel = true }; cancel.SetResourceReference(StyleProperty, "AuxiliaryAction");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
            buttons.Children.Add(cancel); buttons.Children.Add(accept); panel.Children.Add(buttons);

            var root = new Grid { Background = MainWindow.Tint() }; root.Children.Add(panel); Content = root;
            AuxiliaryWindows.Prepare(this, root);
            SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);
            Loaded += (_, _) =>
            {
#if DEBUG
                if (!HiddenTrialPresentation.SuppressFocus(this))
#endif
                    search.Focus();
            };
            Filter();
        }

        void Filter()
        {
            string q = search.Text.Trim();
            list.Items.Clear();
            foreach (var p in all)
                if (q.Length == 0 || p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || (p.Path != null && p.Path.Contains(q, StringComparison.CurrentCultureIgnoreCase)))
                    list.Items.Add(p);
        }
    }

#if DEBUG
    internal string ErrorTextForVerification => errorText.Text;
    internal bool ServiceEnabledForVerification => serviceNotRecorded.IsEnabled && serviceHistory.IsEnabled && serviceClear.IsEnabled;
    internal bool ReverseDnsEnabledForVerification => reverseDnsBox.IsEnabled;
    internal int ExcludedCountForVerification => excludedList.Children.Count;
    internal string HistoryValueForVerification(string key) => historyFields.First(f => f.Key == key).Box.Text;
    internal Task ExcludeProgramForVerification(string targetPath) =>
        AddExcludedIdsAsync(programs.First(p => string.Equals(p.Path, targetPath, StringComparison.OrdinalIgnoreCase)).Ids);
    internal async Task SetHistoryForVerification(string key, string text)
    {
        var field = historyFields.First(f => f.Key == key);
        field.Box.Text = text;
        await CommitHistoryAsync(field);
    }
    internal Task ClearForVerification(int periodIndex, string programName = null)
    {
        clearPeriodCombo.SelectedIndex = periodIndex;
        if (programName == null) clearProgramCombo.SelectedIndex = 0;
        else clearProgramCombo.SelectedItem = clearProgramCombo.Items.OfType<ProgramGroup>().First(p => p.Name == programName);
        return ClearHistoryAsync();
    }
#endif
}
