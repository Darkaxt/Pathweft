// LN-12, LN-14 (docs/LENOVO.md): per-key keyboard map, profile, live state and screen-colour reports, after Lenovo Legion
// Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Controllers/SpectrumKeyboardBacklightController.cs, Native.cs, Utils/Compatibility.cs, System/Management/WMI.LenovoLightingData.cs.
using System.Buffers.Binary;

namespace Pathweft.Hardware.Laptop;

internal sealed record SpectrumMap(string Layout, string Keys, int[][] Grid, int[] Extra, string[] Types, int Columns, int Rows, bool IsOneZone);

internal sealed partial class LenovoKeyboard
{
    private const byte GetKeyCount = 0xC4, GetKeyPage = 0xC5, SetEffect = 0xCB, GetEffect = 0xCC, ScreenStartStop = 0xD0, ScreenSendBitmap = 0xA1;

    private static readonly HashSet<string> Zone24Machines = new(StringComparer.OrdinalIgnoreCase)
    {
        "83F2", "83LT", "83F3", "83F0", "83LY", "83M0", "83F1", "83NX", "83N2", "83LU",
        "83NN", "83JE", "83JF", "83JG", "83JH", "83Q1", "83Q6", "83Q8", "83RW", "83VK",
    };
    private static readonly HashSet<string> PerKeyMachines = new(StringComparer.OrdinalIgnoreCase)
    {
        "83KY", "83F5", "83LV", "83F6", "83F4", "83RU", "83RV", "83EY",
    };
    private static readonly HashSet<string> AltFullMachines = new(StringComparer.OrdinalIgnoreCase) { "83G0", "83AG" };

    private static readonly HashSet<string> HiddenOneZone =
    [
        "screen", "audio_bounce", "audio_ripple", "colour_change", "colour_wave",
        "raining", "spiral_rainbow", "ripples", "smooth", "lightning",
    ];
    private static readonly HashSet<string> Hidden24Zone = ["screen", "lightning", "raining", "ripples"];

    private SpectrumMap spectrumMap;

    private static byte[] PageRequest(byte parameter, byte index)
    {
        var report = new byte[KeyReport];
        (report[0], report[1], report[2], report[3], report[4], report[5]) = (7, GetKeyPage, 0xC0, 3, parameter, index);
        return report;
    }

    /// Reads the keyboard's key map and layout once per service run.
    public SpectrumMap Map()
    {
        if (spectrumMap != null) return spectrumMap;
        if (Kind != "keys") throw new LaptopException("This laptop has no per-key keyboard.");

        var count = Answer(Request(GetKeyCount, 7));
        int rows = Math.Min((int)count[5], 32);
        int columns = Math.Min((int)count[6], 32);

        var grid = new int[rows][];
        var allKeys = new HashSet<int>();
        for (int y = 0; y < rows; y++)
        {
            var page = Answer(PageRequest(7, (byte)y));
            grid[y] = new int[columns];
            for (int x = 0; x < columns; x++)
            {
                int code = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(6 + x * 3 + 1, 2));
                grid[y][x] = code;
                if (code > 0) allKeys.Add(code);
            }
        }

        var extraPage = Answer(PageRequest(8, 0));
        var extra = new List<int>();
        for (int x = 0; x < columns; x++)
        {
            int code = BinaryPrimitives.ReadUInt16LittleEndian(extraPage.AsSpan(6 + x * 3 + 1, 2));
            if (code > 0) { extra.Add(code); allKeys.Add(code); }
        }

        int? keyboardType = KeyboardType();
        bool is24Zone = Zone24Machines.Contains(machine.Type);
        bool isPerKey = PerKeyMachines.Contains(machine.Type);
        bool isOneZone = keyboardType == 4 || (keyboardType == null && !is24Zone && !isPerKey && machine.Generation >= 10);

        string layout = isOneZone ? "zone1"
            : is24Zone ? "zones24"
            : (columns, rows) switch
            {
                (22, 9) when AltFullMachines.Contains(machine.Type) => "full_alternative",
                (22, 9) => "full",
                (20, 8) => "front",
                _ => "keyboard",
            };

