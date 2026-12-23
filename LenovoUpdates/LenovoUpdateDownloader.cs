using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;

namespace FileExplorer;

// LN-22 (docs/LENOVO.md): verified download (.part + streaming SHA-256 + atomic rename) and
// verified install (lock file against writing, re-hash, Authenticode check, BIOS/battery gate, confirm, start).
internal static class LenovoUpdateDownloader
{
    const int NotSigned = unchecked((int)0x800B0100), NoSignatureFormat = unchecked((int)0x800B0003);
#if DEBUG
    internal static Func<string, bool> LaunchForVerification;
    internal static Func<bool> OnBatteryForVerification;
    internal static Func<string, (bool Valid, string Signer, string Error)> VerifySignatureForVerification;
#endif

    internal static string TargetFilePath(LenovoPackage package, string folder)
    {
        string safeTitle = SanitizeFileName(package.Title.Length > 80 ? package.Title[..80] : package.Title);
        string safeName = SanitizeFileName(package.FileName);
        return Path.Combine(folder, $"{safeTitle} - {safeName}");
    }

    internal static async Task<(string FilePath, string VerifiedSha256)> DownloadAsync(
        LenovoPackage package,
        string folder,
        IProgress<(long Received, long Total)> progress,
        CancellationToken cancel,
        HttpMessageHandler handler = null)
    {
        if (!LenovoUpdateHttp.IsAllowedUrl(package.FileUrl, out _))
            throw new InvalidOperationException("Download address is not on lenovo.com over HTTPS.");

        using var client = LenovoUpdateHttp.CreateClient(handler);

        string expectedSha = package.FileSha256?.Trim() ?? "";
        if (expectedSha.Length == 0)
        {
            expectedSha = await TryFetchExternalSha256Async(client, package.FileUrl, cancel).ConfigureAwait(false);
            if (string.IsNullOrEmpty(expectedSha))
                throw new InvalidOperationException("This package has no checksum and cannot be downloaded automatically.");
        }

        Directory.CreateDirectory(folder);
        string finalPath = TargetFilePath(package, folder);
        string partPath = finalPath + ".part";

        try
        {
            using var resp = await LenovoUpdateHttp.SendGetAsync(client, package.FileUrl, cancel).ConfigureAwait(false);
            long total = resp.Content.Headers.ContentLength ?? package.FileSizeBytes;
            long received = 0;

            string actualSha;
            await using (var src = await resp.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
            await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buf = new byte[81920];
                while (true)
                {
                    int read = await LenovoUpdateHttp.ReadAsync(src, buf, cancel).ConfigureAwait(false);
                    if (read == 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, read), cancel).ConfigureAwait(false);
                    hasher.AppendData(buf, 0, read);
                    received += read;
                    progress?.Report((received, total));
                }
                actualSha = Convert.ToHexString(hasher.GetHashAndReset());
            }

            if (!actualSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                // Also try Lenovo's .sha256 sidecar if the catalogue hash differed.
                string sidecar = await TryFetchExternalSha256Async(client, package.FileUrl, cancel).ConfigureAwait(false);
                if (string.IsNullOrEmpty(sidecar) || !actualSha.Equals(sidecar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded file did not match its SHA-256 checksum.");
                expectedSha = sidecar;
            }

            File.Move(partPath, finalPath, overwrite: true);
            return (finalPath, expectedSha);
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    /// LN-22: the hash and the signature are checked off the window's thread (a package can be a gigabyte), and the file stays
    /// open against writing, renaming and deleting from that check until the installer has it.
    internal static async Task<(bool Started, string Message)> VerifyAndInstallAsync(
        LenovoPackage package,
        string filePath,
        string expectedSha256,
        Func<string, string, string[], int> confirm)
    {
        const string onBattery = "Connect the power adapter before installing a BIOS or firmware update.";
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            return (false, "The downloaded file could not be found.");
        if (package.IsBiosOrFirmware && !OnAdapter()) return (false, onBattery);
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return (false, "No checksum is available to verify this file.");

        FileStream held = null;
        try
        {
            held = await Task.Run(() => new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read));
            string actualSha = await Task.Run(() => Convert.ToHexString(SHA256.HashData(held)));
            if (!actualSha.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, "The file no longer matches its SHA-256 checksum.");
            var sig = await Task.Run(() => Signature(filePath));
            if (!sig.Valid) return (false, sig.Error);

            string restart = package.Reboot switch
            {
                LenovoRebootType.Forced or LenovoRebootType.Bios => "The PC restarts afterwards.",
                LenovoRebootType.Requested or LenovoRebootType.Delayed => "It may ask for a restart.",
                // The support site does not say whether a restart follows.
                _ => package.State == LenovoPackageState.None ? "Lenovo does not say whether a restart follows." : "No restart is expected.",
            };
            string detail = $"File: {Path.GetFileName(filePath)}\nSigned by: {sig.Signer}\n\n";
            int choice = package.IsBiosOrFirmware
                ? confirm($"Install this BIOS or firmware update: {package.Title}?", detail
                    + "Keep the power adapter connected, close every other program and do not interrupt it. " + restart, ["Start installer", "Cancel"])
                : confirm($"Start the installer: {package.Title}?", detail + restart, ["Start installer", "Cancel"]);
            if (choice != 0) return (false, "Cancelled.");
            // The adapter may have been unplugged while the question was open.
            if (package.IsBiosOrFirmware && !OnAdapter()) return (false, onBattery);
#if DEBUG
            if (LaunchForVerification != null)
                return LaunchForVerification(filePath) ? (true, "Installer started.") : (false, "The installer could not be started.");
#endif
            using var started = Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
            return (true, "Installer started.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (false, ex.Message);
        }
        finally { held?.Dispose(); }
    }

    /// A firmware update needs the adapter seen as connected; an unknown power state is not good enough on a PC with a battery.
    static bool OnAdapter()
    {
#if DEBUG
        if (OnBatteryForVerification != null) return !OnBatteryForVerification();
#endif
        return SystemParameters.PowerLineStatus == PowerLineStatus.Online;
    }

    internal static (bool Valid, string Signer, string Error) Signature(string filePath)
    {
#if DEBUG
        if (VerifySignatureForVerification != null) return VerifySignatureForVerification(filePath);
#endif
        int trust = MaintenanceApps.Verify(filePath);
        if (trust is NotSigned or NoSignatureFormat)
            return (false, "", "The file is not digitally signed, so Pathweft does not start it.");
        if (trust != 0)
            return (false, "", "The file's digital signature is not valid, so Pathweft does not start it.");
        string signer = MaintenanceApps.Signer(filePath);
        return (true, signer.Length > 0 ? signer : "a trusted publisher", "");
    }

    static async Task<string> TryFetchExternalSha256Async(HttpClient client, string fileUrl, CancellationToken cancel)
    {
        try
        {
            string text = await LenovoUpdateHttp.GetStringCappedAsync(client, fileUrl + ".sha256", cancel, maxBytes: 4096).ConfigureAwait(false);
            string token = text.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return token.Length == 64 && token.All(Uri.IsHexDigit) ? token : null;
        }
        catch (LenovoCatalogException)
        {
            return null;
        }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "package";
        string invalid = Regex.Escape(new string(Path.GetInvalidFileNameChars()));
        return Regex.Replace(name.Trim(), $@"([{invalid}]*\.+$)|([{invalid}]+)", "_");
    }
}
