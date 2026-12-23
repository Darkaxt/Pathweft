// LN-06 (docs/LENOVO.md): the keyboard backlight. Ported from Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Controllers/RGBKeyboardBacklightController.cs,
// SpectrumKeyboardBacklightController.cs, Features/WhiteKeyboardBacklight, Native.cs.
using System.Globalization;
using System.Text.Json;

namespace Pathweft.Hardware.Laptop;

/// The four-zone keyboard's setting. The device cannot be read, so Pathweft keeps what it last set.
internal sealed class ZoneLights
{
    public static readonly string[] Effects = ["off", "static", "breathing", "wave_left", "wave_right", "smooth"];
    public string Effect { get; set; } = "static";
    /// 1 (slowest) to 4 (fastest).
    public int Speed { get; set; } = 2;
    /// 1 low, 2 high.
    public int Brightness { get; set; } = 2;
    public string[] Colours { get; set; } = ["FFFFFF", "FFFFFF", "FFFFFF", "FFFFFF"];

    public ZoneLights Normalize()
    {
        if (!Effects.Contains(Effect)) Effect = "static";
        Speed = Math.Clamp(Speed, 1, 4);
        Brightness = Math.Clamp(Brightness, 1, 2);
        Colours = Enumerable.Range(0, 4).Select(i => Colours != null && i < Colours.Length && IsColour(Colours[i]) ? Colours[i].ToUpperInvariant() : "FFFFFF").ToArray();
        return this;
    }

    internal static bool IsColour(string text) => text is { Length: 6 } && uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);

    /// The 33-byte report: CC 16, effect, speed, brightness, four colours, a zero, the wave's direction, 13 zeros.
    public byte[] Encode()
    {
        var report = new byte[LenovoKeyboard.ZoneReport];
        report[0] = 0xCC;
        report[1] = 0x16;
        if (Effect == "off") return report;
        report[2] = (byte)(Effect switch { "breathing" => 3, "wave_left" or "wave_right" => 4, "smooth" => 6, _ => 1 });
        report[3] = (byte)(Effect == "static" ? 0 : Speed);
        report[4] = (byte)Brightness;
        for (int zone = 0; zone < 4; zone++)
            Convert.FromHexString(Effect is "static" or "breathing" ? Colours[zone] : "FFFFFF").CopyTo(report, 5 + zone * 3);
        report[18] = (byte)(Effect == "wave_right" ? 1 : 0); // left to right
        report[19] = (byte)(Effect == "wave_left" ? 1 : 0);
        return report;
    }
}

internal sealed partial class LenovoKeyboard : IDisposable
{
    public const int ZoneReport = 33, KeyReport = 960;
    private const uint White = 0x83102144, Settings = 0x831020E8;
    private readonly LenovoIo io;
    private readonly LenovoMachine machine;
    private readonly ILenovoLights device;
    private readonly bool panelLight, logo;
    private bool owned;

    /// "keys", "zones", "white" or null.
    public string Kind { get; }
    /// The white backlight's highest level.
    public int Levels { get; }
    /// PC-13: why four-zone control was refused (e.g. multiple matching HID interfaces).
    public string RefusalReason { get; }

