#if DEBUG
using FileExplorer.Graphics;

namespace FileExplorer;

public partial class MainWindow
{
    sealed class FakeGraphicsReader : IGraphicsCardReader
    {
        internal GraphicsCardStatus Next = GraphicsCardStatus.Empty();
        public Task<GraphicsCardStatus> ReadAsync(bool hybridMode, CancellationToken cancel) => Task.FromResult(Next);
    }

    sealed class FakeGpuPreferenceStore : IGpuPreferenceStore
    {
        internal readonly Dictionary<string, string> Raw = new(StringComparer.OrdinalIgnoreCase);
        public GpuPreference Get(string exePath) => Raw.TryGetValue(exePath, out string v) ? RegistryGpuPreferenceStore.Parse(v) : GpuPreference.Default;
        public bool Set(string exePath, GpuPreference preference)
        {
            Raw.TryGetValue(exePath, out string existing);
            string updated = RegistryGpuPreferenceStore.UpdateValue(existing ?? "", preference);
            if (string.IsNullOrEmpty(updated)) Raw.Remove(exePath); else Raw[exePath] = updated;
            return true;
        }
    }

    sealed class FakeGraphicsActions : IGraphicsCardActions
    {
        internal readonly List<string> Calls = [];
        internal bool CloseSucceeds = true;
        public Task<(bool Closed, string Error)> CloseProcessPolitelyAsync(int pid, string name, CancellationToken cancel)
        {
            Calls.Add($"close:{pid}:{name}");
            return Task.FromResult((CloseSucceeds, CloseSucceeds ? null : "stayed open"));
        }
        public Task<(bool Ended, string Error)> EndProcessAsync(int pid, string name, CancellationToken cancel)
        {
            Calls.Add($"end:{pid}:{name}");
            return Task.FromResult((true, (string)null));
        }
        public Task<(bool Ok, string Message)> RestartCardAsync(string deviceId, CancellationToken cancel)
        {
            Calls.Add($"restart:{deviceId}");
            return Task.FromResult((true, "Graphics card restarted."));
        }
    }

    sealed class FakeKeepAwakeDriver : IKeepAwakeDriver
    {
        internal readonly List<string> Calls = [];
        public bool StartHold() { Calls.Add("start"); return true; }
        public void StopHold() => Calls.Add("stop");
        public bool ApplyPinMode(KeepAwakePinMode mode) { Calls.Add("pin:" + mode); return true; }
        public void ResetAutomaticState() => Calls.Add("reset");
        public void Dispose() => Calls.Add("dispose");
    }

