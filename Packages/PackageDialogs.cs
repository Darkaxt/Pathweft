using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace FileExplorer;

// Shared Pathweft dialog chrome cloning SettingsWindow.xaml and NetworkMigration.cs (App.xaml styles only).
internal static class PackageDialogChrome
{
    internal static (Grid Root, StackPanel Body) BuildShell(Window window, Window owner, string title, double width, double minWidth, bool resizable = false)
    {
        window.Owner = owner;
        window.Title = title;
        window.Width = width;
        window.MinWidth = minWidth;
        window.SizeToContent = SizeToContent.Height;
        window.ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
        window.WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        window.ShowInTaskbar = false;

        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "Palette.B30A0D13");

        var body = new StackPanel();
        var card = new Border { Margin = new(16), Child = body };
        card.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryCard");
        root.Children.Add(card);
        window.Content = root;

        AuxiliaryWindows.Prepare(window, root, scaleContent: true);
        window.SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(window);
#if DEBUG
        HiddenTrialPresentation.Prepare(window);
#endif
        return (root, body);
    }

    internal static TextBlock Heading(string text)
    {
        var tb = new TextBlock { Text = text };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryHeading");
        return tb;
    }

    internal static TextBlock Hint(string text, Thickness? margin = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = margin ?? new(0, 0, 0, 10),
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        return tb;
    }

    internal static TextBlock FieldLabel(string text, Thickness? margin = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Margin = margin ?? new(0, 6, 0, 4),
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return tb;
    }

    // AuxiliaryField + Bare TextBox with hint overlay: matches Pathweft dark and light themes without white Win32 boxes.
    internal static (Border Frame, TextBox Box) FieldInput(string placeholder, string initialText = "", double minWidth = 160, string automationName = null)
    {
        var frame = new Border { MinWidth = minWidth, MinHeight = 32 };
        frame.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryField");

        var grid = new Grid();
        var box = new TextBox
        {
            Text = initialText ?? "",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new(0),
        };
        box.SetResourceReference(FrameworkElement.StyleProperty, "Bare");
        box.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Palette.E8EEF6");
        if (!string.IsNullOrEmpty(automationName)) AutomationProperties.SetName(box, automationName);

        var hint = new TextBlock
        {
            Text = placeholder,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");

        box.TextChanged += (_, _) => hint.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        box.GotKeyboardFocus += (_, _) => frame.SetResourceReference(Border.BorderBrushProperty, "AccentEdge");
        box.LostKeyboardFocus += (_, _) => frame.SetResourceReference(Border.BorderBrushProperty, "Palette.16FFFFFF");

        grid.Children.Add(box);
        grid.Children.Add(hint);
        frame.Child = grid;
        return (frame, box);
    }

    internal static Button PrimaryButton(string content, Action onClick, bool isDefault = false)
    {
        var btn = new Button { Content = content, IsDefault = isDefault };
        btn.SetResourceReference(FrameworkElement.StyleProperty, "DialogPrimary");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    internal static Button SecondaryButton(string content, Action onClick, bool isCancel = false, bool isDefault = false)
    {
        var btn = new Button { Content = content, IsCancel = isCancel, IsDefault = isDefault };
        btn.SetResourceReference(FrameworkElement.StyleProperty, "DialogSecondary");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    internal static ListView DialogTable(double height, string automationName)
    {
        var lv = new ListView
        {
            Height = height,
            Margin = new(0, 4, 0, 10),
            BorderThickness = new(0),
            Background = Brushes.Transparent,
        };
        lv.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        AutomationProperties.SetName(lv, automationName);
        return lv;
    }
}

// MAINT-55: Package install/update options dialog (cloned from SettingsWindow / NetworkMigration styles).
internal sealed partial class PackageOptionsWindow : Window
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,79}$")]
    private static partial Regex VersionRegex();

    readonly ComboBox scopeCombo = new() { MinWidth = 200, Margin = new(0, 0, 0, 8) };
    readonly ComboBox versionCombo = new() { MinWidth = 200, Margin = new(0, 0, 0, 6) };
    readonly TextBox customVersionBox;
    readonly ComboBox archCombo = new() { MinWidth = 200, Margin = new(0, 0, 0, 8) };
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
        var (_, body) = PackageDialogChrome.BuildShell(this, owner, $"{actionTitle} — {entry.Name}", width: 480, minWidth: 360);

        body.Children.Add(PackageDialogChrome.Heading($"{actionTitle} · {entry.Name}"));
        body.Children.Add(PackageDialogChrome.Hint($"{entry.ManagerName} · {entry.Id}"));

        if (caps.SupportsScope)
        {
            body.Children.Add(PackageDialogChrome.FieldLabel("Scope", new(0, 2, 0, 4)));
            scopeCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
            scopeCombo.ItemsSource = new[] { "Default", "User", "Machine" };
            scopeCombo.SelectedItem = current.Scope.ToString();
            AutomationProperties.SetName(scopeCombo, "Install scope");
            body.Children.Add(scopeCombo);
        }

        var (customVerFrame, customVerInput) = PackageDialogChrome.FieldInput("Custom version (blank for latest)", current.Version ?? "", minWidth: 200, automationName: "Target version");
        customVersionBox = customVerInput;
        if (caps.SupportsCustomVersion)
        {
            body.Children.Add(PackageDialogChrome.FieldLabel("Version"));
            if (versions is { Length: > 0 })
            {
                versionCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
                var choices = new[] { "Latest (default)" }.Concat(versions).ToArray();
                versionCombo.ItemsSource = choices;
                versionCombo.SelectedItem = !string.IsNullOrWhiteSpace(current.Version) && versions.Contains(current.Version) ? current.Version : "Latest (default)";
                versionCombo.SelectionChanged += (_, _) =>
                {
                    if (versionCombo.SelectedItem is string s)
                        customVersionBox.Text = s == "Latest (default)" ? "" : s;
                };
                AutomationProperties.SetName(versionCombo, "Available versions");
                body.Children.Add(versionCombo);
            }
            customVerFrame.Margin = new(0, 0, 0, 8);
            body.Children.Add(customVerFrame);
        }

        if (caps.SupportsArch)
        {
            body.Children.Add(PackageDialogChrome.FieldLabel("Architecture"));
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

        var footer = new DockPanel { Margin = new(0, 14, 0, 0), LastChildFill = false };
        var reset = PackageDialogChrome.SecondaryButton("Reset", () =>
        {
            scopeCombo.SelectedIndex = 0;
            if (versionCombo.Items.Count > 0) versionCombo.SelectedIndex = 0;
            customVersionBox.Text = "";
            if (archCombo.Items.Count > 0) archCombo.SelectedIndex = 0;
            runAdmin.IsChecked = false;
            interactive.IsChecked = false;
            skipHash.IsChecked = false;
            prerelease.IsChecked = false;
            WasReset = true;
        });
        DockPanel.SetDock(reset, Dock.Left);
        footer.Children.Add(reset);

        var cancel = PackageDialogChrome.SecondaryButton("Cancel", () => DialogResult = false, isCancel: true);
        cancel.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);

        var ok = PackageDialogChrome.PrimaryButton("Run", () =>
        {
            string ver = (customVersionBox.Text ?? "").Trim();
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
        }, isDefault: true);
        DockPanel.SetDock(ok, Dock.Right);
        footer.Children.Add(ok);

        body.Children.Add(footer);
    }
}

