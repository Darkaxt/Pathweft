using System.Windows;
using System.Windows.Controls;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-16 (docs/LENOVO.md): Settings, Lights. The page (Thermals/LampsView.cs) is listed only when a Dynamic Lighting
// (HID LampArray) device is found.
public partial class SettingsWindow
{
    static bool lightsHere;
    ListBoxItem LightsItem => SettingsCategories.Items.Cast<ListBoxItem>().Single(item => ReferenceEquals(item.Tag, LightsCard));
#if DEBUG
    internal LampsView LampsViewForVerification => LightsHost.Content as LampsView;
    internal bool LightsListedForVerification => LightsItem.Visibility == Visibility.Visible;
    internal void SelectLightsForVerification() => SettingsCategories.SelectedItem = LightsItem;
    internal Task LightsOfferForVerification { get; private set; }
    internal static void ResetLightsCacheForVerification() => lightsHere = false;
#endif

    Task OfferLights()
    {
        LightsItem.Visibility = lightsHere ? Visibility.Visible : Visibility.Collapsed;
        bool testCopy = Settings.Profile != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"));
        var asked = testCopy ? Task.CompletedTask : AskLights();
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
            LightsItem.Visibility = lightsHere || ReferenceEquals(SettingsCategories.SelectedItem, LightsItem) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { }
    }
}
