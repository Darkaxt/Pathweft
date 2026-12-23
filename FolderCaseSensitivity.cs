using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileExplorer;

// PC-02, PC-05: queries NTFS per-directory case sensitivity via NtQueryInformationFile(FileCaseSensitiveInformation = 71).
// Returns true (case-sensitive), false (case-insensitive), or null (unknown / query failed).
internal static class FolderCaseSensitivity
{
    const int FileCaseSensitiveInformation = 71;
    const uint FileCsFlagCaseSensitiveDir = 1;
    const uint FileFlagBackupSemantics = 0x02000000;
    const uint FileReadAttributes = 0x0080;
    const uint FileShareAll = 7;
    const uint OpenExisting = 3;

    // Optional hook for verification with fake/virtual folders.
    internal static Func<string, bool?> OverrideForTests;

    internal static bool? IsCaseSensitive(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath)) return null;
        if (OverrideForTests != null) return OverrideForTests(directoryPath);
        try
        {
            string full = Path.GetFullPath(directoryPath);
            string winPath = full.StartsWith(@"\\?\") ? full : full.StartsWith(@"\\") ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
            using var handle = CreateFileW(winPath, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid) return null;
            int status = NtQueryInformationFile(handle, out _, out uint flags, sizeof(uint), FileCaseSensitiveInformation);
            if (status == 0) return (flags & FileCsFlagCaseSensitiveDir) != 0;
            // STATUS_INVALID_INFO_CLASS (0xC0000003) or STATUS_NOT_SUPPORTED (0xC00000BB) on FAT/exFAT/network: unknown.
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoStatusBlock { public nint Status; public nuint Information; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationFile(SafeFileHandle handle, out IoStatusBlock iosb, out uint flags, uint length, int infoClass);
}
