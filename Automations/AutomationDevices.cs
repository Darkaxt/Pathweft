using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

// AUTO-03 (docs/AUTOMATION.md): what the laptop, the cooler and the light program last answered, so the window never waits for them to show an event or step.
internal static class AutomationDevices
{
    internal static LaptopInfo Laptop { get; set; }
    internal static CoolerInfo Cooler { get; private set; }
    /// AMB-63: only its start while the lights have ended or nothing drives them.
    internal static AmbientControl[] Lights { get; private set; } = [];

#if DEBUG
    internal static void SetForVerification(LaptopInfo laptop, CoolerInfo cooler) { Laptop = laptop; Cooler = cooler; }
    internal static void SetForVerification(AmbientControl[] lights) => Lights = lights ?? [];
#endif

    internal static async Task RefreshAsync(CancellationToken cancel)
    {
        // A test copy asks only its own service (LN-11).
        if (Settings.Profile != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"))) return;
        if ((await TryAsync(LaptopClient.StatusAsync(cancel)).ConfigureAwait(false)).Answer is { } laptop) Laptop = laptop;
        if ((await TryAsync(CoolerClient.StatusAsync(cancel)).ConfigureAwait(false)).Answer is { } cooler) Cooler = cooler;
        if ((await TryAsync(AmbientControls.ReadAsync()).ConfigureAwait(false)).Answer is { } lights) Lights = lights;
    }

    /// The hardware service's answer, or why there is none: it is not running, busy, or a newer or older one.
    internal static async Task<(T Answer, string Error)> TryAsync<T>(Task<T> asked) where T : class
    {
        try { return (await asked.ConfigureAwait(false), null); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or JsonException) { return (null, ex.Message); }
    }
}
