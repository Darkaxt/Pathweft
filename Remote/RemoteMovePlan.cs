using System.IO;

namespace FileExplorer;

// PC-01: safe member-by-member remote copy/move engine.
// Every member has its own state; a source file is deleted only after its copy is verified whole (size)
// and the source itself has not changed; a source folder is deleted only when a fresh listing is empty.
internal static class RemoteMoveEngine
{
    internal enum MemberState { Pending, Moved, Skipped, Failed, NotSeen, CaseClash }

    internal sealed class Member
    {
        internal string Source { get; init; }
        internal string Relative { get; init; }
        internal bool IsDir { get; init; }
        internal long Size { get; set; } // -1 when server does not report a size
        internal DateTime Modified { get; set; }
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

    sealed class Context
    {
        internal required IReadOnlyList<string> Sources { get; init; }
        internal required string Destination { get; init; }
        internal required bool IsMove { get; init; }
        internal required bool DestRemote { get; init; }
        internal RemoteAddress DestAt { get; init; }
        internal IRemoteFileSystem DestFs { get; init; }
        internal required Func<RemoteAddress, IRemoteFileSystem> GetClient { get; init; }
        internal required Func<IReadOnlyList<string>, bool, bool?> ResolveClashes { get; init; }
        internal required CancellationToken Token { get; init; }
        internal Action<Member, long> OnFileProgress { get; init; }
        internal Action<Member> OnFileDone { get; init; }
        internal Action<int, long> OnPlanReady { get; init; }
        internal Action WaitWhilePaused { get; init; }
        internal required Action<string> DeleteLocalFile { get; init; }
        internal required Action<string> DeleteLocalEmptyDir { get; init; }
        internal RunResult Result { get; } = new();
        internal Dictionary<string, HashSet<string>> RemoteExistingCache { get; } = new(StringComparer.Ordinal);
        internal List<(Member Item, string RemoteTarget)> UploadedToVerify { get; } = new();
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
        Action<string> deleteLocalEmptyDir = null,
        Action waitWhilePaused = null)
    {
        bool destRemote = RemoteAddress.TryParse(destination, out var destAt);
        var ctx = new Context
        {
            Sources = sources,
            Destination = destination,
            IsMove = isMove,
            DestRemote = destRemote,
            DestAt = destAt,
            DestFs = destRemote ? getClient(destAt) : null,
            GetClient = getClient,
            ResolveClashes = resolveClashes,
            Token = token,
            OnFileProgress = onFileProgress,
            OnFileDone = onFileDone,
            OnPlanReady = onPlanReady,
            WaitWhilePaused = waitWhilePaused,
            DeleteLocalFile = deleteLocalFile ?? (p => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin)),
            DeleteLocalEmptyDir = deleteLocalEmptyDir ?? (p => Directory.Delete(p, recursive: false)),
        };

        BuildPlan(ctx);
        MarkCaseClashes(ctx);
        ctx.OnPlanReady?.Invoke(
            ctx.Result.Members.Count(m => !m.IsDir),
            ctx.Result.Members.Where(m => !m.IsDir).Sum(m => Math.Max(0, m.Size)));

        bool? replace = ResolveTopClashes(ctx);
        if (replace == null) return ctx.Result;

        TransferAll(ctx, replace.Value);
        if (ctx.DestRemote && ctx.UploadedToVerify.Count > 0 && !ctx.Token.IsCancellationRequested)
            VerifyRemoteUploads(ctx);
        if (ctx.IsMove && !ctx.Token.IsCancellationRequested)
            RemoveSources(ctx);
        return ctx.Result;
    }

