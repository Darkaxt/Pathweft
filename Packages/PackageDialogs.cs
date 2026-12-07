using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FileExplorer;

// MAINT-55: Package install/update options dialog (native Pathweft WPF).
internal sealed partial class PackageOptionsWindow : Window
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,79}$")]
    private static partial Regex VersionRegex();

    readonly ComboBox scopeCombo = new() { MinWidth = 180, Margin = new(0, 4, 0, 10) };
    readonly ComboBox versionCombo = new() { IsEditable = true, MinWidth = 180, Margin = new(0, 4, 0, 10) };
    readonly ComboBox archCombo = new() { MinWidth = 180, Margin = new(0, 4, 0, 10) };
    readonly CheckBox runAdmin = new() { Content = "Run as administrator", Margin = new(0, 4, 0, 4) };
    readonly CheckBox interactive = new() { Content = "Interactive installer", Margin = new(0, 4, 0, 4) };
    readonly CheckBox skipHash = new() { Content = "Skip hash check", Margin = new(0, 4, 0, 4) };
    readonly CheckBox prerelease = new() { Content = "Include pre-releases", Margin = new(0, 4, 0, 4) };
    readonly TextBlock errorText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    readonly PackageEntry entry;
    internal PackageOperationOptions Result { get; private set; }
    internal bool WasReset { get; private set; }

    internal PackageOptionsWindow(Window owner, PackageEntry entry, PackageCapabilities caps, PackageOperationOptions current, string[] versions, string actionTitle)
    {
        this.entry = entry;
        Owner = owner;
        Title = $"{actionTitle} — {entry.Name}";
        Width = 460;
        MinWidth = 340;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var body = new StackPanel();
        var surface = new Border { Background = MainWindow.Tint(), Padding = new(20), Child = body };
        Content = surface;

        body.Children.Add(new TextBlock { Text = $"{actionTitle} · {entry.Name}", FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var sub = new TextBlock { Text = $"{entry.ManagerName} · {entry.Id}", Margin = new(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        body.Children.Add(sub);

        if (caps.SupportsScope)
        {
            body.Children.Add(new TextBlock { Text = "Scope" });
            scopeCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
            scopeCombo.ItemsSource = new[] { "Default", "User", "Machine" };
            scopeCombo.SelectedItem = current.Scope.ToString();
            AutomationProperties.SetName(scopeCombo, "Install scope");
            body.Children.Add(scopeCombo);
        }

        if (caps.SupportsCustomVersion)
        {
            body.Children.Add(new TextBlock { Text = "Version (blank for latest)" });
            versionCombo.ItemsSource = versions is { Length: > 0 } ? new[] { "" }.Concat(versions).ToArray() : new[] { "" };
            versionCombo.Text = current.Version ?? "";
            AutomationProperties.SetName(versionCombo, "Target version");
            body.Children.Add(versionCombo);
        }

        if (caps.SupportsArch)
        {
            body.Children.Add(new TextBlock { Text = "Architecture" });
            archCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
            var arches = new List<string> { "Default" };
            foreach (var a in caps.SupportedArches ?? [PackageArch.X64, PackageArch.X86, PackageArch.Arm64])
                arches.Add(a.ToString());
            archCombo.ItemsSource = arches;
            archCombo.SelectedItem = arches.Contains(current.Architecture.ToString()) ? current.Architecture.ToString() : "Default";
            AutomationProperties.SetName(archCombo, "Target architecture");
            body.Children.Add(archCombo);
        }

        if (caps.SupportsAdmin) { runAdmin.IsChecked = current.RunAsAdministrator; body.Children.Add(runAdmin); }
        if (caps.SupportsInteractive) { interactive.IsChecked = current.Interactive; body.Children.Add(interactive); }
        if (caps.SupportsSkipHash) { skipHash.IsChecked = current.SkipHashCheck; body.Children.Add(skipHash); }
        if (caps.SupportsPrerelease) { prerelease.IsChecked = current.IncludePrerelease; body.Children.Add(prerelease); }

        errorText.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
        body.Children.Add(errorText);

        var buttons = new DockPanel { Margin = new(0, 16, 0, 0) };
        var reset = new Button { Content = "Reset", MinHeight = 32, MinWidth = 84 };
        reset.SetResourceReference(StyleProperty, "AuxiliaryAction");
        reset.Click += (_, _) =>
        {
            scopeCombo.SelectedIndex = 0;
            versionCombo.Text = "";
            if (archCombo.Items.Count > 0) archCombo.SelectedIndex = 0;
            runAdmin.IsChecked = false;
            interactive.IsChecked = false;
            skipHash.IsChecked = false;
            prerelease.IsChecked = false;
            WasReset = true;
        };
        DockPanel.SetDock(reset, Dock.Left);
        buttons.Children.Add(reset);

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Run", MinHeight = 32, MinWidth = 92, Margin = new(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinHeight = 32, MinWidth = 92, IsCancel = true };
        ok.SetResourceReference(StyleProperty, "JobAction");
        cancel.SetResourceReference(StyleProperty, "JobAction");
        ok.Click += (_, _) =>
        {
            string ver = (versionCombo.Text ?? "").Trim();
            if (ver.Length > 0 && !VersionRegex().IsMatch(ver))
            {
                errorText.Text = "Version contains unsupported characters.";
                errorText.Visibility = Visibility.Visible;
                return;
            }
            Enum.TryParse<PackageScope>(scopeCombo.SelectedItem as string, out var sc);
            Enum.TryParse<PackageArch>(archCombo.SelectedItem as string, out var ar);
            Result = new(sc, ver, ar, runAdmin.IsChecked == true, interactive.IsChecked == true, skipHash.IsChecked == true, prerelease.IsChecked == true, current.Source);
            DialogResult = true;
        };
        right.Children.Add(ok);
        right.Children.Add(cancel);
        buttons.Children.Add(right);
        body.Children.Add(buttons);

        AuxiliaryWindows.Prepare(this, surface);
    }
}

// MAINT-58: Minimal editable "My forks" dialog.
internal sealed class MyForksWindow : Window
{
    readonly List<ForkEntry> entries;
    readonly ListView list = new() { Height = 220, Margin = new(0, 8, 0, 10) };
    readonly ComboBox managerBox = new() { MinWidth = 140, Margin = new(0, 4, 8, 6) };
    readonly TextBox idBox = new() { MinWidth = 180, Margin = new(0, 4, 8, 6) };
    readonly TextBox folderBox = new() { MinWidth = 220, Margin = new(0, 4, 8, 6) };
    readonly TextBox noteBox = new() { MinWidth = 200, Margin = new(0, 4, 8, 6) };
    readonly string profileDir;

    internal MyForksWindow(Window owner, ForkEntry prefill = null, string profileDir = null)
    {
        this.profileDir = profileDir;
        entries = [.. PackagePolicyStore.LoadForks(profileDir)];

        Owner = owner;
        Title = "My forks — Pathweft";
        Width = 760;
        MinWidth = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var body = new StackPanel();
        var surface = new Border { Background = MainWindow.Tint(), Padding = new(20), Child = body };
        Content = surface;

        body.Children.Add(new TextBlock { Text = "My forks", FontSize = 18, FontWeight = FontWeights.SemiBold });
        var desc = new TextBlock
        {
            Text = "Packages matching an entry here are never offered on Updates and Pathweft refuses to install or update them. Stored in your Pathweft profile only.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new(0, 6, 0, 8),
        };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        body.Children.Add(desc);

        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "Manager", DisplayMemberBinding = new System.Windows.Data.Binding("Manager"), Width = 110 });
        gv.Columns.Add(new GridViewColumn { Header = "Package ID", DisplayMemberBinding = new System.Windows.Data.Binding("PackageId"), Width = 180 });
        gv.Columns.Add(new GridViewColumn { Header = "Install folder", DisplayMemberBinding = new System.Windows.Data.Binding("InstallFolder"), Width = 220 });
        gv.Columns.Add(new GridViewColumn { Header = "Note", DisplayMemberBinding = new System.Windows.Data.Binding("Note"), Width = 180 });
        list.View = gv;
        list.Background = System.Windows.Media.Brushes.Transparent;
        list.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        AutomationProperties.SetName(list, "My forks list");
        RefreshList();
        body.Children.Add(list);

        var form = new WrapPanel { Margin = new(0, 4, 0, 8) };
        managerBox.SetResourceReference(StyleProperty, "PreviewClipCombo");
        managerBox.ItemsSource = new[] { "Any" }.Concat(PackageManagerNames.All.Select(m => m.ToString())).ToArray();
        managerBox.SelectedItem = prefill?.Manager is { Length: > 0 } pm ? pm : "Any";
        idBox.Tag = "Exact package ID";
        idBox.Text = prefill?.PackageId ?? "";
        folderBox.Tag = "Install folder (optional)";
        folderBox.Text = prefill?.InstallFolder ?? "";
        noteBox.Tag = "Note (optional)";
        noteBox.Text = prefill?.Note ?? "";

        var browse = new Button { Content = "Browse…", MinHeight = 28, Margin = new(0, 4, 8, 6) };
        browse.SetResourceReference(StyleProperty, "AuxiliaryAction");
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = "Select fork install folder" };
            if (dlg.ShowDialog(this) == true) folderBox.Text = dlg.FolderName;
        };

        var add = new Button { Content = "Add", MinHeight = 28, MinWidth = 72, Margin = new(0, 4, 8, 6) };
        add.SetResourceReference(StyleProperty, "AuxiliaryAction");
        add.Click += (_, _) =>
        {
            string id = idBox.Text.Trim(), folder = folderBox.Text.Trim(), note = noteBox.Text.Trim();
            if (id.Length == 0 && folder.Length == 0) return;
            string mgr = managerBox.SelectedItem as string ?? "Any";
            entries.RemoveAll(e => e.Manager.Equals(mgr, StringComparison.OrdinalIgnoreCase) && e.PackageId.Equals(id, StringComparison.OrdinalIgnoreCase) && e.InstallFolder.Equals(folder, StringComparison.OrdinalIgnoreCase));
            entries.Add(new(mgr, id, folder, note));
            PackagePolicyStore.SaveForks(entries, profileDir);
            idBox.Clear(); folderBox.Clear(); noteBox.Clear();
            RefreshList();
        };

        var remove = new Button { Content = "Remove selected", MinHeight = 28, Margin = new(0, 4, 0, 6) };
        remove.SetResourceReference(StyleProperty, "AuxiliaryAction");
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is not ForkEntry selected) return;
            entries.Remove(selected);
            PackagePolicyStore.SaveForks(entries, profileDir);
            RefreshList();
        };

        form.Children.Add(managerBox);
        form.Children.Add(idBox);
        form.Children.Add(folderBox);
        form.Children.Add(browse);
        form.Children.Add(noteBox);
        form.Children.Add(add);
        form.Children.Add(remove);
        body.Children.Add(form);

        var closeRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        var close = new Button { Content = "Close", MinHeight = 32, MinWidth = 92, IsCancel = true, IsDefault = true };
        close.SetResourceReference(StyleProperty, "JobAction");
        close.Click += (_, _) => Close();
        closeRow.Children.Add(close);
        body.Children.Add(closeRow);

        AuxiliaryWindows.Prepare(this, surface);
    }

    void RefreshList() => list.ItemsSource = entries.ToArray();
}

