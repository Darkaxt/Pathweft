using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's PowerModeAutomationPipelineTrigger.cs, GodModePresetChangedAutomationPipelineTrigger.cs,
// HybridModeAutomationPipelineTrigger.cs and LowWattageACAdapterConnectedAutomationPipelineTrigger.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal sealed class LaptopEventSource : IAutomationSource
{
    static readonly string[] SupportedKinds = ["laptop.mode", "laptop.preset", "laptop.graphics", "power.weak_charger"];
    public string[] Kinds => SupportedKinds;

    static readonly TimeSpan FastPoll = TimeSpan.FromSeconds(5);
    static readonly TimeSpan SlowPoll = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SlowAfter = TimeSpan.FromMinutes(1);

    readonly object sync = new();
    Action<AutomationSignal> raise;
    CancellationTokenSource stop;
    Task loop;
    bool disposed;

    string lastMode, lastPreset, lastGraphics, lastSource;

    public void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise)
    {
        Stop();
        if (wanted == null || wanted.Count == 0) return;

        lock (sync)
        {
            this.raise = raise;
            stop = new CancellationTokenSource();
            var ct = stop.Token;
            loop = Task.Run(() => PollLoopAsync(ct), ct);
        }
    }

    public bool Matches(AutomationPart wanted, AutomationSignal signal)
    {
        if (wanted == null || signal == null || wanted.Kind != signal.Kind) return false;
        return wanted.Kind switch
        {
            "laptop.mode" => string.Equals(wanted["mode"], signal["mode"], StringComparison.OrdinalIgnoreCase),
            "laptop.preset" => string.Equals(wanted["preset"], signal["preset"], StringComparison.OrdinalIgnoreCase),
            "laptop.graphics" => string.Equals(wanted["mode"], signal["mode"], StringComparison.OrdinalIgnoreCase),
            "power.weak_charger" => true,
            _ => false,
        };
    }

    public bool? Holds(AutomationPart wanted)
    {
        if (wanted == null) return null;
        var info = AutomationDevices.Laptop;
        if (info == null || !info.Supported) return false;
        return wanted.Kind switch
        {
            "laptop.mode" => string.Equals(wanted["mode"], info.Mode, StringComparison.OrdinalIgnoreCase),
            "laptop.preset" => string.Equals(wanted["preset"], info.Config?.Active, StringComparison.OrdinalIgnoreCase),
            "laptop.graphics" => string.Equals(wanted["mode"], info.Feature("graphics")?.State, StringComparison.OrdinalIgnoreCase),
            "power.weak_charger" => string.Equals(info.Source, "low_wattage", StringComparison.OrdinalIgnoreCase),
            _ => null,
        };
    }

    internal static bool IsAvailable() => AutomationDevices.Laptop?.Supported == true;
    /// PC-16: per-capability availability so the event editor offers only events and values this PC can have.
    internal static bool HasModes() => AutomationDevices.Laptop?.Supported == true && AutomationDevices.Laptop.Modes.Length > 0;
    internal static bool HasPresets() => AutomationDevices.Laptop?.Supported == true && (AutomationDevices.Laptop.Config?.Presets?.Length ?? 0) > 0;
    internal static bool HasGraphics() => AutomationDevices.Laptop?.Supported == true && AutomationDevices.Laptop.Feature("graphics")?.States is { Length: > 0 };

    internal static (string Id, string Name)[] ModeChoices()
    {
        var info = AutomationDevices.Laptop;
        if (info?.Supported == true && info.Modes.Length > 0)
            return info.Modes.Select(id => (id, LaptopClient.ModeName(id))).ToArray();
        return [];
    }

    internal static (string Id, string Name)[] PresetChoices()
    {
        var presets = AutomationDevices.Laptop?.Config?.Presets;
        if (presets == null || presets.Length == 0) return [];
        return presets.Select(p => (p.Id, string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name)).ToArray();
    }

    internal static string PresetName(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "Custom preset";
        var presets = AutomationDevices.Laptop?.Config?.Presets;
        var found = presets?.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        return found?.Name ?? id;
    }

    internal static (string Id, string Name)[] GraphicsChoices()
    {
        var states = AutomationDevices.Laptop?.Feature("graphics")?.States;
        if (states is { Length: > 0 })
            return states.Select(id => (id, LaptopClient.StateName("graphics", id))).ToArray();
        return [];
    }

    /// PC-15: a transition fires only between two known states; a missing reading keeps the last known one.
    internal static bool ObserveState(ref string lastKnown, string current)
    {
        if (string.IsNullOrEmpty(current)) return false;
        if (string.IsNullOrEmpty(lastKnown)) { lastKnown = current; return false; }
        if (string.Equals(current, lastKnown, StringComparison.OrdinalIgnoreCase)) return false;
        lastKnown = current;
        return true;
    }

    /// PC-15: a detection that failed (not one that found nothing) is tried again with growing waits; null stops.
    /// An unanswered service keeps the old SlowAfter/SlowPoll (up to 30 s) timing.
    internal static TimeSpan? NextDelay(LaptopInfo info, int detectionFailures, TimeSpan unansweredElapsed = default)
    {
        if (info != null && !info.Supported && string.IsNullOrEmpty(info.Error)) return null;
        if (info != null && info.Supported) return FastPoll;
        if (info == null) return unansweredElapsed >= SlowAfter ? SlowPoll : FastPoll;
        int seconds = Math.Min(300, 5 * (1 << Math.Min(Math.Max(0, detectionFailures), 6)));
        return TimeSpan.FromSeconds(seconds);
    }

    async Task PollLoopAsync(CancellationToken ct)
    {
        int detectionFailures = 0;
        var unansweredSince = Stopwatch.StartNew();

        while (!ct.IsCancellationRequested)
        {
            LaptopInfo info = null;
            try
            {
                info = (await AutomationDevices.TryAsync(LaptopClient.StatusAsync(ct)).ConfigureAwait(false)).Answer;
                if (info != null)
                {
                    unansweredSince.Restart();
                    if (info.Supported)
                    {
                        AutomationDevices.Laptop = info;
                        detectionFailures = 0;
                        string mode = info.Mode;
                        string preset = info.Config?.Active;
                        string graphics = info.Feature("graphics")?.State;
                        string source = string.Equals(info.Source, "unknown", StringComparison.OrdinalIgnoreCase) ? null : info.Source;

                        if (ObserveState(ref lastMode, mode))
                        {
                            Notices.ScreenNotice.Show("power_mode", "Power mode", LaptopClient.ModeName(mode));
                            raise?.Invoke(new AutomationSignal("laptop.mode", new Dictionary<string, string> { ["mode"] = mode }));
                        }
                        if (ObserveState(ref lastPreset, preset))
                            raise?.Invoke(new AutomationSignal("laptop.preset", new Dictionary<string, string> { ["preset"] = preset }));
                        if (ObserveState(ref lastGraphics, graphics))
                            raise?.Invoke(new AutomationSignal("laptop.graphics", new Dictionary<string, string> { ["mode"] = graphics }));
                        if (ObserveState(ref lastSource, source))
                        {
                            string adapterText = source switch { "adapter" => "Connected", "low_wattage" => "Weak charger connected", "battery" => "On battery", _ => source };
                            Notices.ScreenNotice.Show("power_adapter", "Power adapter", adapterText);
                            if (string.Equals(source, "low_wattage", StringComparison.OrdinalIgnoreCase))
                                raise?.Invoke(new AutomationSignal("power.weak_charger"));
                        }
                    }
                    else if (!string.IsNullOrEmpty(info.Error))
                    {
                        // PC-15: keep the last good answer so a transient detection error does not hide laptop events.
                        if (AutomationDevices.Laptop?.Supported != true) AutomationDevices.Laptop = info;
                        detectionFailures++;
                    }
                    else
                    {
                        AutomationDevices.Laptop = info;
                    }
                }
            }
            catch (OperationCanceledException) { return; }

            var delay = NextDelay(info, detectionFailures, unansweredSince.Elapsed);
            if (delay is not { } wait) return;
            try { await Task.Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    void Stop()
    {
        CancellationTokenSource cts;
        lock (sync)
        {
            cts = stop; stop = null;
            raise = null;
            loop = null;
        }
        if (cts != null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }
}
