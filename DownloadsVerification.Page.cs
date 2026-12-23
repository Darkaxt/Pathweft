#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace FileExplorer;

// DL-18..DL-21, DL-27..DL-29: Downloads settings page verification using fake resolver answers and a scratch profile.
internal static partial class DownloadsVerification
{
    internal static async Task VerifyDownloadsPageAsync(MainWindow main, Action<bool, string> check)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string realPrefix = DownloadsSecrets.TargetPrefix;
        DownloadsSecrets.TargetPrefix = $"Pathweft/Downloads/Test/{Guid.NewGuid():N}/";
        var client = new DownloadsClient(scratch);
        var settings = new SettingsWindow(main) { ServicesDownloads = client };
        HiddenTrialPresentation.Prepare(settings);
        try
        {
            // Seed a 1.1.264 settings.json with an unknown field to verify backward compatibility and [JsonExtensionData].
            Directory.CreateDirectory(client.DownloadsDir);
            File.WriteAllText(client.SettingsPath, """
                {
                  "dir": "C:\\DownloadsTest",
                  "max_concurrent": 4,
                  "connections_per_server": 6,
                  "seeding": "ratio1",
                  "unknown_future_field": { "keep": true },
                  "engine": { "split": "12" }
                }
                """);
            client.Enabled = true;
            client.ResolverOverrideForVerification = (method, args) =>
            {
                string json = method switch
                {
                    "pathweft.engineOptions" => """
                        {
                          "options": [
                            { "name": "min-split-size", "type": "size", "default": "20M", "values": [], "description": "Friendly option", "group": "performance", "live": true },
                            { "name": "split", "type": "int", "default": "5", "values": [], "description": "Number of connections", "group": "performance", "live": true },
                            { "name": "file-allocation", "type": "enum", "default": "prealloc", "values": ["none", "prealloc", "trunc", "falloc"], "description": "File allocation method", "group": "general", "live": false }
                          ]
                        }
                        """,
                    "pathweft.checkOptions" => """{ "errors": { "split": "Must be between 1 and 16" } }""",
                    "pathweft.state" => """{ "restart": ["listen-port"], "refused": {}, "schedule": { "on": true, "until": "18:00" }, "notes": {} }""",
                    _ => "{}",
                };
                return Task.FromResult(JsonDocument.Parse(json).RootElement.Clone());
            };

            settings.Show();
            settings.Body.Visibility = Visibility.Visible;
            settings.ShowPage(SettingsWindow.SettingsPage.Downloads);
            await settings.Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);

            var view = settings.DownloadsView;
            check(view != null && settings.DownloadsCard.IsVisible, "DL-18: Downloads page hosts DownloadsSettingsView");

            // Load catalogue and verify friendly options are excluded from Advanced (DL-19).
            var catalogue = await client.EngineOptionsAsync();
            view.LoadCatalogueForVerification(catalogue);
            check(catalogue.Length == 3 && view.AdvancedItemCountForVerification == 2,
                "DL-19: Advanced excludes friendly engine options (min-split-size) and lists the remaining options");

            view.AdvancedFilterForVerification.Text = "alloc";
            await settings.Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(view.AdvancedItemCountForVerification == 1, "DL-19: Advanced filter narrows the option list");
            view.AdvancedFilterForVerification.Text = "";

            // CheckOptionsAsync returns the refusal message.
            var errs = await client.CheckOptionsAsync(new Dictionary<string, string> { ["split"] = "99" }, "engine");
            check(errs.TryGetValue("split", out var errMsg) && errMsg.Contains("16"), "DL-19: CheckOptionsAsync returns engine refusal message");

            // StateAsync parses restart list and active schedule.
            var st = await client.StateAsync();
            check(st.Restart.SequenceEqual(["listen-port"]) && st.Schedule.On && st.Schedule.Until == "18:00",
                "DL-18, DL-27: StateAsync parses restart-needed options and active schedule");

            // Saving merges into settings.json without losing unknown_future_field or engine.split.
            view.UnpackBoxForVerification.IsChecked = true;
            view.UnpackBoxForVerification.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            view.UnpackRecycleBoxForVerification.IsChecked = true;
            view.UnpackRecycleBoxForVerification.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            string raw = File.ReadAllText(client.SettingsPath);
            check(raw.Contains("\"unknown_future_field\"") && raw.Contains("\"split\"") && raw.Contains("\"recycle\": true"),
                "DL-18, DL-29: saving merges into settings.json preserving unknown fields and engine values");

            // Folders by type seeds 7 default rules when first enabled (DL-28).
            view.FoldersByTypeBoxForVerification.IsChecked = true;
            view.FoldersByTypeBoxForVerification.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var afterRules = client.ReadSettingsMerged();
            check(afterRules.Folders.Enabled && afterRules.Folders.Rules.Count == 7 && afterRules.Folders.Rules.Any(r => r.Name == "Torrents" && r.Types.Contains("torrent")),
                "DL-28: turning on Folders by type seeds the 7 default rules including Torrents");

            // Credential Manager helper uses the test prefix and cleans up (DL-20, DL-21).
            DownloadsSecrets.Save(DownloadsSecrets.ProxyTarget, "u", "p");
            check(DownloadsSecrets.Saved(DownloadsSecrets.ProxyTarget), "DL-20: proxy password saved to test Credential Manager target");
            DownloadsSecrets.Remove(DownloadsSecrets.ProxyTarget);
            check(!DownloadsSecrets.Saved(DownloadsSecrets.ProxyTarget), "DL-20: proxy password removed from test Credential Manager target");
        }
        finally
        {
            DownloadsSecrets.TargetPrefix = realPrefix;
            settings.Close();
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }
}
#endif
