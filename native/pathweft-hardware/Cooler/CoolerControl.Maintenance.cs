// THERM-50 and THERM-52 (docs/THERMALS-COOLER.md): controller maintenance (initialize, clear_latch, factory_reset)
// and debug mode / frame history / raw console, ported from THRM (github.com/TIANLI0/THRM, commit 695dfb5,
// internal/coreapp/system_device.go, ipc_handlers_device.go, config_control.go; MIT).
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

internal sealed partial class CoolerControl
{
    private sealed record ReplayStep(string Step, bool Ok, string Error);

    /// THERM-50: local-pipe-only controller maintenance. Refuses disconnected, suspended, shutdown, THRM-owned or
    /// non-BS2/BS3 coolers. Runs on the control thread (`Run`), so no other control request runs concurrently.
    private object Maintenance(JsonElement r)
    {
        string action = Choice(r, "action", ["initialize", "clear_latch", "factory_reset"])
            ?? throw new CoolerException("action is initialize, clear_latch or factory_reset");
        if (shutDown) throw new CoolerException("Windows is shutting down.");
        if (suspended) throw new CoolerException("The PC is asleep or waiting for you after a wake.");
        CheckThrm();
        if (thrmRunning) throw new CoolerException("THRM is running. Close THRM first so two programs never control the cooler.");
        var d = device;
        if (d == null || d.Broken) throw new CoolerException("The cooler is not connected.");
        if (!d.SupportsMaintenance) throw new CoolerException("Controller maintenance is only supported on BS2/BS3 coolers.");

        CoolerConfig cfg;
        int? preRealtimeTarget;
        lock (sync)
        {
            cfg = config;
            preRealtimeTarget = d.Status is { Realtime: true } st ? st.TargetRpm
                : cfg.Mode == "curve" && lastTarget >= 0 ? lastTarget : null;
        }

        byte ackStatus = d.Maintenance(action);
        bool alreadyInitialized = action == "initialize" && ackStatus == 5;
        log.Write($"Cooler: maintenance {action} accepted (status 0x{ackStatus:X2}).");

        var steps = new List<ReplayStep>();
        if (action is "initialize" or "factory_reset")
        {
            ResetSmartLight();
            steps.AddRange(ReplayWithSteps(cfg, mode: true, startup: true, includeLights: true, explicitLights: true, preRealtimeTarget: preRealtimeTarget));
            ArmReplayAfterSetting();
        }

        try
        {
            d.Query();
            steps.Add(new("refresh", true, null));
        }
        catch (CoolerException ex)
        {
            steps.Add(new("refresh", false, ex.Message));
            log.Write("Cooler: maintenance refresh failed: " + ex.Message);
        }

        bool partial = steps.Any(s => !s.Ok);
        return new
        {
            ok = true,
            action,
            outcome = partial ? "partial" : "applied",
            status = ackStatus,
            already_initialized = alreadyInitialized,
            steps,
            device = DeviceInfoPayload(d),
        };
    }

    /// Shared replay path returning per-step outcomes (used by startup Replay and THERM-50 Maintenance).
    /// Order matches THRM system_device.go: mode, gear light, smart start/stop, lights (when requested), power-on start.
    private List<ReplayStep> ReplayWithSteps(CoolerConfig cfg, bool mode, bool startup, bool includeLights, bool explicitLights, int? preRealtimeTarget)
    {
        var steps = new List<ReplayStep>();
        void Attempt(string name, Action action)
        {
            if (shutDown) return; // THERM-28: the replay stops at a shutdown.
            try { action(); steps.Add(new(name, true, null)); log.Debug($"Cooler replay {name}: ok"); }
            catch (CoolerException ex) { steps.Add(new(name, false, ex.Message)); log.Debug($"Cooler replay {name}: failed ({ex.Message})"); }
        }

        if (mode)
        {
            Attempt("fan mode", () =>
            {
                if (cfg.Mode == "curve" && preRealtimeTarget is int rt)
                {
                    int clamped = Math.Clamp(rt, 0, CoolerDevice.MaxRpm);
                    device.SetRpm(clamped);
                    lock (sync) lastTarget = clamped;
                }
                else ApplyMode(cfg, startup);
            });
        }
        Attempt("gear light", () => device.SetGearLight(cfg.GearLight));
        Attempt("smart start/stop", () => device.SetSmartStartStop(Array.IndexOf(CoolerConfig.StartStop, cfg.SmartStartStop)));
        if (includeLights && device.HasLightStrip)
            Attempt("lights", () => ApplyLights(cfg, explicitApply: explicitLights));
        Attempt("power-on start", () => device.SetPowerOnStart(cfg.PowerOnStart));
        replayed = true;
        return steps;
    }

    /// THERM-52: debug mode state, details (connection, transport, sampler, helper) and bounded 100-frame history.
    private object DebugSnapshot()
    {
        lock (sync)
        {
            var d = device;
            return new
            {
                ok = true,
                debug_mode = config.DebugMode,
                details = new
                {
                    state,
                    connected = d != null && !d.Broken,
                    model = d?.Model,
                    firmware = d?.Firmware,
                    tier = d?.Tier,
                    transport = d == null ? "none" : (open != null ? "hid" : "none"),
                    link_alive = d?.Alive ?? false,
                    status_fresh = d?.StatusFresh ?? false,
                    sample_ready = sampleSeq != (d != null ? connectedSampleSeq : 0),
                    sample_seq = sampleSeq,
                    error = Errors(),
                    thrm_running = thrmRunning,
                    suspended,
                },
                frames = config.DebugMode && d != null ? d.GetDebugFrames() : [],
            };
        }
    }

    /// THERM-52: raw debug console send. Requires debug mode on; non-read commands require confirmed=true.
    private object DebugSend(JsonElement r)
    {
        CoolerConfig cfg;
        lock (sync) cfg = config;
        if (!cfg.DebugMode) throw new CoolerException("Turn on Debug mode first.");
        if (shutDown) throw new CoolerException("Windows is shutting down.");
        if (suspended) throw new CoolerException("The PC is asleep or waiting for you after a wake.");
        CheckThrm();
        if (thrmRunning) throw new CoolerException("THRM is running. Close THRM first so two programs never control the cooler.");
        var d = device;
        if (d == null || d.Broken) throw new CoolerException("The cooler is not connected.");

        string input = Str(r, "input") ?? throw new CoolerException("Enter a command in hexadecimal.");
        int waitMs = Int(r, "wait_ms", 0, CoolerDebug.MaxWaitMs) ?? CoolerDebug.DefaultWaitMs;
        bool confirmed = Bool(r, "confirmed") == true;

        var result = d.SendDebugCommand(input, waitMs, confirmed);
        return new
        {
            ok = true,
            command = $"0x{result.Command:X2}",
            is_read = result.IsRead,
            frame_hex = result.FrameHex,
            raw_hex = result.RawHex,
            wait_ms = result.WaitMs,
            frames = result.Frames,
        };
    }
}
