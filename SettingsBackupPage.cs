using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

// MOVE-03 (docs/TOOLKIT.md): Settings, Data and reset: Back up and Restore. Either one first lists its groups here.
internal sealed class SettingsBackupPage : ContentControl
{
    readonly MainWindow main;
    readonly StackPanel choices = new();
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };

#if DEBUG
    internal Func<string> PathForVerification;
    internal Func<string, string, bool> ConfirmForVerification;
    internal Action<Dictionary<string, string>> RestoreForVerification;
    internal CheckBox[] ChoicesForVerification => choices.Children.OfType<CheckBox>().ToArray();
    internal string StatusForVerification => status.Text;
    internal void PressForVerification(string name) => Buttons().First(b => (string)b.Content == name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    IEnumerable<Button> Buttons() => ((StackPanel)Content).Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Button>().Concat(p.Children.OfType<Panel>().SelectMany(x => x.Children.OfType<Button>())));
#endif

    internal SettingsBackupPage(MainWindow main)
    {
        this.main = main;
        Focusable = false;
        AutomationProperties.SetName(this, "Back up settings");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        var bar = new WrapPanel();
        bar.Children.Add(Plain("Back up…", ChooseBackup));
        bar.Children.Add(Plain("Restore…", ChooseRestore));
        Content = new StackPanel { Children = { bar, choices, status } };
        if (SettingsBackup.TakeResult() is { } last) status.Text = last.Message;
    }

    static Button Plain(string name, Action run)
    {
        var b = new Button { Content = name, Padding = new(12, 6, 12, 6), Margin = new(0, 0, 8, 0) };
        b.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(b, name.TrimEnd('…') + " settings");
        b.Click += (_, _) => run();
        return b;
    }

    void Show(SettingsBackup.Group[] groups, bool all, string go, Action<string[]> run)
    {
        choices.Children.Clear();
        status.Text = "";
        foreach (var g in groups)
        {
            var box = new CheckBox { Content = g.Name, Tag = g.Id, IsChecked = all || g.Chosen, Margin = new(0, 6, 0, 0) };
            AutomationProperties.SetName(box, g.Name);
            choices.Children.Add(box);
        }
        var bar = new WrapPanel { Margin = new(0, 8, 0, 0) };
        bar.Children.Add(Plain(go, () =>
        {
            string[] ids = choices.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToArray();
            if (ids.Length == 0) { status.Text = "Choose at least one."; return; }
            try { run(ids); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = ex.Message; }
        }));
        bar.Children.Add(Plain("Cancel", () => { choices.Children.Clear(); status.Text = ""; }));
        choices.Children.Add(bar);
    }

    void ChooseBackup()
    {
        Settings.Save(); // the file follows the window
        Show(SettingsBackup.Present(Settings.Dir), false, "Save file…", ids =>
        {
            if (Pick(save: true) is not { } path) return;
            SettingsBackup.Save(Settings.Dir, ids, path);
            choices.Children.Clear();
            status.Text = "Saved as " + path;
        });
    }

    void ChooseRestore()
    {
        choices.Children.Clear();
        try
        {
            if (Pick(save: false) is not { } path) return;
            var backup = SettingsBackup.Read(path);
            Show(SettingsBackup.GroupsIn(backup), true, "Restore and restart…", ids =>
            {
                string names = string.Join("\n", SettingsBackup.Groups.Where(g => ids.Contains(g.Id)).Select(g => g.Name));
                if (!Confirm("Restore these settings?", $"From {backup.Created.ToLocalTime():g}:\n{names}\n\nPathweft restarts. The settings of now are kept in a folder beside them.")) return;
                var files = SettingsBackup.Chosen(backup, ids);
#if DEBUG
                if (RestoreForVerification != null) { RestoreForVerification(files); return; }
#endif
                SettingsBackup.Start(main, files);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = ex.Message; }
    }

    bool Confirm(string question, string detail)
    {
#if DEBUG
        if (ConfirmForVerification != null) return ConfirmForVerification(question, detail);
#endif
        return PromptDialog.Choose(Window.GetWindow(this), question, detail, "Restore", "Cancel") == 0;
    }

    string Pick(bool save)
    {
#if DEBUG
        if (PathForVerification != null) return PathForVerification();
#endif
        const string filter = "Pathweft settings (*.json)|*.json";
        Microsoft.Win32.FileDialog dialog = save
            ? new Microsoft.Win32.SaveFileDialog { Title = "Back up Pathweft's settings", Filter = filter, FileName = $"Pathweft settings {DateTime.Now:yyyy-MM-dd}.json" }
            : new Microsoft.Win32.OpenFileDialog { Title = "Restore Pathweft's settings", Filter = filter };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }
}
