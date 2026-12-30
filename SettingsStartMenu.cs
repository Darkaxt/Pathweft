using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.StartMenu;

namespace FileExplorer;

/// SAB-26 (S107): the Start menu page, Pathweft's own Start menu settings (StartMenuSettings, startmenu.txt), grouped as
/// StartAllBack's Start Menu tab. Each change is saved at once and Pathweft's menu, in the helper, follows it.
public partial class SettingsWindow
{
    bool startMenuBuilding;
    System.Windows.Threading.DispatcherTimer alphaSave;

    void ShowStartMenuPage()
    {
        startMenuBuilding = true;
        // PC-09: offer "Copy from StartAllBack" only when StartAllBack's settings are present,
        // and use neutral wording when no other Start menu is known.
        bool hasSab = StartMenuSettings.HasStartAllBackSettings();
        StartMenuCopy.Visibility = hasSab ? Visibility.Visible : Visibility.Collapsed;
        StartMenuBox.ToolTip = hasSab
            ? "For StartAllBack's taskbar. Turning this off gives you StartAllBack's menu again."
            : "Turning this off gives you the usual Start menu again.";
        StartMenuRows.Children.Clear();
        Dictionary<string, string> values;
        try { values = StartMenuSettings.Values(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { values = new(StringComparer.OrdinalIgnoreCase); StartMenuPageStatus.Text = ex.Message; }
        int Get(string name, int fallback) => StartMenuSettings.Int(values, name, fallback);

        Heading("Recently used programs");
        Choice("Icon size", "Start_LargeMFUIcons", Get("Start_LargeMFUIcons", 1), [("Small", 0), ("Medium", 2), ("Large", 1)]);
        Choice("Number of recent programs to display", "Start_MinMFU", Math.Clamp(Get("Start_MinMFU", 10), 0, 30), Enumerable.Range(0, 31).Select(n => (n.ToString(CultureInfo.CurrentCulture), n)).ToArray());
        Heading("Use large icons");
        Check("in All Programs", "Start_LargeAllAppsIcons", Get("Start_LargeAllAppsIcons", 0) != 0, 1, 0);
        Check("in search results", "Start_LargeSearchIcons", Get("Start_LargeSearchIcons", 0) != 0, 1, 0);
        Check("in the right column's menus", "Start_LargeFlyoutIcons", Get("Start_LargeFlyoutIcons", 0) != 0, 1, 0);

        Heading("Behavior");
        Check("Show All Programs as a flyout menu", "AllProgramsFlyout", Get("AllProgramsFlyout", 1) != 0, 1, 0);
        Check("Open submenus when I pause on them with the mouse pointer", "Start_AutoCascade", Get("Start_AutoCascade", 1) != 0, 1, 0);
        Check("Show Windows apps in a folder", "StartMetroAppsFolder", Get("StartMetroAppsFolder", 1) != 0, 1, 0);
        Choice("Sort order", "Start_SortOverride", Math.Clamp(Get("Start_SortOverride", 1), 0, 3), [("By name, as Windows lists them", 0), ("Folders first", 1), ("Programs first", 2), ("Folders and programs together", 3)]);
        Check("Highlight newly installed programs", "Start_NotifyNewApps", Get("Start_NotifyNewApps", 1) != 0, 1, 0);
        Check("Display glyph icons in the right column", "Start_RightPaneIcons", Get("Start_RightPaneIcons", 2) == 2, 2, 1);
        Check("Display user account picture", "HideUserFrame", Get("HideUserFrame", 0) == 0, 0, 1);
        Choice("When I press the Windows key", "WinkeyFunction", Math.Clamp(Get("WinkeyFunction", 0), 0, 1), [("Open the Start menu", 0), ("Open Windows' Start", 1)]);
        Hint("Windows' Start also takes Ctrl+Esc and the Start button; Ctrl+Alt+Space still opens the Start menu.");

        Heading("Right column");
        foreach (var (name, fallback) in StartMenuOptions.Items)
        {
            var label = ItemLabels.TryGetValue(name, out var l) ? l : name;
            (string, int)[] modes = LinkOnly.Contains(name) ? [("Don't display", 0), ("Display", 1)] : [("Don't display", 0), ("Display as a link", 1), ("Display as a menu", 2)];
            int value = Get(name, fallback);
            Choice(label, name, LinkOnly.Contains(name) && value == 2 ? 1 : value, modes);
        }
        Heading("Custom folders");
        Hint("Added to the right column after your folders.");
        var folders = StartMenuSettings.Folders(values).ToList();
        foreach (var folder in folders)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            // as Folder routes' remove button
            var remove = new Button { Content = "\uE74D", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove folder" };
            remove.SetResourceReference(StyleProperty, "Ghost");
            System.Windows.Automation.AutomationProperties.SetName(remove, "Remove custom folder " + folder);
            string gone = folder;
            remove.Click += (_, _) => SaveFolders(folders.Where(f => !string.Equals(f, gone, StringComparison.OrdinalIgnoreCase)));
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = folder, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = folder });
            StartMenuRows.Children.Add(row);
        }
        var add = new Button { Content = "Add folder…", HorizontalAlignment = HorizontalAlignment.Left };
        add.SetResourceReference(StyleProperty, "Tab");
        add.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Add a folder to the Start menu", Multiselect = true };
            if (pick.ShowDialog(this) == true) SaveFolders(folders.Concat(pick.FolderNames.Where(f => !folders.Contains(f, StringComparer.OrdinalIgnoreCase))));
        };
        StartMenuRows.Children.Add(add);

