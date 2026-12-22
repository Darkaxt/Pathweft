using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

// AUTO-03 (docs/AUTOMATION.md): what the laptop and the cooler last answered, so the window never waits for them to show an event or step.
internal static class AutomationDevices
{
    internal static LaptopInfo Laptop { get; set; }
    internal static CoolerInfo Cooler { get; private set; }

#if DEBUG
    internal static void SetForVerification(LaptopInfo laptop, CoolerInfo cooler) { Laptop = laptop; Cooler = cooler; }
#endif

    internal static async Task RefreshAsync(CancellationToken cancel)
    {
        // A test copy asks only its own service (LN-11).
        if (Settings.Profile != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"))) return;
        try
        {
            if (await LaptopClient.StatusAsync(cancel).ConfigureAwait(false) is { } laptop) Laptop = laptop;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or JsonException) { }

        try
        {
            if (await CoolerClient.StatusAsync(cancel).ConfigureAwait(false) is { } cooler) Cooler = cooler;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or JsonException) { }
    }
}
