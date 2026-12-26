using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FileExplorer;

// SETTINGS-02: search settings by label, heading, page or tooltip, across all pages including late-built ones.
public partial class SettingsWindow
{
    internal sealed class SearchEntry
    {
        public string Text { get; init; }
        public string Heading { get; init; }
        public SettingsPage Page { get; init; }
        public string PageTitle { get; init; }
        public string Tooltip { get; init; }
        public FrameworkElement Element { get; init; }
        public string Searchable { get; set; }
        public string Location => string.IsNullOrEmpty(Heading) ? PageTitle : $"{PageTitle} · {Heading}";
    }

    /// The tag of a part that this PC or program does not have: the search passes over it.
    internal const string NotHere = "not here";

    List<SearchEntry> searchIndex;
    bool latePagesBuilt;
    Adorner activeHighlight;
    AdornerLayer activeHighlightLayer;

    void SettingsSearch_WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
            e.Handled = true;
        }
    }

    void SettingsSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (SettingsSearchBox.Text.Length > 0)
            {
                SettingsSearchBox.Text = "";
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Down && SettingsSearchResults.Visibility == Visibility.Visible && SettingsSearchResults.Items.Count > 0)
        {
            SettingsSearchResults.SelectedIndex = 0;
            SettingsSearchResults.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && SettingsSearchResults.Visibility == Visibility.Visible && SettingsSearchResults.Items.Count > 0)
        {
            if (SettingsSearchResults.Items[0] is SearchEntry first) OpenSearchResult(first);
            e.Handled = true;
        }
    }

    void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SettingsSearchBox.Text.Trim();
        if (query.Length == 0)
        {
            SettingsSearchResults.Visibility = Visibility.Collapsed;
            SettingsSearchEmpty.Visibility = Visibility.Collapsed;
            SettingsCategories.Visibility = Visibility.Visible;
            SettingsSearchResults.ItemsSource = null;
            return;
        }
        BuildSearchIndex();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions opts = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var matches = searchIndex.Where(entry => words.All(w => compare.IndexOf(entry.Searchable, w, opts) >= 0)).ToList();
        SettingsCategories.Visibility = Visibility.Collapsed;
        if (matches.Count == 0)
        {
            SettingsSearchResults.Visibility = Visibility.Collapsed;
            SettingsSearchResults.ItemsSource = null;
            SettingsSearchEmpty.Visibility = Visibility.Visible;
        }
        else
        {
            SettingsSearchEmpty.Visibility = Visibility.Collapsed;
            SettingsSearchResults.ItemsSource = matches;
            SettingsSearchResults.SelectedIndex = -1;
            SettingsSearchResults.Visibility = Visibility.Visible;
        }
    }

    void SettingsSearchResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SettingsSearchResults.SelectedItem is SearchEntry entry) OpenSearchResult(entry);
    }

    void BuildSearchIndex()
    {
        if (!latePagesBuilt) { EnsureLatePagesBuilt(); latePagesBuilt = true; }
        var hintStyle = TryFindResource("Hint") as Style;
        searchIndex = [];
        foreach (var page in pageEntries)
        {
            if (!page.Visible) continue;
            string currentHeading = "";
            SearchEntry lastEntry = null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            WalkLogical(page.Card, page, hintStyle, ref currentHeading, ref lastEntry, seen);
        }
    }

    void WalkLogical(DependencyObject node, SettingsPageEntry page, Style hintStyle, ref string heading, ref SearchEntry lastEntry, HashSet<string> seen)
    {
        if (node == null) return;
        if (node is FrameworkElement { Tag: NotHere }) return;
        if (node is FrameworkElement fe)
        {
            string tip = fe.ToolTip as string ?? "";
            if (fe is TextBlock tb)
            {
                string t = tb.Text?.Trim() ?? "";
                if (t.Length > 0)
                {
                    if (hintStyle != null && ReferenceEquals(tb.Style, hintStyle))
                    {
                        if (lastEntry != null) lastEntry.Searchable += " " + t;
                    }
                    else if (tb.FontWeight == FontWeights.SemiBold && t != page.Title)
                        heading = t;
                    else if (string.IsNullOrEmpty(tb.Name) && t.Length <= 60 && t != page.Title && seen.Add(t + "|" + heading))
                        lastEntry = AddEntry(t, heading, page, tip, tb);
                }
            }
            else if (fe is CheckBox cb)
            {
                string label = ExtractLabel(cb.Content, cb);
                if (label.Length > 0 && seen.Add(label + "|" + heading))
                    lastEntry = AddEntry(label, heading, page, tip, cb);
            }
            else if (fe is Button btn)
            {
                string label = ExtractLabel(btn.Content, btn);
                if (label.Length > 0 && label != "Reset" && seen.Add(label + "|" + heading))
                    lastEntry = AddEntry(label, heading, page, tip, btn);
            }
            else if (fe is ComboBox or Slider or TextBox or PasswordBox)
            {
                string label = AutomationProperties.GetName(fe)?.Trim() ?? "";
                if (label.Length > 0 && seen.Add(label + "|" + heading))
                    lastEntry = AddEntry(label, heading, page, tip, fe);
            }
        }
        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject dep)
                WalkLogical(dep, page, hintStyle, ref heading, ref lastEntry, seen);
    }

    static string ExtractLabel(object content, DependencyObject fe)
    {
        if (content is string s && !string.IsNullOrWhiteSpace(s)) return s.Trim();
        if (content is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) return tb.Text.Trim();
        return AutomationProperties.GetName(fe)?.Trim() ?? "";
    }

    SearchEntry AddEntry(string text, string heading, SettingsPageEntry page, string tooltip, FrameworkElement element)
    {
        var entry = new SearchEntry
        {
            Text = text,
            Heading = heading,
            Page = page.Page,
            PageTitle = page.Title,
            Tooltip = tooltip,
            Element = element,
            Searchable = $"{text} {heading} {page.Title} {tooltip}",
        };
        searchIndex.Add(entry);
        return entry;
    }

    internal void OpenSearchResult(SearchEntry entry)
    {
        ShowPage(entry.Page);
        var card = PageEntry(entry.Page).Card;
        _ = Dispatcher.InvokeAsync(() =>
        {
            UpdateLayout();
            var element = entry.Element;
            if (!IsInside(element, card))
            {
                // Some pages build their rows again when they are opened: the setting is looked up anew by its words.
                BuildSearchIndex();
                element = searchIndex.FirstOrDefault(e => e.Page == entry.Page && e.Text == entry.Text && e.Heading == entry.Heading)?.Element ?? card;
            }
            var target = ResolveVisibleTarget(element, card);
            if (target == null) return;
            target.BringIntoView();
            HighlightElement(target);
        }, DispatcherPriority.Loaded);
    }

    /// SETTINGS-02: if the setting or an ancestor is collapsed (its feature switch is off), lead to the nearest visible CheckBox before it.
    static FrameworkElement ResolveVisibleTarget(FrameworkElement element, FrameworkElement card)
    {
        if (element == null) return null;
        bool hidden = false;
        for (DependencyObject d = element; d != null && d != card; d = LogicalTreeHelper.GetParent(d))
        {
            if (d is UIElement ui && ui.Visibility != Visibility.Visible) { hidden = true; break; }
        }
        if (!hidden) return element;

        CheckBox lastVisibleSwitch = null;
        bool reached = false;
        void Scan(DependencyObject node)
        {
            if (reached || node == null) return;
            if (ReferenceEquals(node, element)) { reached = true; return; }
            if (node is CheckBox cb && IsEffectivelyVisible(cb, card)) lastVisibleSwitch = cb;
            foreach (var child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject dep) Scan(dep);
        }
        Scan(card);
        return lastVisibleSwitch ?? card;
    }

    static bool IsInside(DependencyObject element, FrameworkElement card)
    {
        for (var d = element; d != null; d = LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, card)) return true;
        return false;
    }

    static bool IsEffectivelyVisible(FrameworkElement element, FrameworkElement card)
    {
        for (DependencyObject d = element; d != null && d != card; d = LogicalTreeHelper.GetParent(d))
            if (d is UIElement ui && ui.Visibility != Visibility.Visible) return false;
        return true;
    }

    void HighlightElement(FrameworkElement target)
    {
        if (activeHighlight != null && activeHighlightLayer != null)
        {
            activeHighlightLayer.Remove(activeHighlight);
            activeHighlight = null;
            activeHighlightLayer = null;
        }
        var layer = AdornerLayer.GetAdornerLayer(target);
        if (layer == null) return;
        var brush = TryFindResource("Accent") as Brush ?? Brushes.DodgerBlue;
        var adorner = new SearchHighlightAdorner(target, brush);
        layer.Add(adorner);
        activeHighlight = adorner;
        activeHighlightLayer = layer;
        if (Motion.On)
        {
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(1400)) { BeginTime = TimeSpan.FromMilliseconds(350) };
            fade.Completed += (_, _) =>
            {
                if (ReferenceEquals(activeHighlight, adorner)) { layer.Remove(adorner); activeHighlight = null; activeHighlightLayer = null; }
            };
            adorner.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (ReferenceEquals(activeHighlight, adorner)) { layer.Remove(adorner); activeHighlight = null; activeHighlightLayer = null; }
            };
            timer.Start();
        }
    }

    sealed class SearchHighlightAdorner(UIElement adorned, Brush stroke) : Adorner(adorned)
    {
        protected override void OnRender(DrawingContext dc)
        {
            var rect = new Rect(new Point(-3, -2), new Size(AdornedElement.RenderSize.Width + 6, AdornedElement.RenderSize.Height + 4));
            var pen = new Pen(stroke, 2);
            dc.DrawRoundedRectangle(null, pen, rect, 5, 5);
        }
    }

#if DEBUG
    internal FrameworkElement LastHighlightedForVerification => activeHighlight?.AdornedElement as FrameworkElement;
    internal IReadOnlyList<SearchEntry> SearchResultsForVerification => (SettingsSearchResults.ItemsSource as IEnumerable<SearchEntry>)?.ToList() ?? [];
#endif
}
