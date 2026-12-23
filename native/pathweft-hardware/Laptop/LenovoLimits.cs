// LN-03 (docs/LENOVO.md): the Custom mode's limits, their ranges and applying a preset. Ported from Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b), Controllers/GodMode. Pathweft keeps to the ranges the
// firmware lists: the toolkit's range offsets are left out.
using System.Globalization;

namespace Pathweft.Hardware.Laptop;

/// One limit as the firmware lists it: a range with a step, or a list of allowed values.
internal sealed record LaptopLimit(string Id, int Value, int Min, int Max, int Step, int[] Steps, int? Default)
{
    /// The nearest allowed value.
    public int Fit(int wanted)
    {
        if (Steps.Length > 0) return Steps.MinBy(s => Math.Abs((long)s - wanted));
        int bounded = Math.Clamp(wanted, Min, Max);
        return Math.Clamp(Min + (int)Math.Round((bounded - Min) / (double)Step, MidpointRounding.AwayFromZero) * Step, Min, Max);
    }
}

internal sealed class LenovoLimits(LenovoIo io, LenovoCapabilities has)
{
    private const uint ModeMask = 0xFFFF00FF, FullSpeedId = 0x04020000;

    /// id, the current interface's capability, and the older interface's class, get and set method, outputs and set input.
    private sealed record Source(string Id, uint Capability, string Class = null, string Get = null, string Current = null, string Min = null, string Max = null,
        string Set = null, string Input = "value", string DefaultMethod = null, string Default = null, string ByMode = null);

    private const string Cpu = "LENOVO_CPU_METHOD", Gpu = "LENOVO_GPU_METHOD";
    private static readonly Source[] Sources =
    [
        new("cpu_long", 0x0102FF00, Cpu, "CPU_Get_LongTerm_PowerLimit", "CurrentLongTerm_PowerLimit", "MinLongTerm_PowerLimit", "MaxLongTerm_PowerLimit",
            "CPU_Set_LongTerm_PowerLimit", "value", "CPU_Get_Default_PowerLimit", "DefaultLongTermPowerlimit", "DefaultLongTermPowerlimit"),
        new("cpu_short", 0x0101FF00, Cpu, "CPU_Get_ShortTerm_PowerLimit", "CurrentShortTerm_PowerLimit", "MinShortTerm_PowerLimit", "MaxShortTerm_PowerLimit",
            "CPU_Set_ShortTerm_PowerLimit", "value", "CPU_Get_Default_PowerLimit", "DefaultShortTermPowerlimit", "DefaultShortTermPowerlimit"),
        new("cpu_peak", 0x0103FF00, Cpu, "CPU_Get_Peak_PowerLimit", "CurrentPeakPowerLimit", "MinPeakPowerLimit", "MaxPeakPowerLimit",
            "CPU_Set_Peak_PowerLimit", "CurrentPeakPowerLimit", null, "DefaultPeakPowerLimit", "DefaultPeakPowerLimit"),
        new("cpu_cross", 0x0106FF00, Cpu, "CPU_Get_Cross_Loading_PowerLimit", "CurrentCpuCrossLoading", "MinCpuCrossLoading", "MaxCpuCrossLoading",
            "CPU_Set_Cross_Loading_PowerLimit", "CurrentCpuCrossLoading", null, "DefaultCpuCrossLoading", "DefaultCpuCrossLoading"),
        new("cpu_tau", 0x0107FF00),
        new("apu_sppt", 0x0105FF00, Cpu, "Get_APU_sPPT_PowerLimit", "CurrenAPUsPPTPowerLimit", "MinAPUsPPTPowerLimit", "MaxAPUsPPTPowerLimit",
            "Set_APU_sPPT_PowerLimit", "CurrentAPUsPPTPowerLimit", null, "DefaultAPUsPPTPowerLimit", "DefaultAPUsPPTPowerLimit"),
        new("cpu_temp", 0x0104FF00, Cpu, "CPU_Get_Temperature_Control", "CurrentTemperatueControl", "MinTemperatueControl", "MaxTemperatueControl",
            "CPU_Set_Temperature_Control", "CurrentTemperatureControl", null, "DefaultTemperatueControl", "DefaultTemperatueControl"),
        new("gpu_boost", 0x0201FF00, Gpu, "GPU_Get_PPAB_PowerLimit", "CurrentPPAB_PowerLimit", "MinPPAB_PowerLimit", "MaxPPAB_PowerLimit",
            "GPU_Set_PPAB_PowerLimit", "value", "GPU_Get_Default_PPAB_cTGP_PowerLimit", "Default_PPAB_Powerlimit", "Default_PPAB_Powerlimit"),
        new("gpu_tgp", 0x0202FF00, Gpu, "GPU_Get_cTGP_PowerLimit", "Current_cTGP_PowerLimit", "Min_cTGP_PowerLimit", "Max_cTGP_PowerLimit",
            "GPU_Set_cTGP_PowerLimit", "value", "GPU_Get_Default_PPAB_cTGP_PowerLimit", "Default_cTGP_Powerlimit", "Default_cTGP_Powerlimit"),
        new("gpu_temp", 0x0203FF00, Gpu, "GPU_Get_Temperature_Limit", "CurrentTemperatueLimit", "MinTemperatueLimit", "MaxTemperatueLimit",
            "GPU_Set_Temperature_Limit", "CurrentTemperatureLimit", null, "DefaultTemperatueLimit"),
        new("gpu_offset", 0x0204FF00),
        new("gpu_to_cpu", 0x020BFF00),
    ];

