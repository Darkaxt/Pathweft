using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// DL-08: MCP read tools (downloads_list, download_status) and write tools (download_add, download_pause,
// download_resume, download_remove, downloads_set_limits) through Pathweft's MCP review window.
internal static partial class McpTools
{
    internal static DownloadsClient McpDownloadsClient = DownloadsClient.Shared;

    static object DownloadsOff() => new
    {
        enabled = false,
        status = "Downloads is off in Pathweft (Settings > Services > Downloads)."
    };

    static async Task<object> DownloadsList(CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        var items = await McpDownloadsClient.ListAllAsync(cancel)
            ?? throw new InvalidOperationException(McpDownloadsClient.LastError ?? "The Pathweft downloads service is not running.");
        var rows = items.Select(i => new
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
        return new { enabled = true, status = $"{rows.Length} download{(rows.Length == 1 ? "" : "s")}.", count = rows.Length, rows };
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

    static async Task<object> DownloadReviewWrite(string title, string summary, string[] rows, Func<CancellationToken, Task<object>> apply, CancellationToken cancel)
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

    static async Task<object> DownloadAdd(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string single = arguments.Text("url", max: 8192);
        string[] urls = arguments.Paths("urls", 64);
        string torrent = arguments.Text("torrent", max: 32767);
        string folder = arguments.Text("folder", max: 32767);
        if (folder != null) folder = FullPath(folder);
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(single)) list.Add(single.Trim());
        if (urls != null) list.AddRange(urls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()));
        if (torrent != null) torrent = FullPath(torrent);
        if (list.Count == 0 && torrent == null) throw new ArgumentException("Give url, urls or torrent.");

        var opts = folder != null ? new Dictionary<string, string> { ["dir"] = folder } : null;
        var rows = new List<string>();
        foreach (var u in list) rows.Add("Add URL: " + u);
        if (torrent != null) rows.Add("Add torrent: " + torrent);
        if (folder != null) rows.Add("Folder: " + folder);

        return await DownloadReviewWrite("Add download — Pathweft", "Add download?", rows.ToArray(), async ct =>
        {
            var gids = new List<string>();
            foreach (var u in list)
            {
                string gid = await McpDownloadsClient.AddUriAsync(u, opts, ct);
                if (!string.IsNullOrEmpty(gid)) gids.Add(gid);
            }
            if (torrent != null)
            {
                string gid = await McpDownloadsClient.AddTorrentFileAsync(torrent, opts, ct);
                if (!string.IsNullOrEmpty(gid)) gids.Add(gid);
            }
            return new { ids = gids.ToArray() };
        }, cancel);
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
            if (all) await McpDownloadsClient.PauseAllAsync(ct);
            else await McpDownloadsClient.PauseAsync(id, ct);
            return new { paused = all ? "all" : id };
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
            if (all) await McpDownloadsClient.UnpauseAllAsync(ct);
            else await McpDownloadsClient.UnpauseAsync(id, ct);
            return new { resumed = all ? "all" : id };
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
            var item = await McpDownloadsClient.TellStatusAsync(id, ct);
            if (item != null && item.Status is "active" or "waiting" or "paused")
                await McpDownloadsClient.RemoveAsync(id, ct);
            await McpDownloadsClient.RemoveResultAsync(id, ct);
            if (deleteFiles && item != null)
            {
                foreach (string file in item.Files)
                {
                    try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    string ctrl = file + ".aria2";
                    try { if (File.Exists(ctrl)) File.Delete(ctrl); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            return new { removed = id, deleted_files = deleteFiles };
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
            if (id == null) await McpDownloadsClient.ChangeGlobalOptionAsync(opts, ct);
            else await McpDownloadsClient.ChangeOptionAsync(id, opts, ct);
            return new { id, options = opts };
        }, cancel);
    }
}

// DL-08: review window for MCP download write tools. Nothing changes until Apply is pressed.
internal sealed class DownloadChangeWindow : Window
{
    internal sealed record Outcome(string State, string Detail, object After);
    readonly Func<CancellationToken, Task<object>> applyAction;
    readonly StackPanel result = new();
    readonly Button apply = new() { Content = "Apply", MinHeight = 34, MinWidth = 110, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button cancel = new() { Content = "Cancel", MinHeight = 34, MinWidth = 92, IsCancel = true, IsDefault = true };
    internal Outcome Result { get; private set; }
    internal Task Applying { get; private set; } = Task.CompletedTask;
#if DEBUG
    internal static Func<DownloadChangeWindow, Task> ShownForVerification;
    internal Task ApplyForVerification() { ApplyNow(); return Applying; }
#endif

    internal static async Task<Outcome> Ask(string title, string heading, string[] rows, Func<CancellationToken, Task<object>> applyAction, CancellationToken cancel)
    {
        var window = new DownloadChangeWindow(title, heading, rows, applyAction);
#if DEBUG
        if (ShownForVerification != null) { await ShownForVerification(window); await window.Applying; return window.Result; }
#endif
        using var closing = cancel.Register(() => window.Dispatcher.BeginInvoke(() => { if (window.Applying.IsCompleted && window.IsVisible) window.Close(); }));
        window.ShowDialog();
        await window.Applying;
        return window.Result;
    }

    DownloadChangeWindow(string title, string heading, string[] rows, Func<CancellationToken, Task<object>> applyAction)
    {
        this.applyAction = applyAction;
        Title = title; Width = 540; MinWidth = 380; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = true; Topmost = true;
        var body = new StackPanel();
        var surface = new Border { Background = MainWindow.Tint(), Padding = new Thickness(20), Child = body };
        Content = surface;
        body.Children.Add(new TextBlock { Text = heading, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        body.Children.Add(McpReview.Origin(McpReview.Asked));
        foreach (string line in rows)
            body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
        body.Children.Add(result);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        apply.Style = cancel.Style = Application.Current?.TryFindResource("JobAction") as Style;
        apply.Click += (_, _) => ApplyNow();
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(apply); buttons.Children.Add(cancel);
        body.Children.Add(buttons);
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
            var after = await applyAction(CancellationToken.None);
            Result = new Outcome("Confirmed", "Applied.", after);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
        {
            Result = new Outcome("Not applied", ex.Message, null);
        }
        apply.Visibility = Visibility.Collapsed;
        cancel.Content = "Close";
    }
}
