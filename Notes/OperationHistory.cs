using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

/// OPUS-05: what Pathweft did to files, kept after the transfer cards close and across restarts. A record is
/// data only (what, when, from where, to where, how it ended): nothing in it is ever run again. Undo stays the
/// existing Undo history's: a record offers Undo only while that history still holds the same operation, and
/// Undo itself checks every item first and leaves anything changed since alone.
internal sealed class OperationRecord
{
    public string What { get; set; } = "";
    public string Result { get; set; } = "done"; // done, partial, failed, cancelled
    public DateTime When { get; set; }
    public List<string> Sources { get; set; } = new();
    public string Destination { get; set; }
    public int Items { get; set; }
    public string Error { get; set; }
    /// The Undo history entry made from the same operation (its time and description), when there is one.
    public DateTime? UndoWhen { get; set; }
    public string UndoWhat { get; set; }

    /// Set when Undo put everything back (#46 item 11): the row then shows Undone.
    public DateTime? Undone { get; set; }

    internal string ResultText => Result switch { "partial" => "Partly done", "failed" => "Failed", "cancelled" => "Cancelled", _ => "Done" };
    internal string StateText => Undone != null ? "Undone" : ResultText;
    /// The state pill's theme brush: green done, red failed, amber partly done or cancelled, grey undone.
    internal string Tone => Undone != null ? "Muted" : Result switch { "failed" => "TransferError", "partial" or "cancelled" => "TransferWarn", _ => "NetworkAllowed" };
    internal string Folder => Destination is { Length: > 0 } d ? d : Sources.Count > 0 ? Path.GetDirectoryName(Sources[0].TrimEnd('\\')) : null;
}

internal static class OperationHistory
{
    internal const int MaxRecords = 500;
    internal static readonly TimeSpan Kept = TimeSpan.FromDays(90);
    internal static readonly JsonStore<OperationRecord> Store = new(() => Path.Combine(DataFolder.Bulk, "history.json"), Bound);

    /// Newest first, at most 500, none older than 90 days.
    static List<OperationRecord> Bound(List<OperationRecord> list)
    {
        var since = DateTime.Now - Kept;
        return list.Where(r => r.When >= since).OrderByDescending(r => r.When).Take(MaxRecords).ToList();
    }

    internal static void Add(OperationRecord record) => Store.Replace(Bound(Store.All.Prepend(record).ToList()));
    internal static void Clear() => Store.Replace(new());

    /// Undo finished putting an operation back: its records show Undone from then on.
    internal static void MarkUndone(DateTime when, string what)
    {
        var marked = Store.All.Where(r => r.Undone == null && r.UndoWhen == when && r.UndoWhat == what).ToList();
        if (marked.Count == 0) return;
        foreach (var r in marked) r.Undone = DateTime.Now;
        Store.Replace(Store.All.ToList());
    }
}

public partial class MainWindow
{
    bool rememberingJob;

    /// An operation that isn't a transfer (rename, new folder, delete to the Recycle Bin…): recorded as the Undo
    /// history records it.
    void RecordOperation(UndoEntry entry)
    {
        if (rememberingJob || entry == null) return;
        var paths = entry.Steps.Select(s => s.Path).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        OperationHistory.Add(new OperationRecord
        {
            What = Capital(entry.What), When = entry.When, Sources = paths.Take(50).ToList(), Items = paths.Count,
            UndoWhen = entry.When, UndoWhat = entry.What,
        });
    }

