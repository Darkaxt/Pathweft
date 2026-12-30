// AMB-30, AMB-44 (docs/AMBILIGHT-PARITY.md): pictures of light kinds for Quick Controls, adapted from
// https://github.com/Darkaxt/OpenRGB-Ambient at 61e5113 (assets/office/devices/*.png), named by kind only.
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileExplorer.Ambient;

internal static class AmbientKindIcons
{
    const int FewestKeys = 17;
    static readonly Dictionary<string, ImageSource> cache = new(StringComparer.OrdinalIgnoreCase);

    /// Kind key for embedded pictures: keyboard, laptop, mouse, strip, light-bars, desk-strip or lamp. "other": nothing tells it, and it has no picture.
    internal static string Key(AmbientLight light, AmbientDevice device)
    {
        bool Called(params string[] words) => words.Any(w => light.Name.Contains(w, StringComparison.OrdinalIgnoreCase));
        bool Model(string code) => light.Name.Contains(code, StringComparison.OrdinalIgnoreCase)
            || light.Id.Contains(code, StringComparison.OrdinalIgnoreCase)
            || device?.Info?.Model?.Contains(code, StringComparison.OrdinalIgnoreCase) == true;
        string told = light.Kind is { Length: > 0 } ? light.Kind : light.Leds?.Kind;
        if (device is { Shared: true } || told == "laptop" || Called("laptop")) return "laptop";
        // the OpenRGB program tells only "keyboard" of a laptop's own light; its id and name are those of OfficeAmbience.cpp
        if ((device?.Kind ?? told) != "mouse" && (light.Id == "Legion" || Model("Lenovo Legion"))) return "laptop";
        if (device?.Kind is "keyboard" or "mouse") return device.Kind;
        if (Model("H8048") || told is "light-bars" or "light_bars" or "bars") return "light-bars";
        if (Model("MAGRGB") || told is "desk-strip" or "desk_strip") return "desk-strip";
        if (told is "keyboard" or "mouse" or "strip" or "lamp") return told;
        if (Called("keyboard")) return "keyboard";
        if (Called("mouse")) return "mouse";
        if (Called("light bar", "bars")) return "light-bars";
        if (Called("lamp", "bulb")) return "lamp";
        if (Called("desk")) return "desk-strip";
        if (Called("strip", "neon", "rope")) return "strip";
        if (light.Leds is { Matrix: true } leds) return leds.Count < FewestKeys ? "mouse" : "keyboard";
        if (device?.Network is { Sections: > 0 } || device == null && light.Leds is { Count: > 3 }) return "strip";
        return "other";
    }

    /// Cached 64px picture for the kind, or null when nothing tells the kind: it keeps its sign.
    internal static ImageSource Picture(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (cache)
        {
            if (cache.TryGetValue(key, out var found)) return found;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"ambient-kind-{key}.png");
            if (stream == null) return cache[key] = null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 64;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return cache[key] = image;
        }
    }
}
