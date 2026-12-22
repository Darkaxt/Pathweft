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
    bool failedLogged;

    static LaptopInfo lastInfo;
    string lastMode, lastPreset, lastGraphics, lastSource;

    internal static async Task RefreshAsync(CancellationToken cancel)
    {
        try
        {
            var info = await LaptopClient.StatusAsync(cancel).ConfigureAwait(false);
            if (info != null) lastInfo = info;
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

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
        var info = lastInfo;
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

    internal static bool IsAvailable() => lastInfo?.Supported == true;

    internal static (string Id, string Name)[] ModeChoices()
    {
        var info = lastInfo;
        if (info?.Supported == true && info.Modes.Length > 0)
            return info.Modes.Select(id => (id, LaptopClient.ModeName(id))).ToArray();
        return LaptopClient.Modes.Select(m => (m.Id, m.Name)).ToArray();
    }

    internal static (string Id, string Name)[] PresetChoices()
    {
        var presets = lastInfo?.Config?.Presets;
        if (presets == null || presets.Length == 0) return [];
        return presets.Select(p => (p.Id, string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name)).ToArray();
    }

    internal static string PresetName(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "Custom preset";
        var presets = lastInfo?.Config?.Presets;
        var found = presets?.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        return found?.Name ?? id;
    }

    internal static (string Id, string Name)[] GraphicsChoices()
    {
        var sw = LaptopClient.Of("graphics");
        return sw?.States ?? [("hybrid", "Hybrid"), ("integrated", "Integrated only"), ("auto", "Automatic"), ("discrete", "Discrete")];
    }

    async Task PollLoopAsync(CancellationToken ct)
    {
        bool initialized = false;
        var unansweredSince = Stopwatch.StartNew();

        while (!ct.IsCancellationRequested)
        {
            bool answered = false;
            try
            {
                var info = await LaptopClient.StatusAsync(ct).ConfigureAwait(false);
                if (info != null)
                {
                    answered = true;
                    unansweredSince.Restart();
                    lastInfo = info;
                    if (!info.Supported) return;

                    string mode = info.Mode;
                    string preset = info.Config?.Active;
                    string graphics = info.Feature("graphics")?.State;
                    string source = info.Source;

                    if (!initialized)
                    {
                        lastMode = mode;
                        lastPreset = preset;
                        lastGraphics = graphics;
                        lastSource = source;
                        initialized = true;
                    }
                    else
                    {
                        if (!string.Equals(mode, lastMode, StringComparison.OrdinalIgnoreCase))
                        {
                            lastMode = mode;
                            if (!string.IsNullOrEmpty(mode))
                                raise?.Invoke(new AutomationSignal("laptop.mode", new Dictionary<string, string> { ["mode"] = mode }));
                        }
                        if (!string.Equals(preset, lastPreset, StringComparison.OrdinalIgnoreCase))
                        {
                            lastPreset = preset;
                            if (!string.IsNullOrEmpty(preset))
                                raise?.Invoke(new AutomationSignal("laptop.preset", new Dictionary<string, string> { ["preset"] = preset }));
                        }
                        if (!string.Equals(graphics, lastGraphics, StringComparison.OrdinalIgnoreCase))
                        {
                            lastGraphics = graphics;
                            if (!string.IsNullOrEmpty(graphics))
                                raise?.Invoke(new AutomationSignal("laptop.graphics", new Dictionary<string, string> { ["mode"] = graphics }));
                        }
                        if (!string.Equals(source, lastSource, StringComparison.OrdinalIgnoreCase))
                        {
                            lastSource = source;
                            if (string.Equals(source, "low_wattage", StringComparison.OrdinalIgnoreCase))
                                raise?.Invoke(new AutomationSignal("power.weak_charger"));
                        }
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (IOException ex)
            {
                if (!failedLogged) { failedLogged = true; Trace.WriteLine($"Laptop event source read failed: {ex.Message}"); }
            }

            var delay = !answered && unansweredSince.Elapsed >= SlowAfter ? SlowPoll : FastPoll;
            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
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
