#if DEBUG
using System.IO;
using System.Runtime.InteropServices;
using FileExplorer.GraphicsCards;
using FileExplorer.Thermals;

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
        internal bool FailWrites;
        public GpuPreference Get(string exePath) => Raw.TryGetValue(exePath, out string v) ? RegistryGpuPreferenceStore.Parse(v) : GpuPreference.Default;
        public bool Set(string exePath, GpuPreference preference)
        {
            if (FailWrites) return false;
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
        internal DateTime? ActualStartTimeUtc;

        public Task<(bool Closed, string Error)> CloseProcessPolitelyAsync(int pid, string name, DateTime? startTimeUtc, CancellationToken cancel)
        {
            if (!SystemGraphicsCardActions.MatchesStartTime(startTimeUtc, ActualStartTimeUtc ?? startTimeUtc))
            {
                Calls.Add($"skipped-reused:{pid}");
                return Task.FromResult((true, (string)null));
            }
            Calls.Add($"close:{pid}:{name}");
            return Task.FromResult((CloseSucceeds, CloseSucceeds ? null : "stayed open"));
        }
        public Task<(bool Ended, string Error)> EndProcessAsync(int pid, string name, DateTime? startTimeUtc, CancellationToken cancel)
        {
            if (!SystemGraphicsCardActions.MatchesStartTime(startTimeUtc, ActualStartTimeUtc ?? startTimeUtc))
            {
                Calls.Add($"skipped-reused-end:{pid}");
                return Task.FromResult((true, (string)null));
            }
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
        internal bool Usable = true, Starts = true;
        public bool StartHold() { Calls.Add("start"); return Starts; }
        public void StopHold() => Calls.Add("stop");
        public bool IsDeviceUsable() => Usable;
        public bool ApplyPinMode(KeepAwakePinMode mode) { Calls.Add("pin:" + mode); return true; }
        public bool ResetAutomaticState() { Calls.Add("reset"); return true; }
        public void Dispose() => Calls.Add("dispose");
    }

    internal async Task VerifyGraphics238Async(Action<bool, string> check)
    {
        // Point 31: verify exact NVAPI error codes, function IDs and struct sizes against reference headers.
        check(NvapiNative.NvapiGpuNotPowered == -220 && NvapiNative.NvapiPortIdNotFound == -105,
            "GPU-01 NVAPI error codes match nvapi_lite_common.h (-220, -105)");
        check(NvapiNative.IdInitialize == 0x0150E828 && NvapiNative.IdUnload == 0xD7C61344
            && NvapiNative.IdGetCoprocInfo == 0x019185BE && NvapiNative.IdEnableDynamicPstates == 0xFA579A0F
            && NvapiNative.IdSetClockBoostLock == 0x39442CFB && NvapiNative.IdSetRatedTdpControl == 0xC9E9BB33
            && NvapiNative.IdGetPstates20 == 0x6FF81213 && NvapiNative.IdQueryActiveApps == 0x65B1C5F5
            && NvapiNative.IdGetConnectedDisplayIds == 0x0078DBA2 && NvapiNative.IdEnumNvidiaDisplayHandle == 0x9ABDD40D
            && NvapiNative.IdGetPhysicalGpusFromDisplay == 0x34EF9506,
            "GPU-01 NVAPI function IDs match nv_FunctionId.cs");
        check(Marshal.SizeOf<NvapiNative.CoprocInfoV8>() == 108
            && Marshal.SizeOf<NvapiNative.CoprocInfoV7>() == 96
            && Marshal.SizeOf<NvapiNative.PrivateClockBoostLockV2>() == 780
            && Marshal.SizeOf<NvapiNative.ActiveAppV2>() == 264
            && DisplayActions.PathInfoSize == 72,
            "GPU-01/03/MODE-03 native struct sizes match headers (108, 96, 780, 264, 72)");

        // GPU-01, GPU-02, GPU-04
        var reader = new FakeGraphicsReader();
        var prefs = new FakeGpuPreferenceStore();
        prefs.Raw[@"C:\Games\sample.exe"] = "SwapEffectUpgradeEnable=1;GpuPreference=2;";
        var actions = new FakeGraphicsActions();
        var view = new GraphicsCardView(reader, prefs, actions, _ => Task.FromResult(true));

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

        // Point 5/10/31: failed display query (DisplayConnected == null) offers neither Close programs nor Restart card
        reader.Next = new GraphicsCardStatus(GraphicsCardState.Unknown, "P0", null, @"PCI\VEN_10DE&DEV_28A0",
            [new(42, "sample.exe", @"C:\Games\sample.exe", GpuPreference.HighPerformance)], true, true);
        await view.RefreshAsync();
        check(!SystemGraphicsCardActions.MatchesStartTime(null, DateTime.UtcNow) && !SystemGraphicsCardActions.MatchesStartTime(DateTime.UtcNow, null),
            "GPU-02 a program whose start time Windows does not say is never taken for the listed one");
        check(!view.CloseButtonVisibleForVerification && !view.RestartButtonVisibleForVerification,
            "GPU-02 failed display query (unknown) hides Close programs and Restart card");

        // GPU-02: display connected hides control buttons
        reader.Next = new GraphicsCardStatus(GraphicsCardState.DisplayConnected, "P0", true, @"PCI\VEN_10DE&DEV_28A0",
            [new(42, "sample.exe", @"C:\Games\sample.exe", GpuPreference.HighPerformance)], true, true);
        await view.RefreshAsync();
        check(!view.CloseButtonVisibleForVerification && !view.RestartButtonVisibleForVerification,
            "GPU-02 display connected hides Close programs and Restart card");

        // Point 13/31: two copies of one program — only the listed PID is closed; protected system/Pathweft process skipped
        var t0 = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        reader.Next = new GraphicsCardStatus(GraphicsCardState.Active, "P0", false, @"PCI\VEN_10DE&DEV_28A0",
            [
                new(42, "app.exe", @"C:\Apps\app.exe", GpuPreference.HighPerformance, t0, IsProtected: false),
                new(99, "svchost.exe", @"C:\Windows\System32\svchost.exe", GpuPreference.Default, t0, IsProtected: true)
            ], true, true);
        await view.RefreshAsync();
        check(view.CloseButtonVisibleForVerification && view.RestartButtonVisibleForVerification,
            "GPU-02 hybrid mode without display shows Close programs and Restart card");
        LoosePicture(view, 620, "graphics-card");
        LoosePicture(view, 340, "graphics-card-narrow");

        actions.CloseSucceeds = false;
        int prompts = 0;
        view.PromptForVerification = (_, _, _, _) => { prompts++; return 0; };
        await view.CloseProgramsForVerification();
        check(prompts == 2 && actions.Calls.Contains("close:42:app.exe") && actions.Calls.Contains("end:42:app.exe")
            && !actions.Calls.Any(c => c.Contains(":99:")),
            "GPU-02 closes only listed PID by PID (not another copy by name), skips protected processes, ends only after second prompt");

        // Point 13/31: reused PID with different start time is never closed or ended
        actions.Calls.Clear();
        actions.ActualStartTimeUtc = t0.AddMinutes(5);
        await view.CloseProgramsForVerification();
        check(actions.Calls.Contains("skipped-reused:42") && !actions.Calls.Contains("end:42:app.exe"),
            "GPU-02 reused PID with mismatched start time is skipped");
        actions.ActualStartTimeUtc = null;

        // GPU-02: card goes off between read and click
        actions.Calls.Clear();
        reader.Next = new GraphicsCardStatus(GraphicsCardState.Off, "Off", false, @"PCI\VEN_10DE&DEV_28A0", [], true, true);
        await view.RestartCardForVerification();
        check(actions.Calls.Count == 0 && view.ActionStatusForVerification.Contains("already off", StringComparison.OrdinalIgnoreCase),
            "GPU-02 aborts restart when card went off between read and click");

        // GPU-02: restart card succeeds with valid NVIDIA device id and dialog warns about programs
        reader.Next = new GraphicsCardStatus(GraphicsCardState.On, "P8", false, @"PCI\VEN_10DE&DEV_28A0", [], true, true);
        string restartDetail = null;
        view.PromptForVerification = (_, detail, _, _) => { restartDetail = detail; return 0; };
        await view.RestartCardForVerification();
        check(actions.Calls.Contains(@"restart:PCI\VEN_10DE&DEV_28A0") && restartDetail != null && restartDetail.Contains("fail", StringComparison.OrdinalIgnoreCase),
            "GPU-02 restarts verified NVIDIA device after warning that programs using the card may fail");

        // GPU-03 / Points 16-19/31: KeepAwake through ThermalsSettings, crash-pin recovery, integrated-only guard, device-lost recovery
        string marker = Path.Combine(Path.GetTempPath(), $"pw-keepawake-{Guid.NewGuid():N}.pinned");
        File.WriteAllText(marker, "Highest");
        var driver = new FakeKeepAwakeDriver();
        try
        {
            var weak = new FakeKeepAwakeDriver { Starts = false };
            using (var later = new KeepAwake(weak, marker + ".2"))
            {
                later.Update(new KeepAwakeSettings(true, false, KeepAwakePinMode.None), isOnMainsPower: true);
                bool before = later.IsHolding;
                weak.Starts = true;
                later.CheckDeviceHealth();
                check(!before && later.IsHolding, "GPU-03 a hold that failed at first is tried again at the next check");
            }
            using (var keepAwake = new KeepAwake(driver, marker))
            {
                check(!File.Exists(marker) && driver.Calls.Contains("reset"),
                    "GPU-03 KeepAwake recovers and resets leftover crash pin on start");
                driver.Calls.Clear();

                ThermalsSettings.Set(
                    (ThermalsSettings.KeepAwakeKey, "1"),
                    (ThermalsSettings.KeepAwakeBatteryKey, "0"),
                    (ThermalsSettings.KeepAwakePinKey, "highest"));
                var fromSettings = KeepAwakeSettings.From(ThermalsSettings.Read());
                check(fromSettings.Enabled && !fromSettings.AlsoOnBattery && fromSettings.PinMode == KeepAwakePinMode.Highest,
                    "GPU-03 KeepAwake reads settings from ThermalsSettings");

                keepAwake.Update(fromSettings, isOnMainsPower: true, isIntegratedOnly: false);
                check(keepAwake.IsHolding && keepAwake.IsPinnedByUs && File.Exists(marker)
                    && driver.Calls.Contains("start") && driver.Calls.Contains("pin:Highest"),
                    "GPU-03 KeepAwake holds, pins and writes crash marker on mains");

                // Point 19: device lost recreates hold
                driver.Calls.Clear();
                driver.Usable = false;
                keepAwake.CheckDeviceHealth();
                check(driver.Calls.Contains("stop") && driver.Calls.Contains("start") && driver.Calls.Contains("pin:Highest"),
                    "GPU-03 KeepAwake recreates D3D11 hold when device is lost");
                driver.Usable = true;

                // Point 16: Integrated only stops hold
                keepAwake.SetIntegratedOnly(true);
                check(!keepAwake.IsHolding && !keepAwake.IsPinnedByUs && !File.Exists(marker),
                    "GPU-03 KeepAwake stops in Integrated only mode");

                // Point 18: mode None does not call ResetAutomaticState when not pinned by us
                driver.Calls.Clear();
                keepAwake.Update(new KeepAwakeSettings(true, false, KeepAwakePinMode.None), isOnMainsPower: true, isIntegratedOnly: false);
                check(keepAwake.IsHolding && !driver.Calls.Contains("reset"),
                    "GPU-03 KeepAwake does not reset P-state when Pathweft did not pin it");
            }
            check(driver.Calls.Last() == "dispose", "GPU-03 KeepAwake disposes cleanly");
        }
        finally
        {
            ThermalsSettings.Set(
                (ThermalsSettings.KeepAwakeKey, null),
                (ThermalsSettings.KeepAwakeBatteryKey, null),
                (ThermalsSettings.KeepAwakePinKey, null));
            try { if (File.Exists(marker)) File.Delete(marker); } catch { }
        }
    }
}
#endif
