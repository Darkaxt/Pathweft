// QUICK-01 (docs/SPECIFICATION.md, issue 181): compact Windows 11 quick settings-style flyout in Pathweft's look
// (theme, accent, Mica/Acrylic), with a 3-column tile grid, page dots, in-place chevron choices, edit mode,
// cooler sliders, live footer readings and a Settings -> Thermals button.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

internal sealed class QuickControlsWindow : Window
{
    const int PageSize = 6; // 3 columns x 2 rows

    static QuickControlsWindow shared;
    internal static void Toggle(ThermalsHost host)
    {
#if DEBUG
        if (ThermalsHost.LaunchesForVerification != null) { ThermalsHost.LaunchesForVerification.Add("quickcontrols"); return; }
#endif
        shared ??= new QuickControlsWindow(host);
        if (shared.IsVisible) { shared.Hide(); return; }
        if (Environment.TickCount64 - shared.HiddenAt < 300) return;
        var anchor = host?.Readout is { Visible: true } f
            ? new System.Drawing.Rectangle(f.Location, f.Size)
            : System.Drawing.Rectangle.Empty;
        shared.ShowNear(anchor);
    }

    readonly ThermalsHost host;
    readonly QuickControlsController controller;
    readonly DispatcherTimer liveTimer;

    readonly TextBlock titleText;
    readonly Button backButton;
    readonly Button editButton;
    readonly ContentControl bodyHost;
    readonly StackPanel pageDots;
    readonly Border sliderSection;
    readonly TextBlock sliderLabel;
    readonly TextBlock sliderValue;
    readonly Slider speedSlider;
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
#endif

    internal QuickControlsWindow(ThermalsHost host, QuickControlsController controller = null)
    {
        this.host = host;
        this.controller = controller ?? new QuickControlsController();

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        Width = 376;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 560;
        Title = "Pathweft quick controls";
        SetResourceReference(BackgroundProperty, "Palette.1C2029");
        SetResourceReference(BorderBrushProperty, "CardBorder");
        BorderThickness = new Thickness(1);
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var root = new DockPanel { Margin = new Thickness(14, 12, 14, 12) };

        // Header
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        editButton = new Button { Content = "Edit", Padding = new Thickness(10, 4, 10, 4) };
        editButton.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(editButton, "Edit quick controls tiles");
        editButton.Click += (_, _) => { editMode = !editMode; activeChevronTileId = null; Render(); };
        DockPanel.SetDock(editButton, Dock.Right);
        header.Children.Add(editButton);

        backButton = new Button { Content = "\uE72B", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 0), Visibility = Visibility.Collapsed };
        backButton.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(backButton, "Back to quick controls");
        backButton.Click += (_, _) => { activeChevronTileId = null; Render(); };
        DockPanel.SetDock(backButton, Dock.Left);
        header.Children.Add(backButton);

        titleText = new TextBlock { Text = "Quick controls", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        header.Children.Add(titleText);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // Footer
        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var settingsBtn = new Button
        {
            Content = "\uE713",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Padding = new Thickness(8, 5, 8, 5),
            ToolTip = "Settings -> Thermals",
        };
        settingsBtn.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(settingsBtn, "Open Thermals settings");
        settingsBtn.Click += (_, _) => { Hide(); ThermalsHost.Route(ThermalsHost.SettingsRequest); };
        DockPanel.SetDock(settingsBtn, Dock.Right);
        footer.Children.Add(settingsBtn);

        footerText = new TextBlock { Text = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        footerText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.A8B4C4");
        footer.Children.Add(footerText);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // Status line (errors / feedback)
        statusText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.A8B4C4");
        DockPanel.SetDock(statusText, Dock.Bottom);
        root.Children.Add(statusText);

        // Slider section (cooler fixed speed or gear level)
        sliderLabel = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        sliderLabel.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        sliderValue = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        sliderValue.SetResourceReference(TextBlock.ForegroundProperty, "Palette.A8B4C4");
        var sliderHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(sliderValue, Dock.Right);
        sliderHead.Children.Add(sliderValue);
        sliderHead.Children.Add(sliderLabel);

        speedSlider = new Slider { IsSnapToTickEnabled = true, TickFrequency = 100 };
        speedSlider.ValueChanged += (_, _) =>
        {
            if (updatingSlider) return;
            UpdateSliderLabel();
        };
        speedSlider.PreviewMouseLeftButtonUp += (_, _) => _ = CommitSliderAsync();
        speedSlider.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) _ = CommitSliderAsync(); };

        var sliderStack = new StackPanel();
        sliderStack.Children.Add(sliderHead);
        sliderStack.Children.Add(speedSlider);
        sliderSection = new Border { Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed, Child = sliderStack };
        sliderSection.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        DockPanel.SetDock(sliderSection, Dock.Bottom);
        root.Children.Add(sliderSection);