    public static readonly string[] Ids = Sources.Select(s => s.Id).ToArray();

    /// The limits the firmware lists, with their value now. The ranges are read once.
    public LaptopLimit[] Read()
    {
        ranges ??= has.Preset switch { "values" => Listed(), "methods" => Asked(), _ => [] };
        return ranges.Select(r => r with { Value = Try(() => Current(r.Id), r.Value) }).ToArray();
    }
    private LaptopLimit[] ranges;

    private static T Try<T>(Func<T> read, T otherwise)
    {
        try { return read(); }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { return otherwise; }
    }

    private static Source Of(string id) => Sources.First(s => s.Id == id);
    private static int Number(object value) => Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private int Current(string id)
    {
        var s = Of(id);
        return has.Preset == "values" ? io.Feature(s.Capability & ModeMask) : io.Read(s.Class, s.Get, s.Current);
    }

    private LaptopLimit[] Listed()
    {
        var rows = io.Rows("LENOVO_CAPABILITY_DATA_01", "IDs", "DefaultValue", "MinValue", "MaxValue", "Step")
            .Where(r => r.Values.All(v => v != null)).GroupBy(r => unchecked((uint)Convert.ToInt64(r["IDs"], CultureInfo.InvariantCulture))).ToDictionary(g => g.Key, g => g.First());
        var lists = Try(() => io.Rows("LENOVO_DISCRETE_DATA", "IDs", "Value").Where(r => r.Values.All(v => v != null)).ToLookup(r => unchecked((uint)Convert.ToInt64(r["IDs"], CultureInfo.InvariantCulture)), r => Number(r["Value"])), null);
        var found = new List<LaptopLimit>();
        foreach (var s in Sources)
        {
            if (!rows.TryGetValue(s.Capability, out var r)) continue;
            int[] steps = lists?[s.Capability].Distinct().Order().ToArray() ?? [];
            int min = Number(r["MinValue"]), max = Number(r["MaxValue"]), step = Number(r["Step"]), normal = Number(r["DefaultValue"]);
            if (steps.Length == 0 && (step <= 0 || max <= min)) continue;
            found.Add(new(s.Id, normal, min, max, step, steps, normal));
        }
        return [.. found];
    }

    private LaptopLimit[] Asked()
    {
        var found = new List<LaptopLimit>();
        foreach (var s in Sources.Where(s => s.Class != null))
            try
            {
                int min = io.Read(s.Class, s.Get, s.Min), max = io.Read(s.Class, s.Get, s.Max), step = io.Read(s.Class, s.Get, "step");
                if (step <= 0 || max <= min) continue;
                found.Add(new(s.Id, io.Read(s.Class, s.Get, s.Current), min, max, step, [], Try(() => (int?)io.Read(s.Class, s.DefaultMethod ?? s.Get, s.Default), null)));
            }
            catch (Exception ex) when (LenovoIo.Failed(ex) && ex is not TimeoutException) { }
        return [.. found];
    }

    /// Writes one limit, already fitted to its range.
    private void Write(string id, int value)
    {
        var s = Of(id);
        if (has.Preset == "values") io.Feature(s.Capability & ModeMask, value);
        else io.Write(s.Class, s.Set, (s.Input, value));
    }

