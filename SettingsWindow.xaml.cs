using System.Windows;

namespace FileExplorer;

public partial class SettingsWindow : Window
{
    readonly MainWindow main;

    public SettingsWindow(MainWindow owner)
    {
        InitializeComponent();
        FollowGameFiles();
        AuxiliaryWindows.Prepare(this,Root,scaleContent:false);
        Owner = main = owner;
        Width=Math.Min(SystemParameters.WorkArea.Width,860*Math.Max(1,Settings.TextScale));
        MinWidth=Math.Min(Width,700*Math.Max(1,Settings.TextScale));
        Height=Math.Min(SystemParameters.WorkArea.Height,760*Math.Max(1,Settings.TextScale));
        BuildPages();
        PreviewKeyDown += SettingsSearch_WindowKeyDown;
        _=OfferLaptop();
        _=OfferLights();
#if DEBUG
        HiddenTrialPresentation.Prepare(this);
#endif
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);
        // its cards took 130-200 ms to lay out before the first frame: the window comes up empty, they follow on the next
        ContentRendered += (_, _) => Body.Visibility = Visibility.Visible;
        ApplyTextSize();
        BuildPreviewModuleControls();
        ShowValues();
        LoadFolderRoutes();
        BuildBrowsingCards();
        Activated += (_, _) => {RefreshFolderIntegration();RefreshStorage();};
        // A double-click on a slider's handle puts it back to its default (Settings.cs), as in Frostpane: one
        // setting can be tried out and undone without a reset of them all.
        foreach (var (slider, value) in new (System.Windows.Controls.Slider, double)[]
        {
            (OpacitySlider, 70), (BgOpacitySlider, 40), (BgBlurSlider, 0), (BgBrightSlider, 0), (ValueSlider, 100), (StrengthSlider, 100),
            (ScaleSidebar, 100), (ScaleTabs, 100), (ScalePath, 100), (ScaleList, 100), (TipDelaySlider, 1500), (HashLimitSlider, 256), (HashCacheSlider, 100),
        })
            slider.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount != 2 || !OnThumb(e.OriginalSource as DependencyObject, slider)) return;
                slider.Value = value;
                e.Handled = true;
            };
        BuildSwatches();
        BuildWheel();
        AboutText.Text = $"Pathweft {typeof(App).Assembly.GetName().Version?.ToString(3)} · Darkaxt";
        OpenSettingsFolder.ToolTip = Settings.Dir;
        RefreshStorage();
        Refresh();
    }

    void RefreshStorage()
    {
        DataLocation.Text=DataFolder.Bulk;DataLocation.ToolTip=DataFolder.Bulk;
        SettingsLocation.Text="Settings: "+Settings.Dir;
        string blocker=StorageLocation.Blocker(main);
        ChangeDataLocation.IsEnabled=blocker==null;
        StorageStatus.Text=blocker??"";
        if(blocker==null&&System.IO.File.Exists(StorageLocation.ResultPath))
        {
            try{StorageStatus.Text=System.Text.Json.JsonSerializer.Deserialize<StorageLocation.Result>(System.IO.File.ReadAllText(StorageLocation.ResultPath))?.Message??"";}
            catch(Exception error)when(error is System.IO.IOException or System.Text.Json.JsonException){StorageStatus.Text="The last storage move result could not be read.";}
        }
    }
    internal void SelectStorage() => ShowPage(SettingsPage.Data);
#if DEBUG
    internal Func<string> ChooseStorageForVerification;
    internal Action<string> MoveStorageForVerification;
#endif
    void ChangeDataLocation_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            string destination;
#if DEBUG
            if(ChooseStorageForVerification!=null)destination=ChooseStorageForVerification();
            else
#endif
            {
                if(StorageLocation.Blocker(main) is { } blocker){StorageStatus.Text=blocker;return;}
                var chooser=new Microsoft.Win32.OpenFolderDialog{Title="Choose an empty folder for Pathweft data",Multiselect=false};
                if(chooser.ShowDialog(this)!=true)return;
                destination=chooser.FolderName;
            }
            if(destination==null)return;
            StorageLocation.Validate(Settings.Dir,DataFolder.Bulk,destination);
            StorageStatus.Text="Moving data and restarting…";
#if DEBUG
            if(MoveStorageForVerification!=null){MoveStorageForVerification(destination);return;}
