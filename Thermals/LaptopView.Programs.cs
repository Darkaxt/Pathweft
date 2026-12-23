using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Thermals;

// MOVE-01 (docs/TOOLKIT.md): Settings, Laptop, Lenovo's programs: the installed ones, each with its state and one button.
internal sealed partial class LaptopView
{
    readonly StackPanel programRows = new();
    readonly WrapPanel programResult = new() { Margin = new(0, 2, 0, 0) };
    StackPanel programs;
    bool programsBusy;

#if DEBUG
    internal Task LastProgramForVerification { get; private set; } = Task.CompletedTask;
    internal Task ShowProgramsForVerification() => ShowProgramsAsync();
    internal bool ProgramsShownForVerification => programs.Visibility == Visibility.Visible;
    internal Button ProgramForVerification(string id) => programRows.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<StackPanel>()).SelectMany(p => p.Children.OfType<Button>()).FirstOrDefault(b => (b.Tag as LenovoPrograms.Status)?.Program.Id == id);
    internal string ProgramResultForVerification => string.Join("; ", programResult.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text));
#endif

    void BuildPrograms()
    {
        programs = Section("Lenovo's programs", new StackPanel { Children = { programRows, programResult } });
        programs.Visibility = Visibility.Collapsed;
        page.Children.Add(programs);
    }

    async Task ShowProgramsAsync()
    {
        if (programsBusy) return;
        programsBusy = true;
        try { ShowPrograms(await Task.Run(LenovoPrograms.Installed)); }
        catch (Exception ex) when (ProgramError(ex)) { programs.Visibility = Visibility.Visible; SayProgram([ex.Message], "RiskHigh"); }
        finally { programsBusy = false; }
    }

    void ShowPrograms(LenovoPrograms.Status[] installed)
    {
        programs.Visibility = installed.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        programRows.Children.Clear();
        foreach (var s in installed)
        {
            var side = new StackPanel { Orientation = Orientation.Horizontal };
            var state = new TextBlock { Text = s.On ? "On" : "Off", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
            state.SetResourceReference(TextBlock.ForegroundProperty, s.On ? "NetworkAllowed" : "Muted");
            side.Children.Add(state);
            // Turned off elsewhere: nothing was noted, so there is nothing Pathweft could put back.
            // Both after a Turn off that some part refused: the rest can be tried again, or everything put back.
            foreach (bool off in new[] { true, false }.Where(off => off ? s.On : s.Noted))
            {
                var button = new Button { Content = off ? "Turn off…" : "Turn on", Tag = s, MinWidth = 90, Margin = new(0, 0, off && s.Noted ? 6 : 0, 0), ToolTip = off ? "Stops it and keeps it from starting; it stays installed" : "Puts back the state it had before Pathweft turned it off" };
                button.SetResourceReference(StyleProperty, "AuxiliaryAction");
                AutomationProperties.SetName(button, (off ? "Turn off " : "Turn on ") + s.Program.Name);
                button.Click += (_, _) => { var task = SwitchProgramAsync(s, off);
#if DEBUG
                    LastProgramForVerification = task;
#endif
                };
                side.Children.Add(button);
            }
            programRows.Children.Add(Row(s.Program.Name, side));
        }
    }

    async Task SwitchProgramAsync(LenovoPrograms.Status s, bool off)
    {
        if (programsBusy) return;
        if (off)
        {
            var parts = s.Parts.Where(p => !LenovoPrograms.IsOff(p)).Select(LenovoPrograms.Describe).Append("Its open programs");
            if (Choose($"Turn off {s.Program.Name}?", "These are stopped and no longer start by themselves:\n" + string.Join("\n", parts) + "\n\nNothing is uninstalled. Turn on puts back the state of now.", "Turn off", "Cancel") != 0) return;
        }
        programsBusy = true;
        programRows.IsEnabled = false;
        try
        {
            var r = off ? await LenovoPrograms.TurnOffAsync(s.Program) : await LenovoPrograms.TurnOnAsync(s.Program);
            if (r.Failed.Length > 0) SayProgram([$"{s.Program.Name}: not everything changed", .. r.Failed], "TransferWarn");
            else SayProgram([$"{s.Program.Name} is {(off ? "off" : "as it was")}"], "NetworkAllowed");
        }
        catch (Exception ex) when (ProgramError(ex)) { SayProgram([ex.Message], "RiskHigh"); }
        finally { programsBusy = false; programRows.IsEnabled = true; }
        await ShowProgramsAsync();
    }

    static bool ProgramError(Exception ex) => ex is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or JsonException or Win32Exception or COMException or ArgumentException or System.Security.SecurityException;

    void SayProgram(string[] lines, string tone)
    {
        programResult.Children.Clear();
        foreach (string line in lines) programResult.Children.Add(PerformanceDetailBar.Chip(line, tone));
    }
}
