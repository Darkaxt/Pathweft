// Test operations adapted from THRM frontend/src/app/lib/cooling-benefit.ts and noise-test.ts (695dfb5), https://github.com/TIANLI0/THRM.
using System.Text.Json;

namespace FileExplorer.Thermals;

internal static partial class CoolerClient
{
    private static readonly JsonSerializerOptions TestJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    internal static async Task<JsonElement> BenefitAsync(string action, Guid? owner, CancellationToken cancel, string workload = null)
        => (await HardwareClient.Shared.RequestAsync("cooler_benefit", new { action, owner, workload }, cancel).ConfigureAwait(false))
            ?? throw new InvalidOperationException(HardwareClient.Shared.LastError ?? "The hardware service did not answer.");
    internal static async Task<JsonElement> NoiseLeaseAsync(string action, Guid owner, CancellationToken cancel,
        int rpm = 0, NoisePointResult[] points = null)
        => (await HardwareClient.Shared.RequestAsync("noise_lease", new
        {
            action, owner, rpm, points = points?.Select(p => new { rpm = p.Rpm, db = p.Db }).ToArray(),
        }, cancel).ConfigureAwait(false)) ?? throw new InvalidOperationException(HardwareClient.Shared.LastError ?? "The hardware service did not answer.");

    internal static CoolingReport BenefitReport(JsonElement root) => root.TryGetProperty("report", out var report)
        && report.ValueKind == JsonValueKind.Object ? report.Deserialize<CoolingReport>(TestJson) : null;
    internal sealed record CoolingReport(DateTimeOffset Created, string Cooler, string Cpu, string Gpu, string Workload,
        CoolingPoint[] Steps, CoolingAnalysis Analysis);
    internal sealed record CoolingPoint(int TargetRpm, int ActualRpm, double Temperature, double Power, double LaptopFan);
    internal sealed record CoolingSensorDelta(string Name, double Baseline, double Top, double Delta);
    internal sealed record CoolingAnalysis(string Regime, string[] Warnings, int BaselineRpm, int TopRpm,
        double TempDelta, double PowerDelta, double FanDelta, double TempPer1000, double PowerPer1000, double FanPer1000,
        int KneeRpm, int? WorthwhileRpm, CoolingSensorDelta[] SensorDeltas);
}
