#if DEBUG
using System.Windows.Controls;

namespace FileExplorer;

public partial class SettingsWindow
{
    /// #892: the network ("network" scenario) and the hardware service ("thermals" scenario) are read off the window's thread, and a refresh
    /// that is not the newest any more shows nothing. The reads go the real way with stand-in values; the service itself is the scenario's fake one.
    internal Task VerifyNetworkServiceReads892(Action<bool, string> check) => VerifyServiceReads892("network", NetworkServiceName, () => RefreshNetworkService(), NetworkServiceChips, check);
    internal Task VerifyHardwareServiceReads892(Action<bool, string> check) => VerifyServiceReads892("hardware", HardwareServiceName, RefreshHardwareService, HardwareServiceChips, check);

    async Task VerifyServiceReads892(string label, string service, Func<Task> refresh, ItemsControl chips, Action<bool, string> check)
    {
        string Shown() => string.Join(", ", (chips.ItemsSource as IEnumerable<ServiceChip> ?? []).Select(c => c.Text));
        int reads = 0, onWindow = 0;
        var held = new ManualResetEventSlim();
        ServiceReadForVerification = name =>
        {
            if (name != service) return ("Running", null);
            if (Dispatcher.CheckAccess()) Interlocked.Increment(ref onWindow);
            int number = Interlocked.Increment(ref reads);
            if (number == 1) held.Wait(20000);
            return ("Running", number == 1 ? "older memory" : "newer memory");
        };
        try
        {
            var older = refresh();
            check(!older.IsCompleted, $"#892 the window goes on while the state of the {label} service is read");
            for (int i = 0; i < 100 && Volatile.Read(ref reads) == 0; i++) await Task.Delay(50); // else the newer one could be the first to read
            await refresh();
            string newest = Shown();
            held.Set();
            await older;
            check(reads == 2 && onWindow == 0, $"#892 state and memory of the {label} service are read in the background ({reads} reads, {onWindow} on the window's thread)");
            check(newest.Contains("newer memory", StringComparison.Ordinal) && Shown() == newest, $"#892 an older read of the {label} service that ends late shows nothing: {newest} | {Shown()}");
        }
        finally { held.Set(); ServiceReadForVerification = null; }
    }
}
#endif
