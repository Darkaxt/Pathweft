#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

// SETTINGS-01..SETTINGS-04: verification scenario for the grouped Settings window, search, one-place services and five-page reset.
public partial class MainWindow
{
    internal static async Task VerifySettingsAsync(MainWindow main, Action<bool, string> check)
    {
        async Task Settle(Window w) => await w.Dispatcher.InvokeAsync(w.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var settings = new SettingsWindow(main);
        async Task WaitMark(Func<bool> marked)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < deadline && !marked())
            {
                await Settle(settings);
                if (marked()) return;
                await Task.Delay(25);
            }
            await Settle(settings);
        }
        HiddenTrialPresentation.Prepare(settings);
        settings.Show();
        settings.Body.Visibility = Visibility.Visible;
        await Settle(settings);
        try
        {
            // SETTINGS-01: groups and pages in order, no Services page.
            string[] expectedOrder =
            [
                "General:Appearance", "General:Layout", "General:Windows", "General:Start menu", "General:Notices",
                "Files:Browsing", "Files:Previews", "Files:Transfers", "Files:File index", "Files:Tags and history",
                "Internet:Downloads", "Internet:Network monitor", "Internet:Network alerts", "Internet:Network recording", "Internet:Network protect", "Internet:Control D",
                "Hardware:Thermals", "Hardware:Laptop", "Hardware:Lights",
                "Automation:Actions", "Automation:Automation",
                "Pathweft:Data and reset", "Pathweft:About",
            ];
            var actualOrder = settings.PageEntries.Select(e => $"{e.Group}:{e.Title}").ToArray();
            check(actualOrder.SequenceEqual(expectedOrder), "SETTINGS-01: pages and groups match the specification order: " + string.Join(", ", actualOrder));
            check(settings.FindName("ServicesCard") == null, "SETTINGS-01: ServicesCard is removed");

            // SETTINGS-01: every named control of 1.1.264's window (except the removed Services/old-card names) still exists once.
            string[] preservedNames =
            [
                "AppearanceCard", "ResetAppearance", "ThemeGlass", "ThemeNative", "NativeOptions", "ThemeSystem", "ThemeLight", "ThemeDark",
                "WindowsAccentBox", "GlassOptions", "BdAcrylic", "BdMica", "BdSolid", "OpacityText", "OpacitySlider", "BgChoose", "BgNone",
                "BgOpacityText", "BgOpacitySlider", "BgBlurText", "BgBlurSlider", "BgBrightText", "BgBrightSlider", "CustomAccentRow",
                "AccentHex", "Swatches", "CustomAccentPicker", "Wheel", "WheelShade", "WheelMark", "ValueSlider", "AccentPreview",
                "StrengthText", "StrengthSlider", "AnimationsBox",
                "RowCompact", "RowNormal", "RowRoomy", "Text100", "Text115", "Text130", "Text150",
                "ScaleSidebarText", "ScaleSidebar", "ScaleTabsText", "ScaleTabs", "ScalePathText", "ScalePath", "ScaleListText", "ScaleList",
                "SinglePaneBox", "CloseEmptyPaneBox", "StatsBox", "StatsCompactBox",
                "HiddenBox", "ShortcutFoldersBox", "SmoothScrollBox", "AutoscrollBox", "AutoscrollUpDownBox",
                "ItemTipsBox", "TipDelayText", "TipDelaySlider", "TemplatesOpen", "TemplatesBrowse", "TemplatesFolderText",
                "TemplatesHideExtBox", "TemplatesHideDigitsBox", "TemplatesVariablesBox", "HashLimitText", "HashLimitSlider",
                "HashCacheText", "HashCacheSlider", "HashCacheClear", "HashCacheUsed", "MenuOwn", "MenuWin",
                "EditorBox", "PreviewModulesPanel", "SwitchKeysChoose", "SwitchKeysRemove", "SwitchKeysText", "GamePicturesClear", "GamePicturesUsed", "ArchiveWorkingCopiesButton",
                "TransfersCard", "ResetTransfers", "VerifyBox", "SafeOverwriteBox", "ParallelBox", "DeleteSoundBox",
                "DefaultBox", "FolderIntegrationStatus", "RestoreFolderHandlers", "FolderRouteRows", "AddFolderRoute", "ApplyFolderRoutes",
                "ReloadFolderRoutes", "OpenFolderRoutesJson", "FolderRoutesStatus", "WinEBox", "WinEStatus", "TrayBox", "StartupBox",
                "StartupStatus", "AdminAtStartBox", "AdminAtStartStatus", "ActivityBox", "ActivityStatus",
                "StartMenuCard", "StartMenuBox", "StartMenuStatus", "StartMenuCopy", "StartMenuPageStatus", "StartMenuRows",
                "IndexChips", "IndexStatus", "IndexTiles", "IndexStores", "IndexAddFolder", "IndexRefresh", "IndexInstall", "IndexUninstall",
                "IndexActionStatus", "ContentIndexPanel", "ContentIndexStatus", "ContentTiles", "ContentScopes", "ContentScopeAdd",
                "ArchivePanel", "ArchiveMessage", "ArchiveTiles", "ArchiveChips", "ArchiveRows",
                "NetworkServiceStatus", "NetworkServiceChips", "NetworkServiceDetails", "NetworkCaptureTiles", "NetworkWritingHeading",
                "NetworkWritingTiles", "NetworkDatabaseLimit", "NetworkDatabaseUsed", "NetworkDatabaseBar", "NetworkDatabaseTiles",
                "NetworkHistoryRows", "NetworkSeenTiles", "NetworkProtectPanel", "NetworkProtectChips", "NetworkProtectMessage",
                "NetworkProtectTiles", "NetworkMovePanel", "NetworkMoveChips", "NetworkMoveWhen", "NetworkMoveCounts",
                "NetworkServiceRefresh", "NetworkServiceOpen", "NetworkServiceActionStatus",
                "HardwareServiceStatus", "HardwareServiceChips", "HardwareServiceTiles",
                "ControlDBox", "ControlDToken", "ControlDSave", "ControlDRemove", "ControlDCheck", "ControlDChips", "ControlDEndpointBox", "ControlDDaysBox",
                "ThermalsCard", "ThermalsRows", "LaptopCard", "LaptopHost", "LightsCard", "LightsHost", "AmbientHost",
                "ActionsCard", "ActionRows", "AddAction", "OpenActionsJson", "ActionsStatus", "AutomationCard", "AutomationPage",
                "HistoryStatus", "ClearHistory", "OperationsStatus", "ClearOperations", "NotesStatus", "StaleNotes", "PruneNotes",
                "DataLocation", "SettingsLocation", "ChangeDataLocation", "StorageStatus", "ResetAll",
                "AboutCard", "AboutText", "SearchHelp", "OpenSettingsFolder", "UpdateCheck", "UpdateStatus",
            ];
            var missing = preservedNames.Where(n => settings.FindName(n) == null).ToArray();
            check(missing.Length == 0, "SETTINGS-01: every named control of 1.1.264 still exists: missing " + string.Join(", ", missing));

            // S7, S11, S12: Tab style has no 140px cap, RestoreFolderHandlers uses Tab, and accent swatches are named Buttons.
            var tabStyle = (Style)settings.FindResource("Tab");
            check(double.IsPositiveInfinity(settings.RestoreFolderHandlers.MaxWidth) && ReferenceEquals(settings.RestoreFolderHandlers.Style, tabStyle),
                "S7/S12: RestoreFolderHandlers uses shared Tab style with no 140px MaxWidth cap");
            var swatches = settings.Swatches.Children.OfType<Button>().ToArray();
            check(swatches.Length == settings.Swatches.Children.Count && swatches.Length > 0
                && swatches.All(b => !string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(b))),
                "S11: accent colour swatches are keyboard-focusable Buttons with AutomationProperties.Name");
            var firstSwatch = swatches[0];
            firstSwatch.Focus(); await Settle(settings);
            var focusRing = firstSwatch.Template?.FindName("FocusRing", firstSwatch) as Border;
            check(focusRing != null && (!firstSwatch.IsKeyboardFocused || !ReferenceEquals(focusRing.BorderBrush, System.Windows.Media.Brushes.Transparent)),
                "S11: focused accent swatch shows its outer FocusRing border");

