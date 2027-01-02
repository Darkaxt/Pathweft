using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

// DL-24: one file row in Details > Files.
internal sealed class DownloadFileRow : INotifyPropertyChanged
{
    public int Index { get; init; }
    public long Length { get; set; }
    public string Name { get; init; }
    bool selected;
    string sizeText, progressText;

    public bool Selected { get => selected; set { if (selected == value) return; selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); } }
    public string SizeText { get => sizeText; set { if (sizeText == value) return; sizeText = value; PropertyChanged?.Invoke(this, new(nameof(SizeText))); } }
    public string ProgressText { get => progressText; set { if (progressText == value) return; progressText = value; PropertyChanged?.Invoke(this, new(nameof(ProgressText))); } }
    public event PropertyChangedEventHandler PropertyChanged;
}

// DL-24, DL-26: Files and Options tabs of the Downloads details pane.
internal sealed partial class PerformancePanel
{
    readonly ListView detailsFilesList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ObservableCollection<DownloadFileRow> detailsFileRows = new();
    readonly TextBlock detailsFilesMessage = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button detailsFilesApply = new() { Content = "Apply", Visibility = Visibility.Collapsed };
    string detailsFilesGid;
    bool detailsFilesDirty, detailsFilesLoading, detailsFilesChooseMode, detailsFilesRead, detailsFilesSending;

    // Options tab controls
    readonly Dictionary<string, TextBox> optBoxes = new(StringComparer.Ordinal);
    readonly Dictionary<string, TextBlock> optErrors = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> optLoaded = new(StringComparer.Ordinal);
    ComboBox optPieceOrder;
    TextBlock optPieceOrderError;
    StackPanel optTorrentSection;
    Button optApplyBtn;
    TextBlock optStatus;
    string detailsOptionsGid;

