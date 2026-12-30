// QUICK-01, QUICK-02 (docs/SPECIFICATION.md, issue 181): a compact panel laid out like Windows 11's quick settings over the Start
// menu's own glass (FlyoutChrome): three tiles a row with their names underneath, page dots, in-place choices, edit mode, the
// cooler's slider and a footer band with the live readings, Edit and Settings.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Ambient;

namespace FileExplorer.Thermals;

internal sealed partial class QuickControlsWindow : Window
{
    const int PageSize = 6; // 3 columns x 2 rows

    static QuickControlsWindow shared;
    static bool opening;
    /// Opens over the point clicked (the window's icon), else over the readout, else by the clock; a second call closes it.
    internal static async void Toggle(ThermalsHost host, System.Drawing.Rectangle? at = null)
    {
#if DEBUG
        if (ThermalsHost.LaunchesForVerification != null) { ThermalsHost.LaunchesForVerification.Add("quickcontrols"); return; }
#endif
        shared ??= new QuickControlsWindow(host);
        if (shared.IsVisible) { shared.Hide(); return; }
        if (opening || Environment.TickCount64 - shared.HiddenAt < 300) return;
        if (shared.controller.Current == null)
        {
            // An opening before PrepareAsync waits a moment for the tiles instead of showing an empty panel.
            opening = true;
            try { await Task.WhenAny(shared.RefreshAsync(), Task.Delay(400)); }
            finally { opening = false; }
        }
        shared.OpenWithLevels();
        shared.Render(); // the tiles as last read, on the page left, not a choice or edit view left open
        shared.Chrome.Show(at ?? (host?.Readout is { Visible: true } f ? new System.Drawing.Rectangle(f.Location, f.Size) : System.Drawing.Rectangle.Empty));
    }

    /// Reads the tiles once soon after the helper starts, so the first opening shows them at once (and a double click on the icon
    /// finds the panel open, to close it as Pathweft takes the focus).
    internal static async Task PrepareAsync(ThermalsHost host)
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (!ReferenceEquals(ThermalsHost.Current, host) || shared != null) return;
        shared = new QuickControlsWindow(host);
        await shared.RefreshAsync();
    }

    readonly ThermalsHost host;
    readonly QuickControlsController controller;
    readonly DispatcherTimer liveTimer;

    internal FlyoutChrome Chrome { get; }
    readonly DockPanel header;
    readonly TextBlock titleText;
    readonly Button backButton;
    readonly Button editButton, pinButton, pageButton;
    readonly ContentControl bodyHost;
    readonly StackPanel pageDots;
    readonly Border sliderSection;
    readonly TextBlock sliderValue;
    readonly Slider speedSlider;
    readonly Border brightnessSection;
    readonly TextBlock brightnessValue;
    readonly Slider brightnessSlider;
    readonly TextBlock statusText;
    readonly TextBlock footerText;

    QuickControlsLayout layout = QuickControlsConfig.Read();
    QuickControlTile[] currentTiles = [];
    string activeChevronTileId;
    bool editMode;
    int pageIndex;
    bool updatingSlider;
    string sliderMode, sliderGear;
    bool busy;
    Task refreshing = Task.CompletedTask;
    readonly Dictionary<string, Action<QuickControlTile>> tileUpdates = [];
    string[] renderedPage = [];
    int renderedPageIndex = -1, renderedPageCount;

    internal long HiddenAt { get; private set; }
    internal QuickControlsController Controller => controller;
    internal QuickControlTile[] VisibleTiles => currentTiles;
    internal string FooterText => footerText.Text;
    internal bool IsEditMode => editMode;
    internal string ActiveChevronTileId => activeChevronTileId;
#if DEBUG
    internal object BodyForVerification => bodyHost.Content;
    internal bool BusyForVerification => busy;
    internal bool LevelsSentForVerification => levelsSending.IsCompleted;
    internal void OpenWithLevelsForVerification() { OpenWithLevels(); Render(); }
    internal AmbientWhen WhenForVerification => when;
    internal Slider BrightnessSliderForVerification => brightnessSlider;
    internal bool BrightnessVisibleForVerification => brightnessSection.Visibility == Visibility.Visible;