        Heading("Power button");
        Choice("Power button action", "Start_PowerButtonAction", Get("Start_PowerButtonAction", 2),
            [("Shut down", 2), ("Restart", 4), ("Sleep", 0x10), ("Hibernate", 0x40), ("Sign out", 1), ("Switch user", 0x100), ("Lock", 0x200)]);
        Hint("A Start menu power button policy set by your administrator wins over this.");

        Heading("Search");
        Check("Search programs and settings", "Start_SearchPrograms", Get("Start_SearchPrograms", 1) != 0, 1, 0);
        Choice("Search files", "Start_SearchFiles", Math.Clamp(Get("Start_SearchFiles", 2), 0, 2), [("Don't search", 0), ("Search without the public folders", 1), ("Search the public folders too", 2)]);
        Check("Use search flyout for more results", "Start_AskCortana", Get("Start_AskCortana", 0) != 0, 1, 0);
        Hint("On: \"See more results\" opens Windows' search with the text. Off: it opens a Pathweft search tab.");

        Heading("Privacy");
        Check("Store and display recently opened programs", "Start_TrackProgs", Get("Start_TrackProgs", 1) != 0, 1, 0);
        Check("Store and display recently opened items in the Start menu and the taskbar", "Start_TrackDocs", Get("Start_TrackDocs", 1) != 0, 1, 0);
        Choice("Recent items to display in jump lists", "Start_JumpListItems", Math.Clamp(Get("Start_JumpListItems", 13), 0, 60), Enumerable.Range(0, 61).Select(n => (n.ToString(CultureInfo.CurrentCulture), n)).ToArray());