    void BuildDetailsFilesTab()
    {
        detailsFilesRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        detailsFilesRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(DownloadFileRow.Selected)) { Mode = BindingMode.TwoWay });
        check.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(DownloadFileRow.Name)));
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { CellTemplate = new DataTemplate { VisualTree = check }, Width = 48 });
        view.Columns.Add(new GridViewColumn { Header = "File", CellTemplate = TextCell(nameof(DownloadFileRow.Name)), Width = 340 });
        view.Columns.Add(new GridViewColumn { Header = "Size", CellTemplate = TextCell(nameof(DownloadFileRow.SizeText)), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Progress", CellTemplate = TextCell(nameof(DownloadFileRow.ProgressText)), Width = 110 });
        detailsFilesList.View = view;
        detailsFilesList.ItemsSource = detailsFileRows;
        AutomationProperties.SetName(detailsFilesList, "Download files");
        ClickToCopy.Attach(detailsFilesList);
        detailsFilesRoot.Children.Add(detailsFilesList);

        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        detailsFilesApply.Does("change.take").SetResourceReference(StyleProperty, "AuxiliaryAction");
        detailsFilesApply.Tag = "on";
        detailsFilesApply.Click += async (_, _) => await RunDownloadsCommandAsync(ApplyDetailsFilesAsync);
        DockPanel.SetDock(detailsFilesApply, Dock.Right);
        footer.Children.Add(detailsFilesApply);
        detailsFilesMessage.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        footer.Children.Add(detailsFilesMessage);
        Grid.SetRow(footer, 1);
        detailsFilesRoot.Children.Add(footer);
    }

    async Task RefreshDetailsFilesTabAsync(string gid, string key, long seq)
    {
        var snapshot = await DownloadsClientInstance.GetFilesChoiceAsync(gid);
        if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, key, StringComparison.Ordinal)) return;

        detailsFilesRead = snapshot.HasValue;
        if (snapshot is not { } current)
        {
            // Do not turn unread state into permission to apply or erase a draft.
            detailsFilesApply.IsEnabled = false;
            return;
        }
        var (held, files) = current;
        bool switched = !string.Equals(detailsFilesGid, gid, StringComparison.Ordinal);
        if (switched || detailsFilesChooseMode != held)
        {
            detailsFilesGid = gid;
            detailsFilesDirty = false;
            detailsFileRows.Clear();
        }
        var row = downloadsList.SelectedItem as DownloadRow;
        detailsFilesChooseMode = held;

        // The engine's bytes of a file can all be there and not at its place.
        var chosen = (row?.Engine.TorrentFiles ?? []).ToDictionary(f => f.Index);
        string Progress(DownloadFileEntry f) => chosen.GetValueOrDefault(f.Index) is { State: not "complete" } own
            ? $"{(own.Length > 0 ? DownloadItem.Percent(own.Done, own.Length) : 0):0.#}%" + (own.State == "error" ? " · Error" : "") : $"{f.Progress:0.#}%";

        detailsFilesLoading = true;
        try
        {
            bool Selected(DownloadFileEntry f) => !held && f.Selected;
            if (!detailsFileRows.Select(f => f.Index).SequenceEqual(files.Select(f => f.Index)))
            {
                var draft = detailsFilesDirty ? detailsFileRows.ToDictionary(f => f.Index, f => f.Selected) : null;
                detailsFileRows.Clear();
                string baseDir = row?.Engine.Dir ?? "";
                foreach (var f in files)
                {
                    string display = RelativeTorrentPath(f.Path, baseDir, f.Index);
                    var fr = new DownloadFileRow
                    {
                        Index = f.Index,
                        Name = display,
                        Selected = draft != null && draft.TryGetValue(f.Index, out bool ticked) ? ticked : Selected(f),
                        Length = f.Length,
                        SizeText = f.Length > 0 ? MainWindow.Fmt(f.Length) : "—",
                        ProgressText = Progress(f)
                    };
                    fr.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(DownloadFileRow.Selected) && !detailsFilesLoading)
                        {
                            detailsFilesDirty = true;
                            UpdateFilesApplyState();
                        }
                    };
                    detailsFileRows.Add(fr);
                }
            }
            else
            {
                for (int i = 0; i < files.Length; i++)
                {
                    detailsFileRows[i].SizeText = files[i].Length > 0 ? MainWindow.Fmt(files[i].Length) : "—";
                    detailsFileRows[i].ProgressText = Progress(files[i]);
                    detailsFileRows[i].Length = files[i].Length;
                    if (!detailsFilesDirty) detailsFileRows[i].Selected = Selected(files[i]);
                }
            }
        }
        finally { detailsFilesLoading = false; }
        UpdateFilesApplyState();
    }

    void UpdateFilesApplyState()
    {
        int chosen = detailsFileRows.Count(r => r.Selected);
        bool showBtn = detailsFilesDirty || detailsFilesChooseMode;
        detailsFilesApply.Visibility = showBtn ? Visibility.Visible : Visibility.Collapsed;
        detailsFilesApply.Content = !detailsFilesChooseMode ? "Apply"
            : chosen > 0 && chosen == detailsFileRows.Count ? "Start whole torrent" : "Start";
        detailsFilesApply.IsEnabled = detailsFilesRead && !detailsFilesSending && detailsFilesDirty && chosen > 0;
        string count = $"{chosen} selected · {MainWindow.Fmt(detailsFileRows.Where(r => r.Selected).Sum(r => r.Length))}";
        detailsFilesMessage.Text = detailsFilesChooseMode && chosen == 0 ? $"Awaiting file selection · {count}"
            : detailsFileRows.Count == 0 ? "" : count;
    }

    // DL-24: which files are fetched from now on; a magnet that waited for the choice starts.
    internal async Task ApplyDetailsFilesAsync()
    {
        if (!detailsFilesApply.IsEnabled || !detailsFilesDirty || string.IsNullOrEmpty(detailsFilesGid)
            || (downloadsList.SelectedItem as DownloadRow)?.Engine is not { AutoTorrentHeld: false } engine || engine.Gid != detailsFilesGid) return;
        int[] indices = [.. detailsFileRows.Where(r => r.Selected).Select(r => r.Index)];
        if (indices.Length == 0) return;
        string gid = detailsFilesGid;
        bool held = detailsFilesChooseMode;
        detailsFilesSending = true;
        detailsFilesList.IsEnabled = false;
        UpdateFilesApplyState();
        try
        {
            await DownloadsClientInstance.ChooseFilesAsync(gid, indices, held, expectedHeld: held);
            if (detailsFilesGid == gid) detailsFilesDirty = false;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { ShowDownloadsMessage(ex.Message); }
        finally
        {
            try { await RefreshDownloadsAsync(); }
            finally
            {
                detailsFilesSending = false;
                detailsFilesList.IsEnabled = true;
                UpdateFilesApplyState();
            }
        }
    }

    void BuildDetailsOptionsTab()
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 4) };

        void AddField(Panel host, string key, string does, string label, bool multiline = false, string tip = null)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lbl = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            g.Children.Add(lbl);

            var box = new TextBox { VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center, ToolTip = tip }.Does(does);
            box.SetResourceReference(StyleProperty, "AuxiliaryText");
            AutomationProperties.SetName(box, label);
            if (multiline) { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 48; box.MaxHeight = 84; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
            Grid.SetColumn(box, 1);
            g.Children.Add(box);

            var err = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
            err.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
            Grid.SetRow(err, 1);
            Grid.SetColumn(err, 1);
            g.Children.Add(err);

            optBoxes[key] = box;
            optErrors[key] = err;
            host.Children.Add(g);
        }

        AddField(stack, "max-download-limit", "change.options.download_limit_kb", "Download limit (KB/s)", tip: "0 = unlimited");
        AddField(stack, "max-upload-limit", "change.options.upload_limit_kb", "Upload limit (KB/s)", tip: "0 = unlimited");
        AddField(stack, "max-connection-per-server", "change.options.connections", "Connections", tip: "1–16 connections per server");
        AddField(stack, "referer", "change.options.referer", "Referer");
        AddField(stack, "user-agent", "change.options.user_agent", "User agent");
        AddField(stack, "header", "change.options.headers change.options.cookies", "Headers", multiline: true, tip: "One header per line (Name: value)");

        optTorrentSection = new StackPanel { Visibility = Visibility.Collapsed };
        AddField(optTorrentSection, "seed-ratio", "change.options.seed_ratio", "Seeding ratio", tip: "0.0 for no ratio limit");
        AddField(optTorrentSection, "seed-time", "change.options.seed_minutes", "Seeding time (minutes)", tip: "0 to stop seeding immediately");
        AddField(optTorrentSection, "bt-max-peers", "change.options.max_peers", "Max peers");

        // Piece order combo (bt-piece-selection-strategy)
        var pg = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var plbl = new TextBlock { Text = "Piece order", VerticalAlignment = VerticalAlignment.Center };
        plbl.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        pg.Children.Add(plbl);
        optPieceOrder = new ComboBox().Does("change.options.piece_order");
        optPieceOrder.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(optPieceOrder, "Piece order");
        foreach (var (text, order) in DownloadOptions.PieceOrders) optPieceOrder.Items.Add(new ComboBoxItem { Content = text, Tag = order });
        optPieceOrder.SelectedIndex = 0;
        Grid.SetColumn(optPieceOrder, 1);
        pg.Children.Add(optPieceOrder);
        optPieceOrderError = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        optPieceOrderError.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        Grid.SetRow(optPieceOrderError, 1);
        Grid.SetColumn(optPieceOrderError, 1);
        pg.Children.Add(optPieceOrderError);
        optTorrentSection.Children.Add(pg);
        stack.Children.Add(optTorrentSection);

        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        optApplyBtn = new Button { Content = "Apply", Tag = "on" };
        optApplyBtn.Does("change").SetResourceReference(StyleProperty, "AuxiliaryAction");
        optApplyBtn.Click += async (_, _) => await RunDownloadsCommandAsync(ApplyDetailsOptionsAsync);
        DockPanel.SetDock(optApplyBtn, Dock.Right);
        footer.Children.Add(optApplyBtn);
        optStatus = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        optStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        footer.Children.Add(optStatus);
        stack.Children.Add(footer);

        detailsOptionsRoot.Content = stack;
    }

    async Task RefreshDetailsOptionsTabAsync(string gid, string line, long seq)
    {
        if (string.Equals(detailsOptionsGid, gid, StringComparison.Ordinal)) return;
        var opts = await DownloadsClientInstance.GetOptionsAsync(gid);
        if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, line, StringComparison.Ordinal)) return;

        detailsOptionsGid = gid;
        optLoaded.Clear();
        ClearOptionErrors();
        optStatus.Text = "";

        var row = downloadsList.SelectedItem as DownloadRow;
        optTorrentSection.Visibility = row?.Engine.IsTorrent == true ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (key, box) in optBoxes)
        {
            string val = opts.TryGetValue(key, out string v) ? v : "";
            if (key is "max-download-limit" or "max-upload-limit")
                val = BytesLimitToKbpsText(val);
            optLoaded[key] = val;
            box.Text = val;
        }
        string strat = opts.TryGetValue("bt-piece-selection-strategy", out string sv) ? sv : "default";
        optLoaded["bt-piece-selection-strategy"] = strat;
        optPieceOrder.SelectedIndex = Math.Max(0, Array.FindIndex(DownloadOptions.PieceOrders, o => o.Value.Equals(strat, StringComparison.OrdinalIgnoreCase)));
    }

    static string RelativeTorrentPath(string fullPath, string baseDir, int index)
    {
        if (string.IsNullOrEmpty(fullPath)) return $"File {index}";
        if (!string.IsNullOrEmpty(baseDir))
        {
            try
            {
                string rel = Path.GetRelativePath(baseDir, fullPath);
                if (!rel.StartsWith("..", StringComparison.Ordinal)) return rel;
            }
            catch (ArgumentException) { }
        }
        return Path.GetFileName(fullPath);
    }

    internal static string BytesLimitToKbpsText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "0") return "0";
        if (raw.EndsWith("K", StringComparison.OrdinalIgnoreCase) && long.TryParse(raw[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long k))
            return k.ToString(CultureInfo.InvariantCulture);
        if (raw.EndsWith("M", StringComparison.OrdinalIgnoreCase) && long.TryParse(raw[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long m))
            return (m * 1024).ToString(CultureInfo.InvariantCulture);
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes))
            return (bytes / 1024).ToString(CultureInfo.InvariantCulture);
        return raw;
    }

    void ClearOptionErrors()
    {
        foreach (var tb in optErrors.Values) { tb.Text = ""; tb.Visibility = Visibility.Collapsed; }
        optPieceOrderError.Text = "";
        optPieceOrderError.Visibility = Visibility.Collapsed;
    }

    // DL-26: validate with CheckOptionsAsync, show errors at fields, apply with pause/resume if needed.
    internal async Task ApplyDetailsOptionsAsync()
    {
        if (string.IsNullOrEmpty(detailsOptionsGid)) return;
        ClearOptionErrors();
        optStatus.Text = "";

        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, box) in optBoxes)
        {
            if (optTorrentSection.Visibility != Visibility.Visible && key is "seed-ratio" or "seed-time" or "bt-max-peers") continue;
            string val = box.Text.Trim();
            string prev = optLoaded.TryGetValue(key, out string p) ? p : "";
            if (!string.Equals(val, prev, StringComparison.Ordinal))
            {
                changed[key] = key is "max-download-limit" or "max-upload-limit" ? DownloadOptions.Limit(val) : val;
                if (key == "max-connection-per-server")
                    changed["split"] = val;
            }
        }
        if (optTorrentSection.Visibility == Visibility.Visible)
        {
            string strat = (optPieceOrder.SelectedItem as ComboBoxItem)?.Tag as string ?? "default";
            string prev = optLoaded.TryGetValue("bt-piece-selection-strategy", out string p) ? p : "default";
            if (!string.Equals(strat, prev, StringComparison.Ordinal))
                changed["bt-piece-selection-strategy"] = strat;
        }
        if (changed.Count == 0) { optStatus.Text = "No changes."; return; }

        var errors = await DownloadsClientInstance.CheckOptionsAsync(changed, "download");
        if (errors is { Count: > 0 })
        {
            foreach (var (k, msg) in errors)
            {
                if (optErrors.TryGetValue(k, out var tb)) { tb.Text = msg; tb.Visibility = Visibility.Visible; }
                else if (k == "bt-piece-selection-strategy") { optPieceOrderError.Text = msg; optPieceOrderError.Visibility = Visibility.Visible; }
                else ShowDownloadsMessage($"{k}: {msg}");
            }
            return;
        }

        bool ok = await DownloadsClientInstance.ChangeOptionsAsync(detailsOptionsGid, changed);
        if (!ok) { ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not apply options."); return; }
        foreach (var (k, v) in changed) optLoaded[k] = k is "max-download-limit" or "max-upload-limit" ? BytesLimitToKbpsText(v) : v; // as the box shows it
        optStatus.Text = "Saved.";
        await RefreshDownloadsAsync();
    }

#if DEBUG
    internal ObservableCollection<DownloadFileRow> DetailsFilesForVerification => detailsFileRows;
    internal Button DetailsFilesApplyForVerification => detailsFilesApply;
    internal string DetailsFilesMessageForVerification => detailsFilesMessage.Text;
    internal Dictionary<string, TextBox> DetailsOptionsBoxesForVerification => optBoxes;
    internal ComboBox DetailsPieceOrderForVerification => optPieceOrder;
#endif
}
