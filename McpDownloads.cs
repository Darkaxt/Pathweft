using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// DL-08 (#225, #226, #239, #243): MCP read/write tools and definitions for Pathweft's downloads service.
internal static partial class McpTools
{
    internal static DownloadsClient McpDownloadsClient = DownloadsClient.Shared;
    static readonly string[] DownloadTools = ["downloads_list", "download_status", "download_add", "download_pause", "download_resume", "download_remove", "downloads_set_limits"];
    static readonly Dictionary<string, string[]> DownloadAllowed = new()
    {
        ["downloads_list"] = [], ["download_status"] = ["id"],
        ["download_add"] = ["url", "urls", "torrent", "folder"],
        ["download_pause"] = ["id", "all"], ["download_resume"] = ["id", "all"],
        ["download_remove"] = ["id", "delete_files"],
        ["downloads_set_limits"] = ["id", "max_download_kbps", "max_upload_kbps"]
    };

    static Task<object> QueryDownload(string tool, JsonElement value, CancellationToken cancel)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Invalid arguments");
        var allowed = DownloadAllowed[tool];
        if (value.EnumerateObject().Select(x => x.Name).FirstOrDefault(x => !allowed.Contains(x)) is { } unknown)
            throw new ArgumentException("Unknown argument: " + unknown);
        var arguments = new Arguments(value);
        return tool switch
        {
            "downloads_list" => DownloadsList(cancel),
            "download_status" => DownloadStatus(arguments, cancel),
            "download_add" => DownloadAdd(arguments, cancel),
            "download_pause" => DownloadPause(arguments, cancel),
            "download_resume" => DownloadResume(arguments, cancel),
            "download_remove" => DownloadRemove(arguments, cancel),
            _ => DownloadsSetLimits(arguments, cancel)
        };
    }

    // #243: keep downloads tool definitions in McpDownloads.cs so McpTools.cs stays below the size ratchet.
    static object DownloadDefinition(string name)
    {
        string desc = name switch
        {
            "downloads_list" => "Lists downloads in Pathweft's downloads service (id, name, status, size, done, speeds, folder). Read-only; answers that Downloads is off when disabled.",
            "download_status" => "Detailed status of one download by id (files, sizes, speeds, error, module note). Read-only.",
            "download_add" => "Adds one or more URLs/magnet links or a .torrent/.metalink file to Pathweft's downloads service. Goes through the owner's review window unless Agent downloads is on and all links are HTTP(S)/FTP into the agent folder.",
            "download_pause" => "Asks the owner to pause one download (id) or all downloads (all: true). Nothing changes until Apply.",
            "download_resume" => "Asks the owner to resume one download (id) or all downloads (all: true). Nothing changes until Apply.",
            "download_remove" => "Asks the owner to remove a download by id (optionally deleting its files with delete_files: true). Nothing changes until Apply.",
            "downloads_set_limits" => "Asks the owner to set global or per-download (id) speed limits in KB/s (0 = no limit). Nothing changes until Apply.",
            _ => null
        };
        if (desc == null) return null;
        bool isWrite = name is "download_add" or "download_pause" or "download_resume" or "download_remove" or "downloads_set_limits";
        return new
        {
            name,
            description = desc,
            inputSchema = new
            {
                type = "object",
                properties = DownloadAllowed[name].ToDictionary(x => x, x => (object)(x switch
                {
                    "id" => new { type = "string", maxLength = 64, description = "Download id (GID)" },
                    "url" => new { type = "string", maxLength = 8192, description = "HTTP(S), FTP, SFTP or magnet URL" },
                    "urls" => new { type = "array", minItems = 1, maxItems = 64, items = new { type = "string", maxLength = 8192 }, description = "List of URLs or magnet links" },
                    "torrent" => new { type = "string", maxLength = 32767, description = "Absolute path to a .torrent or .metalink file" },
                    "folder" => new { type = "string", maxLength = 32767, description = "Absolute local or UNC path" },
                    "all" or "delete_files" => new { type = "boolean" },
                    "max_download_kbps" or "max_upload_kbps" => new { type = "integer", minimum = 0, description = "Speed limit in KB/s (0 = no limit)" },
                    _ => new { type = "string" }
                })),
                required = name is "download_status" or "download_remove" ? new[] { "id" } : Array.Empty<string>(),
                additionalProperties = false
            },
            annotations = new { readOnlyHint = !isWrite, destructiveHint = isWrite, idempotentHint = !isWrite, openWorldHint = false }
        };
    }

    static object DownloadsOff() => new
    {
        enabled = false,
        status = "Downloads is off in Pathweft (Settings > Services > Downloads)."
    };

    static async Task<object> DownloadsList(CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        var listResult = await McpDownloadsClient.ListAllPagedAsync(cancel)
            ?? throw new InvalidOperationException(McpDownloadsClient.LastError ?? "The Pathweft downloads service is not running.");
        var rows = listResult.Items.Select(i => new
        {
            id = i.Gid,
            name = i.Name,
            status = i.Status,
            size = i.TotalLength,
            done = i.CompletedLength,
            down_speed = i.DownloadSpeed,
            up_speed = i.UploadSpeed,
            folder = i.Dir,
            note = string.IsNullOrEmpty(i.ModuleNote) ? null : i.ModuleNote
        }).ToArray();
        string status = $"{rows.Length} download{(rows.Length == 1 ? "" : "s")}." + (listResult.Complete ? "" : " List incomplete: " + listResult.Error);
        return new { enabled = true, complete = listResult.Complete, status, count = rows.Length, rows };
    }

    static async Task<object> DownloadStatus(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", required: true, max: 64);
        var item = await McpDownloadsClient.TellStatusAsync(id, cancel)
            ?? throw new InvalidOperationException(McpDownloadsClient.LastError ?? $"Download {id} was not found.");
        return new
        {
            enabled = true,
            id = item.Gid,
            name = item.Name,
            status = item.Status,
            size = item.TotalLength,
            done = item.CompletedLength,
            down_speed = item.DownloadSpeed,
            up_speed = item.UploadSpeed,
            folder = item.Dir,
            files = item.Files,
            error_code = string.IsNullOrEmpty(item.ErrorCode) ? null : item.ErrorCode,
            error = string.IsNullOrEmpty(item.ErrorMessage) ? null : item.ErrorMessage,
            note = string.IsNullOrEmpty(item.ModuleNote) ? null : item.ModuleNote
        };
    }

    static async Task<object> DownloadReviewWrite(string title, string summary, string[] rows, Func<CancellationToken, Task<DownloadChangeWindow.Outcome>> apply, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        var (outcome, timedOut) = await McpReview.Show(token => DownloadChangeWindow.Ask(title, summary, rows, apply, token), cancel);
        if (outcome == null)
        {
            string why = timedOut ? "No answer within 10 minutes; nothing was changed." : "Cancelled by the owner; nothing was changed.";
            return McpReview.Answer("Declined", why, rows, null);
        }
        return McpReview.Answer(outcome.State, outcome.Detail, rows, outcome.After);
    }

    // #226: "0", "100K" and the byte count "102400" are the same limit.
    static bool LimitMatches(string got, string sent)
    {
        if (got == sent) return true;
        if (!long.TryParse(got, out long bytes)) return false;
        if (sent == "0") return bytes == 0;
        return sent.EndsWith('K') && long.TryParse(sent[..^1], out long k) && bytes == k * 1024;
    }

    static DownloadChangeWindow.Outcome RequireEnabledAtApply() =>
        McpDownloadsClient.Enabled ? null : new DownloadChangeWindow.Outcome("Not applied", "Downloads was turned off before Apply.", null);

    static async Task<object> DownloadAdd(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string single = arguments.Text("url", max: 8192);
        string[] urls = arguments.Paths("urls", 64);
        string torrent = arguments.Text("torrent", max: 32767);
        string rawFolder = arguments.Text("folder", max: 32767);
        string folder = rawFolder != null ? FullPath(rawFolder) : null;
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(single)) list.Add(single.Trim());
        if (urls != null) list.AddRange(urls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()));
        if (torrent != null) torrent = FullPath(torrent);
        if (list.Count == 0 && torrent == null) throw new ArgumentException("Give url, urls or torrent.");

        // DL-11: read the agent-folder setting at the moment of each call. Direct add applies only when
        // enabled, all links are http/https/ftp (no magnet, no torrent/metalink), and the folder is absent
        // or resolves inside the agent folder.
        var settings = McpDownloadsClient.ReadSettings();
        if (settings.Agent?.Enabled == true && torrent == null && list.Count > 0 && list.All(DownloadsAgent.IsDirectScheme))
        {
            string agentDir = DownloadsAgent.EffectiveDir(settings);
            if (DownloadsAgent.IsInsideAgentFolder(rawFolder, agentDir, out string targetDir))
                return await DownloadAddDirectAsync(list, targetDir, cancel);
        }

        var opts = folder != null ? new Dictionary<string, string> { ["dir"] = folder } : null;
        var rows = new List<string>();
        foreach (var u in list) rows.Add("Add URL: " + u);
        if (torrent != null) rows.Add("Add torrent: " + torrent);
        if (folder != null) rows.Add("Folder: " + folder);

        return await DownloadReviewWrite("Add download — Pathweft", "Add download?", rows.ToArray(), async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            var gids = new List<string>();
            var errors = new List<string>();
            bool unknown = false;
            foreach (var u in list)
            {
                try
                {
                    string gid = await McpDownloadsClient.AddUriAsync(u, opts, ct);
                    if (!string.IsNullOrEmpty(gid)) gids.Add(gid);
                    else errors.Add($"{u}: {McpDownloadsClient.LastError ?? "no id returned"}");
                }
                catch (DownloadUncertainOutcomeException ex) { unknown = true; errors.Add($"{u}: {ex.Message}"); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { errors.Add($"{u}: {ex.Message}"); }
            }
            if (torrent != null)
            {
                try
                {
                    string gid = await McpDownloadsClient.AddTorrentFileAsync(torrent, opts, ct);
                    if (!string.IsNullOrEmpty(gid)) gids.Add(gid);
                    else errors.Add($"{torrent}: {McpDownloadsClient.LastError ?? "no id returned"}");
                }
                catch (DownloadUncertainOutcomeException ex) { unknown = true; errors.Add($"{torrent}: {ex.Message}"); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { errors.Add($"{torrent}: {ex.Message}"); }
            }
            int expected = list.Count + (torrent != null ? 1 : 0);
            int verified = 0;
            foreach (string gid in gids)
                if (await McpDownloadsClient.TellStatusAsync(gid, ct) != null) verified++;
            if (gids.Count > 0) DownloadProgressWatcher.NotifyChanged();
            object after = new { ids = gids.ToArray(), verified, errors = errors.ToArray() };
            if (gids.Count == expected && errors.Count == 0)
                return verified == gids.Count
                    ? new DownloadChangeWindow.Outcome("Confirmed", $"Added {gids.Count} download{(gids.Count == 1 ? "" : "s")}.", after)
                    : new DownloadChangeWindow.Outcome("Accepted", $"The service accepted {gids.Count}; {verified} could be read back.", after);
            if (gids.Count > 0)
                return new DownloadChangeWindow.Outcome("Partly applied", $"Added {gids.Count} of {expected}" + (unknown ? " (some outcomes unknown)" : "") + ": " + string.Join("; ", errors), after);
            return new DownloadChangeWindow.Outcome(unknown ? "Unknown" : "Not applied", string.Join("; ", errors), after);
        }, cancel);
    }

    // DL-11: direct add into the agent folder without the review window. Never logs URLs (DL-09).
    static async Task<object> DownloadAddDirectAsync(List<string> list, string targetDir, CancellationToken cancel)
    {
        Directory.CreateDirectory(targetDir);
        // A link to a .torrent or .metalink is saved as a file: following it would start a torrent without the review.
        var opts = new Dictionary<string, string> { ["dir"] = targetDir, ["follow-torrent"] = "false", ["follow-metalink"] = "false" };
        var gids = new List<string>();
        var errors = new List<string>();
        bool unknown = false;
        foreach (var u in list)
        {
            try
            {
                string gid = await McpDownloadsClient.AddUriAsync(u, opts, cancel);
                if (!string.IsNullOrEmpty(gid)) gids.Add(gid);
                else errors.Add(McpDownloadsClient.LastError ?? "no id returned");
            }
            catch (DownloadUncertainOutcomeException ex) { unknown = true; errors.Add(ex.Message); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { errors.Add(ex.Message); }
        }
        int verified = 0;
        foreach (string gid in gids)
            if (await McpDownloadsClient.TellStatusAsync(gid, cancel) != null) verified++;
        if (gids.Count > 0) DownloadProgressWatcher.NotifyChanged();

        string state, detail;
        if (gids.Count == list.Count && errors.Count == 0)
        {
            state = verified == gids.Count ? "Confirmed" : "Accepted";
            detail = $"Applied without review: added {gids.Count} download{(gids.Count == 1 ? "" : "s")} into {targetDir}.";
        }
        else if (gids.Count > 0)
        {
            state = "Partly applied";
            detail = $"Applied without review: added {gids.Count} of {list.Count} into {targetDir}" + (unknown ? " (some outcomes unknown)" : "") + ": " + string.Join("; ", errors);
        }
        else
        {
            state = unknown ? "Unknown" : "Not applied";
            detail = string.Join("; ", errors);
        }
        return new
        {
            enabled = true,
            applied_without_review = true,
            state,
            detail,
            folder = targetDir,
            ids = gids.ToArray(),
            verified,
            errors = errors.ToArray()
        };
    }

    static async Task<object> DownloadPause(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", max: 64);
        bool all = arguments.Flag("all");
        if (string.IsNullOrEmpty(id) && !all) throw new ArgumentException("Give id or all: true.");
        string label = all ? "Pause all downloads" : $"Pause download {id}";
        return await DownloadReviewWrite("Pause download — Pathweft", label + "?", [label], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                var r = all ? await McpDownloadsClient.PauseAllAsync(ct) : await McpDownloadsClient.PauseAsync(id, ct);
                if (r == null) return new DownloadChangeWindow.Outcome("Not applied", McpDownloadsClient.LastError ?? "The service did not answer.", null);
                var after = all ? null : await McpDownloadsClient.TellStatusAsync(id, ct);
                bool done = after?.Status == "paused";
                return new DownloadChangeWindow.Outcome(done ? "Confirmed" : "Accepted", done ? label + "." : label + " was accepted; the new state was not read back yet.", new { paused = all ? "all" : id, status = after?.Status });
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }

    static async Task<object> DownloadResume(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", max: 64);
        bool all = arguments.Flag("all");
        if (string.IsNullOrEmpty(id) && !all) throw new ArgumentException("Give id or all: true.");
        string label = all ? "Resume all downloads" : $"Resume download {id}";
        return await DownloadReviewWrite("Resume download — Pathweft", label + "?", [label], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                var r = all ? await McpDownloadsClient.UnpauseAllAsync(ct) : await McpDownloadsClient.UnpauseAsync(id, ct);
                if (r == null) return new DownloadChangeWindow.Outcome("Not applied", McpDownloadsClient.LastError ?? "The service did not answer.", null);
                var after = all ? null : await McpDownloadsClient.TellStatusAsync(id, ct);
                bool done = after?.Status is "active" or "waiting" or "complete";
                return new DownloadChangeWindow.Outcome(done ? "Confirmed" : "Accepted", done ? label + "." : label + " was accepted; the new state was not read back yet.", new { resumed = all ? "all" : id, status = after?.Status });
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }

    static async Task<object> DownloadRemove(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", required: true, max: 64);
        bool deleteFiles = arguments.Flag("delete_files");
        string label = deleteFiles ? $"Remove download {id} and delete its files" : $"Remove download {id}";
        return await DownloadReviewWrite("Remove download — Pathweft", label + "?", [label], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                var res = await McpDownloadsClient.RemoveAndDeleteAsync(id, deleteFiles, ct);
                var kept = (res.Kept ?? []).Select(k => new { path = k.Path, reason = k.Reason }).ToArray();
                object after = new { removed = res.Removed ? id : null, stopped = res.Stopped, deleted = res.Deleted, kept, failed = res.Failed.Select(f => new { path = f.Path, error = f.Error }).ToArray(), uncertain = res.Uncertain };
                bool filesDone = !deleteFiles || (res.Error == null && res.Failed.Length == 0 && kept.Length == 0);
                bool changed = res.Removed || res.Stopped || res.Deleted.Length > 0;
                string detail = res.Error ?? label + ".";
                if (res.Uncertain) return new DownloadChangeWindow.Outcome(changed ? "Partly applied" : "Unknown", detail, after);
                if (res.Removed && filesDone) return new DownloadChangeWindow.Outcome("Confirmed", detail, after);
                if (changed) return new DownloadChangeWindow.Outcome("Partly applied", detail, after);
                return new DownloadChangeWindow.Outcome("Not applied", res.Error ?? "Could not remove download.", after);
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }

    static async Task<object> DownloadsSetLimits(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", max: 64);
        int? down = arguments.Has("max_download_kbps") ? arguments.Integer("max_download_kbps", 0, 0, int.MaxValue) : null;
        int? up = arguments.Has("max_upload_kbps") ? arguments.Integer("max_upload_kbps", 0, 0, int.MaxValue) : null;
        if (down == null && up == null) throw new ArgumentException("Give max_download_kbps and/or max_upload_kbps.");
        var opts = new Dictionary<string, string>();
        var rows = new List<string>();
        if (down is int d)
        {
            opts[id == null ? "max-overall-download-limit" : "max-download-limit"] = d == 0 ? "0" : $"{d}K";
            rows.Add((id == null ? "Global download limit: " : $"Download {id} limit: ") + (d == 0 ? "No limit" : $"{d} KB/s"));
        }
        if (up is int u)
        {
            opts[id == null ? "max-overall-upload-limit" : "max-upload-limit"] = u == 0 ? "0" : $"{u}K";
            rows.Add((id == null ? "Global upload limit: " : $"Upload {id} limit: ") + (u == 0 ? "No limit" : $"{u} KB/s"));
        }
        return await DownloadReviewWrite("Set download limits — Pathweft", "Change download speed limits?", rows.ToArray(), async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                var r = id == null ? await McpDownloadsClient.ChangeGlobalOptionAsync(opts, ct) : await McpDownloadsClient.ChangeOptionAsync(id, opts, ct);
                if (r == null) return new DownloadChangeWindow.Outcome("Not applied", McpDownloadsClient.LastError ?? "The service did not answer.", null);
                var readBack = id == null ? await McpDownloadsClient.GetGlobalOptionAsync(ct) : await McpDownloadsClient.GetOptionAsync(id, ct);
                bool confirmed = readBack is { ValueKind: System.Text.Json.JsonValueKind.Object } rb
                    && opts.All(o => rb.TryGetProperty(o.Key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && LimitMatches(v.GetString(), o.Value));
                return new DownloadChangeWindow.Outcome(confirmed ? "Confirmed" : "Accepted", confirmed ? "Limits updated." : "The service accepted the limits; they could not be read back.", new { id, options = opts, confirmed });
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }
}

// DL-08 (#226, #239): review window for MCP download write tools. Scrollable details; Apply/Cancel always visible.
internal sealed class DownloadChangeWindow : Window
{
    internal sealed record Outcome(string State, string Detail, object After)
    {
        // Confirmed = read back; Accepted = the service took it, not read back; Partly applied; Unknown; Not applied.
        internal string Tone => State is "Confirmed" or "Accepted" ? "NetworkAllowed" : State is "Partly applied" or "Unknown" ? "TransferWarn" : "RiskHigh";
    }
    readonly Func<CancellationToken, Task<Outcome>> applyAction;
    CancellationToken expiry;
    readonly StackPanel result = new();
    readonly Button apply = new() { Content = "Apply", MinHeight = 34, MinWidth = 110, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button cancel = new() { Content = "Cancel", MinHeight = 34, MinWidth = 92, IsCancel = true, IsDefault = true };
    internal Outcome Result { get; private set; }
    internal Task Applying { get; private set; } = Task.CompletedTask;
#if DEBUG
    internal static Func<DownloadChangeWindow, Task> ShownForVerification;
    internal Task ApplyForVerification() { ApplyNow(); return Applying; }
    internal Task ExpireAndApplyForVerification() { expiry = new CancellationToken(true); ApplyNow(); return Applying; }
#endif

    internal static async Task<Outcome> Ask(string title, string heading, string[] rows, Func<CancellationToken, Task<Outcome>> applyAction, CancellationToken cancel)
    {
        var window = new DownloadChangeWindow(title, heading, rows, applyAction) { expiry = cancel };
#if DEBUG
        if (ShownForVerification != null) { await ShownForVerification(window); await window.Applying; return window.Result; }
#endif
        using var closing = cancel.Register(() => window.Dispatcher.BeginInvoke(() => { if (window.Applying.IsCompleted && window.IsVisible) window.Close(); }));
        window.ShowDialog();
        await window.Applying;
        return window.Result;
    }

    DownloadChangeWindow(string title, string heading, string[] rows, Func<CancellationToken, Task<Outcome>> applyAction)
    {
        this.applyAction = applyAction;
        Title = title; Width = 540; MinWidth = 380;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 40);
        SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = true; Topmost = true;
        var body = new DockPanel();
        var surface = new Border { Background = MainWindow.Tint(), Padding = new Thickness(20), Child = body };
        Content = surface;

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = heading, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        top.Children.Add(McpReview.Origin(McpReview.Asked));
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);

        var bottom = new StackPanel();
        bottom.Children.Add(result);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        apply.Style = cancel.Style = Application.Current?.TryFindResource("JobAction") as Style;
        apply.Click += (_, _) => ApplyNow();
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(apply); buttons.Children.Add(cancel);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);

        // #239: bounded ScrollViewer so long batches never push Apply/Cancel off-screen.
        var list = new StackPanel();
        foreach (string line in rows)
            list.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height * 0.45)
        };
        body.Children.Add(scroll);

        AuxiliaryWindows.Prepare(this, surface);
        Loaded += (_, _) => cancel.Focus();
        Closing += (_, e) => { if (!Applying.IsCompleted) e.Cancel = true; };
    }

    void ApplyNow()
    {
        if (!apply.IsEnabled || Result != null) return;
        Applying = ApplyAsync();
    }

    async Task ApplyAsync()
    {
        apply.IsEnabled = false;
        try
        {
            // #226: the request expired (no answer in time, or the caller left): nothing is dispatched.
            Result = expiry.IsCancellationRequested
                ? new Outcome("Not applied", "The request expired before Apply; nothing was changed.", null)
                : await applyAction(CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
        {
            Result = new Outcome("Not applied", ex.Message, null);
        }
        result.Children.Clear();
        result.Children.Add(MaintenanceDialogParts.Callout(Result.State + ": " + Result.Detail, Result.Tone));
        apply.Visibility = Visibility.Collapsed;
        cancel.Content = "Close";
    }
}