// MAINT-59: Manage ignored updates dialog.
internal sealed class IgnoredUpdatesWindow : Window
{
    readonly List<IgnoreEntry> entries;
    readonly ListView list = new() { Height = 240, Margin = new(0, 8, 0, 10) };
    readonly string profileDir;

    internal IgnoredUpdatesWindow(Window owner, string profileDir = null)
    {
        this.profileDir = profileDir;
        entries = [.. PackagePolicyStore.LoadIgnores(profileDir)];

        Owner = owner;
        Title = "Ignored updates — Pathweft";
        Width = 620;
        MinWidth = 380;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var body = new StackPanel();
        var surface = new Border { Background = MainWindow.Tint(), Padding = new(20), Child = body };
        Content = surface;

        body.Children.Add(new TextBlock { Text = "Ignored updates", FontSize = 18, FontWeight = FontWeights.SemiBold });
        var desc = new TextBlock { Text = "Updates covered by these rules are hidden and refused. Paused and skipped versions expire automatically.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 8) };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        body.Children.Add(desc);

        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "Manager", DisplayMemberBinding = new System.Windows.Data.Binding("Manager"), Width = 110 });
        gv.Columns.Add(new GridViewColumn { Header = "Package ID", DisplayMemberBinding = new System.Windows.Data.Binding("PackageId"), Width = 220 });
        gv.Columns.Add(new GridViewColumn { Header = "Rule", DisplayMemberBinding = new System.Windows.Data.Binding("Summary"), Width = 220 });
        list.View = gv;
        list.Background = System.Windows.Media.Brushes.Transparent;
        list.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        list.ItemsSource = entries.ToArray();
        body.Children.Add(list);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        var remove = new Button { Content = "Remove", MinHeight = 32, MinWidth = 92, Margin = new(0, 0, 8, 0) };
        var close = new Button { Content = "Close", MinHeight = 32, MinWidth = 92, IsCancel = true, IsDefault = true };
        remove.SetResourceReference(StyleProperty, "JobAction");
        close.SetResourceReference(StyleProperty, "JobAction");
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is not IgnoreEntry sel) return;
            entries.Remove(sel);
            PackagePolicyStore.SaveIgnores(entries, profileDir);
            list.ItemsSource = entries.ToArray();
        };
        close.Click += (_, _) => Close();
        buttons.Children.Add(remove);
        buttons.Children.Add(close);
        body.Children.Add(buttons);

        AuxiliaryWindows.Prepare(this, surface);
    }
}

