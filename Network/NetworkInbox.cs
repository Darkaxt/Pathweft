using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-81: list of network events with kind/severity/unread filters, search, sort, paging, and row actions.
internal sealed class NetworkInbox : Grid
{
    sealed record KindChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    internal sealed class EventRow
    {
        internal NetworkEvent Event { get; }
        public string Glyph { get; }
        public bool Warning => Event.Warning;
        public bool Read => Event.Read;
        public string Title => Event.Title;
        public FontWeight TitleWeight => Event.Read ? FontWeights.Normal : FontWeights.SemiBold;
        public string Details { get; }
        public string Program => Event.Program ?? "";
        public string TimeText { get; }
        public string TimeTip { get; }
        public string AccessibleName { get; }

        internal EventRow(NetworkEvent ev)
        {
            Event = ev;
            Glyph = NetworkEvent.Glyph(ev.Kind);
            Details = ev.Text2;
            var first = ev.Time.ToLocalTime();
            var last = ev.Last.ToLocalTime();
            TimeText = first.ToString("g", CultureInfo.CurrentCulture);
            TimeTip = ev.Count > 1 && last != first
                ? $"First: {first.ToString("F", CultureInfo.CurrentCulture)}\nLast: {last.ToString("F", CultureInfo.CurrentCulture)}"
                : first.ToString("F", CultureInfo.CurrentCulture);
            AccessibleName = $"{Title}, {Details}, {TimeText}, {(ev.Read ? "read" : "unread")}";
        }
    }

    const int PageSize = 200;

    readonly Func<NetworkClient> getClient;
    readonly TextBox searchBox = new() { MinWidth = 200, MinHeight = 32 };
    readonly ComboBox kindCombo = new() { MinWidth = 170, MinHeight = 32 };
    readonly ComboBox showCombo = new() { MinWidth = 120, MinHeight = 32 };
    readonly ComboBox sortCombo = new() { MinWidth = 130, MinHeight = 32 };
    readonly Button markAllButton = new() { Content = "Mark all read", VerticalAlignment = VerticalAlignment.Bottom, Margin = new(8, 0, 0, 6) };
    readonly Button clearButton = new() { Content = "Clear list", VerticalAlignment = VerticalAlignment.Bottom, Margin = new(8, 0, 0, 6) };
    readonly TextBlock countText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 4) };
    readonly ListView list = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
    readonly Button showOlderButton = new() { Content = "Show older", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed };

    readonly List<NetworkEvent> loaded = [];
    bool truncated, everVisible, unloaded, loadedOnce, serviceAvailable;
    bool busy, hintRefreshing, pendingHintRefresh;
    long lastUnread, lastTotal, lastUnfilteredNewest;
    long lastHintUnread = -1, lastHintTotal = -1, lastHintNewest = -1;
    long loadSeq;
    string errorMessage;
    CancellationTokenSource refreshCancel;

    internal event Action<NetworkEvent> Open;
    internal event Action Changed;

#if DEBUG
    internal Func<bool> AskClearForVerification;
    internal EventRow[] RowsForVerification => list.ItemsSource as EventRow[] ?? [];
    internal string CountTextForVerification => countText.Text;
    internal bool ShowOlderVisibleForVerification => showOlderButton.Visibility == Visibility.Visible;
    internal bool MarkAllEnabledForVerification => markAllButton.IsEnabled;
    internal bool ClearEnabledForVerification => clearButton.IsEnabled;
    internal void SetSearchForVerification(string text) => searchBox.Text = text;
    internal void SetKindForVerification(string kindId)
    {
        for (int i = 0; i < kindCombo.Items.Count; i++)
            if (kindCombo.Items[i] is KindChoice k && k.Id == kindId) { kindCombo.SelectedIndex = i; return; }
    }
    internal void SetShowForVerification(int index) => showCombo.SelectedIndex = index;
    internal void SetSortForVerification(int index) => sortCombo.SelectedIndex = index;
    internal Task ShowOlderForVerification() => LoadOlderAsync();
    internal Task ClickRowForVerification(int index) => index >= 0 && index < RowsForVerification.Length ? OpenRowAsync(RowsForVerification[index]) : Task.CompletedTask;
    internal Task MarkAllReadForVerification() => MarkAllReadAsync();
    internal Task ClearListForVerification() => ClearListAsync();
    internal Task RemoveRowForVerification(int index) => index >= 0 && index < RowsForVerification.Length ? RemoveRowAsync(RowsForVerification[index]) : Task.CompletedTask;
    internal Task WaitRefreshForVerification() => activeRefresh;
    Task activeRefresh = Task.CompletedTask;
