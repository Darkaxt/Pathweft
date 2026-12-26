using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

/// DL-32: a download stopped because Control D blocks a name it needs. Allowed: a rule lets the name through now, and
/// the download goes on once Windows gets an address for it.
internal sealed record DownloadBlock(string Domain, string Endpoint, string Reason, bool Malware, bool Allowed, bool Manual = false)
{
    internal string Text => Allowed ? (Manual ? "Allowed in Control D; resume when ready" : "Allowed in Control D, waiting for the new address")
        : $"Blocked by Control D{(Malware ? " as malware" : "")} ({Reason})";
}

/// The names that gave the downloads service no usable address, looked up in the Control D log Pathweft collects. The list never
/// waits for it: a look runs beside it and the next refresh shows what it found.
internal sealed class DownloadBlocks(DownloadsClient client)
{
    static readonly TimeSpan Again = TimeSpan.FromSeconds(10), Patience = TimeSpan.FromMinutes(5); // the log is about a minute behind
    enum PauseState { None, Requested, Confirmed }
    sealed class Seen
    {
        public string Name;
        public readonly DateTime First = DateTime.UtcNow;
        public DateTime Next;
        public volatile DownloadBlock Block;
        public volatile string Status;
        public volatile PauseState Pause;
        public volatile bool Manual, ResumeAsked;
    }

    readonly ConcurrentDictionary<string, Seen> seen = new(StringComparer.Ordinal); // by row
    readonly ConcurrentDictionary<string, (string Rule, DateTime At)> allowed = new(StringComparer.OrdinalIgnoreCase);
    readonly object lookGate = new();
    Task looking = Task.CompletedTask;
#if DEBUG
    internal static Func<string, Task<bool>> HasAddressForVerification;
    internal Action<string, string> BeforeChangeForVerification;
#endif

