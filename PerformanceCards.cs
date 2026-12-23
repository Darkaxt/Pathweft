// OSD-04: hide and reorder Performance cards from their right-click menu, with Reset.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    private sealed class CardEntry(string id, string label, Button button, int detailIndex, bool available)
    {
        public string Id { get; } = id;
        public string Label { get; } = label;
        public Button Button { get; } = button;
        public int DetailIndex { get; } = detailIndex;
        public bool Available { get; set; } = available;
    }

    private readonly List<CardEntry> allCards = [];
    private List<string> cardOrder = [];
    private HashSet<string> hiddenCards = new(StringComparer.OrdinalIgnoreCase);

#if DEBUG
    internal string[] VisibleCardIdsForVerification => cards.Children.OfType<Button>().Select(CardIdOf).Where(id => id != null).ToArray();
    internal int CardColumnsForVerification => cards.Columns;
    internal void ApplyCardOrderForVerification(string order, string hidden)
    {
        Settings.PerformanceCardOrder = order ?? "";
        Settings.PerformanceCardHidden = hidden ?? "";
        LoadCardLayout();
        ApplyCardLayout();
    }
    internal void MoveCardForVerification(string id, int delta) => MoveCard(id, delta);
    internal void HideCardForVerification(string id) => SetCardHidden(id, true);
    internal void ShowCardForVerification(string id) => SetCardHidden(id, false);
    internal void SetCardAvailableForVerification(string id, bool available) => ShowCard(id, available);
    internal void ResetCardsForVerification() => ResetCardLayout();
