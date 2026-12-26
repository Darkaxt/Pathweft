#if DEBUG
using System.IO;

namespace FileExplorer;

/// The start-up switches of the checks, apart from Program.Main. Each method says whether the start was one of them.
static partial class Program
{
    /// The checks' own child processes, looked at before the setup's desktop start.
    static bool VerificationChild(string[] args)
    {
        if(args.Length==7&&args[0]==TransferCrashChild.Verb)
        {Environment.ExitCode=TransferCrashChild.Run(args);return true;}
        if(args.Length==3&&args[0]=="--verify-administrator-owner")
        {Environment.ExitCode=AdministratorOwnerVerification.Run(args[1],args[2]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-maintenance-guidance")
        {Environment.ExitCode=MaintenanceNativeVerification.Guidance(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-maintenance-apps")
        {Environment.ExitCode=MaintenanceNativeVerification.Apps(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-maintenance-hardening")
        {Environment.ExitCode=MaintenanceHardeningVerification.Run(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-maintenance-native")
        {Environment.ExitCode=MaintenanceNativeVerification.Run(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-performance-bridge")
        {Environment.ExitCode=PerformanceBridgeVerification.Run(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-windows-update-guest")
        {Environment.ExitCode=WindowsUpdateGuestVerification.Run(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-performance-budget")
        {Environment.ExitCode=PerformanceBudgetVerification.Run(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Length==2&&args[0]=="--verify-downloads")
        {Environment.ExitCode=DownloadsVerification.Run(args[1]).GetAwaiter().GetResult();return true;}
        if(args.Contains("--verify-jump-cleanup"))
        {
            if(Settings.Profile?.StartsWith(@"D:\Temp\pathweft-s13-s9-s11\specialists-",StringComparison.OrdinalIgnoreCase)!=true)throw new ArgumentException("Owned Jump List cleanup profile required");
            NativeJumpList.RemoveOwned();return true;
        }
        if(args.FirstOrDefault(a=>a.StartsWith("--verify-jump-args=")) is {} argumentProbe)
        {
            string receipt=Path.GetFullPath(argumentProbe["--verify-jump-args=".Length..]);
            if(Settings.Profile?.StartsWith(@"D:\Temp\pathweft-s13-s9-s11\specialists-",StringComparison.OrdinalIgnoreCase)!=true||!receipt.StartsWith(Settings.Profile+"\\",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Owned Jump List argument receipt required.");
            File.WriteAllText(receipt,System.Text.Json.JsonSerializer.Serialize(new{path=PathArg(args),pid=Environment.ProcessId}));return true;
        }
        const string specialistSettings="--verify-specialist-settings=";
        if(args.FirstOrDefault(a=>a.StartsWith(specialistSettings)) is {} settingsRequest)
        {
            string receipt=Path.GetFullPath(settingsRequest[specialistSettings.Length..]);
            if(Settings.Profile?.StartsWith(@"D:\Temp\pathweft-s13-s9-s11\specialists-",StringComparison.OrdinalIgnoreCase)!=true||!receipt.StartsWith(Settings.Profile+"\\",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Owned specialist settings receipt required.");
            Settings.Load();File.WriteAllText(receipt,System.Text.Json.JsonSerializer.Serialize(Settings.DisabledPreviewModules.Order().ToArray()));return true;
        }
        if(args.FirstOrDefault(a=>a.StartsWith("--storage-parent=")) is { } storageParent)
        {StorageLocation.StartVerificationParent(storageParent["--storage-parent=".Length..],args.Single(a=>a.StartsWith("--storage-parent-pipe="))["--storage-parent-pipe=".Length..]);return true;}
        if(args.FirstOrDefault(a=>a.StartsWith("--desktop-test-profile=")) is { } testProfile)
        {
            string profile=Path.GetFullPath(testProfile["--desktop-test-profile=".Length..]);
            if(!profile.StartsWith(@"D:\Temp\pathweft-s8-delivery\appearance-",StringComparison.OrdinalIgnoreCase)||!args.Contains("--resume-agent"))throw new ArgumentException("Owned resume fixture required.");
            Environment.SetEnvironmentVariable("PATHWEFT_PROFILE",profile);
        }
        return false;
    }

    /// The other switches of the checks, just before a normal start.
    static bool VerificationVerb(string[] args)
    {
        const string openReceiver="--open1111-receiver=";
        if(args.FirstOrDefault(a=>a.StartsWith(openReceiver)) is { } openRequest)
        {
            string target=System.IO.Path.GetFullPath(openRequest[openReceiver.Length..]);
            if(!target.StartsWith(@"D:\Temp\pathweft-s8-delivery\appearance-",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Owned open fixture required.");
            System.IO.File.WriteAllText(target+".receipt.json",System.Text.Json.JsonSerializer.Serialize(new{path=target,directory=Environment.CurrentDirectory,pid=Environment.ProcessId}));
            return true;
        }
        if(S8ShellTrial.Enabled)
        {
            var scratch=Directory.CreateDirectory(Path.Combine(Program.PortableDir,"temp")).FullName;
            Environment.SetEnvironmentVariable("TEMP",scratch);Environment.SetEnvironmentVariable("TMP",scratch);
        }
        if(S8ShellTrial.Enabled&&args.Contains("--s8-stop")){if(Running)HandOff("--s8-close");return true;}
        const string transferBenchmark = "--benchmark-s5=";
        if (args.FirstOrDefault(a => a.StartsWith(transferBenchmark)) is { } benchmarkRequest)
        { Environment.ExitCode = S5Benchmark.Run(benchmarkRequest[transferBenchmark.Length..]); return true; }
        const string fileUiSettings = "--verify-fileui-settings=";
        if (args.FirstOrDefault(a => a.StartsWith(fileUiSettings)) is { } settingsReceipt)
        {
            if (Settings.Profile?.StartsWith(@"D:\Temp\pathweft-s4-ui\", StringComparison.OrdinalIgnoreCase) != true || !Path.GetFullPath(settingsReceipt[fileUiSettings.Length..]).StartsWith(@"D:\Temp\pathweft-s4-ui\", StringComparison.OrdinalIgnoreCase)) { Environment.ExitCode = 2; return true; }
            Settings.Load(); File.WriteAllText(settingsReceipt[fileUiSettings.Length..], Settings.ShowHidden ? "shown" : "hidden"); return true;
        }
        if (args.Contains("--diagnose-s4-desktop")) { Console.WriteLine(S4Verification.DesktopDiagnostic()); return true; }
        const string externalFile = "--verify-s4-external-file=";
        if (args.FirstOrDefault(a => a.StartsWith(externalFile)) is { } transferFile)
        { Environment.ExitCode = S4Verification.ReadExternalFileClipboard(transferFile[externalFile.Length..], args.Contains("--clipboard-cut")); return true; }
        const string snapshotClipboard = "--snapshot-s4-clipboard=";
        if (args.FirstOrDefault(a => a.StartsWith(snapshotClipboard)) is { } capture)
        { const string expectedSnapshot = "--clipboard-expected="; Environment.ExitCode = S4Verification.CaptureClipboard(capture[snapshotClipboard.Length..], args.Single(a => a.StartsWith(expectedSnapshot))[expectedSnapshot.Length..]); return true; }
        const string restoreClipboard = "--restore-s4-clipboard=";
        if (args.FirstOrDefault(a => a.StartsWith(restoreClipboard)) is { } snapshot)
        { Environment.ExitCode = S4Verification.RestoreClipboard(snapshot[restoreClipboard.Length..], uint.Parse(args.Single(a => a.StartsWith("--clipboard-sequence="))[21..])); return true; }
        const string archiveClipboard = "--verify-s4-clipboard=";
        if (args.FirstOrDefault(a => a.StartsWith(archiveClipboard)) is { } savedClipboard)
        { Environment.ExitCode = S4Verification.ReadClipboard(savedClipboard[archiveClipboard.Length..]); return true; }
        const string archiveConsumer = "--archive-s4-consumer=";
        if (args.FirstOrDefault(a => a.StartsWith(archiveConsumer)) is { } content)
        { Environment.ExitCode = S4Verification.RunConsumer(content[archiveConsumer.Length..]); return true; }
        const string clipboardCheck = "--verify-s1-clipboard=";
        if (args.FirstOrDefault(a => a.StartsWith(clipboardCheck)) is { } expected)
        {
            Environment.ExitCode = S1Verification.ReadClipboard(expected[clipboardCheck.Length..]);
            return true;
        }
        return false;
    }
}
#endif
