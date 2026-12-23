using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileExplorer.Search;

namespace FileExplorer.StartMenu;

/// SAB-02 (S6a, S6b): the owned menu's window at the orb that opened it, in StartAllBack's Windows 7 layout. The
/// programs column holds the pinned and recent programs (with their jump lists), All Programs (a cascading flyout or
/// an in-place list, as StartAllBack is set) and the search box; the right column holds the user's picture and
/// name, the known folders, Computer, Control Panel, PC settings and the commands, and the power button. Typing
/// searches (SAB-03); folders open in Pathweft (SAB-06). S6c follows StartAllBack's layout and contents settings
/// (icon sizes, sort order, glyphs, user picture, power button, search, recent items), live; S6d its visual styles
/// (StartMenuSkin): the window is the panel itself, over Windows' glass, with the user picture in its own window above.
internal sealed partial class StartMenuWindow : Window
{
    readonly TextBox search = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0) };
    readonly TextBlock hint = new() { Text = "Search programs and files", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock lens = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Border lensHost = new() { Width = 24, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left };
    ThemePart searchGlyph, searchLens; // a theme's own clear glyph (SearchBox part 2) and lens (part 3), as Windows 7 has
    readonly SearchFrame searchFrame = new();
    readonly Grid searchHost = new();
    readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 0), Visibility = Visibility.Collapsed };
    /// SAB-09: the four match toggles over the search results, as Pathweft's search has them; kept between openings.
    readonly StackPanel matchBar = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-2, 0, 0, 2), Visibility = Visibility.Collapsed };
    static SearchMatchOptions match;
    readonly StackPanel home = new(), results = new(), inPlace = new(), places = new(), jump = new();
    readonly ScrollViewer left = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly ScrollViewer right = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly DockPanel leftArea = new();
    readonly Grid panel = new() { ClipToBounds = true };
    /// SAB-14: the window's content, the panel with the picture of the view being left fading out over it.
    readonly Grid root = new() { ClipToBounds = true };
    readonly Image fading = new() { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly System.Diagnostics.Stopwatch transitionClock = new();
    double widened, widenedFrom, widenedTo;
    double homeHeight;
    bool transitioning, transitionDrawn;
    readonly StackPanel power = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
    SkinButton allPrograms, powerButton, powerMenu;
    readonly TextBlock allProgramsText = new() { VerticalAlignment = VerticalAlignment.Center };
    /// The count of new programs All Programs holds (SAB-08), beside its name.
    readonly Border allProgramsCount = new() { VerticalAlignment = VerticalAlignment.Bottom };
    readonly ContentControl allProgramsArrow = new() { VerticalAlignment = VerticalAlignment.Center, Focusable = false, IsTabStop = false };
    readonly TextBlock allProgramsLens = new() { Text = "\uE721", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    readonly StartMenuPicture picture = new();
    readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(Math.Max(1, SystemParameters.MenuShowDelay)) };
    const double PlaceRow = 35;
    StartMenuSkin skin;
    IntPtr handle, previous;
    StartMenuHost.Trigger openedBy;
    StartMenuHost.Orb openedAt;
    StartMenuOptions options = StartMenuOptions.Read();
    List<Entry> pinned = [], recent = [], column = [];
    HashSet<Entry> withJumpList = [];
    Task<List<Entry>> programs, rereading;
    volatile bool programsStale;
    DateTime programsRead;
    CancellationTokenSource searching;
    Entry jumpOwner, hovered;
    Button jumpRow;
    readonly List<FileSystemWatcher> watchers = [];
    readonly TextBlock powerText = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock powerGlyph = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    readonly System.Windows.Shapes.Ellipse updateBadge = new()
    {
        Width = 7, Height = 7, Fill = new SolidColorBrush(Color.FromRgb(0xF7, 0x63, 0x0C)), HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-2, 0, 0, -1), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
    };
    StartMenuSettingsWatcher settingsWatcher;
    BitmapSource userPicture;
    internal bool IsOpen => IsVisible && fade >= 0;
