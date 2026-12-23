using Windows.UI.ViewManagement;

namespace FileExplorer.Thermals;

/// The light colour is the Windows accent, independently of Pathweft's appearance settings.
internal static class CoolerAccent
{
    static readonly Lazy<UISettings> WindowsColours = new(() => new UISettings());
    internal static string Read()
    {
        try
        {
            var colour = WindowsColours.Value.GetColorValue(UIColorType.Accent);
            return $"{colour.R:X2}{colour.G:X2}{colour.B:X2}";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { return null; }
    }

    internal static string Resolve(string swatch, string accent) => swatch == "accent" ? accent ?? "FFFFFF" : swatch;
}

/// Only an uninterrupted observation of the same colour qualifies it for an automatic upload.
internal sealed class AccentSettle
{
    string candidate;
    long since;
    internal long Generation { get; private set; }
    internal bool CanDispatch(long now, string colour, string settled, long generation)
        => Observe(now, colour) == settled && Generation == generation;
    internal string Observe(long now, string colour)
    {
        if (candidate != colour) { candidate = colour; since = now; Generation++; }
        return now - since >= 600_000 ? candidate : null;
    }
}