    static void BuildPlan(Context ctx)
    {
        foreach (var source in ctx.Sources)
        {
            ctx.Token.ThrowIfCancellationRequested();
            if (RemoteAddress.TryParse(source, out var at))
            {
                var fs = ctx.GetClient(at);
                string top = RemotePath.Name(at.Path);
                try
                {
                    var parent = fs.List(RemotePath.Parent(at.Path), ctx.Token).GetAwaiter().GetResult().FirstOrDefault(i => i.Name == top);
                    if (parent == null)
                    {
                        ctx.Result.Members.Add(new Member { Source = source, Relative = top, IsDir = false, Size = 0, Top = top, State = MemberState.NotSeen, Reason = "no longer on the server" });
                        ctx.Result.Errors.Add($"{top}: no longer on the server.");
                        continue;
                    }
                    ctx.Result.Members.Add(new Member { Source = source, Relative = top, IsDir = parent.IsDir, Size = parent.Size < 0 ? -1 : parent.Size, Modified = parent.Modified, Top = top });
                    if (parent.IsDir) WalkRemote(ctx, fs, at.Path, top, top);
                }
                catch (Exception ex) when (IsTransferError(ex))
                {
                    ctx.Result.Members.Add(new Member { Source = source, Relative = top, IsDir = true, Size = 0, Top = top, State = MemberState.NotSeen, Reason = ex.Message });
                    ctx.Result.Errors.Add($"{top}: could not list ({ex.Message})");
                }
            }
            else if (Directory.Exists(source))
            {
                string top = Path.GetFileName(source.TrimEnd('\\'));
                ctx.Result.Members.Add(new Member { Source = source, Relative = top, IsDir = true, Size = 0, Top = top });
                WalkLocal(ctx, source, top, top);
            }
            else if (File.Exists(source))
            {
                AddLocalFile(ctx, source, Path.GetFileName(source), Path.GetFileName(source));
            }
            else
            {
                ctx.Result.Errors.Add($"{source} no longer exists.");
            }
        }
    }

    static void WalkRemote(Context ctx, IRemoteFileSystem fs, string folder, string relative, string top)
    {
        IReadOnlyList<RemoteItem> items;
        try { items = fs.List(folder, ctx.Token).GetAwaiter().GetResult(); }
        catch (Exception ex) when (IsTransferError(ex))
        {
            var dirMember = ctx.Result.Members.LastOrDefault(m => m.Relative == relative && m.IsDir);
            if (dirMember != null) { dirMember.State = MemberState.NotSeen; dirMember.Reason = ex.Message; }
            ctx.Result.Errors.Add($"{relative}: could not list ({ex.Message})");
            return;
        }
        foreach (var item in items)
        {
            ctx.Token.ThrowIfCancellationRequested();
            string rel = relative + "/" + item.Name;
            ctx.Result.Members.Add(new Member
            {
                Source = fs.Connection.Address(item.Path),
                Relative = rel,
                IsDir = item.IsDir,
                Size = item.Size < 0 ? -1 : item.Size,
                Modified = item.Modified,
                Top = top,
            });
            if (item.IsDir) WalkRemote(ctx, fs, item.Path, rel, top);
        }
    }

