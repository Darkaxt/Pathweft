// THERM-17: the cooler's light strip, ported from THRM internal/device/rgb.go and the smart-temperature bands
// (internal/types/types.go).
namespace Pathweft.Hardware.Cooler;

internal readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Parse(string hex)
    {
        string text = (hex ?? "").TrimStart('#');
        if (text.Length != 6 || !int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out int value))
            throw new CoolerException("colours are six-digit hex values such as FF0000");
        return new((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }
    public override string ToString() => $"{R:X2}{G:X2}{B:X2}";
}

internal sealed record LightBand(int MinTemp, int Preset);

internal static class CoolerLights
{
    public const int Leds = 6, Keyframes = 10, Frames = 19, ProgramLength = Frames * 10;
    public static readonly string[] Modes = ["off", "smart_temp", "single", "multi", "rotation", "flow", "breathing"];
    private static readonly Rgb Red = new(255, 0, 0), Green = new(0, 255, 0), Blue = new(0, 128, 255), White = new(255, 255, 255);

    public static byte Speed(string speed) => speed switch { "fast" => 0x05, "slow" => 0x0F, _ => 0x0A };

    /// The custom-mode program: header [00,02,00,lastKeyframe,ticks,brightness], then LED-major colours at
    /// 6 + 30·LED + 3·keyframe; everything else zero. 184 useful bytes padded to 19 frames of 10.
    public static byte[] Program(string mode, IReadOnlyList<Rgb> colours, string speed, int brightness)
    {
        byte ticks = Speed(speed);
        byte bright = (byte)Math.Clamp(brightness, 0, 100);
        var program = new byte[ProgramLength];
        void Header(int last, byte t) { program[1] = 2; program[3] = (byte)last; program[4] = t; program[5] = bright; }
        void Set(int led, int keyframe, Rgb c) { int o = 6 + 30 * led + 3 * keyframe; program[o] = c.R; program[o + 1] = c.G; program[o + 2] = c.B; }
        switch (mode)
        {
            case "single":
                Header(0, 0x0A);
                for (int led = 0; led < Leds; led++) Set(led, 0, colours.Count > 0 ? colours[0] : White);
                break;
            case "multi":
            {
                Rgb[] three = [Red, Green, Blue];
                for (int i = 0; i < 3 && i < colours.Count; i++) three[i] = colours[i];
                Header(0, 0x0A);
                for (int led = 0; led < Leds; led++) Set(led, 0, three[led % 3]);
                break;
            }
            case "rotation":
            {
                var list = colours.Count == 0 ? [Red] : colours.Take(6).ToArray();
                Header(Leds - 1, ticks);
                for (int led = 0; led < Leds; led++)
                    for (int keyframe = 0; keyframe < Leds; keyframe++)
                    {
                        int index = (led + keyframe) % Leds;
                        if (index < list.Length) Set(led, keyframe, list[index]);
                    }
                break;
            }
            case "flow":
            {
                Rgb[] palette = [Red, new(255, 255, 0), Green, new(0, 255, 255), new(0, 0, 255), new(255, 0, 255)];
                Header(palette.Length - 1, ticks);
                for (int led = 0; led < Leds; led++)
                    for (int keyframe = 0; keyframe < palette.Length; keyframe++) Set(led, keyframe, palette[(led + keyframe) % palette.Length]);
                break;
            }
            case "breathing":
            {
                var list = colours.Count == 0 ? [Red] : colours.Take(5).ToArray();
                Header(list.Length * 2 - 1, ticks);
                // Odd keyframes stay black, so the firmware fades each colour out before the next.
                for (int led = 0; led < Leds; led++)
                    for (int i = 0; i < list.Length; i++) Set(led, i * 2, list[i]);
                break;
            }
            default: throw new CoolerException("unknown light mode " + mode);
        }
        return program;
    }

    public static readonly LightBand[] DefaultBands = [new(0, 1), new(71, 2), new(81, 3)];

    /// At most five bands in the given order; the first starts at 0, each next at least one above the previous and at most
    /// 110 (truncated where impossible); a preset outside 1..5 becomes 1.
    public static LightBand[] Normalize(IEnumerable<LightBand> bands)
    {
        var result = new List<LightBand>();
        foreach (var band in bands ?? [])
        {
            if (result.Count == 5) break;
            int min = result.Count == 0 ? 0 : Math.Max(Math.Min(band.MinTemp, 110), result[^1].MinTemp + 1);
            if (min > 110) break;
            result.Add(new(min, band.Preset is >= 1 and <= 5 ? band.Preset : 1));
        }
        return result.Count == 0 ? DefaultBands : [.. result];
    }

    /// First time: the highest band whose minimum is at or below the temperature. Then move up while
    /// temp ≥ next minimum + h, down while temp &lt; current minimum − h.
    public static int Select(LightBand[] bands, int hysteresis, int temp, int current)
    {
        int h = Math.Clamp(hysteresis, 0, 10);
        if (current < 0 || current >= bands.Length)
        {
            int index = 0;
            for (int i = 0; i < bands.Length; i++) if (bands[i].MinTemp <= temp) index = i;
            return index;
        }
        while (current + 1 < bands.Length && temp >= bands[current + 1].MinTemp + h) current++;
        while (current > 0 && temp < bands[current].MinTemp - h) current--;
        return current;
    }
}
