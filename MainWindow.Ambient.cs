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
        LightsCommand.Visibility = state == null && !lightsVisible ? Visibility.Collapsed : Visibility.Visible; // while its page is open the bulb leads back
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
            lightsPage = new AmbientPage(() => AmbientClient.Shared, () => { OpenSettings(); settingsWindow?.SelectLights(); });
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
