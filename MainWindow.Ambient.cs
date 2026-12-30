using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-02 (docs/AMBIENT.md): the light bulb in the toolbar, there only while the light program runs, and its page (a special mode, PerformanceWindow.cs).
public partial class MainWindow
{
    const long LightsLookEvery = 15_000;
    AmbientPage lightsPage;
    long lightsLooked;
    bool lightsLooking, lightsLit, lightsVisible;
    string lightsTip = "Lights";
    AmbientState lightsState;

#if DEBUG
    internal AmbientPage LightsPageForVerification => lightsPage;
    internal Task LookForLightsForVerification() => LookForLightsAsync(true);
    internal bool? LightsLitForVerification => LightsCommand.Visibility == Visibility.Visible ? lightsLit : null;
#endif

    void SetUpLights()
    {
        Activated += (_, _) => _ = LookForLightsAsync(false);
        // AMB-53: the lights end with this window, when that was chosen; its first moments off screen at sign-in are none
        IsVisibleChanged += (_, _) => { if (!startHidden) _ = AmbientEnd.WindowAsync(IsVisible); };
        Closed += (_, _) => { if (!lightsSignOut) AmbientEnd.WindowAsync(false).Wait(LightsPatience); }; // the process ends with it
        Application.Current.SessionEnding += (_, _) => lightsSignOut = true;
        // Asked at the first Close only: at the later ones of the same exit everything else has ended already.
        Closing += (_, e) => e.Cancel = e.Cancel || !previewCloseAccepted && !LeaveLightsDraft();
    }

    static readonly TimeSpan LightsPatience = TimeSpan.FromSeconds(12);
    bool lightsSignOut;

#if DEBUG
    /// 0: save, 1: discard, 2: stay. Answers in place of the question.
    internal static Func<int> LeaveForVerification;
#endif

    /// AMB-52: a draft is not lost with the window without a question. False: the window stays.
    bool LeaveLightsDraft()
    {
        var drafts = AmbientDrafts.Shared;
        if (!drafts.Changed || lightsSignOut || tray != null && !quitting) return true; // hidden only: the draft stays
        string[] ways = drafts.Answers ? ["Save", "Discard", "Cancel"] : ["Discard", "Cancel"];
        int answer;
#if DEBUG
        if (LeaveForVerification != null) answer = LeaveForVerification();
        else
#endif
        answer = PromptDialog.Choose(IsVisible ? this : null, "Save the changes to the lights?", null, ways) is >= 0 and var at ? at + 3 - ways.Length : 2;
        if (answer == 0) _ = SaveLightsAndLeaveAsync(quitting);
        return answer == 1;
    }

    async Task SaveLightsAndLeaveAsync(bool quit)
    {
        var drafts = AmbientDrafts.Shared;
        await Task.Yield(); // the window has to be done with not closing
        try
        {
            if (drafts.LightsChanged) await drafts.SaveLightsAsync();
            if (drafts.ScreenChanged) await drafts.SaveScreenAsync();
        }
        catch (InvalidOperationException error)
        {
            if (!IsVisible) ShowFromTray();
            PromptDialog.Choose(this, "The changes to the lights were not saved.", error.Message, "OK");
            return;
        }
        if (quit) Quit(); else Close();
    }

    /// What needs Pathweft to end waits for the draft.
    internal string LightsBlocker => AmbientDrafts.Shared.Changed ? "Save or discard the changes to the lights first." : null;

    void ShowLightsPage() => _ = ShowLightsPageAsync("page");

    /// what: "page", as it was left, "map", "day" or "devices" for that tab, "settings" for the lights in Settings.
    async Task ShowLightsPageAsync(string what)
    {
        if (what == "settings") { OpenSettings(); settingsWindow?.SelectLights(); return; }
        if (Mode != SpecialMode.Lights) await ModeClick(SpecialMode.Lights);
        AmbientTab? tab = what switch { "map" => AmbientTab.Map, "day" => AmbientTab.Day, "devices" => AmbientTab.Devices, _ => null };
        if (tab is { } which && lightsPage is { } page) await page.LeadToAsync(which);
    }

    async Task LookForLightsAsync(bool now)
    {
        if (lightsLooking || !now && lightsLooked != 0 && Environment.TickCount64 - lightsLooked < LightsLookEvery) return;
        lightsLooking = true;
        try { ShowLightBulb(await AmbientClient.Shared.StateAsync()); }
        catch (InvalidOperationException) { } // it runs but did not answer: the bulb stays as it was
        finally { lightsLooking = false; lightsLooked = Environment.TickCount64; }
    }

    void ShowLightBulb(AmbientState state)
    {
        lightsState = state;
        bool ended = state == null && AmbientEnd.Is;
        LightsCommand.Visibility = state == null && !lightsVisible && !ended ? Visibility.Collapsed : Visibility.Visible; // while its page is open the bulb leads back
        if (ended)
        {
            lightsLit = false;
            LightsImage.SetResourceReference(Image.SourceProperty, "CommandIcon.LightsOff");
            lightsTip = "Lights: ended";
            ShowLightsTip();
        }
        if (state == null) return;
        lightsLit = state.Lit;
        LightsImage.SetResourceReference(Image.SourceProperty, state.Lit ? "CommandIcon.Lights" : "CommandIcon.LightsOff");
        lightsTip = state.Lit ? "Lights: on" : state.Screen.Lights.Active ? "Lights: " + char.ToLowerInvariant(state.LightsSay[0]) + state.LightsSay[1..] : "Lights: off";
        ShowLightsTip();
    }

    void ShowLightsTip()
    {
        string tip = lightsVisible ? "Back to files" : lightsTip;
        LightsCommand.ToolTip = tip;
        AutomationProperties.SetName(LightsCommand, tip);
    }

    async void Lights_Click(object sender, RoutedEventArgs e) => await ModeClick(SpecialMode.Lights);

    void OpenLights()
    {
        if (lightsPage == null)
        {
            lightsPage = new AmbientPage(() => AmbientClient.Shared, () => { OpenSettings(); settingsWindow?.SelectLights(); }, () => OpenHelp("Lights"));
            lightsPage.Seen += ShowLightBulb;
            var area = (Grid)StatsRow.Parent;
            Grid.SetRow(lightsPage, 0);
            area.Children.Add(lightsPage);
            Grid.SetRow(lightsPage.Cards, 1);
            area.Children.Add(lightsPage.Cards);
            void Inset() => lightsPage.CaptionInset = CaptionButtons.ActualWidth + 8;
            CaptionButtons.SizeChanged += (_, _) => Inset();
            Inset();
        }
        lightsVisible = true;
        lightsPage.Open(lightsState);
    }

    void CloseLights()
    {
        lightsVisible = false;
        ShowLightBulb(lightsState);
        ArrangeStats(); // the files are back before they take the keyboard
        active?.FocusList();
    }
}
