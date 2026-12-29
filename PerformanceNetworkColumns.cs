using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

internal sealed class NetworkColumnRow
{
    public string Name { get; }
    public ImageSource Icon { get; }
    public Visibility IconVisibility { get; }
    public string SizeText { get; }
    public Visibility TrafficVisibility { get; }
    public string ToolTipText { get; }
    public string AutomationName { get; }
    public GridLength DownWidth { get; }
    public GridLength UpWidth { get; }
    public GridLength RestWidth { get; }

    internal NetworkColumnRow(string name, long down, long up, ImageSource icon, long top)
    {
        Name = name;
        Icon = icon;
        IconVisibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
        long total = down + up;
        SizeText = total > 0 ? MainWindow.Fmt(total) : "";
        TrafficVisibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipText = $"{name}\n↓ {MainWindow.Fmt(down)} ↑ {MainWindow.Fmt(up)}";
        AutomationName = $"{name}: download {MainWindow.Fmt(down)}, upload {MainWindow.Fmt(up)}";
        double fraction = total > 0 ? Math.Clamp((double)total / Math.Max(1, top), 0, 1) : 0;
        double safe = Math.Max(1, total);
        DownWidth = new GridLength(fraction * down / safe, GridUnitType.Star);
        UpWidth = new GridLength(fraction * up / safe, GridUnitType.Star);
        RestWidth = new GridLength(Math.Max(0.0001, 1 - fraction * (down + up) / safe), GridUnitType.Star);
    }
}

internal sealed partial class PerformancePanel
{
    sealed class NetworkColumnView(string title, TextBlock note, TextBlock empty, ListBox list, Button more)
    {
        internal string Title { get; } = title;
        internal TextBlock Note { get; } = note;
        internal TextBlock Empty { get; } = empty;
        internal ListBox List { get; } = list;
        internal Button More { get; } = more;
    }

    static readonly DataTemplate NetworkColumnRowTemplate = BuildNetworkColumnRowTemplate();
    static readonly Style NetworkColumnItemStyle = BuildNetworkColumnItemStyle();
    NetworkColumnView[] networkColumnViews;

