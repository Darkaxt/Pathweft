using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FileExplorer;

// DL-19: Advanced section — every non-friendly engine option, filtered, virtualized, validated via CheckOptionsAsync.
internal sealed partial class DownloadsSettingsView
{
    Expander advancedExpander;
    TextBox advancedFilterBox;
    ListView advancedList;

    void BuildAdvancedSection()
    {
        advancedExpander = new Expander
        {
            Header = new TextBlock { Text = "Advanced", FontWeight = FontWeights.SemiBold },
            IsExpanded = false,
            Margin = new Thickness(0, 14, 0, 4),
        };
        AutomationProperties.SetName(advancedExpander, "Advanced engine options");

        var content = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        advancedFilterBox = new TextBox { Tag = "Filter engine options", Margin = new Thickness(0, 0, 0, 6) };
        advancedFilterBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(advancedFilterBox, "Filter engine options");
        advancedFilterBox.TextChanged += (_, _) => RebuildAdvancedList();
        content.Children.Add(advancedFilterBox);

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
        content.Children.Add(advancedList);

        advancedExpander.Content = content;
        optionsPanel.Children.Add(advancedExpander);
    }

    internal void LoadCatalogueForVerification(EngineOption[] options)
    {
        engineCatalogue = options ?? [];
        RebuildAdvancedList();
    }

    void RebuildAdvancedList()
    {
        if (advancedList == null) return;
        string filter = advancedFilterBox?.Text?.Trim() ?? "";
        var saved = Client.ReadSettingsMerged().Engine;
        var items = engineCatalogue
            .Where(o => !FriendlyEngineOptions.Contains(o.Name))
            .Where(o => filter.Length == 0
                || o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || o.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || o.Group.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => saved.ContainsKey(o.Name))
            .ThenBy(o => GroupOrder(o.Group))
            .ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .Select(o => BuildAdvancedRow(o, saved.TryGetValue(o.Name, out var v) ? v : o.Default, saved.ContainsKey(o.Name)))
            .ToList();
        advancedList.ItemsSource = items;
    }

    static int GroupOrder(string group) => group switch
    {
        "general" => 0, "http" => 1, "bittorrent" => 2, "metalink" => 3, "performance" => 4, _ => 5,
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

        async Task CommitAsync(string next)
        {
            errorText.Visibility = Visibility.Collapsed;
            try
            {
                var errs = await Client.CheckOptionsAsync(new Dictionary<string, string> { [option.Name] = next }, "engine");
                if (errs.TryGetValue(option.Name, out var msg) && !string.IsNullOrEmpty(msg))
                {
                    errorText.Text = msg;
                    errorText.Visibility = Visibility.Visible;
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            MutateSettings(s =>
            {
                if (string.Equals(next, option.Default, StringComparison.Ordinal)) s.Engine.Remove(option.Name);
                else s.Engine[option.Name] = next;
            });
            RebuildAdvancedList();
        }

        FrameworkElement editor;
        if (option.Type == "bool")
        {
            var cb = new CheckBox { IsChecked = string.Equals(currentValue, "true", StringComparison.OrdinalIgnoreCase), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(cb, option.Name);
            cb.Click += (_, _) => _ = CommitAsync(cb.IsChecked == true ? "true" : "false");
            editor = cb;
        }
        else if (option.Type == "enum" && option.Values.Length > 0)
        {
            var combo = new ComboBox { ItemsSource = option.Values, SelectedItem = option.Values.FirstOrDefault(v => string.Equals(v, currentValue, StringComparison.OrdinalIgnoreCase)) ?? option.Values[0] };
            combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
            AutomationProperties.SetName(combo, option.Name);
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string s) _ = CommitAsync(s); };
            editor = combo;
        }
        else
        {
            var tb = new TextBox { Text = currentValue, VerticalContentAlignment = VerticalAlignment.Center };
            tb.SetResourceReference(StyleProperty, "AuxiliaryText");
            AutomationProperties.SetName(tb, option.Name);
            tb.LostFocus += (_, _) => { if (tb.Text.Trim() != currentValue) _ = CommitAsync(tb.Text.Trim()); };
            tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = CommitAsync(tb.Text.Trim()); } };
            editor = tb;
        }
        Grid.SetColumn(editor, 1);
        top.Children.Add(editor);

        if (isChanged)
        {
            var reset = new Button { Content = "Reset", Margin = new Thickness(6, 0, 0, 0) };
            reset.SetResourceReference(StyleProperty, "Tab");
            reset.Click += (_, _) =>
            {
                MutateSettings(s => s.Engine.Remove(option.Name));
                RebuildAdvancedList();
            };
            Grid.SetColumn(reset, 2);
            top.Children.Add(reset);
        }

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
