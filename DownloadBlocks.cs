using System.Collections.Concurrent;
using System.IO;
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
/// waits for it: a look runs beside it and the next refresh shows what it found. The service holds which rows stand still for a name
/// and lets them go on, so that it does not matter which window or program allowed it (PROG-25).
internal sealed class DownloadBlocks(DownloadsClient client)
{
    static readonly TimeSpan Again = TimeSpan.FromSeconds(10), Patience = TimeSpan.FromMinutes(5); // the log is about a minute behind
    sealed class Seen
    {
        public string Name;
        public readonly DateTime First = DateTime.UtcNow;
        public DateTime Next;
        public volatile DownloadBlock Block;
        public volatile string Status;
    }

    readonly ConcurrentDictionary<string, Seen> seen = new(StringComparer.Ordinal); // by row
    readonly ConcurrentDictionary<string, DateTime> allowed = new(StringComparer.OrdinalIgnoreCase); // by rule
    readonly object lookGate = new();
    Task looking = Task.CompletedTask;
    HashSet<string> goingOn = [];
#if DEBUG
    internal Action<string> BeforePauseForVerification;
#endif

    /// Marks the rows of one listing and starts a look when one is due. `going`: those the service starts again once their name has an address.
    internal void Mark(List<DownloadItem> items, HashSet<string> going)
    {
        bool enabled = Settings.ControlD, due = false;
        goingOn = going;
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
            if (going.Contains(item.Gid) && row.Block is { Allowed: false } there) row.Block = there with { Allowed = true };
            if (row.Block is { } block) items[i] = item with { Blocked = block with { Manual = block.Allowed && item.Status != "waiting" && !going.Contains(item.Gid) } };
            due |= Due(row);
        }
        foreach (var gone in seen.Keys.Where(k => !here.Contains(k))) seen.TryRemove(gone, out _);
        if (due) lock (lookGate) if (looking.IsCompleted) looking = Task.Run(LookAsync);
    }

    /// The same listing with what the look found: for one that is read once.
    internal async Task LookUpAsync(List<DownloadItem> items)
    {
        Task look;
        lock (lookGate) look = looking;
        await look;
        Mark(items, goingOn);
    }

    static bool Due(Seen row) => row.Name != "" && DateTime.UtcNow is var now && now >= row.Next && row.Block switch
    {
        null => now - row.First < Patience,
        { Allowed: false } => row.Status == "waiting",
        _ => false,
    };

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
                    row.Block ??= Find(row.Name, AllowedAt(row.Name));
                    if (row.Block is { Allowed: false } && DownloadsClient.IsJob(gid) && row.Status == "waiting")
                    {
#if DEBUG
                        BeforePauseForVerification?.Invoke(row.Name);
#endif
                        await client.StopForNameAsync(gid);
                    }
                }
                catch (Exception ex) when (CanRetry(ex)) { } // another whole list can try again
            }
        }
        catch (Exception ex) when (CanRetry(ex)) { }
    }

    static bool CanRetry(Exception ex) => ex is IOException or InvalidOperationException or SqliteException or UnauthorizedAccessException;
    bool Current(string gid, Seen row) => Settings.ControlD && seen.TryGetValue(gid, out var current) && ReferenceEquals(current, row);

    DateTime? AllowedAt(string name) => allowed.Where(a => Covers(a.Key, name)).Select(a => (DateTime?)a.Value).Max();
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

    /// A rule lets this name through: every row it stopped goes on as soon as there is an address for it, and one the user paused stays. Why that could not be told to the service, or null.
    internal async Task<string> AllowAsync(string rule)
    {
        allowed[rule] = DateTime.UtcNow;
        var rows = seen.Where(r => r.Value.Name is { Length: > 0 } name && Covers(rule, name)).ToArray();
        foreach (var (_, row) in rows) if (row.Block is { } block) row.Block = block with { Allowed = true };
        if (rows.Length == 0) return null;
        try { await client.NameAllowedAsync(rule, rows.ToDictionary(r => r.Key, r => r.Value.Name)); return null; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return "Its downloads have to be resumed by hand: " + ex.Message; }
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
        if (outcome is { State: "Confirmed", After: { Do: 1, Status: 1 } })
        {
            if (await DownloadsClientInstance.Blocks.AllowAsync(review.Host) is { } held) ShowDownloadsMessage(held);
        }
        else ShowDownloadsMessage($"{outcome.State}: {outcome.Detail}");
        await RefreshDownloadsAsync();
    }
}
