// LN-14, LN-16 (docs/LENOVO.md): the main display's colours for lights. Pathweft's helper reads the screen in the user's session
// and sends one colour per light position (lights_screen); this hands them to the keyboard and the lamp arrays that want them and
// ends the effect when the helper falls silent.
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware;

/// Lights that can show the screen. The members are called on pipe threads and return at once; the device work is queued.
internal interface IScreenLights
{
    /// How many columns and rows of colours it can use now, or null while no active effect shows the screen.
    (int Columns, int Rows)? ScreenWanted { get; }
    /// The effect asks for stronger colours, which the helper computes.
    bool ScreenBoost => false;
    /// AMB-22: the keyboard is left out while Pathweft's light engine drives it.
    bool IsKeyboard => false;
    /// AMB-22: colours are shown, on their way, or being ended: nobody else may write to it yet.
    bool ScreenHeld => false;
    /// Three bytes (red, green, blue) per position, row by row from the top left. Newer colours replace ones not shown yet.
    void ScreenFrame(int columns, int rows, byte[] colours);
    /// No more colours come: the device gets its own effect back.
    void ScreenEnded();
}

internal sealed class ScreenColours : IDisposable
{
    public const int MaxColumns = 64, MaxRows = 36;
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(2);
    private readonly IScreenLights[] lights;
    private readonly Timer watch;
    private readonly object sync = new();
    private long last;
    private bool withoutKeyboard;

    public ScreenColours(params IScreenLights[] lights)
    {
        this.lights = lights;
        watch = new(_ => { lock (sync) if (last != 0 && Stopwatch.GetElapsedTime(last) >= Silence) End(); }, null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
    }

    private bool Mine(IScreenLights l) => !(Volatile.Read(ref withoutKeyboard) && l.IsKeyboard);

    /// The largest grid any of them can use.
    private (int Columns, int Rows)? Wanted()
    {
        (int Columns, int Rows)? all = null;
        foreach (var l in lights)
            if (Mine(l) && l.ScreenWanted is { } w) all = (Math.Max(all?.Columns ?? 1, w.Columns), Math.Max(all?.Rows ?? 1, w.Rows));
        return all is { } a ? (Math.Min(a.Columns, MaxColumns), Math.Min(a.Rows, MaxRows)) : null;
    }

    public object Dispatch(JsonElement r)
    {
        LeaveKeyboard(r.TryGetProperty("keyboard", out var with) && with.ValueKind == JsonValueKind.False);
        if (r.TryGetProperty("colours", out var text) && text.ValueKind == JsonValueKind.String)
        {
            int Size(string name, int max) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= 1 && n <= max ? n : throw new RequestException($"{name} is 1 to {max}");
            int columns = Size("columns", MaxColumns), rows = Size("rows", MaxRows);
            if (!text.TryGetBytesFromBase64(out byte[] colours) || colours.Length != columns * rows * 3) throw new RequestException("colours must be three bytes per position");
            lock (sync)
            {
                foreach (var l in lights) if (Mine(l) && l.ScreenWanted != null) l.ScreenFrame(columns, rows, colours);
                last = Stopwatch.GetTimestamp();
            }
        }
        return new { ok = true, wanted = Wanted() is { } w ? new { columns = w.Columns, rows = w.Rows, boost = lights.Any(l => Mine(l) && l.ScreenWanted != null && l.ScreenBoost) } : null, keyboard_held = lights.Any(l => l.IsKeyboard && l.ScreenHeld) };
    }

    /// Each request says it anew, so a sender that ends leaves nothing behind.
    private void LeaveKeyboard(bool leave)
    {
        lock (sync)
        {
            if (leave == withoutKeyboard) return;
            Volatile.Write(ref withoutKeyboard, leave);
            if (leave) foreach (var l in lights) if (l.IsKeyboard) l.ScreenEnded();
        }
    }

    private void End()
    {
        last = 0;
        foreach (var l in lights) l.ScreenEnded();
    }

    public void Dispose()
    {
        watch.Dispose();
        lock (sync) if (last != 0) End();
    }
}
