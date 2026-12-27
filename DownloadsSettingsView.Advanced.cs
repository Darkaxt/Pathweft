using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileExplorer;

// DL-19: Advanced section — every non-friendly engine option, grouped with headings, 200 ms filter debounce, virtualized, validated via CommitEngineOptionsAsync.
internal sealed partial class DownloadsSettingsView
{
    Button advancedHeaderBtn;
    TextBlock advancedChevron;
    StackPanel advancedBody;
    TextBox advancedFilterBox;
    ListView advancedList;
    DispatcherTimer advancedFilterTimer;
    bool advancedOpen;

    void BuildAdvancedSection()
    {
        advancedFilterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        advancedFilterTimer.Tick += (_, _) => { advancedFilterTimer.Stop(); RebuildAdvancedList(); };
        Unloaded += (_, _) => advancedFilterTimer.Stop();

        var headerPanel = new StackPanel { Orientation = Orientation.Horizontal };
        advancedChevron = new TextBlock
        {
            Text = "\uE76C",
            FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        headerPanel.Children.Add(advancedChevron);
        headerPanel.Children.Add(new TextBlock { Text = "Advanced", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        advancedHeaderBtn = new Button
        {
            Content = headerPanel,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(4, 4, 8, 4),
            Margin = new Thickness(-4, 14, 0, 4),
        };
        advancedHeaderBtn.Does("window:advanced").SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(advancedHeaderBtn, "Advanced engine options");
        advancedHeaderBtn.Click += (_, _) =>
        {
            advancedOpen = !advancedOpen;
            advancedChevron.Text = advancedOpen ? "\uE70D" : "\uE76C";
            advancedBody.Visibility = advancedOpen ? Visibility.Visible : Visibility.Collapsed;
            if (advancedOpen) RebuildAdvancedList();
        };
        optionsPanel.Children.Add(advancedHeaderBtn);

        advancedBody = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
        advancedFilterBox = new TextBox { Tag = "Filter engine options", Margin = new Thickness(0, 0, 0, 6) };
        advancedFilterBox.Does("window:advanced").SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(advancedFilterBox, "Filter engine options");
        advancedFilterBox.TextChanged += (_, _) => { advancedFilterTimer.Stop(); advancedFilterTimer.Start(); };
        advancedBody.Children.Add(advancedFilterBox);

        advancedList = new ListView
        {
            MaxHeight = 420,
            BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        VirtualizingPanel.SetIsVirtualizing(advancedList, true);
        VirtualizingPanel.SetVirtualizationMode(advancedList, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(advancedList, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(advancedList, "Engine options");
        advancedList.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "ListViewItem.Bare"); // the app's own row style draws columns only
        KeyboardNavigation.SetTabNavigation(advancedList, KeyboardNavigationMode.Continue); // from option to option
        PassWheelOn(advancedList);
        advancedBody.Children.Add(advancedList);
        engineRows.Add(advancedBody);

        optionsPanel.Children.Add(advancedBody);
    }

    /// A list with a scroll bar of its own keeps the wheel only while it can scroll that way; then the page scrolls.
    internal static void PassWheelOn(ListView list) => list.PreviewMouseWheel += (_, e) =>
    {
        if (e.Handled || Mouse.Captured is ComboBox || list.Template?.FindName("ListScroll", list) is not ScrollViewer scroll) return;
        if (e.Delta > 0 ? scroll.VerticalOffset > 0 : scroll.VerticalOffset < scroll.ScrollableHeight) return;
        e.Handled = true;
        (list.Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = list });
    };

    internal void LoadCatalogueForVerification(EngineOption[] options)
    {
        SetCatalogue(options);
        LoadEngineFieldsFromDisk();
    }

    internal void FlushAdvancedFilterForVerification()
    {
        advancedFilterTimer.Stop();
        RebuildAdvancedList();
    }

    void RebuildAdvancedList()
    {
        if (advancedList == null) return;
        string filter = advancedFilterBox?.Text?.Trim() ?? "";
        var saved = Client.ReadSettings().Engine;
        var filtered = engineCatalogue
            .Where(o => !FriendlyEngineOptions.Contains(o.Name))
            .Where(o => filter.Length == 0
                || o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || o.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || o.Group.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => saved.ContainsKey(o.Name))
            .ThenBy(o => GroupOrder(o.Group))
            .ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var items = new List<UIElement>();
        string lastHeading = null;
        foreach (var o in filtered)
        {
            bool changed = saved.ContainsKey(o.Name);
            string heading = changed ? "Changed" : GroupLabel(o.Group);
            if (heading != lastHeading)
            {
                lastHeading = heading;
                var h = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, items.Count == 0 ? 0 : 10, 0, 4) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
                items.Add(h);
            }
            items.Add(BuildAdvancedRow(o, saved.TryGetValue(o.Name, out var v) ? v : o.Default, changed));
        }
        advancedList.ItemsSource = items;
    }

    static int GroupOrder(string group) => group switch
    {
        "general" => 0, "http" => 1, "bittorrent" => 2, "metalink" => 3, "performance" => 4, _ => 5,
    };

    static string GroupLabel(string group) => group switch
    {
        "general" => "General",
        "http" => "HTTP and FTP",
        "bittorrent" => "BitTorrent",
        "metalink" => "Metalink",
        "performance" => "Performance",
        _ => "Other",
    };

    Border BuildAdvancedRow(EngineOption option, string currentValue, bool isChanged)
    {
        var wrap = new Border { Padding = new Thickness(0, 4, 0, 6) };
        var stack = new StackPanel();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var nameText = new TextBlock { Text = option.Name, FontWeight = isChanged ? FontWeights.SemiBold : FontWeights.Normal };
        nameRow.Children.Add(nameText);
        if (!option.Live) nameRow.Children.Add(RestartChip());
        top.Children.Add(nameRow);

        var errorText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        errorText.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");

        var reset = new Button { Content = "Reset", Margin = new Thickness(6, 0, 0, 0), Visibility = isChanged ? Visibility.Visible : Visibility.Collapsed };
        reset.Does("settings.reset").SetResourceReference(StyleProperty, "Tab");
        Grid.SetColumn(reset, 2);
        top.Children.Add(reset);

        string shownValue = currentValue ?? "";
        bool noDefault = string.IsNullOrEmpty(option.Default);

        async Task CommitAsync(string next)
        {
            bool ok = await CommitEngineOptionsAsync(new Dictionary<string, string> { [option.Name] = next }, errorText);
            if (!ok) return;
            shownValue = next;
            bool nowChanged = next.Length > 0 && !string.Equals(next, option.Default ?? "", StringComparison.Ordinal);
            nameText.FontWeight = nowChanged ? FontWeights.SemiBold : FontWeights.Normal;
            reset.Visibility = nowChanged ? Visibility.Visible : Visibility.Collapsed;
        }

        FrameworkElement editor;
        if (option.Type == "bool")
        {
            var cb = new CheckBox { IsChecked = string.Equals(shownValue, "true", StringComparison.OrdinalIgnoreCase), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(cb, option.Name);
            cb.Click += (_, _) => _ = CommitAsync(cb.IsChecked == true ? "true" : "false");
            reset.Click += (_, _) =>
            {
                cb.IsChecked = string.Equals(option.Default, "true", StringComparison.OrdinalIgnoreCase);
                _ = CommitAsync(option.Default ?? "");
            };
            editor = cb;
        }
        else if (option.Type == "enum" && option.Values.Length > 0)
        {
            var combo = new ComboBox { DisplayMemberPath = "Value" };
            combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
            AutomationProperties.SetName(combo, option.Name);
            if (noDefault) combo.Items.Add(new KeyValuePair<string, string>("", "Default"));
            foreach (var v in option.Values) combo.Items.Add(new KeyValuePair<string, string>(v, v));
            SelectKey(combo, shownValue);
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is KeyValuePair<string, string> kv && kv.Key != shownValue)
                    _ = CommitAsync(kv.Key);
            };
            reset.Click += (_, _) =>
            {
                SelectKey(combo, option.Default ?? "");
                _ = CommitAsync(option.Default ?? "");
            };
            editor = combo;
        }
        else
        {
            var tb = new TextBox { Text = shownValue, VerticalContentAlignment = VerticalAlignment.Center, Tag = noDefault ? "Default" : option.Default };
            tb.SetResourceReference(StyleProperty, "AuxiliaryText");
            AutomationProperties.SetName(tb, option.Name);
            tb.LostFocus += (_, _) => { if (tb.Text.Trim() != shownValue) _ = CommitAsync(tb.Text.Trim()); };
            tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; if (tb.Text.Trim() != shownValue) _ = CommitAsync(tb.Text.Trim()); } };
            reset.Click += (_, _) =>
            {
                tb.Text = option.Default ?? "";
                _ = CommitAsync(option.Default ?? "");
            };
            editor = tb;
        }
        Grid.SetColumn(editor.Sets(option.Name), 1);
        top.Children.Add(editor);

        stack.Children.Add(top);
        if (!string.IsNullOrWhiteSpace(option.Description))
        {
            var desc = new TextBlock { Text = option.Description, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
            stack.Children.Add(desc);
        }
        stack.Children.Add(errorText);
        wrap.Child = stack;
        return wrap;
    }
}