#if DEBUG
    internal StartMenuHost.Trigger OpenedByForVerification => openedBy;
#endif

    internal StartMenuWindow()
    {
        Title = "Start"; WindowStyle = WindowStyle.None; AllowsTransparency = false; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = true;
        FontFamily = new FontFamily("Segoe UI"); FontSize = 12;
        AutomationProperties.SetName(this, "Pathweft Start menu");
        skin = StartMenuSkin.For(options);

        // the search box: the frame drawn behind a bare text box, the lens (a clear button while there is text) at its left
        search.Template = BareTextBox();
        search.TextChanged += (_, _) =>
        {
            bool empty = search.Text.Length == 0;
            hint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ShowLens();
            Search();
        };
        search.GotKeyboardFocus += (_, _) => { SelectFirst(); searchFrame.Show(searchHost.IsMouseOver, true); };
        search.LostKeyboardFocus += (_, _) => { SelectFirst(); searchFrame.Show(searchHost.IsMouseOver, false); };
        searchHost.MouseEnter += (_, _) => searchFrame.Show(true, search.IsKeyboardFocusWithin);
        searchHost.MouseLeave += (_, _) => searchFrame.Show(false, search.IsKeyboardFocusWithin);
        lensHost.MouseLeftButtonUp += (_, _) => { if (search.Text.Length > 0) { search.Text = ""; search.Focus(); } };
        AutomationProperties.SetName(search, "Search programs and files");
        searchHost.Children.Add(searchFrame); searchHost.Children.Add(search); searchHost.Children.Add(hint); searchHost.Children.Add(lensHost);

        // All Programs, which during a search is "See more results"
        allPrograms = new SkinButton(SkinButton.Area.AllPrograms, skin);
        var allContent = new DockPanel();
        DockPanel.SetDock(allProgramsArrow, Dock.Right); allContent.Children.Add(allProgramsArrow);
        allContent.Children.Add(allProgramsLens);
        allContent.Children.Add(StartMenuSkin.Marked(allProgramsText, allProgramsCount));
        allPrograms.Content = allContent;
        allPrograms.Click += (_, _) => AllProgramsClicked();
        allPrograms.MouseEnter += (_, _) => WhenMoved(allPrograms, () =>
        {
            if (Searching) return;
            if (options.Flyout && options.AutoCascade) Hover(null, () => OpenFlyout());
            else if (cascade != null && cascade.Anchor != allPrograms) Hover(null, CloseCascade);
        });

        // the left column: the programs (or All Programs in place, or the search results) and a notice under them
        DockPanel.SetDock(notice, Dock.Bottom); leftArea.Children.Add(notice);
        matchBar.Children.Add(MatchToggle("Aa", "Match case", SearchMatchOptions.Case, 'C'));
        matchBar.Children.Add(MatchToggle(new TextBlock { Text = "Ab", TextDecorations = TextDecorations.Underline }, "Match whole word", SearchMatchOptions.WholeWord, 'W'));
        matchBar.Children.Add(MatchToggle("..\\", "Match path", SearchMatchOptions.Path, 'P'));
        matchBar.Children.Add(MatchToggle(new TextBlock { Text = ".*", FontWeight = FontWeights.Bold }, "Regular expression", SearchMatchOptions.Regex, 'R'));
        // on the left: the user picture overhangs the top right of the results while they take both columns
        DockPanel.SetDock(matchBar, Dock.Top); leftArea.Children.Add(matchBar);
        leftArea.Children.Add(left);
        left.Content = home;
        AcceptDrops();

        // StartAllBack's power button: its action, the options arrow right beside it
        powerMenu = new SkinButton(SkinButton.Area.SplitArrow, skin) { Width = 22, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(powerMenu, "Shut down options");
        powerMenu.Click += (_, _) => PowerMenu(powerMenu);
        var powerContent = new StackPanel { Orientation = Orientation.Horizontal };
        // SAB-20: StartAllBack's orange dot on the power symbol while an update waits for a restart
        var powerIcon = new Grid { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        powerIcon.Children.Add(powerGlyph);
        powerIcon.Children.Add(updateBadge);
        powerContent.Children.Add(powerIcon);
        powerContent.Children.Add(powerText);
        powerButton = new SkinButton(SkinButton.Area.SignOut, skin) { Content = powerContent, HorizontalContentAlignment = HorizontalAlignment.Left };
        powerButton.Click += (_, _) => { Dismiss(false); StartMenuPower.Button(options.PowerAction).Run(); };
        power.Children.Add(powerButton); power.Children.Add(powerMenu);
        right.Content = places;
        right.MouseLeave += (_, _) => { if (pictureFor != null && right.IsAncestorOf(pictureFor)) RestorePicture(); };

        picture.Clicked += () => Launch(new Entry("Your info", EntryKind.Shell, "ms-settings:yourinfo"));
        root.Children.Add(panel); root.Children.Add(fading);
        Content = root;
        Restyle();

        hover.Tick += (_, _) => { hover.Stop(); if (!Resting()) hoverAction?.Invoke(); };
        Deactivated += (_, _) => Dismiss(false);
        // SAB-13: a press anywhere in the Start menu but on the row a menu opened from closes that menu, as Windows' menus close
        PreviewMouseDown += (_, _) => { if (cascade != null && !cascade.Anchor.IsMouseOver) CloseCascade(); };
        IsVisibleChanged += (_, _) => StartMenuHost.Shown = IsVisible;
        PreviewKeyDown += Key;
        PreviewMouseMove += (_, _) => Moved();
        PreviewTextInput += (_, e) =>
        {
            if (search.IsKeyboardFocusWithin || e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
            search.Focus(); search.Text += e.Text; search.CaretIndex = search.Text.Length; e.Handled = true;
        };
        Closing += (_, e) => { if (!StartMenuHost.Stopping) { e.Cancel = true; Dismiss(false); } };
        Closed += (_, _) => { CompositionTarget.Rendering -= FadeFrame; foreach (var w in watchers) w.Dispose(); settingsWatcher?.Dispose(); picture.Close(); };
    }

    static ControlTemplate BareTextBox()
    {
        var t = new ControlTemplate(typeof(TextBox));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        host.SetValue(FocusableProperty, false);
        t.VisualTree = host;
        t.Seal();
        return t;
    }

    bool Searching => left.Content == results;

    /// A match toggle in the menu's own colours: its fill the menu's highlight while on, a light one under the pointer.
    ToggleButton MatchToggle(object content, string name, SearchMatchOptions flag, char key)
    {
        var t = new ControlTemplate(typeof(ToggleButton));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        t.VisualTree = border; t.Seal();
        var b = new ToggleButton { Template = t, Content = content, Width = 26, Height = 22, Margin = new Thickness(2, 0, 0, 0), Focusable = false, IsTabStop = false,
            ToolTip = $"{name} (Alt+{key})", Tag = flag, IsChecked = match.HasFlag(flag), Cursor = Cursors.Arrow };
        AutomationProperties.SetName(b, name);
        b.Checked += (_, _) => MatchChanged();
        b.Unchecked += (_, _) => MatchChanged();
        b.MouseEnter += (_, _) => PaintMatch();
        b.MouseLeave += (_, _) => PaintMatch();
        return b;
    }

    IEnumerable<ToggleButton> MatchToggles => matchBar.Children.OfType<ToggleButton>();

    void PaintMatch()
    {
        foreach (var b in MatchToggles)
        {
            b.Foreground = skin.LeftText;
            b.Background = b.IsChecked == true ? skin.NewFill : b.IsMouseOver ? skin.Separator : Brushes.Transparent;
            // whole word does not apply to a regular expression, as in Pathweft's search
            b.IsEnabled = (SearchMatchOptions)b.Tag != SearchMatchOptions.WholeWord || !match.HasFlag(SearchMatchOptions.Regex);
            b.Opacity = b.IsEnabled ? 1 : 0.4;
        }
    }

    void MatchChanged()
    {
        match = MatchToggles.Where(b => b.IsChecked == true).Aggregate(SearchMatchOptions.None, (m, b) => m | (SearchMatchOptions)b.Tag);
        PaintMatch();
        if (search.Text.Trim().Length > 0) Search();
    }

    void ToggleMatch(SearchMatchOptions flag)
    {
        if (MatchToggles.FirstOrDefault(b => (SearchMatchOptions)b.Tag == flag) is { IsEnabled: true } b) b.IsChecked = b.IsChecked != true;
    }

    /// The search box's glyph: the lens while the box is empty, a clear button while there is text; the theme's own
    /// when it has them (StartAllBack shows Windows 7's blue lens, part 3, in an empty box, measured in the guest).
    void ShowLens()
    {
        bool empty = search.Text.Length == 0;
        if (empty && searchLens != null) lensHost.Child = searchLens;
        else if (!empty && searchGlyph != null) lensHost.Child = searchGlyph;
        else { lens.Text = empty ? "\uE721" : "\uE711"; lensHost.Child = lens; }
        lensHost.Cursor = empty ? null : Cursors.Arrow;
    }
    readonly List<UIElement> homeParts = [], searchParts = [];

    /// The panel as the current style lays it out: the left column, All Programs and the bottom band down the left;
    /// the right column beside them; under them Default's bands and separators, or the theme's parts. Rows already made
    /// are made again by Refresh, which follows.
    void Restyle()
    {
        var s = skin;
        Width = s.Width;
        panel.Children.Clear(); panel.RowDefinitions.Clear(); panel.ColumnDefinitions.Clear();
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(s.AllProgramsHeight) });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(s.BottomVisible) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(s.LeftWidth) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Put(UIElement e, int row, int col, int rows = 1, int cols = 1) { Grid.SetRow(e, row); Grid.SetColumn(e, col); Grid.SetRowSpan(e, rows); Grid.SetColumnSpan(e, cols); panel.Children.Add(e); }
        homeParts.Clear(); searchParts.Clear();
        if (s.Themed)
        {
            ThemePart P(int id) => new(s.Part(id));
            void Home(UIElement e, int row, int col, int rows = 1) { Put(e, row, col, rows); homeParts.Add(e); }
            void Find(UIElement e, int row, int col, int cols = 1) { Put(e, row, col, cols: cols); searchParts.Add(e); }
            Home(P(StartMenuSkin.ProgramsBack), 0, 0);
            var line = P(StartMenuSkin.ProgramsSeparator);
            line.Height = 1; line.Width = 232; line.HorizontalAlignment = HorizontalAlignment.Left; line.VerticalAlignment = VerticalAlignment.Bottom; line.Margin = new Thickness(18, 0, 0, 2);
            Home(line, 0, 0);
            Home(P(StartMenuSkin.AllProgramsBand), 1, 0);
            Home(P(StartMenuSkin.PlacesBack), 0, 1, rows: 2);
            Find(P(StartMenuSkin.SearchBack), 0, 0, cols: 2);
            Find(P(StartMenuSkin.SearchBand), 1, 0, cols: 2);
            // the bottom parts at their full height, the taskbar's part of them cut off
            foreach (var (id, col, home) in new[] { (StartMenuSkin.ProgramsBottom, 0, true), (StartMenuSkin.PlacesBottom, 1, true),
                (StartMenuSkin.SearchBottom, 0, false), (StartMenuSkin.SearchBottomRight, 1, false) })
            {
                var part = P(id); part.Height = s.BottomHeight; part.VerticalAlignment = VerticalAlignment.Top;
                if (home) Home(part, 2, col); else Find(part, 2, col);
            }
            var arrow = P(StartMenuSkin.AllProgramsArrow); arrow.Width = 12; arrow.Height = 12;
            allProgramsArrow.Content = arrow;
            allPrograms.Margin = new Thickness(11, 3, 4, 4); allPrograms.Padding = new Thickness(26, 0, 0, 0);
        }
        else
        {
            Put(new Border { Background = s.BodyLift }, 0, 0, rows: 2, cols: 2);
            var band = new Border { Background = s.BottomBand };
            Put(band, 2, 0, cols: 2);
            Put(new Border { Background = s.Separator, Height = 1, VerticalAlignment = VerticalAlignment.Top }, 2, 0, cols: 2);
            Put(new Border { Background = s.Separator, Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 8, 0) }, 1, 0);
            allProgramsArrow.Content = new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10 };
            allPrograms.Margin = new Thickness(8, 2, 8, 1); allPrograms.Padding = new Thickness(29, 0, 14, 0);
        }
        allPrograms.Skin = s; allPrograms.Foreground = s.AllProgramsText;
        allProgramsLens.Foreground = s.AllProgramsText;
        Put(leftArea, 0, 0); Put(allPrograms, 1, 0);
        leftArea.Margin = new Thickness(8, 8, 8, 4);
        right.Margin = new Thickness(s.Themed ? 4 : 1, s.PlacesTop, 8, s.PlacesBelow);
        Put(right, 0, 1, rows: 2);
        var r = s.SearchRect;
        searchHost.Width = r.Width; searchHost.Height = r.Height; searchHost.HorizontalAlignment = HorizontalAlignment.Left; searchHost.VerticalAlignment = VerticalAlignment.Top;
        searchHost.Margin = new Thickness(r.X, r.Y, 0, 0);
        searchFrame.Skin = s;
        search.Foreground = s.SearchText; search.CaretBrush = s.SearchText; hint.Foreground = s.SearchHint; lens.Foreground = s.SearchHint;
        searchGlyph = s.Themed && s.SearchPart(2) is { DpiImages.Length: > 0 } glyphPart ? new ThemePart(glyphPart) : null;
        searchLens = s.Themed && s.SearchPart(StartMenuSkin.SearchGlyph) is { DpiImages.Length: > 0 } lensPart ? new ThemePart(lensPart) : null;
        // a theme's box has its glyph at the right and the hint at the left, as StartAllBack draws them; Default's at the left
        lensHost.HorizontalAlignment = s.Themed ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        // StartAllBack's caret 6 pixels in and its hint 4 beyond it (guest, S112)
        // (Windows 7's box starts a pixel further left, so its caret and hint stay where they were)
        int inset = s.PictureFramed ? 1 : 0;
        search.Margin = s.Themed ? new Thickness(4 + inset, 0, 24, 0) : new Thickness(26, 0, 4, 0);
        hint.Margin = s.Themed ? new Thickness(10 + inset, 0, 24, 0) : new Thickness(28, 0, 0, 0);
        ShowLens();
        Put(searchHost, 2, 0);
        var o = s.SignOutRect;
        power.Margin = new Thickness(o.X, o.Y, 0, 0);
        powerButton.Height = powerMenu.Height = o.Height; powerButton.MinWidth = o.Width;
        powerButton.Skin = powerMenu.Skin = s;
        powerButton.Foreground = powerMenu.Foreground = s.SignOutText;
        powerMenu.Content = s.Themed && s.Part(StartMenuSkin.SplitButton) != null
            ? new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8 }
            : new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10 };
        Put(power, 2, 1);
        notice.Foreground = s.Muted;
        picture.Restyle(s);
        PaintMatch();
        if (handle != IntPtr.Zero) s.ApplyGlass(handle);
        ShowMode();
    }

    /// Searching, the results take both columns (the right column hides) and All Programs becomes "See more results",
    /// as in StartAllBack; otherwise the left column holds the programs or All Programs in place.
    void ShowMode()
    {
        bool searching = Searching;
        foreach (var e in homeParts) e.Visibility = searching ? Visibility.Hidden : Visibility.Visible;
        foreach (var e in searchParts) e.Visibility = searching ? Visibility.Visible : Visibility.Hidden;
        Grid.SetColumnSpan(leftArea, searching ? 2 : 1);
        Grid.SetColumnSpan(allPrograms, searching ? 2 : 1);
        right.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        matchBar.Visibility = searching && options.SearchFiles != 0 ? Visibility.Visible : Visibility.Collapsed;
        leftArea.Margin = searching ? new Thickness(11, 8, 10, 4) : new Thickness(8, 8, 8, 4);
        allProgramsLens.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        allProgramsArrow.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        allProgramsText.Text = searching ? "See more results" : left.Content == inPlace ? "Back" : "All Programs";
        allProgramsCount.Visibility = !searching && left.Content != inPlace ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(allPrograms, allProgramsText.Text);
        SelectFirst();
    }

    /// The search result Enter opens shows highlighted while the search box has the keyboard.
    void SelectFirst()
    {
        var first = Searching && search.IsKeyboardFocusWithin ? FirstRow(results) : null;
        foreach (var row in Rows(results)) if (row is SkinButton b) b.Selected = b == first;
    }

    Action hoverAction;
    void Hover(Entry over, Action action) { hovered = over; hoverAction = action; hover.Stop(); hover.Start(); }

    // Windows cascades on hover only after the pointer really moves: a menu opening under a resting pointer must not
    // open the flyout or a submenu (which would also take the keyboard from search)
    // WPF reports the row under the pointer as entered when the menu shows and when a popup closes, before or after
    // the events that could arm a guard, so the guard compares the real cursor position whenever an action is due.
    POINT? resting; UIElement restingOver; Action restingAction;
    void Rest() { GetCursorPos(out var p); resting = p; restingOver = null; restingAction = null; hover.Stop(); }
    bool Resting()
    {
        if (resting is not { } r) return false;
        if (GetCursorPos(out var p) && Math.Abs(p.X - r.X) < 2 && Math.Abs(p.Y - r.Y) < 2) return true;
        resting = null;
        return false;
    }
    void WhenMoved(UIElement over, Action action)
    {
        if (!Resting()) action();
        else { restingOver = over; restingAction = action; }
    }
    void Moved()
    {
        if (resting == null || Resting()) return;
        var (over, action) = (restingOver, restingAction);
        restingOver = null; restingAction = null;
        if (over?.IsMouseOver == true) action?.Invoke();
    }

    // ---- contents ----

    /// Made once with the helper, hidden, so the first opening only places and shows it.
    internal void Prepare()
    {
        handle = new WindowInteropHelper(this).EnsureHandle();
        int ex = GetWindowLong(handle, -20);
        SetWindowLong(handle, -20, (ex | 0x80) & ~0x40000); // tool window, not app window: no taskbar button, no Alt+Tab
        // the window's own surface clear, so the glass under it shows through wherever the panel draws nothing
        HwndSource.FromHwnd(handle).CompositionTarget.BackgroundColor = Colors.Transparent;
        var all = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(handle, ref all);
        skin.ApplyGlass(handle);
        new WindowInteropHelper(picture) { Owner = handle }.EnsureHandle();
        // a new taskbar (Explorer restarted) has new orb windows: look them up again
        uint created = RegisterWindowMessage("TaskbarCreated");
        HwndSource.FromHwnd(handle).AddHook((IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (message == created) { Dismiss(false); StartMenuHost.WriteState(); }
            // S91: while the menu fades, WPF would take the layered style off again (it keeps it only on transparent windows)
            if (message == 0x007C && fade != 0 && (int)w == -20) { Marshal.WriteInt32(l, 4, Marshal.ReadInt32(l, 4) | 0x80000); handled = true; } // WM_STYLECHANGING, styleNew
            return IntPtr.Zero;
        });
        // a program installed or removed is in All Programs and in search at the next opening
        foreach (var root in StartMenuItems.ProgramRoots.Where(Directory.Exists))
        {
            var w = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            w.Created += (_, _) => Forget(); w.Deleted += (_, _) => Forget(); w.Renamed += (_, _) => Forget();
            w.EnableRaisingEvents = true;
            watchers.Add(w);
        }
        // StartAllBack's settings changed while Pathweft runs: an open menu follows at once, a closed one at its opening
        settingsWatcher = new StartMenuSettingsWatcher(() =>
        {
            var was = options;
            options = StartMenuOptions.Read();
            if (was.Flyout != options.Flyout || was.AppsFolder != options.AppsFolder || was.SortOrder != options.SortOrder || was.NotifyNewApps != options.NotifyNewApps || was.TrackPrograms != options.TrackPrograms) Forget(now: true);
            if (IsVisible) { _ = Refresh(); PlacePicture(); }
        });
        _ = Refresh();
    }

    /// All Programs to be read again: at the next use, in the background while the list already read is shown (SAB-13),
    /// or `now`, before it is next shown, when a setting changes what it lists.
    void Forget(bool now = false) { if (now) programs = null; else programsStale = true; StartMenuSearch.Forget(); }

    /// At each opening: StartAllBack's settings, the pinned and recent programs and the right column, read again.
    async Task Refresh()
    {
        try
        {
            options = StartMenuOptions.Read();
            // a new visual style, translucency or dark mode: the panel laid out and drawn again before its rows are made
            if (options.AlterStyle != skin.Options.AlterStyle || options.Alpha != skin.Options.Alpha || options.Blur != skin.Options.Blur || options.Dark != skin.Options.Dark || options.AppsDark != skin.Options.AppsDark || options.StartAccent != skin.Options.StartAccent
                || StartMenuTheme.ForStyle(options.AlterStyle) != skin.Theme)
            {
                skin = StartMenuSkin.For(options);
                Restyle();
            }
            if (DateTime.UtcNow - programsRead > TimeSpan.FromMinutes(5)) Forget(); // packaged apps have no folder to watch
            var o = options;
            var (p, r, c, jumps, user) = await ShellWorker.Run(() =>
            {
                var p = StartMenuItems.Pinned();
                var r = o.TrackPrograms ? StartMenuItems.Recent(o, p) : new List<Entry>();
                var jumps = p.Concat(r).Where(e => StartMenuShell.HasJumpList(e.Owner, e.Target, o.JumpListItems, o.TrackDocuments)).ToHashSet();
                return (p, r, StartMenuItems.RightColumn(o), jumps, StartMenuItems.UserPicture());
            });
            // SAB-16: the rows' icons are read before the rows are made (at once when already read), ahead of All Programs
            // on the Shell thread, so no opening shows the programs without their icons
            foreach (var e in p.Concat(r)) await CachedIcon(e, Pixels(o.ProgramIcon));
            foreach (var e in c.Where(x => !ReferenceEquals(x, StartMenuItems.Separator) && !(o.RightPaneGlyphs && x.Glyph != null))) await CachedIcon(e, Pixels(16));
            pinned = p; recent = r; column = c; withJumpList = jumps;
            BuildHome(); BuildPlaces(user);
            Refit();
            listed.TrySetResult();
            // All Programs shows how many new programs it holds (SAB-08); its row keeps no fill
            var all = await Programs();
            int fresh = StartMenuItems.Flatten(all).Count(x => x.New);
            allProgramsCount.Child = fresh > 0 ? skin.NewMark(fresh, false) : null;
            _ = StartMenuSearch.Load(o);
            _ = StartMenuSearch.RefreshUsage(o);
            Warm();
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notice("The menu could not be read: " + ex.Message);
            listed.TrySetResult();
        }
    }

    void BuildHome()
    {
        home.Children.Clear();
        foreach (var e in pinned) home.Children.Add(Draggable(Row(e, options.ProgramIcon, withJumpList.Contains(e), programsList: true), e));
        if (pinned.Count > 0 && recent.Count > 0) home.Children.Add(Line());
        foreach (var e in recent) home.Children.Add(Draggable(Row(e, options.ProgramIcon, withJumpList.Contains(e), programsList: true), e));
    }
}
