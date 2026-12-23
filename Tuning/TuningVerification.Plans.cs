// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit):
// verification for Windows power plans, mode-to-plan mapping and processor settings.
#if DEBUG
using System.IO;

namespace FileExplorer.Tuning;

internal static class TuningVerificationPlans
{
    internal sealed class FakePowerPlans : IPowerPlans
    {
        internal readonly List<(Guid Id, string Name)> Schemes = [];
        internal readonly Dictionary<(Guid Plan, Guid Setting, bool Dc), uint> Values = [];
        internal readonly List<PowerSettingOption> BoostOptions =
        [
            new(0, "Disabled"),
            new(2, "Aggressive"),
        ];
        internal Guid? ActiveId;
        internal bool RefuseActivate, RefuseValues;
        internal int ActivateCalls;

        public Guid? Active => ActiveId;

        public IReadOnlyList<PowerPlanInfo> List() =>
            Schemes.Select(s => new PowerPlanInfo(s.Id, s.Name, s.Id == ActiveId)).ToArray();

        public bool Activate(Guid planId)
        {
            ActivateCalls++;
            if (RefuseActivate || Schemes.All(s => s.Id != planId)) return false;
            ActiveId = planId;
            return true;
        }

        public uint? ReadProcessorValue(Guid planId, Guid settingGuid, bool onBattery) =>
            Values.TryGetValue((planId, settingGuid, onBattery), out uint v) ? v : null;

        public bool WriteProcessorValue(Guid planId, Guid settingGuid, bool onBattery, uint value)
        {
            if (RefuseValues) return false;
            Values[(planId, settingGuid, onBattery)] = value;
            return true;
        }

        public IReadOnlyList<PowerSettingOption> PossibleValues(Guid settingGuid) =>
            settingGuid == ProcessorSettings.BoostMode ? BoostOptions : [];
    }

    internal static void RunPlans(Action<bool, string> check)
    {
        var balancedId = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        var perfId = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        var customPlanId = new Guid("11111111-2222-3333-4444-555555555555");
        var missingId = new Guid("99999999-8888-7777-6666-555555555555");

        var fake = new FakePowerPlans { ActiveId = balancedId };
        fake.Schemes.Add((balancedId, "Balanced"));
        fake.Schemes.Add((perfId, "High performance"));
        fake.Schemes.Add((customPlanId, "Custom plan"));

        // TUNE-01: list, active, and refused activation.
        var listed = fake.List();
        check(listed.Count == 3 && listed.Single(p => p.Active).Id == balancedId,
            "TUNE-01 lists power plans and marks the active one");

        fake.RefuseActivate = true;
        check(!fake.Activate(perfId) && fake.Active == balancedId,
            "TUNE-01 refused activation leaves the active plan unchanged");
        fake.RefuseActivate = false;

        // TUNE-02: ModePlans rules.
        var settings = new PlanSettingsData()
            .WithModePlan("performance", new PlanAssignment(perfId, "High performance"))
            .WithModePlan("custom", new PlanAssignment(perfId, "High performance"))
            .WithPresetPlan("preset-1", new PlanAssignment(customPlanId, "Custom plan"))
            .WithModePlan("extreme", new PlanAssignment(missingId, "Deleted plan"));

        var coord = new ModePlanCoordinator(fake, () => settings);

        // At helper start, the mode already on does not activate any plan.
        coord.Observe("performance", null);
        check(fake.Active == balancedId,
            "TUNE-02 initial mode at helper start activates nothing");

        // Leave as it is (balance has no assignment) does nothing.
        coord.Observe("balance", null);
        check(fake.Active == balancedId,
            "TUNE-02 mode set to Leave as it is does nothing");

        // Reaching performance activates its plan once.
        coord.Observe("performance", null);
        check(fake.Active == perfId,
            "TUNE-02 reaching a mode activates its assigned plan");

        // A plan chosen by hand stays until the next change.
        fake.Activate(balancedId);
        coord.Observe("performance", null);
        check(fake.Active == balancedId,
            "TUNE-02 hand-chosen plan stays while mode is unchanged");

        // Custom preset wins over Custom mode's plan.
        coord.Observe("custom", "preset-1");
        check(fake.Active == customPlanId,
            "TUNE-02 Custom preset plan wins over Custom mode plan");

        // Missing plan is reported by name and not replaced.
        var toMissing = coord.Observe("extreme", null);
        check(toMissing != null && fake.Active == customPlanId,
            "TUNE-02 missing plan is reported and not replaced");

        // Another preset while the laptop is not in Custom mode changes nothing; in Custom mode it does.
        coord.Observe("performance", "preset-2"); fake.Activate(balancedId);
        coord.Observe("performance", "preset-1");
        bool byHand = fake.Active == balancedId;
        coord.Observe("custom", "preset-2"); coord.Observe("custom", "preset-1");
        check(byHand && fake.Active == customPlanId, "TUNE-02 a preset counts only while Custom mode is on");

        // TUNE-03: damaged settings file is kept aside as .damaged.
        string tempDir = Path.Combine(Path.GetTempPath(), "pathweft-plans-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string path = Path.Combine(tempDir, "power-plans.json");
            File.WriteAllText(path, "{ broken json");
            var read = PlanSettings.Read(path, out string damaged);
            check(read != null && !string.IsNullOrEmpty(damaged) && File.Exists(damaged),
                "TUNE-03 damaged settings file is copied aside without throwing");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
#endif
