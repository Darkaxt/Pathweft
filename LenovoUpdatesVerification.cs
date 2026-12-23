#if DEBUG
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace FileExplorer;

// LN-19..LN-22 (docs/LENOVO.md): verification for Lenovo updates (fake HTTP handler, fake machine facts,
// scratch files under root; never contacts Lenovo, never starts an installer).
internal static class LenovoUpdatesVerification
{
    sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    static HttpResponseMessage OkText(string content, string mediaType = "application/xml") =>
        new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, mediaType) };

    /// Lenovo's own files start with a byte order mark.
    static HttpResponseMessage OkMarked(string content) => OkBytes([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(content)]);

    static HttpResponseMessage OkBytes(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    static HttpResponseMessage Redirect(string location)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return r;
    }

    internal static async Task VerifyAsync(string root, Action<bool, string> check)
    {
        string workDir = Path.Combine(root, "lenovo-updates-check");
        Directory.CreateDirectory(workDir);

        byte[] payload = Encoding.UTF8.GetBytes("fake-lenovo-installer-payload");
        string payloadSha = Convert.ToHexString(SHA256.HashData(payload));

        var facts = new LenovoMachineFacts(
            Os: LenovoOs.Windows11,
            WindowsBuild: 26100,
            CpuAddressWidth: 64,
            BiosPrefix: "ZZCN",
            BiosVersion: 40,
            Drivers:
            [
                new LenovoDriverInfo(@"PCI\VEN_FFFF&DEV_0001", @"PCI\VEN_FFFF&DEV_0001&SUBSYS_0001", new Version(31, 0, 15, 0), new DateTime(2025, 1, 1)),
                new LenovoDriverInfo(@"USB\VID_FFFF&PID_0001", @"USB\VID_FFFF&PID_0001", new Version(2, 0, 0, 0), new DateTime(2025, 6, 1)),
            ],
            RegistryKeyExists: k => k.Equals(@"HKEY_LOCAL_MACHINE\SOFTWARE\Fixture\Present", StringComparison.OrdinalIgnoreCase),
            RegistryGetValue: (k, n) =>
                k.Equals(@"HKEY_LOCAL_MACHINE\SOFTWARE\Fixture\App", StringComparison.OrdinalIgnoreCase) && n == "Version"
                    ? (true, "1.2.0")
                    : (false, null));

        // 1. Normal catalogue, unreadable package beside good ones, DTD package, foreign redirect, 404 unknown machine type.
        string catalogXml = """
            <packages>
              <package><location>https://download.lenovo.com/p/good.xml</location><category>Display and Video Graphics</category></package>
              <package><location>https://download.lenovo.com/p/broken.xml</location><category>Audio</category></package>
              <package><location>https://download.lenovo.com/p/dtd.xml</location><category>Chipset</category></package>
              <package><location>https://download.lenovo.com/p/redir.xml</location><category>Networking</category></package>
              <package><location>https://download.lenovo.com/p/bios.xml</location><category>BIOS/UEFI</category></package>
            </packages>
            """;

        string goodPkgXml = $"""
            <Package id="pkg-good" version="32.0.1.0">
              <Title><Desc>Graphics Driver</Desc></Title>
              <ReleaseDate>2026-01-15</ReleaseDate>
              <Reboot type="3" />
              <Files>
                <Installer><File><Name>gfx.exe</Name><Size>{payload.Length}</Size><CRC>{payloadSha}</CRC></File></Installer>
                <Readme><File><Name>gfx.txt</Name></File></Readme>
              </Files>
              <Dependencies>
                <_OS><OS>win11</OS></_OS>
                <_WindowsBuildVersion><AddressWidth>22000</AddressWidth></_WindowsBuildVersion>
                <_CPUAddressWidth><AddressWidth>64</AddressWidth></_CPUAddressWidth>
                <_PnPID>PCI\VEN_FFFF&amp;DEV_0001</_PnPID>
              </Dependencies>
              <DetectInstall>
                <_Driver>
                  <HardwareID>PCI\VEN_FFFF&amp;DEV_0001</HardwareID>
                  <Version>32.0.1.0</Version>
                  <Date>2026-01-15</Date>
                </_Driver>
              </DetectInstall>
            </Package>
            """;

        string biosPkgXml = $"""
            <Package id="pkg-bios" version="ZZCN45WW">
              <Title><Desc>BIOS Update</Desc></Title>
              <ReleaseDate>2026-02-01</ReleaseDate>
              <Reboot type="5" />
              <Files>
                <Installer><File><Name>bios.exe</Name><Size>{payload.Length}</Size><CRC>{payloadSha}</CRC></File></Installer>
              </Files>
              <Dependencies>
                <_Bios><Level>ZZCN40WW</Level></_Bios>
              </Dependencies>
              <DetectInstall>
                <_Bios><Level>ZZCN45WW</Level></_Bios>
              </DetectInstall>
            </Package>
            """;

        string dtdPkgXml = """
            <!DOCTYPE foo [ <!ENTITY xxe "bad"> ]>
            <Package id="pkg-dtd" version="1.0"><Title><Desc>DTD</Desc></Title></Package>
            """;

        var handler = new FakeHandler((req, _) =>
        {
            string url = req.RequestUri.AbsoluteUri;
            if (url == "https://download.lenovo.com/catalog/99ZZ_win11.xml") return Task.FromResult(OkMarked("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + catalogXml));
            if (url == "https://download.lenovo.com/catalog/9999_win11.xml") return Task.FromResult(OkMarked("<?xml version=\"1.0\" encoding=\"utf-8\"?><packages count=\"0\" />"));
            if (url.EndsWith("/drivers?productId=9999", StringComparison.Ordinal)) return Task.FromResult(OkText("""{"message":"succeed","body":{"DownloadItems":[],"ProductId":null}}""", "application/json"));
            if (url == "https://download.lenovo.com/catalog/0000_win11.xml") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (url == "https://download.lenovo.com/p/good.xml") return Task.FromResult(OkMarked(goodPkgXml));
            if (url == "https://download.lenovo.com/p/bios.xml") return Task.FromResult(OkText(biosPkgXml));
            if (url == "https://download.lenovo.com/p/broken.xml") return Task.FromResult(OkText("<not-valid-xml"));
            if (url == "https://download.lenovo.com/p/dtd.xml") return Task.FromResult(OkText(dtdPkgXml));
            if (url == "https://download.lenovo.com/p/redir.xml") return Task.FromResult(Redirect("https://evil.example.com/p.xml"));
            if (url == "https://download.lenovo.com/p/gfx.exe") return Task.FromResult(OkBytes(payload));
            if (url == "https://download.lenovo.com/p/tampered.exe") return Task.FromResult(OkBytes(Encoding.UTF8.GetBytes("tampered")));
            if (url.StartsWith("https://pcsupport.lenovo.com/us/en/api/v4/downloads/drivers?productId=99ZZ", StringComparison.Ordinal))
            {
                string json = """
                    {"body":{"DownloadItems":[
                      {"ID":"DS100","Title":"Support Audio","Summary":"Audio driver","Category":{"Name":"Audio"},
                       "SummaryInfo":{"Version":"6.0.1"},"OperatingSystemKeys":["Windows 11 (64-bit)"],
                       "Files":[{"TypeString":"EXE","URL":"https://download.lenovo.com/s/audio.exe","Size":"4.5 MB","SHA256":"AABB","Date":{"Unix":1767225600000}}]},
                      {"ID":"DS101","Title":"Old OS Only","Summary":"Win7","Category":{"Name":"Audio"},
                       "SummaryInfo":{"Version":"1.0"},"OperatingSystemKeys":["Windows 7"],
                       "Files":[{"TypeString":"EXE","URL":"https://download.lenovo.com/s/old.exe","Size":"1 MB","SHA256":"CCDD","Date":{"Unix":1767225600000}}]},
                      {"ID":"DS102","Title":"Another processor","Summary":"ARM","Category":{"Name":"Audio"},
                       "SummaryInfo":{"Version":"1.0"},"OperatingSystemKeys":["Windows 11 ARM (64-bit)"],
                       "Files":[{"TypeString":"EXE","URL":"https://download.lenovo.com/s/arm.exe","Size":"1 MB","SHA256":"EEFF","Date":{"Unix":1767225600000}}]}
                    ]}}
                    """;
                return Task.FromResult(OkText(json, "application/json"));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var vantage = new VantageCatalogSource(() => handler);
        var catRes = await vantage.GetPackagesAsync("99ZZ", LenovoOs.Windows11, facts, null, default);
        check(catRes.Packages.Length == 2 && catRes.SkippedCount == 3
            && catRes.Packages.Any(p => p.Id == "pkg-good" && p.State == LenovoPackageState.Update)
            && catRes.Packages.Any(p => p.Id == "pkg-bios" && p.State == LenovoPackageState.Update && p.IsBiosOrFirmware),
            $"LN-19 Vantage catalogue reads good packages and skips broken XML, DTD and foreign redirects (got {catRes.Packages.Length} ok, {catRes.SkippedCount} skipped)");

        bool gotNotFound = false;
        try { await vantage.GetPackagesAsync("0000", LenovoOs.Windows11, facts, null, default); }
        catch (LenovoCatalogException ex) when (ex.Kind == LenovoCatalogErrorKind.NotFound) { gotNotFound = true; }
        check(gotNotFound, "LN-19 unknown machine type (404) throws NotFound");

        var pcSupport = new PcSupportCatalogSource(() => handler);
        async Task<LenovoCatalogErrorKind?> Kind(ILenovoCatalogSource source)
        {
            try { await source.GetPackagesAsync("9999", LenovoOs.Windows11, facts, null, default); return null; }
            catch (LenovoCatalogException ex) { return ex.Kind; }
        }
        check(await Kind(vantage) == LenovoCatalogErrorKind.NotFound && await Kind(pcSupport) == LenovoCatalogErrorKind.NotFound,
            "LN-19 a machine type answered with an empty list is said to be missing from the catalogue, in both sources");
        check(LenovoMachineFacts.ParseBios("N32ET75W") == ("N32E", 75) && LenovoMachineFacts.ParseBios("ZZCN40WW") == ("ZZCN", 40) && LenovoMachineFacts.ParseBios("N32ETA1*").Version == null
            && LenovoMachineFacts.ParseBios("N32ET75W (1.51 )") == ("N32E", 75) && LenovoMachineFacts.ParseBios("N32ETA1W (1.61 )").Version == null,
            "LN-20 a BIOS version is read after its prefix, which can have digits of its own");
        var supRes = await pcSupport.GetPackagesAsync("99ZZ", LenovoOs.Windows11, facts, null, default);
        check(supRes.Packages.Length == 1 && supRes.Packages[0].Id == "DS100" && supRes.Packages[0].State == LenovoPackageState.None,
            $"LN-19 support site JSON filters by OS and returns version-only packages (got {supRes.Packages.Length})");

        // 2. Rules: every rule + three-valued logic (And, Or, Not with Unknown, _ExternalDetection, unknown element, missing Dependencies).
        LenovoPackageState Eval(string innerXml) =>
            LenovoUpdateRules.Evaluate(LenovoUpdateHttp.LoadXmlSafe($"<Package>{innerXml}</Package>"), facts);

        var stMissingDeps = Eval("<DetectInstall />");
        var stExt = Eval("<Dependencies><_ExternalDetection /></Dependencies>");
        var stUnknownEl = Eval("<Dependencies><_FutureRule /></Dependencies>");
        var stAndUnknown = Eval("<Dependencies><And><_OS><OS>win11</OS></_OS><_ExternalDetection /></And></Dependencies>");
        var stAndFalse = Eval("<Dependencies><And><_OS><OS>win10</OS></_OS><_ExternalDetection /></And></Dependencies>");
        var stOrTrue = Eval("<Dependencies><Or><_OS><OS>win11</OS></_OS><_ExternalDetection /></Or></Dependencies>");
        var stOrUnknown = Eval("<Dependencies><Or><_OS><OS>win10</OS></_OS><_ExternalDetection /></Or></Dependencies>");
        var stNotUnknown = Eval("<Dependencies><Not><_ExternalDetection /></Not></Dependencies>");
        var stRegOk = Eval("""
            <Dependencies>
              <_RegistryKey><Key>HKEY_LOCAL_MACHINE\SOFTWARE\Fixture\Present</Key></_RegistryKey>
              <_RegistryKeyValue><Key>HKEY_LOCAL_MACHINE\SOFTWARE\Fixture\App</Key><KeyName>Version</KeyName><Version>1.0.0</Version></_RegistryKeyValue>
            </Dependencies>
            <DetectInstall>
              <_RegistryKeyValue><Key>HKEY_LOCAL_MACHINE\SOFTWARE\Fixture\App</Key><KeyName>Version</KeyName><Version>2.0.0</Version></_RegistryKeyValue>
            </DetectInstall>
            """);

        var noDrivers = facts with { Drivers = null };
        var stNoDriverList = LenovoUpdateRules.Evaluate(LenovoUpdateHttp.LoadXmlSafe(@"<Package><Dependencies><_PnPID>PCI\VEN_FFFF</_PnPID></Dependencies></Package>"), noDrivers);
        check(stNoDriverList == LenovoPackageState.Unknown, "LN-20 without Windows' driver list a driver rule is Can't tell, not Not applicable");

        var offline = new VantageCatalogSource(() => new FakeHandler((req, _) => req.RequestUri.AbsolutePath.StartsWith("/catalog/", StringComparison.Ordinal)
            ? Task.FromResult(OkText(catalogXml)) : throw new HttpRequestException("offline")));
        LenovoCatalogErrorKind? lostKind = null;
        try { await offline.GetPackagesAsync("99ZZ", LenovoOs.Windows11, facts, null, default); } catch (LenovoCatalogException ex) { lostKind = ex.Kind; }
        check(lostKind == LenovoCatalogErrorKind.NoConnection, "LN-19 a connection lost after the catalogue is No connection, not an empty list");

        check(stMissingDeps == LenovoPackageState.Unknown
            && stExt == LenovoPackageState.Unknown
            && stUnknownEl == LenovoPackageState.Unknown
            && stAndUnknown == LenovoPackageState.Unknown
            && stAndFalse == LenovoPackageState.NotApplicable
            && stOrTrue == LenovoPackageState.Update
            && stOrUnknown == LenovoPackageState.Unknown
            && stNotUnknown == LenovoPackageState.Unknown
            && stRegOk == LenovoPackageState.Update,
            "LN-20 three-valued rules evaluate OS, Build, CPU, Driver, PnPID, Bios, Registry, _ExternalDetection and unknown elements");

        // 3. Hide / Unhide persisted in settings.
        string profileDir = Path.Combine(workDir, "profile");
        var goodPkg = catRes.Packages.First(p => p.Id == "pkg-good");
        var st = LenovoUpdatesSettings.Load(profileDir);
        st.SetHidden(goodPkg, true);
        st.Save(profileDir);
        var st2 = LenovoUpdatesSettings.Load(profileDir);
        bool hidPersisted = st2.IsHidden(goodPkg);
        st2.SetHidden(goodPkg, false);
        st2.Save(profileDir);
        bool unhidPersisted = !LenovoUpdatesSettings.Load(profileDir).IsHidden(goodPkg);
        check(hidPersisted && unhidPersisted, "LN-21 hide and unhide persist across reload");

        // 4. Download: matching file, tampered file, stopped download leaves nothing, no checksum refused.
        string dlDir = Path.Combine(workDir, "downloads");
        var (dlPath, dlSha) = await LenovoUpdateDownloader.DownloadAsync(goodPkg, dlDir, null, default, handler);
        check(File.Exists(dlPath) && !File.Exists(dlPath + ".part") && dlSha.Equals(payloadSha, StringComparison.OrdinalIgnoreCase),
            "LN-22 matching download writes final file and leaves no .part file");

        var tamperedPkg = goodPkg with { Id = "pkg-tampered", Title = "Tampered", FileName = "tampered.exe", FileUrl = "https://download.lenovo.com/p/tampered.exe" };
        bool tamperedRejected = false;
        try { await LenovoUpdateDownloader.DownloadAsync(tamperedPkg, dlDir, null, default, handler); }
        catch (InvalidDataException) { tamperedRejected = true; }
        string tamperedTarget = LenovoUpdateDownloader.TargetFilePath(tamperedPkg, dlDir);
        check(tamperedRejected && !File.Exists(tamperedTarget) && !File.Exists(tamperedTarget + ".part"),
            "LN-22 tampered download is rejected and leaves no file");

        using var cancelCts = new CancellationTokenSource();
        cancelCts.Cancel();
        var stopPkg = goodPkg with { Id = "pkg-stop", Title = "Stopped", FileName = "stop.exe" };
        bool stopped = false;
        try { await LenovoUpdateDownloader.DownloadAsync(stopPkg, dlDir, null, cancelCts.Token, handler); }
        catch (OperationCanceledException) { stopped = true; }
        string stopTarget = LenovoUpdateDownloader.TargetFilePath(stopPkg, dlDir);
        check(stopped && !File.Exists(stopTarget) && !File.Exists(stopTarget + ".part"),
            "LN-22 stopped download leaves no file");

        var noCrcPkg = goodPkg with { Id = "pkg-nocrc", FileSha256 = "" };
        bool noCrcRejected = false;
        try { await LenovoUpdateDownloader.DownloadAsync(noCrcPkg, dlDir, null, default, handler); }
        catch (InvalidOperationException) { noCrcRejected = true; }
        check(!noCrcPkg.HasChecksum && noCrcRejected, "LN-22 package without checksum offers no download and is refused");

        // 5. Install: unsigned file refused; BIOS refused on battery and asked separately on adapter.
        var savedLaunch = LenovoUpdateDownloader.LaunchForVerification;
        var savedBattery = LenovoUpdateDownloader.OnBatteryForVerification;
        var savedSig = LenovoUpdateDownloader.VerifySignatureForVerification;
        try
        {
            LenovoUpdateDownloader.VerifySignatureForVerification = null;
            LenovoUpdateDownloader.OnBatteryForVerification = () => false;
            LenovoUpdateDownloader.LaunchForVerification = _ => true;
            var unsignedRes = await LenovoUpdateDownloader.VerifyAndInstallAsync(goodPkg, dlPath, payloadSha, (_, _, _) => 0);
            check(!unsignedRes.Started && unsignedRes.Message.Contains("signed", StringComparison.OrdinalIgnoreCase),
                $"LN-22 unsigned file is refused ({unsignedRes.Message})");

            var biosPkg = catRes.Packages.First(p => p.Id == "pkg-bios");
            LenovoUpdateDownloader.VerifySignatureForVerification = _ => (true, "Lenovo", "");
            LenovoUpdateDownloader.OnBatteryForVerification = () => true;
            var biosBatRes = await LenovoUpdateDownloader.VerifyAndInstallAsync(biosPkg, dlPath, payloadSha, (_, _, _) => 0);
            check(!biosBatRes.Started && biosBatRes.Message.Contains("power adapter", StringComparison.OrdinalIgnoreCase),
                $"LN-22 BIOS update is refused on battery ({biosBatRes.Message})");

            LenovoUpdateDownloader.OnBatteryForVerification = () => false;
            string biosQuestion = "";
            string launched = null;
            LenovoUpdateDownloader.LaunchForVerification = p => { launched = p; return true; };
            var biosAcRes = await LenovoUpdateDownloader.VerifyAndInstallAsync(biosPkg, dlPath, payloadSha, (q, _, _) => { biosQuestion = q; return 0; });
            check(biosAcRes.Started && biosQuestion.Contains("BIOS", StringComparison.OrdinalIgnoreCase) && launched == dlPath,
                "LN-22 BIOS update on power adapter asks its own question and starts via hook");

            bool battery = false; launched = null;
            LenovoUpdateDownloader.OnBatteryForVerification = () => battery;
            var unplugged = await LenovoUpdateDownloader.VerifyAndInstallAsync(biosPkg, dlPath, payloadSha, (_, _, _) => { battery = true; return 0; });
            check(!unplugged.Started && launched == null, "LN-22 unplugging the adapter while the question is open stops the BIOS update");

            LenovoUpdateDownloader.OnBatteryForVerification = () => false;
            bool writable = true;
            await LenovoUpdateDownloader.VerifyAndInstallAsync(goodPkg, dlPath, payloadSha, (_, _, _) =>
            {
                try { using var change = new FileStream(dlPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); } catch (IOException) { writable = false; }
                return 1;
            });
            check(!writable, "LN-22 the checked file cannot be changed while the question is open");
        }
        finally
        {
            LenovoUpdateDownloader.LaunchForVerification = savedLaunch;
            LenovoUpdateDownloader.OnBatteryForVerification = savedBattery;
            LenovoUpdateDownloader.VerifySignatureForVerification = savedSig;
        }

        // 6. View shows its tabs and counts.
        var view = new LenovoUpdatesView
        {
            ProfileDirForVerification = profileDir,
            MachineForVerification = new LenovoMachine("LENOVO", "Fixture", "99ZZ", "ZZCN40WW", "2025-01-01"),
            FactsForVerification = facts,
            SourceFactoryForVerification = _ => vantage,
        };
        view.ReloadSettingsForVerification();
        view.StartSearch();
        await view.SearchTaskForVerification;
        check(view.TabCountsForVerification.SequenceEqual(["2", "2", "0"]) && view.RowCountForVerification == 2,
            $"LN-21 LenovoUpdatesView shows its tabs and counts ({string.Join(",", view.TabCountsForVerification)})");
        System.Windows.Application.Current.Windows.OfType<MainWindow>().First().RenderThemeCaptures(view, 900, 420, "lenovo-updates");
        view.Retire();
    }
}
#endif
