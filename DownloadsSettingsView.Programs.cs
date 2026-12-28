using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FileExplorer;

// PROG-09 (docs/DOWNLOADS-PROGRAMS.md): the programs that may add downloads without a review, and the folders they may use.
internal sealed partial class DownloadsSettingsView
{
    readonly StackPanel programsPanel = new();

    void BuildProgramsSection() => optionsPanel.Children.Add(programsPanel.Does("settings.programs"));

    /// Shown only while there is one: a program gets on the list through its own review.
    void ShowPrograms()
    {
        programsPanel.Children.Clear();
        var list = new AllowedPrograms(Client);
        var programs = list.List();
        if (programs.Length == 0) return;
        SectionHeading("Allowed programs", programsPanel);
        foreach (var p in programs)
        {
            var head = ProgramRow(p.Name, "Remove", $"Remove {p.Name} from the allowed programs", () => list.Remove(p.Id));
            head.ToolTip = p.Exe ?? "The program's file was not known when it was allowed";
            programsPanel.Children.Add(head);
            foreach (string folder in p.Folders ?? [])
            {
                var row = ProgramRow(folder, "Remove folder", $"{p.Name} may no longer use {folder}", () => list.SetFolders(p.Id, all => [.. all.Where(f => f != folder)]));
                row.Margin = new Thickness(22, 2, 0, 2);
                programsPanel.Children.Add(row);
            }
            var add = Small("Add folder…", $"Add a folder {p.Name} may use", () =>
            {
                var d = new OpenFolderDialog { Title = $"A folder {p.Name} may download into without asking" };
                if (d.ShowDialog(window) == true && !string.IsNullOrWhiteSpace(d.FolderName)) list.SetFolders(p.Id, all => all.Contains(d.FolderName, StringComparer.OrdinalIgnoreCase) ? all : [.. all, d.FolderName]);
            });
            var pattern = Small("Add pattern…", $"Add a folder pattern {p.Name} may use", () => AddPattern(list, p));
            pattern.Margin = new Thickness(6, 0, 0, 0);
            programsPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 2, 0, 6), Children = { add, pattern } });
            var rights = new StackPanel { Margin = new Thickness(22, 0, 0, 8) };
            foreach (var one in DownloadChangeWindow.RightBoxes(p.Rights, change => Try(() => list.SetRights(p.Id, change)))) rights.Children.Add(one);
            programsPanel.Children.Add(rights);
        }
    }

    /// PROG-12: asked again, with what is wrong, until it can be used or the question is closed.
    void AddPattern(AllowedPrograms list, AllowedProgram p)
    {
        string text = (p.Folders ?? []).FirstOrDefault() ?? "", wrong = null;
        while (true)
        {
            text = AskPattern(p.Name, wrong, text);
            if (text == null) return;
            (string kept, wrong) = FolderPattern.Read(text);
            if (wrong != null) continue;
            list.SetFolders(p.Id, all => all.Contains(kept, StringComparer.OrdinalIgnoreCase) ? all : [.. all, kept]);
            return;
        }
    }

    string AskPattern(string program, string wrong, string text)
    {
#if DEBUG
        if (AskPatternForVerification != null) return AskPatternForVerification(wrong);
#endif
        return PromptDialog.Ask(window, "Folder pattern", (wrong == null ? "" : wrong + "\n\n") + $"{program} may download without asking into every folder this matches, and into the folders inside them. * stands for any part of one folder's name, for example D:\\Staging\\Job-*.", text, "Add");
    }

    DockPanel ProgramRow(string text, string action, string name, Action does)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var button = Small(action, name, does);
        button.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return row;
    }

    Button Small(string text, string name, Action does)
    {
        var b = new Button { Content = text }.Does("owner:programs");
        b.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => Try(does);
        return b;
    }

    void Try(Action does)
    {
        try { does(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = "The allowed programs were not changed: " + ex.Message; _ = RefreshStateAsync(); }
        ShowPrograms();
    }

#if DEBUG
    internal Func<string, string> AskPatternForVerification;
    internal string[] ProgramsForVerification => [.. programsPanel.Children.OfType<DockPanel>().Select(r => r.Children.OfType<TextBlock>().First().Text)];
    internal void PressForVerification(string name) => programsPanel.Children.OfType<Panel>().SelectMany(r => r.Children.OfType<Button>()).First(b => AutomationProperties.GetName(b) == name)
        .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
#endif
}
