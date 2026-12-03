using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileExplorer.StartMenu;

/// SAB-27 (S108; owner, 2026-12-03: "Own styles in code, but the first versions should be a 1 to 1 copy/inspired on the
/// SAB files."): Pathweft's own Windows 7 and Plain8 Start menu styles, drawn without StartAllBack's style files. Each
/// is the parts the menu uses with their properties, as StartAllBack's files define them, and each part's images drawn
/// here from their measurements (StartMenuStyleData.cs, made by scripts/Measure-StartMenuStyles.py): every pixel column
/// as colour stops with straight gradients between them. The result is a StartMenuTheme like one read from a file, so
/// the menu draws Pathweft's styles and any other style file in StartAllBack's Styles folder the same way.
internal static partial class StartMenuStyles
{
    internal sealed record StyleData(string Name, PartData[] Parts, Dictionary<int, ImageData> Images);
    internal sealed record PartData(string Class, int Part, int Image, int[] Dpi, int[] MinDpi, int Count, int Layout, int SizingType,
        int[] Sizing, int[] Content, int? Text, int? Fill);
    /// An image's measurements: runs of identical columns, each run its column count, its stop count and the stops
    /// (row, ARGB), the colour between two stops changing evenly.
    internal sealed record ImageData(int Width, int Height, uint[] Columns);

    /// The style names Pathweft draws itself, as StartAllBack names their files.
    internal static readonly string[] Names = ["Windows 7", "Plain8"];

    static readonly Dictionary<string, StartMenuTheme> built = new(StringComparer.OrdinalIgnoreCase);

    /// Pathweft's own style for a visual-style value ("Windows 7.msstyles", "Plain8", or a path to either), else null.
    internal static StartMenuTheme Get(string alterStyle)
    {
        if (string.IsNullOrWhiteSpace(alterStyle)) return null;
        string name = Path.GetFileNameWithoutExtension(alterStyle.Trim());
        if (!Names.Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
        lock (built)
        {
            if (!built.TryGetValue(name, out var theme))
                built[name] = theme = Build(name.Equals("Plain8", StringComparison.OrdinalIgnoreCase) ? Plain8() : Windows7());
            return theme;
        }
    }

    static StartMenuTheme Build(StyleData style)
    {
        var images = new Dictionary<int, BitmapSource>();
        BitmapSource Image(int id)
        {
            if (id <= 0 || !style.Images.TryGetValue(id, out var data)) return null;
            if (!images.TryGetValue(id, out var b)) images[id] = b = Draw(data);
            return b;
        }
        var parts = new Dictionary<(string Class, int Part), StartMenuTheme.Part>();
        foreach (var p in style.Parts)
        {
            var dpi = new List<BitmapSource>(); var min = new List<int>();
            for (int i = 0; i < p.Dpi.Length; i++)
                if (Image(p.Dpi[i]) is { } b) { dpi.Add(b); min.Add(p.MinDpi[i] > 0 ? p.MinDpi[i] : 96 * (i + 1)); }
            parts[(p.Class, p.Part)] = new StartMenuTheme.Part(Image(p.Image), [.. dpi], [.. min], p.Count, p.Layout == 1,
                Margins(p.Sizing), Margins(p.Content), Colour(p.Text), Colour(p.Fill), p.SizingType != 0);
        }
        return new StartMenuTheme("Pathweft:" + style.Name, parts);
    }

    // MARGINS: left, right, top, bottom
    static Thickness Margins(int[] m) => m == null ? default : new Thickness(m[0], m[2], m[1], m[3]);
    // COLORREF: red in the low byte
    static Color? Colour(int? v) => v is int c ? Color.FromRgb((byte)c, (byte)(c >> 8), (byte)(c >> 16)) : null;

    /// The image drawn from its column stops, premultiplied as WPF draws it.
    static BitmapSource Draw(ImageData data)
    {
        int w = data.Width, h = data.Height;
        var pixels = new uint[w * h];
        var c = data.Columns;
        int x = 0;
        for (int i = 0; i < c.Length && x < w;)
        {
            int count = (int)c[i], stops = (int)c[i + 1];
            int first = i + 2;
            i = first + 2 * stops;
            for (int column = x; column < Math.Min(w, x + count); column++)
            {
                if (stops == 1) { pixels[(int)c[first] * w + column] = Premultiply(c[first + 1]); continue; }
                for (int s = 0; s + 1 < stops; s++)
                {
                    int y0 = (int)c[first + 2 * s], y1 = (int)c[first + 2 * s + 2];
                    uint a = c[first + 2 * s + 1], b = c[first + 2 * s + 3];
                    for (int y = y0; y <= y1; y++)
                        pixels[y * w + column] = Premultiply(Mix(a, b, y1 == y0 ? 0 : (double)(y - y0) / (y1 - y0)));
                }
            }
            x += count;
        }
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        bitmap.Freeze();
        return bitmap;
    }

    static uint Mix(uint a, uint b, double t)
    {
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            double from = (a >> shift) & 0xFF, to = (b >> shift) & 0xFF;
            result |= (uint)Math.Clamp((int)Math.Round(from + (to - from) * t), 0, 255) << shift;
        }
        return result;
    }

    static uint Premultiply(uint argb)
    {
        uint alpha = argb >> 24;
        if (alpha == 255) return argb;
        uint P(int shift) => (((argb >> shift) & 0xFF) * alpha + 127) / 255;
        return alpha << 24 | P(16) << 16 | P(8) << 8 | P(0);
    }
}
