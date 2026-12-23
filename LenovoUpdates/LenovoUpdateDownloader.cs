using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Windows;

namespace FileExplorer;

// LN-22 (docs/LENOVO.md): verified download (.part + streaming SHA-256 + atomic rename) and
// verified install (lock file against writing, re-hash, Authenticode check, BIOS/battery gate, confirm, start).
internal static class LenovoUpdateDownloader
{
    internal static Func<string, bool> LaunchForVerification;
    internal static Func<bool> OnBatteryForVerification;
    internal static Func<string, (bool Valid, string Signer, string Error)> VerifySignatureForVerification;

    internal static string TargetFilePath(LenovoPackage package, string folder)
    {
        string safeTitle = SanitizeFileName(package.Title);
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
                    int read = await src.ReadAsync(buf, cancel).ConfigureAwait(false);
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

    internal static (bool Started, string Message) VerifyAndInstall(
        LenovoPackage package,
        string filePath,
        string expectedSha256,
        Func<string, string, string[], int> confirm)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            return (false, "The downloaded file could not be found.");

        bool onBattery = OnBatteryForVerification != null
            ? OnBatteryForVerification()
            : SystemParameters.PowerLineStatus == PowerLineStatus.Offline;

        if (package.IsBiosOrFirmware && onBattery)
            return (false, "Connect the power adapter before installing a BIOS or firmware update.");

        if (string.IsNullOrWhiteSpace(expectedSha256))
            return (false, "No checksum is available to verify this file.");

        // Keep the file open against writing from the check until it is started.
        using var lockStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        string actualSha = Convert.ToHexString(SHA256.HashData(lockStream));
        if (!actualSha.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            return (false, "The file no longer matches its SHA-256 checksum.");

        var sig = VerifySignatureForVerification != null
            ? VerifySignatureForVerification(filePath)
            : VerifyAuthenticode(filePath);

        if (!sig.Valid)
            return (false, sig.Error);

        string restartNote = package.Reboot switch
        {
            LenovoRebootType.Forced or LenovoRebootType.Bios => "A restart will follow.",
            LenovoRebootType.Requested or LenovoRebootType.Delayed => "A restart may be needed.",
            _ => "No restart is expected.",
        };

        string question;
        string detail;
        if (package.IsBiosOrFirmware)
        {
            question = $"Install BIOS or firmware update: {package.Title}?";
            detail = $"File: {Path.GetFileName(filePath)}\nSigned by: {sig.Signer}\n\n"
                + "Make sure the power adapter stays connected, close other programs, and do not interrupt the update. "
                + restartNote;
        }
        else
        {
            question = $"Start installer: {package.Title}?";
            detail = $"File: {Path.GetFileName(filePath)}\nSigned by: {sig.Signer}\n\n{restartNote}";
        }

        int choice = confirm(question, detail, ["Start installer", "Cancel"]);
        if (choice != 0)
            return (false, "Cancelled.");

        if (LaunchForVerification != null)
        {
            bool ok = LaunchForVerification(filePath);
            return ok ? (true, "Installer started.") : (false, "Installer could not be started.");
        }

        Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        return (true, "Installer started.");
    }

    internal static (bool Valid, string Signer, string Error) VerifyAuthenticode(string filePath)
    {
        int trust = VerifyTrust(filePath);
        if (trust == unchecked((int)0x800B0100))
            return (false, "", "The file is not digitally signed.");

        string signer = "";
        try
        {
#pragma warning disable SYSLIB0057
            var cert = X509Certificate.CreateFromSignedFile(filePath);
#pragma warning restore SYSLIB0057
            signer = Regex.Match(cert.Subject, @"CN=(""[^""]+""|[^,]+)").Groups[1].Value.Trim('"');
        }
        catch (CryptographicException) { }

        if (trust != 0)
            return (false, signer, "The file's digital signature is not valid.");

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

    static int VerifyTrust(string file)
    {
        var fileInfo = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = file };
        IntPtr info = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(fileInfo, info, false);
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(),
                UiChoice = 2,
                RevocationChecks = 0,
                UnionChoice = 1,
                File = info,
                StateAction = 0,
                ProviderFlags = 0x1000 | 0x10,
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data);
        }
        finally
        {
            Marshal.DestroyStructure<TrustFile>(info);
            Marshal.FreeHGlobal(info);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TrustFile { internal uint Size; [MarshalAs(UnmanagedType.LPWStr)] internal string Path; internal IntPtr Handle, Subject; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TrustData
    {
        internal uint Size;
        internal IntPtr Policy, Sip;
        internal uint UiChoice, RevocationChecks, UnionChoice;
        internal IntPtr File;
        internal uint StateAction;
        internal IntPtr State, Url;
        internal uint ProviderFlags, UiContext;
        internal IntPtr Signature;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