    /// MODE-02: firmware defaults for Quiet, Balance or Performance where listed.
    /// Matches GodModeController.cs:895-925 (Legacy: LENOVO_DEFAULT_VALUE_IN_DIFFERENT_MODE_DATA)
    /// and GodModeController.cs:1326-1341 (Legion: (CapabilityID & 0xFFFF00FF) + ((mode + 1) << 8)).
    public Dictionary<string, int> DefaultsForMode(string mode)
    {
        int modeNum = mode?.ToLowerInvariant() switch
        {
            "quiet" => 1,
            "balance" => 2,
            "performance" => 3,
            _ => 0
        };
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (modeNum == 0) return result;
        try
        {
            if (has.Preset == "values")
            {
                uint modeByte = (uint)modeNum << 8;
                var rows = io.Rows("LENOVO_CAPABILITY_DATA_01", "IDs", "DefaultValue")
                    .Where(r => r.Values.All(v => v != null))
                    .GroupBy(r => unchecked((uint)Convert.ToInt64(r["IDs"], CultureInfo.InvariantCulture)))
                    .ToDictionary(g => g.Key, g => g.First());
                foreach (var s in Sources)
                {
                    uint id = (s.Capability & ModeMask) + modeByte;
                    if (rows.TryGetValue(id, out var row))
                    {
                        int val = Number(row["DefaultValue"]);
                        if (val >= 0) result[s.Id] = val;
                    }
                }
            }
            else if (has.Preset == "methods")
            {
                string[] fields = ["Mode", .. Sources.Where(s => s.ByMode != null).Select(s => s.ByMode).Distinct()];
                var rows = io.Rows("LENOVO_DEFAULT_VALUE_IN_DIFFERENT_MODE_DATA", fields);
                var row = rows.FirstOrDefault(r => r.TryGetValue("Mode", out var m) && m != null && Number(m) == modeNum);
                if (row != null)
                {
                    foreach (var s in Sources.Where(s => s.ByMode != null))
                        if (row.TryGetValue(s.ByMode, out var v) && v != null)
                            result[s.Id] = Number(v);
                }
            }
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { }
        return result;
    }

    private string[] defaultModes;
    /// Read once: the firmware's tables do not change while the service runs.
    public string[] AvailableDefaultModes() =>
        defaultModes ??= new[] { "quiet", "balance", "performance" }.Where(m => DefaultsForMode(m).Count > 0).ToArray();

    /// MODE-02: platform minimum fan table for Custom presets (GodModeController.cs:1054, Compatibility.cs:481).
    /// LegacyLegion (Preset == "methods"): [0, 0, 0, 0, 0, 0, 0, 1, 3, 5]; all other platforms: [1, 1, 1, 1, 1, 1, 1, 1, 3, 5].
    public static int[] PlatformFanMinimum(LenovoCapabilities has) =>
        has?.Preset == "methods"
            ? Cooler.LaptopFollow.OlderMinimum
            : Cooler.LaptopFollow.Minimum;

    public bool? FullSpeed() => Try<bool?>(() => has.Preset == "values" && has.Has(FullSpeedId) ? io.Feature(FullSpeedId) != 0 : io.Read("LENOVO_FAN_METHOD", "Fan_Get_FullSpeed", "Status") != 0, null);
    public void FullSpeed(bool on)
    {
        if (has.Preset == "values" && has.Has(FullSpeedId)) io.Feature(FullSpeedId, on ? 1 : 0);
        else io.Write("LENOVO_FAN_METHOD", "Fan_Set_FullSpeed", ("Status", on ? 1 : 0));
    }

    /// Writes every limit of the preset; the ids the firmware refused. A limit the preset does not name gets the firmware's default, so
    /// a value left by an earlier preset does not stay.
    public List<string> Apply(IReadOnlyDictionary<string, int> values, Func<bool> stop)
    {
        var failed = new List<string>();
        foreach (var limit in Read())
        {
            if (stop()) throw new LaptopException("The laptop left Custom mode while the preset was being applied.");
            int? wanted = values.TryGetValue(limit.Id, out int v) ? v : limit.Default;
            if (wanted is not int target) continue;
            try { Write(limit.Id, limit.Fit(target)); }
            catch (Exception ex) when (LenovoIo.Failed(ex))
            {
                failed.Add(limit.Id);
                if (ex is TimeoutException) return [.. failed, .. Read().SkipWhile(l => l.Id != limit.Id).Skip(1).Select(l => l.Id)];
            }
        }
        return failed;
    }

    /// Compares readable limits against the effective wanted values; adds mismatches to failed and unreadable ones to unverified.
    public void Verify(IReadOnlyDictionary<string, int> values, List<string> failed, List<string> unverified)
    {
        foreach (var limit in Read())
        {
            if (failed.Contains(limit.Id)) continue;
            int? wanted = values.TryGetValue(limit.Id, out int v) ? v : limit.Default;
            if (wanted is not int target) continue;
            int effective = limit.Fit(target);
            try
            {
                if (Current(limit.Id) != effective) failed.Add(limit.Id);
            }
            catch (Exception ex) when (LenovoIo.Failed(ex)) { unverified.Add(limit.Id); }
        }
    }

    /// The older interface's limits stay in force outside Custom, so the new mode's own values are written back
    /// (RestoreDefaultsLegacyAsync). The current interface keeps them per mode.
    public void Restore(int mode)
    {
        if (has.Preset != "methods") return;
        string[] fields = ["mode", .. Sources.Where(s => s.ByMode != null).Select(s => s.ByMode)];
        var row = Try(() => io.Rows("LENOVO_DEFAULT_VALUE_IN_DIFFERENT_MODE_DATA", fields).FirstOrDefault(r => r["mode"] != null && Number(r["mode"]) == mode), null);
        if (row == null) return;
        foreach (var s in Sources.Where(s => s.ByMode != null && row[s.ByMode] != null)) Try(() => { Write(s.Id, Number(row[s.ByMode])); return true; }, false);
    }
}
