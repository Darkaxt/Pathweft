using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace FileExplorer;

// Adapted from THRM platform_windows.go and meta_windows.go (https://github.com/TIANLI0/THRM, 695dfb5).
internal static class PawnIoMaintenance
{
    const string Installer = "PawnIO_setup.exe";
    internal const string Confirmation = "This uses the local PawnIO installer to uninstall and reinstall the driver. Pathweft pauses its hardware service, including cooler control, during the change. Other monitoring tools may lose access to their sensors.";
    internal static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);
    internal sealed record Step(int? ExitCode, bool TimedOut = false, string Error = null, bool Unsettled = false)
    {
        internal bool Success => ExitCode == 0 && !TimedOut && Error == null;
        internal string Describe() => TimedOut ? "timed out" : ExitCode is int code ? "exit " + code : Error ?? "not started";
    }
    internal sealed record Result(bool Success, string Before, string After, Step Uninstall, Step Install, string Warning)
    {
        internal string Describe() => $"PawnIO: {Before ?? "not detected"} → {After ?? "not detected"}. Uninstall: {Uninstall?.Describe() ?? "skipped"}. Install: {Install?.Describe() ?? "skipped"}."
            + (Warning == null ? "" : " " + Warning);
    }

    internal static string FindInstaller()
    {
        // THRM looks in drivers/PawnIO and beside its app. Do not search downloads, PATH or any caller-supplied location.
        var roots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase);
        var bases = new[] { AppContext.BaseDirectory }.Concat(roots.SelectMany(p => new[] { Path.Combine(p, "THRM"), Path.Combine(p, "LibreHardwareMonitor") }));
        return bases.SelectMany(p => new[] { Path.Combine(p, "drivers", "PawnIO", Installer), Path.Combine(p, Installer) })
            .FirstOrDefault(IsProtectedFile);
    }

    static bool IsProtectedFile(string path)
    {
        try
        {
            var file = new FileInfo(Path.GetFullPath(path));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            const FileSystemRights modify = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            if (!Protected(file.GetAccessControl(), modify)) return false;
            string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
            for (var dir = file.Directory; dir != null; dir = dir.Parent)
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0 || !Protected(dir.GetAccessControl(), modify | FileSystemRights.DeleteSubdirectoriesAndFiles)) return false;
                if (roots.Contains(dir.FullName, StringComparer.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return false;

        static bool Protected(FileSystemSecurity acl, FileSystemRights rights)
        {
            static bool Trusted(SecurityIdentifier sid) => sid != null && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
                || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                || sid.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"); // TrustedInstaller
            if (!Trusted((SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier)))) return false;
            return !acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>().Any(rule =>
                rule.AccessControlType == AccessControlType.Allow && (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0
                && (rule.FileSystemRights & rights) != 0 && !Trusted(rule.IdentityReference as SecurityIdentifier));
        }
    }

    static string Version()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (key?.GetValue("DisplayVersion") is string version && !string.IsNullOrWhiteSpace(version)) return version.Trim();
        }
        return null;
    }

    internal static Result Execute(CancellationToken cancel)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Reinstall PawnIO requires the administrator session.");
        using var operation = new Mutex(false, @"Global\Pathweft.PawnIoReinstall");
        bool held;
        try { held = operation.WaitOne(0); }
        catch (AbandonedMutexException) { operation.ReleaseMutex(); throw new IOException("A previous PawnIO reinstall did not finish normally. Check the driver before reinstalling again."); }
        if (!held) throw new IOException("PawnIO reinstall is already running.");
        try
        {
            string installer = FindInstaller() ?? throw new FileNotFoundException("No local PawnIO installer was found in the protected installation folders.");
            string helper = Path.Combine(AppContext.BaseDirectory, "services", "hardware", "pathweft-hardwared.exe");
            if (!IsProtectedFile(helper)) throw new FileNotFoundException("The installed hardware service helper was not found.");
            var status = Run(helper, ["status"], TimeSpan.FromSeconds(10), cancel, out var output);
            if (!status.Success) throw new IOException("Could not check the hardware service: " + status.Describe());
            using var document = JsonDocument.Parse(output);
            string state = document.RootElement.GetProperty("state").GetString();
            if (state is not ("running" or "stopped" or "not_installed")) throw new IOException("The hardware service is changing state. Reinstall was not started.");
            Result result = null;
            string resumeWarning = null;
            bool shouldResume = false;
            try
            {
                if (state == "running")
                {
                    // Do not cancel an in-flight stop. Settle the service state before any driver change.
                    cancel.ThrowIfCancellationRequested();
                    var stopped = Run(helper, ["stop"], TimeSpan.FromSeconds(40), CancellationToken.None, out _);
                    if (!stopped.Success)
                        return new(false, Version(), Version(), null, null,
                            "Could not stop the hardware service; PawnIO was not changed. Check whether monitoring is running. " + stopped.Describe());
                    shouldResume = true;
                }
                // After admission, settle both driver steps even if the initiating window goes away.
                cancel.ThrowIfCancellationRequested();
                result = Reinstall(Version, (args, timeout) => Run(installer, args, timeout, CancellationToken.None, out _));
            }
            finally
            {
                // An installer whose exit is unconfirmed may still own the driver. Do not reopen handles into it.
                if (result?.Uninstall?.Unsettled == true || result?.Install?.Unsettled == true)
                    resumeWarning = state == "running" ? "Installer exit was not confirmed; the hardware service was left stopped. Check PawnIO before starting it again." : null;
                else if (shouldResume)
                {
                    var resumed = Run(helper, ["start"], TimeSpan.FromSeconds(40), CancellationToken.None, out _);
                    if (!resumed.Success) resumeWarning = "Could not restart the hardware service: " + resumed.Describe() + ".";
                }
            }
            return resumeWarning == null ? result : result with { Warning = Join(result.Warning, resumeWarning) };
        }
        finally { operation.ReleaseMutex(); }
    }

    internal static Result Reinstall(Func<string> version, Func<string[], TimeSpan, Step> run)
    {
        var before = version();
        Step uninstall = before == null ? null : run(["-uninstall", "-silent"], StepTimeout);
        if (uninstall is { TimedOut: true } or { Error: not null })
            return new(false, before, version(), uninstall, null, "The uninstall did not complete; installation was not started.");
        string warning = uninstall is { Success: false } ? "The uninstall returned a warning; installation continued." : null;
        Step install = run(["-install", "-silent"], StepTimeout);
        string after = version();
        bool present = install is { ExitCode: 183, TimedOut: false, Error: null } && after != null;
        if (present) warning = Join(warning, "The installer reported PawnIO already exists (183); an installed version is recorded.");
        if (install.Success && after == null) warning = Join(warning, "The installer exited successfully, but no installed PawnIO version was found.");
        return new((install.Success && after != null) || present, before, after, uninstall, install, warning);
    }

    static string Join(string first, string next) => first == null ? next : first + " " + next;

    static Step Run(string file, string[] arguments, TimeSpan timeout, CancellationToken cancel, out string output)
    {
        output = null;
        if (cancel.IsCancellationRequested) return new(null, Error: "cancelled before launch");
        bool capture = arguments is ["status"];
        var start = new ProcessStartInfo(file) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = capture,
            WorkingDirectory = Path.GetDirectoryName(file)! };
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        bool unsettled = false;
        try
        {
            using var child = Process.Start(start);
            if (child == null) return new(null, Error: "could not start");
            unsettled = true;
            Task<string> text = capture ? child.StandardOutput.ReadToEndAsync() : null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(timeout);
            try { child.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
                bool exited = child.WaitForExit(5000);
                return new(exited ? child.ExitCode : null, TimedOut: !cancel.IsCancellationRequested,
                    Error: !exited ? "process exit was not confirmed" : cancel.IsCancellationRequested ? "cancelled" : null, Unsettled: !exited);
            }
            unsettled = false;
            output = text?.GetAwaiter().GetResult();
            return new(child.ExitCode);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        { return new(null, Error: "process failed: " + ex.Message, Unsettled: unsettled); }
    }
}
