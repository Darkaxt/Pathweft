// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit):
// Lib/Settings/ApplicationSettings.cs.
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileExplorer.Tuning;

internal sealed record PlanAssignment(Guid PlanId, string PlanName);

/// A plan's processor value as it was before Pathweft's first change of that plan.
internal sealed record ProcessorValue(Guid Setting, bool Battery, uint Value);

internal sealed record PlanSettingsData(
    Dictionary<string, PlanAssignment> ModePlans = null,
    Dictionary<string, PlanAssignment> PresetPlans = null,
    Dictionary<string, ProcessorValue[]> UndoBaselines = null)
{
    internal bool AnyModePlan => ModePlans is { Count: > 0 } || PresetPlans is { Count: > 0 };

    internal PlanAssignment GetModePlan(string modeId)
    {
        if (string.IsNullOrWhiteSpace(modeId) || ModePlans == null) return null;
        return ModePlans.TryGetValue(modeId.ToLowerInvariant(), out var found) ? found : null;
    }

    internal PlanAssignment GetPresetPlan(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId) || PresetPlans == null) return null;
        return PresetPlans.TryGetValue(presetId, out var found) ? found : null;
    }

    internal ProcessorValue[] GetUndoBaseline(Guid planId)
    {
        if (UndoBaselines == null) return null;
        return UndoBaselines.TryGetValue(planId.ToString("D"), out var found) ? found : null;
    }

    internal PlanSettingsData WithModePlan(string modeId, PlanAssignment assignment)
    {
        var copy = new Dictionary<string, PlanAssignment>(ModePlans ?? [], StringComparer.OrdinalIgnoreCase);
        string key = modeId.ToLowerInvariant();
        if (assignment == null || assignment.PlanId == Guid.Empty) copy.Remove(key);
        else copy[key] = assignment;
        return this with { ModePlans = copy };
    }

    internal PlanSettingsData WithPresetPlan(string presetId, PlanAssignment assignment)
    {
        var copy = new Dictionary<string, PlanAssignment>(PresetPlans ?? [], StringComparer.OrdinalIgnoreCase);
        if (assignment == null || assignment.PlanId == Guid.Empty) copy.Remove(presetId);
        else copy[presetId] = assignment;
        return this with { PresetPlans = copy };
    }

    internal PlanSettingsData WithUndoBaselineIfMissing(Guid planId, ProcessorValue[] before)
    {
        string key = planId.ToString("D");
        if (UndoBaselines != null && UndoBaselines.ContainsKey(key)) return this;
        var copy = new Dictionary<string, ProcessorValue[]>(UndoBaselines ?? [], StringComparer.OrdinalIgnoreCase)
        {
            [key] = before,
        };
        return this with { UndoBaselines = copy };
    }

    internal PlanSettingsData WithoutUndoBaseline(Guid planId)
    {
        string key = planId.ToString("D");
        if (UndoBaselines == null || !UndoBaselines.ContainsKey(key)) return this;
        var copy = new Dictionary<string, ProcessorValue[]>(UndoBaselines, StringComparer.OrdinalIgnoreCase);
        copy.Remove(key);
        return this with { UndoBaselines = copy };
    }
}

internal static class PlanSettings
{
    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static readonly object CacheSync = new();
    static PlanSettingsData lastGood = new();

    internal static string FilePath => Path.Combine(Settings.Dir, "power-plans.json");

    internal static PlanSettingsData Read() => Read(FilePath, out _);

    internal static PlanSettingsData Read(out string damaged) => Read(FilePath, out damaged);

    internal static PlanSettingsData Read(string path, out string damaged)
    {
        damaged = null;
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            var empty = new PlanSettingsData();
            if (string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase))
                lock (CacheSync) lastGood = empty;
            return empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (CacheSync) return string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase) ? lastGood : new PlanSettingsData();
        }

        try
        {
            var data = JsonSerializer.Deserialize<PlanSettingsData>(text, Format);
            if (data != null)
            {
                if (string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase))
                    lock (CacheSync) lastGood = data;
                return data;
            }
        }
        catch (JsonException) { }

        damaged = path + ".damaged";
        try
        {
            if (File.GetLastWriteTimeUtc(damaged) != File.GetLastWriteTimeUtc(path))
                File.Copy(path, damaged, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new PlanSettingsData();
    }

    internal static void Write(PlanSettingsData data) => Write(FilePath, data);

    internal static void Write(string path, PlanSettingsData data)
    {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string partial = path + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(data ?? new PlanSettingsData(), Format));
        File.Move(partial, path, overwrite: true);
        if (string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase))
            lock (CacheSync) lastGood = data ?? new PlanSettingsData();
    }
}
