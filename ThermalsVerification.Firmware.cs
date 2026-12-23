#if DEBUG
// THERM-54 (docs/THERMALS-COOLER.md): offline verification for cooler firmware updates with fake HTTP sources and a
// fake WCH ISP device. Never touches a real USB device, driver or the network.
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pathweft.Hardware.Cooler;

namespace FileExplorer;

public partial class MainWindow
{
    internal static async Task VerifyFirmware54Async(Action<bool, string> check)
    {
        // 1. Device code mapping (product ID and model fallback, Pro first).
        check(CoolerFirmwareCatalog.ResolveDeviceCode(0x1001, "") == "bs2"
            && CoolerFirmwareCatalog.ResolveDeviceCode(0x1002, "") == "bs2pro"
            && CoolerFirmwareCatalog.ResolveDeviceCode(0x1003, "") == "bs3"
            && CoolerFirmwareCatalog.ResolveDeviceCode(0x1004, "") == "bs3pro"
            && CoolerFirmwareCatalog.ResolveDeviceCode(0, "Flydigi BS3 Pro") == "bs3pro"
            && CoolerFirmwareCatalog.ResolveDeviceCode(0, "Flydigi BS2PRO") == "bs2pro"
            && CoolerFirmwareCatalog.ResolveDeviceCode(0, "Flydigi BS3") == "bs3"
            && CoolerFirmwareCatalog.ResolveDeviceCode(0, "Flydigi BS2") == "bs2",
            "THERM-54 device code resolves from product ID and model name (Pro first)");

        // 2. Catalogue source preference, fallback, bad redirects, bad hash, timeout.
        byte[] validBin = MakeSampleFirmware(1500);
        string validSha = Convert.ToHexString(SHA256.HashData(validBin)).ToLowerInvariant();
        string officialJson = JsonSerializer.Serialize(new
        {
            code = 0,
            data = new
            {
                device_code = "bs2pro",
                chip_list = new
                {
                    main_chip = new { version = "0.0.2.4", url = "http://api-web.cdn.flydigi.com/fw/bs2pro.bin", info = "Official" },
                },
            },
        });
        string customJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                version = "1.0.0",
                name = "BS2PRO_THRM_1.0.0",
                info = "Custom",
                date = "2026-12-01",
                url = "https://raw.githubusercontent.com/TIANLI0/THRM/main/firmware/bs2pro-1.0.0.bin",
                sha256 = validSha,
            },
            new
            {
                version = "bad-url",
                name = "BadUrl",
                info = "",
                date = "",
                url = "https://evil.example.com/firmware/bs2pro.bin",
                sha256 = validSha,
            },
            new
            {
                version = "bad-sha",
                name = "BadSha",
                info = "",
                date = "",
                url = "https://raw.githubusercontent.com/TIANLI0/THRM/main/firmware/bs2pro-bad.bin",
                sha256 = "not-a-sha256",
            },
        });

        var http = new FakeFirmwareHttp((req, _) =>
        {
            string u = req.RequestUri.AbsoluteUri;
            if (u == CoolerFirmwareCatalog.OfficialEndpoint) return new(200, null, Encoding.UTF8.GetBytes(officialJson));
            if (u == CoolerFirmwareCatalog.CustomBaseUrl + "/bs2pro.json") return new(200, null, Encoding.UTF8.GetBytes(customJson));
            if (u == "http://api-web.cdn.flydigi.com/fw/bs2pro.bin") return new(200, null, validBin);
            if (u == "https://raw.githubusercontent.com/TIANLI0/THRM/main/firmware/bs2pro-1.0.0.bin") return new(200, null, validBin);
            return new(404, null, []);
        });
        var catalog = new CoolerFirmwareCatalog(http, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

        var listOfficialFirst = await catalog.ListAsync("bs2pro", thrmVersion: 0, CancellationToken.None);
        check(listOfficialFirst.Count == 2 && listOfficialFirst[0].Source == "official" && listOfficialFirst[0].Unverified
            && listOfficialFirst[1].Source == "custom" && !listOfficialFirst[1].Unverified,
            "THERM-54 official listed first when thrmVersion==0, labelled unverified, invalid custom entries discarded");

        var listCustomFirst = await catalog.ListAsync("bs2pro", thrmVersion: 2, CancellationToken.None);
        check(listCustomFirst.Count == 2 && listCustomFirst[0].Source == "custom" && listCustomFirst[1].Source == "official",
            "THERM-54 custom listed first when thrmVersion>0");

        // Fallback when one source fails, and error when both fail.
        var fallbackHttp = new FakeFirmwareHttp((req, _) => req.RequestUri.AbsoluteUri.Contains("flydigi.com")
            ? new(500, null, [])
            : new(200, null, Encoding.UTF8.GetBytes(customJson)));
        var fallbackList = await new CoolerFirmwareCatalog(fallbackHttp).ListAsync("bs2pro", 0, CancellationToken.None);
        check(fallbackList.Count == 1 && fallbackList[0].Source == "custom",
            "THERM-54 catalogue suppresses official failure when custom answers");

        var emptyCatalog = new CoolerFirmwareCatalog(new FakeFirmwareHttp((_, _) => new(500, null, [])));
        bool noFw = false;
        try { await emptyCatalog.ListAsync("bs2pro", 0, CancellationToken.None); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("No firmware available")) { noFw = true; }
        check(noFw, "THERM-54 catalogue reports No firmware available when both sources fail");

        // Bad redirect rejected.
        var badRedirectHttp = new FakeFirmwareHttp((_, _) => new(302, new Uri("https://evil.example.com/fw.bin"), []));
        bool badRedirect = false;
        try { await new CoolerFirmwareCatalog(badRedirectHttp).DownloadAndVerifyAsync(listOfficialFirst[0], CancellationToken.None); }
        catch (InvalidOperationException) { badRedirect = true; }
        check(badRedirect, "THERM-54 bad redirect off flydigi.com is rejected");

        // Bad SHA-256 rejected.
        var badHashHttp = new FakeFirmwareHttp((_, _) => new(200, null, MakeSampleFirmware(1200)));
        bool badHash = false;
        try { await new CoolerFirmwareCatalog(badHashHttp).DownloadAndVerifyAsync(listOfficialFirst[1], CancellationToken.None); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("SHA-256")) { badHash = true; }
        check(badHash, "THERM-54 custom firmware SHA-256 mismatch is rejected");

        // Timeout rejected.
        var timeoutHttp = new FakeFirmwareHttp((_, ct) => throw new OperationCanceledException(ct));
        bool timedOut = false;
        try { await new CoolerFirmwareCatalog(timeoutHttp, TimeSpan.FromMilliseconds(50)).DownloadAndVerifyAsync(listOfficialFirst[0], CancellationToken.None); }
        catch (TimeoutException) { timedOut = true; }
        check(timedOut, "THERM-54 HTTP timeout is reported");

        // Oversized and empty downloads rejected.
        var emptyHttp = new FakeFirmwareHttp((_, _) => new(200, null, []));
        bool emptyRejected = false;
        try { await new CoolerFirmwareCatalog(emptyHttp).DownloadAndVerifyAsync(listOfficialFirst[0], CancellationToken.None); }
        catch (InvalidOperationException) { emptyRejected = true; }
        check(emptyRejected, "THERM-54 empty download is rejected");

        // A6: concurrent catalogue fetch - one slow source does not delay the other past the budget.
        var slowOfficialHttp = new FakeFirmwareHttpAsync(async (req, ct) =>
        {
            if (req.RequestUri.AbsoluteUri.Contains("flydigi.com"))
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new(500, null, []);
            }
            return new(200, null, Encoding.UTF8.GetBytes(customJson));
        });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var concurrentList = await new CoolerFirmwareCatalog(slowOfficialHttp, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250))
            .ListAsync("bs2pro", 0, CancellationToken.None);
        sw.Stop();
        check(concurrentList.Count == 1 && concurrentList[0].Source == "custom" && sw.ElapsedMilliseconds < 1500,
            "THERM-54 concurrent catalogue query returns fast source within budget when the other hangs");

        // 3. Intel HEX parsing & image validation before any device I/O.
        string validHex = ":040000001122334452\r\n:00000001FF\r\n";
        byte[] parsedHex = CoolerFirmwareImage.ParseBytes(Encoding.ASCII.GetBytes(validHex));
        check(parsedHex.SequenceEqual(new byte[] { 0x11, 0x22, 0x33, 0x44 }), "THERM-54 valid Intel HEX parses cleanly");

        bool hexBadSum = Throws(() => CoolerFirmwareImage.ParseBytes(Encoding.ASCII.GetBytes(":040000001122334400\r\n")));
        bool hexBadLen = Throws(() => CoolerFirmwareImage.ParseBytes(Encoding.ASCII.GetBytes(":050000001122334451\r\n")));
        bool blankRejected = Throws(() => CoolerFirmwareImage.ValidateBasic(new byte[] { 0xFF, 0x00, 0xFF }));
        bool oversizeChip = Throws(() => CoolerFirmwareImage.ValidateForChip(MakeSampleFirmware(200_000), CoolerFirmwareChip.Known[0]));
        check(hexBadSum && hexBadLen && blankRejected && oversizeChip,
            "THERM-54 HEX checksum/length errors, blank images and oversized images are rejected");

        // 4. Exact ISP sequence, monotonic progress, retained job, duplicate flash refused.
        var fakeIsp = new FakeWinUsbIsp();
        var service = new CoolerFirmwareService(catalog, fakeIsp, TimeSpan.Zero, TimeSpan.Zero);

        // Debug mode off refused.
        check(!service.GetStatus(false, true, "BS2 Pro", 0x1002, "0.0.2.0", 0).DebugMode, "THERM-54 status reports debug off");
        bool debugOffFlash = Throws(() => service.StartFlash(() => false, listOfficialFirst[0].Id, null, null, true));
        bool unconfirmedFlash = Throws(() => service.StartFlash(() => true, listOfficialFirst[0].Id, null, null, false));
        bool oversizeLocal = Throws(() => service.StartFlash(() => true, null, new byte[CoolerFirmwareImage.MaxDownloadBytes + 1], "big.bin", true));
        check(debugOffFlash && unconfirmedFlash && oversizeLocal, "THERM-54 refuses flash when debug mode off, unconfirmed, or oversized local bytes");

        // A5: local bytes flash (no path passed to service).
        var localJob = await WaitJobAsync(service, service.StartFlash(() => true, null, validBin, "custom.bin", confirmed: true).Id);
        check(localJob is { State: "succeeded", Success: true }, "THERM-54 local bytes flash succeeds without file path");

        // Populate server-side cache.
        var cached = await service.ListCatalogueAsync(true, 0x1002, "BS2 Pro", 0, CancellationToken.None);
        var started = service.StartFlash(() => true, cached[0].Id, null, null, confirmed: true);
        var doneJob = await WaitJobAsync(service, started.Id);
        check(doneJob is { State: "succeeded", Success: true }, "THERM-54 happy-path flash succeeds");

        // Exact ISP sequence: A1, A7, A4, A3, A5..., A3, A6..., A2.
        var ops = fakeIsp.LastTransport.SentOpcodes;
        int idxA1 = ops.IndexOf(0xA1), idxA7 = ops.IndexOf(0xA7), idxA4 = ops.IndexOf(0xA4),
            idxFirstA3 = ops.IndexOf(0xA3), idxFirstA5 = ops.IndexOf(0xA5),
            idxSecondA3 = ops.LastIndexOf(0xA3), idxFirstA6 = ops.IndexOf(0xA6), idxA2 = ops.IndexOf(0xA2);
        check(idxA1 == 0 && idxA7 == 1 && idxA4 == 2 && idxFirstA3 == 3 && idxFirstA5 == 4
            && idxSecondA3 > idxFirstA5 && idxFirstA6 == idxSecondA3 + 1 && idxA2 == ops.Count - 1,
            "THERM-54 exact ISP sequence A1 -> A7 -> A4 -> A3 -> A5* -> A3 -> A6* -> A2");

        // Retained job seen again after reopening.
        var reopenedStatus = service.GetStatus(true, true, "BS2 Pro", 0x1002, "0.0.2.0", 0);
        var reopenedJob = service.GetJob(true, reopenedStatus.ActiveJobId);
        check(reopenedStatus.ActiveJobId == started.Id && reopenedJob is { State: "succeeded", Success: true },
            "THERM-54 retained job is visible after reopening");

        // 5. Faults: verify mismatch MUST NOT send reset (A2).
        fakeIsp.FailVerifyAt = 1;
        var verifyFail = await WaitJobAsync(service, service.StartFlash(() => true, cached[0].Id, null, null, true).Id);
        check(verifyFail is { State: "failed", Success: false } && !fakeIsp.LastTransport.SentOpcodes.Contains(0xA2),
            "THERM-54 verify mismatch fails job and never sends reset (0xA2)");
        fakeIsp.FailVerifyAt = -1;

        // Wrong chip and bad UID checksum.
        fakeIsp.ChipId = 0x55;
        var badChip = await WaitJobAsync(service, service.StartFlash(() => true, cached[0].Id, null, null, true).Id);
        check(badChip is { State: "failed", Success: false } && !fakeIsp.LastTransport.SentOpcodes.Contains(0xA4),
            "THERM-54 unsupported chip fails before erase");
        fakeIsp.ChipId = 0x91;

        fakeIsp.CorruptUid = true;
        var badUid = await WaitJobAsync(service, service.StartFlash(() => true, cached[0].Id, null, null, true).Id);
        check(badUid is { State: "failed", Success: false } && !fakeIsp.LastTransport.SentOpcodes.Contains(0xA4),
            "THERM-54 bad UID checksum fails before erase");
        fakeIsp.CorruptUid = false;

        // Driver missing and two ISP devices refused.
        fakeIsp.DriverBound = false;
        var noDriver = await WaitJobAsync(service, service.StartFlash(() => true, cached[0].Id, null, null, true).Id);
        check(noDriver is { State: "failed", Success: false } && noDriver.Message.Contains("WinUSB"),
            "THERM-54 missing WinUSB driver refuses flash");
        fakeIsp.DriverBound = true;

        fakeIsp.PresentCount = 2;
        string twoIsp = null; // PC-10: refused before there is a job
        try { service.StartFlash(() => true, cached[0].Id, null, null, true); } catch (InvalidOperationException ex) { twoIsp = ex.Message; }
        check(twoIsp?.Contains("More than one") == true, "THERM-54 two ISP devices present refuses flash");
        fakeIsp.PresentCount = 1;

        // Second flash refused while one is running.
        fakeIsp.BlockOnErase = new ManualResetEventSlim(false);
        var runningJob = service.StartFlash(() => true, cached[0].Id, null, null, true);
        bool secondRefused = Throws(() => service.StartFlash(() => true, cached[0].Id, null, null, true));
        fakeIsp.BlockOnErase.Set();
        await WaitJobAsync(service, runningJob.Id);
        fakeIsp.BlockOnErase = null;
        check(secondRefused, "THERM-54 second concurrent flash is refused");
    }

    // Audit issue 214: a local image near the 2 MiB limit travels as base64 through the real pipe to the fixture service.
    // Sent unconfirmed, so the service refuses it for its own reason before any device I/O; "bad request" would mean the
    // pipe dropped the line.
    internal static async Task VerifyFirmwarePipeLargeImageAsync(Action<bool, string> check)
    {
        byte[] image = new byte[CoolerFirmwareImage.MaxDownloadBytes - 4096];
        image.AsSpan().Fill(0x5A);
        string error = null;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await FileExplorer.Thermals.CoolerClient.FirmwareFlashAsync(null, image, "large.bin", confirmed: false, cancel.Token);
        }
        catch (InvalidOperationException ex) { error = ex.Message; }
        // The refusal must be the flash's own (Debug mode or confirmation), not "bad request" (line dropped) or
        // "request failed" (the handler threw on the request's null fields).
        check(error != null && (error.Contains("Debug mode", StringComparison.Ordinal) || error.Contains("confirmation", StringComparison.Ordinal)),
            "THERM-54 a local firmware image near 2 MiB reaches the service through the pipe and is refused for its own reason: " + error);
    }

    private static async Task<CoolerFirmwareJobSnapshot> WaitJobAsync(CoolerFirmwareService service, string id)
    {
        for (int i = 0; i < 200; i++)
        {
            var job = service.GetJob(true, id);
            if (job != null && job.State != "running") return job;
            await Task.Delay(15);
        }
        return service.GetJob(true, id);
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch { return true; }
    }

    private static byte[] MakeSampleFirmware(int len)
    {
        byte[] b = new byte[len];
        for (int i = 0; i < len; i++) b[i] = (byte)((i % 251) + 1);
        return b;
    }

    private sealed class FakeFirmwareHttp(Func<HttpRequestMessage, CancellationToken, CoolerFirmwareHttpResponse> handler) : ICoolerFirmwareHttp
    {
        public Task<CoolerFirmwareHttpResponse> SendAsync(HttpRequestMessage request, int maxBytes, CancellationToken cancel)
            => Task.FromResult(handler(request, cancel));
    }

    private sealed class FakeFirmwareHttpAsync(Func<HttpRequestMessage, CancellationToken, Task<CoolerFirmwareHttpResponse>> handler) : ICoolerFirmwareHttp
    {
        public Task<CoolerFirmwareHttpResponse> SendAsync(HttpRequestMessage request, int maxBytes, CancellationToken cancel)
            => handler(request, cancel);
    }

    private sealed class FakeWinUsbIsp : IWinUsbIsp
    {
        public bool Present = true, DriverBound = true, CorruptUid;
        public int PresentCount = 1, FailVerifyAt = -1;
        public byte ChipId = 0x91, DeviceType = 0x22;
        public ManualResetEventSlim BlockOnErase;
        public FakeTransport LastTransport;

        public IspDriverStatus QueryStatus()
            => new(Present, DriverBound, Present ? @"USB\VID_4348&PID_55E0\FAKE1" : "", @"USB\VID_4348&PID_55E0", Present ? PresentCount : 0);

        public IWinUsbIspTransport Open(string expectedInstanceId)
            => LastTransport = new FakeTransport(this);

        public sealed class FakeTransport(FakeWinUsbIsp owner) : IWinUsbIspTransport
        {
            public readonly List<byte> SentOpcodes = [];
            private byte lastCmd;
            private int verifyCount;
            private readonly byte[] uid = [0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x06, 0x00];

            public void SendRaw(byte[] data)
            {
                lastCmd = data[0];
                SentOpcodes.Add(lastCmd);
                if (lastCmd == WchIspProtocol.CmdErase && owner.BlockOnErase != null)
                    owner.BlockOnErase.Wait(TimeSpan.FromSeconds(5));
            }

            public byte[] RecvRaw(TimeSpan timeout)
            {
                static byte[] Reply(byte cmd, byte[] payload)
                {
                    byte[] r = new byte[4 + payload.Length];
                    r[0] = cmd; r[1] = 0; r[2] = (byte)payload.Length; r[3] = (byte)(payload.Length >> 8);
                    Buffer.BlockCopy(payload, 0, r, 4, payload.Length);
                    return r;
                }
                return lastCmd switch
                {
                    WchIspProtocol.CmdIdentify => Reply(lastCmd, [owner.ChipId, owner.DeviceType]),
                    WchIspProtocol.CmdReadConfig => Reply(lastCmd, BuildConfig()),
                    WchIspProtocol.CmdIspKey => Reply(lastCmd, [WchIspProtocol.KeyChecksum(WchIspProtocol.XorKey(uid, owner.ChipId))]),
                    WchIspProtocol.CmdErase or WchIspProtocol.CmdProgram or WchIspProtocol.CmdIspEnd => Reply(lastCmd, [0x00]),
                    WchIspProtocol.CmdVerify => Reply(lastCmd, [owner.FailVerifyAt >= 0 && verifyCount++ == owner.FailVerifyAt ? (byte)0x01 : (byte)0x00]),
                    _ => Reply(lastCmd, []),
                };
            }

            private byte[] BuildConfig()
            {
                byte[] cfg = new byte[26];
                cfg[2] = 0xA5;
                cfg[14] = 0x02; cfg[15] = 0x04; cfg[16] = 0x00; cfg[17] = 0x01;
                Buffer.BlockCopy(uid, 0, cfg, 18, 8);
                if (owner.CorruptUid) cfg[25] ^= 0xFF;
                return cfg;
            }

            public void Dispose() { }
        }
    }
}
#endif