    static void WalkLocal(Context ctx, string folder, string relative, string top)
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
        catch (Exception ex) when (IsTransferError(ex))
        {
            var dirMember = ctx.Result.Members.LastOrDefault(m => m.Relative == relative && m.IsDir);
            if (dirMember != null) { dirMember.State = MemberState.NotSeen; dirMember.Reason = ex.Message; }
            ctx.Result.Errors.Add($"{relative}: could not list ({ex.Message})");
            return;
        }
        foreach (var path in entries)
        {
            ctx.Token.ThrowIfCancellationRequested();
            string rel = relative + "/" + Path.GetFileName(path);
            if (Directory.Exists(path))
            {
                ctx.Result.Members.Add(new Member { Source = path, Relative = rel, IsDir = true, Size = 0, Top = top });
                WalkLocal(ctx, path, rel, top);
            }
            else
            {
                AddLocalFile(ctx, path, rel, top);
            }
        }
    }

    static void AddLocalFile(Context ctx, string path, string rel, string top)
    {
        try
        {
            var info = new FileInfo(path);
            ctx.Result.Members.Add(new Member { Source = path, Relative = rel, IsDir = false, Size = info.Length, Modified = info.LastWriteTimeUtc, Top = top });
        }
        catch (Exception ex) when (IsTransferError(ex))
        {
            ctx.Result.Members.Add(new Member { Source = path, Relative = rel, IsDir = false, Size = 0, Top = top, State = MemberState.Failed, Reason = ex.Message });
            ctx.Result.Errors.Add($"{rel}: {ex.Message}");
        }
    }

    static void MarkCaseClashes(Context ctx)
    {
        // PC-01: two members with the same exact Relative (e.g. from different folders in search/collection) always clash.
        foreach (var group in ctx.Result.Members.GroupBy(m => m.Relative, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            foreach (var m in group)
            {
                if (m.State != MemberState.Pending) continue;
                m.State = MemberState.CaseClash;
                m.Reason = "two sources have the same name";
                ctx.Result.SkippedFiles++;
                ctx.Result.Errors.Add($"{m.Relative}: skipped (two sources have the same name)");
            }
        }
        bool destCaseSensitive = ctx.DestRemote || FolderCaseSensitivity.IsCaseSensitive(ctx.Destination) == true;
        if (destCaseSensitive) return;
        foreach (var group in ctx.Result.Members.GroupBy(m => m.Relative, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            foreach (var m in group)
            {
                if (m.State != MemberState.Pending) continue;
                m.State = MemberState.CaseClash;
                m.Reason = "name differs only in case from another item";
                ctx.Result.SkippedFiles++;
                ctx.Result.Errors.Add($"{m.Relative}: skipped (name differs only in case on destination)");
            }
        }
    }

    static bool? ResolveTopClashes(Context ctx)
    {
        var tops = ctx.Result.Members.Select(p => p.Top).Distinct(StringComparer.Ordinal).ToList();
        var existing = ctx.DestRemote
            ? ctx.DestFs.List(ctx.DestAt.Path, ctx.Token).GetAwaiter().GetResult().Select(i => i.Name).ToHashSet(StringComparer.Ordinal)
            : tops.Where(t => Path.Exists(Path.Combine(ctx.Destination, t))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ctx.DestRemote) ctx.RemoteExistingCache[ctx.DestAt.Path] = existing; // listed once, not again for each file
        var clashes = tops.Where(existing.Contains).ToList();
        return clashes.Count == 0 ? false : ctx.ResolveClashes(clashes, ctx.DestRemote);
    }

    /// Reports on the thread that transfers, in order: while the job is paused, the transfer itself waits.
    sealed class Bytes(Action<long> report) : IProgress<long> { public void Report(long value) => report(value); }

    static void TransferAll(Context ctx, bool replace)
    {
        foreach (var item in ctx.Result.Members)
        {
            ctx.Token.ThrowIfCancellationRequested();
            if (item.State != MemberState.Pending) continue;
            ctx.WaitWhilePaused?.Invoke();
            var progress = new Bytes(done => { ctx.WaitWhilePaused?.Invoke(); ctx.OnFileProgress?.Invoke(item, done); });
            try
            {
                if (ctx.DestRemote) TransferToRemote(ctx, item, replace, progress);
                else TransferToLocal(ctx, item, replace, progress);
            }
            catch (Exception ex) when (IsTransferError(ex))
            {
                item.State = MemberState.Failed;
                item.Reason = ex.Message;
                ctx.Result.Errors.Add($"{item.Relative}: {ex.Message}");
            }
            finally
            {
                ctx.OnFileDone?.Invoke(item);
            }
        }
    }

    static void TransferToRemote(Context ctx, Member item, bool replace, IProgress<long> progress)
    {
        string target = RemotePath.Combine(ctx.DestAt.Path, item.Relative);
        if (item.IsDir)
        {
            try { ctx.DestFs.CreateFolder(target, ctx.Token).GetAwaiter().GetResult(); }
            catch (IOException) { }
            item.State = MemberState.Moved;
            return;
        }
        if (!replace && RemoteTargetExists(ctx, target))
        {
            item.State = MemberState.Skipped;
            item.Reason = "already exists on server";
            ctx.Result.SkippedFiles++;
            return;
        }
        string local = item.Source;
        if (RemoteAddress.TryParse(item.Source, out var from))
        {
            local = RemoteTempCopies.Fetch(ctx.GetClient(from), new RemoteItem(RemotePath.Name(from.Path), from.Path, false, item.Size, item.Modified), new Bytes(_ => ctx.WaitWhilePaused?.Invoke()), ctx.Token).GetAwaiter().GetResult();
        }
        else
        {
            var info = new FileInfo(local);
            using var probe = File.OpenRead(local);
            item.Size = probe.Length;
            item.Modified = info.LastWriteTimeUtc;
        }
        ctx.DestFs.Upload(local, target, replace, progress, ctx.Token).GetAwaiter().GetResult();
        if (ctx.RemoteExistingCache.TryGetValue(RemotePath.Parent(target), out var there)) there.Add(RemotePath.Name(target));
        ctx.UploadedToVerify.Add((item, target));
    }

    // PC-01: verify all uploaded files with one List per target folder (never N listings for N files).
    static void VerifyRemoteUploads(Context ctx)
    {
        var merged = MergedByServer(ctx);
        foreach (var folderGroup in ctx.UploadedToVerify.GroupBy(u => RemotePath.Parent(u.RemoteTarget), StringComparer.Ordinal))
        {
            ctx.Token.ThrowIfCancellationRequested();
            Dictionary<string, RemoteItem> listing;
            try
            {
                listing = ctx.DestFs.List(folderGroup.Key, ctx.Token).GetAwaiter().GetResult()
                    .Where(i => !i.IsDir)
                    .GroupBy(i => i.Name, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            }
            catch (Exception ex) when (IsTransferError(ex))
            {
                foreach (var (item, _) in folderGroup.Where(u => !merged.Contains(u.Item)))
                {
                    item.State = MemberState.Failed;
                    item.Reason = ex.Message;
                    ctx.Result.Errors.Add($"{item.Relative}: could not verify on server ({ex.Message})");
                }
                continue;
            }

            foreach (var (item, target) in folderGroup.Where(u => !merged.Contains(u.Item)))
            {
                string name = RemotePath.Name(target);
                if (!listing.TryGetValue(name, out var arrived))
                {
                    item.State = MemberState.Failed;
                    item.Reason = "Uploaded file could not be verified on the server.";
                    ctx.Result.Errors.Add($"{item.Relative}: {item.Reason}");
                    continue;
                }
                // If either source or target server does not report a size (-1), copy counts as done,
                // but on a move the source stays because arrival whole cannot be proven.
                if (item.Size < 0 || arrived.Size < 0)
                {
                    ctx.Result.CopiedFiles++;
                    if (ctx.IsMove)
                    {
                        item.State = MemberState.Skipped;
                        item.Reason = "the server does not tell its size";
                        ctx.Result.Errors.Add($"{item.Relative}: kept (the server does not tell its size)");
                    }
                    else item.State = MemberState.Moved;
                    continue;
                }
                if (arrived.Size != item.Size)
                {
                    item.State = MemberState.Failed;
                    item.Reason = "Uploaded file size does not match source.";
                    ctx.Result.Errors.Add($"{item.Relative}: {item.Reason}");
                    continue;
                }
                item.State = MemberState.Moved;
                ctx.Result.CopiedFiles++;
            }
        }
    }

    // Names that differ only in case arrive one over the other on a server that ignores case. Such siblings count only when the
    // server lists every one of them, folders included, exactly as it was sent; otherwise their sources stay.
    static HashSet<Member> MergedByServer(Context ctx)
    {
        var merged = new HashSet<Member>();
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        bool Listed(string target)
        {
            for (string path = target; path.Length > ctx.DestAt.Path.Length && path != "/"; path = RemotePath.Parent(path))
            {
                string parent = RemotePath.Parent(path);
                if (!names.TryGetValue(parent, out var there))
                {
                    try { there = ctx.DestFs.List(parent, ctx.Token).GetAwaiter().GetResult().Select(i => i.Name).ToHashSet(StringComparer.Ordinal); }
                    catch (Exception ex) when (IsTransferError(ex)) { there = []; }
                    names[parent] = there;
                }
                if (!there.Contains(RemotePath.Name(path))) return false;
            }
            return true;
        }
        foreach (var siblings in ctx.UploadedToVerify.GroupBy(u => u.RemoteTarget, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            if (siblings.All(u => Listed(u.RemoteTarget))) continue;
            foreach (var (item, _) in siblings)
            {
                merged.Add(item);
                item.State = MemberState.Failed;
                item.Reason = "the server does not tell names apart by case";
                ctx.Result.Errors.Add($"{item.Relative}: {item.Reason}, so this and another file share one place there");
            }
        }
        return merged;
    }

    static void TransferToLocal(Context ctx, Member item, bool replace, IProgress<long> progress)
    {
        string target = Path.Combine(ctx.Destination, item.Relative.Replace('/', '\\'));
        if (item.IsDir)
        {
            Directory.CreateDirectory(target);
            item.State = MemberState.Moved;
            return;
        }
        if (File.Exists(target) && !replace)
        {
            item.State = MemberState.Skipped;
            item.Reason = "already exists";
            ctx.Result.SkippedFiles++;
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        RemoteAddress.TryParse(item.Source, out var from);
        // A file that is replaced goes only when the new one is here whole.
        string arriving = File.Exists(target) ? target + ".pathweft-new" : target;
        try
        {
            ctx.GetClient(from).Download(from.Path, arriving, progress, ctx.Token).GetAwaiter().GetResult();
            if (!File.Exists(arriving))
                throw new IOException("Downloaded file is missing.");
            if (item.Size >= 0 && new FileInfo(arriving).Length != item.Size)
                throw new IOException("Downloaded file size does not match source.");
            if (arriving != target) File.Move(arriving, target, overwrite: true);
        }
        catch when (arriving != target)
        {
            try { File.Delete(arriving); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        if (item.Size < 0)
        {
            ctx.Result.CopiedFiles++;
            if (ctx.IsMove)
            {
                item.State = MemberState.Skipped;
                item.Reason = "the server does not tell its size";
                ctx.Result.Errors.Add($"{item.Relative}: kept on server (the server does not tell its size)");
            }
            else item.State = MemberState.Moved;
            return;
        }
        item.State = MemberState.Moved;
        ctx.Result.CopiedFiles++;
    }

    static bool RemoteTargetExists(Context ctx, string remoteTarget)
    {
        string parent = RemotePath.Parent(remoteTarget);
        string name = RemotePath.Name(remoteTarget);
        if (!ctx.RemoteExistingCache.TryGetValue(parent, out var set))
        {
            try { set = ctx.DestFs.List(parent, ctx.Token).GetAwaiter().GetResult().Select(i => i.Name).ToHashSet(StringComparer.Ordinal); }
            catch (Exception ex) when (IsTransferError(ex)) { set = new(StringComparer.Ordinal); }
            ctx.RemoteExistingCache[parent] = set;
        }
        return set.Contains(name);
    }

    static void RemoveSources(Context ctx)
    {
        DeleteMovedFiles(ctx);
        DeleteEmptyFolders(ctx);
    }

    static void DeleteMovedFiles(Context ctx)
    {
        var freshRemoteByFolder = new Dictionary<string, Dictionary<string, RemoteItem>>(StringComparer.Ordinal);
        foreach (var item in ctx.Result.Members.Where(m => !m.IsDir && m.State == MemberState.Moved))
        {
            ctx.Token.ThrowIfCancellationRequested();
            try
            {
                if (RemoteAddress.TryParse(item.Source, out var at))
                {
                    var fs = ctx.GetClient(at);
                    string parent = RemotePath.Parent(at.Path);
                    string cacheKey = fs.Connection.Id + "|" + parent;
                    if (!freshRemoteByFolder.TryGetValue(cacheKey, out var listing))
                    {
                        listing = fs.List(parent, ctx.Token).GetAwaiter().GetResult()
                            .GroupBy(i => i.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                        freshRemoteByFolder[cacheKey] = listing;
                    }
                    string name = RemotePath.Name(at.Path);
                    if (!listing.TryGetValue(name, out var current) || current.Size != item.Size || current.Modified != item.Modified)
                    {
                        item.State = MemberState.Skipped;
                        item.Reason = "source changed during transfer";
                        ctx.Result.Errors.Add($"{item.Relative}: kept because the source changed during the transfer");
                        continue;
                    }
                    fs.Delete(at.Path, isDir: false, recursive: false, ctx.Token).GetAwaiter().GetResult();
                }
                else if (File.Exists(item.Source))
                {
                    var info = new FileInfo(item.Source);
                    if (info.Length != item.Size || info.LastWriteTimeUtc != item.Modified)
                    {
                        item.State = MemberState.Skipped;
                        item.Reason = "source changed during transfer";
                        ctx.Result.Errors.Add($"{item.Relative}: kept because the source changed during the transfer");
                        continue;
                    }
                    ctx.DeleteLocalFile(item.Source);
                }
            }
            catch (Exception ex) when (IsTransferError(ex))
            {
                ctx.Result.Errors.Add($"{item.Relative} arrived, but the source could not be removed: {ex.Message}");
            }
        }
    }

    static void DeleteEmptyFolders(Context ctx)
    {
        var dirs = ctx.Result.Members.Where(m => m.IsDir && m.State == MemberState.Moved)
            .OrderByDescending(m => m.Relative.Count(c => c == '/'))
            .ToList();
        foreach (var dir in dirs)
        {
            ctx.Token.ThrowIfCancellationRequested();
            string prefix = dir.Relative + "/";
            if (ctx.Result.Members.Any(m => m.Relative.StartsWith(prefix, StringComparison.Ordinal) && m.State != MemberState.Moved))
                continue;
            try
            {
                if (RemoteAddress.TryParse(dir.Source, out var at))
                {
                    var fresh = ctx.GetClient(at).List(at.Path, ctx.Token).GetAwaiter().GetResult();
                    if (fresh.Count > 0)
                    {
                        ctx.Result.Errors.Add($"{dir.Relative}: kept because {fresh.Count:N0} item(s) remain in it.");
                        continue;
                    }
                    ctx.GetClient(at).Delete(at.Path, isDir: true, recursive: false, ctx.Token).GetAwaiter().GetResult();
                }
                else if (Directory.Exists(dir.Source))
                {
                    int remaining = Directory.EnumerateFileSystemEntries(dir.Source).Count();
                    if (remaining > 0)
                    {
                        ctx.Result.Errors.Add($"{dir.Relative}: kept because {remaining:N0} item(s) remain in it.");
                        continue;
                    }
                    ctx.DeleteLocalEmptyDir(dir.Source);
                }
            }
            catch (Exception ex) when (IsTransferError(ex))
            {
                ctx.Result.Errors.Add($"{dir.Relative}: folder kept ({ex.Message})");
            }
        }
    }

    static bool IsTransferError(Exception ex)
        => ex is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or Renci.SshNet.Common.SshException;
}
