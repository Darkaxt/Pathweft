using System.Windows;
using System.Windows.Controls;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-16 (docs/LENOVO.md): Settings, Lights. The page (Thermals/LampsView.cs) is listed only when a Dynamic Lighting
// (HID LampArray) device is found, while the light program runs (AMB-06, Ambient/AmbientSettings.cs), or where Pathweft's own light
// engine can be switched on (AMB-10, Ambient/AmbientSwitch.cs).
public partial class SettingsWindow
{
    static bool lightsHere, ambientHere, engineHere;
    Ambient.AmbientState ambientState; // as it was when this window opened
#if DEBUG
    internal LampsView LampsViewForVerification => LightsHost.Content as LampsView;
    internal bool LightsListedForVerification => PageEntry(SettingsPage.Lights).Visible;
    internal void SelectLightsForVerification() => ShowPage(SettingsPage.Lights);
    internal Task LightsOfferForVerification { get; private set; }
    internal static void ResetLightsCacheForVerification() => lightsHere = ambientHere = engineHere = false;
    internal Ambient.AmbientSwitch AmbientSwitchForVerification => AmbientSwitchHost.Content as Ambient.AmbientSwitch;
    internal Ambient.AmbientSettings AmbientForVerification => AmbientHost.Content as Ambient.AmbientSettings;
#endif

    internal void SelectLights() => ShowPage(SettingsPage.Lights);

    void BuildLightsPage()
    {
        LightsHost.Content ??= new LampsView();
        EnsureAmbientSwitch();
        AmbientHost.Content ??= new Ambient.AmbientSettings();
        AmbientForSearch();
        ShowLightsParts();
    }

    /// The search leaves out rows that another choice hides, so they have to know the choices before the page is first shown.
    void AmbientForSearch() => (AmbientHost.Content as Ambient.AmbientSettings)?.Know(ambientState);

    Ambient.AmbientSwitch EnsureAmbientSwitch() => (Ambient.AmbientSwitch)(AmbientSwitchHost.Content ??= new Ambient.AmbientSwitch(() =>
    {
        var asked = AskAmbient();
#if DEBUG
        LightsOfferForVerification = asked;
#endif
    }));

    /// Each part only where it applies; the Dynamic Lighting part also while none has answered yet.
    void ShowLightsParts()
    {
        LightsHost.Visibility = lightsHere || !ambientHere && !engineHere ? Visibility.Visible : Visibility.Collapsed;
        SetPageVisible(SettingsPage.Lights, lightsHere || ambientHere || engineHere || CurrentPage == SettingsPage.Lights);
    }

    Task OfferLights()
    {
        ShowLightsParts();
        bool testCopy = Settings.Profile != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"));
        var asked = Task.WhenAll(testCopy ? Task.CompletedTask : AskLights(), AskAmbient());
#if DEBUG
        LightsOfferForVerification = asked;
#endif
        return asked;
    }

    async Task AskLights()
    {
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (await LampsClient.StatusAsync(cancel.Token) is not { } s) return;
            lightsHere = s.Devices.Length > 0;
            ShowLightsParts();
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { }
    }

    async Task AskAmbient()
    {
        Ambient.AmbientState state = null;
        try { ambientHere = (state = await Ambient.AmbientClient.Shared.StateAsync()) != null; }
        catch (InvalidOperationException) { ambientHere = true; } // it runs, and the page says what is wrong
        ambientState = state;
        AmbientForSearch();
        var engine = EnsureAmbientSwitch();
        await engine.OfferAsync(state);
        engineHere = engine.Offered;
        ShowLightsParts();
    }
}