    /// A finished transfer, with its real outcome: partly done, failed and cancelled ones too.
    async Task RecordJob(Job job, Task<UndoEntry> undone)
    {
        UndoEntry entry = null;
        try { entry = await undone; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        string result = job.Phase == Phase.Cancelled || job.IsCancelled ? "cancelled" : job.Successful ? "done" : job.Phase == Phase.Failed && job.DoneFiles == 0 ? "failed" : "partial";
        int items = job.Sources?.Count ?? 0;
        string what = job.Description is { Length: > 0 } d ? d
            : $"{(job.IsMove ? "Move" : "Copy")} of {(items == 1 ? Path.GetFileName(job.Sources[0].TrimEnd('\\')) : $"{items:N0} items")}";
        OperationHistory.Add(new OperationRecord
        {
            What = what, Result = result, When = DateTime.Now, Sources = (job.Sources ?? new()).Take(50).ToList(), Destination = job.Destination, Items = items,
            Error = job.Errors.TryPeek(out var first) ? first : null, UndoWhen = entry?.When, UndoWhat = entry?.What,
        });
    }

    static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s[1..];

    UndoEntry UndoFor(OperationRecord r) => r.UndoWhen is { } when ? undo.LastOrDefault(u => u.When == when && u.What == r.UndoWhat) : null;

    /// History → Operation history…: the records, newest first, with Open folder and Undo.
    internal void ShowOperationHistory() => new OperationHistoryWindow(this).Present();

    internal sealed class OperationHistoryWindow : AuxDialog
    {
        readonly MainWindow main;
        readonly IReadOnlyList<OperationRecord> fixture;
        readonly ListBox list = new() { Height = 240, Margin = new Thickness(0, 6, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        readonly Button open, undoButton;
        // #46 item 11: the selected operation's facts in a card below the list, not in a hover tooltip.
        readonly Border card = new() { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 10, 0, 0) };
        readonly StackPanel cardBody = new();
        readonly TextBlock message = Note("");

        internal OperationHistoryWindow(MainWindow main, IReadOnlyList<OperationRecord> records = null) : base(main, "Operation history", "Close", 640)
        {
            this.main = main; fixture = records;
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            foreach (var b in Footer.Children.OfType<Button>().Where(b => b != Accept)) b.Visibility = Visibility.Collapsed; // one Close, no Cancel
            System.Windows.Automation.AutomationProperties.SetName(list, "Operations, newest first");
            System.Windows.Automation.AutomationProperties.SetName(card, "Selected operation");
            card.SetResourceReference(Border.BackgroundProperty, "Palette.0AFFFFFF");
            card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            card.Child = cardBody;
            Body.Children.Add(Label($"The last {OperationHistory.MaxRecords} operations of the last {OperationHistory.Kept.Days} days. Nothing here is run again by itself.", 0));
            Body.Children.Add(list);
            Body.Children.Add(card);
            Body.Children.Add(message);
            var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            actions.Children.Add(open = Action("Open folder", OpenFolder));
            actions.Children.Add(undoButton = Action("Undo…", UndoSelected));
            actions.Children.Add(Action("Clear history", () => { OperationHistory.Clear(); Fill(); }));
            Body.Children.Add(actions);
            list.SelectionChanged += (_, _) => Describe();
            list.MouseDoubleClick += (_, e) => { if (list.SelectedItem != null) { OpenFolder(); e.Handled = true; } };
            Fill();
        }

        IReadOnlyList<OperationRecord> Records => fixture ?? OperationHistory.Store.All;

        void Fill()
        {
            list.Items.Clear();
            foreach (var r in Records)
            {
                var row = new DockPanel { Tag = r, Margin = new Thickness(2, 3, 2, 3) };
                // the state as a pill in its own column, in the same tones as the card's
                var state = new Border { Width = 104, Child = PerformanceDetailBar.Chip(r.StateText, r.Tone) };
                ((Border)state.Child).HorizontalAlignment = HorizontalAlignment.Left; ((Border)state.Child).Margin = new Thickness(0);
                var when = new TextBlock { Text = r.When.ToString("g"), Opacity = 0.7, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(state, Dock.Left); DockPanel.SetDock(when, Dock.Right);
                row.Children.Add(state); row.Children.Add(when);
                string line = r.What + (r.Destination is { Length: > 0 } d ? "  →  " + d : "");
                row.Children.Add(new TextBlock { Text = line, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = line });
                list.Items.Add(new ListBoxItem { Content = row, Tag = r });
            }
            if (list.Items.Count == 0) list.Items.Add(new ListBoxItem { Content = "No operations recorded yet", IsEnabled = false });
            else list.SelectedIndex = 0;
            Describe();
        }

        OperationRecord Selected => (list.SelectedItem as ListBoxItem)?.Tag as OperationRecord;

        void Describe()
        {
            var r = Selected;
            open.IsEnabled = r?.Folder != null;
            var entry = r == null ? null : main.UndoFor(r);
            undoButton.IsEnabled = entry != null;
            message.Text = "";
            cardBody.Children.Clear();
            card.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible;
            if (r == null) return;

            // the status pill and what it was
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var pill = PerformanceDetailBar.Chip(r.StateText, r.Tone); pill.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(pill, Dock.Left); head.Children.Add(pill);
            head.Children.Add(new TextBlock { Text = r.What, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            cardBody.Children.Add(head);

            // the facts as label and value rows
            var fields = new Grid { Tag = FieldsTag };
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            fields.ColumnDefinitions.Add(new ColumnDefinition());
            void Field(string label, string value)
            {
                int row = fields.RowDefinitions.Count; fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var key = new TextBlock { Text = label, Margin = new Thickness(0, 2, 8, 2) }; key.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
                var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
                Grid.SetRow(key, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
                fields.Children.Add(key); fields.Children.Add(text);
            }
            Field("When", r.When.ToString("F"));
            if (From(r) is { } from) Field("From", from);
            if (r.Destination is { Length: > 0 } to) Field("To", to);
            if (r.Items > 0) Field("Items", r.Items == 1 ? "1 item" : $"{r.Items:N0} items");
            Field("Undo", r.Undone is { } undone ? $"Undone {undone:g}"
                : entry != null ? "Available: each item is checked first, and anything changed since is left alone"
                : r.UndoWhen != null ? "No longer available: newer operations replaced it"
                : "Nothing to undo");
            cardBody.Children.Add(fields);

            // the first problem as a red callout
            if (r.Error is { Length: > 0 } error)
            {
                var callout = new Border { BorderThickness = new Thickness(3, 1, 1, 1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 7), Margin = new Thickness(0, 8, 0, 0), Tag = ErrorTag };
                callout.SetResourceReference(Border.BorderBrushProperty, "TransferError");
                var says = new StackPanel();
                var title = new TextBlock { Text = "First problem", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
                title.SetResourceReference(TextBlock.ForegroundProperty, "TransferError");
                says.Children.Add(title);
                says.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap });
                callout.Child = says;
                cardBody.Children.Add(callout);
            }

            // the items it touched, folded away
            if (r.Sources.Count > 0)
            {
                var items = new StackPanel();
                foreach (var source in r.Sources)
                    items.Children.Add(new TextBlock { Text = source, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = source, Margin = new Thickness(0, 1, 0, 1) });
                if (r.Items > r.Sources.Count)
                {
                    var more = new TextBlock { Text = $"…and {r.Items - r.Sources.Count:N0} more, not kept in the history", Margin = new Thickness(0, 2, 0, 0) };
                    more.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
                    items.Children.Add(more);
                }
                var affected = new Expander
                {
                    Header = r.Items == 1 ? "Affected item" : $"Affected items ({Math.Max(r.Items, r.Sources.Count):N0})", IsExpanded = false, Margin = new Thickness(0, 8, 0, 0), Tag = ItemsTag,
                    Content = new ScrollViewer { Content = items, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(18, 4, 0, 0) },
                };
                affected.SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
                cardBody.Children.Add(affected);
            }
        }

        internal const string FieldsTag = "operation-fields", ErrorTag = "operation-error", ItemsTag = "operation-items";

        /// Where the items came from: the one item, or the folder they share, or how many places.
        static string From(OperationRecord r)
        {
            if (r.Sources.Count == 0) return null;
            if (r.Sources.Count == 1) return r.Sources[0];
            var folders = r.Sources.Select(s => Path.GetDirectoryName(s.TrimEnd('\\')) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return folders.Count == 1 && folders[0].Length > 0 ? folders[0] : $"{folders.Count:N0} folders";
        }

        void OpenFolder()
        {
            if (Selected?.Folder is not { } folder) return;
            if (!BrowsedPath.Ask(() => Directory.Exists(folder), true)) { message.Text = "That folder is not there now: " + folder; return; }
            main.active.Navigate(folder); main.active.FocusList(); Close();
        }

        void UndoSelected()
        {
            if (Selected is not { } r || main.UndoFor(r) is not { } entry) return;
            if (PromptDialog.Choose(this, $"Undo {entry.What}?", "Each item is checked first; anything changed since stays as it is.", "Undo", "Cancel") != 0) return;
            main.Undo(entry); Close();
        }

#if DEBUG
        internal readonly record struct Card(string Pill, string Tone, Brush PillBrush, (string Label, string Value)[] Fields, string Error, Brush ErrorBrush, string ItemsHeader, bool ItemsOpen, string[] Items, bool HasTooltipFacts);
        internal (string State, string Tone, Brush Brush)[] RowsForVerification => list.Items.OfType<ListBoxItem>().Select(i => i.Content).OfType<DockPanel>()
            .Select(row => row.Children.OfType<Border>().First().Child as Border).Select(chip => (((TextBlock)chip.Child).Text, (string)chip.Tag, chip.BorderBrush)).ToArray();
        internal void SelectForVerification(int index) => list.SelectedIndex = index;
        internal void OpenItemsForVerification() { if (cardBody.Children.OfType<Expander>().FirstOrDefault() is { } e) e.IsExpanded = true; }
        internal Card CardForVerification
        {
            get
            {
                var pill = cardBody.Children.OfType<DockPanel>().First().Children.OfType<Border>().First();
                var grid = cardBody.Children.OfType<Grid>().First(g => g.Tag as string == FieldsTag);
                var fields = grid.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) == 0)
                    .Select(t => (t.Text, grid.Children.OfType<TextBlock>().First(v => Grid.GetColumn(v) == 1 && Grid.GetRow(v) == Grid.GetRow(t)).Text)).ToArray();
                var error = cardBody.Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == ErrorTag);
                var items = cardBody.Children.OfType<Expander>().FirstOrDefault();
                var listed = (items?.Content as ScrollViewer)?.Content is StackPanel panel ? panel.Children.OfType<TextBlock>().Select(t => t.Text).ToArray() : Array.Empty<string>();
                bool tooltips = list.Items.OfType<ListBoxItem>().Select(i => i.Content).OfType<DockPanel>().SelectMany(d => d.Children.OfType<TextBlock>())
                    .Any(t => t.ToolTip is string tip && (tip.Contains("From ") || tip.Contains("First problem")));
                return new(((TextBlock)pill.Child).Text, (string)pill.Tag, pill.BorderBrush, fields,
                    error == null ? null : ((TextBlock)((StackPanel)error.Child).Children[1]).Text, error?.BorderBrush, items?.Header as string, items?.IsExpanded == true, listed, tooltips);
            }
        }
#endif
    }
}
