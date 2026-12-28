using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// F1: everything Pathweft does, by topic, searchable — keys, and the features that have no key. The text is
// kept here and nowhere else, so a new shortcut in MainWindow.OnPreviewKeyDown or a new feature needs a line here too.
public partial class HelpWindow : Window
{
    readonly List<(TextBlock Heading,Button Topic)> sectionTopics=new();
#if DEBUG
    internal static string TextForVerification(string key)=>Help.SelectMany(s=>s.Rows).FirstOrDefault(r=>r.Key==key).What;
#endif
    // The topic text lives in Help/HelpTopics.*.cs, one file per section (audit issue 122); this is their order.
    static readonly (string Section, (string Key, string What)[] Rows)[] Help =
    [
        HelpTopics.TheWindow,
        HelpTopics.WorkspacesAndCollections,
        HelpTopics.PanesAndTabs,
        HelpTopics.MovingAround,
        HelpTopics.Files,
        HelpTopics.CopyMoveAndTheDropBin,
        HelpTopics.Selecting,
        HelpTopics.SearchAndPreview,
        HelpTopics.Tools,
        HelpTopics.View,
        HelpTopics.WindowsIntegration,
        HelpTopics.SettingsAndUpdates,
    ];

    public HelpWindow(Window owner)
    {
        InitializeComponent();
        Owner = owner;
        AuxiliaryWindows.Prepare(this,Root);
#if DEBUG
        HiddenTrialPresentation.Prepare(this);
#endif
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);
        Root.Background = MainWindow.Tint();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        // Laying out every topic took 150-250 ms before the first frame; the window comes up empty and they follow on
        // the next one, while it fades in (Motion).
        ContentRendered += (_, _) => {
            Body.Visibility = Visibility.Visible;
#if DEBUG
            if(!HiddenTrialPresentation.SuppressFocus(this))
#endif
                Find.Focus();
        };
        Scroller.ScrollChanged+=(_,_)=>HighlightReadingSection();
        Sections.SizeChanged+=(_,_)=>HighlightReadingSection();
        Scroller.SizeChanged+=(_,_)=>FitHelpRows();
        Show("");
    }

    void Find_Changed(object s, TextChangedEventArgs e)
    {
        FindHint.Visibility = Find.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        Show(Find.Text.Trim());
    }

    void Show(string query)
    {
        Sections.Children.Clear();
        Topics.Children.Clear();
        sectionTopics.Clear();
        foreach (var (section, rows) in Help)
        {
            var hits = rows.Where(r => query == "" || r.Key.Contains(query, StringComparison.OrdinalIgnoreCase)
                                                    || r.What.Contains(query, StringComparison.OrdinalIgnoreCase)
                                                    || section.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) continue;
            var heading = new TextBlock { Text = section, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new(0, Sections.Children.Count == 0 ? 0 : 18, 0, 6) };
            Sections.Children.Add(heading);
            var topic = new Button { Content = new TextBlock{Text=section,TextWrapping=TextWrapping.Wrap}, Style = (Style)FindResource("AuxiliaryNavigation") };
            System.Windows.Automation.AutomationProperties.SetName(topic,section);
            topic.Click += (_, _) => Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + heading.TranslatePoint(new Point(0, 0), Scroller).Y);
            Topics.Children.Add(topic);
            sectionTopics.Add((heading,topic));
            foreach (var (key, what) in hits)
            {
                var row = new Grid { Margin = new(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var k = new TextBlock { Text = key, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = (Brush)FindResource("Accent"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 12, 0) };
                var w = new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, Foreground = MainWindow.Hex("#C9D3E0") };
                w.SetResourceReference(TextBlock.ForegroundProperty,"Palette.B4BFCE");
                Grid.SetColumn(w, 1);
                row.Children.Add(k);
                if (HelpRowsLights.Pages.TryGetValue(key, out var page) && Owner is MainWindow main) row.Children.Add(Leading(w, page.Label, () => main.OpenFromOutside(page.Request)));
                else row.Children.Add(w);
                Sections.Children.Add(row);
            }
        }
        if (Sections.Children.Count == 0)
            Sections.Children.Add(new TextBlock { Text = "Nothing matches.", Foreground = MainWindow.Hex("#8A97AA") });
        Scroller.ScrollToTop();
        FitHelpRows();
        Sections.Dispatcher.InvokeAsync(HighlightReadingSection,System.Windows.Threading.DispatcherPriority.Loaded);
    }
    /// AMB-56: a topic with the way to the page it speaks of.
    static StackPanel Leading(TextBlock words, string label, Action open)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(-6, 4, 0, 6) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) => open();
        var both = new StackPanel { Children = { words, button } };
        Grid.SetColumn(both, 1);
        return both;
    }
    /// The topics with this word.
    internal void Look(string word) => Find.Text = word;
    void HighlightReadingSection()
    {
        if(sectionTopics.Count==0)return;
        // The last heading at/above the reading edge owns the current section;
        // near the end, select the final section even when it cannot scroll to top.
        var current=sectionTopics[0].Topic;
        foreach(var (heading,topic) in sectionTopics)
            if(heading.TranslatePoint(new Point(),Scroller).Y<=2)current=topic;
        if(Scroller.ScrollableHeight>0&&Scroller.VerticalOffset>=Scroller.ScrollableHeight-1)current=sectionTopics[^1].Topic;
        foreach(var (_,topic) in sectionTopics)
        {topic.Tag=ReferenceEquals(topic,current)?"on":null;topic.FontWeight=ReferenceEquals(topic,current)?FontWeights.Bold:FontWeights.Normal;System.Windows.Automation.AutomationProperties.SetItemStatus(topic,ReferenceEquals(topic,current)?"Current section":"");}
    }
    void FitHelpRows()
    {
        double width=Math.Min(210,Math.Max(90,Scroller.ActualWidth*.34));
        foreach(var row in Sections.Children.OfType<Grid>())row.ColumnDefinitions[0].Width=new GridLength(width);
    }
}
