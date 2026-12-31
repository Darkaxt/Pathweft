using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileExplorer;

// DL-05: Remove and delete files: which files on disk are a download's own, and their deletion.
internal sealed partial class DownloadsClient
{
    // #225: files are deleted only after the engine confirms the download stopped, and only files proven to be
    // its own output by the engine's record: listed by this download and by no other, inside its folder, a plain
    // single-link file whose length fits the engine's length for it (exactly, once complete), with the .aria2
    // control file present while unfinished and absent once complete. The check and the deletion use one handle
    // (no-follow, no sharing), so the file checked is the file deleted. Everything else is kept and reported.
    // #1003: of a torrent the service deletes the files, because only the engine can prove which it wrote itself.
    internal async Task<DownloadDeleteResult> RemoveAndDeleteAsync(string gid, bool deleteFiles, CancellationToken cancel = default)
    {
        if (IsJob(gid)) return await RemoveJobAsync(gid, cancel);
        var item = await EngineStatusAsync(gid, cancel);
        if (item == null) return new DownloadDeleteResult(false, [], [], LastError ?? "The download was not found.");
        if (deleteFiles && (item.IsTorrent || !string.IsNullOrEmpty(item.InfoHash))) return await RemoveTorrentAsync(item, cancel);

        bool stoppedNow = false;
        if (item.Status is "active" or "waiting" or "paused")
        {
            try { await RemoveAsync(gid, cancel); }
            catch (InvalidOperationException)
            {
                // It may have failed or finished by itself since it was asked for.
                if ((await EngineStatusAsync(gid, cancel))?.Status is not ("error" or "complete")) throw;
            }
            DownloadItem stopped = null;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                cancel.ThrowIfCancellationRequested();
                var current = await EngineStatusAsync(gid, cancel);
                if (current?.Status is "removed" or "complete" or "error") { stopped = current; break; }
                await Task.Delay(150, cancel);
            }
            if (stopped == null)
                return new DownloadDeleteResult(false, [], [], "Remove was sent but the download did not confirm that it stopped; its files were kept.", Uncertain: true);
            item = stopped;
            stoppedNow = true;
        }

        var deleted = new List<string>();
        var failed = new List<(string Path, string Error)>();
        var kept = new List<(string Path, string Reason)>();
        string err = null;
        if (deleteFiles)
        {
            var owned = await OwnedCandidatesAsync(item, cancel);
            if (owned == null) err = "Files were kept: the download list could not be read completely.";
            else
            {
                cancel.ThrowIfCancellationRequested();
                kept.AddRange(owned.Value.Skipped);
                string dirFinal = FinalDirectoryOrNull(item.Dir);
                foreach (var output in owned.Value.Outputs)
                {
                    if (dirFinal == null) { KeepOutput(kept, output, "the download folder could not be resolved"); continue; }
                    DeleteOutput(dirFinal, owned.Value.OtherIds, output, deleted, kept, failed);
                }
            }
        }

