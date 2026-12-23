// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit):
// Lib/Controllers/WindowsPowerPlanController.cs.
using FileExplorer.Automations;

namespace FileExplorer.Tuning;

// TUNE-02: activates the assigned Windows power plan once when a laptop power mode or Custom preset is reached.
internal sealed class ModePlanCoordinator
{
    readonly IPowerPlans plans;
    readonly Func<PlanSettingsData> readSettings;
    string lastMode;
    string lastPreset;

    internal ModePlanCoordinator(IPowerPlans plans, Func<PlanSettingsData> readSettings)
    {
        this.plans = plans ?? throw new ArgumentNullException(nameof(plans));
        this.readSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
    }

    /// What went wrong, for the helper's log; null when nothing did.
    internal string Observe(string mode, string presetId)
    {
        bool modeChanged = LaptopEventSource.ObserveState(ref lastMode, mode);
        bool presetChanged = LaptopEventSource.ObserveState(ref lastPreset, presetId);
        bool custom = string.Equals(lastMode, "custom", StringComparison.OrdinalIgnoreCase);
        if (!modeChanged && !(presetChanged && custom)) return null; // a preset counts only where it is in use

        var settings = readSettings() ?? new PlanSettingsData();
        var assignment = (custom && !string.IsNullOrWhiteSpace(lastPreset) ? settings.GetPresetPlan(lastPreset) : null) ?? settings.GetModePlan(lastMode);
        if (assignment == null || assignment.PlanId == Guid.Empty) return null;

        var match = plans.List().FirstOrDefault(p => p.Id == assignment.PlanId);
        if (match == null) return "a mode's power plan is no longer on this PC"; // Settings, Laptop names it
        return match.Active || plans.Activate(match.Id) ? null : "Windows refused a mode's power plan";
    }
}

/// In Pathweft's helper, while any mode or preset has a plan.
internal static class ModePlansHost
{
    internal static bool Wanted => PlanSettings.Read().AnyModePlan;

    internal static void Use(bool on) { if (on) Start(); else Stop(); }

    static readonly object Gate = new();
    static IDisposable reading;

    static void Start()
    {
        lock (Gate)
        {
            if (reading != null) return;
            var coordinator = new ModePlanCoordinator(new WindowsPowerPlans(), PlanSettings.Read);
            reading = LaptopPoll.Read(info =>
            {
                if (info.Supported && coordinator.Observe(info.Mode, info.Config?.Active) is { } problem) Agent.Log("power plans: " + problem);
            });
        }
    }

    internal static void Stop()
    {
        lock (Gate)
        {
            reading?.Dispose();
            reading = null;
        }
    }
}