// MAINT-58: Editable "My forks" dialog (cloned from SettingsWindow / NetworkMigration styles).
internal sealed class MyForksWindow : Window
{
    List<ForkEntry> entries;
    readonly ListView list;
    readonly ComboBox managerBox = new() { MinWidth = 130, Margin = new(0, 0, 8, 8) };
    readonly TextBox idBox, folderBox, noteBox;
    readonly string profileDir;
    // Issue 126: set when the stored list can't be read; editing and saving are then disabled.
    internal string LoadProblem { get; } = "";

    internal MyForksWindow(Window owner, ForkEntry prefill = null, string profileDir = null)
    {
        this.profileDir = profileDir;
        try { entries = [.. PackagePolicyStore.LoadForks(profileDir)]; }
        catch (ForkPolicyUnreadableException ex)
        {
            entries = [];
            LoadProblem = ex.Message;
        }

        var (_, body) = PackageDialogChrome.BuildShell(this, owner, "My forks — Pathweft", width: 760, minWidth: 460);

        body.Children.Add(PackageDialogChrome.Heading("My forks"));
        body.Children.Add(PackageDialogChrome.Hint(
            "Packages matching an entry here are never offered on Updates and Pathweft refuses to install or update them. Stored in your Pathweft profile only."));
        if (LoadProblem.Length > 0)
            body.Children.Add(PackageDialogChrome.Hint(
                char.ToUpperInvariant(LoadProblem[0]) + LoadProblem[1..] + ". Installs and updates wait until it can be read. Editing is off so your rules aren't replaced; close other programs using it or fix the file, then open My forks again."));

        list = PackageDialogChrome.DialogTable(200, "My forks list");
        var gv = new GridView { AllowsColumnReorder = false };
        gv.Columns.Add(new GridViewColumn { Header = "Manager", DisplayMemberBinding = new Binding("Manager"), Width = 110 });
        gv.Columns.Add(new GridViewColumn { Header = "Package ID", DisplayMemberBinding = new Binding("PackageId"), Width = 180 });
        gv.Columns.Add(new GridViewColumn { Header = "Install folder", DisplayMemberBinding = new Binding("InstallFolder"), Width = 220 });
        gv.Columns.Add(new GridViewColumn { Header = "Note", DisplayMemberBinding = new Binding("Note"), Width = 160 });
        list.View = gv;
        RefreshList();
        body.Children.Add(list);

        var form = new WrapPanel { Margin = new(0, 4, 0, 4) };
        managerBox.SetResourceReference(StyleProperty, "PreviewClipCombo");
        managerBox.ItemsSource = new[] { "Any" }.Concat(PackageManagerNames.All.Select(m => m.ToString())).ToArray();
        managerBox.SelectedItem = prefill?.Manager is { Length: > 0 } pm ? pm : "Any";
        AutomationProperties.SetName(managerBox, "Fork manager");

        var (idFrame, idInput) = PackageDialogChrome.FieldInput("Exact package ID", prefill?.PackageId ?? "", minWidth: 180, automationName: "Exact package ID");
        idBox = idInput;
        idFrame.Margin = new(0, 0, 8, 8);

        var (folderFrame, folderInput) = PackageDialogChrome.FieldInput("Install folder (optional)", prefill?.InstallFolder ?? "", minWidth: 210, automationName: "Install folder");
        folderBox = folderInput;
        folderFrame.Margin = new(0, 0, 8, 8);

        var browse = new Button { Content = "Browse…", MinHeight = 32, Margin = new(0, 0, 8, 8) };
        browse.SetResourceReference(StyleProperty, "DialogSecondary");
        browse.MinWidth = 84;
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = "Select fork install folder" };
            if (dlg.ShowDialog(this) == true) folderBox.Text = dlg.FolderName;
        };

        var (noteFrame, noteInput) = PackageDialogChrome.FieldInput("Note (optional)", prefill?.Note ?? "", minWidth: 180, automationName: "Note");
        noteBox = noteInput;
        noteFrame.Margin = new(0, 0, 8, 8);

        var add = PackageDialogChrome.PrimaryButton("Add", () =>
        {
            string id = idBox.Text.Trim(), folder = folderBox.Text.Trim(), note = noteBox.Text.Trim();
            if (id.Length == 0 && folder.Length == 0 || LoadProblem.Length > 0) return;
            string mgr = managerBox.SelectedItem as string ?? "Any";
            if (!Update(list =>
            {
                list.RemoveAll(e => e.Manager.Equals(mgr, StringComparison.OrdinalIgnoreCase) && e.PackageId.Equals(id, StringComparison.OrdinalIgnoreCase) && e.InstallFolder.Equals(folder, StringComparison.OrdinalIgnoreCase));
                list.Add(new(mgr, id, folder, note));
                return true;
            })) return;
            idBox.Clear(); folderBox.Clear(); noteBox.Clear();
        });
        add.MinWidth = 76;
        add.Margin = new(0, 0, 8, 8);

        var remove = PackageDialogChrome.SecondaryButton("Remove selected", () =>
        {
            if (list.SelectedItem is not ForkEntry selected || LoadProblem.Length > 0) return;
            Update(stored => stored.RemoveAll(e => e == selected) > 0);
        });
        remove.Margin = new(0, 0, 0, 8);

        form.Children.Add(managerBox);
        form.Children.Add(idFrame);
        form.Children.Add(folderFrame);
        form.Children.Add(browse);
        form.Children.Add(noteFrame);
        form.Children.Add(add);
        form.Children.Add(remove);
        form.IsEnabled = LoadProblem.Length == 0;
        body.Children.Add(form);

        // Audit issue 139: each change goes to the list as stored now (forks detected meanwhile stay) and the table shows it.
        bool Update(Func<List<ForkEntry>, bool> change)
        {
            try { entries = [.. PackagePolicyStore.UpdateForks(change, profileDir)]; }
            catch (ForkPolicyUnreadableException ex)
            {
                body.Children.Insert(2, PackageDialogChrome.Hint(char.ToUpperInvariant(ex.Message[0]) + ex.Message[1..] + ". Nothing was changed; close other programs using it or fix the file, then open My forks again."));
                form.IsEnabled = false;
                return false;
            }
            RefreshList();
            return true;
        }

        var footer = new DockPanel { Margin = new(0, 10, 0, 0), LastChildFill = false };
        var close = PackageDialogChrome.SecondaryButton("Close", Close, isCancel: true, isDefault: true);
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        body.Children.Add(footer);
    }

    void RefreshList() => list.ItemsSource = entries.ToArray();
}

