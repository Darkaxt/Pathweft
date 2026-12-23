#if DEBUG
using System.Collections.Concurrent;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-14 (docs/LENOVO.md), the helper's part: which colours it makes of a picture and when it reads the screen. The screen and the
// service are fakes here; the real display is never read by a check.
public partial class MainWindow
{
    static async Task VerifyLightScreenAsync(Action<bool, string> check)
    {
        // Two positions beside each other, 4 by 4 samples each: half red and half black, and plain blue (samples are blue, green, red).
        var pixels = new byte[8 * 4 * 4];
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 8; x++)
                if (x < 2) pixels[(y * 8 + x) * 4 + 2] = 200; else if (x >= 4) pixels[(y * 8 + x) * 4] = 90;
        check(LightScreen.Average(pixels, 2, 1).SequenceEqual(new byte[] { 100, 0, 0, 0, 0, 90 }), "LN-14 a light gets the average of its place on the screen, as red, green and blue");

        var values = ThermalsSettings.Read() with { BoostFloor = 20, BoostTarget = 80, BoostWhite = 224, BoostBright = 50 };
        byte[] One(byte r, byte g, byte b, ThermalsSettings.Values v = null) { byte[] c = [r, g, b]; LightScreen.Stronger(c, v ?? values); return c; }
        check(One(0, 0, 0, values with { BoostFloor = 0 }).SequenceEqual(new byte[] { 0, 0, 0 }) && One(19, 10, 0).SequenceEqual(new byte[] { 0, 0, 0 }), "LN-14 stronger colours: darker than the floor goes out, and black stays black with a floor of 0");
        check(One(100, 98, 99).SequenceEqual(new byte[] { 100, 100, 100 }) && One(230, 228, 229).SequenceEqual(new byte[] { 255, 255, 255 }), "LN-14 stronger colours: a grey stays grey, and from the white value on it is white");
        check(One(200, 40, 40).SequenceEqual(new byte[] { 255, 0, 0 }) && One(0, 0, 90).SequenceEqual(new byte[] { 0, 0, 255 }), "LN-14 stronger colours: from the target on a colour is pure and at full brightness");
        // Halfway between floor and target: the least is 20 + 235 * 50% = 137.5, half the way to 255 is 196.25.
        check(One(0, 50, 0).SequenceEqual(new byte[] { 0, 196, 0 }) && One(0, 50, 0, values with { BoostBright = 100 }).SequenceEqual(new byte[] { 0, 255, 0 }), "LN-14 stronger colours: a weak colour is lifted by the brightness share, a percentage");

        // The loop: nothing is read while no effect wants it; then colours are sent until it is not wanted any more.
        var sent = new ConcurrentQueue<(int Columns, int Rows, int Bytes)>();
        int reads = 0, asks = 0;
        bool wanted = false, on = true, readable = true;
        Task<JsonElement?> Service(object fields, CancellationToken cancel)
        {
            var e = JsonSerializer.SerializeToElement(fields);
            if (fields == null) Interlocked.Increment(ref asks);
            else sent.Enqueue((e.GetProperty("columns").GetInt32(), e.GetProperty("rows").GetInt32(), Convert.FromBase64String(e.GetProperty("colours").GetString()).Length));
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true, wanted = Volatile.Read(ref wanted) ? new { columns = 6, rows = 2, boost = false } : null }));
        }
        byte[] Screen(int columns, int rows) { Interlocked.Increment(ref reads); return Volatile.Read(ref readable) ? new byte[columns * rows * 3] : null; }
        using (new LightScreen(Service, Screen, () => Volatile.Read(ref on)))
        {
            check(await UntilTrue(() => Task.FromResult(Volatile.Read(ref asks) >= 1), 4000) && Volatile.Read(ref reads) == 0, "LN-14 the screen is not read while no active effect shows it");
            Volatile.Write(ref wanted, true);
            check(await UntilTrue(() => Task.FromResult(sent.Count >= 5), 6000) && sent.All(s => s == (6, 2, 36)), "LN-14 while an effect shows the screen, one colour per position is sent");
            Volatile.Write(ref on, false);
            await Task.Delay(300);
            int before = Volatile.Read(ref reads);
            await Task.Delay(400);
            check(Volatile.Read(ref reads) == before, "LN-14 the screen is not read while the display is off");
            Volatile.Write(ref on, true); Volatile.Write(ref readable, false);
            check(await UntilTrue(() => Task.FromResult(Volatile.Read(ref reads) > before), 5000), "LN-14 the screen is read again when the display is on");
            int refused = Volatile.Read(ref reads), colours = sent.Count;
            await Task.Delay(1500);
            check(sent.Count == colours && Volatile.Read(ref reads) - refused <= 2, "LN-14 a screen that cannot be read (locked) is tried once a second and nothing is sent");
        }
        int ended = Volatile.Read(ref asks) + Volatile.Read(ref reads);
        await Task.Delay(300);
        check(Volatile.Read(ref asks) + Volatile.Read(ref reads) == ended, "LN-14 the helper's reader ends with the setting");
    }
}
#endif