    static DataTemplate BuildNetworkColumnRowTemplate()
    {
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(MarginProperty, new Thickness(0, 0, 0, 7));
        row.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(NetworkColumnRow.AutomationName)));

        var line = new FrameworkElementFactory(typeof(DockPanel));

        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, new Binding(nameof(NetworkColumnRow.Icon)));
        image.SetBinding(VisibilityProperty, new Binding(nameof(NetworkColumnRow.IconVisibility)));
        image.SetValue(WidthProperty, 16.0);
        image.SetValue(HeightProperty, 16.0);
        image.SetValue(MarginProperty, new Thickness(0, 0, 6, 0));
        image.SetValue(DockPanel.DockProperty, Dock.Left);
        line.AppendChild(image);

        var size = new FrameworkElementFactory(typeof(TextBlock));
        size.SetBinding(TextBlock.TextProperty, new Binding(nameof(NetworkColumnRow.SizeText)));
        size.SetBinding(VisibilityProperty, new Binding(nameof(NetworkColumnRow.TrafficVisibility)));
        size.SetValue(TextBlock.FontSizeProperty, 12.0);
        size.SetValue(MarginProperty, new Thickness(8, 0, 0, 0));
        size.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        size.SetValue(DockPanel.DockProperty, Dock.Right);
        line.AppendChild(size);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(NetworkColumnRow.Name)));
        name.SetBinding(ToolTipProperty, new Binding(nameof(NetworkColumnRow.ToolTipText)));
        name.SetValue(TextBlock.FontSizeProperty, 12.0);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        line.AppendChild(name);

        row.AppendChild(line);

        var bar = new FrameworkElementFactory(typeof(Grid));
        bar.SetBinding(VisibilityProperty, new Binding(nameof(NetworkColumnRow.TrafficVisibility)));
        bar.SetValue(HeightProperty, 2.0);
        bar.SetValue(MarginProperty, new Thickness(0, 3, 0, 0));

        var c0 = new FrameworkElementFactory(typeof(ColumnDefinition));
        c0.SetBinding(ColumnDefinition.WidthProperty, new Binding(nameof(NetworkColumnRow.DownWidth)));
        var c1 = new FrameworkElementFactory(typeof(ColumnDefinition));
        c1.SetBinding(ColumnDefinition.WidthProperty, new Binding(nameof(NetworkColumnRow.UpWidth)));
        var c2 = new FrameworkElementFactory(typeof(ColumnDefinition));
        c2.SetBinding(ColumnDefinition.WidthProperty, new Binding(nameof(NetworkColumnRow.RestWidth)));
        bar.AppendChild(c0);
        bar.AppendChild(c1);
        bar.AppendChild(c2);

        var down = new FrameworkElementFactory(typeof(Border));
        down.SetValue(Border.CornerRadiusProperty, new CornerRadius(1, 0, 0, 1));
        down.SetResourceReference(Border.BackgroundProperty, "Accent");
        bar.AppendChild(down);

        var up = new FrameworkElementFactory(typeof(Border));
        up.SetValue(Border.CornerRadiusProperty, new CornerRadius(0, 1, 1, 0));
        up.SetResourceReference(Border.BackgroundProperty, "TransferWarn");
        up.SetValue(Grid.ColumnProperty, 1);
        bar.AppendChild(up);

        row.AppendChild(bar);
        return new DataTemplate(typeof(NetworkColumnRow)) { VisualTree = row };
    }

    static Style BuildNetworkColumnItemStyle()
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(FocusableProperty, false));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = presenter }));
        return style;
    }

    static ScrollViewer FindScrollViewer(DependencyObject root)
    {
        if (root == null) return null;
        if (root is ScrollViewer sv) return sv;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    void EnsureNetworkColumns()
    {
        if (networkColumnViews != null) return;
        string[] titles = ["Hosts", "Traffic Type", "Countries"];
        networkColumnViews = new NetworkColumnView[3];
        for (int index = 0; index < 3; index++)
        {
            string title = titles[index];
            var column = new Border { Padding = new(index == 0 ? 0 : 12, 0, 10, 0), BorderThickness = new(index == 0 ? 0 : 1, 0, 0, 0) };
            column.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            var dock = new DockPanel();
            column.Child = dock;

            var header = new StackPanel();
            var head = new TextBlock { Text = title, FontSize = 12, Margin = new(0, 0, 0, 8) };
            head.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            header.Children.Add(head);

            var note = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            header.Children.Add(note);

            var empty = new TextBlock { Text = "Nothing recorded", FontSize = 11, Visibility = Visibility.Collapsed };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            header.Children.Add(empty);

            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            var more = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
            more.SetResourceReference(StyleProperty, "Ghost");
            more.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
            more.Click += (_, _) => { if (!networkExpanded.Remove(title)) networkExpanded.Add(title); ShowNetworkColumnsData(); };
            DockPanel.SetDock(more, Dock.Bottom);
            dock.Children.Add(more);

            var list = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ItemTemplate = NetworkColumnRowTemplate,
                ItemContainerStyle = NetworkColumnItemStyle,
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            ScrollViewer.SetCanContentScroll(list, true);
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            dock.Children.Add(list);

            Grid.SetColumn(column, index);
            networkColumns.Children.Add(column);
            networkColumnViews[index] = new NetworkColumnView(title, note, empty, list, more);
        }
    }

    // NET-18, NET-36, NET-41: GlassWire's columns, flat and separated by thin lines, beside the apps panel:
    // Hosts (with their country's flag), Traffic Type and Countries, each item on one line with its size
    // and a thin download/upload bar under it; the first 34, then "+N more" with the rest's total.
    void ShowNetworkColumnsData()
    {
        EnsureNetworkColumns();
        var hosts = NetworkScoped(networkHostRows).ToArray();
        UpdateColumn(0, hosts.Select(h => (h.Host, h.In, h.Out, NetworkGeo.Flag(h.Country))), null);
        UpdateColumn(1, networkPortRows.Select(p => (p.Name, p.In, p.Out, (ImageSource)null)), networkPortsCovered ? null : "Ports are kept with the connection rows (14 days); this range is older.");
        UpdateColumn(2, NetworkCountries(hosts).Select(c => (NetworkGeo.Name(c.Code), c.In, c.Out, NetworkGeo.Flag(c.Code))), networkHostRows.Length >= 1000 ? "From the 1000 largest hosts of the range." : null);

        FrameworkElement MoreRow(string name, long down, long up, long top)
        {
            var row = new StackPanel { Margin = new(0, 0, 0, 7) };
            var line = new DockPanel();
            if (down + up > 0)
            {
                var size = new TextBlock { Text = MainWindow.Fmt(down + up), FontSize = 12, Margin = new(8, 0, 0, 0) };
                size.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                DockPanel.SetDock(size, Dock.Right);
                line.Children.Add(size);
            }
            line.Children.Add(new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = $"{name}\n↓ {MainWindow.Fmt(down)} ↑ {MainWindow.Fmt(up)}" });
            row.Children.Add(line);
            if (down + up > 0)
            {
                var bar = NetworkBar(down, up, (double)(down + up) / top, 2, track: false);
                bar.Margin = new Thickness(0, 3, 0, 0);
                row.Children.Add(bar);
            }
            AutomationProperties.SetName(row, $"{name}: download {MainWindow.Fmt(down)}, upload {MainWindow.Fmt(up)}");
            return row;
        }

        void UpdateColumn(int index, IEnumerable<(string Name, long In, long Out, ImageSource Icon)> items, string note)
        {
            const int Shown = 34;
            var view = networkColumnViews[index];
            var all = items.OrderByDescending(i => i.In + i.Out).ToArray();
            view.Note.Text = note ?? "";
            view.Note.Visibility = note != null ? Visibility.Visible : Visibility.Collapsed;
            view.Empty.Visibility = all.Length == 0 && note == null ? Visibility.Visible : Visibility.Collapsed;

            long top = all.Length == 0 ? 1 : Math.Max(1, all[0].In + all[0].Out);
            bool open = networkExpanded.Contains(view.Title);
            if (all.Length > Shown)
            {
                var rest = all.Skip(Shown).ToArray();
                view.More.Content = MoreRow(open ? "Show fewer" : $"+{rest.Length} more", open ? 0 : rest.Sum(x => x.In), open ? 0 : rest.Sum(x => x.Out), top);
                AutomationProperties.SetName(view.More, (open ? "Show fewer " : "Show all ") + view.Title);
                view.More.Visibility = Visibility.Visible;
            }
            else
            {
                view.More.Visibility = Visibility.Collapsed;
            }

            var sv = FindScrollViewer(view.List);
            double offset = sv?.VerticalOffset ?? 0;
            view.List.ItemsSource = (open ? all.Take(500) : all.Take(Shown)).Select(i => new NetworkColumnRow(i.Name, i.In, i.Out, i.Icon, top)).ToArray();
            if (sv != null && offset > 0) sv.ScrollToVerticalOffset(offset);
        }
    }

#if DEBUG
    internal double NetworkColumnScrollForVerification(int index, double? offset = null, double? maxHeight = null)
    {
        EnsureNetworkColumns();
        var list = networkColumnViews[index].List;
        if (maxHeight is { } h) { list.MaxHeight = h; list.UpdateLayout(); }
        var sv = FindScrollViewer(list);
        if (sv == null) return 0;
        if (offset is { } target) { sv.ScrollToVerticalOffset(target); sv.UpdateLayout(); }
        return sv.VerticalOffset;
    }
    internal void RefreshNetworkColumnsForVerification() => ShowNetworkColumnsData();
#endif
}
