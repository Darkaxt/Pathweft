using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace FileExplorer;

/// OPUS-08: picking images while looking at them. The preview's Mark button (M in Quick View) puts the image
/// shown into the "Marked images" collection or takes it out; the arrows beside it (Shift+Up/Down in Quick
/// View) go to the previous or next marked image of the listing. A mark is a reference in that collection: it
/// is not the selection, not a rating and not the preview's pin, and marking never moves or changes a file.
/// PREVIEW-48: while nothing in the listing is marked, the same arrows go to the previous or next file.
public partial class MainWindow
{
    Entry PreviewedEntry => quick != null ? quickPreview?.Entry : ActiveCard?.Session.Entry;
    PaneView MarkSource => quick != null ? quickSource : active;
    static bool Markable(Entry e) => e is { IsDir: false, IsUp: false } && !PaneView.IsVirtual(e.Path) && !RemoteAddress.IsRemote(e.Path) && ResizableImage(e);
    static HashSet<string> MarkedPaths() => (Collections.Find(Collections.Marked)?.Items ?? new()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal bool ToggleMark() => ToggleMark(PreviewedEntry);
    internal void ToggleMark(PreviewCard card) => ToggleMark(card.Session.Entry); // PREVIEW-41: that card's image

    bool ToggleMark(Entry shown)
    {
        if (shown is not { } e || !Markable(e)) return false;
        bool marked = Collections.Contains(Collections.Marked, e.Path);
        if (marked) Collections.Remove(Collections.Marked, new[] { e.Path });
        else Collections.Add(Collections.Marked, new[] { e.Path });
        Status.Text = marked ? $"Unmarked {e.Name}" : $"Marked {e.Name}  ·  {Collections.Find(Collections.Marked)?.Items.Count ?? 0:N0} in Marked images";
        UpdateMarkButtons();
        return true;
    }

    /// The previous (-1) or next (+1) marked image in the listing's order, wrapping around.
    internal bool StepMarked(int step) => StepMarked(MarkSource, step);
    internal bool StepMarked(PaneView pane, int step)
    {
        if (pane == null) return false;
        var marked = MarkedPaths();
        var rows = pane.ListingRows;
        if (rows.Count == 0) { Status.Text = "No files here"; return false; }
        int at = pane.List.SelectedItem is Entry current ? rows.ToList().IndexOf(current) : -1;
        if (!rows.Any(r => marked.Contains(r.Path))) return StepFile(pane, rows, at, step);
        int start = at >= 0 ? at : step > 0 ? -1 : rows.Count;
        for (int n = 1; n <= rows.Count; n++)
        {
            int i = ((start + step * n) % rows.Count + rows.Count) % rows.Count;
            if (i == at || !marked.Contains(rows[i].Path)) continue;
            pane.List.SelectedItem = rows[i]; pane.List.ScrollIntoView(rows[i]);
            PreviewFollow();
            return true;
        }
        Status.Text = at >= 0 && marked.Contains(rows[at].Path) ? "This is the only marked image here" : "No marked images in this listing";
        return false;
    }

    /// PREVIEW-48: with nothing marked in the listing, the arrows browse its files: the previous or next file (folders
    /// skipped), stopping at the first and the last.
    bool StepFile(PaneView pane, IReadOnlyList<Entry> rows, int at, int step)
    {
        for (int i = (at >= 0 ? at : step > 0 ? -1 : rows.Count) + step; i >= 0 && i < rows.Count; i += step)
        {
            if (rows[i] is { IsDir: true } or { IsUp: true }) continue;
            pane.List.SelectedItem = rows[i]; pane.List.ScrollIntoView(rows[i]);
            PreviewFollow();
            return true;
        }
        Status.Text = step > 0 ? "This is the last file here" : "This is the first file here";
        return false;
    }

    void UpdateMarkButtons() { foreach (var card in Cards) UpdateMarkButtons(card); }
    void UpdateMarkButtons(PreviewCard card)
    {
        var e = card.Session.Entry;
        bool can = Markable(e);
        card.PreviewMarkButton.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        // PREVIEW-48: the arrows are offered for every file: marked images when the listing has some, else its files
        bool file = e is { IsDir: false, IsUp: false };
        card.PreviewMarkPrevButton.Visibility = card.PreviewMarkNextButton.Visibility = file ? Visibility.Visible : Visibility.Collapsed;
        var markedPaths = MarkedPaths();
        if (file)
        {
            bool anyMarked = markedPaths.Count > 0 && card.Pane.ListingRows.Any(r => markedPaths.Contains(r.Path));
            foreach (var (button, back) in new[] { (card.PreviewMarkPrevButton, true), (card.PreviewMarkNextButton, false) })
            {
                string arrow = anyMarked ? (back ? "Previous marked image" : "Next marked image") : (back ? "Previous file" : "Next file");
                button.ToolTip = arrow; AutomationProperties.SetName(button, arrow);
            }
        }
        if (!can) return;
        bool marked = markedPaths.Contains(e.Path);
        card.PreviewMarkButton.Tag = marked ? "on" : null;
        card.PreviewMarkButton.Content = marked ? "" : "";
        string tip = marked ? "Unmark this image" : "Mark this image";
        card.PreviewMarkButton.ToolTip = tip; AutomationProperties.SetName(card.PreviewMarkButton, tip);
        AutomationProperties.SetItemStatus(card.PreviewMarkButton, marked ? "Marked" : "Not marked");
    }

    /// Quick View's keys: M marks or unmarks, Shift+Up/Down go to the previous/next marked image.
    bool MarkKey(Key key)
    {
        if (key == Key.M && Keyboard.Modifiers == ModifierKeys.None) return ToggleMark() || true;
        if (key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.Shift) { StepMarked(key == Key.Down ? 1 : -1); return true; }
        return false;
    }
}
