// AMB-65 (docs/AMBILIGHT-PARITY.md): the cards of the Lights page's first tab: two columns where there is room, each filled from the top, and
// one under the other in a narrow window. The picture is as large as the window's height leaves it beside what has to be seen with it.
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer.Ambient;

internal sealed class AmbientColumns : Panel
{
    const double Gap = 12, Two = 980, LeastPicture = 240;
    const double Around = 34, Above = 66; // what the picture's card has beside and above the picture itself
    readonly FrameworkElement picture, under;
    readonly HashSet<UIElement> right;
    double view = 600, aspect = 16.0 / 9, left;
    bool wide;

    /// all: in the order of a narrow window, the picture first. under: what is to be seen with the picture, below it. right: those of the right column.
    internal AmbientColumns(FrameworkElement[] all, FrameworkElement under, FrameworkElement[] right)
    {
        (picture, this.under, this.right) = (all[0], under, [.. right]);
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
                tall = Math.Max(LeastPicture, view - Gap - under.DesiredSize.Height);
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