    /// Marks the rows of one listing and starts a look when one is due.
    internal void Mark(List<DownloadItem> items)
    {
        bool enabled = Settings.ControlD, due = false;
        var here = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (DownloadsClient.IsJob(item.Gid) ? item.Unresolved is not { Length: > 0 }
                && !(item.Status == "paused" && seen.ContainsKey(item.Gid)) : item.Status != "error" || item.IsTorrent) continue;
            here.Add(item.Gid);
            if (!enabled) continue;
            var row = seen.GetOrAdd(item.Gid, _ => new() { Name = item.Unresolved });
            row.Status = item.Status;
            if (row.Block is { } block) items[i] = item with { Blocked = block with { Manual = block.Manual || NeedsManual(row) } };
            due |= Due(row);
        }
        foreach (var gone in seen.Keys.Where(k => !here.Contains(k))) seen.TryRemove(gone, out _);
        if (due) lock (lookGate) if (looking.IsCompleted) looking = Task.Run(LookAsync);
    }

    static bool NeedsManual(Seen row) => row.Manual || row.ResumeAsked || row.Status == "paused" && row.Pause != PauseState.Confirmed;

    static bool Due(Seen row) => row.Name != "" && DateTime.UtcNow is var now && now >= row.Next && (row.Block switch
    {
        null => now - row.First < Patience,
        { Allowed: true, Manual: false } => !NeedsManual(row) && row.Status is "paused" or "error",
        { Allowed: false } => !row.Manual && row.Status == "waiting",
        _ => false,
    });

    async Task LookAsync()
    {
        try
        {
            var due = seen.Where(s => Due(s.Value)).ToArray();
            foreach (var (_, row) in due) row.Next = DateTime.UtcNow + Again;
            // the engine's own rows: the service says which of them stand on a name without an address
            if (due.Where(s => s.Value.Name == null).Select(s => s.Key).ToArray() is { Length: > 0 } unnamed)
                foreach (var (gid, name) in await client.UnresolvedAsync(unnamed))
                    if (seen.TryGetValue(gid, out var row)) row.Name = name;
            foreach (var (gid, row) in due)
            {
                if (!Current(gid, row) || row.Name is not { Length: > 0 }) continue;
                try
                {
                    if (row.Block is { Allowed: true }) { await GoOnAsync(gid, row); continue; }
                    row.Block ??= Find(row.Name, AllowedAt(row.Name));
                    if (row.Block is { Allowed: false } && DownloadsClient.IsJob(gid) && row.Status == "waiting" && !row.Manual)
                        await StopRetryAsync(gid, row);
                }
                catch (Exception ex) when (CanRetry(ex)) { } // another whole list can try again
            }
        }
        catch (Exception ex) when (CanRetry(ex)) { }
    }

    static bool CanRetry(Exception ex) => ex is IOException or InvalidOperationException or SqliteException or UnauthorizedAccessException;
    bool Current(string gid, Seen row) => Settings.ControlD && seen.TryGetValue(gid, out var current) && ReferenceEquals(current, row);

    async Task StopRetryAsync(string gid, Seen row)
    {
        if (!Current(gid, row) || row.Manual || row.Status != "waiting") return;
        try
        {
#if DEBUG
            BeforeChangeForVerification?.Invoke("pause", row.Name);
#endif
            if (await client.PauseForBlockAsync(gid) is { } reply && reply.TryGetProperty("changed", out var changed) && changed.TryGetInt32(out int count) && count > 0)
                row.Pause = PauseState.Confirmed;
        }
        catch (DownloadUncertainOutcomeException) { row.Pause = PauseState.Requested; }
    }

    // Manual commands give up auto-resume, even if the user's pause reaches a row that was paused already.
    internal void UserChangesPause(string gid)
    {
        if (gid == null) { foreach (var row in seen.Values) row.Manual = true; }
        else if (seen.TryGetValue(gid, out var row)) row.Manual = true;
    }

    DateTime? AllowedAt(string name) => allowed.Where(a => Covers(a.Key, name)).Select(a => (DateTime?)a.Value.At).Max();
    static bool Covers(string rule, string name) => name.Equals(rule, StringComparison.OrdinalIgnoreCase) || name.EndsWith("." + rule, StringComparison.OrdinalIgnoreCase);

    /// The newest decision about this very name, when it is a block and newer than a rule made here since.
    internal static DownloadBlock Find(string name, DateTime? since = null)
    {
        using var store = ControlDStore.OpenExisting();
        if (store == null) return null;
        string endpoint = ControlDCollector.MainEndpoint(ControlDCollector.CachedAccount());
        var now = DateTimeOffset.UtcNow;
        if (store.Newest(endpoint, now.AddDays(-7).ToUnixTimeMilliseconds(), now.AddMinutes(5).ToUnixTimeMilliseconds(), name) is not { } last) return null;
        if (ControlDStore.Class(last.Action) != 0 || since is { } rule && last.At <= new DateTimeOffset(rule).ToUnixTimeMilliseconds()) return null;
        return new(name, last.Endpoint, PerformancePanel.ControlDReason(last.Trigger, last.Value, last.Action), (last.Value ?? "").Contains("malware", StringComparison.OrdinalIgnoreCase), false);
    }

    /// A rule lets this name through: every row it stopped goes on as soon as Windows has an address for it.
    internal void Allow(string rule)
    {
        allowed[rule] = (rule, DateTime.UtcNow);
        foreach (var row in seen.Values.Where(r => r.Block != null && Covers(rule, r.Name))) { row.Block = row.Block with { Allowed = true }; row.Next = default; }
    }

    async Task GoOnAsync(string gid, Seen row)
    {
        if (row.Block is not { Allowed: true } block || NeedsManual(row) || row.Status is not ("paused" or "error")) return;
        if (AllowedAt(row.Name) is not { } at || DateTime.UtcNow - at > Patience)
        {
            row.Block = block with { Manual = true }; // stop looking, but keep the paused row recoverable
            return;
        }
        if (!await HasAddress(row.Name) || !Current(gid, row) || NeedsManual(row) || row.Status is not ("paused" or "error")) return;
        try
        {
#if DEBUG
            BeforeChangeForVerification?.Invoke("resume", row.Name);
#endif
            if (string.IsNullOrEmpty(await client.ResumeForBlockAsync(gid))) { row.ResumeAsked = true; return; }
            seen.TryRemove(new KeyValuePair<string, Seen>(gid, row));
            DownloadProgressWatcher.NotifyChanged();
        }
        catch (DownloadUncertainOutcomeException) { row.ResumeAsked = true; } // the next full list reconciles; don't replay an uncertain resume
    }

    static async Task<bool> HasAddress(string name)
    {
#if DEBUG
        if (HasAddressForVerification != null) return await HasAddressForVerification(name);
#endif
        try { return (await System.Net.Dns.GetHostAddressesAsync(name)).Any(a => !a.Equals(System.Net.IPAddress.Any) && !a.Equals(System.Net.IPAddress.IPv6Any)); }
        catch (SocketException) { return false; }
    }
}

// DL-32: Allow on a blocked row.
internal sealed partial class PerformancePanel
{
    DownloadRow[] BlockedDownloadRows() => SelectedDownloadRows().Where(r => r.Item.Blocked is { Allowed: false }).ToArray();

    internal async Task AllowBlockedDownloadAsync()
    {
        if (BlockedDownloadRows() is not [{ Item.Blocked: { } block }, ..]) return;
        ControlDReview review;
        try { review = await ControlDChanges.Review(block.Endpoint, block.Domain, CancellationToken.None); }
        catch (ControlDException error) { ShowDownloadsMessage($"{block.Domain}: {error.Message}"); return; }
        var outcome = await ControlDChangeWindow.Ask(System.Windows.Window.GetWindow(this), review, "allow");
        if (outcome == null) return;
        if (outcome is { State: "Confirmed", After: { Do: 1, Status: 1 } }) DownloadsClientInstance.Blocks.Allow(review.Host);
        else ShowDownloadsMessage($"{outcome.State}: {outcome.Detail}");
        await RefreshDownloadsAsync();
    }
}