#endif

    internal NetworkInbox(Func<NetworkClient> client)
    {
        getClient = client ?? throw new ArgumentNullException(nameof(client));
        Margin = new(0, 10, 0, 0);
        AutomationProperties.SetName(this, "Network events");

        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = GridLength.Auto });

        BuildBar();
        BuildList();

        countText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        SetRow(countText, 1);
        Children.Add(countText);

        showOlderButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(showOlderButton, "Show older events");
        showOlderButton.Click += async (_, _) => await LoadOlderAsync();
        SetRow(showOlderButton, 3);
        Children.Add(showOlderButton);

        UpdateButtons();
        Loaded += (_, _) => unloaded = false;
        Unloaded += (_, _) => { unloaded = true; refreshCancel?.Cancel(); };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            everVisible = true;
            unloaded = false;
            if (!loadedOnce || pendingHintRefresh)
            {
                pendingHintRefresh = false;
                TrackRefresh(RefreshAsync());
            }
        };
    }

    void BuildBar()
    {
        var bar = new DockPanel { LastChildFill = true };
        Children.Add(bar);

        void Captioned(string caption, FrameworkElement control)
        {
            var group = new StackPanel { Margin = new(0, 0, 16, 6), VerticalAlignment = VerticalAlignment.Bottom };
            var label = new TextBlock { Text = caption, FontSize = 11, Margin = new(0, 0, 0, 3) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            group.Children.Add(label);
            control.Margin = new Thickness(0);
            group.Children.Add(control);
            DockPanel.SetDock(group, Dock.Left);
            bar.Children.Add(group);
        }

        searchBox.SetResourceReference(StyleProperty, "PerformanceFilter");
        searchBox.Tag = "Search events";
        AutomationProperties.SetName(searchBox, "Search events");
        searchBox.TextChanged += (_, _) => ApplyView();
        Captioned("Search", searchBox);

        kindCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(kindCombo, "Event kind");
        kindCombo.Items.Add(new KindChoice(null, "All kinds"));
        foreach (var k in NetworkEvent.Kinds) kindCombo.Items.Add(new KindChoice(k.Id, k.Label));
        kindCombo.SelectedIndex = 0;
        kindCombo.SelectionChanged += (_, _) => { if (everVisible) TrackRefresh(RefreshAsync()); };
        Captioned("Kind", kindCombo);

        showCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(showCombo, "Show events");
        showCombo.Items.Add("Everything");
        showCombo.Items.Add("Warnings");
        showCombo.Items.Add("Unread");
        showCombo.SelectedIndex = 0;
        showCombo.SelectionChanged += (_, _) => { if (everVisible) TrackRefresh(RefreshAsync()); };
        Captioned("Show", showCombo);

        sortCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(sortCombo, "Sort events");
        sortCombo.Items.Add("Newest first");
        sortCombo.Items.Add("Program");
        sortCombo.Items.Add("Kind");
        sortCombo.SelectedIndex = 0;
        sortCombo.SelectionChanged += (_, _) => ApplyView();
        Captioned("Sort", sortCombo);

        clearButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(clearButton, "Clear list");
        clearButton.Click += async (_, _) => await ClearListAsync();
        DockPanel.SetDock(clearButton, Dock.Right);
        bar.Children.Add(clearButton);

        markAllButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(markAllButton, "Mark all read");
        markAllButton.Click += async (_, _) => await MarkAllReadAsync();
        DockPanel.SetDock(markAllButton, Dock.Right);
        bar.Children.Add(markAllButton);

        bar.Children.Add(new Border());
    }

    void BuildList()
    {
        list.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        AutomationProperties.SetName(list, "Network events");
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);

        var itemStyle = new Style(typeof(ListViewItem)) { BasedOn = Application.Current?.TryFindResource(typeof(ListViewItem)) as Style };
        var readTrigger = new DataTrigger { Binding = new Binding("Read"), Value = true };
        readTrigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Muted")));
        itemStyle.Triggers.Add(readTrigger);
        itemStyle.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding("AccessibleName")));
        list.ItemContainerStyle = itemStyle;

        var view = new GridView { AllowsColumnReorder = false };
        view.Columns.Add(new GridViewColumn { Header = "", CellTemplate = GlyphCell(), Width = 30 });
        view.Columns.Add(new GridViewColumn { Header = "Event", CellTemplate = EventCell(), Width = 300 });
        view.Columns.Add(new GridViewColumn { Header = "Details", CellTemplate = TextCell("Details"), Width = 260 });
        view.Columns.Add(new GridViewColumn { Header = "Program", CellTemplate = TextCell("Program"), Width = 150 });
        view.Columns.Add(new GridViewColumn { Header = "Time", CellTemplate = TimeCell(), Width = 140 });
        list.View = view;
        list.SizeChanged += (_, _) =>
        {
            double others = view.Columns[0].Width + view.Columns[2].Width + view.Columns[3].Width + view.Columns[4].Width;
            view.Columns[1].Width = Math.Max(160, list.ActualWidth - others - 28);
        };

        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            var item = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListViewItem;
            if (item?.DataContext is EventRow row) _ = OpenRowAsync(row);
        };
        list.PreviewKeyDown += (_, e) =>
        {
            if (list.SelectedItem is not EventRow row) return;
            if (e.Key == Key.Enter) { e.Handled = true; _ = OpenRowAsync(row); }
            else if (e.Key == Key.Delete) { e.Handled = true; _ = RemoveRowAsync(row); }
        };

        list.ContextMenu = new ContextMenu();
        list.ContextMenuOpening += (_, e) =>
        {
            var item = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListViewItem;
            if (item?.DataContext is not EventRow row) { e.Handled = true; return; }
            list.ContextMenu.Items.Clear();
            var showItem = new MenuItem { Header = row.Event.Kind switch { "ask_connect" => "Show in Protect", "device" => "Show in Network Scanner", _ => "Show in Traffic Monitor" } };
            showItem.Click += (_, _) => _ = OpenRowAsync(row);
            list.ContextMenu.Items.Add(showItem);
            if (!row.Read)
            {
                var markItem = new MenuItem { Header = "Mark read" };
                markItem.Click += (_, _) => _ = MarkReadAsync(row);
                list.ContextMenu.Items.Add(markItem);
            }
            var removeItem = new MenuItem { Header = "Remove" };
            removeItem.Click += (_, _) => _ = RemoveRowAsync(row);
            list.ContextMenu.Items.Add(removeItem);
        };

        SetRow(list, 2);
        Children.Add(list);
    }

    static DataTemplate GlyphCell()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Muted")));
        var warn = new DataTrigger { Binding = new Binding("Warning"), Value = true };
        warn.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("RiskCaution")));
        style.Triggers.Add(warn);

        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding("Glyph"));
        text.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe Fluent Icons"));
        text.SetValue(TextBlock.FontSizeProperty, 14d);
        text.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(FrameworkElement.StyleProperty, style);
        return new DataTemplate { VisualTree = text };
    }

    static DataTemplate EventCell()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding("Title"));
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Title"));
        text.SetBinding(TextBlock.FontWeightProperty, new Binding("TitleWeight"));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataTemplate { VisualTree = text };
    }

    static DataTemplate TextCell(string property)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(property));
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(property));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataTemplate { VisualTree = text };
    }

    static DataTemplate TimeCell()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding("TimeText"));
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding("TimeTip"));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataTemplate { VisualTree = text };
    }

    void TrackRefresh(Task task)
    {
#if DEBUG
        activeRefresh = task;
#endif
    }

    bool HasServiceFilter() => SelectedKindId() != null || showCombo.SelectedIndex > 0;

    string SelectedKindId() => (kindCombo.SelectedItem as KindChoice)?.Id;

    Dictionary<string, object> BuildFilterArgs(long? before, int limit)
    {
        var args = new Dictionary<string, object> { ["limit"] = limit };
        if (SelectedKindId() is { } kind) args["kinds"] = new[] { kind };
        if (showCombo.SelectedIndex == 1) args["severity"] = "warning";
        else if (showCombo.SelectedIndex == 2) args["unread"] = true;
        if (before is { } id) args["before"] = id;
        return args;
    }

    internal Task RefreshAsync() => RefreshCoreAsync(keepError: false);

    async Task RefreshCoreAsync(bool keepError)
    {
        long seq = Interlocked.Increment(ref loadSeq);
        refreshCancel?.Cancel();
        refreshCancel?.Dispose();
        var cts = new CancellationTokenSource();
        refreshCancel = cts;

        bool unfiltered = !HasServiceFilter();
        var args = BuildFilterArgs(null, PageSize);
        var client = getClient();
        try
        {
            var answer = await client.RequestAsync("events", args, cts.Token);
            if (unloaded || seq != Volatile.Read(ref loadSeq)) return;
            if (answer is not { } root)
            {
                serviceAvailable = false;
                loadedOnce = true;
                loaded.Clear();
                truncated = false;
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                ApplyView();
                return;
            }
            serviceAvailable = true;
            loadedOnce = true;
            if (!keepError) errorMessage = null;
            loaded.Clear();
            loaded.AddRange(NetworkEvent.Parse(root));
            truncated = root.TryGetProperty("truncated", out var tr) && tr.ValueKind == JsonValueKind.True;
            lastUnread = NetworkTraffic.Long(root, "unread");
            lastTotal = NetworkTraffic.Long(root, "total");
            if (unfiltered) lastUnfilteredNewest = loaded.Count > 0 ? loaded.Max(e => e.Id) : 0;
            lastHintUnread = lastUnread;
            lastHintTotal = lastTotal;
            if (unfiltered) lastHintNewest = lastUnfilteredNewest;
            ApplyView();
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException error)
        {
            if (unloaded || seq != Volatile.Read(ref loadSeq)) return;
            errorMessage = error.Message;
            ApplyView();
        }
    }

    async Task LoadOlderAsync()
    {
        if (busy || loaded.Count == 0) return;
        long smallest = loaded.Min(e => e.Id);
        long seq = Volatile.Read(ref loadSeq);
        busy = true;
        UpdateButtons();
        var client = getClient();
        try
        {
            var answer = await client.RequestAsync("events", BuildFilterArgs(smallest, PageSize), CancellationToken.None);
            if (unloaded || seq != Volatile.Read(ref loadSeq)) return;
            if (answer is not { } root)
            {
                serviceAvailable = false;
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                ApplyView();
                return;
            }
            errorMessage = null;
            var seen = loaded.Select(e => e.Id).ToHashSet();
            foreach (var ev in NetworkEvent.Parse(root))
                if (seen.Add(ev.Id)) loaded.Add(ev);
            truncated = root.TryGetProperty("truncated", out var tr) && tr.ValueKind == JsonValueKind.True;
            lastUnread = NetworkTraffic.Long(root, "unread");
            lastTotal = NetworkTraffic.Long(root, "total");
            ApplyView();
        }
        catch (InvalidOperationException error)
        {
            if (unloaded) return;
            errorMessage = error.Message;
            ApplyView();
        }
        finally
        {
            busy = false;
            UpdateButtons();
        }
    }

    internal void Hint(long unread, long total, long newest)
    {
        if (unloaded) return;
        if (!everVisible) { pendingHintRefresh = true; return; }
        if (unread == lastHintUnread && total == lastHintTotal && newest == lastHintNewest) return;
        if (!IsVisible) { pendingHintRefresh = true; return; }
        if (hintRefreshing) return;
        hintRefreshing = true;
        _ = RunHintRefreshAsync(newest);
    }

    async Task RunHintRefreshAsync(long hintedNewest)
    {
        try
        {
            var task = RefreshAsync();
            TrackRefresh(task);
            await task;
            if (!unloaded && serviceAvailable) lastHintNewest = hintedNewest;
        }
        finally { hintRefreshing = false; }
    }

    async Task OpenRowAsync(EventRow row)
    {
        var ev = row.Event;
        if (!ev.Read)
        {
            // What was clicked opens also when the service could not mark it.
            if (await MarkReadAsync(row)) ev = ev with { Read = true };
            if (unloaded) return;
        }
        Open?.Invoke(ev);
    }

    async Task<bool> MarkReadAsync(EventRow row)
    {
        if (busy) return false;
        busy = true;
        UpdateButtons();
        var client = getClient();
        try
        {
            var answer = await client.RequestAsync("events_read", new { ids = new[] { row.Event.Id } }, CancellationToken.None);
            if (unloaded) return false;
            if (answer == null)
            {
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                await RefreshCoreAsync(keepError: true);
                return false;
            }
            errorMessage = null;
            int idx = loaded.FindIndex(e => e.Id == row.Event.Id);
            if (idx >= 0 && !loaded[idx].Read)
            {
                loaded[idx] = loaded[idx] with { Read = true };
                if (lastUnread > 0) lastUnread--;
                lastHintUnread = lastUnread;
            }
            ApplyView();
            Changed?.Invoke();
            return true;
        }
        catch (InvalidOperationException error)
        {
            if (unloaded) return false;
            errorMessage = error.Message;
            await RefreshCoreAsync(keepError: true);
            return false;
        }
        finally
        {
            busy = false;
            UpdateButtons();
        }
    }

    async Task RemoveRowAsync(EventRow row)
    {
        if (busy) return;
        busy = true;
        UpdateButtons();
        var client = getClient();
        try
        {
            var answer = await client.RequestAsync("events_remove", new { ids = new[] { row.Event.Id } }, CancellationToken.None);
            if (unloaded) return;
            if (answer == null)
            {
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                await RefreshCoreAsync(keepError: true);
                return;
            }
            errorMessage = null;
            int idx = loaded.FindIndex(e => e.Id == row.Event.Id);
            if (idx >= 0)
            {
                if (!loaded[idx].Read && lastUnread > 0) lastUnread--;
                if (lastTotal > 0) lastTotal--;
                loaded.RemoveAt(idx);
                lastHintUnread = lastUnread;
                lastHintTotal = lastTotal;
            }
            ApplyView();
            Changed?.Invoke();
        }
        catch (InvalidOperationException error)
        {
            if (unloaded) return;
            errorMessage = error.Message;
            await RefreshCoreAsync(keepError: true);
        }
        finally
        {
            busy = false;
            UpdateButtons();
        }
    }

    async Task<long?> ResolveNewestUnfilteredIdAsync(NetworkClient client)
    {
        if (!HasServiceFilter()) return loaded.Count > 0 ? loaded.Max(e => e.Id) : lastUnfilteredNewest;
        var answer = await client.RequestAsync("events", new { limit = 1 }, CancellationToken.None);
        if (answer is not { } root) return null;
        var top = NetworkEvent.Parse(root);
        lastUnfilteredNewest = top.Length > 0 ? top[0].Id : 0;
        return lastUnfilteredNewest;
    }

    async Task MarkAllReadAsync()
    {
        if (busy) return;
        busy = true;
        UpdateButtons();
        var client = getClient();
        try
        {
            var through = await ResolveNewestUnfilteredIdAsync(client);
            if (unloaded) return;
            if (through is not { } id)
            {
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                await RefreshCoreAsync(keepError: true);
                return;
            }
            if (id <= 0) return;
            var answer = await client.RequestAsync("events_read", new { through = id }, CancellationToken.None);
            if (unloaded) return;
            if (answer == null)
            {
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                await RefreshCoreAsync(keepError: true);
                return;
            }
            errorMessage = null;
            for (int i = 0; i < loaded.Count; i++)
                if (loaded[i].Id <= id && !loaded[i].Read) loaded[i] = loaded[i] with { Read = true };
            lastUnread = 0;
            lastHintUnread = 0;
            ApplyView();
            Changed?.Invoke();
        }
        catch (InvalidOperationException error)
        {
            if (unloaded) return;
            errorMessage = error.Message;
            await RefreshCoreAsync(keepError: true);
        }
        finally
        {
            busy = false;
            UpdateButtons();
        }
    }

    async Task ClearListAsync()
    {
        if (busy) return;
        bool confirmed =
#if DEBUG
            AskClearForVerification != null ? AskClearForVerification() :
#endif
            PromptDialog.Choose(Window.GetWindow(this), "Clear the list of events?", "Every event is removed. The recorded traffic stays.", "Clear", "Cancel") == 0;
        if (!confirmed) return;

        busy = true;
        UpdateButtons();
        var client = getClient();
        try
        {
            var through = await ResolveNewestUnfilteredIdAsync(client);
            if (unloaded) return;
            if (through is not { } id)
            {
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                await RefreshCoreAsync(keepError: true);
                return;
            }
            if (id <= 0) return;
            var answer = await client.RequestAsync("events_remove", new { through = id }, CancellationToken.None);
            if (unloaded) return;
            if (answer == null)
            {
                errorMessage = client.LastError ?? "The network monitor service is not running.";
                await RefreshCoreAsync(keepError: true);
                return;
            }
            errorMessage = null;
            loaded.RemoveAll(e => e.Id <= id);
            truncated = false;
            lastUnread = 0;
            lastTotal = loaded.Count;
            lastUnfilteredNewest = loaded.Count > 0 ? loaded.Max(e => e.Id) : 0;
            lastHintUnread = lastUnread;
            lastHintTotal = lastTotal;
            lastHintNewest = lastUnfilteredNewest;
            ApplyView();
            Changed?.Invoke();
        }
        catch (InvalidOperationException error)
        {
            if (unloaded) return;
            errorMessage = error.Message;
            await RefreshCoreAsync(keepError: true);
        }
        finally
        {
            busy = false;
            UpdateButtons();
        }
    }

    void ApplyView()
    {
        long? selectedId = (list.SelectedItem as EventRow)?.Event.Id;
        var scroller = FindScrollViewer(list);
        double verticalOffset = scroller?.VerticalOffset ?? 0;

        string query = (searchBox.Text ?? "").Trim();
        IEnumerable<NetworkEvent> items = loaded;
        if (query.Length > 0)
            items = items.Where(e =>
                Contains(e.Title, query) || Contains(e.Text2, query) ||
                Contains(e.Program, query) || Contains(e.Subject, query) ||
                Contains(NetworkEvent.Label(e.Kind), query));

        items = sortCombo.SelectedIndex switch
        {
            1 => items.OrderBy(e => e.Program ?? "", StringComparer.CurrentCultureIgnoreCase).ThenByDescending(e => e.Id),
            2 => items.OrderBy(e => NetworkEvent.Label(e.Kind), StringComparer.CurrentCultureIgnoreCase).ThenByDescending(e => e.Id),
            _ => items.OrderByDescending(e => e.Time).ThenByDescending(e => e.Id),
        };

        var rows = items.Select(e => new EventRow(e)).ToArray();
        list.ItemsSource = rows;

        if (selectedId is { } id)
        {
            var match = rows.FirstOrDefault(r => r.Event.Id == id);
            if (match != null) list.SelectedItem = match;
        }
        scroller?.ScrollToVerticalOffset(verticalOffset);

        bool narrowed = HasServiceFilter() || query.Length > 0;
        if (!string.IsNullOrEmpty(errorMessage)) countText.Text = errorMessage;
        else if (!loadedOnce) countText.Text = "";
        else if (lastTotal == 0) countText.Text = "No events";
        else if (narrowed) countText.Text = $"{rows.Length:N0} of {lastTotal:N0} {(lastTotal == 1 ? "event" : "events")}";
        else countText.Text = $"{lastTotal:N0} {(lastTotal == 1 ? "event" : "events")}, {lastUnread:N0} unread";

        showOlderButton.Visibility = truncated && serviceAvailable ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        markAllButton.IsEnabled = !busy && serviceAvailable && lastUnread > 0;
        clearButton.IsEnabled = !busy && serviceAvailable && lastTotal > 0;
        showOlderButton.IsEnabled = !busy;
    }

    static bool Contains(string text, string query) =>
        !string.IsNullOrEmpty(text) && text.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    static ScrollViewer FindScrollViewer(DependencyObject root)
    {
        if (root == null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }
}
