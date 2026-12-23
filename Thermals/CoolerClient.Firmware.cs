// THERM-54 (docs/THERMALS-COOLER.md): Pipe client for cooler_firmware and elevated WinUSB driver maintenance helpers.
// Ported from THRM (https://github.com/TIANLI0/THRM, commit 695dfb5, internal/fwflash/driver_windows.go; MIT).
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

internal sealed record CoolerFirmwareStatus(
    bool Supported, bool DebugMode, string DeviceCode, string ModelName, bool NormalConnected,
    bool DevicePresentIsp, bool DriverInstalled, int IspCount, string CurrentVersion, int ThrmVersion,
    bool Flashing, string ActiveJobId);

internal sealed record CoolerFirmwareItem(
    string Id, string Source, string DeviceCode, string Version, string Name, string Info, string Date, bool Unverified)
{
    internal string SourceLabel => Unverified ? "Official (unverified)" : "THRM custom (SHA-256)";
}

internal sealed record CoolerFirmwareJobState(
    string Id, string State, string Phase, int BytesDone, int BytesTotal, bool? Success, string Message, string[] Logs);

internal static partial class CoolerClient
{
    internal static async Task<CoolerFirmwareStatus> FirmwareStatusAsync(CancellationToken cancel)
    {
        if (await HardwareClient.Shared.RequestAsync("cooler_firmware", new { action = "status" }, cancel).ConfigureAwait(false) is not { } r)
            return null;
        bool Flag(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        int Int(string k) => (int?)HardwareClient.Number(r, k) ?? 0;
        return new(Flag("supported"), Flag("debug_mode"), HardwareClient.Text(r, "device_code") ?? "",
            HardwareClient.Text(r, "model_name") ?? "", Flag("normal_connected"), Flag("device_present_isp"),
            Flag("driver_installed"), Int("isp_count"), HardwareClient.Text(r, "current_version") ?? "",
            Int("thrm_version"), Flag("flashing"), HardwareClient.Text(r, "active_job_id"));
    }

    internal static async Task<CoolerFirmwareItem[]> FirmwareCatalogueAsync(CancellationToken cancel)
    {
        if (await HardwareClient.Shared.RequestAsync("cooler_firmware", new { action = "catalogue" }, cancel).ConfigureAwait(false) is not { } r)
            return null;
        if (!r.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return [];
        var list = new List<CoolerFirmwareItem>();
        foreach (var e in items.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            list.Add(new(
                HardwareClient.Text(e, "id") ?? "",
                HardwareClient.Text(e, "source") ?? "",
                HardwareClient.Text(e, "device_code") ?? "",
                HardwareClient.Text(e, "version") ?? "",
                HardwareClient.Text(e, "name") ?? "",
                HardwareClient.Text(e, "info") ?? "",
                HardwareClient.Text(e, "date") ?? "",
                e.TryGetProperty("unverified", out var u) && u.ValueKind == JsonValueKind.True));
        }
        return list.ToArray();
    }

    internal static async Task<CoolerFirmwareJobState> FirmwareFlashAsync(string entryId, byte[] localBytes, string localName, bool confirmed, CancellationToken cancel)
    {
        if (await HardwareClient.Shared.RequestAsync("cooler_firmware",
            new { action = "flash", entry_id = entryId, local_image = localBytes != null ? Convert.ToBase64String(localBytes) : null, local_name = localName, confirmed },
            cancel).ConfigureAwait(false) is not { } r)
            return null;
        return r.TryGetProperty("job", out var j) && j.ValueKind == JsonValueKind.Object ? ParseFirmwareJob(j) : null;
    }

    internal static async Task<CoolerFirmwareJobState> FirmwareJobAsync(string jobId, CancellationToken cancel)
    {
        if (await HardwareClient.Shared.RequestAsync("cooler_firmware", new { action = "job", job_id = jobId }, cancel).ConfigureAwait(false) is not { } r)
            return null;
        return r.TryGetProperty("job", out var j) && j.ValueKind == JsonValueKind.Object ? ParseFirmwareJob(j) : null;
    }

    private static CoolerFirmwareJobState ParseFirmwareJob(JsonElement j)
    {
        bool? success = j.TryGetProperty("success", out var s) ? s.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        } : null;
        string[] logs = j.TryGetProperty("logs", out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray()
            : [];
        return new(
            HardwareClient.Text(j, "id") ?? "",
            HardwareClient.Text(j, "state") ?? "",
            HardwareClient.Text(j, "phase") ?? "",
            (int?)HardwareClient.Number(j, "bytes_done") ?? 0,
            (int?)HardwareClient.Number(j, "bytes_total") ?? 0,
            success,
            HardwareClient.Text(j, "message") ?? "",
            logs);
    }
}

/// Elevated-session helper for installing inbox winusb.inf on the WCH ISP hardware ID and removing its device node.
/// Invoked from MaintenanceWorker (install-cooler-winusb / remove-cooler-winusb).
internal static class CoolerFirmwareDriverMaintenance
{
    private static readonly string[] IspHardwareIds = [@"USB\VID_4348&PID_55E0", @"USB\VID_1A86&PID_55E0"];
    private const uint InstallFlagForce = 0x00000001;
    private const string InboxWinUsbInf = @"C:\Windows\INF\winusb.inf";

    internal sealed record Result(bool Success, string Message, bool RebootRequired = false);

    internal static Result Install()
    {
        var (hwid, _, count) = FindPresentIsp();
        if (count == 0) return new(false, "No cooler in download mode was found. Hold the button on the cooler, then plug in USB.");
        if (count > 1) return new(false, "More than one cooler in download mode was found. Disconnect the other device first.");

        bool ok = UpdateDriverForPlugAndPlayDevicesW(0, hwid, InboxWinUsbInf, InstallFlagForce, out bool reboot);
        if (!ok) return new(false, $"Installing WinUSB failed (Win32 error {Marshal.GetLastWin32Error()}).");
        return new(true, reboot ? "WinUSB driver installed (a restart may be required)." : "WinUSB driver installed.", reboot);
    }

    internal static Result Remove()
    {
        var (_, instanceId, count) = FindPresentIsp();
        if (count == 0) return new(false, "No cooler in download mode was found to remove.");
        if (count > 1) return new(false, "More than one cooler in download mode was found. Disconnect the other device first.");

        string pnputilPath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        using var proc = Process.Start(new ProcessStartInfo(pnputilPath, $"/remove-device \"{instanceId}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (proc == null) return new(false, "Could not start pnputil.exe.");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(true); } catch { }
            return new(false, "pnputil timed out while removing the device node.");
        }
        string output = (outTask.GetAwaiter().GetResult() + "\n" + errTask.GetAwaiter().GetResult()).Trim();
        return proc.ExitCode == 0
            ? new(true, "Download-mode device node removed.")
            : new(false, $"pnputil exited with code {proc.ExitCode}: {output}");
    }

    private static (string Hwid, string InstanceId, int Count) FindPresentIsp()
    {
        string firstHwid = null, firstInstance = null;
        int count = 0;
        foreach (string hwid in IspHardwareIds)
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + hwid, writable: false);
            if (key == null) continue;
            foreach (string inst in key.GetSubKeyNames())
            {
                string instanceId = hwid + @"\" + inst;
                if (CM_Locate_DevNodeW(out _, instanceId, 0) != 0) continue;
                count++;
                if (firstInstance == null) { firstHwid = hwid; firstInstance = instanceId; }
            }
        }
        return (firstHwid, firstInstance, count);
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevicesW(nint hwndParent, string hardwareId, string fullInfPath, uint installFlags, out bool rebootRequired);
}
