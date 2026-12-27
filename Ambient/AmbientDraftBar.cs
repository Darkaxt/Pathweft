// AMB-52 (docs/AMBILIGHT-PARITY.md, "Drafts"): "Unsaved changes" with Save and Discard, for the heading of the Lights page and the top of
// the output's and the warm screen's settings. It is there only while there is something to save.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Ambient;

internal sealed class AmbientDraftBar : StackPanel
{
#if DEBUG
    /// Answers the question before a draft is lost.
    internal static Func<string, bool> AskForVerification;
    internal Button SaveForVerification => save;
    internal Button InsistForVerification => insist;
    internal Button DiscardForVerification => discard;
    internal string ReasonForVerification => Reason.Visibility == Visibility.Visible ? Reason.Text : null;
#endif

    readonly bool screen, asks;
    readonly AmbientDrafts all = AmbientDrafts.Shared;
    readonly Button save, insist, discard;
    string refused;
    bool quiet; // what the save itself changes takes no message away

    /// Why it was not saved or cannot be. The host has a place for it, below the row this stands in.
    internal TextBlock Reason { get; } = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed, Tag = SettingsWindow.NotHere };

    /// screen: the warm screen's draft, else that of the lights. asks: there is no Undo where this stands.
    internal AmbientDraftBar(bool screen, bool asks)
    {
        (this.screen, this.asks) = (screen, asks);
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Tag = SettingsWindow.NotHere; // nothing to find in the settings search
        Reason.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        string what = screen ? "the changes to the warm screen" : "the changes to the lights";
        var said = new TextBlock { Text = "Unsaved changes", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
        said.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        discard = Command("Discard", "Discard " + what, Discard);
        save = Command("Save", "Save " + what, () => _ = SaveAsync(false));
        insist = Command("Save all the same", "Save " + what + " over those made elsewhere", () => _ = SaveAsync(true));
        save.Tag = insist.Tag = "on";
        ToolTipService.SetShowOnDisabled(save, true);
        foreach (var part in new UIElement[] { said, discard, save, insist }) Children.Add(part);
        Loaded += (_, _) => { all.Edited -= Edited; all.Edited += Edited; Show(); };
        Unloaded += (_, _) => all.Edited -= Edited;
        Show();
    }

    static Button Command(string text, string name, Action run)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(6, 0, 0, 0) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    bool Changed => screen ? all.ScreenChanged : all.LightsChanged;

    void Edited()
    {
        if (!quiet) refused = null; // what was said was about the draft before
        Show();
    }

    void Show()
    {
        Visibility = Changed ? Visibility.Visible : Visibility.Collapsed;
        string held = screen ? all.ScreenHeld : all.LightsHeld, wrong = screen ? all.ScreenWrong : null;
        bool over = held != null && all.CanInsist;
        insist.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
        save.Visibility = over ? Visibility.Collapsed : Visibility.Visible;
        save.IsEnabled = !all.Saving && all.Answers && held == null && wrong == null;
        insist.IsEnabled = !all.Saving && all.Answers && wrong == null;
        discard.IsEnabled = !all.Saving;
        save.ToolTip = all.Answers ? null : "Save waits for the light program";
        Reason.Text = !Changed ? "" : refused ?? held ?? wrong ?? (all.Answers ? "" : "The light program does not answer. The changes stay here, and can be saved when it does.");
        Reason.Visibility = Reason.Text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    internal string Refused => refused;

    /// Save, as with the mouse. False: it cannot be pressed now.
    internal bool Press()
    {
        if (!save.IsVisible || !save.IsEnabled) return false;
        save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        return true;
    }

    async Task SaveAsync(bool over)
    {
        refused = null;
        quiet = true;
        try { await (screen ? all.SaveScreenAsync(over) : all.SaveLightsAsync(over)); }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { quiet = false; }
        Show();
    }

    void Discard()
    {
        if ((asks || !screen && all.LosesLights) && !Lose(Window.GetWindow(this), screen ? "Discard the changes to the warm screen?" : "Discard the changes to the lights?")) return;
        if (screen) all.DiscardScreen(); else all.DiscardLights();
    }

    static bool Lose(Window owner, string question)
    {
#if DEBUG
        if (AskForVerification != null) return AskForVerification(question);
#endif
        return PromptDialog.Choose(owner, question, null, "Discard", "Cancel") == 0;
    }
}
