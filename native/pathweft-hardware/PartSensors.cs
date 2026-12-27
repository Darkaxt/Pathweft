namespace Pathweft.Hardware;

/// THERM-23: which of a component's temperature sensors is its reading. Memory modules and drives also list their
/// thresholds (High Limit, Critical High Limit, Warning, Critical) and the sensor's resolution as temperature
/// sensors; those are fixed numbers, never readings, so they are never shown as one.
internal static class PartSensors
{
    internal static bool Plausible(float? value) => value is > 5 and < 130;

    /// THRM NormalizeWatts (THRM issues 41 and 70): a laptop card waking from D3cold can report 593 W, while 255 to 260 W under
    /// a steady load is real; other parts can go above 500 W. Nothing and less than nothing are no reading; one decimal is kept.
    internal static float? Watts(float? watts, string part) =>
        watts is > 0 and var w && w <= (part?.Contains("Laptop", StringComparison.OrdinalIgnoreCase) == true ? 500 : 2000) ? MathF.Round(w, 1) : null;

    internal static bool Threshold(string name) => name != null && (name.Contains("Limit", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Resolution", StringComparison.OrdinalIgnoreCase) || name.Contains("Warning", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Critical", StringComparison.OrdinalIgnoreCase));

    /// A memory module's one reading (LibreHardwareMonitor names it "DIMM #n"); null when it has none.
    internal static float? Module(IEnumerable<(string Name, float? Value)> temperatures) =>
        temperatures.Where(t => !Threshold(t.Name) && Plausible(t.Value)).Select(t => t.Value).FirstOrDefault();

    /// A drive's reading: Composite or Temperature first, then its other sensors; null when the drive, or the USB
    /// bridge in front of it, reports nothing but its thresholds.
    internal static float? Drive(IEnumerable<(string Name, float? Value)> temperatures) =>
        temperatures.Where(t => !Threshold(t.Name) && Plausible(t.Value))
            .OrderByDescending(t => t.Name.Contains("Composite", StringComparison.OrdinalIgnoreCase) || t.Name.Equals("Temperature", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Value).FirstOrDefault();
}
