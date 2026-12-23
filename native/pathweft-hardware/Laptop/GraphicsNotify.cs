// Ported from LenovoLegionToolkit.Lib/Features/Hybrid/Notify/*.cs and HybridModeFeature.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
namespace Pathweft.Hardware.Laptop;

internal enum GraphicsNotifyKind
{
    None,
    Capability,
    FeatureFlags,
    GameZone
}

internal sealed record GraphicsNotifyResult(string State, int Attempts, string Interface, string Message)
{
    internal static readonly GraphicsNotifyResult Idle = new("idle", 0, "none", "");
}

// GPU-05: after a change to Integrated only, checks that the discrete card has left and notifies
// the firmware through only the interface the laptop has, at most three times.
internal sealed class GraphicsNotify(LenovoIo io)
{
    internal const int MaxAttempts = 3;
    private const uint CapabilityGpuStatus = 0x02070000;
    private const uint CapabilityGpuDidVid = 0x02090000;

    private GraphicsNotifyKind? detected;

    internal GraphicsNotifyResult LastResult { get; private set; } = GraphicsNotifyResult.Idle;

    internal GraphicsNotifyKind DetectInterface()
    {
        if (detected.HasValue) return detected.Value;
        // Catch only WmiUnavailableException when probing; transient failures (busy/timeout) propagate so we retry later.
        if (TryGetCapabilityHardwareId() != null) return (detected = GraphicsNotifyKind.Capability).Value;
        if (TryGetFeatureFlagsHardwareId() != null) return (detected = GraphicsNotifyKind.FeatureFlags).Value;
        if (LenovoFeatures.Card(io) != null) return (detected = GraphicsNotifyKind.GameZone).Value;
        return (detected = GraphicsNotifyKind.None).Value;
    }

    internal GraphicsNotifyResult Step(int attempt, out bool retry)
    {
        retry = false;
        GraphicsNotifyKind kind;
        try
        {
            kind = DetectInterface();
        }
        catch (Exception ex) when (LenovoIo.Failed(ex) && ex is not WmiUnavailableException)
        {
            retry = attempt < MaxAttempts;
            LastResult = new(retry ? "retrying" : "error", attempt, "unknown", $"Firmware busy while checking graphics interface: {ex.Message}");
            return LastResult;
        }

        if (kind == GraphicsNotifyKind.None)
        {
            LastResult = new("unsupported", attempt, "none", "No graphics notification interface found.");
            return LastResult;
        }

        try
        {
            var card = kind switch
            {
                GraphicsNotifyKind.Capability => TryGetCapabilityHardwareId(),
                GraphicsNotifyKind.FeatureFlags => TryGetFeatureFlagsHardwareId(),
                GraphicsNotifyKind.GameZone => LenovoFeatures.Card(io),
                _ => null
            };
            if (card == null)
            {
                LastResult = new("unsupported", attempt, InterfaceName(kind), "Discrete graphics hardware id unavailable.");
                return LastResult;
            }

            bool present = io.Do("the graphics cards", h => h.DiscretePresent(card.Value.Vendor, card.Value.Device));
            Notify(kind, present);

            int wanted = io.ZoneGet("GetIGPUModeStatus");
            bool wantOff = wanted == 1 || (wanted == 2 && io.Do("the power state", h => h.SystemPower()).Line == PowerLine.Battery);

            if (!wantOff)
            {
                LastResult = new("not_needed", attempt, InterfaceName(kind), "Integrated only is no longer active.");
                return LastResult;
            }

            if (!present)
            {
                LastResult = new("ejected", attempt, InterfaceName(kind), "Discrete graphics card is off.");
                return LastResult;
            }

            if (attempt < MaxAttempts)
            {
                retry = true;
                LastResult = new("retrying", attempt, InterfaceName(kind), $"Discrete graphics card still present (attempt {attempt} of {MaxAttempts}).");
            }
            else
            {
                LastResult = new("still_present", attempt, InterfaceName(kind), "Discrete graphics card stayed present after three checks.");
            }
            return LastResult;
        }
        catch (Exception ex) when (LenovoIo.Failed(ex) && ex is not WmiUnavailableException)
        {
            retry = attempt < MaxAttempts;
            LastResult = new(retry ? "retrying" : "error", attempt, InterfaceName(kind), $"Graphics notification failed: {ex.Message}");
            return LastResult;
        }
    }

    internal void Reset() => LastResult = GraphicsNotifyResult.Idle;

    private void Notify(GraphicsNotifyKind kind, bool present)
    {
        int value = present ? 1 : 0;
        switch (kind)
        {
            case GraphicsNotifyKind.Capability:
                io.Do("SetFeatureValue", h => h.Call("LENOVO_OTHER_METHOD", "SetFeatureValue", null, ("IDs", CapabilityGpuStatus), ("value", value)));
                break;
            case GraphicsNotifyKind.FeatureFlags:
                io.Do("Set_DGPU_Device_Status", h => h.Call("LENOVO_OTHER_METHOD", "Set_DGPU_Device_Status", null, ("Status", value)));
                break;
            case GraphicsNotifyKind.GameZone:
                io.ZoneSet("NotifyDGPUStatus", value, "Status");
                break;
        }
    }

    private (string Vendor, string Device)? TryGetCapabilityHardwareId()
    {
        try
        {
            uint val = Convert.ToUInt32(io.Do("GetFeatureValue", h => h.Call("LENOVO_OTHER_METHOD", "GetFeatureValue", "Value", ("IDs", CapabilityGpuDidVid))));
            uint vendor = val & 0xFFFF;
            uint device = val >> 16;
            return vendor == 0 || device == 0 ? null : ($"{vendor:X4}", $"{device:X4}");
        }
        catch (WmiUnavailableException) { return null; }
    }

    private (string Vendor, string Device)? TryGetFeatureFlagsHardwareId()
    {
        try
        {
            uint val = Convert.ToUInt32(io.Do("Get_DGPU_Device_DIDVID", h => h.Call("LENOVO_OTHER_METHOD", "Get_DGPU_Device_DIDVID", "Data")));
            uint vendor = val & 0xFFFF;
            uint device = val >> 16;
            return vendor == 0 || device == 0 ? null : ($"{vendor:X4}", $"{device:X4}");
        }
        catch (WmiUnavailableException) { return null; }
    }

    private static string InterfaceName(GraphicsNotifyKind kind) => kind switch
    {
        GraphicsNotifyKind.Capability => "capability",
        GraphicsNotifyKind.FeatureFlags => "feature_flags",
        GraphicsNotifyKind.GameZone => "gamezone",
        _ => "none"
    };
}
