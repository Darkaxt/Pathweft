// THERM-54 (docs/THERMALS-COOLER.md): Cooler firmware update job coordinator: one job at a time with retained terminal
// state, server-side catalogue resolution (never trusting pipe URLs or digests), and Debug-mode gating.
// Ported from THRM (https://github.com/TIANLI0/THRM, commit 695dfb5, internal/coreapp/firmware_update.go; MIT).

namespace Pathweft.Hardware.Cooler;

internal sealed record CoolerFirmwareJobSnapshot(
    string Id, string State, string Phase, int BytesDone, int BytesTotal, bool? Success, string Message,
    string[] Logs, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

internal sealed record CoolerFirmwareStatusSnapshot(
    bool Supported, bool DebugMode, string DeviceCode, string ModelName, bool NormalConnected,
    bool DevicePresentIsp, bool DriverInstalled, int IspCount, string CurrentVersion, int ThrmVersion,
    bool Flashing, string ActiveJobId);

internal sealed class CoolerFirmwareService
{
    private readonly CoolerFirmwareCatalog catalog;
    private readonly IWinUsbIsp isp;
    private readonly TimeSpan eraseDelay;
    private readonly TimeSpan postProgramDelay;
    private readonly object gate = new();
    private readonly Dictionary<string, CoolerFirmwareEntry> cachedEntries = new(StringComparer.Ordinal);
    private JobState currentJob;
    private int jobCounter;

    private sealed class JobState
    {
        public string Id;
        public string State = "running";
        public string Phase = "";
        public int BytesDone;
        public int BytesTotal;
        public bool? Success;
        public string Message = "";
        public readonly List<string> Logs = [];
        public DateTimeOffset StartedAt = DateTimeOffset.UtcNow;
        public DateTimeOffset? FinishedAt;

        public CoolerFirmwareJobSnapshot Snapshot() => new(Id, State, Phase, BytesDone, BytesTotal, Success, Message,
            Logs.ToArray(), StartedAt, FinishedAt);
    }

    public CoolerFirmwareService(CoolerFirmwareCatalog catalog = null, IWinUsbIsp isp = null,
        TimeSpan? eraseDelay = null, TimeSpan? postProgramDelay = null)
    {
        this.catalog = catalog ?? new CoolerFirmwareCatalog();
        this.isp = isp ?? new RealWinUsbIsp();
        this.eraseDelay = eraseDelay ?? TimeSpan.FromSeconds(1);
        this.postProgramDelay = postProgramDelay ?? TimeSpan.FromMilliseconds(500);
    }

    internal CoolerFirmwareStatusSnapshot GetStatus(bool debugMode, bool normalConnected, string modelName,
        ushort productId, string currentVersion, int thrmVersion)
    {
        if (!debugMode)
            return new(true, false, "", "", false, false, false, 0, "", 0, false, null);

        string code = CoolerFirmwareCatalog.ResolveDeviceCode(productId, modelName);
        var drv = isp.QueryStatus();
        bool flashing;
        string activeJobId;
        lock (gate)
        {
            flashing = currentJob?.State == "running";
            activeJobId = currentJob?.Id;
        }
        return new(true, true, code, modelName ?? "", normalConnected, drv.DevicePresent, drv.WinUsbBound,
            drv.PresentCount, currentVersion ?? "", thrmVersion, flashing, activeJobId);
    }

    internal async Task<List<CoolerFirmwareEntry>> ListCatalogueAsync(bool debugMode, ushort productId, string modelName,
        int thrmVersion, CancellationToken cancel)
    {
        if (!debugMode) throw new InvalidOperationException("Firmware updates are only available while Debug mode is on.");
        string code = CoolerFirmwareCatalog.ResolveDeviceCode(productId, modelName);
        var entries = await catalog.ListAsync(code, thrmVersion, cancel).ConfigureAwait(false);
        lock (gate)
        {
            cachedEntries.Clear();
            foreach (var e in entries) cachedEntries[e.Id] = e;
        }
        return entries;
    }

    internal CoolerFirmwareJobSnapshot StartFlash(Func<bool> isDebugMode, string entryId, byte[] localBytes, string localName, bool confirmed)
    {
        if (!isDebugMode()) throw new InvalidOperationException("Firmware updates are only available while Debug mode is on.");
        if (!confirmed) throw new InvalidOperationException("Firmware flash requires explicit confirmation.");
        bool hasEntry = !string.IsNullOrWhiteSpace(entryId);
        bool hasLocal = localBytes != null;
        if (hasEntry == hasLocal) throw new InvalidOperationException("Specify either a catalogue entry_id or local_image bytes.");
        if (hasLocal)
        {
            if (localBytes.Length == 0) throw new InvalidOperationException("The firmware image is empty.");
            if (localBytes.Length > CoolerFirmwareImage.MaxDownloadBytes)
                throw new InvalidOperationException($"The firmware image exceeds the {CoolerFirmwareImage.MaxDownloadBytes} byte limit.");
        }

        // PC-10: bind confirmation to the exact download-mode unit present now, before creating a job or waiting.
        var confirmedStatus = isp.QueryStatus();
        if (!confirmedStatus.DevicePresent)
            throw new InvalidOperationException("No cooler in download mode was found. Hold the button on the cooler, then plug in USB.");
        if (confirmedStatus.PresentCount > 1)
            throw new InvalidOperationException("More than one cooler in download mode was found. Disconnect the other device first.");
        string confirmedInstanceId = confirmedStatus.InstanceId;

        CoolerFirmwareEntry resolvedEntry = null;
        JobState job;
        lock (gate)
        {
            if (currentJob is { State: "running" })
                throw new InvalidOperationException("A firmware flash is already running.");
            if (hasEntry && !cachedEntries.TryGetValue(entryId.Trim(), out resolvedEntry))
                throw new InvalidOperationException("Unknown firmware catalogue entry. Refresh the firmware list first.");

            job = new JobState { Id = $"fw-{++jobCounter}" };
            currentJob = job;
        }

        string safeName = string.IsNullOrWhiteSpace(localName) ? "local image" : System.IO.Path.GetFileName(localName.Trim());
        _ = Task.Run(() => RunFlashJobAsync(job, isDebugMode, resolvedEntry, localBytes, safeName, confirmedInstanceId));
        return job.Snapshot();
    }

    internal CoolerFirmwareJobSnapshot GetJob(bool debugMode, string jobId)
    {
        if (!debugMode) throw new InvalidOperationException("Firmware updates are only available while Debug mode is on.");
        lock (gate)
        {
            if (currentJob == null) return null;
            if (!string.IsNullOrEmpty(jobId) && !string.Equals(currentJob.Id, jobId, StringComparison.Ordinal))
                throw new InvalidOperationException("Unknown firmware job.");
            return currentJob.Snapshot();
        }
    }

    private async Task RunFlashJobAsync(JobState job, Func<bool> isDebugMode, CoolerFirmwareEntry entry, byte[] localBytes, string localName, string confirmedInstanceId)
    {
        void Log(string msg) { lock (gate) job.Logs.Add(msg); }
        void Progress(string phase, int done, int total)
        {
            lock (gate)
            {
                if (job.Phase != phase) { job.Phase = phase; job.BytesDone = 0; }
                job.BytesTotal = total;
                if (done > job.BytesDone) job.BytesDone = done;
            }
        }

        try
        {
            byte[] raw;
            if (localBytes != null)
            {
                Log($"Parsing local firmware image: {localName} ({localBytes.Length} bytes)");
                raw = CoolerFirmwareImage.ParseBytes(localBytes);
            }
            else
            {
                Log($"Downloading firmware {entry.Name} ({entry.Source})...");
                byte[] downloaded = await catalog.DownloadAndVerifyAsync(entry, CancellationToken.None).ConfigureAwait(false);
                if (entry.Source == CoolerFirmwareCatalog.SourceCustom) Log("SHA-256 verification passed.");
                raw = CoolerFirmwareImage.ParseBytes(downloaded);
            }
            CoolerFirmwareImage.ValidateBasic(raw);
            Log($"Firmware image ready: {raw.Length} bytes.");

            if (!isDebugMode())
                throw new InvalidOperationException("Debug mode was turned off before flashing started.");

            var drv = isp.QueryStatus();
            if (!drv.DevicePresent)
                throw new InvalidOperationException("No cooler in download mode was found. Hold the button on the cooler, then plug in USB.");
            if (drv.PresentCount > 1)
                throw new InvalidOperationException("More than one cooler in download mode was found. Disconnect the other device first.");
            if (!string.IsNullOrEmpty(confirmedInstanceId) && !string.Equals(drv.InstanceId, confirmedInstanceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The download-mode device changed during firmware preparation; flashing stopped before writing.");
            if (!drv.WinUsbBound)
                throw new InvalidOperationException("The WinUSB driver is not installed for the download-mode device. Install the driver first.");

            using var transport = isp.Open(confirmedInstanceId);
            using var flasher = WchIspFlasher.Open(transport, Log, Progress, eraseDelay, postProgramDelay);
            Log(flasher.InfoString());
            flasher.Flash(raw, verify: true, reset: true);

            lock (gate)
            {
                job.State = "succeeded";
                job.Success = true;
                job.Message = "Flashing done, device reset.";
                job.FinishedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex)
        {
            Log("Error: " + ex.Message);
            lock (gate)
            {
                job.State = "failed";
                job.Success = false;
                job.Message = ex.Message;
                job.FinishedAt = DateTimeOffset.UtcNow;
            }
        }
    }
}