#endif
            StorageLocation.Start(main,destination);
        }
        catch(Exception error)when(error is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){StorageStatus.Text=error.Message;}
    }

    /// Every control set from what is in use: at opening, and after a reset.
    void ShowValues()
    {
        OpacitySlider.Value = Settings.Opacity;
        BgOpacitySlider.Value = Settings.ImageOpacity;
        BgBlurSlider.Value = Settings.ImageBlur;
        BgBrightSlider.Value = Settings.ImageBrightness;
        HiddenBox.IsChecked = Settings.ShowHidden;
        ShortcutFoldersBox.IsChecked = Settings.ShortcutsWithFolders;
        VerifyBox.IsChecked = Settings.Verify;
        SafeOverwriteBox.IsChecked = Settings.SafeOverwrite;
        ParallelBox.IsChecked = Settings.ParallelCopy;
        EditorBox.IsChecked = Settings.InternalEditor;
        TemplatesFolderText.Text = Settings.NewPlusFolder is { Length: > 0 } chosenTemplates ? chosenTemplates : NewPlus.DefaultFolder;
        TemplatesFolderText.ToolTip = TemplatesFolderText.Text;
        TemplatesHideExtBox.IsChecked = Settings.NewPlusHideExtension;
        TemplatesHideDigitsBox.IsChecked = Settings.NewPlusHideDigits;
        TemplatesVariablesBox.IsChecked = Settings.NewPlusVariables;
        DefaultBox.IsEnabled = WinEBox.IsEnabled = StartMenuBox.IsEnabled = Settings.Profile == null;
        RefreshFolderIntegration();
        WinEBox.IsChecked = Settings.TakeWinE;
        try{WinEStatus.Text=Agent.IsReady&&Settings.TakeWinE?"Win+E is enabled.":Settings.TakeWinE?"Win+E is unavailable. Switch it off and on to start it.":"Win+E integration is off.";}
        catch(Exception ex)when(ex is System.IO.IOException or System.IO.InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception){WinEStatus.Text=ex.Message;}
        StartMenuBox.IsChecked = Settings.OwnStartMenu;
        try
        {
            var state=StartMenu.StartMenuHost.ReadState();
            StartMenuStatus.Text=!Settings.OwnStartMenu?"Pathweft's Start menu is off; StartAllBack's opens."
                :!Agent.IsReady||state==null?"Pathweft's Start menu is unavailable. Switch it off and on to start it."
                :!state.Hooks?"Pathweft's Start menu opens with Win and Ctrl+Esc; the Start button could not be watched, so it opens StartAllBack's."
                :state.Note??$"Pathweft's Start menu is on ({state.Orbs} Start button{(state.Orbs==1?"":"s")}).";
        }
        catch(Exception ex)when(ex is System.IO.IOException or System.IO.InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception){StartMenuStatus.Text=ex.Message;}
        TrayBox.IsChecked = Settings.CloseToTray;
        StartupBox.IsChecked = Settings.StartWithWindows; // off unless the user turns it on: nothing else writes it
        StartupStatus.Text = Settings.Profile == null && !StartupTasks.ProtectedInstall ? StartupTasks.UnprotectedLaunch : "";
        StartupStatus.Visibility = StartupStatus.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        AdminAtStartBox.IsChecked = Settings.AdminAtStart;
        ActivityBox.IsEnabled = StartupTasks.ProtectedInstall;
        ActivityBox.IsChecked = StartupTasks.RecorderRegistered != false;
        if (!StartupTasks.ProtectedInstall) ActivityStatus.Text = StartupTasks.UnprotectedRecorder;
        _ = RefreshIndex();
        ShowControlD();
        AnimationsBox.IsChecked = Settings.Animations;
        SmoothScrollBox.IsChecked = Settings.SmoothScroll;
        SinglePaneBox.IsChecked = Settings.SinglePane;
        StatsBox.IsChecked = Settings.Stats > 0;
        StatsCompactBox.IsChecked = Settings.Stats == 1;
        StatsCompactBox.IsEnabled = Settings.Stats > 0;
        ScaleSidebar.Value = Settings.SidebarScale * 100; ScaleTabs.Value = Settings.TabsScale * 100;
        ScalePath.Value = Settings.PathScale * 100; ScaleList.Value = Settings.ListScale * 100;
        foreach (var toggle in previewModuleControls) toggle.IsChecked = !Settings.DisabledPreviewModules.Contains((string)toggle.Tag);
        ItemTipsBox.IsChecked = Settings.ItemTips;
        DeleteSoundBox.IsChecked = Settings.DeleteSound;
        StrengthSlider.Value = Settings.AccentStrength * 100;
        CloseEmptyPaneBox.IsChecked = Settings.CloseEmptyPane;
        AutoscrollBox.IsChecked = Settings.Autoscroll;
        AutoscrollUpDownBox.IsChecked = !Settings.AutoscrollSideways;
        AutoscrollUpDownBox.IsEnabled = Settings.Autoscroll;
        TipDelaySlider.Value = Settings.TipDelay;
        TipDelayText.Text = $"{Settings.TipDelay / 1000.0:0.0} s";
        HashLimitSlider.Value = Settings.HashLimitMB;
        HashLimitText.Text = Megabytes(Settings.HashLimitMB);
        HashCacheSlider.Value = Settings.HashCacheMB;
        HashCacheText.Text = Megabytes(Settings.HashCacheMB);
        RefreshHashCache();
        RefreshGameFiles();
    }

    static string Megabytes(int mb) => mb >= 1024 && mb % 1024 == 0 ? $"{mb / 1024} GB" : mb >= 1024 ? $"{mb / 1024.0:0.#} GB" : $"{mb} MB";

    // HASH-04: what the cache holds now; read off the UI thread, since the first look loads it
    async void RefreshHashCache()
    {
        long used = await Task.Run(() => HashCache.Size);
        HashCacheUsed.Text = used == 0 ? "No hashes remembered" : $"{MainWindow.Fmt(used)} of hashes remembered";
        HashCacheClear.IsEnabled = used > 0;
    }

    void HashLimit_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.HashLimitMB = (int)Math.Round(e.NewValue);
        HashLimitText.Text = Megabytes(Settings.HashLimitMB);
        Settings.Save();
        main.RequeueHashes();
    }

    void HashCache_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.HashCacheMB = (int)Math.Round(e.NewValue);
        HashCacheText.Text = Megabytes(Settings.HashCacheMB);
        Settings.Save();
        Task.Run(HashCache.Trim).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshHashCache));
    }

    void HashCacheClear_Click(object s, RoutedEventArgs e)
    {
        HashCache.Clear();
        RefreshHashCache();
    }

    internal void RefreshFolderIntegration()
    {
        bool enabled=Settings.IsDefaultFileManager;
        bool recovery=System.IO.File.Exists(WindowsIntegration.RecoveryPath);
        DefaultBox.IsChecked=enabled;
        RestoreFolderHandlers.Visibility=recovery?Visibility.Visible:Visibility.Collapsed;
        FolderIntegrationStatus.Text=enabled?"Folder integration is enabled for this copy of Pathweft."
            :recovery?"Folder handlers changed outside Pathweft. Restore the prior handlers or enable integration again."
            :"Your current folder handlers are unchanged.";
    }

    // ---- Reset to defaults: five page key lists (SETTINGS-04), plus packages.* in "Reset to defaults" only ----
    // Windows, services, automations and remembered state stay as they are.
    internal static readonly string[] AppearanceKeys =
    {
        "backdrop", "opacity", "bgimage", "bgopacity", "bgblur", "bgbright", "accent", "accentstrength",
        "animations", "theme.native", "theme.mode", "theme.windowsaccent",
    };
    internal static readonly string[] LayoutKeys =
    {
        "rowpad", "textscale", "scale.sidebar", "scale.tabs", "scale.path", "scale.list",
        "singlepane", "closeemptypane", "stats",
    };
    internal static readonly string[] BrowsingKeys =
    {
        "hidden", "shortcutfolders", "smoothscroll", "autoscroll", "autoscrollx", "itemtips", "tipdelay",
        "nativemenu", "newplus.folder", "newplus.hideext", "newplus.hidedigits", "newplus.variables",
        "hashlimit", "hashcache",
    };
    internal static readonly string[] PreviewsKeys = { "internaleditor", "preview.modules.disabled", "switchkeys" };
    internal static readonly string[] TransfersKeys = { "verify", "safeoverwrite", "parallel", "deletesound" };
    internal static readonly string[] PackagesKeys = { "packages.filterpane", "packages.unknownupdates", "packages.autoupdate", "packages.disabled", "packages.sort" };
    internal static readonly string[] AllResettableKeys = AppearanceKeys.Concat(LayoutKeys).Concat(BrowsingKeys).Concat(PreviewsKeys).Concat(TransfersKeys).Concat(PackagesKeys).ToArray();
    /// Choices outside these cards retain their own controls: Windows integration,
    /// history retention in System analysis, and remembered state.
    internal static readonly string[] NotReset =
    {
        "commandline", // Settings, Automation, which a reset leaves as it is (MOVE-04)
        "wine", "startmenu", "tray", "adminatstart", "preview", "previewwidth", "pipwidth", "pipheight", "lastseen", "recent", "destinations", "sidebar", "sidebarorder", "sidebarcollapsed", "split", "maximized", "window", "quicklist",
        "performance.cards.order", "performance.cards.hidden", // the Performance page's cards as arranged there (OSD-04)
        "performance.days", "crcfolders", "crcarchives", "hashlower", // chosen from a Details column header, like the other remembered view state
        "copydetails", // Copy…'s last choices
        "compress", // Compress…'s last choices, remembered as 7-Zip's Add to archive does
        "ambient.map", // the light map's remembered view: what is shown, colours, grid and its steps (AMB-40)
        "terminal.height", // the terminal panel's remembered height, like the preview width
        "downloads.detailsheight", // the downloads list's details pane, likewise (DL-23)
        "previewloop", // the media preview's Loop button, remembered like the preview width
        "networkappspanel", "networkmaplive", // the Traffic Monitor's apps panel and the map's Live Connections switch, remembered view state (NET-63, NET-64)
        "imageresize", "renameoptions", // Resize images' and Rename all's last choices, remembered as PowerToys does
        "wu.source", "wu.superseded", "wu.manual", "wu.folder", // Windows Update's page choices: source, superseded, manual download and its folder (WU-02, WU-09)
        "controld", "controld.endpoint", "controld.days", // Control D in Settings > Services, kept like the network monitor's own settings (CTRLD-01)
    };

    void ResetAll_Click(object s, RoutedEventArgs e) =>
        Reset(AllResettableKeys, "Reset every setting to its default?",
              "Appearance, Layout, Browsing, Previews and Transfers go back to how Pathweft comes. Windows, services, automations and remembered state stay.");

    void ResetSection_Click(object s, RoutedEventArgs e)
    {
        var (keys, page) = s == ResetAppearance ? (AppearanceKeys, "Appearance")
            : s == ResetLayout ? (LayoutKeys, "Layout")
            : s == ResetBrowsing ? (BrowsingKeys, "Browsing")
            : s == ResetPreviews ? (PreviewsKeys, "Previews")
            : (TransfersKeys, "Transfers");
        Reset(keys, $"Reset {page} to its defaults?", $"Only the settings on {page} change.");
    }

    void Reset(IEnumerable<string> keys, string question, string detail)
    {
        if (PromptDialog.Choose(this, question, detail, "Reset", "Cancel") != 0) return;
        bool onePane = Settings.SinglePane;
        string switchKeys = Settings.SwitchKeyFile;
        Settings.Reset(keys);
        if (Settings.SwitchKeyFile != switchKeys) SwitchKeysChanged();
        // one pane or two goes through the main window, which keeps the split and moves the keyboard
        if (Settings.SinglePane != onePane) { var want = Settings.SinglePane; Settings.SinglePane = onePane; main.SetSinglePane(want); }
        Settings.Save();
        main.ApplyAppearance();
        main.ApplyStats();
        main.ApplyCloseEmptyPane();
        main.RefreshPanes(); // hidden files
        main.ResortPanes(); // shortcuts with the folders
        main.RefreshPreviewModules();
        MainWindow.SetBackdrop(this);
        loading = true; // the controls take the defaults without each one saving and repainting again
        ShowValues();
        loading = false;
        Refresh();
    }

    bool loading;

    /// Whether a press landed on the slider's handle rather than on its track.
    static bool OnThumb(DependencyObject hit, System.Windows.Controls.Slider slider)
    {
        for (var d = hit; d != null && d != slider; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Primitives.Thumb) return true;
        return false;
    }

    static void Open(string url) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    // Protagonist Labs blue first, then the colours the app already uses for file kinds and recency.
    static readonly (string Hex, string Name)[] Palette =
    {
        ("#4C8DFF", "Blue"), ("#3DDCC8", "Teal"), ("#34D399", "Green"), ("#FFD23F", "Yellow"),
        ("#FB923C", "Orange"), ("#F87171", "Red"), ("#F472B6", "Pink"), ("#A78BFA", "Purple")
    };

    void BuildSwatches()
    {
        var template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Button));
        var grid = new FrameworkElementFactory(typeof(System.Windows.Controls.Grid));
        var ring = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
        ring.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(11));
        ring.SetValue(System.Windows.Controls.Border.BackgroundProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BackgroundProperty));
        ring.SetValue(System.Windows.Controls.Border.BorderBrushProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
        ring.SetValue(System.Windows.Controls.Border.BorderThicknessProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderThicknessProperty));
        var focusRing = new FrameworkElementFactory(typeof(System.Windows.Controls.Border)) { Name = "FocusRing" };
        focusRing.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(12));
        focusRing.SetValue(FrameworkElement.MarginProperty, new Thickness(-2));
        focusRing.SetValue(System.Windows.Controls.Border.BorderThicknessProperty, new Thickness(1.5));
        focusRing.SetValue(System.Windows.Controls.Border.BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
        focusRing.SetValue(UIElement.IsHitTestVisibleProperty, false);
        grid.AppendChild(ring);
        grid.AppendChild(focusRing);
        template.VisualTree = grid;
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(System.Windows.Controls.Border.BorderBrushProperty, new DynamicResourceExtension("Palette.E8EEF6"), "FocusRing"));
        template.Triggers.Add(focus);
        foreach (var (hex, name) in Palette)
        {
            var colour = hex;
            var dot = new System.Windows.Controls.Button
            {
                Width = 22, Height = 22, Margin = new(0, 0, 6, 0), Cursor = System.Windows.Input.Cursors.Hand,
                Background = MainWindow.Hex(hex), BorderThickness = new(2), ToolTip = hex, Template = template, FocusVisualStyle = null,
            };
            System.Windows.Automation.AutomationProperties.SetName(dot, $"Accent colour {name} ({hex})");
            dot.Click += (_, _) => SetAccent(colour);
            Swatches.Children.Add(dot);
        }
    }

    void SetAccent(string hex)
    {
        Settings.Accent = hex;
        Settings.WindowsAccent = false;
        Changed();
    }

    // ---- colour wheel ----
    const int WheelSize = 132;
    double hue, sat, val = 1; // what the wheel and the slider show
    bool syncing;             // the controls being set from the accent, not by the user

    void BuildWheel()
    {
        var px = new byte[WheelSize * WheelSize * 4];
        double r = WheelSize / 2.0;
        for (int y = 0; y < WheelSize; y++)
            for (int x = 0; x < WheelSize; x++)
            {
                double dx = x + 0.5 - r, dy = y + 0.5 - r, d = Math.Sqrt(dx * dx + dy * dy);
                double a = Math.Clamp(r - d, 0, 1); // a soft 1 px rim instead of jagged edges
                if (a == 0) continue;
                var c = FromHsv(Math.Atan2(dy, dx) * 180 / Math.PI + 180, Math.Min(1, d / r), 1);
                int i = (y * WheelSize + x) * 4;
                px[i] = (byte)(c.B * a); px[i + 1] = (byte)(c.G * a); px[i + 2] = (byte)(c.R * a); px[i + 3] = (byte)(255 * a); // premultiplied
            }
        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(WheelSize, WheelSize, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null);
        bmp.WritePixels(new Int32Rect(0, 0, WheelSize, WheelSize), px, WheelSize * 4, 0);
        Wheel.Source = bmp;
    }

    static System.Windows.Media.Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return System.Windows.Media.Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    static (double H, double S, double V) ToHsv(System.Windows.Media.Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return ((h + 360) % 360, max == 0 ? 0 : d / max, max);
    }

    static string ToHex(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// Wheel and slider follow the accent, whichever way it was chosen (swatch, hex, wheel).
    void ShowAccentOnWheel()
    {
        var c = MainWindow.AccentColor;
        var (h, s, v) = ToHsv(c);
        if (ToHex(FromHsv(hue, sat, val)) != ToHex(c)) (hue, sat, val) = (h, s, v); // keep the hue of a grey the user is dragging through
        syncing = true;
        ValueSlider.Value = val * 100;
        syncing = false;
        double r = WheelSize / 2.0, a = (hue - 180) * Math.PI / 180;
        System.Windows.Controls.Canvas.SetLeft(WheelMark, r + Math.Cos(a) * sat * r - WheelMark.Width / 2);
        System.Windows.Controls.Canvas.SetTop(WheelMark, r + Math.Sin(a) * sat * r - WheelMark.Height / 2);
        WheelShade.Opacity = 1 - val; // the wheel darkens with the brightness it will produce
        AccentPreview.Background = new System.Windows.Media.SolidColorBrush(c);
    }

    void PickFromWheel(Point p)
    {
        double r = WheelSize / 2.0, dx = p.X - r, dy = p.Y - r;
        hue = Math.Atan2(dy, dx) * 180 / Math.PI + 180;
        sat = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / r);
        Preview(FromHsv(hue, sat, val));
    }

    // While dragging: the whole app follows the colour live; it is saved once, on release.
    void Preview(System.Windows.Media.Color c)
    {
        Settings.Accent = ToHex(c);
        Settings.WindowsAccent = false;
        WindowsAccentBox.IsChecked = false;
        AccentHex.Text = Settings.Accent;
        main.ApplyAppearance();
        ShowAccentOnWheel();
    }

    void Wheel_Down(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        var grid = (System.Windows.Controls.Grid)s;
        grid.CaptureMouse();
        PickFromWheel(e.GetPosition(grid));
    }

    void Wheel_Move(object s, System.Windows.Input.MouseEventArgs e)
    {
        var grid = (System.Windows.Controls.Grid)s;
        if (grid.IsMouseCaptured) PickFromWheel(e.GetPosition(grid));
    }

    void Wheel_Up(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        var grid = (System.Windows.Controls.Grid)s;
        if (!grid.IsMouseCaptured) return;
        grid.ReleaseMouseCapture();
        Changed(); // saves, and the swatches show that none of them is the accent any more
    }

    void Value_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || syncing || loading) return;
        val = e.NewValue / 100;
        Settings.Accent = ToHex(FromHsv(hue, sat, val));
        Settings.WindowsAccent = false;
        Changed();
    }

    void AccentHex_KeyDown(object s, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        var hex = AccentHex.Text.Trim();
        if (!hex.StartsWith('#')) hex = "#" + hex;
        if (System.Text.RegularExpressions.Regex.IsMatch(hex, "^#[0-9a-fA-F]{6}$")) SetAccent(hex.ToUpperInvariant());
        else AccentHex.Text = Settings.Accent; // not a colour: put back what is in use
    }

    void Strength_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.AccentStrength = e.NewValue / 100;
        Changed();
    }

    void RowHeight_Click(object s, RoutedEventArgs e)
    {
        Settings.RowPad = s == RowCompact ? 1 : s == RowRoomy ? 6 : 3;
        Changed();
    }

    void TextSize_Click(object s, RoutedEventArgs e)
    {
        Settings.TextScale = s == Text115 ? 1.15 : s == Text130 ? 1.3 : s == Text150 ? 1.5 : 1;
        Changed();
        ApplyTextSize();
    }

    /// Settings → Text size covers this window too (Rico, 1.0.61), as it does the main window: the whole of it, scaled.
    void ApplyTextSize() => Root.LayoutTransform = Settings.TextScale > 1 ? new System.Windows.Media.ScaleTransform(Settings.TextScale, Settings.TextScale) : null;

    void Scale_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        var v = Math.Round(e.NewValue) / 100;
        if (s == ScaleSidebar) Settings.SidebarScale = v;
        else if (s == ScaleTabs) Settings.TabsScale = v;
        else if (s == ScalePath) Settings.PathScale = v;
        else Settings.ListScale = v;
        Changed();
    }

    void SinglePane_Click(object s, RoutedEventArgs e) => main.SetSinglePane(SinglePaneBox.IsChecked == true);

    void Stats_Click(object s, RoutedEventArgs e)
    {
        Settings.Stats = StatsBox.IsChecked != true ? 0 : StatsCompactBox.IsChecked == true ? 1 : 2;
        StatsCompactBox.IsEnabled = Settings.Stats > 0;
        Settings.Save();
        main.ApplyStats();
    }

    void Animations_Click(object s, RoutedEventArgs e) { Settings.Animations = AnimationsBox.IsChecked == true; Settings.Save(); }
    void CloseEmptyPane_Click(object s, RoutedEventArgs e) { Settings.CloseEmptyPane = CloseEmptyPaneBox.IsChecked == true; Settings.Save(); main.ApplyCloseEmptyPane(); }
    void Autoscroll_Click(object s, RoutedEventArgs e)
    {
        Settings.Autoscroll = AutoscrollBox.IsChecked == true;
        Settings.AutoscrollSideways = AutoscrollUpDownBox.IsChecked != true;
        AutoscrollUpDownBox.IsEnabled = Settings.Autoscroll;
        Settings.Save();
    }
    void TipDelay_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.TipDelay = (int)Math.Round(e.NewValue);
        TipDelayText.Text = $"{Settings.TipDelay / 1000.0:0.0} s";
        Settings.Save();
    }
    void SmoothScroll_Click(object s, RoutedEventArgs e) { Settings.SmoothScroll = SmoothScrollBox.IsChecked == true; Settings.Save(); }

    void Refresh()
    {
        ThemeGlass.Tag = Settings.NativeTheme ? null : "on";
        ThemeNative.Tag = Settings.NativeTheme ? "on" : null;
        ThemeSystem.Tag = Settings.NativeMode == "system" ? "on" : null;
        ThemeLight.Tag = Settings.NativeMode == "light" ? "on" : null;
        ThemeDark.Tag = Settings.NativeMode == "dark" ? "on" : null;
        NativeOptions.Visibility = Settings.NativeTheme ? Visibility.Visible : Visibility.Collapsed;
        GlassOptions.Visibility = Settings.NativeTheme ? Visibility.Collapsed : Visibility.Visible;
        WindowsAccentBox.IsChecked = Settings.WindowsAccent;
        // still usable (choosing one switches to a custom accent), but visibly not the active source
        CustomAccentRow.Opacity = CustomAccentPicker.Opacity = Settings.WindowsAccent ? 0.5 : 1;
        BdAcrylic.Tag = Settings.Backdrop == 3 ? "on" : null;
        BdMica.Tag = Settings.Backdrop == 2 ? "on" : null;
        BdSolid.Tag = Settings.Backdrop == 1 ? "on" : null;
        OpacitySlider.IsEnabled = Settings.Backdrop != 1;
        MenuOwn.Tag = Settings.NativeMenu ? null : "on";
        MenuWin.Tag = Settings.NativeMenu ? "on" : null;
        OpacityText.Text = Settings.Backdrop == 1 ? "—" : $"{Settings.Opacity:0}%";
        BgChoose.Tag = Settings.BackgroundImage != "" ? "on" : null;
        BgNone.Tag = Settings.BackgroundImage == "" ? "on" : null;
        BgChoose.ToolTip = Settings.BackgroundImage != "" ? Settings.BackgroundImage : "Pick a picture";
        BgOpacitySlider.IsEnabled = BgBlurSlider.IsEnabled = BgBrightSlider.IsEnabled = Settings.BackgroundImage != "";
        BgBlurText.Text = Settings.BackgroundImage != "" ? $"{Settings.ImageBlur:0}" : "—";
        BgBrightText.Text = Settings.BackgroundImage != "" ? $"{Settings.ImageBrightness:+0;-0;0}" : "—";
        BgOpacityText.Text = Settings.BackgroundImage != "" ? $"{Settings.ImageOpacity:0}%" : "—";
        RowCompact.Tag = Settings.RowPad <= 1 ? "on" : null;
        RowNormal.Tag = Settings.RowPad is > 1 and < 6 ? "on" : null;
        RowRoomy.Tag = Settings.RowPad >= 6 ? "on" : null;
        ScaleSidebarText.Text = $"{Settings.SidebarScale * 100:0}%"; ScaleTabsText.Text = $"{Settings.TabsScale * 100:0}%";
        ScalePathText.Text = $"{Settings.PathScale * 100:0}%"; ScaleListText.Text = $"{Settings.ListScale * 100:0}%";
        foreach (var (b, v) in new[] { (Text100, 1.0), (Text115, 1.15), (Text130, 1.3), (Text150, 1.5) })
            b.Tag = Math.Abs(Settings.TextScale - v) < 0.01 ? "on" : null;
        AccentHex.Text = Settings.Accent;
        ShowAccentOnWheel();
        StrengthText.Text = $"{Settings.AccentStrength * 100:0}%";
        foreach (System.Windows.Controls.Button dot in Swatches.Children)
            dot.BorderBrush = (string)dot.ToolTip == Settings.Accent ? MainWindow.Hex("#FFFFFF") : System.Windows.Media.Brushes.Transparent;
        Root.Background = MainWindow.Tint();
    }

    void Changed()
    {
        Settings.Save();
        Refresh();
        main.ApplyAppearance();
        MainWindow.SetBackdrop(this);
    }

    void Backdrop_Click(object s, RoutedEventArgs e)
    {
        Settings.Backdrop = s == BdAcrylic ? 3 : s == BdMica ? 2 : 1;
        Changed();
    }

    void Theme_Click(object s, RoutedEventArgs e) { Settings.NativeTheme = s == ThemeNative; Changed(); }
    void NativeMode_Click(object s, RoutedEventArgs e) { Settings.NativeMode = s == ThemeLight ? "light" : s == ThemeDark ? "dark" : "system"; Changed(); }
    void WindowsAccent_Click(object s, RoutedEventArgs e) { Settings.WindowsAccent = WindowsAccentBox.IsChecked == true; Changed(); }
    void Help_Click(object s,RoutedEventArgs e)=>main.OpenHelp();
    void OpenSettingsFolder_Click(object s,RoutedEventArgs e) {main.OpenSettingsFolder();Close();}

    void BgChoose_Click(object s, RoutedEventArgs e)
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Background image", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff|All files|*.*" };
        if (pick.ShowDialog(this) != true) return;
        Settings.BackgroundImage = pick.FileName;
        Changed();
    }

    void BgNone_Click(object s, RoutedEventArgs e) { Settings.BackgroundImage = ""; Changed(); }

    void BgOpacity_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.ImageOpacity = e.NewValue;
        Changed();
    }

    void BgBlur_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.ImageBlur = Math.Round(e.NewValue);
        Changed();
    }

    void BgBright_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.ImageBrightness = Math.Round(e.NewValue);
        Changed();
    }

    void Opacity_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || loading) return;
        Settings.Opacity = e.NewValue;
        Changed();
    }

    void Menu_Click(object s, RoutedEventArgs e)
    {
        Settings.NativeMenu = s == MenuWin;
        Settings.Save();
        Refresh();
    }

    // The manual check ignores a "Later": asking explicitly deserves an answer.
    async void Update_Click(object s, RoutedEventArgs e)
    {
        UpdateCheck.IsEnabled = false;
        UpdateStatus.Text = "Checking…";
        UpdateStatus.Text = await main.CheckForUpdate(manual: true) ?? "";
        UpdateCheck.IsEnabled = true;
    }

    void Link_Navigate(object s, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    void Hidden_Click(object s, RoutedEventArgs e) { Settings.ShowHidden = HiddenBox.IsChecked == true; Settings.Save(); main.RefreshPanes(); }
    void ShortcutFolders_Click(object s, RoutedEventArgs e) { Settings.ShortcutsWithFolders = ShortcutFoldersBox.IsChecked == true; Settings.Save(); main.ResortPanes(); }
    void Editor_Click(object s, RoutedEventArgs e) { Settings.InternalEditor = EditorBox.IsChecked == true; Settings.Save(); }
    void Templates_Click(object s, RoutedEventArgs e)
    {
        Settings.NewPlusHideExtension = TemplatesHideExtBox.IsChecked == true;
        Settings.NewPlusHideDigits = TemplatesHideDigitsBox.IsChecked == true;
        Settings.NewPlusVariables = TemplatesVariablesBox.IsChecked == true;
        Settings.Save();
    }
    void TemplatesBrowse_Click(object s, RoutedEventArgs e)
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Templates folder", InitialDirectory = MainWindow.TemplateFolder() };
        if (pick.ShowDialog(this) != true) return;
        // picking the default folder keeps the setting at its default
        Settings.NewPlusFolder = pick.FolderName.Equals(NewPlus.DefaultFolder, StringComparison.OrdinalIgnoreCase) ? "" : pick.FolderName;
        Settings.Save();
        TemplatesFolderText.Text = MainWindow.TemplateFolder();
        TemplatesFolderText.ToolTip = TemplatesFolderText.Text;
    }
    void TemplatesOpen_Click(object s, RoutedEventArgs e) { main.OpenTemplatesFolder(); Close(); }
    void ArchiveWorkingCopies_Click(object s, RoutedEventArgs e) => main.ShowArchiveWorkingCopies();
    readonly List<System.Windows.Controls.CheckBox> previewModuleControls = new();
    void BuildPreviewModuleControls()
    {
        foreach (var module in FileExplorer.Preview.PreviewModules.All)
        {
            var toggle = new System.Windows.Controls.CheckBox { Name = "PreviewModule_" + module.Id, Content = module.Name, Tag = module.Id, Margin = new(0, 4, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(toggle, toggle.Name);
            toggle.Click += (_, _) =>
            {
                if (toggle.IsChecked == true) Settings.DisabledPreviewModules.Remove(module.Id); else Settings.DisabledPreviewModules.Add(module.Id);
                Settings.Save(); main.RefreshPreviewModules();
            };
            previewModuleControls.Add(toggle); PreviewModulesPanel.Children.Add(toggle);
            PreviewModulesPanel.Children.Add(new System.Windows.Controls.TextBlock { Text = module.Description, TextWrapping = TextWrapping.Wrap, Foreground = MainWindow.Hex("#8A97AA"), Margin = new(22, 0, 0, 5), FontSize = 11 });
        }
    }

    void ItemTips_Click(object s, RoutedEventArgs e)
    {
        Settings.ItemTips = ItemTipsBox.IsChecked == true; Settings.Save();
        Application.Current.Resources["ItemTips"] = Settings.ItemTips;
    }
    void DeleteSound_Click(object s, RoutedEventArgs e) { Settings.DeleteSound = DeleteSoundBox.IsChecked == true; Settings.Save(); }
    void Verify_Click(object s, RoutedEventArgs e) { Settings.Verify = VerifyBox.IsChecked == true; Settings.Save(); }
    void SafeOverwrite_Click(object s, RoutedEventArgs e) { Settings.SafeOverwrite = SafeOverwriteBox.IsChecked == true; Settings.Save(); }
    void Parallel_Click(object s, RoutedEventArgs e) { Settings.ParallelCopy = ParallelBox.IsChecked == true; Settings.Save(); }
    void Tray_Click(object s, RoutedEventArgs e)
    {
        Settings.CloseToTray = TrayBox.IsChecked == true;
        Settings.Save();
        main.ApplyTray();
        // starting hidden makes no sense without the icon that brings the window back
        if (!Settings.CloseToTray && StartupBox.IsChecked == true) { StartupBox.IsChecked = false; Startup_Click(s, e); }
    }

    void Startup_Click(object s, RoutedEventArgs e)
    {
        // starting hidden needs the icon by the clock to bring the window back, so it turns that on too
        if (StartupBox.IsChecked == true && !Settings.CloseToTray) { TrayBox.IsChecked = true; Settings.CloseToTray = true; Settings.Save(); main.ApplyTray(); }
        try { Settings.StartWithWindows = StartupBox.IsChecked == true; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { StartupBox.IsChecked = Settings.StartWithWindows; }
    }
    async void AdminAtStart_Click(object s, RoutedEventArgs e)
    {
        bool on = AdminAtStartBox.IsChecked == true;
        Settings.AdminAtStart = on; Settings.Save();
        if (!StartupTasks.ProtectedInstall) return; // other copies keep asking once at start
        AdminAtStartBox.IsEnabled = false; AdminAtStartStatus.Text = "";
        try
        {
            await AdministratorSession.SetSessionTask(on);
            AdminAtStartStatus.Text = on ? "Approved. Administrator access now starts with Pathweft, without a prompt." : "Off. Pathweft asks when a feature needs administrator access.";
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        { AdminAtStartStatus.Text = ex.Message; }
        finally { AdminAtStartBox.IsEnabled = true; }
    }
    async void Activity_Click(object s, RoutedEventArgs e)
    {
        bool on = ActivityBox.IsChecked == true;
        ActivityBox.IsEnabled = false;
        ActivityStatus.Text = on ? "Starting the recorder…" : "Stopping the recorder…";
        try
        {
            await AdministratorSession.SetActivityRecorder(on);
            ActivityStatus.Text = on ? "Recording. It starts by itself at each sign-in." : "Off. Recorded activity is kept for the history retention period.";
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        { ActivityStatus.Text = ex.Message; }
        finally { ActivityBox.IsChecked = StartupTasks.RecorderRegistered != false; ActivityBox.IsEnabled = StartupTasks.ProtectedInstall; }
    }
    void WhatsNew_Click(object s, RoutedEventArgs e) => main.OpenWhatsNew();

    void Default_Click(object s, RoutedEventArgs e)
    {
        try { Settings.SetDefaultFileManager(DefaultBox.IsChecked == true); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException or System.IO.InvalidDataException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "Couldn't change the default file manager");
        }
        DefaultBox.IsChecked = Settings.IsDefaultFileManager; // show what actually happened
        ShowValues();
    }

    void RestoreFolderHandlers_Click(object s, RoutedEventArgs e)
    {
        DefaultBox.IsChecked = false;
        Default_Click(s,e);
    }

    async void WinE_Click(object s, RoutedEventArgs e)
    {
        bool previous = Settings.TakeWinE;
        Settings.TakeWinE = WinEBox.IsChecked == true;
        Settings.Save();
        WinEBox.IsEnabled=false;
        try { await Agent.ApplyAsync(Environment.ProcessPath); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Settings.TakeWinE = previous; Settings.Save(); WinEBox.IsChecked = previous;
            MessageBox.Show(this, ex.Message, "Couldn't change Win+E");
        }
        finally{ShowValues();}
    }

    async void StartMenu_Click(object s, RoutedEventArgs e)
    {
        bool previous = Settings.OwnStartMenu;
        Settings.OwnStartMenu = StartMenuBox.IsChecked == true;
        Settings.Save();
        StartMenuBox.IsEnabled=false;
        try { await Agent.ApplyAsync(Environment.ProcessPath); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Settings.OwnStartMenu = previous; Settings.Save(); StartMenuBox.IsChecked = previous;
            MessageBox.Show(this, ex.Message, "Couldn't change the Start menu");
        }
        finally{StartMenuBox.IsEnabled=Settings.Profile == null;ShowValues();}
    }
}