        // Main body + page dots on the right
        var center = new DockPanel();
        pageDots = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        DockPanel.SetDock(pageDots, Dock.Right);
        center.Children.Add(pageDots);

        bodyHost = new ContentControl();
        center.Children.Add(bodyHost);
        root.Children.Add(center);

        Content = root;

        liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        liveTimer.Tick += (_, _) => { if (IsVisible && !busy) _ = RefreshAsync(); };

        Deactivated += (_, _) => { if (IsVisible) Hide(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { liveTimer.Start(); _ = RefreshAsync(); }
            else { liveTimer.Stop(); HiddenAt = Environment.TickCount64; activeChevronTileId = null; editMode = false; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (activeChevronTileId != null) { activeChevronTileId = null; Render(); }
                else if (editMode) { editMode = false; Render(); }
                else Hide();
            }
        };
    }

    internal Task RefreshAsync(CancellationToken cancel = default)
        => refreshing.IsCompleted ? refreshing = RefreshCoreAsync(cancel) : refreshing;

    private async Task RefreshCoreAsync(CancellationToken cancel)
    {
        layout = QuickControlsConfig.Read();
        await controller.RefreshAsync(host, cancel);
        Render(live: true);
    }

    internal void Render(bool live = false)
    {
        var snap = controller.Current;
        currentTiles = controller.BuildTiles(snap, layout, includeHidden: false);
        footerText.Text = QuickControlsController.FormatFooter(snap);
        statusText.Text = controller.LastError ?? "";
        statusText.Visibility = string.IsNullOrEmpty(statusText.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (live && (editMode || activeChevronTileId != null)) return;

        editButton.Content = editMode ? "Done" : "Edit";
        backButton.Visibility = activeChevronTileId != null ? Visibility.Visible : Visibility.Collapsed;

        if (editMode)
        {
            titleText.Text = "Edit quick controls";
            pageDots.Visibility = Visibility.Collapsed;
            sliderSection.Visibility = Visibility.Collapsed;
            bodyHost.Content = BuildEditView(snap);
            return;
        }

        if (activeChevronTileId != null)
        {
            var tile = currentTiles.FirstOrDefault(t => t.Id == activeChevronTileId);
            if (tile is { HasChevron: true })
            {
                titleText.Text = tile.Label;
                pageDots.Visibility = Visibility.Collapsed;
                sliderSection.Visibility = Visibility.Collapsed;
                bodyHost.Content = BuildChoicesView(tile);
                return;
            }
            activeChevronTileId = null;
        }

        titleText.Text = "Quick controls";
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
        var grid = new UniformGrid { Columns = 3 };
        foreach (var tile in page) grid.Children.Add(BuildTileCard(tile));
        bodyHost.Content = grid;

        pageDots.Children.Clear();
        if (pageCount > 1)
        {
            pageDots.Visibility = Visibility.Visible;
            for (int i = 0; i < pageCount; i++)
            {
                int idx = i;
                var dot = new Button
                {
                    Width = 8,
                    Height = 8,
                    Margin = new Thickness(0, 3, 0, 3),
                    Padding = new Thickness(0),
                    ToolTip = $"Page {i + 1} of {pageCount}",
                };
                dot.SetResourceReference(BackgroundProperty, i == pageIndex ? "Accent" : "CardBorder");
                dot.Click += (_, _) => { pageIndex = idx; Render(); };
                pageDots.Children.Add(dot);
            }
        }
        else pageDots.Visibility = Visibility.Collapsed;

        UpdateSlider(snap);
    }

    FrameworkElement BuildTileCard(QuickControlTile tile)
    {
        var outer = new Border
        {
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Opacity = tile.Unavailable ? 0.5 : 1.0,
            ToolTip = tile.Unavailable ? tile.UnavailableReason : tile.Subtitle,
        };
        outer.SetResourceReference(Border.BorderBrushProperty, tile.Active ? "Accent" : "CardBorder");
        outer.SetResourceReference(Border.BackgroundProperty, tile.Active ? "Accent" : "Palette.252B36");

        var stack = new StackPanel { Margin = new Thickness(6, 8, 6, 8) };
        var topRow = new DockPanel();
        Button chev = null;
        if (tile.HasChevron)
        {
            chev = new Button
            {
                Content = "\uE76C",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10,
                Padding = new Thickness(4, 2, 4, 2),
                IsEnabled = !tile.Unavailable,
                ToolTip = "Choices",
            };
            chev.SetResourceReference(StyleProperty, "Ghost");
            AutomationProperties.SetName(chev, tile.Label + " choices");
            chev.Click += (_, e) => { e.Handled = true; activeChevronTileId = tile.Id; Render(); };
            DockPanel.SetDock(chev, Dock.Right);
            topRow.Children.Add(chev);
        }

        var icon = new TextBlock
        {
            Text = tile.Glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        topRow.Children.Add(icon);
        stack.Children.Add(topRow);

        var label = new TextBlock
        {
            Text = tile.Label,
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 6, 0, 0),
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        stack.Children.Add(label);

        var sub = new TextBlock
        {
            Text = tile.Unavailable ? "Unavailable" : tile.Subtitle,
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Palette.A8B4C4");
        stack.Children.Add(sub);

        var btn = new Button
        {
            Content = stack,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !tile.Unavailable,
            Padding = new Thickness(0),
        };
        AutomationProperties.SetName(btn, tile.Label + (tile.Unavailable ? " (unavailable)" : tile.Active ? " (on)" : " (off)"));
        btn.Click += (_, _) => _ = RunTileActionAsync(currentTiles.FirstOrDefault(t => t.Id == tile.Id)?.ToggleAsync);
        tileUpdates[tile.Id] = next =>
        {
            outer.Opacity = next.Unavailable ? 0.5 : 1;
            outer.ToolTip = next.Unavailable ? next.UnavailableReason : next.Subtitle;
            outer.SetResourceReference(Border.BorderBrushProperty, next.Active ? "Accent" : "CardBorder");
            outer.SetResourceReference(Border.BackgroundProperty, next.Active ? "Accent" : "Palette.252B36");
            sub.Text = next.Unavailable ? "Unavailable" : next.Subtitle;
            btn.IsEnabled = !next.Unavailable;
            if (chev != null) chev.IsEnabled = !next.Unavailable;
            AutomationProperties.SetName(btn, next.Label + (next.Unavailable ? " (unavailable)" : next.Active ? " (on)" : " (off)"));
        };
        outer.Child = btn;
        return outer;
    }

    FrameworkElement BuildChoicesView(QuickControlTile tile)
    {
        var list = new StackPanel();
        foreach (var choice in tile.Choices ?? [])
        {
            var row = new Button
            {
                Content = (choice.Selected ? "\u2713  " : "    ") + choice.Label,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 2, 0, 2),
            };
            row.SetResourceReference(StyleProperty, choice.Selected ? "AuxiliaryAction" : "Ghost");
            AutomationProperties.SetName(row, choice.Label);
            var apply = choice.ApplyAsync;
            row.Click += (_, _) => _ = RunTileActionAsync(apply);
            list.Children.Add(row);
        }
        return new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 260 };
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
        return new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 280 };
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
                sliderLabel.Text = "Fixed cooler speed";
            }
            else
            {
                speedSlider.Minimum = 1;
                speedSlider.Maximum = CoolerClient.Levels.Length;
                speedSlider.TickFrequency = 1;
                speedSlider.Value = Math.Max(0, Array.IndexOf(CoolerClient.Levels, cfg.Level)) + 1;
                sliderLabel.Text = CoolerClient.GearName(cfg.Gear) + " gear level";
            }
            UpdateSliderLabel();
        }
        finally { updatingSlider = false; }
    }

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
        busy = true;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await refreshing; } catch (Exception) { } // a failed tick is reported by its own refresh, not by this action
            await action(limit.Token);
            await RefreshAsync(limit.Token);
            if (activeChevronTileId != null) Render();
        }
        catch (Exception ex)
        {
            statusText.Text = ex.Message;
            statusText.Visibility = Visibility.Visible;
        }
        finally { busy = false; }
    }

    /// Above the readout (anchor in screen pixels), kept on its screen's work area; centred at the bottom without one.
    internal void ShowNear(System.Drawing.Rectangle anchor)
    {
        var screen = anchor.IsEmpty ? System.Windows.Forms.Screen.PrimaryScreen : System.Windows.Forms.Screen.FromRectangle(anchor);
        var work = screen.WorkingArea;
        Show();
        var dpi = VisualTreeHelper.GetDpi(this);
        double w = ActualWidth * dpi.DpiScaleX, h = ActualHeight * dpi.DpiScaleY;
        double x = anchor.IsEmpty ? work.Left + (work.Width - w) / 2 : anchor.Left + anchor.Width / 2.0 - w / 2;
        double y = (anchor.IsEmpty ? work.Bottom : Math.Min(anchor.Top, work.Bottom)) - h - 8 * dpi.DpiScaleY;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        Left = x / dpi.DpiScaleX; Top = y / dpi.DpiScaleY;
        Activate();
    }
}