#endif

    /// A card added by a later version is inserted after the card that precedes it in the default order
    /// (or at index 0 if it has no preceding default card).
    internal static string[] MergeCardOrder(string[] defaults, string savedOrder)
    {
        var saved = (savedOrder ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new List<string>();
        foreach (string id in saved)
            if (defaults.FirstOrDefault(d => d.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } match)
                result.Add(match);

        for (int i = 0; i < defaults.Length; i++)
        {
            string id = defaults[i];
            if (result.Any(r => r.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
            int insertAt = 0;
            for (int prev = i - 1; prev >= 0; prev--)
            {
                int found = result.FindIndex(r => r.Equals(defaults[prev], StringComparison.OrdinalIgnoreCase));
                if (found >= 0) { insertAt = found + 1; break; }
            }
            result.Insert(insertAt, id);
        }
        return result.ToArray();
    }

    private void InitPerformanceCards()
    {
        allCards.Clear();
        RegisterCard("cpu", "CPU", buttons[Cpu], Cpu, available: true);
        RegisterCard("ram", "RAM", buttons[Ram], Ram, available: true);
        RegisterCard("gpu", "GPU", buttons[Gpu], Gpu, available: true);
        RegisterCard("drive", "Drive I/O", buttons[Drive], Drive, available: true);
        RegisterCard("folder", "Folder I/O", buttons[Folder], Folder, available: true);
        if (thermalsCard != null) RegisterCard("thermals", "Thermals", thermalsCard, Thermals, available: false);
        if (batteryCard != null) RegisterCard("battery", "Battery", batteryCard, Battery, available: false);
        LoadCardLayout();
        ApplyCardLayout();
    }

    private void RegisterCard(string id, string label, Button button, int detailIndex, bool available)
    {
        // Never use button.Tag (PerformancePanel.Select uses Tag = "on" / null for the selected style).
        allCards.Add(new CardEntry(id, label, button, detailIndex, available));
        button.ContextMenuOpening += (_, _) => button.ContextMenu = BuildCardMenu(id);
        button.ContextMenu = BuildCardMenu(id);
    }

    private CardEntry FindCard(string id) => allCards.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    private string CardIdOf(Button btn) => allCards.FirstOrDefault(c => ReferenceEquals(c.Button, btn))?.Id;

    internal bool IsCardAvailable(string id) => FindCard(id)?.Available == true;

    internal void ShowCard(string id, bool available)
    {
        var entry = FindCard(id);
        if (entry == null || entry.Available == available) return;
        entry.Available = available;
        ApplyCardLayout();
    }

    private void LoadCardLayout()
    {
        string[] defaults = allCards.Select(c => c.Id).ToArray();
        cardOrder = [.. MergeCardOrder(defaults, Settings.PerformanceCardOrder)];
        hiddenCards = new HashSet<string>(
            (Settings.PerformanceCardHidden ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        if (cardOrder.Where(id => FindCard(id)?.Available == true).All(id => hiddenCards.Contains(id)))
        {
            string first = cardOrder.FirstOrDefault(id => FindCard(id)?.Available == true);
            if (first != null) hiddenCards.Remove(first);
        }
    }

    private void SaveCardLayout()
    {
        Settings.PerformanceCardOrder = string.Join(",", cardOrder);
        Settings.PerformanceCardHidden = string.Join(",", hiddenCards.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        Settings.Save();
    }

    private void ApplyCardLayout()
    {
        if (allCards.Count == 0) return;
        cards.Children.Clear();
        var visible = new List<CardEntry>();
        foreach (string id in cardOrder)
        {
            if (hiddenCards.Contains(id)) continue;
            var entry = FindCard(id);
            if (entry is { Available: true }) visible.Add(entry);
        }
        if (visible.Count == 0 && allCards.FirstOrDefault(c => c.Available) is { } fallback)
            visible.Add(fallback);

        cards.Columns = Math.Max(1, visible.Count);
        foreach (var entry in visible)
            cards.Children.Add(entry.Button);

        UpdateCardMargins(ActualWidth > 0 && ActualWidth < 600);
        density = -1;
        Densify();
    }

    /// Margins always come from each card's current position in the strip, in one spot.
    private void UpdateCardMargins(bool tight)
    {
        int count = cards.Children.Count;
        double gap = tight ? 4 : 10;
        for (int i = 0; i < count; i++)
            if (cards.Children[i] is FrameworkElement fe)
                fe.Margin = new Thickness(0, 0, i == count - 1 ? 0 : gap, 0);
    }

    private ContextMenu BuildCardMenu(string id)
    {
        var menu = new ContextMenu();
        var visibleIds = cardOrder.Where(x => !hiddenCards.Contains(x) && FindCard(x)?.Available == true).ToList();
        int idx = visibleIds.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        var entry = FindCard(id);

        static MenuItem MenuCommand(string header, string glyph, bool enabled, Action click)
        {
            var item = new MenuItem
            {
                Header = header,
                Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 },
                IsEnabled = enabled,
            };
            item.Click += (_, _) => click();
            return item;
        }

        menu.Items.Add(MenuCommand("Move left", "\uE72B", idx > 0, () => MoveCard(id, -1)));
        menu.Items.Add(MenuCommand("Move right", "\uE72A", idx >= 0 && idx < visibleIds.Count - 1, () => MoveCard(id, 1)));
        menu.Items.Add(MenuCommand("Hide " + (entry?.Label ?? id), "\uED1A", visibleIds.Count > 1, () => SetCardHidden(id, true)));

        var hiddenList = allCards.Where(c => c.Available && hiddenCards.Contains(c.Id)).ToArray();
        if (hiddenList.Length > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var h in hiddenList)
            {
                string hid = h.Id;
                menu.Items.Add(MenuCommand("Show " + h.Label, "\uE890", true, () => SetCardHidden(hid, false)));
            }
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(MenuCommand("Reset cards", "\uE72C", true, ResetCardLayout));
        return menu;
    }

    private void MoveCard(string id, int delta)
    {
        var visibleIds = cardOrder.Where(x => !hiddenCards.Contains(x) && FindCard(x)?.Available == true).ToList();
        int vIdx = visibleIds.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        int targetVIdx = vIdx + delta;
        if (vIdx < 0 || targetVIdx < 0 || targetVIdx >= visibleIds.Count) return;
        string other = visibleIds[targetVIdx];
        int i1 = cardOrder.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        int i2 = cardOrder.FindIndex(x => x.Equals(other, StringComparison.OrdinalIgnoreCase));
        if (i1 < 0 || i2 < 0) return;
        (cardOrder[i1], cardOrder[i2]) = (cardOrder[i2], cardOrder[i1]);
        SaveCardLayout();
        ApplyCardLayout();
    }

    private void SetCardHidden(string id, bool hide)
    {
        if (hide)
        {
            int visibleCount = cardOrder.Count(x => !hiddenCards.Contains(x) && FindCard(x)?.Available == true);
            if (visibleCount <= 1) return;
            hiddenCards.Add(id);
            if (FindCard(id) is { } hidden && selected == hidden.DetailIndex) Select(-1);
        }
        else
        {
            hiddenCards.Remove(id);
        }
        SaveCardLayout();
        ApplyCardLayout();
    }

    private void ResetCardLayout()
    {
        cardOrder = allCards.Select(c => c.Id).ToList();
        hiddenCards.Clear();
        Settings.PerformanceCardOrder = "";
        Settings.PerformanceCardHidden = "";
        Settings.Save();
        ApplyCardLayout();
    }
}
