using System.IO;

namespace FileExplorer;

// PC-01: safe member-by-member remote copy/move engine.
// Every member has its own state; a source file is deleted only after its copy is verified whole (size),
// and a source folder is deleted only when a fresh listing right before removal is empty (never recursive).
internal static class RemoteMoveEngine
{
    internal enum MemberState { Pending, Moved, Skipped, Failed, NotSeen, CaseClash }

    internal sealed class Member
    {
        internal string Source { get; init; }
        internal string Relative { get; init; }
        internal bool IsDir { get; init; }
        internal long Size { get; set; }
        internal string Top { get; init; }
        internal MemberState State { get; set; } = MemberState.Pending;
        internal string Reason { get; set; }
    }

    internal sealed class RunResult
    {
        internal List<Member> Members { get; } = new();
        internal List<string> Errors { get; } = new();
        internal int CopiedFiles { get; set; }
        internal int SkippedFiles { get; set; }
        internal int StayedCount => Members.Count(m => m.State is MemberState.Skipped or MemberState.Failed or MemberState.NotSeen or MemberState.CaseClash);
    }

    internal static RunResult Execute(
        IReadOnlyList<string> sources,
        string destination,
        bool isMove,
        Func<RemoteAddress, IRemoteFileSystem> getClient,
        Func<IReadOnlyList<string>, bool, bool?> resolveClashes,
        CancellationToken token,
        Action<Member, long> onFileProgress = null,
        Action<Member> onFileDone = null,
        Action<int, long> onPlanReady = null,
        Action<string> deleteLocalFile = null,
        Action<string> deleteLocalEmptyDir = null)
    {
        var result = new RunResult();
        bool destRemote = RemoteAddress.TryParse(destination, out var destAt);
        var destFs = destRemote ? getClient(destAt) : null;
        deleteLocalFile ??= p => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        deleteLocalEmptyDir ??= p => Directory.Delete(p, recursive: false);

        // 1. Build plan without IgnoreInaccessible so unreadable folders/files are recorded as NotSeen/Failed.
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (RemoteAddress.TryParse(source, out var at))
            {
                var fs = getClient(at);
                string top = RemotePath.Name(at.Path);
                try
                {
                    var parent = fs.List(RemotePath.Parent(at.Path), token).GetAwaiter().GetResult().FirstOrDefault(i => i.Name == top);
                    if (parent == null)
                    {
                        var m = new Member { Source = source, Relative = top, IsDir = false, Size = 0, Top = top, State = MemberState.NotSeen, Reason = "no longer on the server" };
                        result.Members.Add(m);
                        result.Errors.Add($"{top}: no longer on the server.");
                        continue;
                    }
                    result.Members.Add(new Member { Source = source, Relative = top, IsDir = parent.IsDir, Size = Math.Max(0, parent.Size), Top = top });
                    if (parent.IsDir) WalkRemote(fs, at, at.Path, top, top);
                }
                catch (Exception ex) when (IsTransferError(ex))
                {
                    result.Members.Add(new Member { Source = source, Relative = top, IsDir = true, Size = 0, Top = top, State = MemberState.NotSeen, Reason = ex.Message });
                    result.Errors.Add($"{top}: could not list ({ex.Message})");
                }
            }
            else if (Directory.Exists(source))
            {
                string top = Path.GetFileName(source.TrimEnd('\\'));
                result.Members.Add(new Member { Source = source, Relative = top, IsDir = true, Size = 0, Top = top });
                WalkLocal(source, top, top);
            }
            else if (File.Exists(source))
            {
                string top = Path.GetFileName(source);
                try
                {
                    long len = new FileInfo(source).Length;
                    result.Members.Add(new Member { Source = source, Relative = top, IsDir = false, Size = len, Top = top });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Members.Add(new Member { Source = source, Relative = top, IsDir = false, Size = 0, Top = top, State = MemberState.Failed, Reason = ex.Message });
                    result.Errors.Add($"{top}: {ex.Message}");
                }
            }
            else
            {
                result.Errors.Add($"{source} no longer exists.");
            }
        }