#endif

    internal QuickControlsWindow(ThermalsHost host, QuickControlsController controller = null)
    {
        this.host = host;
        this.controller = controller ?? new QuickControlsController();

        Chrome = new FlyoutChrome(this);
        Width = 360;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(560, SystemParameters.WorkArea.Height - 24);
        Title = "Pathweft quick controls";

        var root = new DockPanel();

        // The header shows only inside a tile's choices and while editing.
        header = new DockPanel { Margin = new Thickness(12, 12, 16, 0), Visibility = Visibility.Collapsed };
        backButton = IconButton("\uE72B", "Back to quick controls");
        backButton.Click += (_, _) => { activeChevronTileId = null; editMode = direct = false; Render(); };
        DockPanel.SetDock(backButton, Dock.Left);
        header.Children.Add(backButton);
        pageButton = IconButton("\uE8A7", "Open the page in Pathweft", "Open the page in Pathweft");
        pageButton.Click += (_, _) => { if (currentTiles.FirstOrDefault(t => t.Id == activeChevronTileId)?.Page is { } page) { if (!pinned) Hide(); ThermalsHost.Route(page); } };
        DockPanel.SetDock(pageButton, Dock.Right);
        header.Children.Add(pageButton);
        titleText = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 1) };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        header.Children.Add(titleText);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // The footer band: the live readings, Edit and Settings.
        var footer = new DockPanel { Margin = new Thickness(20, 0, 10, 0), Height = 46 };
        var settingsBtn = IconButton("\uE713", "Open Thermals settings", "Settings, Thermals");
        settingsBtn.Click += (_, _) => { Hide(); ThermalsHost.Route(ThermalsHost.SettingsRequest); };
        DockPanel.SetDock(settingsBtn, Dock.Right);
        footer.Children.Add(settingsBtn);
        editButton = IconButton("\uE70F", "Edit quick controls tiles", "Choose and order the tiles");
        editButton.Click += (_, _) => { editMode = !editMode; activeChevronTileId = null; Render(); };
        DockPanel.SetDock(editButton, Dock.Right);
        footer.Children.Add(editButton);
        pinButton = IconButton("\uE718", "Keep quick controls open", "Keep open");
        pinButton.Click += (_, _) => Pin();
        DockPanel.SetDock(pinButton, Dock.Right);
        footer.Children.Add(pinButton);
        footerText = new TextBlock { Text = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        footerText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        footer.Children.Add(footerText);
        var band = new Border { Child = footer };
        band.SetResourceReference(Border.BackgroundProperty, "Flyout.Band");
        DockPanel.SetDock(band, Dock.Bottom);
        root.Children.Add(band);

        // Errors and feedback
        statusText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 0, 20, 10), Visibility = Visibility.Collapsed };
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        DockPanel.SetDock(statusText, Dock.Bottom);
        root.Children.Add(statusText);

        // The cooler's fixed speed or gear level, on its own row between two lines as Windows' brightness and volume
        sliderValue = new TextBlock { FontSize = 12, MinWidth = 58, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        sliderValue.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        speedSlider = new Slider { IsSnapToTickEnabled = true, TickFrequency = 100, VerticalAlignment = VerticalAlignment.Center };
        speedSlider.ValueChanged += (_, _) =>
        {
            if (updatingSlider) return;
            UpdateSliderLabel();
        };
        speedSlider.PreviewMouseLeftButtonUp += (_, _) => _ = CommitSliderAsync();
        speedSlider.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) _ = CommitSliderAsync(); };
        var sliderRow = new DockPanel { Margin = new Thickness(20, 12, 20, 14) };
        var fan = Icon("\uEC4A", 16); fan.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(fan, Dock.Left); sliderRow.Children.Add(fan);
        DockPanel.SetDock(sliderValue, Dock.Right); sliderRow.Children.Add(sliderValue);
        sliderRow.Children.Add(speedSlider);
        sliderSection = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed, Child = sliderRow };
        sliderSection.SetResourceReference(Border.BorderBrushProperty, "Flyout.Line");
        DockPanel.SetDock(sliderSection, Dock.Bottom);
        root.Children.Add(sliderSection);

        // MODE-04: display brightness slider where the display supports it (read asynchronously in RefreshCoreAsync).
        brightnessValue = new TextBlock { Text = "", FontSize = 12, MinWidth = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        brightnessValue.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        brightnessSlider = new Slider { Minimum = 0, Maximum = 100, Value = 50, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(brightnessSlider, "Display brightness");
        brightnessSlider.ValueChanged += (_, _) => brightnessValue.Text = $"{(int)Math.Round(brightnessSlider.Value)}%";
        brightnessSlider.PreviewMouseLeftButtonUp += (_, _) => CommitBrightness();
        brightnessSlider.PreviewMouseWheel += (_, _) => Dispatcher.BeginInvoke(CommitBrightness);
        brightnessSlider.PreviewTouchUp += (_, _) => CommitBrightness();
        brightnessSlider.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) CommitBrightness(); };
        var brightnessRow = new DockPanel { Margin = new Thickness(20, 12, 20, 14) };
        var sun = Icon("\uE706", 16); sun.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(sun, Dock.Left); brightnessRow.Children.Add(sun);
        DockPanel.SetDock(brightnessValue, Dock.Right); brightnessRow.Children.Add(brightnessValue);
        brightnessRow.Children.Add(brightnessSlider);
        brightnessSection = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed, Child = brightnessRow };
        brightnessSection.SetResourceReference(Border.BorderBrushProperty, "Flyout.Line");
        DockPanel.SetDock(brightnessSection, Dock.Bottom);
        root.Children.Add(brightnessSection);

        // The tiles, with the page dots at their right edge
        var center = new Grid();
        bodyHost = new ContentControl { Focusable = false };
        center.Children.Add(bodyHost);
        pageDots = new StackPanel { Orientation = Orientation.Vertical, Width = 18, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        center.Children.Add(pageDots);
        center.PreviewMouseWheel += (_, e) =>
        {
            if (editMode || activeChevronTileId != null || renderedPageCount < 2) return;
            pageIndex = Math.Clamp(pageIndex + (e.Delta < 0 ? 1 : -1), 0, renderedPageCount - 1);
            e.Handled = true; Render();
        };
        root.Children.Add(center);

        Content = root;

        liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        liveTimer.Tick += (_, _) => { if (IsVisible && !busy) _ = RefreshAsync(); };

        Deactivated += (_, _) => { if (IsVisible && !pinned) Hide(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { liveTimer.Start(); _ = RefreshAsync(); }
            else { liveTimer.Stop(); HiddenAt = Environment.TickCount64; activeChevronTileId = null; editMode = direct = false; said = null; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (activeChevronTileId != null && !direct) { activeChevronTileId = null; Render(); }
                else if (editMode) { editMode = false; Render(); }
                else Hide();
            }
        };
    }

    static TextBlock Icon(string glyph, double size)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return icon;
    }

    static Button IconButton(string glyph, string name, string tip = null)
    {
        var b = new Button { Content = Icon(glyph, 15), Width = 34, Height = 34, Padding = new Thickness(0), ToolTip = tip };
        b.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(b, name);
        return b;
    }

    internal Task RefreshAsync(CancellationToken cancel = default)
        => refreshing.IsCompleted ? refreshing = RefreshCoreAsync(cancel) : refreshing;

    private async Task RefreshCoreAsync(CancellationToken cancel)
    {
        layout = QuickControlsConfig.Read();
        var brightTask = Task.Run(() =>
        {
            bool sup = Automations.AutomationDisplay.BrightnessSupported();
            return (Supported: sup, Level: sup ? Automations.AutomationDisplay.GetBrightness() : null);
        }, cancel);
        await controller.RefreshAsync(host, cancel);
        var bright = await brightTask;
        brightnessSection.Visibility = bright.Supported ? Visibility.Visible : Visibility.Collapsed;
        if (bright.Supported && bright.Level is int lvl && !brightnessSlider.IsMouseCaptureWithin)
        {
            brightnessSlider.Value = Math.Clamp(lvl, 0, 100);
            brightnessValue.Text = $"{Math.Clamp(lvl, 0, 100)}%";
        }
        Render(live: true);
    }

    internal void Render(bool live = false)
    {
        var snap = controller.Current;
        currentTiles = controller.BuildTiles(snap, layout, includeHidden: false);
        footerText.Text = QuickControlsController.FormatFooter(snap);
        statusText.Text = controller.LastError ?? said ?? "";
        statusText.Visibility = string.IsNullOrEmpty(statusText.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (live && editMode) return;
        if (live && activeChevronTileId != null)
        {
            var open = currentTiles.FirstOrDefault(t => t.Id == activeChevronTileId);
            if (open is { HasChevron: true, Unavailable: false } && Equals(open.Source, openSource)) { if (Shape(open) == shownChoices || !ChoicesAtRest) return; }
            else levelsWaiting.Clear(); // they were for what is no longer there
        }

        header.Visibility = editMode || activeChevronTileId != null ? Visibility.Visible : Visibility.Collapsed;

        if (editMode)
        {
            titleText.Text = "Edit quick controls"; titleText.ToolTip = null;
            pageButton.Visibility = Visibility.Collapsed;
            pageDots.Visibility = Visibility.Collapsed;
            sliderSection.Visibility = Visibility.Collapsed;
            bodyHost.Content = BuildEditView(snap);
            return;
        }

        if (activeChevronTileId != null)
        {
            var tile = currentTiles.FirstOrDefault(t => t.Id == activeChevronTileId);
            if (tile is { HasChevron: true, Unavailable: false })
            {
                openSource = tile.Source;
                titleText.Text = tile.Says == null ? tile.Label : $"{tile.Label}: {tile.Says}";
                titleText.ToolTip = titleText.Text;
                shownChoices = Shape(tile);
                pageButton.Visibility = tile.Page == null ? Visibility.Collapsed : Visibility.Visible;
                pageDots.Visibility = Visibility.Collapsed;
                sliderSection.Visibility = Visibility.Collapsed;
                bodyHost.Content = BuildChoicesView(tile);
                return;
            }
            activeChevronTileId = null; direct = false;
            header.Visibility = Visibility.Collapsed;
        }

        int pageCount = Math.Max(1, (int)Math.Ceiling(currentTiles.Length / (double)PageSize));
        pageIndex = Math.Clamp(pageIndex, 0, pageCount - 1);

        var page = currentTiles.Skip(pageIndex * PageSize).Take(PageSize).ToArray();
        var shape = page.Select(t => t.Id + (t.HasChevron ? ":choices" : "")).ToArray();
        if (bodyHost.Content is UniformGrid && pageIndex == renderedPageIndex && pageCount == renderedPageCount
            && renderedPage.SequenceEqual(shape))
        {
            foreach (var tile in page) tileUpdates[tile.Id](tile);
            UpdateSlider(snap);
            return;
        }
        renderedPage = shape; renderedPageIndex = pageIndex; renderedPageCount = pageCount;
        tileUpdates.Clear();
        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(18, 16, 18, 4) };
        foreach (var tile in page) grid.Children.Add(BuildTile(tile));
        // every page as tall as a full one, so the panel doesn't change size under the pointer
        if (pageCount > 1) while (grid.Children.Count < PageSize) grid.Children.Add(new Border());
        bodyHost.Content = grid;

        pageDots.Children.Clear();
        if (pageCount > 1)
        {
            pageDots.Visibility = Visibility.Visible;
            pageDots.Children.Add(PageArrow(-1, pageCount));
            for (int i = 0; i < pageCount; i++)
            {
                int idx = i;
                double size = i == pageIndex ? 6 : 4;
                var spot = new System.Windows.Shapes.Ellipse { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                spot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, i == pageIndex ? "Palette.E8EEF6" : "Palette.A8B4C4");
                var dot = new Button { Content = spot, Width = 16, Height = 14, Padding = new Thickness(0), ToolTip = $"Page {i + 1} of {pageCount}" };
                dot.SetResourceReference(StyleProperty, "Ghost");
                AutomationProperties.SetName(dot, $"Page {i + 1} of {pageCount}");
                dot.Click += (_, _) => { pageIndex = idx; Render(); };
                pageDots.Children.Add(dot);
            }
            pageDots.Children.Add(PageArrow(1, pageCount));
        }
        else pageDots.Visibility = Visibility.Collapsed;

        UpdateSlider(snap);
    }

    /// The arrow at an end of the page dots, as in Windows' quick settings: there only while a page follows that way. Its place
    /// stays, so the dots don't move.
    Button PageArrow(int step, int pageCount)
    {
        var shape = new System.Windows.Shapes.Polygon
        {
            Points = step < 0 ? [new(0, 5), new(8, 5), new(4, 0)] : [new(0, 0), new(8, 0), new(4, 5)],
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        shape.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Palette.A8B4C4");
        string name = step < 0 ? "Previous page" : "Next page";
        int target = pageIndex + step;
        var arrow = new Button { Content = shape, Width = 16, Height = 16, Padding = new Thickness(0), ToolTip = name, Visibility = target >= 0 && target < pageCount ? Visibility.Visible : Visibility.Hidden };
        arrow.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(arrow, name);
        arrow.Click += (_, _) => { pageIndex = target; Render(); };
        return arrow;
    }

    /// As Windows' quick settings: the button with its icon (and, beside a line, the arrow to its choices), filled with the accent's
    /// light shade while on; the name under it, and a second line with its state: the colour alone tells nothing to who does not see it.
    FrameworkElement BuildTile(QuickControlTile tile)
    {
        var icon = Icon(tile.Glyph, 17);
        var main = new Button { Content = icon, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center };
        main.SetResourceReference(StyleProperty, "Ghost");
        main.Click += (_, _) => _ = RunTileActionAsync(currentTiles.FirstOrDefault(t => t.Id == tile.Id)?.ToggleAsync);
        var halves = new Grid();
        halves.ColumnDefinitions.Add(new ColumnDefinition());
        halves.Children.Add(main);
        Button chev = null;
        TextBlock arrow = null;
        Border line = null;
        if (tile.HasChevron)
        {
            halves.ColumnDefinitions.Add(new ColumnDefinition());
            arrow = Icon("\uE76C", 11);
            chev = new Button { Content = arrow, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, ToolTip = "Choices" };
            chev.SetResourceReference(StyleProperty, "Ghost");
            AutomationProperties.SetName(chev, tile.Label + " choices");
            chev.Click += (_, e) => { e.Handled = true; activeChevronTileId = tile.Id; Render(); };
            Grid.SetColumn(chev, 1);
            halves.Children.Add(chev);
            line = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
            Grid.SetColumn(line, 1);
            halves.Children.Add(line);
        }
        var face = new Border { Height = 48, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Child = halves, SnapsToDevicePixels = true };

        TextBlock Line(double size, string brush)
        {
            var t = new TextBlock { FontSize = size, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }
        var label = Line(12, "Palette.E8EEF6"); label.Margin = new Thickness(0, 6, 0, 0);
        var state = Line(11, "Palette.A8B4C4");
        var cell = new StackPanel { Margin = new Thickness(6, 0, 6, 0), Height = 98, Children = { face, label, state } };

        void Paint(QuickControlTile now)
        {
            bool on = now.Active && !now.Unavailable;
            cell.Opacity = now.Unavailable ? 0.5 : 1;
            face.SetResourceReference(Border.BackgroundProperty, on ? "Flyout.On" : "Flyout.Tile");
            face.SetResourceReference(Border.BorderBrushProperty, on ? "Flyout.On" : "Flyout.Edge");
            foreach (var t in new[] { icon, arrow }) t?.SetResourceReference(TextBlock.ForegroundProperty, on ? "Flyout.OnText" : "Palette.E8EEF6");
            line?.SetResourceReference(Border.BackgroundProperty, "Flyout.Line");
            label.Text = now.Label;
            state.Text = now.Unavailable ? "Unavailable" : now.Subtitle;
            cell.ToolTip = now.Unavailable ? now.UnavailableReason : string.IsNullOrEmpty(now.Subtitle) ? now.Label : now.Label + ": " + now.Subtitle;
            main.IsEnabled = !now.Unavailable;
            if (chev != null) chev.IsEnabled = !now.Unavailable;
            AutomationProperties.SetName(main, now.Label + (now.Unavailable ? " (unavailable)" : on ? " (on)" : " (off)"));
        }
        Paint(tile);
        tileUpdates[tile.Id] = Paint;
        return cell;
    }

    FrameworkElement BuildChoicesView(QuickControlTile tile)
    {
        var list = new StackPanel();
        when = null;
        AddLevels(list, tile.Levels ?? []);
        foreach (var choice in tile.Choices ?? [])
        {
            var mark = Icon("\uE73E", 12);
            mark.Width = 22; mark.Visibility = choice.Selected ? Visibility.Visible : Visibility.Hidden;
            var name = new TextBlock { Text = choice.Label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            var row = new Button
            {
                Content = new DockPanel { Children = { mark, name } },
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 8, 10, 8),
                Margin = new Thickness(0, 1, 0, 1),
            };
            row.SetResourceReference(StyleProperty, "Ghost");
            if (choice.Selected) row.SetResourceReference(BackgroundProperty, "Flyout.Tile");
            AutomationProperties.SetName(row, choice.Label);
            row.IsEnabled = !choice.Fixed;
            var apply = choice.ApplyAsync;
            row.Click += (_, _) => _ = RunTileActionAsync(apply);
            list.Children.Add(row);
        }
        if (tile.Time != null) list.Children.Add(TimeRow(tile.Time));
        var view = new ScrollViewer { Content = list, Tag = tile.Id, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(14, 8, 14, 12) };
        // after a choice the list stays where it was scrolled to
        if (bodyHost.Content is ScrollViewer before && Equals(before.Tag, tile.Id)) view.ScrollToVerticalOffset(before.VerticalOffset);
        return view;
    }

    FrameworkElement BuildEditView(QuickControlsSnapshot snap)
    {
        var all = controller.BuildTiles(snap, layout, includeHidden: true);
        var order = all.Select(t => t.Id).ToList();
        var hidden = new HashSet<string>(layout.Hidden, StringComparer.OrdinalIgnoreCase);

        var list = new StackPanel();
        for (int i = 0; i < all.Length; i++)
        {
            var tile = all[i];
            int idx = i;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };

            var down = new Button { Content = "\uE70D", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(6, 3, 6, 3), IsEnabled = i < all.Length - 1 };
            down.SetResourceReference(StyleProperty, "Ghost");
            down.Click += (_, _) => { (order[idx], order[idx + 1]) = (order[idx + 1], order[idx]); SaveEdit(order, hidden); };
            DockPanel.SetDock(down, Dock.Right);
            row.Children.Add(down);

            var up = new Button { Content = "\uE70E", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(0, 0, 4, 0), IsEnabled = i > 0 };
            up.SetResourceReference(StyleProperty, "Ghost");
            up.Click += (_, _) => { (order[idx], order[idx - 1]) = (order[idx - 1], order[idx]); SaveEdit(order, hidden); };
            DockPanel.SetDock(up, Dock.Right);
            row.Children.Add(up);

            var check = new CheckBox { Content = tile.Label, IsChecked = !hidden.Contains(tile.Id), VerticalAlignment = VerticalAlignment.Center };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) hidden.Remove(tile.Id);
                else hidden.Add(tile.Id);
                SaveEdit(order, hidden);
            };
            row.Children.Add(check);
            list.Children.Add(row);
        }
        return new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 320, Margin = new Thickness(20, 8, 14, 12) };
    }

    void SaveEdit(List<string> order, HashSet<string> hidden)
    {
        QuickControlsConfig.SaveLayout(order, hidden);
        layout = QuickControlsConfig.Read();
        Render();
    }

    void UpdateSlider(QuickControlsSnapshot snap)
    {
        if (speedSlider.IsMouseCaptureWithin) return;
        var c = snap?.Cooler;
        if (c is not { Connected: true, ThrmRunning: false, Config: { Enabled: true } cfg } || cfg.Mode is not ("fixed" or "gear"))
        {
            sliderSection.Visibility = Visibility.Collapsed;
            sliderMode = sliderGear = null;
            return;
        }
        sliderMode = cfg.Mode;
        sliderGear = cfg.Gear;
        sliderSection.Visibility = Visibility.Visible;
        updatingSlider = true;
        try
        {
            if (cfg.Mode == "fixed")
            {
                int top = Math.Clamp(c.TopRpm ?? CoolerClient.TopRpm, 1500, CoolerClient.MaxRpm);
                speedSlider.Minimum = 1000;
                speedSlider.Maximum = top;
                speedSlider.TickFrequency = 100;
                speedSlider.Value = Math.Clamp(cfg.FixedRpm, 1000, top);
                SliderName("Fixed cooler speed");
            }
            else
            {
                speedSlider.Minimum = 1;
                speedSlider.Maximum = CoolerClient.Levels.Length;
                speedSlider.TickFrequency = 1;
                speedSlider.Value = Math.Max(0, Array.IndexOf(CoolerClient.Levels, cfg.Level)) + 1;
                SliderName(CoolerClient.GearName(cfg.Gear) + " gear level");
            }
            UpdateSliderLabel();
        }
        finally { updatingSlider = false; }
    }

    void SliderName(string name) { AutomationProperties.SetName(speedSlider, name); sliderSection.ToolTip = name; }

    void UpdateSliderLabel()
    {
        if (sliderMode == "fixed") sliderValue.Text = $"{(int)Math.Round(speedSlider.Value):N0} RPM";
        else if (sliderMode == "gear")
        {
            int idx = Math.Clamp((int)Math.Round(speedSlider.Value) - 1, 0, CoolerClient.Levels.Length - 1);
            sliderValue.Text = char.ToUpperInvariant(CoolerClient.Levels[idx][0]) + CoolerClient.Levels[idx][1..];
        }
    }

    async Task CommitSliderAsync()
    {
        var cfg = controller.Current?.Cooler?.Config;
        if (cfg == null || busy || cfg.Mode != sliderMode || cfg.Mode == "gear" && cfg.Gear != sliderGear) return;
        if (cfg.Mode == "fixed")
        {
            int rpm = (int)Math.Round(speedSlider.Value / 100.0) * 100;
            await RunTileActionAsync(ct => controller.SetCoolerAsync(new { mode = "fixed", rpm }, ct));
        }
        else if (cfg.Mode == "gear")
        {
            int idx = Math.Clamp((int)Math.Round(speedSlider.Value) - 1, 0, CoolerClient.Levels.Length - 1);
            string gear = cfg.Gear;
            await RunTileActionAsync(ct => controller.SetCoolerAsync(new { mode = "gear", gear, level = CoolerClient.Levels[idx] }, ct));
        }
    }

    async Task RunTileActionAsync(Func<CancellationToken, Task> action)
    {
        if (busy || action == null) return;
        busy = true; said = null;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await levelsSending;
            try { await refreshing; } catch (Exception) { } // a failed tick is reported by its own refresh, not by this action
            await action(limit.Token);
            await RefreshAsync(limit.Token);
            if (activeChevronTileId != null) Render();
        }
        catch (Exception ex) { Say(ex.Message); }
        finally { busy = false; }
    }

    async void CommitBrightness()
    {
        int value = (int)Math.Round(brightnessSlider.Value);
        string error = await Task.Run(() => Automations.AutomationDisplay.SetBrightness(value));
        if (string.IsNullOrWhiteSpace(error)) return;
        statusText.Text = error;
        statusText.Visibility = Visibility.Visible;
    }
}
