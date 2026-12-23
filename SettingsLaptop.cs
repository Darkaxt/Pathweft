using System.Windows;
using System.Windows.Controls;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-08 (docs/LENOVO.md; owner, 2026-12-22, on the controls as a tab of Thermals: "are you sure this belongs under Thermals?", "Those
// are settings in the end"): Settings, Laptop. The page (Thermals/LaptopView.cs) is listed only on a laptop with the controls.
public partial class SettingsWindow
{
    static bool laptopHere; // the answer of an earlier opening, so the page is listed at once
#if DEBUG
    internal LaptopView LaptopViewForVerification => LaptopHost.Content as LaptopView;
    internal bool LaptopListedForVerification => PageEntry(SettingsPage.Laptop).Visible;
    internal void SelectLaptopForVerification() => ShowPage(SettingsPage.Laptop);
    internal Task LaptopOfferForVerification { get; private set; }
#endif

    // AUTO-06: the page's runs end with this window.
    Automations.AutomationsPage NewAutomationsPage()
    {
        var page = new Automations.AutomationsPage();
        Closed += (_, _) => page.Leave();
        return page;
    }
#if DEBUG
    internal Automations.AutomationsPage AutomationsPageForVerification { get { ShowPage(SettingsPage.Automation); return (Automations.AutomationsPage)AutomationPage.Content; } }
#endif

    Task OfferLaptop()
    {
        SetPageVisible(SettingsPage.Laptop, laptopHere || CurrentPage == SettingsPage.Laptop);
        // A test copy asks only its own service (LN-11).
        bool testCopy = Settings.Profile != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"));
        var asked = testCopy ? Task.CompletedTask : AskLaptop();
#if DEBUG
        LaptopOfferForVerification = asked;
#endif
        return asked;
    }

    async Task AskLaptop()
    {
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (await LaptopClient.StatusAsync(cancel.Token) is not { } laptop) return; // no hardware service: as it was
            laptopHere = laptop.Supported;
            SetPageVisible(SettingsPage.Laptop, laptopHere || CurrentPage == SettingsPage.Laptop);
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { }
    }
}