        void WalkRemote(IRemoteFileSystem fs, RemoteAddress root, string folder, string relative, string top)
        {
            IReadOnlyList<RemoteItem> items;
            try { items = fs.List(folder, token).GetAwaiter().GetResult(); }
            catch (Exception ex) when (IsTransferError(ex))
            {
                var dirMember = result.Members.LastOrDefault(m => m.Relative == relative && m.IsDir);
                if (dirMember != null) { dirMember.State = MemberState.NotSeen; dirMember.Reason = ex.Message; }
                result.Errors.Add($"{relative}: could not list ({ex.Message})");
                return;
            }
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                string rel = relative + "/" + item.Name;
                result.Members.Add(new Member { Source = RemoteConnections.Resolve(root).Address(item.Path), Relative = rel, IsDir = item.IsDir, Size = Math.Max(0, item.Size), Top = top });
                if (item.IsDir) WalkRemote(fs, root, item.Path, rel, top);
            }
        }

        void WalkLocal(string folder, string relative, string top)
        {
            string[] entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var dirMember = result.Members.LastOrDefault(m => m.Relative == relative && m.IsDir);
                if (dirMember != null) { dirMember.State = MemberState.NotSeen; dirMember.Reason = ex.Message; }
                result.Errors.Add($"{relative}: could not list ({ex.Message})");
                return;
            }
            foreach (var path in entries)
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(path);
                string rel = relative + "/" + name;
                bool dir = Directory.Exists(path);
                if (dir)
                {
                    result.Members.Add(new Member { Source = path, Relative = rel, IsDir = true, Size = 0, Top = top });
                    WalkLocal(path, rel, top);
                }
                else
                {
                    try
                    {
                        long len = new FileInfo(path).Length;
                        result.Members.Add(new Member { Source = path, Relative = rel, IsDir = false, Size = len, Top = top });
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        result.Members.Add(new Member { Source = path, Relative = rel, IsDir = false, Size = 0, Top = top, State = MemberState.Failed, Reason = ex.Message });
                        result.Errors.Add($"{rel}: {ex.Message}");
                    }
                }
            }
        }

        // 2. Detect case-only clashes (including inside folders) when destination is not confirmed case-sensitive.
        bool destCaseSensitive = destRemote || FolderCaseSensitivity.IsCaseSensitive(destination) == true;
        if (!destCaseSensitive)
        {
            foreach (var group in result.Members.GroupBy(m => m.Relative, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                foreach (var m in group)
                {
                    if (m.State == MemberState.Pending)
                    {
                        m.State = MemberState.CaseClash;
                        m.Reason = "name differs only in case from another item";
                        result.SkippedFiles++;
                        result.Errors.Add($"{m.Relative}: skipped (name differs only in case on destination)");
                    }
                }
            }
        }

        onPlanReady?.Invoke(result.Members.Count(m => !m.IsDir), result.Members.Where(m => !m.IsDir).Sum(m => m.Size));

        // 3. Top-level existing clash prompt.
        var tops = result.Members.Select(p => p.Top).Distinct(StringComparer.Ordinal).ToList();
        var existing = destRemote
            ? destFs.List(destAt.Path, token).GetAwaiter().GetResult().Select(i => i.Name).ToHashSet(StringComparer.Ordinal)
            : tops.Where(t => Path.Exists(Path.Combine(destination, t))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clashes = tops.Where(existing.Contains).ToList();
        bool replace = false;
        if (clashes.Count > 0)
        {
            bool? answer = resolveClashes(clashes, destRemote);
            if (answer == null) return result; // cancelled
            replace = answer.Value;
        }

        // Cache remote destination folder listings for existence checks before upload.
        var remoteExistingCache = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        bool RemoteTargetExists(string remoteTarget)
        {
            string parent = RemotePath.Parent(remoteTarget);
            string name = RemotePath.Name(remoteTarget);
            if (!remoteExistingCache.TryGetValue(parent, out var set))
            {
                try { set = destFs.List(parent, token).GetAwaiter().GetResult().Select(i => i.Name).ToHashSet(StringComparer.Ordinal); }
                catch (Exception ex) when (IsTransferError(ex)) { set = new(StringComparer.Ordinal); }
                remoteExistingCache[parent] = set;
            }
            return set.Contains(name);
        }

        // 4. Transfer each pending member and verify arrival whole before marking Moved.
        foreach (var item in result.Members)
        {
            token.ThrowIfCancellationRequested();
            if (item.State != MemberState.Pending) continue;
            var progress = new Progress<long>(done => onFileProgress?.Invoke(item, done));
            try
            {
                if (destRemote)
                {
                    string target = RemotePath.Combine(destAt.Path, item.Relative);
                    if (item.IsDir)
                    {
                        try { destFs.CreateFolder(target, token).GetAwaiter().GetResult(); }
                        catch (IOException) { }
                        item.State = MemberState.Moved;
                        continue;
                    }
                    if (!replace && RemoteTargetExists(target))
                    {
                        item.State = MemberState.Skipped;
                        item.Reason = "already exists on server";
                        result.SkippedFiles++;
                        continue;
                    }
                    string local = item.Source;
                    if (RemoteAddress.TryParse(item.Source, out var from))
                    {
                        local = RemoteTempCopies.Fetch(getClient(from), new RemoteItem(RemotePath.Name(from.Path), from.Path, false, item.Size, default), null, token).GetAwaiter().GetResult();
                    }
                    else
                    {
                        // Verify local file is readable before uploading.
                        using var probe = File.OpenRead(local);
                        item.Size = probe.Length;
                    }
                    destFs.Upload(local, target, replace, progress, token).GetAwaiter().GetResult();
                    // Verify arrived whole on server (fresh listing of parent, exact name and size).
                    string parent = RemotePath.Parent(target);
                    string name = RemotePath.Name(target);
                    var arrived = destFs.List(parent, token).GetAwaiter().GetResult().FirstOrDefault(i => i.Name == name && !i.IsDir);
                    if (arrived == null || arrived.Size != item.Size)
                        throw new IOException("Uploaded file could not be verified whole on the server.");
                    remoteExistingCache.Remove(parent);
                    item.State = MemberState.Moved;
                    result.CopiedFiles++;
                }
                else
                {
                    string target = Path.Combine(destination, item.Relative.Replace('/', '\\'));
                    if (item.IsDir)
                    {
                        Directory.CreateDirectory(target);
                        item.State = MemberState.Moved;
                        continue;
                    }
                    if (File.Exists(target) && !replace)
                    {
                        item.State = MemberState.Skipped;
                        item.Reason = "already exists";
                        result.SkippedFiles++;
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    RemoteAddress.TryParse(item.Source, out var from);
                    getClient(from).Download(from.Path, target, progress, token).GetAwaiter().GetResult();
                    // Verify arrived whole on local disk.
                    if (!File.Exists(target) || new FileInfo(target).Length != item.Size)
                        throw new IOException("Downloaded file size does not match source.");
                    item.State = MemberState.Moved;
                    result.CopiedFiles++;
                }
            }
            catch (Exception ex) when (IsTransferError(ex))
            {
                item.State = MemberState.Failed;
                item.Reason = ex.Message;
                result.Errors.Add($"{item.Relative}: {ex.Message}");
            }
            finally
            {
                onFileDone?.Invoke(item);
            }
        }

        // 5. If moving: delete each verified source file individually, then remove empty folders bottom-up.
        if (isMove && !token.IsCancellationRequested)
        {
            foreach (var item in result.Members.Where(m => !m.IsDir && m.State == MemberState.Moved))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (RemoteAddress.TryParse(item.Source, out var at))
                        getClient(at).Delete(at.Path, isDir: false, recursive: false, token).GetAwaiter().GetResult();
                    else if (File.Exists(item.Source))
                        deleteLocalFile(item.Source);
                }
                catch (Exception ex) when (IsTransferError(ex))
                {
                    result.Errors.Add($"{item.Relative} arrived, but the source could not be removed: {ex.Message}");
                }
            }

            // Bottom-up folder removal: only if the folder itself succeeded, no descendant stayed, and a fresh listing is empty.
            var dirs = result.Members.Where(m => m.IsDir && m.State == MemberState.Moved)
                .OrderByDescending(m => m.Relative.Count(c => c == '/'))
                .ToList();
            foreach (var dir in dirs)
            {
                token.ThrowIfCancellationRequested();
                string prefix = dir.Relative + "/";
                if (result.Members.Any(m => m.Relative.StartsWith(prefix, StringComparison.Ordinal) && m.State != MemberState.Moved))
                    continue;
                try
                {
                    if (RemoteAddress.TryParse(dir.Source, out var at))
                    {
                        var fresh = getClient(at).List(at.Path, token).GetAwaiter().GetResult();
                        if (fresh.Count > 0)
                        {
                            result.Errors.Add($"{dir.Relative}: kept because {fresh.Count:N0} item(s) remain in it.");
                            continue;
                        }
                        getClient(at).Delete(at.Path, isDir: true, recursive: false, token).GetAwaiter().GetResult();
                    }
                    else if (Directory.Exists(dir.Source))
                    {
                        int remaining = Directory.EnumerateFileSystemEntries(dir.Source).Count();
                        if (remaining > 0)
                        {
                            result.Errors.Add($"{dir.Relative}: kept because {remaining:N0} item(s) remain in it.");
                            continue;
                        }
                        deleteLocalEmptyDir(dir.Source);
                    }
                }
                catch (Exception ex) when (IsTransferError(ex))
                {
                    result.Errors.Add($"{dir.Relative}: folder kept ({ex.Message})");
                }
            }
        }

        return result;
    }

    static bool IsTransferError(Exception ex)
        => ex is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or Renci.SshNet.Common.SshException;
}
