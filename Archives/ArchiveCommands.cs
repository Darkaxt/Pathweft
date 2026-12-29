using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

public partial class MainWindow
{
    Job lastArchiveJob;
    Task archiveOpenCompletion = Task.CompletedTask;
    List<Entry> ArchiveSelection(PaneView pane) => pane.Selected;
    Job SubmitArchiveEdit(IEnumerable<string> sources, string destination, string description, Action<Job> work) =>
        TrackSubmittedJob(Ferry.Submit(sources, destination, false, work, description));

    void OpenFromArchive(PaneView pane, Entry entry) => archiveOpenCompletion = OpenArchiveEntry(pane, entry);
#if DEBUG
    internal Func<string, Process> ArchiveConsumerForVerification = null;
#endif
    async Task OpenArchiveEntry(PaneView pane, Entry entry, bool editor = false)
    {
        if ((entry.InArchive ? PaneView.ArchiveHolding(entry) : pane.ArchiveRoot) is not { } at) return; // ARCS-06: a search result says itself where it lies
        if (!ArchivePasswords(new[] { entry.Path })) return;
        entry.Message="";
        ArchiveContent.Lease copy = null;
        try
        {
            var hit = ArchiveHitSnapshot.From(entry);
            copy = await Task.Run(() =>
            {
                using var held = hit == null ? null : new FileStream(hit.Archive, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (hit != null) ArchiveHitSnapshot.RequireCurrent(hit.Archive, [hit]);
                return ArchiveContent.Extract(at.Archive, new[] { entry.Name }, at.Inner, "opened file");
            });
            if (editor) EditorWindow.Open(copy.File);
            else if (Settings.InternalEditor && !Runnable.Contains(Path.GetExtension(copy.File)) && EditorWindow.TryOpen(copy.File)) { }
            else
            {
#if DEBUG
                if (ArchiveConsumerForVerification != null) ArchiveConsumerForVerification(copy.File);
                else
#endif
                Process.Start(new ProcessStartInfo(copy.File) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(copy.File) });
            }
            Status.Text = "Opened an extracted copy. Changes are not written into the archive. Release it after closing its app in Settings → Archive working copies.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { copy?.Dispose(); entry.Message = "Could not open archive entry: " + ex.Message; }
    }
    void DeleteFromArchive(PaneView pane)
    {
        if (pane.ArchiveRoot is not { } at || pane.Selected.Count == 0) return;
        if (Archive.ChangeReason(at.Archive) is { Length: > 0 } reason) { Status.Text = reason; return; }
        if (PromptDialog.Choose(this, $"Delete {pane.Selected.Count} item(s) from {Path.GetFileName(at.Archive)}?", "The original archive is replaced only after the staged edit is verified. Deleted entries do not go to the Recycle Bin.", "Delete", "Cancel") != 0) return;
        var names = pane.Selected.Select(e => e.Name).ToArray();
        SubmitArchiveEdit(pane.Selected.Select(e => e.Path), pane.Dir, "Delete archive entries", job => Archive.Delete(at.Archive, names, at.Inner, job));
    }
    void ArchivePassword(PaneView pane)
    {
        if (pane.ArchiveRoot is { } at && AskArchivePassword(at.Archive)) pane.Refresh();
    }
    /// As Explorer: the password is asked when an encrypted entry is about to be read, not beforehand.
    /// False when it was needed and not given.
    bool ArchivePasswords(IEnumerable<string> paths)
    {
        foreach (var group in paths.Select(PaneView.ArchiveOf).Where(a => a is { Inner.Length: > 0 }).Select(a => a.Value).GroupBy(a => a.Archive, StringComparer.OrdinalIgnoreCase))
            if (Archive.NeedsPassword(group.Key, group.Select(a => a.Inner)) && !AskArchivePassword(group.Key)) return false;
        return true;
    }
#if DEBUG
    /// Verification answers the password prompt instead of a person: the password, or null for Cancel.
    internal Func<string, string> ArchivePasswordAnswerForVerification;
    /// Whether the last prompt said the previous password did not work.
    internal bool ArchivePasswordWrongForVerification;
#endif
    /// `wrong`: the password tried last did not open it (ARCHIVE-15); the dialog says so.
    bool AskArchivePassword(string archive, bool wrong = false)
    {
#if DEBUG
        ArchivePasswordWrongForVerification = wrong;
        if (ArchivePasswordAnswerForVerification is { } answer)
        {
            if (answer(archive) is not { Length: > 0 } answered) return false;
            Archive.SetPassword(archive, answered); return true;
        }
#endif
        var password = new PasswordBox { Name = "ArchivePassword", Margin = new(0, 12, 0, 12) };
        password.SetResourceReference(FrameworkElement.StyleProperty, "SettingsSecret");
        var open = new Button { Name = "ArchivePasswordOpen", Content = "OK", Style = (Style)FindResource("Ghost"), IsDefault = true, Padding = new(12, 6, 12, 6) };
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(new TextBlock { Text = "Password for " + Path.GetFileName(archive), TextWrapping = TextWrapping.Wrap });
        if (wrong)
        {
            var retry = new TextBlock { Name = "ArchivePasswordWrong", Text = "That password didn't work. Try again.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
            retry.SetResourceReference(TextBlock.ForegroundProperty, "TransferError");
            panel.Children.Add(retry);
        }
        var note = new TextBlock { Text = "Kept only in memory for this session. Editing depends on the archive's preservation capabilities.", TextWrapping = TextWrapping.Wrap };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        panel.Children.Add(password); panel.Children.Add(note); panel.Children.Add(open);
        var root = new Grid { Background = Tint() };
        root.Children.Add(panel);
        var dialog = new Window { Owner = this, Title = "Archive password", Content = root, Width = 440, SizeToContent = SizeToContent.Height, Background = System.Windows.Media.Brushes.Transparent, Foreground = Foreground, FontFamily = FontFamily, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        AuxiliaryWindows.Prepare(dialog, root);
        dialog.SourceInitialized += (_, _) => ApplyAcrylic(dialog);
        System.Windows.Automation.AutomationProperties.SetName(password, "Archive password");
        dialog.Loaded += (_, _) =>
        {
#if DEBUG
            if (HiddenTrialPresentation.Enabled) return;
#endif
            password.Focus();
        };
#if DEBUG
        HiddenTrialPresentation.Prepare(dialog);
#endif
        open.Click += (_, _) => dialog.DialogResult = true;
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) dialog.Close(); };
        bool given = dialog.ShowDialog() == true && password.Password.Length > 0;
        if (given) Archive.SetPassword(archive, password.Password);
        password.Clear();
        return given;
    }
    Window archiveCopiesWindow;
    Action refreshArchiveCopies;
    static System.Windows.Media.Transform ArchiveTextScale() => Settings.TextScale > 1 ? new System.Windows.Media.ScaleTransform(Settings.TextScale, Settings.TextScale) : null;
    void ApplyArchiveAppearance()
    {
        if (archiveCopiesWindow?.Content is FrameworkElement content) content.LayoutTransform = ArchiveTextScale();
    }
    internal void ShowArchiveWorkingCopies()
    {
        if (archiveCopiesWindow != null) { refreshArchiveCopies(); archiveCopiesWindow.Show(); return; }
        var list = new StackPanel();
        var panel = new DockPanel { Margin = new(20) };
        var description = new TextBlock { Text = "Archive working copies\nCopies given to other apps are released automatically: an hour after a copy or drag, a day after an opened file last changed, and never while a program holds them open. Release one sooner here once the app using it is closed. Changes to a copy are not written back to its archive.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) };
        DockPanel.SetDock(description, Dock.Top); panel.Children.Add(description);
        panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var window = archiveCopiesWindow = new Window { Owner = this, Title = "Archive working copies", Width = 760, Height = 540, MinWidth = 420, MinHeight = 320, Content = panel, Background = Hex("#161B24"), Foreground = Foreground, FontFamily = FontFamily, ShowInTaskbar = false };
#if DEBUG
        HiddenTrialPresentation.Prepare(window);
#endif
        void RefreshCopies()
        {
            list.Children.Clear();
            foreach (var record in ArchiveContent.Retained())
            {
                var row = new StackPanel { Margin = new(0, 4, 0, 16) };
                var label = new TextBlock { Text = record.Purpose + " · " + record.Source + "\n" + string.Join(", ", record.Files.Select(f => f.StartsWith("data\\", StringComparison.Ordinal) ? f[5..] : f)), TextWrapping = TextWrapping.Wrap };
                var release = new Button { Content = "Mark closed and release", Tag = record, Style = (Style)FindResource("Ghost"), Padding = new(10, 6, 10, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 0) };
                release.Click += (_, _) =>
                {
                    try
                    {
                        string directory = ArchiveContent.Location(record);
                        if (record.Files.Any(f => EditorWindow.OwnsArchiveCopy(Path.Combine(directory, f)))) throw new IOException("Close the editor tab before releasing this copy.");
                        ArchiveContent.Release(record); RefreshCopies();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { label.Text = ex.Message; }
                };
                row.Children.Add(label); row.Children.Add(release); list.Children.Add(row);
            }
            if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = "No retained archive working copies." });
        }
        refreshArchiveCopies = RefreshCopies;
        window.Closed += (_, _) => { archiveCopiesWindow = null; refreshArchiveCopies = null; };
        ApplyArchiveAppearance(); RefreshCopies(); window.Show();
    }
}
