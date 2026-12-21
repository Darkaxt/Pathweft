// THERM-54 (docs/THERMALS-COOLER.md): Local-pipe handler for cooler_firmware (status, catalogue, flash, job).
// Ported from THRM (https://github.com/TIANLI0/THRM, commit 695dfb5, internal/coreapp/firmware_update.go; MIT).
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

internal sealed partial class CoolerControl
{
    private readonly CoolerFirmwareService firmware = new();

    private object Firmware(JsonElement r)
    {
        string action = Choice(r, "action", ["status", "catalogue", "flash", "job"])
            ?? throw new RequestException("action is status, catalogue, flash or job");

        bool IsDebug() { lock (sync) return config.DebugMode; }
        // The app sends absent fields as JSON null (entry_id for a local image, local_image for a catalogue entry).
        string Opt(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Null ? null : Str(r, key);
        (bool debug, bool connected, string model, ushort product, string version, int thrmVersion) ReadDevice()
        {
            lock (sync)
            {
                var d = device;
                bool ok = d != null && !d.Broken;
                return (config.DebugMode, ok, d?.Model ?? "", d?.Product ?? 0, d?.Firmware ?? "", d?.Info?.ThrmFirmware ?? 0);
            }
        }

        try
        {
            switch (action)
            {
                case "status":
                {
                    var (debug, connected, model, product, version, thrmVersion) = ReadDevice();
                    var st = firmware.GetStatus(debug, connected, model, product, version, thrmVersion);
                    return new
                    {
                        ok = true,
                        supported = st.Supported,
                        debug_mode = st.DebugMode,
                        device_code = st.DeviceCode,
                        model_name = st.ModelName,
                        normal_connected = st.NormalConnected,
                        device_present_isp = st.DevicePresentIsp,
                        driver_installed = st.DriverInstalled,
                        isp_count = st.IspCount,
                        current_version = st.CurrentVersion,
                        thrm_version = st.ThrmVersion,
                        flashing = st.Flashing,
                        active_job_id = st.ActiveJobId,
                    };
                }
                case "catalogue":
                {
                    var (debug, _, model, product, _, thrmVersion) = ReadDevice();
                    var items = firmware.ListCatalogueAsync(debug, product, model, thrmVersion, CancellationToken.None).GetAwaiter().GetResult();
                    return new
                    {
                        ok = true,
                        items = items.Select(e => new
                        {
                            id = e.Id,
                            source = e.Source,
                            device_code = e.DeviceCode,
                            version = e.Version,
                            name = e.Name,
                            info = e.Info,
                            date = e.Date,
                            unverified = e.Unverified,
                        }).ToArray(),
                    };
                }
                case "flash":
                {
                    if (shutDown) throw new RequestException("Windows is shutting down.");
                    if (suspended) throw new RequestException("The PC is asleep or waiting for you after a wake.");
                    string entryId = Opt("entry_id");
                    string localImageB64 = Opt("local_image");
                    string localName = Opt("local_name");
                    byte[] localBytes = null;
                    if (!string.IsNullOrWhiteSpace(localImageB64))
                    {
                        if (localImageB64.Length > ((CoolerFirmwareImage.MaxDownloadBytes + 2) / 3) * 4 + 16)
                            throw new RequestException($"Local firmware image exceeds the {CoolerFirmwareImage.MaxDownloadBytes} byte limit.");
                        try { localBytes = Convert.FromBase64String(localImageB64); }
                        catch (FormatException) { throw new RequestException("local_image is not valid base64."); }
                    }
                    bool confirmed = Bool(r, "confirmed") == true;
                    var job = firmware.StartFlash(IsDebug, entryId, localBytes, localName, confirmed);
                    return new { ok = true, job_id = job.Id, job = FormatFirmwareJob(job) };
                }
                case "job":
                {
                    string jobId = Opt("job_id");
                    var job = firmware.GetJob(IsDebug(), jobId);
                    return new { ok = true, job = job == null ? null : FormatFirmwareJob(job) };
                }
                default:
                    throw new RequestException("unknown cooler_firmware action");
            }
        }
        catch (RequestException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.IO.IOException or CoolerException)
        {
            throw new RequestException(ex.Message);
        }
    }

    private static object FormatFirmwareJob(CoolerFirmwareJobSnapshot job) => new
    {
        id = job.Id,
        state = job.State,
        phase = job.Phase,
        bytes_done = job.BytesDone,
        bytes_total = job.BytesTotal,
        success = job.Success,
        message = job.Message,
        logs = job.Logs,
        started_at = job.StartedAt,
        finished_at = job.FinishedAt,
    };
}