    internal async Task VerifyGraphics238Async(Action<bool, string> check)
    {
        // GPU-01, GPU-02, GPU-04
        var reader = new FakeGraphicsReader();
        var prefs = new FakeGpuPreferenceStore();
        prefs.Raw[@"C:\Games\sample.exe"] = "SwapEffectUpgradeEnable=1;GpuPreference=2;";
        var actions = new FakeGraphicsActions();
        var view = new GraphicsCardView(reader, prefs, actions, () => true);

        // GPU-04: preference preserves other flags
        check(prefs.Get(@"C:\Games\sample.exe") == GpuPreference.HighPerformance, "GPU-04 reads HighPerformance preference");
        prefs.Set(@"C:\Games\sample.exe", GpuPreference.PowerSaving);
        check(prefs.Raw[@"C:\Games\sample.exe"] == "SwapEffectUpgradeEnable=1;GpuPreference=1;", "GPU-04 preserves other flags on write");
        prefs.Set(@"C:\Games\sample.exe", GpuPreference.Default);
        check(prefs.Raw[@"C:\Games\sample.exe"] == "SwapEffectUpgradeEnable=1;", "GPU-04 keeps other flags when reset to Default");

        // GPU-01: off card hides control buttons
        reader.Next = new GraphicsCardStatus(GraphicsCardState.Off, "Off", false, @"PCI\VEN_10DE&DEV_28A0", [], true, true);
        await view.RefreshAsync();
        check(view.StateTextForVerification == "Graphics card: Off" && !view.CloseButtonVisibleForVerification && !view.RestartButtonVisibleForVerification,
            "GPU-01 off card shows Off and hides control buttons");

        // GPU-02: display connected hides control buttons
        reader.Next = new GraphicsCardStatus(GraphicsCardState.DisplayConnected, "P0", true, @"PCI\VEN_10DE&DEV_28A0",
            [new(42, "sample.exe", @"C:\Games\sample.exe", GpuPreference.HighPerformance)], true, true);
        await view.RefreshAsync();
        check(!view.CloseButtonVisibleForVerification && !view.RestartButtonVisibleForVerification,
            "GPU-02 display connected hides Close programs and Restart card");

        // GPU-02: hybrid mode with active process shows buttons; polite close then second prompt to end
        reader.Next = new GraphicsCardStatus(GraphicsCardState.Active, "P0", false, @"PCI\VEN_10DE&DEV_28A0",
            [new(42, "sample.exe", @"C:\Games\sample.exe", GpuPreference.HighPerformance)], true, true);
        await view.RefreshAsync();
        check(view.CloseButtonVisibleForVerification && view.RestartButtonVisibleForVerification,
            "GPU-02 hybrid mode without display shows Close programs and Restart card");

        actions.CloseSucceeds = false;
        int prompts = 0;
        view.PromptForVerification = (_, _, _, _) => { prompts++; return 0; };
        await view.CloseProgramsForVerification();
        check(prompts == 2 && actions.Calls.Contains("close:42:sample.exe") && actions.Calls.Contains("end:42:sample.exe"),
            "GPU-02 asks politely first and ends only after second prompt");

        // GPU-02: card goes off between read and click
        actions.Calls.Clear();
        reader.Next = new GraphicsCardStatus(GraphicsCardState.Off, "Off", false, @"PCI\VEN_10DE&DEV_28A0", [], true, true);
        await view.RestartCardForVerification();
        check(actions.Calls.Count == 0 && view.ActionStatusForVerification.Contains("already off", StringComparison.OrdinalIgnoreCase),
            "GPU-02 aborts restart when card went off between read and click");

        // GPU-02: restart card succeeds with valid NVIDIA device id
        reader.Next = new GraphicsCardStatus(GraphicsCardState.On, "P8", false, @"PCI\VEN_10DE&DEV_28A0", [], true, true);
        await view.RestartCardForVerification();
        check(actions.Calls.Contains(@"restart:PCI\VEN_10DE&DEV_28A0"), "GPU-02 restarts verified NVIDIA device");

        // GPU-03: KeepAwake lifecycle
        var driver = new FakeKeepAwakeDriver();
        using (var keepAwake = new KeepAwake(driver))
        {
            check(!keepAwake.IsHolding && driver.Calls.Count == 0, "GPU-03 KeepAwake starts off");
            keepAwake.Update(new KeepAwakeSettings(true, false, KeepAwakePinMode.Highest), isOnMainsPower: true);
            check(keepAwake.IsHolding && driver.Calls.Contains("start") && driver.Calls.Contains("pin:Highest"),
                "GPU-03 KeepAwake holds and pins on mains");
            keepAwake.SetPowerSource(isOnMainsPower: false);
            check(!keepAwake.IsHolding && driver.Calls.Contains("reset") && driver.Calls.Contains("stop"),
                "GPU-03 KeepAwake stops and resets automatic state on battery");
            keepAwake.Update(new KeepAwakeSettings(true, true, KeepAwakePinMode.Lowest), isOnMainsPower: false);
            check(keepAwake.IsHolding && driver.Calls.Contains("pin:Lowest"),
                "GPU-03 KeepAwake holds on battery when chosen");
        }
        check(driver.Calls.Last() == "dispose" && driver.Calls.Count(c => c == "stop") >= 2,
            "GPU-03 KeepAwake releases hold and resets automatic state on close");
    }
}
#endif