// MAINT-54 & MAINT-59: Confirmation dialog naming each package, manager, target version and fork/no-Restore wording.
internal sealed class PackageConfirmWindow : Window
{
#if DEBUG
    internal static Func<PackageOperationKind, IReadOnlyList<(PackageEntry Entry, string TargetVersion, bool IsFork)>, bool> AnswerForVerification;
#endif

    internal static bool Ask(Window owner, PackageOperationKind operation, IReadOnlyList<(PackageEntry Entry, string TargetVersion, bool IsFork)> items)
    {
#if DEBUG
        if (AnswerForVerification != null) return AnswerForVerification(operation, items);
#endif
        var dlg = new PackageConfirmWindow(owner, operation, items);
        return dlg.ShowDialog() == true;
    }

    PackageConfirmWindow(Window owner, PackageOperationKind operation, IReadOnlyList<(PackageEntry Entry, string TargetVersion, bool IsFork)> items)
    {
        Owner = owner;
        string verb = operation.ToString();
        Title = $"{verb} — Pathweft";
        Width = 520;
        MinWidth = 360;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var body = new StackPanel();
        var surface = new Border { Background = MainWindow.Tint(), Padding = new(20), Child = body };
        Content = surface;

        body.Children.Add(new TextBlock
        {
            Text = items.Count == 1 ? $"{verb} {items[0].Entry.Name}?" : $"{verb} {items.Count} packages?",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });

        string noteText = operation == PackageOperationKind.Uninstall
            ? "Each package's own uninstaller runs one at a time. Pathweft cannot undo an uninstall (there is no Restore); reinstall from the package's source if you need it again."
            : "Operations run in the queue one at a time. Nothing updates by itself.";
        if (items.Any(i => i.IsFork))
            noteText += "\nWarning: one or more selected packages are marked as your fork.";
        var note = new TextBlock { Text = noteText, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 10) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        body.Children.Add(note);

        var list = new StackPanel();
        foreach (var (entry, ver, isFork) in items)
        {
            string verPart = !string.IsNullOrWhiteSpace(ver) ? $" → {ver}" : (entry.Version.Length > 0 ? $" ({entry.Version})" : "");
            string forkPart = isFork ? " · Marked as your fork" : "";
            var line = new TextBlock { Text = $"{entry.Name} [{entry.Id}] · {entry.ManagerName}{verPart}{forkPart}", TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 2) };
            list.Children.Add(line);
        }
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) };
        var ok = new Button { Content = verb, MinHeight = 34, MinWidth = 100, Margin = new(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", MinHeight = 34, MinWidth = 92, IsCancel = true, IsDefault = true };
        ok.SetResourceReference(StyleProperty, "JobAction");
        cancel.SetResourceReference(StyleProperty, "JobAction");
        ok.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);

        AuxiliaryWindows.Prepare(this, surface);
        Loaded += (_, _) => cancel.Focus();
    }
}
