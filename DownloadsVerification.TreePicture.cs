#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// docs/DOWNLOADS-TORRENTS.md, TORR-04: a torrent on the Downloads page, closed and open, as pictures to look at.
internal static partial class DownloadsVerification
{
    static async Task TreePictureAsync(string dir, Action<bool, string> check)
    {
        string pictures = Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") ?? dir;
        Directory.CreateDirectory(dir);
        const string name = "A collection with a rather long name, volumes 1 to 12, complete and in the best quality there is";
        object File(int n, string path, long done, bool paused = false, string error = null, bool delivered = true) => new
        {
            index = n.ToString(), path = $"D:/Downloads/{name}/{path}", name = path, length = "734003200", completedLength = done.ToString(), paused, priority = "normal", error, delivered,
        };
        object[] files =
        [
            File(1, "Volume 1/Disc 1/01 - Opening.mkv", 734003200), File(2, "Volume 1/Disc 1/02 - A chapter with a long name of its own that goes on for quite a while.mkv", 367001600),
            File(3, "Volume 1/Notes.pdf", 0, paused: true), File(4, "Volume 2/01 - The second volume.mkv", 734003200, error: "Not enough space on the disk", delivered: false), File(5, "Read me.txt", 734003200),
        ];
        object Plain(string gid, string file) => new { gid, status = "waiting", dir = "D:/Downloads", totalLength = "52428800", completedLength = "0", pathweftFiles = new { count = 1, selectedCount = 1, first = new { index = "1", path = $"D:/Downloads/{file}", length = "52428800", completedLength = "0", uris = Array.Empty<object>() } } };
        var client = new DownloadsClient(dir);
        client.RpcReadOverrideForVerification = (method, _) => Task.FromResult<JsonElement?>(method switch
        {
            "aria2.tellActive" => Json(new[] { new { gid = TreeGid, status = "active", dir = "D:/Downloads", infoHash = TreeHash, bittorrent = new { info = new { name } }, totalLength = "9999999999", completedLength = "1908408320", downloadSpeed = "4194304", pathweftFiles = new { count = 40, selectedCount = 5, selected = files } } }),
            "aria2.tellWaiting" => Json(new[] { Plain("00000000000000b0", "Another download.zip"), Plain("00000000000000b1", "And one more.iso") }),
            "aria2.tellStatus" => Json(new { gid = TreeGid, status = "active", dir = "D:/Downloads", infoHash = TreeHash, bittorrent = new { info = new { name } }, totalLength = "9999999999", completedLength = "1908408320" }),
            _ => Json(Array.Empty<object>()),
        });
        client.ResolverOverrideForVerification = (_, _) => Task.FromResult(Json(new { jobs = Array.Empty<object>(), notes = new { }, torrents = new { }, torboxSets = new { } }));
        client.ServiceProcessRunningForVerification = true;
        client.Enabled = true;
        var look = (Settings.NativeTheme, Settings.NativeMode);
        var (panel, window) = DownloadsPageShown(client);
        window.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Palette.E8E8E8"); // as the main window has it
        try
        {
            panel.CloseDetailsForVerification();
            await panel.RefreshDownloadsAsync();
            var list = panel.DownloadsListForVerification;
            var rows = panel.DownloadsRowsForVerification;
            await Picture(window, Path.Combine(pictures, "downloads-torrent-closed.png"));
            // Every folder open.
            for (int n = 0; n < rows.Count; n++)
            {
                if (rows[n].Gid.StartsWith("00000000000000b", StringComparison.Ordinal)) continue;
                list.SelectedItem = rows[n];
                panel.TreeKeyForVerification(Key.Right);
            }
            list.SelectedItem = rows.First(r => r.Gid == TreeGid + "#3");
            await Picture(window, Path.Combine(pictures, "downloads-torrent-open.png"));
            check(rows.Count == 11, "TORR-04 a torrent with every folder open is one row for each folder and file: " + string.Join(" | ", rows.Select(r => r.Name)));
            panel.OpenDetailsForVerification();
            await panel.RefreshDownloadDetailsAsync();
            await Picture(window, Path.Combine(pictures, "downloads-torrent-file-details.png"));
            panel.CloseDetailsForVerification();
            foreach (string mode in new[] { "light", "dark" })
            {
                (Settings.NativeTheme, Settings.NativeMode) = (true, mode);
                Appearance.Apply();
                ((Grid)window.Content).Background = new SolidColorBrush(Appearance.Background);
                await Picture(window, Path.Combine(pictures, $"downloads-torrent-{mode}.png"));
            }
        }
        finally
        {
            window.Close();
            (Settings.NativeTheme, Settings.NativeMode) = look;
            Appearance.Apply();
        }
    }
}
#endif
