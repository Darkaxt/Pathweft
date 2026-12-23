using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Thermals;

// MOVE-02 (docs/TOOLKIT.md): Settings, Laptop, Import from Lenovo Legion Toolkit: what was found, the choice, and what became of it.
internal sealed partial class LaptopView
{
    readonly StackPanel toolkitParts = new(), toolkitLines = new();
    StackPanel toolkitImport;
    bool importing;

#if DEBUG
    internal Task LastImportForVerification { get; private set; } = Task.CompletedTask;
    internal bool ToolkitImportShownForVerification => toolkitImport.Visibility == Visibility.Visible;
    internal CheckBox[] ToolkitPartsForVerification => toolkitParts.Children.OfType<CheckBox>().ToArray();
    internal string[] ToolkitLinesForVerification => toolkitLines.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
    internal void ShowToolkitImportForVerification() => ShowToolkitImport();
    internal void PressToolkitForVerification(string name) => toolkitImport.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).Concat(toolkitParts.Children.OfType<Button>()).First(b => (string)b.Content == name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
#endif

    void BuildToolkitImport()
    {
        var find = Action("Import…", () => _ = FindToolkitAsync());
        toolkitImport = Section("Lenovo Legion Toolkit", new StackPanel { Children = { find, toolkitParts, toolkitLines } });
        AutomationProperties.SetName(find, "Import from Lenovo Legion Toolkit");
        toolkitImport.Visibility = Visibility.Collapsed;
        page.Children.Add(toolkitImport);
    }

    static Button Action(string name, Action run)
    {
        var b = new Button { Content = name, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 4) };
        b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        b.Click += (_, _) => run();
        return b;
    }

    void ShowToolkitImport() => toolkitImport.Visibility = ToolkitImport.Present ? Visibility.Visible : Visibility.Collapsed;

    async Task FindToolkitAsync()
    {
        if (importing) return;
        toolkitLines.Children.Clear();
        toolkitParts.Children.Clear();
        var found = await Task.Run(ToolkitImport.Find);
        toolkitParts.Children.Clear();
        foreach (var p in found)
        {
            var box = new CheckBox { Content = p.Found.Length > 0 ? $"{p.Name}: {p.Found}" : p.Name, Tag = p.Id, IsChecked = p.Readable, IsEnabled = p.Readable, Margin = new(0, 3, 0, 3) };
            AutomationProperties.SetName(box, p.Name);
            toolkitParts.Children.Add(box);
        }
        if (found.Any(p => p.Readable))
            toolkitParts.Children.Add(Action("Import the chosen", () =>
            {
                var task = TakeToolkitAsync(toolkitParts.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToArray());
#if DEBUG
                LastImportForVerification = task;
#endif
            }));
        else ToolkitLine("Nothing to import was found.");
    }

    async Task TakeToolkitAsync(string[] ids)
    {
        if (importing || ids.Length == 0) return;
        importing = true;
        toolkitParts.IsEnabled = false;
        toolkitLines.Children.Clear();
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            string[] lines = await Task.Run(() => ToolkitImport.TakeAsync(ids, cancel.Token));
            toolkitParts.Children.Clear();
            foreach (string line in lines) ToolkitLine(line);
        }
        catch (OperationCanceledException) { ToolkitLine("The hardware service did not answer in time."); }
        finally { importing = false; toolkitParts.IsEnabled = true; }
        ShowHelperOptions();
        RefreshSpecialKeys();
        await RefreshAsync();
    }

    void ToolkitLine(string text)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 2) };
        AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        toolkitLines.Children.Add(line);
    }
}
