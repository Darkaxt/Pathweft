#if DEBUG
using System.IO;

namespace FileExplorer;

// PC-23 to PC-29 (docs/OTHER-PCS.md).
public partial class MainWindow
{
    async Task CheckSystemPcsAsync(string root, Action<bool, string> check)
    {
        // PC-23: two processor groups, one 100% busy and one 100% idle -> 50% total; fallback on >1 group marks SingleGroupOnly.
        {
            ulong step = 0;
            using var sampler = new CpuGroupSampler(
                () => 2,
                g => g == 0
                    ? new ProcessorGroupTimes(Idle: 0, Kernel: step * 100, User: 0, Drivers: step * 10)
                    : new ProcessorGroupTimes(Idle: step * 100, Kernel: step * 100, User: 0, Drivers: 0));
            _ = sampler.Read(continuous: false);
            step = 1;
            var reading = sampler.Read(continuous: true);
            check(reading.Cpu is >= 49.9 and <= 50.1 && !reading.SingleGroupOnly && reading.Window == 200,
                $"PC-23: two groups (100% busy + 100% idle) report 50% with full window (got {reading.Cpu:0.0}%, window={reading.Window})");

            using var degraded = new CpuGroupSampler(
                () => 2,
                _ => null,
                () => (Idle: 0UL, Kernel: step * 100, User: 0UL));
            _ = degraded.Read(continuous: false);
            step = 2;
            var fallback = degraded.Read(continuous: true);
            check(fallback.SingleGroupOnly && fallback.Window == 0,
                "PC-23: >1 group falling back to primary group marks SingleGroupOnly and suppresses mismatched process window");
        }

        // PC-24: GPU hot-plug A -> A+B -> B with lingering PDH counters for A.
        {
            const string idA = "luid_0x00000000_0x0000000a_phys_0";
            const string idB = "luid_0x00000000_0x0000000b_phys_0";
            var eng = new Dictionary<string, double>
            {
                [$"pid_100_{idA}_eng_0_engtype_3D"] = 40,
                [$"pid_200_{idB}_eng_0_engtype_3D"] = 75,
            };
            var mem = new Dictionary<string, double>
            {
                [$"{idA}"] = 1024,
                [$"{idB}"] = 2048,
            };
            var onlyA = new Dictionary<string, (string, long)> { [idA] = ("Fake GPU A", 4096) };
            var both = new Dictionary<string, (string, long)> { [idA] = ("Fake GPU A", 4096), [idB] = ("Fake GPU B", 8192) };
            var onlyB = new Dictionary<string, (string, long)> { [idB] = ("Fake GPU B", 8192) };

            var r1 = GpuInventory.BuildReadings(onlyA, eng, mem, continuous: true);
            var r2 = GpuInventory.BuildReadings(both, eng, mem, continuous: true);
            var r3 = GpuInventory.BuildReadings(onlyB, eng, mem, continuous: true);
            check(r1.Length == 1 && r1[0].Id == idA && r2.Length == 2 && r3.Length == 1 && r3[0].Id == idB,
                "PC-24: GPU inventory A -> A+B -> B adds B and retires A despite lingering counters");
        }

        // PC-25: Windows Firewall off / managed by another program / Group Policy / unknown state / unknown defaults.
        {
            var offState = new FirewallState
            {
                CurrentProfiles = FirewallRule.Private,
                EnabledProfiles = FirewallRule.Public,
                DefaultBlockIn = FirewallRule.All,
                DefaultInKnown = FirewallRule.All,
                Rules = [new FirewallRule("Block App", "", @"C:\app.exe", "out", Block: true, Enabled: true, Profiles: FirewallRule.All, Locked: false)]
            };
            string pill = FirewallEnforcement.PillText([(1L, true)], [], [], false, offState.EnforcementInactive);
            check(offState.EnforcementNotice == "Windows Firewall is off"
                && offState.EnforcementInactive
                && !offState.DefaultBlocks(@"C:\app.exe", "in")
                && pill == "Block rule",
                $"PC-25: disabled active profile reports '{offState.EnforcementNotice}', DefaultBlocks=false, pill='{pill}'");

            var managedState = new FirewallState { CurrentProfiles = FirewallRule.Private, EnabledProfiles = 0, ManagedBy = "ThirdPartyFW" };
            check(managedState.EnforcementNotice == "Windows Firewall is managed by ThirdPartyFW" && managedState.EnforcementInactive,
                $"PC-25: third-party firewall reports '{managedState.EnforcementNotice}' and inactive");

            var gpState = new FirewallState
            {
                CurrentProfiles = FirewallRule.Private,
                EnabledProfiles = FirewallRule.Private,
                GroupPolicyManaged = true,
                DefaultBlockIn = FirewallRule.All,
                DefaultInKnown = FirewallRule.All,
            };
            var policyRule = new FirewallRule("Policy block", "", @"C:\app.exe", "out", Block: true, Enabled: true, Profiles: FirewallRule.All, Locked: true);
            var localRule = policyRule with { Locked = false };
            string Pill((long, bool)[] own, FirewallRule[] foreign, bool byDefault = false) => FirewallEnforcement.PillText(own, foreign, [], byDefault, false, policyOnly: true);
            check(gpState.EnforcementNotice == "Windows Firewall is managed by Group Policy" && !gpState.EnforcementInactive && gpState.DefaultBlocks(@"C:\app.exe", "in")
                && Pill([(1L, true)], []) == "Block rule" && Pill([], [localRule]) == "Block rule" && Pill([(1L, true)], [policyRule]) == "Blocked" && Pill([], [], byDefault: true) == "Blocked"
                && !FirewallEnforcement.InForce(true, [localRule], false, false, true) && FirewallEnforcement.InForce(true, [policyRule], false, false, true),
                "PC-25: under Group Policy a rule of this PC reads 'Block rule', the policy's own rule and default 'Blocked'");
            var allowedHere = new FirewallState { CurrentProfiles = FirewallRule.Private, GroupPolicyManaged = true, Rules = [localRule with { Dir = "in", Block = false }] };
            check(allowedHere.DefaultBlocks(@"C:\app.exe", "in"), "PC-25: an allow rule of this PC does not lift the policy's default");

            int enabled = FirewallRule.All, blockIn = FirewallRule.All, inKnown = 0, blockOut = 0, outKnown = 0;
            FirewallEnforcement.ApplyPolicy((profile, name) => (profile, name) switch { ("PublicProfile", "EnableFirewall") => 0, ("StandardProfile", "DefaultInboundAction") => 0, _ => null },
                ref enabled, ref blockIn, ref inKnown, ref blockOut, ref outKnown);
            check(enabled == (FirewallRule.Domain | FirewallRule.Private) && blockIn == (FirewallRule.Domain | FirewallRule.Public) && inKnown == FirewallRule.Private,
                "PC-25: a profile that a policy switches off or opens is read as the policy says");
            var half = new FirewallState { CurrentProfiles = FirewallRule.Private | FirewallRule.Public, EnabledProfiles = FirewallRule.Private };
            check(half.EnforcementNotice == "Windows Firewall is off on Public networks" && !half.EnforcementInactive,
                $"PC-25: with the firewall on for one of two networks it still enforces: '{half.EnforcementNotice}'");

            var unknownState = new FirewallState { CurrentProfiles = FirewallRule.Private, EnabledProfiles = null };
            string unknownPill = FirewallEnforcement.PillText([(1L, true)], [], [], false, unknownState.EnforcementInactive);
            check(unknownState.EnforcementNotice == "Windows Firewall state is unknown" && !unknownState.EnforcementInactive && unknownPill == "Blocked",
                "PC-25: unknown firewall state shows notice while keeping pills unchanged");

            var unknownDefault = new FirewallState
            {
                CurrentProfiles = FirewallRule.Private,
                EnabledProfiles = FirewallRule.Private,
                DefaultBlockIn = FirewallRule.All,
                DefaultInKnown = 0,
            };
            check(!unknownDefault.DefaultBlocks(@"C:\app.exe", "in"),
                "PC-25: unreadable default action does not report DefaultBlocks");
        }

        // PC-26: Control D multi-endpoint account never silently picks the first endpoint; single-endpoint keeps working.
        {
            string savedEndpoint = Settings.ControlDEndpoint;
            try
            {
                Settings.ControlDEndpoint = "";
                var single = new ControlDAccount("us", [new ControlDEndpoint("ep1", "This PC")]);
                var multi = new ControlDAccount("us", [new ControlDEndpoint("epA", "Other PC"), new ControlDEndpoint("epB", "This PC")]);
                check(ControlDCollector.MainEndpoint(single) == "ep1",
                    "PC-26: single-endpoint account confirms its endpoint without a click");
                check(ControlDCollector.MainEndpoint(multi) == null,
                    "PC-26: multi-endpoint account with no saved endpoint stays unassigned");
                Settings.ControlDEndpoint = "epRemoved";
                check(ControlDCollector.MainEndpoint(multi) == null,
                    "PC-26: multi-endpoint account with removed saved endpoint stays unassigned");
                Settings.ControlDEndpoint = "epB";
                check(ControlDCollector.MainEndpoint(multi) == "epB",
                    "PC-26: multi-endpoint account with confirmed saved endpoint returns that endpoint");
            }
            finally { Settings.ControlDEndpoint = savedEndpoint; }
        }

        // PC-28: Chocolatey 1.x uses --local-only; 2.x omits it; unknown version is rejected.
        {
            var args1 = ChocolateyAdapter.InstalledArgs("1.4.0");
            var args2 = ChocolateyAdapter.InstalledArgs("2.2.2");
            var argsBad = ChocolateyAdapter.InstalledArgs("unknown");
            check(args1 != null && args1.Contains("--local-only")
                && args2 != null && !args2.Contains("--local-only")
                && argsBad == null,
                "PC-28: Chocolatey 1.x passes --local-only, 2.x omits it, unknown version returns null");
        }

        // PC-29: WinGet English and French explicit-only sections are held; normal upgrades remain eligible.
        {
            string[] en =
            [
                "Name           Id             Version  Available  Source",
                "--------------------------------------------------------",
                "Normal App     Vendor.Normal  1.0      2.0        winget",
                "1 upgrades available.",
                "",
                "The following packages have an upgrade available, but require explicit targeting for upgrade:",
                "Name           Id             Version  Available  Source",
                "--------------------------------------------------------",
                "Pinned App     Vendor.Pinned  1.0      2.0        winget",
            ];
            string[] fr =
            [
                "Nom            ID             Version  Disponible  Source",
                "---------------------------------------------------------",
                "Normal App     Vendor.Normal  1.0      2.0         winget",
                "1 mises à niveau disponibles.",
                "",
                "Les packages suivants disposent d'une mise à niveau disponible, mais nécessitent un ciblage explicite pour la mise à niveau :",
                "Nom            ID             Version  Disponible  Source",
                "---------------------------------------------------------",
                "Pinned App     Vendor.Pinned  1.0      2.0         winget",
            ];
            string[] frOnlyExplicit =
            [
                "Les packages suivants disposent d'une mise à niveau disponible, mais nécessitent un ciblage explicite pour la mise à niveau :",
                "Nom            ID             Version  Disponible  Source",
                "---------------------------------------------------------",
                "Pinned App     Vendor.Pinned  1.0      2.0         winget",
            ];
            string[] jpOnlyExplicit =
            [
                "次のパッケージにはアップグレードが利用可能ですが、アップグレードには明示的なターゲット指定が必要です。",
                "名前           ID             バージョン  利用可能  ソース",
                "----------------------------------------------------------",
                "Pinned App     Vendor.Pinned  1.0         2.0       winget",
            ];
            string[] warningThenNormal =
            [
                "Failed in attempting to update the source: msstore",
                "Name           Id             Version  Available  Source",
                "--------------------------------------------------------",
                "Normal App     Vendor.Normal  1.0      2.0        winget",
                "1 upgrades available.",
            ];
            string[] explicitThenPins =
            [
                "The following packages have an upgrade available, but require explicit targeting for upgrade:",
                "Name           Id             Version  Available  Source",
                "--------------------------------------------------------",
                "Pinned App     Vendor.Pinned  1.0      2.0        winget",
                "1 package(s) have pins that prevent upgrade.",
            ];
            string[] bareNormal =
            [
                "Name           Id             Version  Available  Source",
                "--------------------------------------------------------",
                "Normal App     Vendor.Normal  1.0      2.0        winget",
            ];
            string[] straddlingMiddle =
            [
                "Name           Id             Version  Available  Source",
                "--------------------------------------------------------",
                "First App      Vendor.First   1.0      2.0        winget",
                "VeryLongNameStraddlingIdCol   1.0      2.0        winget",
                "Third App      Vendor.Third   1.0      2.0        winget",
                "3 upgrades available.",
            ];
            var pinRows = WinGetAdapter.ParseUpdates(explicitThenPins);
            check(pinRows.Length == 1 && pinRows[0].ExplicitOnlyReason.Length > 0, "PC-29: an explicit-only table stays held when the count of pinned packages after it equals its rows");
            var enRows = WinGetAdapter.ParseUpdates(en);
            var frRows = WinGetAdapter.ParseUpdates(fr);
            var frOnlyRows = WinGetAdapter.ParseUpdates(frOnlyExplicit);
            var jpOnlyRows = WinGetAdapter.ParseUpdates(jpOnlyExplicit);
            var warnRows = WinGetAdapter.ParseUpdates(warningThenNormal);
            var bareRows = WinGetAdapter.ParseUpdates(bareNormal);
            var straddleRows = WinGetAdapter.ParseUpdates(straddlingMiddle);
            check(enRows.Length == 2 && enRows[0].ExplicitOnlyReason == "" && enRows[1].ExplicitOnlyReason.Length > 0,
                "PC-29: English WinGet normal upgrade eligible, explicit-only section held");
            check(frRows.Length == 2 && frRows[0].ExplicitOnlyReason == "" && frRows[1].ExplicitOnlyReason.Length > 0,
                "PC-29: French WinGet normal upgrade eligible, explicit-only section held");
            check(frOnlyRows.Length == 1 && frOnlyRows[0].ExplicitOnlyReason.Length > 0,
                "PC-29: French WinGet with only an explicit-only table holds its row");
            check(jpOnlyRows.Length == 1 && jpOnlyRows[0].ExplicitOnlyReason.Length > 0,
                "PC-29: Japanese explicit-only table (full-width stop, no colon) holds its row");
            check(warnRows.Length == 1 && warnRows[0].ExplicitOnlyReason == "",
                "PC-29: warning line before normal table with matching count stays eligible");
            check(bareRows.Length == 1 && bareRows[0].ExplicitOnlyReason == "",
                "PC-29: normal table with no count and no preceding text stays eligible");
            check(straddleRows.Length == 2 && straddleRows[0].Id == "Vendor.First" && straddleRows[1].Id == "Vendor.Third"
                && straddleRows.All(r => r.ExplicitOnlyReason == ""),
                "PC-29: straddling middle row is skipped without cutting off later rows or holding eligible updates");
        }

        // CORE-49: a blocked window leaves its trace, and names no path.
        {
            HangLog.Start(Dispatcher); // the app starts it itself; a verification run may not have
            HangLog.Doing("check: blocked on purpose");
            await Task.Delay(1500);
            Thread.Sleep(3600); // the window's own thread
            await Task.Delay(1500);
            string[] hangs = File.Exists(HangLog.FilePath) ? File.ReadAllLines(HangLog.FilePath) : [];
            check(hangs.Any(l => l.Contains("not answering for") && l.Contains("check: blocked on purpose")) && hangs.Any(l => l.Contains("answers again after")) && !hangs.Any(l => l.Contains(":\\")),
                "CORE-49: a window that does not answer is recorded with its last steps and its end: " + string.Join(" / ", hangs.TakeLast(2)));
        }

        await CheckBrowsingWaitsAsync(root, check);
    }
}
#endif