            // SETTINGS-03: one place per setting.
            check(settings.StartMenuBox.IsDescendantOf(settings.StartMenuCard)
                && settings.IndexChips.IsDescendantOf(settings.IndexCard)
                && settings.NetworkServiceChips.IsDescendantOf(settings.NetworkCard)
                && settings.HardwareServiceChips.IsDescendantOf(settings.ThermalsCard)
                && settings.ControlDBox.IsDescendantOf(settings.ControlDCard)
                && settings.DownloadsHost.IsDescendantOf(settings.DownloadsCard),
                "SETTINGS-03: each service and the Start menu switch live on their own page");

            // Entry points open the right page.
            settings.SelectStorage(); await Settle(settings);
            check(settings.CurrentPage == SettingsWindow.SettingsPage.Data && settings.DataCard.IsVisible, "SETTINGS-01: SelectStorage opens Data and reset");
            settings.SelectThermals(); await Settle(settings);
            check(settings.CurrentPage == SettingsWindow.SettingsPage.Thermals && settings.ThermalsCard.IsVisible, "SETTINGS-01: SelectThermals opens Thermals");
            settings.ShowPage(SettingsWindow.SettingsPage.StartMenu); await Settle(settings);
            check(settings.CurrentPage == SettingsWindow.SettingsPage.StartMenu && settings.StartMenuCard.IsVisible, "SETTINGS-01: ShowPage opens Start menu");

