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
            BiosPrefix: "J2CN",
            BiosVersion: 40,
            Drivers:
            [
                new LenovoDriverInfo(@"PCI\VEN_10DE&DEV_2800", @"PCI\VEN_10DE&DEV_2800&SUBSYS_0001", new Version(31, 0, 15, 0), new DateTime(2025, 1, 1)),
                new LenovoDriverInfo(@"USB\VID_048D&PID_C985", @"USB\VID_048D&PID_C985", new Version(2, 0, 0, 0), new DateTime(2025, 6, 1)),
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
                <_PnPID>PCI\VEN_10DE&amp;DEV_2800</_PnPID>
              </Dependencies>
              <DetectInstall>
                <_Driver>
                  <HardwareID>PCI\VEN_10DE&amp;DEV_2800</HardwareID>
                  <Version>32.0.1.0</Version>
                  <Date>2026-01-15</Date>
                </_Driver>
              </DetectInstall>
            </Package>
            """;

        string biosPkgXml = $"""
            <Package id="pkg-bios" version="J2CN45WW">
              <Title><Desc>BIOS Update</Desc></Title>
              <ReleaseDate>2026-02-01</ReleaseDate>
              <Reboot type="5" />
              <Files>
                <Installer><File><Name>bios.exe</Name><Size>{payload.Length}</Size><CRC>{payloadSha}</CRC></File></Installer>
              </Files>
              <Dependencies>
                <_Bios><Level>J2CN40WW</Level></_Bios>
              </Dependencies>
              <DetectInstall>
                <_Bios><Level>J2CN45WW</Level></_Bios>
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
            if (url == "https://download.lenovo.com/catalog/99ZZ_win11.xml") return Task.FromResult(OkText(catalogXml));
            if (url == "https://download.lenovo.com/catalog/0000_win11.xml") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (url == "https://download.lenovo.com/p/good.xml") return Task.FromResult(OkText(goodPkgXml));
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
                       "Files":[{"TypeString":"EXE","URL":"https://download.lenovo.com/s/old.exe","Size":"1 MB","SHA256":"CCDD","Date":{"Unix":1767225600000}}]}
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
            var unsignedRes = LenovoUpdateDownloader.VerifyAndInstall(goodPkg, dlPath, payloadSha, (_, _, _) => 0);
            check(!unsignedRes.Started && unsignedRes.Message.Contains("signed", StringComparison.OrdinalIgnoreCase),
                $"LN-22 unsigned file is refused ({unsignedRes.Message})");

            var biosPkg = catRes.Packages.First(p => p.Id == "pkg-bios");
            LenovoUpdateDownloader.VerifySignatureForVerification = _ => (true, "Lenovo", "");
            LenovoUpdateDownloader.OnBatteryForVerification = () => true;
            var biosBatRes = LenovoUpdateDownloader.VerifyAndInstall(biosPkg, dlPath, payloadSha, (_, _, _) => 0);
            check(!biosBatRes.Started && biosBatRes.Message.Contains("power adapter", StringComparison.OrdinalIgnoreCase),
                $"LN-22 BIOS update is refused on battery ({biosBatRes.Message})");

            LenovoUpdateDownloader.OnBatteryForVerification = () => false;
            string biosQuestion = "";
            string launched = null;
            LenovoUpdateDownloader.LaunchForVerification = p => { launched = p; return true; };
            var biosAcRes = LenovoUpdateDownloader.VerifyAndInstall(biosPkg, dlPath, payloadSha, (q, _, _) => { biosQuestion = q; return 0; });
            check(biosAcRes.Started && biosQuestion.Contains("BIOS", StringComparison.OrdinalIgnoreCase) && launched == dlPath,
                "LN-22 BIOS update on power adapter asks its own question and starts via hook");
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
            MachineForVerification = new LenovoMachine("LENOVO", "Fixture", "99ZZ", "J2CN40WW", "2025-01-01"),
            FactsForVerification = facts,
            SourceFactoryForVerification = _ => vantage,
        };
        view.ReloadSettingsForVerification();
        view.StartSearch();
        await view.SearchTaskForVerification;
        check(view.TabCountsForVerification.SequenceEqual(["2", "2", "0"]) && view.RowCountForVerification == 2,
            $"LN-21 LenovoUpdatesView shows its tabs and counts ({string.Join(",", view.TabCountsForVerification)})");
        view.Retire();
    }
}
#endif
