using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-02 (docs/AMBIENT.md): the light bulb in the toolbar, there only while the light program runs.
public partial class MainWindow
{
    const long LightsLookEvery = 15_000;
    AmbientPanel lightsPanel;
    long lightsLooked;
    bool lightsLooking, lightsLit;
    AmbientState lightsState;

#if DEBUG
    internal AmbientPanel LightsPanelForVerification => lightsPanel;
    internal Task LookForLightsForVerification() => LookForLightsAsync(true);
    internal bool? LightsLitForVerification => LightsCommand.Visibility == Visibility.Visible ? lightsLit : null;
#endif

    void SetUpLights()
    {
        Activated += (_, _) => _ = LookForLightsAsync(false);
        Closed += (_, _) => lightsPanel?.Close();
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
        LightsCommand.Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
        if (state == null) return;
        lightsLit = state.Lit;
        LightsImage.SetResourceReference(Image.SourceProperty, state.Lit ? "CommandIcon.Lights" : "CommandIcon.LightsOff");
        string tip = state.Lit ? "Lights: on" : state.Screen.Lights.Active ? "Lights: " + char.ToLowerInvariant(state.LightsSay[0]) + state.LightsSay[1..] : "Lights: off";
        LightsCommand.ToolTip = tip;
        AutomationProperties.SetName(LightsCommand, tip);
    }

    void Lights_Click(object sender, RoutedEventArgs e)
    {
        if (lightsPanel is { IsVisible: true }) { lightsPanel.Hide(); return; }
        // The click that closed the panel by taking the focus must not open it again.
        if (lightsPanel != null && Environment.TickCount64 - lightsPanel.HiddenAt < 300) return;
        if (lightsPanel == null)
        {
            lightsPanel = new AmbientPanel(() => AmbientClient.Shared, () => { OpenSettings(); settingsWindow?.SelectLights(); });
            lightsPanel.Seen += ShowLightBulb;
        }
        var from = LightsCommand.PointToScreen(new Point());
        var to = LightsCommand.PointToScreen(new Point(LightsCommand.ActualWidth, LightsCommand.ActualHeight));
        lightsPanel.ShowAt(new((int)from.X, (int)from.Y, Math.Max(1, (int)(to.X - from.X)), Math.Max(1, (int)(to.Y - from.Y))), lightsState);
    }
}
