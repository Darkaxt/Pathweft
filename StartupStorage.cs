using System.IO;
using System.Runtime.InteropServices;

namespace FileExplorer;

// PC-06, PC-07, PC-08: portable drive-root normalization, verified first-run data drive selection,
// and startup storage recovery with Retry, default-settings recovery for damaged files, and hidden-start wait.
internal readonly record struct DataDriveCandidate(string Name, DriveType DriveType, bool IsReady);

internal enum StartupRecoveryChoice { Retry, UseDefaults, Cancel }

internal sealed class DamagedSettingsException(string filePath, string message) : IOException(message)
{
    internal string FilePath { get; } = filePath;
}

static class StartupStorage
{
    const uint MbRetryCancel = 0x00000005;
    const uint MbYesNoCancel = 0x00000003;
    const uint MbOk = 0x00000000;
    const uint MbIconError = 0x00000010;
    const int IdRetry = 4;
    const int IdYes = 6;
    const int IdNo = 7;
    internal const int HiddenRetryMaxAttempts = 30; // 30 * 2s = 60s for slow-waking drives at sign-in
    internal const int HiddenRetryDelayMs = 2000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    // PC-08: preserve drive roots ("E:\") while trimming trailing separators on subfolders ("E:\App").
    internal static string NormalizePortableDir(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            throw new IOException("Portable base directory is empty.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
    }

    internal static string ResolvePortableDataDir(string baseDirectory)
        => Path.GetFullPath(Path.Combine(NormalizePortableDir(baseDirectory), "Data"));

    // PC-07: validate location.txt before using it; an empty or relative pointer is an error, not a crash.
    internal static string ReadLocationPointer(string locationFile, string fallbackDir)
    {
        if (!File.Exists(locationFile)) return fallbackDir;
        string text = File.ReadAllText(locationFile).Trim();
        if (string.IsNullOrWhiteSpace(text) || !Path.IsPathFullyQualified(text))
            throw new IOException("Pathweft's location.txt is empty or does not name an absolute folder.");
        return Path.GetFullPath(text);
    }

    // PC-07: detect clearly damaged settings.txt (NUL bytes or non-empty file with no key=value lines)
    // so startup offers Retry or Start with default settings (keeping the damaged file aside).
    internal static string[] ReadSettingsLines(string filePath)
    {
        if (!File.Exists(filePath)) return [];
        string[] lines = File.ReadAllLines(filePath);
        bool hasNonEmpty = false, hasPair = false;
        foreach (string line in lines)
        {
            if (line.IndexOf('\0') >= 0)
                throw new DamagedSettingsException(filePath, "Pathweft's settings.txt is damaged and cannot be read.");
            if (string.IsNullOrWhiteSpace(line)) continue;
            hasNonEmpty = true;
            if (line.IndexOf('=') > 0) hasPair = true;
        }
        if (hasNonEmpty && !hasPair)
            throw new DamagedSettingsException(filePath, "Pathweft's settings.txt is damaged and cannot be read.");
        return lines;
    }

    internal static bool IsAllowedBulkRoot(string root, string systemRoot, string systemFallback)
        => !(Path.GetPathRoot(root).Equals(systemRoot, StringComparison.OrdinalIgnoreCase)
             && !root.TrimEnd('\\').Equals(systemFallback.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    // PC-06: try provisioning each eligible data drive before writing data-root.txt.
    // An existing data-root.txt is never changed silently. A user-picked folder is validated with the same rule.
    internal static string SelectAndProvisionBulk(
        string settingsDir,
        string systemRoot,
        string systemFallback,
        string userSid,
        IEnumerable<DataDriveCandidate> drives,
        Func<string, bool> tryProvision,
        Func<string> chooseFolder = null,
        string legacyPath = null,
        Action<string> notifyRejectedFolder = null)
    {
        string choice = Path.Combine(settingsDir, "data-root.txt");
        if (File.Exists(choice))
        {
            string root = File.ReadAllText(choice).Trim();
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
                throw new IOException("Pathweft's data-root.txt must name an absolute folder on a data drive.");
            root = Path.GetFullPath(root);
            if (!IsAllowedBulkRoot(root, systemRoot, systemFallback))
                throw new IOException("Pathweft bulk storage must use a data drive, not the Windows system drive. Set data-root.txt in the settings folder.");
            if (!Directory.Exists(Path.GetPathRoot(root)))
                throw new IOException("Pathweft's data drive is unavailable: " + Path.GetPathRoot(root));
            if (!tryProvision(root))
                throw new IOException("Pathweft's data folder could not be prepared: " + root);
            return root;
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(legacyPath) && Directory.Exists(legacyPath))
            candidates.Add(legacyPath);

        bool anyNonSystem = false;
        foreach (var drive in drives.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (drive.DriveType == DriveType.Fixed && drive.IsReady
                && !drive.Name.Equals(systemRoot, StringComparison.OrdinalIgnoreCase))
            {
                anyNonSystem = true;
                candidates.Add(Path.Combine(drive.Name, "AppData", "Pathweft", userSid));
            }
        }
        if (!anyNonSystem)
            candidates.Add(systemFallback);

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!tryProvision(candidate)) continue;
            try { Directory.CreateDirectory(settingsDir); File.WriteAllText(choice, candidate); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return candidate;
        }

        if (chooseFolder != null)
        {
            notifyRejectedFolder ??= msg => MessageBoxW(0, msg, "Pathweft", MbOk | MbIconError);
            while (true)
            {
                string picked = chooseFolder();
                if (string.IsNullOrWhiteSpace(picked)) break;
                if (!Path.IsPathFullyQualified(picked))
                {
                    notifyRejectedFolder("Choose an absolute folder on a data drive.");
                    continue;
                }
                picked = Path.GetFullPath(picked);
                if (anyNonSystem && !IsAllowedBulkRoot(picked, systemRoot, systemFallback))
                {
                    notifyRejectedFolder("Pathweft bulk storage must use a data drive, not the Windows system drive. Choose another folder.");
                    continue;
                }
                if (!tryProvision(picked))
                {
                    notifyRejectedFolder("Pathweft could not create folders in " + picked + ". Choose another folder.");
                    continue;
                }
                try { Directory.CreateDirectory(settingsDir); File.WriteAllText(choice, picked); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                return picked;
            }
        }

        throw new IOException("No writable data drive is available for Pathweft's storage.");
    }

    internal static bool TryProvisionTemp(string bulkRoot)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(bulkRoot, "Temp"));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // PC-07: run profile resolution, settings load and bulk storage preparation inside one retryable handler.
    // Hidden starts retry every 2s for up to 60s (slow-waking drives at sign-in) before showing the same prompt.
    // Damaged settings.txt offers "Start with default settings" (keeping the damaged file aside under .bad..bad5).
    internal static bool Initialize(
        bool hidden,
        Func<string, bool, StartupRecoveryChoice> askRecovery = null,
        Func<string> chooseFolder = null,
        Action<int> waitMs = null,
        Action loadAndPrepare = null)
    {
        askRecovery ??= ShowRecoveryDialog;
        chooseFolder ??= hidden ? null : PickDataFolder;
        waitMs ??= Thread.Sleep;
        loadAndPrepare ??= () =>
        {
            Settings.ResetCachedDir();
            DataFolder.ResetCachedBulk();
            Settings.Load();
            if (Settings.Profile == null)
            {
                string bulk = DataFolder.ResolveAndProvision(chooseFolder);
                string runtimeTemp = Directory.CreateDirectory(Path.Combine(bulk, "Temp")).FullName;
                Environment.SetEnvironmentVariable("TEMP", runtimeTemp);
                Environment.SetEnvironmentVariable("TMP", runtimeTemp);
            }
        };

        int hiddenAttempts = 0;
        while (true)
        {
            try
            {
                loadAndPrepare();
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (hidden && error is not DamagedSettingsException && hiddenAttempts < HiddenRetryMaxAttempts)
                {
                    hiddenAttempts++;
                    waitMs(HiddenRetryDelayMs);
                    continue;
                }
                bool isDamaged = error is DamagedSettingsException;
                string hint = isDamaged
                    ? "You can retry, or start with default settings (the damaged file will be kept aside)."
                    : "Reconnect the drive, close any program holding the file, or check location.txt / data-root.txt.";
                var choice = askRecovery(error.Message + "\n\n" + hint, isDamaged);
                if (choice == StartupRecoveryChoice.Cancel) return false;
                if (choice == StartupRecoveryChoice.UseDefaults && error is DamagedSettingsException damaged)
                {
                    if (JsonDocumentStore<object>.TryBackupDamaged(damaged.FilePath) != null)
                    {
                        try { File.Delete(damaged.FilePath); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
            }
        }
    }

    static StartupRecoveryChoice ShowRecoveryDialog(string message, bool canUseDefaults)
    {
        if (canUseDefaults)
        {
            int res = MessageBoxW(0, message + "\n\nYes = Retry\nNo = Start with default settings\nCancel = Exit", "Pathweft", MbYesNoCancel | MbIconError);
            return res == IdYes ? StartupRecoveryChoice.Retry : res == IdNo ? StartupRecoveryChoice.UseDefaults : StartupRecoveryChoice.Cancel;
        }
        return MessageBoxW(0, message, "Pathweft", MbRetryCancel | MbIconError) == IdRetry
            ? StartupRecoveryChoice.Retry
            : StartupRecoveryChoice.Cancel;
    }

    static string PickDataFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder for Pathweft data" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
