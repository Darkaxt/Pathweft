// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit):
// Lib/Controllers/WindowsPowerPlanController.cs.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FileExplorer.Automations;
using FileExplorer.Thermals;

namespace FileExplorer.Tuning;

internal sealed record ModePlanOutcome(bool Activated, Guid? PlanId, string MissingPlanName, string Error)
{
    internal static readonly ModePlanOutcome None = new(false, null, null, null);
}

// TUNE-02: activates the assigned Windows power plan once when a laptop power mode or Custom preset is reached.
internal sealed class ModePlanCoordinator
{
    readonly IPowerPlans plans;
    readonly Func<PlanSettingsData> readSettings;
    string lastMode;
    string lastPreset;

    internal string LastMissingPlan { get; private set; }

    internal ModePlanCoordinator(IPowerPlans plans, Func<PlanSettingsData> readSettings)
    {
        this.plans = plans ?? throw new ArgumentNullException(nameof(plans));
        this.readSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
    }

    internal ModePlanOutcome Observe(string mode, string presetId)
    {
        bool modeChanged = LaptopEventSource.ObserveState(ref lastMode, mode);
        bool presetChanged = LaptopEventSource.ObserveState(ref lastPreset, presetId);
        if (!modeChanged && !presetChanged)
            return ModePlanOutcome.None;

        var settings = readSettings() ?? new PlanSettingsData();
        PlanAssignment assignment = null;
        if (string.Equals(lastMode, "custom", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(lastPreset))
            assignment = settings.GetPresetPlan(lastPreset);
        assignment ??= settings.GetModePlan(lastMode);

        if (assignment == null || assignment.PlanId == Guid.Empty)
        {
            LastMissingPlan = null;
            return ModePlanOutcome.None;
        }

        var available = plans.List();
        var match = available.FirstOrDefault(p => p.Id == assignment.PlanId);
        if (match == null)
        {
            string missingName = string.IsNullOrWhiteSpace(assignment.PlanName) ? assignment.PlanId.ToString("D") : assignment.PlanName;
            LastMissingPlan = missingName;
            return new ModePlanOutcome(false, assignment.PlanId, missingName, $"Power plan \"{missingName}\" is no longer on this PC.");
        }

        LastMissingPlan = null;
        if (match.Active)
            return new ModePlanOutcome(false, match.Id, null, null);

        bool ok = plans.Activate(match.Id);
        return ok
            ? new ModePlanOutcome(true, match.Id, null, null)
            : new ModePlanOutcome(false, match.Id, null, $"Could not activate power plan \"{match.Name}\".");
    }

}

/// In Pathweft's helper, while any mode or preset has a plan.
internal static class ModePlansHost
{
    internal static bool Wanted => PlanSettings.Read().AnyModePlan;

    internal static void Use(bool on) { if (on) Start(); else Stop(); }

    static readonly object Gate = new();
    static CancellationTokenSource stop;
    static Task loop;

    static void Start()
    {
        lock (Gate)
        {
            if (stop != null) return;
            stop = new CancellationTokenSource();
            var ct = stop.Token;
            loop = Task.Run(() => PollLoopAsync(ct), ct);
        }
    }

    internal static void Stop()
    {
        CancellationTokenSource cts;
        Task running;
        lock (Gate)
        {
            cts = stop;
            running = loop;
            stop = null;
            loop = null;
        }
        if (cts == null) return;
        cts.Cancel();
        try { running?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        cts.Dispose();
    }

    static async Task PollLoopAsync(CancellationToken ct)
    {
        var coordinator = new ModePlanCoordinator(new WindowsPowerPlans(), PlanSettings.Read);
        int detectionFailures = 0;
        var unansweredSince = Stopwatch.StartNew();

        while (!ct.IsCancellationRequested)
        {
            LaptopInfo info = null;
            try
            {
                info = await LaptopClient.StatusAsync(ct).ConfigureAwait(false);
                if (info != null)
                {
                    unansweredSince.Restart();
                    if (info.Supported)
                    {
                        detectionFailures = 0;
                        coordinator.Observe(info.Mode, info.Config?.Active);
                    }
                    else if (!string.IsNullOrEmpty(info.Error))
                    {
                        detectionFailures++;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ExternalException)
            {
                detectionFailures++;
            }

            TimeSpan? delay = LaptopEventSource.NextDelay(info, detectionFailures, unansweredSince.Elapsed);
            if (delay == null) break;
            try { await Task.Delay(delay.Value, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }
}