        bool cleared, uncertain = false;
        try { cleared = await RemoveResultAsync(gid, cancel) != null; }
        catch (DownloadUncertainOutcomeException ex) { LastError = ex.Message; cleared = false; uncertain = true; }
        catch (InvalidOperationException ex) { LastError = ex.Message; cleared = false; }
        var parts = new List<string>();
        if (stoppedNow) parts.Add("The download was stopped.");
        if (err != null) parts.Add(err);
        if (kept.Count > 0) parts.Add(KeptText(kept));
        if (failed.Count > 0) parts.Add("Could not delete: " + string.Join("; ", failed.Select(f => $"{Path.GetFileName(f.Path)} ({f.Error})")));
        if (!cleared) parts.Add("Its row " + (uncertain ? "may not have been cleared" : "could not be cleared") + (LastError == null ? "." : ": " + LastError));
        bool clean = cleared && err == null && kept.Count == 0 && failed.Count == 0;
        return new DownloadDeleteResult(cleared, deleted.ToArray(), failed.ToArray(), clean ? null : string.Join(" ", parts),
            kept.ToArray(), uncertain, stoppedNow);
    }

    static string KeptText(IEnumerable<(string Path, string Reason)> kept) => "Kept: " + string.Join("; ", kept.Select(k => $"{Path.GetFileName(k.Path)} ({k.Reason})"));

    // One output of a download: its payload with the engine's length for it, and while unfinished its .aria2
    // control file. Payload and control are checked together and deleted together, or both are kept.
    internal sealed record OwnedOutput(string Payload, long Expected, bool Complete, string Control);

    // The outputs that may be this download's own, and the files left alone with the reason. Never a path another
    // download lists, never outside its folder, never one whose length the engine did not give. Null when the
    // list of downloads could not be read in full.
    async Task<(List<OwnedOutput> Outputs, List<(string Path, string Reason)> Skipped, HashSet<(uint, uint, uint)> OtherIds)?> OwnedCandidatesAsync(DownloadItem item, CancellationToken cancel)
    {
        var outputs = new List<OwnedOutput>();
        var skipped = new List<(string Path, string Reason)>();
        // The same file listed by another download under another spelling (a junction, a mapped path) is found by
        // its volume and file ID, checked again on the deletion handle.
        var otherIds = new HashSet<(uint, uint, uint)>();
        if (item.Files.Length == 0) return (outputs, skipped, otherIds);
        var all = await ListAllPagedAsync(cancel, allowRestart: false);
        if (all == null || !all.Complete) return null;
        var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in all.Items)
        {
            if (other.Gid == item.Gid) continue;
            foreach (string f in other.Files)
            {
                string full = FullOrNull(f);
                if (full == null) continue;
                others.Add(full);
                others.Add(full + ".aria2");
                foreach (string path in new[] { full, full + ".aria2" })
                    if (FileId(path) is { } id) otherIds.Add(id);
            }
        }
        string dir = FullOrNull(item.Dir);
        string baseDir = dir == null ? null : WithSeparator(dir);
        bool complete = item.Status == "complete";
        for (int i = 0; i < item.Files.Length; i++)
        {
            string full = FullOrNull(item.Files[i]);
            if (full == null) { skipped.Add((item.Files[i] ?? "", "its path is not usable")); continue; }
            string control = full + ".aria2";
            // Missing is proven only when the lookup said "not found" on a drive that answers, and its folder is
            // there; a refused or failed lookup is unknown, and the pair is kept and named.
            var payloadState = FileVisibility.Probe(full, out _);
            var controlState = FileVisibility.Probe(control, out _);
            if (payloadState == FileVisibility.OnDisk.Unknown || controlState == FileVisibility.OnDisk.Unknown)
            {
                skipped.Add((full, "it could not be checked"));
                if (controlState != FileVisibility.OnDisk.Missing) skipped.Add((control, "it could not be checked"));
                continue;
            }
            bool hasPayload = payloadState == FileVisibility.OnDisk.Present, hasControl = controlState == FileVisibility.OnDisk.Present;
            if (!hasPayload && !hasControl)
            {
                if (!Directory.Exists(Path.GetDirectoryName(full))) skipped.Add((full, "its folder could not be reached"));
                continue;
            }
            void Skip(string reason)
            {
                if (hasPayload) skipped.Add((full, reason));
                if (hasControl) skipped.Add((control, reason));
            }
            if (baseDir == null || !full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)) { Skip(baseDir == null ? "the download folder is not known" : "outside the download folder"); continue; }
            if (others.Contains(full) || others.Contains(control)) { Skip("another download lists it too"); continue; }
            long expected = item.FileLengths is { } lengths && i < lengths.Length ? lengths[i] : -1;
            if (expected < 0) { Skip("the service did not give its length"); continue; }
            // A finished download has no control file; an unfinished one keeps it next to its payload.
            if (complete && hasControl) { Skip("a finished download should have no control file"); continue; }
            if (!complete && !hasControl) { Skip("an unfinished download should have a control file"); continue; }
            if (!hasPayload) { Skip("its payload is missing"); continue; }
            outputs.Add(new OwnedOutput(full, expected, complete, complete ? null : control));
        }
        return (outputs, skipped, otherIds);
    }

    static void KeepOutput(List<(string Path, string Reason)> kept, OwnedOutput output, string reason)
    {
        kept.Add((output.Payload, reason));
        if (output.Control != null) kept.Add((output.Control, reason));
    }

    // One trailing separator, also for a drive root (a drive root already ends in one).
    internal static string WithSeparator(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    // Volume and file ID of an existing file, links followed; null when it cannot be opened.
    static (uint Volume, uint High, uint Low)? FileId(string path)
    {
        using SafeFileHandle handle = CreateFile(path, 0x80u, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
        return (info.Volume, info.IndexHigh, info.IndexLow);
    }

    internal static string FullOrNull(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    // The download folder as the file system resolves it (links followed), with a trailing separator.
    internal static string FinalDirectoryOrNull(string dir)
    {
        string full = FullOrNull(dir);
        if (full == null) return null;
        using SafeFileHandle handle = CreateFile(full, 0x80u, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        string final = FinalPath(handle);
        return final == null ? null : WithSeparator(final);
    }

    static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (n == 0) return null;
        if (n >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)n + 1);
            n = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (n == 0 || n >= buffer.Capacity) return null;
        }
        return buffer.ToString();
    }

    // Opens payload and control without following their own links and without sharing, checks both (plain
    // single-link files, resolved inside the download folder, control beside its payload, payload length equal
    // to the engine's once complete or within it while unfinished), then deletes both through those handles.
    // Anything not proven is kept and named; an open or delete failure is reported and the rest kept.
    static void DeleteOutput(string dirFinal, HashSet<(uint, uint, uint)> otherIds, OwnedOutput output, List<string> deleted, List<(string Path, string Reason)> kept, List<(string Path, string Error)> failed)
    {
        SafeFileHandle payload = null, control = null;
        try
        {
            payload = OpenForDelete(output.Payload);
            if (payload.IsInvalid)
            {
                failed.Add((output.Payload, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
                if (output.Control != null) kept.Add((output.Control, "kept with its payload"));
                return;
            }
            if (output.Control != null)
            {
                control = OpenForDelete(output.Control);
                if (control.IsInvalid)
                {
                    failed.Add((output.Control, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
                    kept.Add((output.Payload, "kept with its control file"));
                    return;
                }
            }
            string reason = CheckOwned(payload, dirFinal, otherIds, out string payloadFinal, out long length);
            if (reason == null && !(output.Complete ? length == output.Expected : length <= output.Expected))
                reason = "its size does not match the download";
            if (reason == null && control != null)
            {
                reason = CheckOwned(control, dirFinal, otherIds, out string controlFinal, out _);
                if (reason == null && !string.Equals(controlFinal, payloadFinal + ".aria2", StringComparison.OrdinalIgnoreCase))
                    reason = "its control file is not beside it";
            }
            if (reason != null) { KeepOutput(kept, output, reason); return; }
            bool disposition = true;
            if (!SetFileInformationByHandle(payload, 4, ref disposition, 1))
            {
                failed.Add((output.Payload, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
                if (output.Control != null) kept.Add((output.Control, "kept with its payload"));
                return;
            }
            deleted.Add(output.Payload);
            if (control != null)
            {
                if (SetFileInformationByHandle(control, 4, ref disposition, 1)) deleted.Add(output.Control);
                else failed.Add((output.Control, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
            }
        }
        finally
        {
            control?.Dispose();
            payload?.Dispose();
        }
    }

    // DELETE | FILE_READ_ATTRIBUTES, no sharing, open existing, open the link itself, backup semantics.
    static SafeFileHandle OpenForDelete(string path) => CreateFile(path, 0x10000u | 0x80u, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);

    // Null when the handle is a plain single-link file resolved inside the folder; else why it is kept.
    static string CheckOwned(SafeFileHandle handle, string dirFinal, HashSet<(uint, uint, uint)> otherIds, out string final, out long length)
    {
        final = null; length = 0;
        if (!GetFileInformationByHandle(handle, out var info)) return "its details could not be read";
        length = ((long)info.HighSize << 32) | info.LowSize;
        if ((info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.Links != 1)
            return "it is a link or a folder";
        if (otherIds.Contains((info.Volume, info.IndexHigh, info.IndexLow))) return "another download lists it too";
        final = FinalPath(handle);
        if (final == null || !final.StartsWith(dirFinal, StringComparison.OrdinalIgnoreCase)) return "it resolves outside the download folder";
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation { public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, HighSize, LowSize, Links, IndexHigh, IndexLow; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFileInformationByHandle(SafeFileHandle handle, int information, [MarshalAs(UnmanagedType.U1)] ref bool disposition, uint size);
}
