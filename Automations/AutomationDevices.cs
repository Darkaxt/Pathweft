using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

// AUTO-03 (docs/AUTOMATION.md): cached laptop and cooler snapshots so step availability, choices and texts never block the UI thread.
internal static class AutomationDevices
{
    internal static LaptopInfo Laptop { get; private set; }
    internal static CoolerInfo Cooler { get; private set; }

#if DEBUG
    internal static void SetForVerification(LaptopInfo laptop, CoolerInfo cooler) { Laptop = laptop; Cooler = cooler; }
#endif

    internal static async Task RefreshAsync(CancellationToken cancel)
    {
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
