// Adapted from THRM internal/coolingbenefit/textreport.go (695dfb5), https://github.com/TIANLI0/THRM.
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text;

namespace Pathweft.Hardware.Cooler;

internal static class CoolerBenefitStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public static BenefitReport Read(string path) => File.Exists(path) ? JsonSerializer.Deserialize<BenefitReport>(File.ReadAllText(path), Json) : null;
    public static void Write(string path, BenefitReport report)
    {
        string next = path + ".tmp";
        File.WriteAllText(next, JsonSerializer.Serialize(report, Json));
        File.Move(next, path, overwrite: true);
    }
    public static void Clear(string path) => File.Delete(path);
}

internal static class CoolerBenefitText
{
    public static string Format(BenefitReport report, DateTimeOffset generated)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
        Line($"Pathweft cooling benefit report");
        Line($"===============================");
        Line($"Generated: {generated:yyyy-MM-dd'T'HH:mm:sszzz}");
        if (report == null) { Line($"\nNo measurement report is stored yet."); return text.ToString(); }
        Line($"\nMachine and workload\n--------------------");
        Line($"Measured at: {report.Created:yyyy-MM-dd'T'HH:mm:sszzz}");
        if (!string.IsNullOrWhiteSpace(report.Cooler)) Line($"Cooler model: {report.Cooler}");
        if (!string.IsNullOrWhiteSpace(report.Cpu)) Line($"CPU: {report.Cpu}");
        if (!string.IsNullOrWhiteSpace(report.Gpu)) Line($"GPU: {report.Gpu}");
        Line($"Workload: {(string.IsNullOrWhiteSpace(report.Workload) ? "not recorded by the user" : report.Workload)}");
        Line($"\nHow the data was collected\n--------------------------");
        Line($"The user holds one workload unchanged. At each speed the cooler spins up, then temperature must stay within 1.5 C across six polls after at least 30 s. The test samples for 15 s, marking the step unsettled if it still drifted at 150 s.");
        Line($"The cooler is the external pad; laptop fans are internal. Temperatures are C, power is W, and speeds are RPM. Zero means unavailable for individual temperature, power and fan fields.");
        var ordered = report.Steps.OrderBy(s => s.TargetRpm).ToArray();
        Line($"\nPer-step measurements\n---------------------");
        Line($" target  actual   cpuT   gpuT   cpuW   gpuW  cpuFan  gpuFan    n     dT     dW  settled  reached");
        foreach (var s in ordered)
            Line($"{s.TargetRpm,7} {s.ActualRpm,7} {s.CpuTemp,6:F1} {s.GpuTemp,6:F1} {s.CpuPower,6:F1} {s.GpuPower,6:F1} {s.CpuFan,7:F0} {s.GpuFan,7:F0} {s.Samples,4} {s.TempRange,6:F1} {s.PowerRange,6:F1}  {s.Settled,-7}  {s.Reached}");
        var rows = ordered.SelectMany(s => s.Sensors).GroupBy(p => p.Key).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
        Line($"\nPer-sensor readings (C) at each cooler speed\n-------------------------------------------");
        if (rows.Length == 0) Line($"No named sensors were recorded.");
        else
        {
            Line($"A blank cell means the sensor had no valid reading at that step.");
            Line($"Sensor | {string.Join(" | ", ordered.Select(s => s.TargetRpm.ToString(CultureInfo.InvariantCulture)))}");
            foreach (var row in rows)
            {
                var cells = ordered.Select(step => step.Sensors.FirstOrDefault(s => s.Key == row.Key)?.Value.ToString("F1", CultureInfo.InvariantCulture) ?? "");
                Line($"{row.First().Name} ({row.Key}) | {string.Join(" | ", cells)}");
            }
        }
        var a = report.Analysis;
        Line($"\nAnalysis produced by Pathweft\n-----------------------------");
        Line($"Compared range: {a.BaselineRpm} RPM -> {a.TopRpm} RPM");
        Line($"Changes: {a.TempDelta:+0.0;-0.0;0.0} C, {a.PowerDelta:+0.0;-0.0;0.0} W, {a.FanDelta:+0;-0;0} RPM internal fan");
        Line($"Per 1000 RPM: {a.TempPer1000:+0.0;-0.0;0.0} C, {a.PowerPer1000:+0.0;-0.0;0.0} W, {a.FanPer1000:+0.0;-0.0;0.0} RPM internal fan");
        Line($"Diminishing-returns knee: {a.KneeRpm} RPM");
        if (a.WorthwhileRpm is int speed) Line($"Best benefit per dB of added noise: {speed} RPM");
        string explanation = a.Regime switch
        {
            "Thermal limited" => "Added airflow primarily increased sustained power, not cooling.",
            "Power limited" => "Added airflow primarily reduced temperatures, not increasing sustained power.",
            "Mixed" => "Temperature fell and sustained power rose under this workload.",
            _ => "No meaningful change in temperature or power was detected.",
        };
        Line($"Regime: {a.Regime}. {explanation}");
        if (a.Warnings.Length == 0) Line($"Reliability: no problems detected.");
        else
        {
            Line($"Reliability warnings: interpret results with caution.");
            foreach (string warning in a.Warnings) Line($"  - {warning}");
        }
        if (report.Noise is { Length: >= 2 })
        {
            Line($"\nMeasured noise profile\n----------------------");
            Line($"Relative A-weighted dB above the quietest speed, not absolute sound pressure level.");
            foreach (var point in report.Noise.OrderBy(p => p.Rpm)) Line($"{point.Rpm,7} {point.Db:F1}");
        }
        return text.ToString();
    }
}