    public LenovoKeyboard(LenovoIo io, LenovoCapabilities has)
    {
        this.io = io;
        machine = has.Machine;
        // Several of the vendor's devices can have the long report; the keyboard is the one that says it is compatible.
        for (int skip = 0; (device = Open(KeyReport, skip)) != null && !Compatible(); skip++) { device.Dispose(); device = null; }
        if (device != null)
        {
            Kind = "keys";
            // Only the full layout, 9 rows of 22, has the logo on the keyboard's device (GetKeyboardLayoutAsync).
            try { logo = Answer(Request(0xC4, 7)) is { } count && count[5] == 9 && count[6] == 22; }
            catch (Exception ex) when (LenovoIo.Failed(ex)) { }
            return;
        }
        // PC-13: four-zone keyboard is controlled only when exactly one physical device matches.
        // Two HID collections of the same parent device count as one keyboard.
        var firstZone = Open(ZoneReport, 0);
        if (firstZone != null)
        {
            bool ambiguous = false;
            for (int skip = 1; Open(ZoneReport, skip) is { } nextZone; skip++)
            {
                bool sameDevice = !string.IsNullOrEmpty(firstZone.ParentId)
                    && string.Equals(firstZone.ParentId, nextZone.ParentId, StringComparison.OrdinalIgnoreCase);
                nextZone.Dispose();
                if (!sameDevice) { ambiguous = true; break; }
            }
            if (ambiguous)
            {
                firstZone.Dispose();
                RefusalReason = "Multiple matching four-zone keyboard interfaces were found; nothing is sent.";
                return;
            }
            device = firstZone;
            Kind = "zones";
            return;
        }
        try
        {
            if (!LenovoFeatures.LightsExcluded(has.Machine)
                && LenovoFeatures.LightRow(io.Rows("LENOVO_LIGHTING_DATA", "Lighting_ID", "Control_Interface", "Lighting_Type"), 0, 0, 1))
            {
                io.LightGet(0);
                (Kind, Levels, panelLight) = ("white", 2, true);
                return;
            }
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { }
        try
        {
            uint caps = io.Energy(White, 1);
            if ((caps & 1) != 0 && caps >> 1 >= 1) (Kind, Levels) = ("white", (int)Math.Min(caps >> 1, 7));
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { }
        if (Kind != null) return;
        try { if ((io.Energy(Settings, 2) & 16) != 0) (Kind, Levels) = ("white", 1); }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { }
    }

    private ILenovoLights Open(int length, int skip)
    {
        try { return io.Do("the keyboard", h => h.Lights(length, skip)); }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { return null; }
    }

    // --- per-key: report 7, operation, size C0, 3, then the value ---

    private static byte[] Request(byte operation, byte value = 0)
    {
        var report = new byte[KeyReport];
        (report[0], report[1], report[2], report[3], report[4]) = (7, operation, 0xC0, 3, value);
        return report;
    }
    private byte[] Answer(byte[] request) => io.Do("the keyboard", _ => device.Set(request) ? device.Get() : null) ?? throw new InvalidOperationException("the keyboard did not answer");
    private int Ask(byte operation) => Answer(Request(operation))[4];
    private void Tell(byte operation, int value)
    {
        if (!io.Do("the keyboard", _ => device.Set(Request(operation, (byte)value)))) throw new InvalidOperationException("the keyboard refused the setting");
    }
    private bool Compatible()
    {
        try { return Ask(0xD1) == 0; }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { return false; }
    }

    private const byte GetBrightness = 0xCD, SetBrightness = 0xCE, GetProfile = 0xCA, SetProfile = 0xC8, ResetProfile = 0xC9, GetLogo = 0xA5, SetLogo = 0xA6;

    // The white backlight through the driver (WhiteKeyboardDriverBacklightFeature.cs).
    private static uint Guard(uint caps) => (caps & ~1u) << 3;

    private int WhiteLevel()
    {
        if (panelLight) return Math.Clamp(io.LightGet(0).Level - 1, 0, Levels);
        if (Levels == 1 && !HasWhite()) return (io.Energy(Settings, 2) & 32) != 0 ? 1 : 0;
        uint state = io.Energy(White, Guard(io.Energy(White, 1)) | 2);
        return (int)((state & 0xF) >> 1);
    }
    private bool HasWhite()
    {
        try { return (io.Energy(White, 1) & 1) != 0; }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { return false; }
    }

    public object Snapshot(ZonePresets zonePresets, string screenState = "off")
    {
        var zp = zonePresets ?? ZonePresets.Default();
        return Kind switch
        {
            "keys" => new { kind = Kind, brightness = Ask(GetBrightness), profile = Ask(GetProfile), logo = logo ? Ask(GetLogo) == 1 : (bool?)null, screen = screenState },
            "zones" => new { kind = Kind, active = zp.Active, presets = zp.Presets, zones = zp.Current },
            "white" => new { kind = Kind, level = WhiteLevel(), levels = Levels },
            _ => RefusalReason != null ? new { kind = (string)null, note = RefusalReason } : null,
        };
    }

    /// One keyboard request; the four-zone presets to keep, or null.
    public ZonePresets Set(JsonElement r, ZonePresets now)
    {
        int? Number(string name, int min, int max)
        {
            if (!r.TryGetProperty(name, out var v)) return null;
            return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= min && n <= max ? n : throw new LaptopException($"{name} is {min} to {max}.");
        }
        switch (Kind)
        {
            case "keys":
                if (Number("brightness", 0, 9) is int brightness) Tell(SetBrightness, brightness);
                if (Number("profile", 1, 6) is int profile) Tell(SetProfile, profile);
                if (logo && r.TryGetProperty("logo", out var light) && light.ValueKind is JsonValueKind.True or JsonValueKind.False) Tell(SetLogo, light.GetBoolean() ? 1 : 0);
                if (Number("reset_profile", 1, 6) is int reset) Tell(ResetProfile, reset);
                return null;
            case "white":
                if (Number("level", 0, Levels) is not int level) return null;
                if (panelLight) io.LightSet(0, 0, level + 1);
                else if (Levels == 1 && !HasWhite()) io.Energy(Settings, level == 1 ? 0x8u : 0x9u);
                else io.Energy(White, Guard(io.Energy(White, 1)) | (uint)level << 16 | 3);
                return null;
            case "zones":
                var next = now?.Clone() ?? ZonePresets.Default();
                if (r.TryGetProperty("import", out var importText) && importText.ValueKind == JsonValueKind.String)
                {
                    next = ZonePresets.FromToolkit(importText.GetString());
                    Send(next.ToSend());
                    return next;
                }
                if (r.TryGetProperty("next", out var nextFlag) && nextFlag.ValueKind == JsonValueKind.True)
                {
                    next.Active = (next.Active + 1) % 5;
                    if (next.Active > 0) next.LastUsed = next.Active;
                    Send(next.ToSend());
                    return next;
                }
                if (r.TryGetProperty("on", out var onFlag) && onFlag.ValueKind == JsonValueKind.True)
                {
                    if (next.Active > 0) return null;
                    next.Active = next.LastUsed;
                    Send(next.ToSend());
                    return next;
                }
                if (Number("preset", 0, 4) is int preset)
                {
                    next.Active = preset;
                    if (preset > 0) next.LastUsed = preset;
                    Send(next.ToSend());
                    return next;
                }
                if (r.TryGetProperty("effect", out var effect))
                {
                    if (effect.ValueKind != JsonValueKind.String || !ZoneLights.Effects.Contains(effect.GetString()))
                        throw new LaptopException("No such keyboard effect.");
                    if (effect.GetString() == "off")
                    {
                        next.Active = 0;
                        Send(next.ToSend());
                        return next;
                    }
                }
                bool hasEdit = r.TryGetProperty("effect", out _) || r.TryGetProperty("speed", out _) || r.TryGetProperty("brightness", out _)
                    || r.TryGetProperty("colours", out _) || (r.TryGetProperty("same_colour", out var sc) && sc.ValueKind == JsonValueKind.True);
                if (!hasEdit) return null;
                if (next.Active == 0) next.Active = next.LastUsed;
                var target = next.Presets[next.Active - 1];
                if (r.TryGetProperty("effect", out var ef)) target.Effect = ef.GetString();
                target.Speed = Number("speed", 1, 4) ?? target.Speed;
                target.Brightness = Number("brightness", 1, 2) ?? target.Brightness;
                if (r.TryGetProperty("colours", out var colours))
                {
                    if (colours.ValueKind != JsonValueKind.Array || colours.GetArrayLength() != 4 || colours.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String || !ZoneLights.IsColour(c.GetString())))
                        throw new LaptopException("The keyboard takes four hex colours.");
                    target.Colours = colours.EnumerateArray().Select(c => c.GetString()).ToArray();
                }
                if (r.TryGetProperty("same_colour", out var same) && same.ValueKind == JsonValueKind.True)
                    target.Colours = [target.Colours[0], target.Colours[0], target.Colours[0], target.Colours[0]];
                next.Normalize();
                Send(next.ToSend());
                return next;
            default: throw new LaptopException("This laptop has no keyboard backlight Pathweft can set.");
        }
    }

    /// Sends the four-zone setting; the first time Windows' side takes the light over from the firmware.
    public void Send(ZoneLights zones)
    {
        if (!owned)
        {
            try { io.ZoneSet("SetLightControlOwner", 1); }
            catch (WmiUnavailableException) { }
            owned = true;
        }
        if (!io.Do("the keyboard", _ => device.Set(zones.Encode()))) throw new InvalidOperationException("the keyboard refused the setting");
    }

    /// The firmware takes the light back while the laptop sleeps.
    public void Forget() => owned = false;

    public void Dispose() => device?.Dispose();
}