        string keys = allKeys.Contains(0xA9) ? "jis" : allKeys.Contains(0xA8) ? "iso" : "ansi";
        string[] types = SpectrumEffects.AllTypeIds.Where(t => !IsHidden(t, isOneZone, is24Zone)).ToArray();
        return spectrumMap = new(layout, keys, grid, [.. extra], types, columns, rows, isOneZone);
    }

    private bool IsHidden(string type, bool isOneZone, bool is24Zone) =>
        isOneZone ? HiddenOneZone.Contains(type)
        : is24Zone ? Hidden24Zone.Contains(type)
        : machine.Generation >= 10 && type == "screen";

    private int? KeyboardType()
    {
        try
        {
            var rows = io.Rows("LENOVO_LIGHTING_DATA", "Lighting_Type");
            if (rows.Count == 0) return null;
            foreach (var row in rows)
            {
                if (row.TryGetValue("Lighting_Type", out var v) && v != null)
                {
                    int t = (Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) >> 1) & 7;
                    if (t != 0) return t;
                }
            }
            return 0;
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { return null; }
    }

    public int ActiveProfile() => Ask(GetProfile);
    public int Brightness() => Ask(GetBrightness);

    public (SpectrumEffect[] Effects, string Revision) ReadProfile(int profile)
    {
        if (Kind != "keys") throw new LaptopException("This laptop has no per-key keyboard.");
        if (profile is < 1 or > 6) throw new LaptopException("Profile is 1 to 6.");
        var bytes = Answer(Request(GetEffect, (byte)profile));
        var (_, effects) = SpectrumEffects.Decode(bytes);
        return (effects, SpectrumEffects.Revision(effects));
    }

    public (SpectrumEffect[] Effects, string Revision, string[] Mismatched) WriteProfile(int profile, SpectrumEffect[] effects, string revision)
    {
        if (Kind != "keys") throw new LaptopException("This laptop has no per-key keyboard.");
        if (profile is < 1 or > 6) throw new LaptopException("Profile is 1 to 6.");
        if (revision != null)
        {
            var current = ReadProfile(profile);
            if (!string.Equals(revision, current.Revision, StringComparison.OrdinalIgnoreCase))
                throw new LaptopException("The profile changed since; look at it again.");
        }
        bool isOneZone = Map().IsOneZone;
        var compressed = SpectrumEffects.Compress(effects);
        var report = SpectrumEffects.Encode(profile, compressed, isOneZone);
        if (!io.Do("the keyboard", _ => device.Set(report)))
            throw new InvalidOperationException("the keyboard refused the profile");
        var readBack = ReadProfile(profile);
        var mismatched = SpectrumEffects.Mismatched(compressed, readBack.Effects, isOneZone);
        return (readBack.Effects, readBack.Revision, mismatched);
    }

    /// Plain feature read (no preceding SetFeature), up to 190 key states starting at offset 4.
    public int[][] ReadState()
    {
        if (Kind != "keys") throw new LaptopException("This laptop has no per-key keyboard.");
        var report = io.Do("the keyboard", _ => device.Get()) ?? throw new InvalidOperationException("the keyboard did not answer");
        var seen = new HashSet<int>();
        var list = new List<int[]>();
        for (int i = 0; i < 190 && 4 + i * 5 + 5 <= report.Length; i++)
        {
            int pos = 4 + i * 5;
            int code = BinaryPrimitives.ReadUInt16LittleEndian(report.AsSpan(pos, 2));
            if (code == 0 || !seen.Add(code)) continue;
            int rgb = (report[pos + 2] << 16) | (report[pos + 3] << 8) | report[pos + 4];
            list.Add([code, rgb]);
        }
        return [.. list];
    }

    public void ScreenStart(int profile)
    {
        var report = new byte[KeyReport];
        (report[0], report[1], report[2], report[3], report[4], report[5]) = (7, ScreenStartStop, 0xC0, 3, 1, (byte)profile);
        if (!io.Do("the keyboard", _ => device.Set(report)))
            throw new InvalidOperationException("the keyboard refused screen colours");
    }

    public void ScreenStop(int profile)
    {
        var report = new byte[KeyReport];
        (report[0], report[1], report[2], report[3], report[4], report[5]) = (7, ScreenStartStop, 0xC0, 3, 2, (byte)profile);
        io.Do("the keyboard", _ => device.Set(report));
    }

    /// Sends one A1 bitmap report for the mapped keys and additional lights (average colour in R, G, B order).
    public void ScreenBitmap(int columns, int rows, byte[] colours)
    {
        var map = Map();
        if (map.Columns == 0 || map.Rows == 0) return;
        var report = new byte[KeyReport];
        (report[0], report[1], report[2], report[3]) = (7, ScreenSendBitmap, 0xC0, 3);
        int pos = 4;
        long sumR = 0, sumG = 0, sumB = 0;
        int count = 0;

        for (int y = 0; y < map.Rows; y++)
        {
            int srcY = y * rows / map.Rows;
            for (int x = 0; x < map.Columns; x++)
            {
                int code = map.Grid[y][x];
                if (code <= 0 || pos + 5 > KeyReport) continue;
                int srcX = x * columns / map.Columns;
                int idx = (srcY * columns + srcX) * 3;
                byte r = colours[idx], g = colours[idx + 1], b = colours[idx + 2];
                sumR += r; sumG += g; sumB += b; count++;
                BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(pos, 2), (ushort)code);
                report[pos + 2] = r;
                report[pos + 3] = g;
                report[pos + 4] = b;
                pos += 5;
            }
        }

        byte avgR = count > 0 ? (byte)(sumR / count) : (byte)0;
        byte avgG = count > 0 ? (byte)(sumG / count) : (byte)0;
        byte avgB = count > 0 ? (byte)(sumB / count) : (byte)0;
        foreach (int code in map.Extra)
        {
            if (code <= 0 || pos + 5 > KeyReport) break;
            BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(pos, 2), (ushort)code);
            report[pos + 2] = avgR;
            report[pos + 3] = avgG;
            report[pos + 4] = avgB;
            pos += 5;
        }

        if (!io.Do("the keyboard", _ => device.Set(report)))
            throw new InvalidOperationException("the keyboard refused the screen frame");
    }
}