        Heading("Look");
        Presets();
        StyleChoice(values.TryGetValue("AlterStyle", out var style) ? style : "");
        AlphaSlider(Math.Clamp(Get("StartMenuAlpha", 128), 0, 255));
        Check("Blur behind the menu", "StartMenuBlur", Get("StartMenuBlur", 1) != 0, 1, 0);
        Hint("Light or dark follows Windows' mode for the taskbar and Start, and the accent color Windows' Start setting; both change at once.");
        startMenuBuilding = false;
    }

    static readonly Dictionary<string, string> ItemLabels = new()
    {
        ["Start_ShowUser"] = "Personal folder", ["Start_ShowMyDocs"] = "Documents", ["Start_ShowMyPics"] = "Pictures", ["Start_ShowMyMusic"] = "Music",
        ["Start_ShowVideos"] = "Videos", ["Start_ShowDownloads"] = "Downloads", ["Start_ShowSkyDrive"] = "OneDrive", ["StartMenuFavorites"] = "Favorites",
        ["Start_ShowRecentDocs"] = "Recent Items", ["Start_ShowMyComputer"] = "This PC", ["Start_ShowNetPlaces"] = "Network",
        ["Start_ShowNetConn"] = "Network Connections", ["Start_ShowControlPanel"] = "Control Panel", ["Start_ShowPCSettings"] = "Settings",
        ["Start_ShowPrinters"] = "Devices and Printers", ["Start_ShowSetProgramAccessAndDefaults"] = "Default Programs", ["Start_AdminToolsRoot"] = "Windows Tools",
        ["Start_ShowTerminal"] = "Terminal", ["Start_ShowCommandPrompt"] = "Command Prompt", ["Start_ShowRun"] = "Run command",
    };
    static readonly HashSet<string> LinkOnly = ["Start_ShowSetProgramAccessAndDefaults", "Start_ShowTerminal", "Start_ShowCommandPrompt", "Start_ShowRun"];

    void Heading(string text) => StartMenuRows.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, StartMenuRows.Children.Count == 0 ? 0 : 12, 0, 6) });

    void Hint(string text)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(StyleProperty, "Hint");
        StartMenuRows.Children.Add(t);
    }

    void Check(string label, string name, bool on, int onValue, int offValue)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 3, 0, 3) };
        box.Click += (_, _) => Save(name, (box.IsChecked == true ? onValue : offValue).ToString(CultureInfo.InvariantCulture));
        StartMenuRows.Children.Add(box);
    }

    void Choice(string label, string name, int value, (string Text, int Value)[] options)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) });
        var combo = new ComboBox { DisplayMemberPath = "Text" };
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        foreach (var o in options) combo.Items.Add(new StartMenuChoice(o.Text, o.Value));
        combo.SelectedItem = combo.Items.Cast<StartMenuChoice>().FirstOrDefault(c => c.Value == value) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is StartMenuChoice c) Save(name, c.Value.ToString(CultureInfo.InvariantCulture)); };
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        StartMenuRows.Children.Add(row);
    }

    sealed record StartMenuChoice(string Text, int Value) { public override string ToString() => Text; }

    /// Default, Pathweft's own Windows 7 and Plain8 (SAB-27, under StartAllBack's file names so its values carry over),
    /// then any other style file in StartAllBack's Styles folder (AlterStyle).
    void StyleChoice(string current)
    {
        var names = new List<string> { "" };
        names.AddRange(StartMenuStyles.Names.Select(n => n + ".msstyles"));
        if (StartMenuTheme.StylesFolder() is { } styles)
            try
            {
                names.AddRange(Directory.EnumerateFiles(styles, "*.msstyles").Select(f => Path.GetFileName(f))
                    .Where(f => StartMenuStyles.Get(f) == null).Order(StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // a value naming one of Pathweft's styles without the extension, or a file no longer there, is still shown
        if (!names.Any(n => string.Equals(n, current, StringComparison.OrdinalIgnoreCase)))
        {
            if (StartMenuStyles.Get(current) != null) current = Path.GetFileNameWithoutExtension(current.Trim()) + ".msstyles";
            if (!names.Contains(current, StringComparer.OrdinalIgnoreCase)) names.Add(current);
        }
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        row.Children.Add(new TextBlock { Text = "Visual style", VerticalAlignment = VerticalAlignment.Center });
        var combo = new ComboBox();
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        System.Windows.Automation.AutomationProperties.SetName(combo, "Visual style");
        foreach (var n in names) combo.Items.Add(new ComboBoxItem { Content = n.Length == 0 ? "Default" : Path.GetFileNameWithoutExtension(n), Tag = n });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().First(i => string.Equals((string)i.Tag, current, StringComparison.OrdinalIgnoreCase));
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem i) Save("AlterStyle", (string)i.Tag); };
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        StartMenuRows.Children.Add(row);
    }

    /// SAB-27 (S108): StartAllBack's Welcome presets, as far as they change the Start menu (taken from the guest's
    /// registry after each click): Remastered 7 = Windows 7 style, Kinda 10 = Plain8 style and the search flyout,
    /// Proper 11 = Default style. Their taskbar and Explorer values are not Start menu settings.
    void Presets()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
        foreach (var (name, changes) in new (string, (string, string)[])[]
        {
            ("Remastered 7", [("AlterStyle", "Windows 7.msstyles")]),
            ("Kinda 10", [("AlterStyle", "Plain8.msstyles"), ("Start_AskCortana", "1")]),
            ("Proper 11", [("AlterStyle", "")]),
        })
        {
            var button = new Button { Content = name, MinWidth = 110, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 3, 10, 3) };
            System.Windows.Automation.AutomationProperties.SetName(button, "Preset " + name);
            button.SetResourceReference(StyleProperty, "Tab");
            button.Click += (_, _) =>
            {
                try { StartMenuSettings.Set(changes); StartMenuPageStatus.Text = $"{name} applied."; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StartMenuPageStatus.Text = "The Start menu settings could not be saved: " + ex.Message; return; }
                ShowStartMenuPage();
            };
            row.Children.Add(button);
        }
        StartMenuRows.Children.Add(row);
    }

    void AlphaSlider(int alpha)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        void ShowAlpha(double v) => label.Text = $"Opacity: {Math.Round(v * 100 / 255)} %";
        ShowAlpha(alpha);
        row.Children.Add(label);
        var slider = new Slider { Minimum = 0, Maximum = 255, Value = alpha, SmallChange = 1, LargeChange = 16, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(slider, "Start menu opacity");
        alphaSave = new() { Interval = TimeSpan.FromMilliseconds(300) };
        alphaSave.Tick += (_, _) => { alphaSave.Stop(); Save("StartMenuAlpha", ((int)Math.Round(slider.Value)).ToString(CultureInfo.InvariantCulture)); };
        slider.ValueChanged += (_, e) => { ShowAlpha(e.NewValue); if (!startMenuBuilding) { alphaSave.Stop(); alphaSave.Start(); } };
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        StartMenuRows.Children.Add(row);
    }

    void Save(string name, string value)
    {
        if (startMenuBuilding) return;
        try { StartMenuSettings.Set(name, value); StartMenuPageStatus.Text = ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StartMenuPageStatus.Text = "The Start menu settings could not be saved: " + ex.Message; }
    }

    void SaveFolders(IEnumerable<string> folders)
    {
        var list = folders.ToList();
        Save(StartMenuSettings.CustomFoldersName, list.Count == 0 ? null : string.Join("|", list));
        ShowStartMenuPage();
    }

    void StartMenuCopy_Click(object s, RoutedEventArgs e)
    {
        try
        {
            if (!StartMenuSettings.CopyFromStartAllBack())
            {
                StartMenuCopy.Visibility = Visibility.Collapsed;
                StartMenuPageStatus.Text = "StartAllBack's settings were not found; Pathweft's settings were kept.";
                return;
            }
            StartMenuPageStatus.Text = "Taken from StartAllBack's settings.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StartMenuPageStatus.Text = "The Start menu settings could not be saved: " + ex.Message; return; }
        ShowStartMenuPage();
    }
}