            // SETTINGS-02: search by label, tooltip, late-built page, and no-match message.
            settings.SettingsSearchBox.Text = "hidden";
            await Settle(settings);
            var labelHits = settings.SearchResultsForVerification;
            check(labelHits.Any(h => h.Page == SettingsWindow.SettingsPage.Browsing && ReferenceEquals(h.Element, settings.HiddenBox)),
                "SETTINGS-02: searching a label word finds HiddenBox on Browsing");

            settings.SettingsSearchBox.Text = "Shift+Delete";
            await Settle(settings);
            var tipHits = settings.SearchResultsForVerification;
            check(tipHits.Any(h => h.Page == SettingsWindow.SettingsPage.Transfers && ReferenceEquals(h.Element, settings.DeleteSoundBox)),
                "SETTINGS-02: searching a tooltip word finds DeleteSoundBox on Transfers");

            settings.SettingsSearchBox.Text = "RTSS";
            await Settle(settings);
            var lateHits = settings.SearchResultsForVerification;
            check(lateHits.Any(h => h.Page == SettingsWindow.SettingsPage.Thermals),
                "SETTINGS-02: searching a late-built page word finds Thermals");

            settings.OpenSearchResult(labelHits.First(h => ReferenceEquals(h.Element, settings.HiddenBox)));
            await WaitMark(() => ReferenceEquals(settings.LastHighlightedForVerification, settings.HiddenBox));
            check(settings.CurrentPage == SettingsWindow.SettingsPage.Browsing && ReferenceEquals(settings.LastHighlightedForVerification, settings.HiddenBox),
                "SETTINGS-02: choosing a result opens its page and marks the control");

            settings.SettingsSearchBox.Text = "row height";
            await Settle(settings);
            var rowHeightHits = settings.SearchResultsForVerification;
            check(rowHeightHits.Any(h => h.Page == SettingsWindow.SettingsPage.Layout),
                "SETTINGS-02: searching a plain row label ('row height') finds the Layout page");

            settings.SettingsSearchBox.Text = "RTSS refresh rate";
            await Settle(settings);
            var hiddenHits = settings.SearchResultsForVerification;
            var hiddenHit = hiddenHits.FirstOrDefault(h => h.Page == SettingsWindow.SettingsPage.Thermals);
            check(hiddenHit != null, "SETTINGS-02: searching a hidden setting under an off switch finds it on Thermals");
            if (hiddenHit != null)
            {
                settings.OpenSearchResult(hiddenHit);
                await WaitMark(() => settings.LastHighlightedForVerification is CheckBox cb && (cb.Content as string) == "RTSS on-screen display");
                check(settings.LastHighlightedForVerification is CheckBox cb && (cb.Content as string) == "RTSS on-screen display",
                    "SETTINGS-02: choosing a hidden setting marks the switch that reveals it");
            }

