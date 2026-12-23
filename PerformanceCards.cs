// OSD-04: hide and reorder Performance cards from their right-click menu, with Reset.
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    private sealed record CardEntry(string Id, string Label, Button Button);
    private readonly List<CardEntry> allCards = [];
    private List<string> cardOrder = [];
    private HashSet<string> hiddenCards = new(StringComparer.OrdinalIgnoreCase);

#if DEBUG
    internal string[] VisibleCardIdsForVerification => cards.Children.OfType<Button>().Select(CardIdOf).ToArray();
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
    internal void ResetCardsForVerification() => ResetCardLayout();
#endif

    internal static string[] MergeCardOrder(string[] defaults, string savedOrder)
    {
        var saved = (savedOrder ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new List<string>();
        foreach (string id in saved)
            if (defaults.Any(d => d.Equals(id, StringComparison.OrdinalIgnoreCase)))
                result.Add(defaults.First(d => d.Equals(id, StringComparison.OrdinalIgnoreCase)));
        // A card added by a later version appears at its default place.
        for (int i = 0; i < defaults.Length; i++)
        {
            string id = defaults[i];
            if (result.Any(r => r.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
            int at = Math.Clamp(i, 0, result.Count);
            result.Insert(at, id);
        }
        return result.ToArray();
    }

    private void InitPerformanceCards()
    {
        allCards.Clear();
        string[] baseIds = ["cpu", "ram", "gpu", "drive", "folder"];
        string[] baseLabels = ["CPU", "RAM", "GPU", "Drive I/O", "Folder I/O"];
        for (int i = 0; i < 5; i++)
            RegisterCard(baseIds[i], baseLabels[i], buttons[i]);
        foreach (var btn in cards.Children.OfType<Button>().ToArray())
        {
            if (allCards.Any(c => ReferenceEquals(c.Button, btn))) continue;
            string id = CardIdOf(btn);
            string label = System.Windows.Automation.AutomationProperties.GetName(btn);
            if (string.IsNullOrWhiteSpace(label)) label = id;
            RegisterCard(id, label, btn);
        }
        LoadCardLayout();
        ApplyCardLayout();
    }

    private void RegisterCard(string id, string label, Button button)
    {
        button.Tag = id;
        allCards.Add(new CardEntry(id, label, button));
        button.ContextMenuOpening += (_, _) => button.ContextMenu = BuildCardMenu(id);
        button.ContextMenu = BuildCardMenu(id);
    }

    private static string CardIdOf(Button btn)
    {
        if (btn.Tag is string s && !string.IsNullOrWhiteSpace(s)) return s;
        string name = System.Windows.Automation.AutomationProperties.GetName(btn) ?? "";
        if (name.Contains("Thermal", StringComparison.OrdinalIgnoreCase)) return "thermals";
        if (name.Contains("Battery", StringComparison.OrdinalIgnoreCase)) return "battery";
        return name.ToLowerInvariant().Replace(' ', '_');
    }

    private void LoadCardLayout()
    {
        string[] defaults = allCards.Select(c => c.Id).ToArray();
        cardOrder = [.. MergeCardOrder(defaults, Settings.PerformanceCardOrder)];
        hiddenCards = new HashSet<string>(
            (Settings.PerformanceCardHidden ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        // Keep at least one card visible.
        if (cardOrder.All(id => hiddenCards.Contains(id)) && cardOrder.Count > 0)
            hiddenCards.Remove(cardOrder[0]);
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
        // Include any dynamically added cards (such as Thermals or Battery) that appeared after init.
        foreach (var btn in cards.Children.OfType<Button>().ToArray())
        {
            if (allCards.Any(c => ReferenceEquals(c.Button, btn))) continue;
            string id = CardIdOf(btn);
            string label = System.Windows.Automation.AutomationProperties.GetName(btn);
            if (string.IsNullOrWhiteSpace(label)) label = id;
            RegisterCard(id, label, btn);
            if (!cardOrder.Any(x => x.Equals(id, StringComparison.OrdinalIgnoreCase)))
                cardOrder.Add(id);
        }

        cards.Children.Clear();
        var visible = new List<CardEntry>();
        foreach (string id in cardOrder)
        {
            if (hiddenCards.Contains(id)) continue;
            var entry = allCards.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (entry != null) visible.Add(entry);
        }
        if (visible.Count == 0 && allCards.Count > 0) visible.Add(allCards[0]);

        cards.Columns = Math.Max(1, visible.Count);
        bool tight = ActualWidth > 0 && ActualWidth < 600;
        for (int i = 0; i < visible.Count; i++)
        {
            var btn = visible[i].Button;
            btn.Margin = new Thickness(0, 0, i == visible.Count - 1 ? 0 : tight ? 4 : 10, 0);
            cards.Children.Add(btn);
        }
        density = -1;
        Densify();
    }

    private ContextMenu BuildCardMenu(string id)
    {
        var menu = new ContextMenu();
        var visibleIds = cardOrder.Where(x => !hiddenCards.Contains(x)).ToList();
        int idx = visibleIds.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        var entry = allCards.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

        var left = new MenuItem { Header = "Move left", IsEnabled = idx > 0 };
        left.Click += (_, _) => MoveCard(id, -1);
        menu.Items.Add(left);

        var right = new MenuItem { Header = "Move right", IsEnabled = idx >= 0 && idx < visibleIds.Count - 1 };
        right.Click += (_, _) => MoveCard(id, 1);
        menu.Items.Add(right);

        var hide = new MenuItem { Header = "Hide " + (entry?.Label ?? id), IsEnabled = visibleIds.Count > 1 };
        hide.Click += (_, _) => SetCardHidden(id, true);
        menu.Items.Add(hide);

        var hiddenList = allCards.Where(c => hiddenCards.Contains(c.Id)).ToArray();
        if (hiddenList.Length > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var h in hiddenList)
            {
                string hid = h.Id;
                var show = new MenuItem { Header = "Show " + h.Label };
                show.Click += (_, _) => SetCardHidden(hid, false);
                menu.Items.Add(show);
            }
        }

        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset cards" };
        reset.Click += (_, _) => ResetCardLayout();
        menu.Items.Add(reset);
        return menu;
    }

    private void MoveCard(string id, int delta)
    {
        var visibleIds = cardOrder.Where(x => !hiddenCards.Contains(x)).ToList();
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
            int visibleCount = cardOrder.Count(x => !hiddenCards.Contains(x));
            if (visibleCount <= 1) return;
            hiddenCards.Add(id);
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
