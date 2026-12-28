// AMB-25 (docs/AMBILIGHT.md): the Lights page's four cards under the page, which are its tabs, as the Network view's widgets are.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace FileExplorer.Ambient;

internal enum AmbientTab { Lights, Map, Day, Devices }

internal sealed partial class AmbientPage
{
    internal sealed class TabCard
    {
        internal Button Root;
        internal TextBlock Heading, Value, Line;
        internal Grid Header;
    }

    static readonly string[] TabNames = ["Lights", "Light map", "Day and night", "Devices"];

    readonly TabCard[] tabCards = new TabCard[4];
    readonly Grid host = new();
    readonly FrameworkElement[] tabs = new FrameworkElement[4]; // made when first opened, and kept: a draft of the map outlives the page
    TextBlock title;
    AmbientTab tab;

    /// Under the page, where the other modes have their cards. The window places it.
    internal UniformGrid Cards { get; } = new() { Rows = 1, Margin = new(0, 10, 0, 0) };
    internal AmbientTab Tab => tab;

    AmbientMapTab MapTab => tabs[(int)AmbientTab.Map] as AmbientMapTab;
    AmbientDayTab DayTab => tabs[(int)AmbientTab.Day] as AmbientDayTab;
    AmbientDevicesTab DevicesTab => tabs[(int)AmbientTab.Devices] as AmbientDevicesTab;

#if DEBUG
    internal TabCard[] CardsForVerification => tabCards;
    internal AmbientMapTab MapForVerification => MapTab;
    internal AmbientDayTab DayForVerification => DayTab;
    internal AmbientDevicesTab DevicesForVerification => DevicesTab;
#endif

    void BuildTabs(FrameworkElement first)
    {
        tabs[0] = first;
        host.Children.Add(first);
        for (int i = 0; i < tabCards.Length; i++)
        {
            var which = (AmbientTab)i;
            var card = tabCards[i] = new() { Heading = new() { Text = TabNames[i], FontSize = 11 }, Value = new() { FontSize = 20, FontWeight = FontWeights.SemiBold }, Line = new() { FontSize = 11 }, Header = new() { MinHeight = 27 } };
            foreach (var text in new[] { card.Heading, card.Value, card.Line }) text.TextTrimming = TextTrimming.CharacterEllipsis;
            card.Heading.VerticalAlignment = VerticalAlignment.Center;
            card.Value.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            foreach (var text in new[] { card.Heading, card.Line }) text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            card.Header.RowDefinitions.Add(new() { Height = GridLength.Auto }); card.Header.RowDefinitions.Add(new() { Height = GridLength.Auto });
            card.Header.ColumnDefinitions.Add(new()); card.Header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            card.Header.Children.Add(card.Heading); card.Header.Children.Add(card.Value);
            card.Root = new Button { Content = new StackPanel { Children = { card.Header, card.Line } }, Padding = new(12, 9, 14, 9), Focusable = true, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            card.Root.SetResourceReference(StyleProperty, "PerformanceCard");
            AutomationProperties.SetName(card.Root, TabNames[i]);
            card.Root.Click += (_, _) => Select(which);
            Cards.Children.Add(card.Root);
        }
        Cards.SizeChanged += (_, e) => Densify(e.NewSize.Width);
        Densify(1200);
        Cards.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = this });
        Select(AmbientTab.Lights);
    }

    /// The value stands under its heading where the cards are narrow, as the network widgets' do.
    void Densify(double width)
    {
        bool compact = width < 900, tight = width < 600;
        for (int i = 0; i < tabCards.Length; i++)
        {
            var card = tabCards[i];
            Grid.SetRow(card.Value, compact ? 1 : 0); Grid.SetColumn(card.Value, compact ? 0 : 1); Grid.SetColumnSpan(card.Value, compact ? 2 : 1);
            card.Value.FontSize = tight ? 11 : compact ? 16 : 20;
            card.Value.Margin = new(compact ? 0 : 5, 0, 0, 0);
            card.Line.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            card.Root.Padding = tight ? new(6, 9, 6, 9) : new(12, 9, 14, 9);
            card.Root.Margin = new(0, 0, i == tabCards.Length - 1 ? 0 : tight ? 4 : 10, 0);
        }
    }

    void Make(AmbientTab which)
    {
        int at = (int)which;
        if (tabs[at] == null)
        {
            tabs[at] = which switch
            {
                AmbientTab.Map => new AmbientMapTab(client),
                AmbientTab.Day => new AmbientDayTab(change => RunAsync(change, State?.At), ScreenPauses, () => refused),
                _ => new AmbientDevicesTab(client, RefreshAsync, ShowOnMap),
            };
            tabs[at].Visibility = Visibility.Collapsed;
            host.Children.Add(tabs[at]);
        }
    }

    internal void Select(AmbientTab which)
    {
        tab = which;
        int at = (int)which;
        Make(which);
        for (int i = 0; i < tabs.Length; i++) if (tabs[i] != null) tabs[i].Visibility = i == at ? Visibility.Visible : Visibility.Collapsed;
        title.Text = TabNames[at];
        DevicesTab?.Show(State);
        DayTab?.Show(State);
        ShowCards();
    }

    /// From Help. Without a light program the first tab says what is the matter.
    internal async Task LeadToAsync(AmbientTab which)
    {
        if (State == null) await RefreshAsync();
        if (tabCards[(int)which].Root.IsEnabled) Select(which);
    }

    void ShowCards()
    {
        for (int i = 0; i < tabCards.Length; i++)
        {
            tabCards[i].Root.Tag = i == (int)tab ? "on" : null;
            AutomationProperties.SetItemStatus(tabCards[i].Root, i == (int)tab ? "Selected" : "");
            // without the light program there is nothing to show; a draft stays reachable
            tabCards[i].Root.IsEnabled = State != null || i == 0 || i == (int)AmbientTab.Map && drafts.LightsChanged;
        }
        void Say(AmbientTab which, string value, string line) => (tabCards[(int)which].Value.Text, tabCards[(int)which].Line.Text) = (value, line);
        string draft = drafts.LightsChanged ? "Unsaved changes" : null, day = drafts.ScreenChanged ? "Unsaved changes" : null;
        if (State is not { } now)
        {
            foreach (var each in Enum.GetValues<AmbientTab>()) Say(each, "\u2014", "");
            if (draft != null) Say(AmbientTab.Map, "\u2014", draft);
            if (day != null) Say(AmbientTab.Day, "\u2014", day);
            return;
        }
        var lights = now.Levels.Lights;
        int there = lights.Count(l => now.Device(l.Id)?.Online ?? l.Online), follow = lights.Count(l => now.Follows(l.Id));
        Say(AmbientTab.Lights, now.Lit ? $"{now.Levels.All:0}%" : "Off", now.Lit ? "All lights" : now.LightsSay is "On" ? "Level 0" : now.LightsSay);
        Say(AmbientTab.Map, follow.ToString(), draft ?? (follow == 1 ? "light follows the screen" : "lights follow the screen"));
        var screen = now.Screen;
        bool resting = screen.Pause.Active || screen.PausedBy != "";
        Say(AmbientTab.Day, !screen.Managed ? "Off" : resting ? "Paused" : screen.Warms ? $"{screen.Temperature:0} K" : $"{screen.Brightness * 100:0}%",
            day ?? (!screen.Managed ? "Warm screen" : resting ? screen.Say : screen.Warms ? $"{screen.Brightness * 100:0}% brightness" : "brightness of the screen"));
        Say(AmbientTab.Devices, $"{there} of {lights.Length}", "connected");
    }
}