            settings.SettingsSearchBox.Text = "zzzzno-such-setting-xyz";
            await Settle(settings);
            check(settings.SettingsSearchEmpty.Visibility == Visibility.Visible && settings.SearchResultsForVerification.Count == 0,
                "SETTINGS-02: nothing found shows 'No setting found'");

            settings.SettingsSearchBox.Text = "";
            await Settle(settings);
            check(settings.SettingsCategories.Visibility == Visibility.Visible && settings.SettingsSearchResults.Visibility == Visibility.Collapsed,
                "SETTINGS-02: clearing search restores the grouped page list");

            settings.VerifyButtons896(check);

            // SETTINGS-04: five reset key lists + PackagesKeys cover all resettable keys, none twice.
            var fivePages = SettingsWindow.AppearanceKeys
                .Concat(SettingsWindow.LayoutKeys)
                .Concat(SettingsWindow.BrowsingKeys)
                .Concat(SettingsWindow.PreviewsKeys)
                .Concat(SettingsWindow.TransfersKeys)
                .Concat(SettingsWindow.PackagesKeys)
                .ToArray();
            var defaults = Settings.DefaultKeys.ToHashSet();
            check(fivePages.Distinct().Count() == fivePages.Length
                && fivePages.All(defaults.Contains)
                && defaults.All(k => fivePages.Contains(k) || SettingsWindow.NotReset.Contains(k)),
                "SETTINGS-04: the five page reset lists plus PackagesKeys cover every resettable setting once");
            if (Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 } pictures)
            {
                Directory.CreateDirectory(pictures);
                Notices.NoticeSettings.Write(new Notices.NoticeData(On: true));
                Macros.MacroStore.Write(new(true, [new(0, [new(Macros.MacroEventKind.KeyDown, 0, 0x41), new(Macros.MacroEventKind.KeyUp, 50, 0x41)])]));
                settings.MacrosHost.Content = null;
                settings.NoticesHost.Content = null; // built anew with the switch on
                Overlay.OsdSettings.Update(c => c with { Enabled = true });
                foreach (var page in settings.PageEntries)
                {
                    settings.ShowPage(page.Page);
                    await Settle(settings);
                    await Task.Delay(300); // pages that read their service first
                    await Settle(settings);
                    await S1Verification.Snapshot(settings, pictures, "settings-" + page.Page);
                    MainWindow.WholePagePicture(settings, "settings-whole-" + page.Page);
                }
                settings.ShowPage(SettingsWindow.SettingsPage.Appearance);
                settings.SettingsSearchBox.Text = "color";
                await Settle(settings);
                await S1Verification.Snapshot(settings, pictures, "settings-search");
                settings.SettingsSearchBox.Text = "";
                Notices.NoticeSettings.Write(new Notices.NoticeData());
                Macros.MacroStore.Write(new(false, []));
                Overlay.OsdSettings.Update(c => c with { Enabled = false });
            }
        }
        finally
        {
            settings.Close();
        }
        await DownloadsVerification.VerifyDownloadsPageAsync(main, check);

        // DL-29: with a window, an archive is unpacked as a transfer.
        string work = Path.Combine(Settings.Dir, "unpack-" + Guid.NewGuid().ToString("N")), source = Path.Combine(work, "source"), zip = Path.Combine(work, "pack.zip"), target = Path.Combine(work, "pack");
        Directory.CreateDirectory(Path.Combine(source, "inner"));
        File.WriteAllText(Path.Combine(source, "one.txt"), "one");
        File.WriteAllText(Path.Combine(source, "inner", "two.txt"), "two");
        System.IO.Compression.ZipFile.CreateFromDirectory(source, zip);
        var unpacked = await new DownloadUnpack(new DownloadsClient(work), main).ExtractArchiveAsync(zip, target, CancellationToken.None);
        check(unpacked.Succeeded && File.ReadAllText(Path.Combine(target, "one.txt")) == "one" && File.ReadAllText(Path.Combine(target, "inner", "two.txt")) == "two", "DL-29 a downloaded archive is unpacked through the Transfers panel, folders kept: " + unpacked.Note);
        Directory.Delete(work, true);
    }
}
#endif
