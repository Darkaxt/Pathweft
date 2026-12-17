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
internal sealed class StartMenuWindow : Window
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

    // ---- rows ----

    Button Row(Entry e, int iconSize, bool hasJump = false, bool submenu = false, Action click = null, bool glyph = false, SkinButton.Area area = SkinButton.Area.LeftItem, bool programsList = false)
    {
        var row = new SkinButton(area, skin) { Tag = e, ToolTip = e.Tip, Padding = new Thickness(6, 0, 0, 0) };
        row.Foreground = area == SkinButton.Area.RightItem ? skin.RightText : skin.LeftText;
        var content = new DockPanel();
        if (hasJump || submenu)
        {
            var arrow = new Border { Background = Brushes.Transparent, Width = 22, Child = Arrow(area) };
            // a jump list opens when its arrow is clicked, as in StartAllBack (a submenu still opens on hover); the press
            // is taken here so the row does not also start the program
            if (hasJump) arrow.PreviewMouseLeftButtonDown += (_, a) => { a.Handled = true; hover.Stop(); if (jumpOwner == e) HideJump(); else ShowJump(e, row, false); };
            else arrow.MouseEnter += (_, _) => WhenMoved(arrow, () => { hover.Stop(); OpenSubmenu(e, row); });
            DockPanel.SetDock(arrow, Dock.Right); content.Children.Add(arrow);
        }
        var image = new Image { Width = iconSize, Height = iconSize, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        if (glyph && e.Glyph != null)
            content.Children.Add(new TextBlock { Text = e.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = iconSize, Width = iconSize, Margin = image.Margin, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center });
        else content.Children.Add(image);
        var text = new TextBlock { Text = e.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        // a new program in the programs list is drawn as StartAllBack draws it (S114); elsewhere, as in All Programs, a
        // new program has a dot and a folder the count of new programs inside (SAB-08)
        if (programsList) { row.IsNew = e.New; content.Children.Add(text); }
        else content.Children.Add(StartMenuSkin.Marked(text, skin.NewMark(e)));
        // a program or right-column item shows its large icon in the user picture's place while it is hot (SAB-12)
        if (area is SkinButton.Area.RightItem or SkinButton.Area.LeftItem)
        {
            row.MouseEnter += (_, _) => ShowItemIcon(e, row);
            // SAB-29: in the right column the gaps and separators between items keep the hot icon; the picture goes back
            // only when the pointer leaves the column (right.MouseLeave)
            row.MouseLeave += (_, _) => { if (pictureFor == row && !(area == SkinButton.Area.RightItem && right.IsMouseOver)) RestorePicture(); };
        }
        row.Content = content;
        if (iconSize >= 24) row.MinHeight = iconSize + 8;
        AutomationProperties.SetName(row, e.Name);
        if (image.Parent != null) LoadIcon(image, e, iconSize);
        row.Click += (_, _) => { if (click != null) click(); else Launch(e); };
        row.MouseEnter += (_, _) => WhenMoved(row, () =>
        {
            Action act = submenu ? () => OpenSubmenu(e, row)
                : jumpOwner == e ? null
                : jumpOwner != null && IsInLeft(row) ? (Action)HideJump : null;
            // as in Windows' cascading menus, resting on another row closes an open menu
            if (cascade != null && cascade.Anchor != row) { var then = act; act = () => { CloseCascade(); then?.Invoke(); }; }
            if (act != null) Hover(e, act); else hover.Stop();
        });
        row.ContextMenu = ItemMenu(e);
        return row;
    }

    bool IsInLeft(DependencyObject d) { for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d == left) return true; return false; }

    // the rows are made again at each opening: an icon already read is shown at once, so the icons do not blink away;
    // the warm-up (Warm) reads them in the background before the menu is first opened
    readonly Dictionary<(string, int), ImageSource> icons = [];

    int Pixels(int size) => (int)Math.Round(size * VisualTreeHelper.GetDpi(this).DpiScaleX);

    /// An item's icon at a size in device pixels: from the cache, else read on the Shell thread and kept.
    async Task<ImageSource> CachedIcon(Entry e, int pixels)
    {
        var key = (e.Icon ?? e.Target, pixels);
        if (key.Item1 != null && icons.TryGetValue(key, out var known)) return known;
        ImageSource icon = null;
        try { icon = await StartMenuShell.Icon(e, pixels); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException) { }
        if (key.Item1 != null && icon != null) { if (icons.Count > 4000) icons.Clear(); icons[key] = icon; }
        return icon;
    }

    // a cached icon completes at once, so it is set before the row is first drawn
    internal async void LoadIcon(Image image, Entry e, int size) => image.Source = await CachedIcon(e, Pixels(size));

    internal Button pictureFor;
    internal async void ShowItemIcon(Entry e, Button row)
    {
        pictureFor = row;
        if (!options.UserPicture) return;
        if (e.Kind == EntryKind.Command) { RestingPicture(row); return; }
        var icon = await CachedIcon(e, Pixels(48));
        if (pictureFor == row && row.IsMouseOver) picture.ShowIcon(icon);
    }

    /// The pointer gone from an item: the picture shows the open jump list's program, as StartAllBack's does, or the user.
    /// Deferred until the mouse move's input is handled, so moving straight onto the next item keeps the current icon until
    /// that item's icon replaces it, instead of flashing the account picture between them (SAB-28).
    internal void RestorePicture()
    {
        pictureFor = null;
        Dispatcher.BeginInvoke(() => { if (pictureFor == null) RestingPicture(null); }, DispatcherPriority.Background);
    }

    async void RestingPicture(Button forRow)
    {
        var owner = jumpOwner;
        if (owner == null || !options.UserPicture) { picture.ShowIcon(null); return; }
        var icon = await CachedIcon(owner, Pixels(48));
        if (jumpOwner == owner && pictureFor == forRow) picture.ShowIcon(icon);
    }

    // ---- warm-up (SAB-12) ----

    readonly Dictionary<Entry, List<StartMenuShell.JumpCategory>> jumpCache = [];
    bool warming;
    Task<List<Entry>> warmedPrograms;

    /// In the background once the lists are read (at the helper's start and after each opening's refresh), one Shell job
    /// at a time: the programs' and right column's icons at both sizes, the jump lists and their icons, and All Programs
    /// with every folder's icons, so the next opening shows everything at once.
    async void Warm()
    {
        if (warming) return;
        warming = true;
        try
        {
            var o = options;
            var lists = pinned.Concat(recent).ToList();
            foreach (var gone in jumpCache.Keys.Where(k => !lists.Contains(k)).ToList()) jumpCache.Remove(gone);
            foreach (var e in lists)
            {
                await CachedIcon(e, Pixels(o.ProgramIcon));
                if (o.UserPicture) await CachedIcon(e, Pixels(48));
                if (!withJumpList.Contains(e)) continue;
                var categories = await ShellWorker.Run(() => StartMenuShell.JumpList(e.Owner, e.Target, o.JumpListItems, o.TrackDocuments));
                jumpCache[e] = categories;
                foreach (var item in categories.SelectMany(c => c.Items)) await CachedIcon(item, Pixels(16));
            }
            foreach (var e in column.Where(e => !ReferenceEquals(e, StartMenuItems.Separator)))
            {
                await CachedIcon(e, Pixels(16));
                if (o.UserPicture) await CachedIcon(e, Pixels(48));
            }
            // All Programs' folders are read again only when All Programs itself was
            var all = Programs();
            if (all != warmedPrograms)
            {
                await WarmFolder(await all, Pixels(o.AllProgramsIcon), 0);
                warmedPrograms = all;
            }
            // SAB-23: the All Programs menu made ahead, with its icons already read (not while it is open)
            if (options.Flyout && allMenu?.IsVisible != true) { var list = await Programs(); if (allMenu?.IsVisible != true) AllProgramsMenu(list); }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        finally { warming = false; }
    }

    async Task WarmFolder(IReadOnlyList<Entry> list, int pixels, int depth)
    {
        foreach (var e in list)
        {
            await CachedIcon(e, pixels);
            if (e.Children != null && depth < 8) await WarmFolder(await ShellWorker.Run(e.Children), pixels, depth + 1);
        }
    }

    /// A submenu's or jump list's arrow: the theme's arrow glyph (Plain8's images), the small solid triangle StartAllBack
    /// draws for a theme without one (Windows 7), or Default's chevron.
    internal UIElement Arrow(SkinButton.Area area)
    {
        if (skin.Themed && skin.Part(StartMenuSkin.PlaceArrow) is { DpiImages.Length: > 0 } part)
            return new ThemePart(part) { Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var ink = area == SkinButton.Area.RightItem ? skin.RightText : skin.LeftText;
        if (skin.Themed)
            return new System.Windows.Shapes.Polygon { Points = [new Point(0, 0), new Point(4, 4), new Point(0, 8)], Fill = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    /// A separator: the theme's separator part, or Default's faint grey line. The right column's are StartAllBack's
    /// (measured): a theme's two-pixel part 30 pixels in from each side, Default's line under the text, each taking
    /// only a few pixels between the rows.
    FrameworkElement Line(bool rightColumn = false)
    {
        // a theme's right column: StartAllBack draws its own etched line there, not a theme part (measured in the guest
        // over black, white and the glass, 22 pixels in from each side): a row of black at 14.5 %, and under it a row of
        // white at 10.5 % when the column's text is light (Windows 7, Plain8 dark), none under Plain8 light's dark text
        if (skin.Themed && rightColumn)
        {
            var line = new StackPanel { Margin = new Thickness(22, 3, 22, skin.RightTextLight ? -1 : 0), SnapsToDevicePixels = true };
            line.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x25, 0, 0, 0)) });
            if (skin.RightTextLight) line.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x1B, 0xFF, 0xFF, 0xFF)) });
            return line;
        }
        if (skin.Themed && skin.Part(StartMenuSkin.ProgramsSeparator) is { } part)
            return new ThemePart(part) { Height = 1, Margin = new Thickness(8, 5, 8, 5) };
        return new Border { Height = 1, Margin = rightColumn ? StartMenuSkin.DefaultPlacesLine : new Thickness(8, 5, 8, 5), Background = skin.Separator };
    }

    /// A group's heading in the search results (StartAllBack's larger "Programs", "Settings"), or a jump list's.
    TextBlock Header(string text, bool rightColumn = false) =>
        new() { Text = text, FontSize = rightColumn ? 12 : 15, FontWeight = FontWeights.Normal, Margin = new Thickness(rightColumn ? 8 : 0, 6, 8, 4), Foreground = rightColumn ? skin.RightText : skin.LeftText };

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> elevatable = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsPackagedApp(Entry e) => e.Target != null && e.Target.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) && e.Target.Contains('!');

    /// SAB-32: a packaged app can be run as administrator when its Windows menu has the runas verb; asked once per app.
    internal static bool CanRunAsAdministrator(Entry e) => IsPackagedApp(e) && elevatable.GetOrAdd(e.Target, t => ShellMenu.HasVerb(t, "runas"));

    /// SAB-33: the Start menu's own menus in its colours, as StartAllBack's are: the panel's tint behind them (the accent
    /// shade when the accent shows on Start), its text colour, a softer colour for glyphs and shortcuts, and a hover
    /// and separator drawn from the text colour; the template is Pathweft's (App.xaml), only its brushes change.
    internal static void ThemeMenu(ContextMenu menu, StartMenuSkin skin)
    {
        static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        var tint = skin.Tint;
        var text = (skin.LeftText as SolidColorBrush)?.Color ?? (skin.Dark ? Colors.White : Colors.Black);
        Color Over(byte alpha) => Color.FromArgb(alpha, text.R, text.G, text.B);
        menu.Resources["Palette.1C2029"] = Solid(tint);
        menu.Resources["Palette.2EFFFFFF"] = Solid(Over(0x2E));
        menu.Resources["Palette.1FFFFFFF"] = Solid(Over(0x26));
        menu.Resources["Palette.E8EEF6"] = Solid(text);
        menu.Resources["Palette.8A97AA"] = Solid(Over(0xC0));
        menu.Resources["Palette.6E7A8C"] = Solid(Over(0x99));
        menu.Resources["AccentSelect"] = Solid(Over(0x1F));
        menu.Resources["AccentSelectText"] = Solid(text);
        menu.Foreground = menu.Resources["Palette.E8EEF6"] as Brush;
    }

    /// SAB-33: each command of the item menu with its picture, as Pathweft's file menu has them: the UAC shield for Run
    /// as administrator, glyphs for the rest. The shield is read once: an item menu is made for every row.
    static readonly Lazy<BitmapSource> shield = new(() => StartMenuShell.ShieldIcon(32));
    internal static MenuItem StartItem(string header, Action run)
    {
        object icon = header == "Run as administrator" && shield.Value is { } uac
            ? new Image { Source = uac, Width = 16, Height = 16 }
            : MenuIcons.GlyphIcon(header switch
            {
                "Open" => "\uE8E5",
                "Run as administrator" => "\uE7EF",
                "Open file location" => "\uE838",
                "Remove from this list" => "\uE738",
                _ => MenuIcons.Glyph(header) ?? MenuIcons.Generic,
            });
        var item = new MenuItem { Header = header, Icon = icon };
        AutomationProperties.SetName(item, header);
        if (run != null) item.Click += (_, _) => run();
        return item;
    }

    /// Windows 7's item menu, in the Start menu's colours (SAB-33): Open, Run as administrator, Open file location (in
    /// Pathweft), Pin to or Unpin from Start menu, Remove from this list for a recent program, and Properties.
    internal ContextMenu ItemMenu(Entry e)
    {
        if (e.Kind == EntryKind.Command) return null;
        var menu = new ContextMenu();
        ThemeMenu(menu, skin);
        menu.Closed += (_, _) => Rest();
        void Add(string header, Action run) => menu.Items.Add(StartItem(header, run));
        // the lists are read again at once, so the change shows while the menu is open
        void Change(Action change)
        {
            try { change(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Notice(ex.Message); }
            _ = Refresh();
        }
        Add("Open", () => Launch(e));
        bool file = e.Target != null && e.Target.Length > 2 && (e.Target[1] == ':' || e.Target.StartsWith(@"\\"));
        if (e.Kind == EntryKind.Program && file)
            Add("Run as administrator", () => { Dismiss(false); _ = ShellWorker.Run(() => StartMenuShell.Execute(e.Target, e.Arguments, e.WorkingDirectory, null, true, "runas")); });
        else if (IsPackagedApp(e))
        {
            // SAB-32: a packaged app (Terminal) runs elevated when its own Windows menu offers it; asked when the menu opens
            var admin = StartItem("Run as administrator", null);
            admin.Visibility = Visibility.Collapsed;
            admin.Click += (_, _) => { Dismiss(false); _ = ShellWorker.Run(() => StartMenuShell.Execute(e.Target, null, null, null, true, "runas")); };
            menu.Items.Add(admin);
            menu.Opened += (_, _) => admin.Visibility = CanRunAsAdministrator(e) ? Visibility.Visible : Visibility.Collapsed;
        }
        // a shortcut's file location is its program's, as the Windows menu has it
        if (file) Add("Open file location", () =>
        {
            Dismiss(false);
            string at = e.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && StartMenuShell.ReadShortcut(e.Target)?.Path is { } program && File.Exists(program) ? program : e.Target;
            StartMenuShell.Route(at.TrimEnd('\\'));
        });
        if (e.Kind == EntryKind.Program && file)
        {
            menu.Items.Add(new Separator());
            if (pinned.Contains(e)) Add("Unpin from Start menu", () => Change(() => StartMenuItems.Unpin(e)));
            else if (!StartMenuItems.IsPinned(e)) Add("Pin to Start menu", () => Change(() => StartMenuItems.Pin(e)));
            if (recent.Contains(e)) Add("Remove from this list", () => Change(() => StartMenuItems.ForgetRecent(e)));
        }
        if (file)
        {
            menu.Items.Add(new Separator());
            Add("Properties", () => { Dismiss(false); StartMenuShell.Properties(e.Target); });
        }
        return menu;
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

    // ---- SAB-31: programs dragged onto the pinned list ----

    const string DragFormat = "Pathweft.StartMenu.Entry";
    Point? pressAt; Entry dragged; InsertionLine insertion;
    readonly DispatcherTimer backTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    /// A program row can be dragged: onto the pinned list to pin it there or move it, or out as its shortcut file
    /// (copied or linked, never moved, so its pinned or All Programs shortcut stays where it is).
    internal T Draggable<T>(T row, Entry e) where T : ButtonBase
    {
        if (!StartMenuItems.CanPin(e)) return row;
        row.PreviewMouseLeftButtonDown += (_, a) => pressAt = a.GetPosition(row);
        row.PreviewMouseLeftButtonUp += (_, _) => pressAt = null;
        row.PreviewMouseMove += (_, a) =>
        {
            if (a.LeftButton != MouseButtonState.Pressed || pressAt is not { } start) return;
            var now = a.GetPosition(row);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressAt = null; hover.Stop();
            row.ReleaseMouseCapture(); // the press ends with the drag: the row does not also start the program
            var data = new DataObject(DragFormat, e.Target);
            data.SetFileDropList([e.Target]);
            dragged = e;
            try { DragDrop.DoDragDrop(row, data, DragDropEffects.Copy | DragDropEffects.Link); }
            finally { dragged = null; backTimer.Stop(); HideInsertion(); }
        };
        return row;
    }

    /// The program a drag carries: a row of this menu, or one launchable file dragged in from a folder.
    Entry DraggedEntry(IDataObject data)
    {
        if (dragged != null) return dragged;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files
            && StartMenuItems.IsLaunchable(files[0]) && File.Exists(files[0])) return StartMenuItems.Program(files[0]);
        return null;
    }

    List<(double Top, double Height)> PinnedBounds() => home.Children.OfType<FrameworkElement>().Take(pinned.Count)
        .Select(r => (r.TranslatePoint(new Point(), home).Y, r.ActualHeight)).ToList();

    /// Where a drop lands among the pinned programs: before the first row whose middle is below the pointer.
    internal static int InsertionIndex(IReadOnlyList<(double Top, double Height)> rows, double y)
    {
        for (int i = 0; i < rows.Count; i++) if (y < rows[i].Top + rows[i].Height / 2) return i;
        return rows.Count;
    }

    /// A program that is not pinned yet drops on the pinned rows or just below them; a pinned one anywhere in the list.
    internal static bool InPinnedArea(IReadOnlyList<(double Top, double Height)> rows, double y, double rowHeight) =>
        rows.Count == 0 ? y < rowHeight : y < rows[^1].Top + rows[^1].Height + rowHeight / 2;

    (Entry Entry, int To, double LineY) DropTarget(DragEventArgs a)
    {
        var entry = DraggedEntry(a.Data);
        if (entry == null || left.Content != home) return (null, -1, 0);
        var rows = PinnedBounds();
        double y = a.GetPosition(home).Y;
        if (!pinned.Contains(entry) && !InPinnedArea(rows, y, options.ProgramIcon + 8)) return (null, -1, 0);
        int to = InsertionIndex(rows, y);
        double line = to < rows.Count ? rows[to].Top : rows.Count > 0 ? rows[^1].Top + rows[^1].Height : 0;
        return (entry, to, line);
    }

    void AcceptDrops()
    {
        home.AllowDrop = true;
        void Over(object sender, DragEventArgs a)
        {
            var (entry, _, line) = DropTarget(a);
            a.Effects = entry != null && a.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
            if (a.Effects == DragDropEffects.None) HideInsertion(); else ShowInsertion(line);
            a.Handled = true;
        }
        home.DragEnter += Over; home.DragOver += Over;
        home.DragLeave += (_, _) => HideInsertion();
        home.Drop += (sender, a) =>
        {
            var (entry, to, _) = DropTarget(a);
            HideInsertion(); a.Handled = true;
            if (entry == null) return;
            bool move = pinned.Contains(entry);
            try
            {
                if (move) { if (!StartMenuItems.MovePinned(entry, to)) Notice("Windows' pin list could not be read, so the pinned programs keep their order."); }
                else StartMenuItems.PinAt(entry, to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Notice(ex.Message); }
            _ = Refresh();
        };
        // as in Windows 7, a program dragged from All Programs onto Back goes back to the pinned list
        allPrograms.AllowDrop = true;
        allPrograms.DragEnter += (_, a) => { if (left.Content == inPlace && DraggedEntry(a.Data) != null) backTimer.Start(); a.Effects = DragDropEffects.None; a.Handled = true; };
        allPrograms.DragOver += (_, a) => { a.Effects = DragDropEffects.None; a.Handled = true; };
        allPrograms.DragLeave += (_, _) => backTimer.Stop();
        backTimer.Tick += (_, _) => { backTimer.Stop(); if (left.Content == inPlace) ShowHome(); };
    }

    void ShowInsertion(double y)
    {
        if (insertion == null)
        {
            if (AdornerLayer.GetAdornerLayer(home) is not { } layer) return;
            insertion = new InsertionLine(home, skin.LeftText);
            layer.Add(insertion);
        }
        insertion.Y = y; insertion.InvalidateVisual();
    }

    void HideInsertion()
    {
        if (insertion == null) return;
        AdornerLayer.GetAdornerLayer(home)?.Remove(insertion);
        insertion = null;
    }

    /// The line a dragged program would be dropped at, across the programs list.
    sealed class InsertionLine : Adorner
    {
        readonly Brush brush;
        internal double Y;
        internal InsertionLine(UIElement on, Brush brush) : base(on) { this.brush = brush; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext dc)
        {
            double width = ((FrameworkElement)AdornedElement).ActualWidth;
            dc.DrawRectangle(brush, null, new Rect(4, Math.Max(0, Y - 1), Math.Max(0, width - 8), 2));
        }
    }

    void BuildPlaces(string user)
    {
        places.Children.Clear();
        foreach (var e in column)
        {
            if (ReferenceEquals(e, StartMenuItems.Separator)) { places.Children.Add(Line(rightColumn: true)); continue; }
            var row = Row(e, 16, submenu: e.Children != null, glyph: options.RightPaneGlyphs, area: SkinButton.Area.RightItem);
            // StartAllBack's rows: a 32-pixel highlight every 35
            row.Height = PlaceRow - 3; row.Margin = new Thickness(0, 3, 0, 0);
            // the account's own row is in regular type, as StartAllBack's (guest, S112), not semibold
            places.Children.Add(row);
        }
        var action = StartMenuPower.Button(options.PowerAction).Name;
        powerText.Text = action;
        // StartAllBack shows a key beside Sign out, a moon beside Sleep and Hibernate and the power symbol beside the rest
        powerGlyph.Text = action switch { "Sign out" => "\uE8D7", "Sleep" or "Hibernate" => "\uE708", _ => "\uE7E8" };
        bool update = StartMenuPower.UpdatePending;
        updateBadge.Visibility = update ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(powerButton, update ? action + " (update pending)" : action);
        userPicture = null;
        if (user != null && options.UserPicture)
            try
            {
                var image = new BitmapImage();
                image.BeginInit(); image.UriSource = new Uri(user); image.DecodePixelWidth = 128; image.CacheOption = BitmapCacheOption.OnLoad; image.EndInit();
                userPicture = image;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or ArgumentException) { }
        picture.Picture = userPicture;
    }

    // ---- All Programs ----

    Task<List<Entry>> Programs()
    {
        if (programs == null) { programsStale = false; programs = ReadPrograms(); }
        else if (programsStale && rereading == null) { programsStale = false; _ = Reread(programs, rereading = ReadPrograms()); }
        return programs;
    }

    Task<List<Entry>> ReadPrograms() { var o = options; programsRead = DateTime.UtcNow; return ShellWorker.Run(() => StartMenuItems.AllPrograms(o)); }

    // SAB-13 (owner 2026-11-30: "All programs have a list population delay when loading"): the list read again replaces
    // the one shown once it is complete, and its icons are read in the background, so an opening never waits for it
    async Task Reread(Task<List<Entry>> shown, Task<List<Entry>> next)
    {
        try { await next; if (programs == shown) { programs = next; Warm(); } }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { programsStale = true; }
        finally { rereading = null; }
    }

    void AllProgramsClicked()
    {
        hover.Stop();
        // "See more results": the search goes on in Pathweft's own search
        // with the match toggles that are on (SAB-09), or in Windows' search flyout (Start_AskCortana, SAB-27)
        if (Searching && search.Text.Trim().Length > 0)
        {
            var text = search.Text.Trim();
            Dismiss(false);
            if (options.SearchFlyout) StartMenuShell.WindowsSearch(text); else StartMenuShell.Route(MainWindow.SearchRequestFor(text, match));
            return;
        }
        if (left.Content == inPlace) { ShowHome(); return; }
        if (options.Flyout) OpenFlyout(); else _ = ShowInPlace();
    }

    // ---- cascading menus (SAB-12) ----

    StartMenuCascade cascade;
    int cascadeAsked; // a newer request (or a close) makes an opening still reading its list give up

    internal StartMenuSkin Skin => skin;
    internal IntPtr Handle => handle;

    /// StartAllBack's cascading All Programs: a menu beside the programs column, in columns as tall as the screen, each
    /// folder its own menu beside it.
    async void OpenFlyout(bool selectFirst = false)
    {
        if (cascade?.Anchor == allPrograms) { if (selectFirst) cascade.SelectFirst(); return; }
        int ask = ++cascadeAsked;
        var list = await Programs();
        if (ask != cascadeAsked || !IsVisible || Searching) return;
        ShowCascade(allPrograms, list, options.AllProgramsIcon, openFolders: false, selectFirst);
    }

    /// A right-column item shown as a menu (StartAllBack's "display as a menu"): its contents cascade beside it, and
    /// a folder in it opens in Pathweft when clicked, as in Windows.
    async void OpenSubmenu(Entry e, Button row, bool selectFirst = false)
    {
        if (cascade?.Anchor == row) { if (selectFirst) cascade.SelectFirst(); return; }
        int ask = ++cascadeAsked;
        IReadOnlyList<Entry> children;
        try { children = await ShellWorker.Run(e.Children); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { children = []; }
        if (ask != cascadeAsked || !IsVisible || !row.IsMouseOver && !row.IsKeyboardFocusWithin) return;
        ShowCascade(row, children, options.FlyoutIcon, openFolders: true, selectFirst);
    }

    void ShowCascade(Button anchor, IReadOnlyList<Entry> list, int iconSize, bool openFolders, bool selectFirst)
    {
        CloseCascade();
        HideJump();
        cascade = anchor == allPrograms ? AllProgramsMenu(list) : Cascade(anchor, list, iconSize, openFolders);
        if (anchor is SkinButton hot) hot.Selected = true;
        cascade.ShowBeside();
        if (selectFirst) cascade.SelectFirst();
    }

    StartMenuCascade Cascade(Button anchor, IReadOnlyList<Entry> list, int iconSize, bool openFolders)
    {
        var c = new StartMenuCascade(this, anchor, list, iconSize, openFolders);
        // reaching the menu keeps it open, whatever rows the pointer crossed on the way
        c.MouseEnter += (_, _) => hover.Stop();
        return c;
    }

    // SAB-23 (owner 2026-12-02: "Each time I click on All programs, I have to wait 2-3 seconds, why is the rendering not
    // cached and refreshed only if/when the entries change?"): the All Programs menu is made once, hidden rather than
    // closed, and shown again as it is; it is made again only when its entries, their icon size or the style change.
    // It is made ahead in the background warm-up, so even the first opening shows it at once.
    StartMenuCascade allMenu;
    (string Entries, int Icon, StartMenuSkin Skin) allMenuKey;

    StartMenuCascade AllProgramsMenu(IReadOnlyList<Entry> list)
    {
        var key = (EntriesKey(list), options.AllProgramsIcon, skin);
        if (allMenu != null && allMenuKey == key) return allMenu;
        allMenu?.CloseAll();
        allMenu = Cascade(allPrograms, list, options.AllProgramsIcon, openFolders: false);
        allMenuKey = key;
        return allMenu;
    }

    /// What a list shows: a list read again with the same entries keeps the menu already made.
    static string EntriesKey(IReadOnlyList<Entry> list) =>
        string.Join("", list.Select(e => $"{e.Name}{e.Kind}{e.Target}{e.Icon}{e.New}{e.Tip}{e.Children != null}"));

    void CloseCascade()
    {
        cascadeAsked++;
        if (cascade == null) return;
        var c = cascade; cascade = null;
        if (c == allMenu) c.HideAll(); else c.CloseAll();
        if (c.Anchor is SkinButton b) b.Selected = false;
    }

    /// The in-place list: All Programs replaces the pinned and recent programs; a folder opens below itself.
    async Task ShowInPlace()
    {
        var list = await Programs();
        inPlace.Children.Clear();
        foreach (var e in list) inPlace.Children.Add(InPlaceRow(e, 0));
        Transition(null, () => { left.Content = inPlace; ShowMode(); left.ScrollToTop(); });
    }

    Button InPlaceRow(Entry e, int depth)
    {
        bool open = false;
        Button row = null;
        row = Draggable(Row(e, options.AllProgramsIcon, click: e.Children == null ? null : Toggle), e);
        row.Margin = new Thickness(depth * 14, 0, 0, 0);
        if (e.Children == null) return row;
        async void Toggle()
        {
            int at = inPlace.Children.IndexOf(row) + 1;
            if (open)
            {
                // the folder's rows, and the rows of its open subfolders, are the deeper ones below it
                while (at < inPlace.Children.Count && inPlace.Children[at] is FrameworkElement f && f.Margin.Left > row.Margin.Left) inPlace.Children.RemoveAt(at);
                open = false; return;
            }
            open = true;
            var children = await ShellWorker.Run(e.Children);
            at = inPlace.Children.IndexOf(row) + 1;
            if (at == 0 || !open) return;
            foreach (var c in children) inPlace.Children.Insert(at++, InPlaceRow(c, depth + 1));
        }
        row.PreviewKeyDown += (_, args) => { if (args.Key == System.Windows.Input.Key.Right && !open || args.Key == System.Windows.Input.Key.Left && open) { args.Handled = true; Toggle(); } };
        return row;
    }

    void ShowHome()
    {
        CloseCascade();
        if (left.Content != home) Transition(null, () => { left.Content = home; ShowMode(); });
        HideJump();
    }

    void PowerMenu(Button from)
    {
        // SAB-20: as StartAllBack's, the menu opens right of the arrow, its bottom level with the button's
        var menu = new ContextMenu
        {
            PlacementTarget = from, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (popup, target, _) => [new CustomPopupPlacement(new Point(target.Width, target.Height - popup.Height), PopupPrimaryAxis.Horizontal)],
        };
        ThemeMenu(menu, skin);
        menu.Closed += (_, _) => Rest();
        foreach (var (name, glyph, run) in StartMenuPower.Menu(StartMenuPower.Button(options.PowerAction).Name))
        {
            if (name == null) { if (menu.Items.Count > 0 && menu.Items[menu.Items.Count - 1] is not Separator) menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = name, Icon = glyph == null ? null : MenuIcons.GlyphIcon(glyph) };
            AutomationProperties.SetName(item, name);
            item.Click += (_, _) => { Dismiss(false); run(); };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0 && menu.Items[menu.Items.Count - 1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
        menu.IsOpen = true;
    }

    // ---- jump lists ----

    async void ShowJump(Entry e, Button row, bool focus)
    {
        if (jumpOwner == e) { if (focus) FirstRow(jump)?.Focus(); return; }
        CloseCascade();
        jumpOwner = e; jumpRow = row;
        var o = options;
        // the warm-up's list shows at once; read again, it replaces that one only if it changed
        jumpCache.TryGetValue(e, out var shown);
        if (shown != null) ShowJumpList(shown, focus);
        // SAB-16: the list shown is always this program's; another program's is not left showing while this one is read
        else if (right.Content == jump) jump.Children.Clear();
        List<StartMenuShell.JumpCategory> categories;
        try { categories = await ShellWorker.Run(() => StartMenuShell.JumpList(e.Owner, e.Target, o.JumpListItems, o.TrackDocuments)); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { categories = shown ?? new List<StartMenuShell.JumpCategory>(); }
        if (jumpOwner != e) return;
        jumpCache[e] = categories;
        if (shown == null || JumpText(shown) != JumpText(categories)) ShowJumpList(categories, focus && shown == null);
    }

    static string JumpText(List<StartMenuShell.JumpCategory> list) =>
        string.Join("\n", list.Select(c => c.Name + "\t" + string.Join("\t", c.Items.Select(i => i.Name + "|" + i.Target + "|" + i.Arguments))));

    /// StartAllBack's jump list view: the right column holds the list in 22-pixel rows under plain headings, the menu
    /// 49 pixels wider and the picture, centred over the wider column, showing the program's icon (SAB-12).
    void ShowJumpList(List<StartMenuShell.JumpCategory> categories, bool focus)
    {
        jump.Children.Clear();
        categories = FitJumpList(categories);
        foreach (var c in categories)
        {
            jump.Children.Add(Header(c.Name, rightColumn: true));
            foreach (var item in c.Items) { var r = Row(item, 16, area: SkinButton.Area.RightItem); r.Height = 22; jump.Children.Add(r); }
        }
        if (categories.Count == 0) jump.Children.Add(new TextBlock { Text = "Nothing here yet.", Margin = new Thickness(8), Foreground = skin.RightText });
        if (right.Content != jump) Transition(1, () => { right.Content = jump; right.ScrollToTop(); });
        else right.ScrollToTop();
        if (pictureFor == null) RestorePicture();
        // from the keyboard (Right), into the list once it is there
        if (focus) Dispatcher.BeginInvoke(() => FirstRow(jump)?.Focus(), DispatcherPriority.Loaded);
    }

    /// SAB-16 (owner 2026-12-01: "When I click in the explorer jump list, everything gets glitched"): as Windows 7's,
    /// a jump list takes the right column's height and never makes the menu taller: what does not fit is left out from
    /// the end, Frequent and Recent before the pinned items and Tasks.
    List<StartMenuShell.JumpCategory> FitJumpList(List<StartMenuShell.JumpCategory> categories)
    {
        double room = (double.IsNaN(Height) ? skin.MinHeight : Height) - skin.BottomVisible - right.Margin.Top - right.Margin.Bottom;
        var heading = Header("Frequent", rightColumn: true);
        heading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var fitted = categories.Select(c => (c.Name, Items: c.Items.ToList())).ToList();
        double Need() => fitted.Where(c => c.Items.Count > 0).Sum(c => heading.DesiredSize.Height + 22 * c.Items.Count);
        while (Need() > room)
        {
            var with = fitted.Where(c => c.Items.Count > 0).ToList();
            if (with.Count == 0) break;
            var from = with.LastOrDefault(c => c.Name is not ("Pinned" or "Tasks")).Items ?? with.LastOrDefault(c => c.Name != "Tasks").Items ?? with[^1].Items;
            from.RemoveAt(from.Count - 1);
        }
        return fitted.Where(c => c.Items.Count > 0).Select(c => new StartMenuShell.JumpCategory(c.Name, c.Items)).ToList();
    }

    void HideJump()
    {
        if (jumpOwner == null) return;
        jumpOwner = null; jumpRow = null;
        if (right.Content == jump) Transition(0, () => right.Content = places);
        if (pictureFor == null) picture.ShowIcon(null);
    }

    // ---- search (SAB-03) ----

    static readonly TimeSpan FilesDelay = TimeSpan.FromMilliseconds(500);

    async void Search()
    {
        searching?.Cancel();
        HideJump(); CloseCascade(); Notice(null);
        string text = search.Text;
        if (text.Trim().Length == 0) { ShowHome(); return; }
        var cancel = searching = new CancellationTokenSource();
        var token = cancel.Token;
        // the results pane slides in at the first key: programs and settings already read are searched at once while a
        // newer read runs; only the first search after Pathweft starts waits for them, with "Searching…" showing
        if (left.Content != results) Transition(null, () => { results.Children.Clear(); left.Content = results; ShowMode(); });
        else results.Children.Clear();
        var load = StartMenuSearch.Load(options);
        if (!StartMenuSearch.Ready)
        {
            results.Children.Add(new TextBlock { Text = "Searching…", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.Muted });
            await load;
            if (token.IsCancellationRequested) return;
            results.Children.Clear();
        }
        int shown = 0;
        var o = options;
        if (o.SearchPrograms)
            foreach (var g in new[] { StartMenuSearch.Programs(text), StartMenuSearch.Settings(text) })
                if (g is { Total: > 0 }) shown += AddGroup(g);
        // files not searched (Windows' "Don't search" for other files): programs and settings only
        if (o.SearchFiles == 0)
        {
            if (shown == 0) results.Children.Add(new TextBlock { Text = "No items match your search.", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.LeftText });
            SelectFirst();
            return;
        }
        var pending = new TextBlock { Text = "Searching files and folders…", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.Muted };
        results.Children.Add(pending);
        SelectFirst();
        // SEARCH-13 (owner 2026-12-02: "Can you not white half a second at least before sending the first connection?"):
        // programs and settings show at once; the index is asked once typing has paused for FilesDelay
        try { await Task.Delay(FilesDelay, token); }
        catch (OperationCanceledException) { return; }
        List<StartMenuSearch.Group> files; string problem = null;
        try { files = await StartMenuSearch.FilesAsync(text, o.SearchFiles == 2, match, token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { files = null; problem = ex.Message; }
        if (token.IsCancellationRequested) return;
        int at = results.Children.IndexOf(pending);
        results.Children.Remove(pending);
        if (files == null)
        {
            var t = new TextBlock { Text = "Files and folders were not searched: " + (problem ?? "the Pathweft index is not answering."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 8, 6), Foreground = skin.Muted };
            results.Children.Insert(at, t);
            if (shown == 0) results.Children.Insert(at, new TextBlock { Text = "No programs or settings match your search.", Margin = new Thickness(8, 6, 8, 0), Foreground = skin.LeftText });
            SelectFirst();
            return;
        }
        var groupPanel = new StackPanel();
        foreach (var g in files) shown += AddGroup(g, groupPanel);
        results.Children.Insert(at, groupPanel);
        if (shown == 0) results.Children.Insert(at, new TextBlock { Text = "No items match your search.", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.LeftText });
        SelectFirst();
    }

    int AddGroup(StartMenuSearch.Group g, Panel to = null)
    {
        to ??= results;
        // StartAllBack heads each group with its name alone, in larger type
        to.Children.Add(Header(g.Name));
        var rows = new StackPanel();
        to.Children.Add(rows);
        var shown = AddResults(g.Items.Take(StartMenuSearch.PerGroup), rows);
        // SAB-09: a file group's further results, a page at a time, under its rows
        if (g.Words != null && g.Remaining > 0) to.Children.Add(MoreRow(g, rows));
        if (g.Notice != null) to.Children.Add(new TextBlock { Text = g.Notice, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(9, 0, 8, 4), FontSize = 11, Foreground = skin.Muted });
        return shown.Count;
    }

    List<Button> AddResults(IEnumerable<Entry> items, Panel to)
    {
        var added = new List<Button>();
        foreach (var e in items)
        {
            var row = Row(e, options.SearchIcon, area: SkinButton.Area.Result);
            // StartAllBack's result rows: a 24-pixel highlight (more for large icons), indented under the heading
            row.Height = Math.Max(24, options.SearchIcon + 8); row.Margin = new Thickness(9, 2, 0, 2); row.Padding = new Thickness(4, 0, 0, 0);
            if (row.Content is DockPanel dock && dock.Children.OfType<TextBlock>().LastOrDefault() is { } name)
            {
                // a found file or folder shows the folder it is in under its name, on every row at once, so results
                // with the same name tell themselves apart without hovering each one
                if (e.Kind is EntryKind.Document or EntryKind.Folder && Path.GetDirectoryName(e.Target?.TrimEnd('\\')) is { Length: > 0 } parent)
                {
                    int at = dock.Children.IndexOf(name); dock.Children.Remove(name);
                    var where = new TextBlock { FontSize = 11, Foreground = skin.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
                    FitPath(where, parent);
                    var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    lines.Children.Add(name); lines.Children.Add(where);
                    dock.Children.Insert(at, lines);
                    row.Height = Math.Max(36, options.SearchIcon + 8);
                }
                // the result under the pointer has its name underlined
                row.MouseEnter += (_, _) => name.TextDecorations = TextDecorations.Underline;
                row.MouseLeave += (_, _) => name.TextDecorations = null;
                // SAB-09: a file's size and a file or folder's date, at the row's right as in Pathweft's search
                if (e.Size != null || e.Modified != null)
                {
                    var details = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
                    details.Children.Add(new TextBlock { Text = e.Size is long size ? MainWindow.Fmt(size) : "", Width = 66, TextAlignment = TextAlignment.Right, FontSize = 11, Foreground = skin.Muted });
                    details.Children.Add(new TextBlock { Text = e.Modified?.ToString("yyyy-MM-dd  HH:mm") ?? "", Width = 104, Margin = new Thickness(10, 0, 0, 0), FontSize = 11, Foreground = skin.Muted });
                    DockPanel.SetDock(details, Dock.Right); dock.Children.Insert(0, details);
                }
            }
            to.Children.Add(row); added.Add(row);
        }
        return added;
    }

    /// Shows a folder path in the width it has: whole when it fits, else its drive and its last folders with "…" between,
    /// as Windows shortens a path, so the folders that tell results apart stay visible.
    static void FitPath(TextBlock t, string full)
    {
        t.Text = full; t.ToolTip = full;
        t.SizeChanged += (_, _) =>
        {
            double width = t.ActualWidth; if (width <= 0) return;
            var face = new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch);
            double dip = VisualTreeHelper.GetDpi(t).PixelsPerDip;
            bool Fits(string s) => new FormattedText(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, t.FontSize, Brushes.Black, dip).WidthIncludingTrailingWhitespace <= width;
            string shown = full;
            // the root stays whole: a drive (C:\) or a network share (\\server\share\)
            string root = Path.GetPathRoot(full) ?? "";
            var parts = full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (int skip = 1; !Fits(shown) && skip < parts.Length; skip++)
                shown = root.TrimEnd('\\') + "\\…\\" + string.Join("\\", parts[skip..]);
            if (t.Text != shown) t.Text = shown;
        };
    }

    /// "More results": the group's next page from the index, added under its rows; the row goes when none are left.
    Button MoreRow(StartMenuSearch.Group g, StackPanel rows)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = skin.Muted };
        var more = new SkinButton(SkinButton.Area.Result, skin) { Content = text, Height = 22, Margin = new Thickness(9, 0, 0, 2), Padding = new Thickness(options.SearchIcon + 12, 0, 0, 0) };
        var page = g; bool reading = false;
        void Label() { text.Text = $"More {g.Name.ToLowerInvariant()} ({page.Remaining:N0})"; AutomationProperties.SetName(more, text.Text); }
        Label();
        more.Click += async (_, _) =>
        {
            if (reading) return;
            var token = searching?.Token ?? CancellationToken.None;
            bool focused = more.IsKeyboardFocused;
            reading = true; text.Text = "Reading more…";
            StartMenuSearch.Group next;
            try { next = await StartMenuSearch.GroupAsync(g.Name, g.Words, g.Filter, page.Asked, StartMenuSearch.Page, token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { next = null; }
            reading = false;
            if (token.IsCancellationRequested) return;
            if (next == null) { Label(); Notice("More results were not read: the Pathweft index is not answering."); return; }
            page = next;
            var added = AddResults(next.Items, rows);
            if (next.Remaining == 0 && more.Parent is Panel holder) holder.Children.Remove(more); else Label();
            if (focused && added.Count > 0) added[0].Focus();
            else if (focused && more.Parent == null) LastRow(rows)?.Focus();
        };
        return more;
    }

    void Notice(string text)
    {
        notice.Text = text ?? "";
        notice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    internal async void Launch(Entry e)
    {
        if (e.Kind == EntryKind.Command && e.Invoke == null) return;
        if (e.Kind == EntryKind.Command) { e.Invoke(); return; }
        if (e.Children != null && e.Target == null) return;
        string problem = await StartMenuShell.Open(e);
        if (problem == null) Dismiss(false); else Notice(problem);
    }

    // ---- keyboard ----

    void Key(object sender, KeyEventArgs e)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        // an open cascading menu takes the keys; Left or Escape in the outermost closes it, back on its row
        if (cascade != null)
        {
            if (cascade.Press(e.Key)) { e.Handled = true; return; }
            if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                var anchor = cascade.Anchor;
                CloseCascade();
                anchor.Focus();
                return;
            }
        }
        switch (e.Key)
        {
            case System.Windows.Input.Key.Escape:
                e.Handled = true;
                if (search.Text.Length > 0) { search.Text = ""; search.Focus(); }
                else if (jumpOwner != null) { var row = jumpRow; HideJump(); row?.Focus(); }
                else if (left.Content != home) { ShowHome(); search.Focus(); }
                else Dismiss(true);
                break;
            // SAB-09: Space on a file or folder the search found shows it in Pathweft's preview (Space again closes it)
            case System.Windows.Input.Key.Space when Searching && focused is Button { Tag: Entry { Kind: EntryKind.Document or EntryKind.Folder } found } && IsIn(focused, results)
                && Path.IsPathFullyQualified(found.Target ?? ""):
                e.Handled = true;
                Dismiss(false);
                StartMenuShell.Route(MainWindow.PreviewRequest + found.Target);
                break;
            // SAB-09: the match toggles from the keyboard, Alt and the letter their tooltips name
            case System.Windows.Input.Key.System when Keyboard.Modifiers == ModifierKeys.Alt && matchBar.IsVisible
                && e.SystemKey is System.Windows.Input.Key.C or System.Windows.Input.Key.W or System.Windows.Input.Key.P or System.Windows.Input.Key.R:
                e.Handled = true;
                ToggleMatch(e.SystemKey switch { System.Windows.Input.Key.C => SearchMatchOptions.Case, System.Windows.Input.Key.W => SearchMatchOptions.WholeWord,
                    System.Windows.Input.Key.P => SearchMatchOptions.Path, _ => SearchMatchOptions.Regex });
                break;
            case System.Windows.Input.Key.Enter when search.IsKeyboardFocusWithin:
                e.Handled = true;
                if (FirstRow(left.Content as Panel) is { } first) first.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                break;
            case System.Windows.Input.Key.Down when search.IsKeyboardFocusWithin:
                e.Handled = true; FirstRow(left.Content as Panel)?.Focus();
                break;
            case System.Windows.Input.Key.Up when search.IsKeyboardFocusWithin:
                e.Handled = true; LastRow(left.Content as Panel)?.Focus();
                break;
            case System.Windows.Input.Key.Right when focused is Button { Tag: Entry entry } row && withJumpList.Contains(entry):
                e.Handled = true; ShowJump(entry, row, true);
                break;
            case System.Windows.Input.Key.Right when focused is Button { Tag: Entry entry } row && entry.Children != null && !IsInLeft(row):
                e.Handled = true; OpenSubmenu(entry, row, true);
                break;
            case System.Windows.Input.Key.Right when focused == allPrograms && options.Flyout && !Searching:
                e.Handled = true; OpenFlyout(true);
                break;
            case System.Windows.Input.Key.Left when jumpOwner != null && focused != null && IsIn(focused, jump):
                e.Handled = true; var owner = jumpRow; HideJump(); owner?.Focus();
                break;
            case System.Windows.Input.Key.Down or System.Windows.Input.Key.Up when focused is Button:
                e.Handled = true;
                (focused as UIElement)?.MoveFocus(new TraversalRequest(e.Key == System.Windows.Input.Key.Down ? FocusNavigationDirection.Down : FocusNavigationDirection.Up));
                break;
        }
    }

    static bool IsIn(DependencyObject d, DependencyObject panel) { for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d == panel) return true; return false; }
    static Button FirstRow(Panel p) => p == null ? null : Rows(p).FirstOrDefault();
    static Button LastRow(Panel p) => p == null ? null : Rows(p).LastOrDefault();
    static IEnumerable<Button> Rows(Panel p)
    {
        foreach (var child in p.Children)
            if (child is Button b) yield return b;
            else if (child is Panel inner) foreach (var x in Rows(inner)) yield return x;
    }

    // ---- opening and placing (S6a) ----

    internal void Toggle(StartMenuHost.Trigger trigger, StartMenuHost.Orb orb)
    {
        // Ctrl+Alt+Space on the open menu goes to its search box rather than closing it (SAB-09)
        if (IsVisible && fade >= 0 && trigger == StartMenuHost.Trigger.Search) { BringToFront(handle); search.Focus(); Keyboard.Focus(search); search.SelectAll(); return; }
        if (IsVisible && fade >= 0) { Dismiss(trigger != StartMenuHost.Trigger.Orb); return; }
        // SAB-16 (owner 2026-12-01: "for a second everything loaded empty"): the first opening after the helper starts
        // waits for the lists and their icons rather than showing an empty menu; pressed again meanwhile, it stays closed
        if (!listed.Task.IsCompleted)
        {
            bool first = waiting == null;
            waiting = first ? (trigger, orb) : null;
            if (first) OpenWhenListed();
            return;
        }
        // opened again while it fades out: the fade turns round from the alpha it reached (the window stays layered and
        // shown; fade stays non-zero until StartFade so WPF keeps the layered style)
        double from = 0;
        if (fade < 0 && Animated()) { from = FadeAlpha(); CompositionTarget.Rendering -= FadeFrame; }
        else if (fade < 0) EndFade();
        openedBy = trigger; openedAt = orb;
        previous = GetForegroundWindow();
        search.Text = "";
        Notice(null); ShowHome();
        Place(orb);
        Rest(); // before Show: showing reports the row under the pointer as entered
        if (Animated()) StartFade(1, from);
        Show();
        PlacePicture();
        BringToFront(handle);
        search.Focus();
        Keyboard.Focus(search);
        StartMenuHost.WriteState();
        _ = Refresh();
    }

    readonly TaskCompletionSource listed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    (StartMenuHost.Trigger Trigger, StartMenuHost.Orb Orb)? waiting;
    async void OpenWhenListed()
    {
        await listed.Task;
        if (waiting is { } w) { waiting = null; Toggle(w.Trigger, w.Orb); }
    }

    /// SAB-13 (owner 2026-11-30: "it doesn't know when to autodismiss it, clicking outside still leaves it focused"): a
    /// press outside the Start menu, its cascading menus, picture, context menus and tooltips closes them all, as a press
    /// outside Windows' menu does, whether or not the menu still has the foreground (the mouse hook reports every press).
    internal void PressedAt(int x, int y)
    {
        if (!IsVisible) return;
        var root = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2); // GA_ROOT
        for (var w = root; w != IntPtr.Zero; w = GetWindow(w, 4)) if (w == handle) return; // the menu and the windows it owns
        if (root != IntPtr.Zero && HwndSource.FromHwnd(root)?.RootVisual is { } visual && visual is not Window) return; // its popups
        Dismiss(false);
    }

    /// Esc and the Win key give the foreground back to the window that had it, as Windows' menu does; a click elsewhere
    /// has already moved it.
    void Dismiss(bool restore)
    {
        if (!IsVisible || fade < 0) return;
        hover.Stop();
        searching?.Cancel();
        CloseCascade();
        if (handle != IntPtr.Zero && Animated()) StartFade(-1, fade > 0 ? FadeAlpha() : 1); // hidden when the fade ends
        else CloseNow();
        if (restore && previous != IntPtr.Zero && IsWindow(previous)) SetForegroundWindow(previous);
        previous = IntPtr.Zero;

        void CloseNow() { Hide(); picture.Hide(); HideJump(); pictureFor = null; picture.ShowIcon(null); }
    }

    // ---- fading in and out (S91) ----

    /// SAB-15 (found by the S90 analysis of StartAllBack): as StartAllBack's, the whole menu, glass included, fades in
    /// over 135 ms when it opens and out over 105 ms when it closes, linearly, the user picture with it; frames follow
    /// the display's refresh, under the same conditions as SAB-14 (Animated). StartAllBack sets its menu window's alpha
    /// (SetLayeredWindowAttributes); so does this, the window layered only while it fades, so that otherwise it stays the
    /// ordinary window DWM rounds and edges. A closing fade lets clicks through and leaves the menu closed (IsOpen) at
    /// once; a fade turned round continues from the alpha it had reached.
    int fade; // 1 fading in, -1 fading out, 0 none
    double fadeFrom;
    readonly System.Diagnostics.Stopwatch fadeClock = new();
    const double FadeInMs = 135, FadeOutMs = 105;

    void StartFade(int direction, double from)
    {
        fade = direction; fadeFrom = from;
        SetWindowLong(handle, -20, (GetWindowLong(handle, -20) & ~0x20) | 0x80000 | (direction < 0 ? 0x20 : 0)); // layered; transparent to clicks when closing
        Alpha(from);
        InvalidateRect(handle, IntPtr.Zero, true); // WPF draws into the layered surface
        fadeClock.Restart();
        CompositionTarget.Rendering -= FadeFrame;
        CompositionTarget.Rendering += FadeFrame;
    }

    double FadeAlpha()
    {
        double ms = fadeClock.Elapsed.TotalMilliseconds;
        return fade > 0 ? Math.Min(1, fadeFrom + ms / FadeInMs) : Math.Max(0, fadeFrom - ms / FadeOutMs);
    }

    void Alpha(double a)
    {
        SetLayeredWindowAttributes(handle, 0, (byte)Math.Round(a * 255), 2); // LWA_ALPHA
        picture.Opacity = a;
    }

    void FadeFrame(object sender, EventArgs e)
    {
        double a = FadeAlpha();
        Alpha(a);
        if (fade > 0 ? a >= 1 : a <= 0) EndFade();
    }

    void EndFade()
    {
        if (fade == 0) return;
        CompositionTarget.Rendering -= FadeFrame;
        bool closing = fade < 0;
        if (closing) { Hide(); picture.Hide(); }
        fade = 0;
        // an ordinary window again, drawn again by WPF
        SetWindowLong(handle, -20, GetWindowLong(handle, -20) & ~(0x80000 | 0x20));
        InvalidateRect(handle, IntPtr.Zero, true);
        picture.Opacity = 1;
        if (closing) { HideJump(); pictureFor = null; picture.ShowIcon(null); }
    }

    /// Device pixels on the orb's monitor: first onto that monitor so a DPI change rescales the window, then its corner
    /// against the orb on the taskbar's side, kept inside the monitor's work area.
    void Place(StartMenuHost.Orb orb, bool onMonitor = false)
    {
        Fit();
        var area = WorkArea(orb);
        if (!onMonitor) SetWindowPos(handle, IntPtr.Zero, area.Left, area.Top, 0, 0, 0x0001 | 0x0004 | 0x0010); // no size, no z-order, no activate
        GetWindowRect(handle, out var now);
        // never taller or wider than the space beside the taskbar, so it never covers the orb that closes it
        int w = Math.Min(now.Right - now.Left, area.Right - area.Left), h = Math.Min(now.Bottom - now.Top, area.Bottom - area.Top);
        int x, y;
        if (orb == null) { x = area.Left; y = area.Bottom - h; }
        else
        {
            var bar = orb.Taskbar; var b = orb.Rect;
            bool vertical = bar.Bottom - bar.Top > bar.Right - bar.Left;
            // StartAllBack's Default floats a little in from the screen's edge along the taskbar
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int gap = (int)Math.Round(skin.EdgeGap * scale);
            // SAB-22 (owner 2026-12-02: "the start menu is not that centered"): with the taskbar's icons centred (the orb
            // well in from the taskbar's start), StartAllBack centres the menu on the monitor; the jump list's widening
            // then grows it to the right from there, as it does from the orb
            if (!vertical && b.Left - bar.Left > (bar.Right - bar.Left) / 4)
                x = (area.Left + area.Right) / 2 - (w - (int)Math.Round(skin.JumpWiden * widened * scale)) / 2;
            else x = b.Left + gap;
            // ... and above a bottom taskbar by the same gap (measured beside StartAllBack in the guest, S112)
            if (!vertical && bar.Top > area.Top) y = bar.Top - h - gap;                      // bottom
            else if (!vertical) y = bar.Bottom;                                               // top
            else if (bar.Left > area.Left) { x = bar.Left - w; y = b.Top + gap; }            // right
            else { x = bar.Right; y = b.Top + gap; }                                         // left
        }
        x = Math.Max(area.Left, Math.Min(x, area.Right - w));
        y = Math.Max(area.Top, Math.Min(y, area.Bottom - h));
        SetWindowPos(handle, (IntPtr)(-1), x, y, w, h, 0x0010); // topmost, no activate
    }

    /// The user picture above the panel, centred on the right column and rising above the panel's top edge by the
    /// style's amount; shown with the menu, over it.
    void PlacePicture()
    {
        if (!IsVisible || !options.UserPicture || handle == IntPtr.Zero) { picture.Hide(); return; }
        GetWindowRect(handle, out var menu);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int size = (int)Math.Round(skin.PictureFrame * scale);
        double centre = skin.PictureCentre + skin.JumpWiden / 2 * widened;
        int x = menu.Left + (int)Math.Round((centre - skin.PictureFrame / 2) * scale), y = menu.Top - (int)Math.Round(skin.PictureRise * scale);
        if (!picture.IsVisible) picture.Show();
        var h = new WindowInteropHelper(picture).Handle;
        SetWindowPos(h, (IntPtr)(-1), x, y, size, size, 0x0010); // topmost, no activate
    }

    /// The rows just read need another size than the menu was opened with (its first opening, a new recent program,
    /// another style): placed again, so the program list never scrolls while StartAllBack's would not.
    void Refit()
    {
        if (!IsVisible || handle == IntPtr.Zero) return;
        if (Width == MenuWidth && (left.Content != home || right.Content != places || Math.Abs(Height - Math.Max(skin.MinHeight, NaturalHeight())) < 0.5)) return;
        Place(openedAt);
        PlacePicture();
    }

    /// The menu's width: the style's, wider while a jump list fills the right column, as StartAllBack's.
    double MenuWidth => skin.Width + skin.JumpWiden * widened;

    /// SAB-14 (owner 2026-11-30: "the panels in StartAllBack transition between narrow and wide views, Pathweft just
    /// changes the value without any transtion animation"): as StartAllBack's, a change of view (a jump list, search,
    /// the in-place All Programs) fades the old view out over the new one for 202 ms, linearly, while the menu widens
    /// or narrows to the new width from its anchored edge, the user picture sliding with the right column. Frames
    /// follow the display's refresh. Only with Windows' taskbar and client-area animations on and high contrast off;
    /// otherwise the view changes at once. Changes made in the same frame share one transition; a change during one
    /// starts from where it stands. widenTo: 1 wide, 0 narrow, null unchanged.
    void Transition(double? widenTo, Action change)
    {
        if (!IsVisible || handle == IntPtr.Zero || !Animated())
        {
            if (transitioning) EndTransition();
            change();
            if (widenTo is { } to && to != widened) { widened = to; if (IsVisible) { Place(openedAt); PlacePicture(); } }
            return;
        }
        if (!transitioning || transitionDrawn)
        {
            // the picture of the view as it stands, mid-transition included
            var dpi = VisualTreeHelper.GetDpi(root);
            var shot = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY)),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            shot.Render(root);
            fading.Source = shot; fading.Opacity = 1; fading.Visibility = Visibility.Visible;
            widenedFrom = widened;
            if (!transitioning) widenedTo = widened;
            transitionClock.Restart(); transitionDrawn = false;
            if (!transitioning) { transitioning = true; CompositionTarget.Rendering += TransitionFrame; }
        }
        if (widenTo is { } target) widenedTo = target;
        change();
    }

    static bool Animated()
    {
        if (SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation) return false;
        using var advanced = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        return advanced?.GetValue("TaskbarAnimations") is not int on || on != 0;
    }

    void TransitionFrame(object sender, EventArgs e)
    {
        if (!IsVisible) { EndTransition(); return; }
        transitionDrawn = true;
        // StartAllBack's step: (elapsed * 250 / 202 + 5) / 255, straight in time
        double a = Math.Min(1, (transitionClock.Elapsed.TotalMilliseconds * 250 / 202 + 5) / 255);
        fading.Opacity = 1 - a;
        if (widenedFrom != widenedTo)
        {
            widened = widenedFrom + (widenedTo - widenedFrom) * a;
            Place(openedAt, onMonitor: true); PlacePicture();
        }
        if (a >= 1) EndTransition();
    }

    void EndTransition()
    {
        CompositionTarget.Rendering -= TransitionFrame;
        transitioning = false;
        fading.Visibility = Visibility.Collapsed; fading.Source = null;
        if (widened != widenedTo) { widened = widenedTo; if (IsVisible) { Place(openedAt); PlacePicture(); } }
    }

    /// As tall as the pinned and recent programs need, never less than Windows 7's menu. SAB-18 (owner 2026-12-01:
    /// "you need to try to avoid all these resizing"): the height is the home view's; a jump list, search or the
    /// in-place All Programs takes that height and never makes the menu shorter or taller.
    void Fit()
    {
        Width = MenuWidth;
        double natural = NaturalHeight();
        if (left.Content == home && right.Content == places || homeHeight == 0)
            homeHeight = Math.Max(skin.MinHeight, natural);
        Height = homeHeight;
    }

    /// The panel's height for its contents, measured without a height limit. SAB-19 (owner 2026-12-02: "the all
    /// programs button increases in size by close to 20% after loading"): WPF arranges a grid with the measurement it
    /// last had, and a grid measured without a height limit gives the menu's spare height to the All Programs row (43.5
    /// instead of 28 after the programs were read); the panel is measured again in the window's height at the next
    /// layout pass.
    double NaturalHeight()
    {
        panel.Measure(new Size(MenuWidth, double.PositiveInfinity));
        double height = panel.DesiredSize.Height;
        root.InvalidateMeasure(); panel.InvalidateMeasure();
        return height;
    }

#if DEBUG
    /// S6c side-by-side check: the menu as the current settings make it, rendered to a PNG without being shown.
    internal async Task<int> RenderForVerification(string png)
    {
        handle = new WindowInteropHelper(this).EnsureHandle();
        await Refresh();
        Fit();
        var root = (FrameworkElement)Content;
        void Layout() { root.Measure(new Size(Width, Height)); root.Arrange(new Rect(0, 0, Width, Height)); root.UpdateLayout(); }
        Layout();
        await Task.Delay(3000); // the icons load on the Shell thread
        Layout();
        var dpi = VisualTreeHelper.GetDpi(root);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(Width * dpi.DpiScaleX), (int)Math.Ceiling(Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(png)) encoder.Save(f);
        File.WriteAllLines(png + ".jumps.txt", pinned.Concat(recent).Select(e => e.Name + " | " + StartMenuShell.DiagnoseJumpList(e.Owner, e.Target, options.JumpListItems, options.TrackDocuments)));
        File.WriteAllText(png + ".txt", $"icon={options.ProgramIcon} power={options.PowerAction} glyphs={options.RightPaneGlyphs} picture={options.UserPicture} sort={options.SortOrder} pinned={pinned.Count} recent={recent.Count} dpi={dpi.PixelsPerInchX} jumplists={string.Join(",", pinned.Concat(recent).Where(withJumpList.Contains).Select(e => e.Name))} nojumplist={string.Join(",", pinned.Concat(recent).Where(e => !withJumpList.Contains(e)).Select(e => e.Name))}");
        return 0;
    }
#endif

    static StartMenuHost.RECT WorkArea(StartMenuHost.Orb orb)
    {
        var at = orb == null ? new POINT() : new POINT { X = (orb.Rect.Left + orb.Rect.Right) / 2, Y = (orb.Rect.Top + orb.Rect.Bottom) / 2 };
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromPoint(at, 2), ref info);
        return info.Work;
    }

    /// The hooks' input makes this process the last to have had input, which is what SetForegroundWindow asks; if
    /// Windows still refuses, one more unassigned-key tap from here, then attaching to the foreground thread.
    static void BringToFront(IntPtr h)
    {
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
        StartMenuHost.Tap(0xE8, false, 0xE8, true);
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
        uint other = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), me = GetCurrentThreadId();
        if (other == 0 || other == me) return;
        AttachThreadInput(me, other, true);
        SetForegroundWindow(h);
        AttachThreadInput(me, other, false);
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS margins);
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public StartMenuHost.RECT Monitor, Work; public uint Flags; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out StartMenuHost.RECT r);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr rect, bool erase);
}
