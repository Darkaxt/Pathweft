// AMB-45 (docs/AMBILIGHT-PARITY.md): a colour for each LED of a light: its LEDs as a drawing and as a list with number and name, which
// pick the same ones, and a colour for those that are picked or for all.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Thermals;

internal sealed class LightLedColours : StackPanel
{
    readonly LightMap map = new() { MaxHeight = 190, Margin = new(0, 4, 0, 6) };
    readonly ListBox list = new() { SelectionMode = SelectionMode.Extended, MaxHeight = 150 };
    readonly Button some = new() { Content = "Colour\u2026", IsEnabled = false }, all = new() { Content = "All\u2026" };
    readonly TextBlock said = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    readonly ListBoxItem[] rows;
    readonly Border[] samples;
    readonly TextBlock[] codes;
    readonly string[] colours;
    readonly Func<string, string> pick;
    bool joining;

    /// now: what each LED begins with, white where it is not known. pick: asks for a colour, beginning with this one; null when it was cancelled.
    internal LightLedColours(LightLeds leds, int count, string[] now, Func<string, string> pick)
    {
        this.pick = pick;
        colours = [.. Enumerable.Range(0, count).Select(i => now != null && i < now.Length && now[i] is { Length: 6 } known ? known : "FFFFFF")];
        (rows, samples, codes) = (new ListBoxItem[count], new Border[count], new TextBlock[count]);
        for (int i = 0; i < count; i++)
        {
            string name = $"{i + 1}  {(leds != null && i < leds.Names.Length ? leds.Names[i] : "LED")}";
            samples[i] = new() { Width = 14, Height = 14, CornerRadius = new(3), BorderThickness = new(1), Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            samples[i].SetResourceReference(Border.BorderBrushProperty, "Muted");
            codes[i] = new() { Margin = new(12, 0, 0, 0) };
            var words = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
            DockPanel.SetDock(samples[i], Dock.Left); DockPanel.SetDock(codes[i], Dock.Right);
            rows[i] = new() { Content = new DockPanel { Children = { samples[i], codes[i], words } }, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new(6, 2, 6, 2) };
            rows[i].SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
            AutomationProperties.SetName(rows[i], name);
            list.Items.Add(rows[i]);
        }
        AutomationProperties.SetName(map, "LEDs of the light");
        AutomationProperties.SetName(list, "LEDs of the light, by number");
        AutomationProperties.SetName(some, "Colour for the picked LEDs");
        AutomationProperties.SetName(all, "Colour for all LEDs");
        all.Margin = new(4, 0, 0, 0);
        foreach (var button in new[] { some, all }) button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        said.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var spots = (leds?.Spots ?? []).Where(s => s.Id >= 0 && s.Id < count).ToArray();
        map.SetSpots(spots);
        map.Visibility = spots.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        map.SelectionChanged += () => Join(() =>
        {
            for (int i = 0; i < rows.Length; i++) rows[i].IsSelected = map.Selected.Contains(i);
            if (Array.Find(rows, r => r.IsSelected) is { } first) list.ScrollIntoView(first);
        });
        list.SelectionChanged += (_, _) => Join(() => map.Select(Picked()));
        some.Click += (_, _) => Give(Picked());
        all.Click += (_, _) => Give([.. Enumerable.Range(0, colours.Length)]);
        Children.Add(map); Children.Add(list);
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 0), Children = { some, all, said } });
        ShowColours(); ShowPicked();
    }

    internal string[] Colours => [.. colours];

    int[] Picked() => [.. Enumerable.Range(0, rows.Length).Where(i => rows[i].IsSelected)];

    /// One of the two has picked: the other one follows, and does not answer.
    void Join(Action other)
    {
        if (joining) return;
        joining = true;
        try { other(); } finally { joining = false; }
        ShowPicked();
    }

    void Give(int[] leds)
    {
        if (leds.Length == 0 || pick(colours[leds[0]]) is not { } colour) return;
        foreach (int i in leds) colours[i] = colour;
        ShowColours();
    }

    void ShowPicked()
    {
        int picked = Picked().Length;
        some.IsEnabled = picked > 0;
        said.Text = picked == 0 ? "None picked" : picked == 1 ? "1 LED picked" : $"{picked} LEDs picked";
    }

    void ShowColours()
    {
        var live = new Dictionary<int, Color>();
        for (int i = 0; i < colours.Length; i++)
        {
            live[i] = LightStripPreview.Hex(colours[i]);
            samples[i].Background = new SolidColorBrush(live[i]);
            codes[i].Text = colours[i];
        }
        map.SetColours(live);
    }

#if DEBUG
    internal LightMap MapForVerification => map;
    internal ListBox ListForVerification => list;
    internal Button SomeForVerification => some;
    internal Button AllForVerification => all;
#endif
}
