// AMB-65 (docs/AMBILIGHT-PARITY.md): the cards of the Lights page's first tab: two columns where there is room, each filled from the top, and
// one under the other in a narrow window. The picture is as large as the window's height leaves it beside what has to be seen with it.
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer.Ambient;

internal sealed class AmbientColumns : Panel
{
    const double Gap = 12, Two = 980, LeastPicture = 280;
    const double Around = 34, Above = 66; // what the picture's card has beside and above the picture itself
    readonly FrameworkElement picture, under;
    readonly HashSet<UIElement> right;
    readonly Func<double> unfolded;
    double view = 600, aspect = 16.0 / 9, left;
    bool wide;

    /// all: in the order of a narrow window, the picture first. under: what is to be seen with the picture, below it. right: those of the right column.
    /// unfolded: how much of under was opened by hand, which goes on below and leaves the picture as it is.
    internal AmbientColumns(FrameworkElement[] all, FrameworkElement under, FrameworkElement[] right, Func<double> unfolded)
    {
        (picture, this.under, this.right, this.unfolded) = (all[0], under, [.. right], unfolded);
        foreach (var card in all) Children.Add(card);
    }

    /// The height that is seen without scrolling.
    internal double View { set { if (view != value) { view = value; InvalidateMeasure(); } } }
    /// The proportions of the picture.
    internal double Aspect { set { if (aspect != value) { aspect = value; InvalidateMeasure(); } } }
    internal bool Wide => wide;
    /// The card at the top of each column.
    internal FrameworkElement[] Heads => [.. Children.OfType<FrameworkElement>().Where(c => c.IsVisible).GroupBy(InRight).OrderBy(g => g.Key).Select(g => g.First())];

    bool InRight(UIElement card) => wide && right.Contains(card);

    protected override Size MeasureOverride(Size room)
    {
        double width = double.IsInfinity(room.Width) ? Two : room.Width, tall = Math.Max(LeastPicture, view);
        wide = width >= Two;
        left = width;
        if (wide)
        {
            double both = width - Gap;
            left = both * 0.6;
            for (int i = 0; i < 2; i++) // the height of the levels can change with the width
            {
                under.Measure(new(left, double.PositiveInfinity));
                tall = Math.Max(LeastPicture, view - Gap - under.DesiredSize.Height + unfolded());
                left = Math.Clamp((tall - Above) * aspect + Around, both * 0.5, both * 0.625);
            }
        }
        double[] ends = [0, 0];
        foreach (UIElement card in Children)
        {
            bool beside = InRight(card);
            card.Measure(new(beside ? width - Gap - left : left, card == picture ? tall : double.PositiveInfinity));
            Next(ends, beside, card);
        }
        return new(width, Math.Max(ends[0], ends[1]));
    }

    protected override Size ArrangeOverride(Size room)
    {
        double[] ends = [0, 0];
        foreach (UIElement card in Children)
        {
            bool beside = InRight(card);
            double top = Next(ends, beside, card);
            card.Arrange(new(beside ? left + Gap : 0, top, beside ? Math.Max(0, room.Width - Gap - left) : left, card.DesiredSize.Height));
        }
        return room;
    }

    /// Where the card begins in its column, which then ends below it.
    static double Next(double[] ends, bool beside, UIElement card)
    {
        ref double end = ref ends[beside ? 1 : 0];
        double top = end == 0 || card.DesiredSize.Height == 0 ? end : end + Gap;
        end = top + card.DesiredSize.Height;
        return top;
    }
}

/// The lights of the first tab: two side by side where there is room, and each line as high as what stands in it.
internal sealed class AmbientPairs : Panel
{
    const double Two = 480;

    /// How much higher the lines are for the groups that are unfolded in them.
    internal double Unfolded => Lines(Across(DesiredSize.Width, Children.Count), c => c.DesiredSize.Height).Sum() - Lines(Across(DesiredSize.Width, Children.Count), c => c.DesiredSize.Height - Groups(c)).Sum();

    static double Groups(UIElement row) => ((Panel)row).Children.OfType<StackPanel>().Sum(g => g.DesiredSize.Height);

    static int Across(double width, int count) => count > 1 && width >= Two ? 2 : 1;

    protected override Size MeasureOverride(Size room)
    {
        double width = double.IsInfinity(room.Width) ? Two : room.Width;
        int across = Across(width, Children.Count);
        foreach (UIElement child in Children) child.Measure(new(width / across, double.PositiveInfinity));
        return new(width, Lines(across, c => c.DesiredSize.Height).Sum());
    }

    protected override Size ArrangeOverride(Size room)
    {
        int across = Across(room.Width, Children.Count);
        double[] lines = [.. Lines(across, c => c.DesiredSize.Height)];
        double top = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            Children[i].Arrange(new(i % across * room.Width / across, top, room.Width / across, lines[i / across]));
            if (i % across == across - 1) top += lines[i / across];
        }
        return room;
    }

    IEnumerable<double> Lines(int across, Func<UIElement, double> height) => Children.Cast<UIElement>().Chunk(across).Select(line => line.Max(height));
}
