#if DEBUG
// THERM-51 acceptance of the THRM-inspired sampler recovery and installer flow (THRM 695dfb5).
using System.IO;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    static async Task VerifySensorMaintenance(string fixture, string pipe, Action<bool, string> check)
    {
        if (string.IsNullOrEmpty(pipe) || !string.Equals(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"), pipe, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Sensor maintenance verification requires the bound fake hardware pipe.");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        using var observer = new NetworkClient(pipe, "fake sensor service");
        CancellationToken token = cancel.Token;
        string starting = fixture + ".sensor-starting", stale = fixture + ".sensor-stale", fail = fixture + ".stall";
        async Task<(int Opened, int Closed, bool CoolingDown)> State()
        {
            var answer = await observer.RequestAsync("sensor_fixture_state", null, token) ?? throw new IOException("Fake sensors did not answer.");
            return (answer.GetProperty("opened").GetInt32(), answer.GetProperty("closed").GetInt32(), answer.GetProperty("cooling_down").GetBoolean());
        }
        async Task<bool> Wait(Func<Task<bool>> condition, int milliseconds = 4000)
        {
            long until = Environment.TickCount64 + milliseconds;
            while (Environment.TickCount64 < until)
            {
                if (await condition()) return true;
                await Task.Delay(35, token);
            }
            return false;
        }
        static JsonElement Item(JsonElement? answer, string name) => answer is { } root && root.TryGetProperty(name, out var item) ? item : default;
        static string Source(JsonElement reading, string name) => HardwareClient.Text(Item(reading, name), "source");
        check(await Wait(async () => (await State()).Opened == (await State()).Closed + 1), "THERM-51 fixture has one reader");
        var baseline = await State();
        try
        {
            File.WriteAllText(starting, "");
            for (int i = 0; i < 4; i++) await HardwareClient.TestSensorsAsync(token);
            var startup = await HardwareClient.SnapshotAsync(token);
            check(await State() == baseline && startup?.SensorWarning == false, "THERM-51 starting reads cause neither reopens nor the temperature warning");
            File.Delete(starting);

            File.WriteAllText(stale, "");
            bool reopened = await Wait(async () => (await State()).Opened == baseline.Opened + 1);
            var staleStatus = Item(await HardwareClient.TestSensorsAsync(token), "reading");
            check(reopened && HardwareClient.Text(staleStatus, "last_failure")?.Contains("timestamp", StringComparison.Ordinal) == true,
                "THERM-51 an unchanged timestamp triggers one reopen after the baseline");
            using var competing = new NetworkClient(pipe, "fake sensor competitor");
            bool cooled = false;
            try { await competing.RequestAsync("sensor_recover", null, token); }
            catch (InvalidOperationException ex) { cooled = ex.Message.Contains("ten seconds", StringComparison.Ordinal); }
            check(cooled && (await State()).Opened == baseline.Opened + 1, "THERM-51 cooldown blocks a second recovery without reopening");
            File.Delete(stale);

            File.WriteAllText(fail, "");
            check(await Wait(async () => (await HardwareClient.SnapshotAsync(token))?.SensorWarning == true),
                "THERM-51 continuous fixture read failures surface the Cooling warning");
            var unavailable = Item(await HardwareClient.TestSensorsAsync(token), "reading");
            check(Source(unavailable, "cpu")?.StartsWith("Fallback (last valid", StringComparison.Ordinal) == true
                && HardwareClient.Number(Item(unavailable, "cpu"), "age_ms") > 0,
                "THERM-51 a retained sample is labelled fallback with its actual age, never PawnIO");
            check(await Wait(async () => (await State()).Opened == baseline.Opened + 2, 12000),
                "THERM-51 repeated failures reopen once the cooldown has expired");
            File.Delete(fail);
            check(await Wait(async () => (await HardwareClient.SnapshotAsync(token))?.SensorWarning == false),
                "THERM-51 a fresh valid reading clears the warning");

            check(await Wait(async () => !(await State()).CoolingDown, 11000), "THERM-51 manual recovery becomes available after cooldown");
            using var competingRead = new NetworkClient(pipe, "fake competing sensor reader");
            await competingRead.RequestAsync("sensor_fixture_state", null, token);
            var recovery = HardwareClient.RecoverSensorsAsync(token);
            bool refused = false, noReader = false;
            if (await Wait(async () => (await State()).Closed == baseline.Closed + 3, 1500))
            {
                var during = await State();
                noReader = during.Opened == during.Closed;
                try { await competingRead.RequestAsync("sensor_test", null, token); }
                catch (InvalidOperationException ex) { refused = ex.Message.Contains("already running", StringComparison.Ordinal); }
            }
            var reply = await recovery;
            check(refused && noReader, "THERM-51 the single sampler closes its reader and refuses a second sensor operation during recovery");
            var before = Item(reply, "before"); var after = Item(reply, "after");
            var final = await State();
            check(HardwareClient.Number(Item(before, "cpu"), "value") > 0 && HardwareClient.Number(Item(after, "cpu"), "value") > 0
                && Source(after, "cpu") == "Fallback (LibreHardwareMonitor CPU)" && final.Opened == final.Closed + 1,
                "THERM-51 explicit recovery returns readings before and after with one reader remaining");
        }
        finally { File.Delete(starting); File.Delete(stale); File.Delete(fail); }

        var fake = new FakePawnIoInstaller(new PawnIoMaintenance.Step(5), new PawnIoMaintenance.Step(183));
        var installed = PawnIoMaintenance.Reinstall(() => fake.Commands.Count == 0 ? "old" : "new", fake.Run);
        check(installed is { Success: true, Before: "old", After: "new", Uninstall.ExitCode: 5, Install.ExitCode: 183, Warning: not null }
            && fake.Commands.SequenceEqual(new[] { "-uninstall -silent", "-install -silent" })
            && fake.Timeouts.All(t => t == TimeSpan.FromSeconds(90)),
            "THERM-51 fake installer preserves exit codes, reports uninstall/183 warnings and uses the two 90-second silent steps");
        var timeout = new FakePawnIoInstaller(new PawnIoMaintenance.Step(null, TimedOut: true));
        var timeoutResult = PawnIoMaintenance.Reinstall(() => "old", timeout.Run);
        check(timeoutResult is { Success: false, Uninstall.TimedOut: true, Install: null } && timeout.Commands.Count == 1,
            "THERM-51 fake uninstall timeout does not launch installation");
        var failed = new FakePawnIoInstaller(new PawnIoMaintenance.Step(183));
        check(!PawnIoMaintenance.Reinstall(() => null, failed.Run).Success && failed.Commands.SequenceEqual(new[] { "-install -silent" }),
            "THERM-51 install exit 183 without an installed version is not success");
    }

    sealed class FakePawnIoInstaller(params PawnIoMaintenance.Step[] steps)
    {
        internal readonly List<string> Commands = [];
        internal readonly List<TimeSpan> Timeouts = [];
        internal PawnIoMaintenance.Step Run(string[] args, TimeSpan timeout)
        {
            Commands.Add(string.Join(' ', args)); Timeouts.Add(timeout);
            return steps[Commands.Count - 1];
        }
    }
}
#endif