// MAINT-59: Manage ignored updates dialog (cloned from SettingsWindow / NetworkMigration styles).
internal sealed class IgnoredUpdatesWindow : Window
{
    readonly List<IgnoreEntry> entries;
    readonly ListView list;
    readonly string profileDir;

    internal IgnoredUpdatesWindow(Window owner, string profileDir = null)
    {
        this.profileDir = profileDir;
        // Audit issue 152: an unreadable list is shown as such and never rewritten from here.
        entries = [.. PackagePolicyStore.TryLoadIgnores(out string problem, profileDir)];

        var (_, body) = PackageDialogChrome.BuildShell(this, owner, "Ignored updates — Pathweft", width: 640, minWidth: 400);

        body.Children.Add(PackageDialogChrome.Heading("Ignored updates"));
        body.Children.Add(PackageDialogChrome.Hint(problem.Length > 0
            ? char.ToUpperInvariant(problem[0]) + problem[1..] + ". Updates wait until it can be read; nothing here can change it until then."
            : "Updates covered by these rules are hidden and refused. Paused and skipped versions expire automatically."));

        list = PackageDialogChrome.DialogTable(220, "Ignored updates list");
        var gv = new GridView { AllowsColumnReorder = false };
        gv.Columns.Add(new GridViewColumn { Header = "Manager", DisplayMemberBinding = new Binding("Manager"), Width = 110 });
        gv.Columns.Add(new GridViewColumn { Header = "Package ID", DisplayMemberBinding = new Binding("PackageId"), Width = 220 });
        gv.Columns.Add(new GridViewColumn { Header = "Rule", DisplayMemberBinding = new Binding("Summary"), Width = 220 });
        list.View = gv;
        list.ItemsSource = entries.ToArray();
        body.Children.Add(list);

        var footer = new DockPanel { Margin = new(0, 10, 0, 0), LastChildFill = false };
        var remove = PackageDialogChrome.SecondaryButton("Remove", () =>
        {
            if (list.SelectedItem is not IgnoreEntry sel) return;
            var saved = PackagePolicyStore.UpdateIgnores(stored => stored.RemoveAll(i => i == sel) > 0, out string removeProblem, profileDir);
            if (saved == null)
            {
                MessageBox.Show(this, char.ToUpperInvariant(removeProblem[0]) + removeProblem[1..] + ". Nothing was changed.", "Ignored updates", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            entries.Clear();
            entries.AddRange(saved);
            list.ItemsSource = entries.ToArray();
        });
        remove.IsEnabled = problem.Length == 0;
        DockPanel.SetDock(remove, Dock.Left);
        footer.Children.Add(remove);

        var close = PackageDialogChrome.SecondaryButton("Close", Close, isCancel: true, isDefault: true);
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        body.Children.Add(footer);
    }
}

// MAINT-54 & MAINT-59: Confirmation dialog naming each package, manager, target version and fork/no-Restore wording.
// MAINT-94: each package is a row (name, a manager badge, the version as "installed → target", a "Your fork" pill and
// the Id muted under it); the fork warning is an amber callout.
internal sealed class PackageConfirmWindow : Window
{
    readonly StackPanel list = new();
#if DEBUG
    internal static Func<PackageOperationKind, IReadOnlyList<(PackageEntry Entry, string TargetVersion, bool IsFork)>, bool> AnswerForVerification;
    internal static PackageConfirmWindow BuildForVerification(Window owner, PackageOperationKind operation, IReadOnlyList<(PackageEntry Entry, string TargetVersion, bool IsFork)> items) => new(owner, operation, items);
    internal string[] RowsForVerification => MaintenanceDialogParts.Rows(list);
    internal string CalloutForVerification { get; private set; }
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
        string verb = operation.ToString();
        var (_, body) = PackageDialogChrome.BuildShell(this, owner, $"{verb} — Pathweft", width: 560, minWidth: 380);

        body.Children.Add(PackageDialogChrome.Heading(
            items.Count == 1 ? $"{verb} {items[0].Entry.Name}?" : $"{verb} {items.Count} packages?"));

        string noteText = operation == PackageOperationKind.Uninstall
            ? "Each package's own uninstaller runs one at a time. Pathweft cannot undo an uninstall (there is no Restore); reinstall from the package's source if you need it again."
            : "Operations run in the queue one at a time. Nothing updates by itself.";
        body.Children.Add(PackageDialogChrome.Hint(noteText));
        int forks = items.Count(i => i.IsFork);
        if (forks > 0)
        {
            string warning = items.Count == 1 ? "This package is marked as your fork." : forks == 1 ? "1 selected package is marked as your fork." : $"{forks} of the selected packages are marked as your fork.";
            warning += operation == PackageOperationKind.Uninstall ? " Uninstalling removes your build."
                : forks == 1 ? " Pathweft does not run it; the queue shows it as not run." : " Pathweft does not run them; the queue shows them as not run.";
            body.Children.Add(MaintenanceDialogParts.Callout(warning, "RiskCaution"));
#if DEBUG
            CalloutForVerification = warning;
#endif
        }

        foreach (var (entry, ver, isFork) in items)
        {
            var chips = new List<Border> { MaintenanceDialogParts.Pill(entry.ManagerName, "Muted") };
            string version = !string.IsNullOrWhiteSpace(ver) ? (entry.Version.Length > 0 ? $"{entry.Version} → {ver}" : $"→ {ver}") : entry.Version;
            if (version.Length > 0) chips.Add(MaintenanceDialogParts.Pill(version, "Accent"));
            if (isFork) chips.Add(MaintenanceDialogParts.Pill("Your fork", "RiskCaution"));
            list.Children.Add(MaintenanceDialogParts.Row(entry.Name, entry.Id,
                $"{entry.Name} [{entry.Id}] · {entry.ManagerName}" + (version.Length > 0 ? " · " + version : "") + (isFork ? " · Marked as your fork" : ""), [.. chips]));
        }
        var scroll = new ScrollViewer { Content = list, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(scroll, "Packages");
        body.Children.Add(scroll);

        var footer = new DockPanel { Margin = new(0, 14, 0, 0), LastChildFill = false };
        var cancel = PackageDialogChrome.SecondaryButton("Cancel", () => DialogResult = false, isCancel: true, isDefault: true);
        cancel.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);

        var ok = PackageDialogChrome.PrimaryButton(verb, () => DialogResult = true);
        DockPanel.SetDock(ok, Dock.Right);
        footer.Children.Add(ok);
        body.Children.Add(footer);

        Loaded += (_, _) => cancel.Focus();
    }
}
