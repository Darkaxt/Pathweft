using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;

namespace FileExplorer.Thermals;

// LN-14, LN-16 (docs/LENOVO.md): the main display's colours for the keyboard and the lamp arrays. The helper runs this in the user's
// session, because the hardware service cannot see the screen. It asks the service every 2 seconds whether an active effect shows the
// screen; while one does it reads the screen into a tiny picture about 16 times a second and sends one colour per light position.
// The picture is never stored. After Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Controllers/SpectrumKeyboardBacklightController.cs (AuroraRefreshAsync, ApplyVantageColorBoost), WPF/Utils/SpectrumScreenCapture.cs.
internal sealed class LightScreen : IDisposable
{
    internal sealed record Request(int Columns, int Rows, bool Boost);

    const int Fine = 4; // samples per position and direction, averaged
    static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(60), Ask = TimeSpan.FromSeconds(2), Retry = TimeSpan.FromSeconds(1);

    static LightScreen current;
    readonly CancellationTokenSource stop = new();
    readonly Func<object, CancellationToken, Task<JsonElement?>> send;
    readonly Func<int, int, byte[]> read;
    readonly Func<bool> displayOn;
    readonly NetworkClient pipe;
    readonly Thread worker;
    // AMB-22: the light engine has the keyboard, or was promised it. A request is sent under the lock, so none that still has colours for
    // the keyboard is under way after a promise.
    static readonly object turn = new();
    static bool? keyboardTaken; // null: nobody has said yet
    static int promises, told;
    readonly Func<bool?> holder;
    readonly Func<bool> elsewhere;

    /// holder: whether the light engine has the keyboard; null: not known now. elsewhere: the engine of another Windows session has the lights.
    internal LightScreen(Func<object, CancellationToken, Task<JsonElement?>> send = null, Func<int, int, byte[]> read = null, Func<bool> displayOn = null, Func<bool?> holder = null, Func<bool> elsewhere = null)
    {
        if (send == null)
        {
            // Its own connection: a slow firmware answer to somebody else must not hold up the colours.
            pipe = new NetworkClient(HardwareClient.Shared.PipeName, "hardware service");
            send = (fields, cancel) => pipe.RequestAsync("lights_screen", fields, cancel);
            holder ??= () => Ambient.AmbientEngine.HasKeyboard(engine);
            elsewhere ??= () => Ambient.AmbientEngine.IsElsewhere();
        }
        this.holder = holder;
        this.elsewhere = elsewhere;
        this.send = send;
        this.read = read ?? ReadColours;
        this.displayOn = displayOn ?? DisplayPower.IsOn;
        worker = new Thread(Run) { IsBackground = true, Name = "Screen colours", Priority = ThreadPriority.BelowNormal };
        worker.Start();
    }

    /// The helper follows the setting: on while a keyboard profile or a light device has the Screen colours effect.
    internal static void Use(bool on)
    {
        if (on == (current != null)) return;
        var ended = current;
        current = on ? new LightScreen() : null;
        ended?.Dispose();
    }

    /// Called when effects were changed or read: notes whether any of them shows the screen and has the helper follow. A service
    /// that does not answer leaves the setting as it is.
    internal static async Task NoteAsync(CancellationToken cancel)
    {
        bool? wanted;
        try { wanted = await AnyAsync(LaptopClient.Pipe, cancel); }
        catch (InvalidOperationException) { return; } // asked again at the next change
        if (wanted is not { } on || on == ThermalsSettings.Read().LightScreen) return;
        ThermalsSettings.Set(ThermalsSettings.LightScreenKey, on);
        if (Settings.Profile != null) return;
        try { await Agent.ApplyAsync(Environment.ProcessPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    internal static async Task<bool?> AnyAsync(NetworkClient from, CancellationToken cancel)
    {
        static bool Shows(JsonElement e) => HardwareClient.Text(e, "type") == "screen";
        static bool List(JsonElement e) => e.TryGetProperty("effects", out var all) && all.ValueKind == JsonValueKind.Array && all.EnumerateArray().Any(Shows);
        if (await from.RequestAsync("laptop_status", null, cancel).ConfigureAwait(false) is not { } laptop) return null;
        if (laptop.TryGetProperty("keyboard", out var k) && HardwareClient.Text(k, "kind") == "keys")
            for (int profile = 1; profile <= 6; profile++)
            {
                if (await from.RequestAsync("laptop_lights", new { get = "profile", profile }, cancel).ConfigureAwait(false) is not { } answer) return null;
                if (List(answer)) return true;
            }
        if (await from.RequestAsync("lamps_status", null, cancel).ConfigureAwait(false) is not { } lamps) return null;
        if (lamps.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array)
            foreach (var d in devices.EnumerateArray())
            {
                if (!d.TryGetProperty("on", out var on) || on.ValueKind != JsonValueKind.True) continue;
                if (await from.RequestAsync("lamps_get", new { id = HardwareClient.Text(d, "id"), get = "effects" }, cancel).ConfigureAwait(false) is not { } answer) return null;
                if (List(answer) || answer.TryGetProperty("rest", out var rest) && Shows(rest)) return true;
            }
        return false;
    }

    /// True when neither the service nor a request of ours writes to the laptop's keyboard any more.
    internal static async Task<bool> LeaveKeyboardAsync(CancellationToken cancel)
    {
        await Task.Run(() => { lock (turn) { keyboardTaken = true; promises++; } }, cancel).ConfigureAwait(false);
        try
        {
            if (await LaptopClient.Pipe.RequestAsync("lights_screen", new { keyboard = false }, cancel).ConfigureAwait(false) is not { } answer) return LampsClient.NoService();
            var left = HasLeft(answer);
            if (left == null && Interlocked.Exchange(ref told, 1) == 0) Agent.Log("lights: the keyboard stays with the hardware service, an older one that does not say when it has let go of it");
            return left == true;
        }
        catch (InvalidOperationException error) when (error.Message == LampsClient.NoSuchPart) { return true; }
    }

    /// Whether the service writes to the keyboard no more. Null: it does not say, as one from before the ambient lights.
    internal static bool? HasLeft(JsonElement answer) => answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("keyboard_held", out var held) ? null
        : held.ValueKind switch { JsonValueKind.False => true, JsonValueKind.True => false, _ => null };

    static int Promises { get { lock (turn) return promises; } }

    /// What the engine has said. That it does not have the keyboard counts only when it was asked after the last promise.
    static void Heard(bool? taken, int asked)
    {
        lock (turn) if (taken is { } now && (now || asked == promises)) keyboardTaken = now;
    }

    void Run()
    {
        var cancel = stop.Token;
        while (!cancel.IsCancellationRequested)
        {
            // the helper of that session does all of this; whatever this one said would take the keyboard from its engine, or from its effect
            if (elsewhere?.Invoke() == true) { cancel.WaitHandle.WaitOne(Ask); continue; }
            if (holder != null) { int asked = Promises; Heard(holder(), asked); }
            Request wanted = displayOn() ? Send(null, null) : null;
            ThermalsSettings.Values strength = null;
            long readAt = 0;
            var next = Ask;
            while (wanted != null && !cancel.IsCancellationRequested)
            {
                if (!displayOn()) break;
                long began = Stopwatch.GetTimestamp();
                byte[] colours = read(wanted.Columns, wanted.Rows);
                // Locked, another session's desktop or a program that forbids it: the service gives the lights back after 2 seconds.
                if (colours == null) { next = Retry; break; }
                if (wanted.Boost)
                {
                    if (strength == null || Stopwatch.GetElapsedTime(readAt) >= Ask) { strength = ThermalsSettings.Read(); readAt = Stopwatch.GetTimestamp(); }
                    Stronger(colours, strength);
                }
                var took = Stopwatch.GetElapsedTime(began);
                wanted = Send(wanted, colours);
                // A slow read is made less often, so this never takes more than about an eighth of one core.
                var left = Frame - Stopwatch.GetElapsedTime(began);
                cancel.WaitHandle.WaitOne(took * 7 > left ? took * 7 : left);
            }
            cancel.WaitHandle.WaitOne(next);
        }
    }

    Request Send(Request of, byte[] colours)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            string text = colours == null ? null : Convert.ToBase64String(colours);
            lock (turn)
            {
                bool taken = keyboardTaken ?? holder != null; // until the engine has said that it does not have it
                object fields = text == null ? taken ? new { keyboard = false } : null
                    : taken ? new { keyboard = false, columns = of.Columns, rows = of.Rows, colours = text } : new { columns = of.Columns, rows = of.Rows, colours = text };
                return send(fields, limit.Token).GetAwaiter().GetResult() is { } answer ? Parse(answer) : null;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException) { return null; }
    }

    static Request Parse(JsonElement answer) =>
        answer.TryGetProperty("wanted", out var w) && w.ValueKind == JsonValueKind.Object && HardwareClient.Number(w, "columns") is double c and >= 1 and <= 64 && HardwareClient.Number(w, "rows") is double r and >= 1 and <= 36
            ? new((int)c, (int)r, w.TryGetProperty("boost", out var b) && b.ValueKind == JsonValueKind.True) : null;

    /// The toolkit's stronger colours: dark ones go out, weak ones are lifted to the target and made pure, greys stay grey. Its
    /// brightness value is a share in percent.
    internal static void Stronger(byte[] colours, ThermalsSettings.Values s)
    {
        int floor = s.BoostFloor, target = Math.Max(floor + 1, s.BoostTarget);
        for (int i = 0; i + 2 < colours.Length; i += 3)
        {
            int r = colours[i], g = colours[i + 1], b = colours[i + 2], most = Math.Max(r, Math.Max(g, b)), before = most;
            if (most == 0 || most < floor) { colours[i] = colours[i + 1] = colours[i + 2] = 0; continue; }
            if (most < target)
            {
                double scale = (double)target / most;
                r = Math.Min(255, (int)Math.Round(r * scale)); g = Math.Min(255, (int)Math.Round(g * scale)); b = Math.Min(255, (int)Math.Round(b * scale));
                most = Math.Max(r, Math.Max(g, b));
            }
            int spread = most - Math.Min(r, Math.Min(g, b));
            if (spread * 8 < most)
            {
                byte grey = before >= s.BoostWhite ? (byte)255 : (byte)before;
                colours[i] = colours[i + 1] = colours[i + 2] = grey;
                continue;
            }
            double hue = most == r ? (g - b) * 60.0 / spread + (g < b ? 360 : 0) : most == g ? (b - r) * 60.0 / spread + 120 : (r - g) * 60.0 / spread + 240;
            double least = floor + (255 - floor) * s.BoostBright / 100.0;
            double light = before >= target ? 1 : (least + (double)(before - floor) / (target - floor) * (255 - least)) / 255;
            (double R, double G, double B) = Pure(hue);
            (colours[i], colours[i + 1], colours[i + 2]) = ((byte)Math.Round(R * light), (byte)Math.Round(G * light), (byte)Math.Round(B * light));
        }
    }

    static (double, double, double) Pure(double hue)
    {
        double x = 255 * (1 - Math.Abs(hue / 60 % 2 - 1));
        return hue switch { < 60 => (255, x, 0), < 120 => (x, 255, 0), < 180 => (0, 255, x), < 240 => (0, x, 255), < 300 => (x, 0, 255), _ => (255, 0, x) };
    }

    static readonly Ambient.AmbientClient engine = new(Ambient.AmbientEngine.Find);

    /// AMB-35: the light engine is the only reader of the screen while it runs.
    static byte[] ReadColours(int columns, int rows)
    {
        int asked = Promises;
        var colours = Ambient.AmbientEngine.Grid(engine, columns, rows, out bool runs, out var keyboard);
        Heard(keyboard, asked);
        return runs ? colours : ReadScreen(columns, rows);
    }

    /// The main display as columns by rows colours, or null when Windows does not let it be read now.
    static byte[] ReadScreen(int columns, int rows)
    {
        int wide = columns * Fine, high = rows * Fine;
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        IntPtr memory = IntPtr.Zero, picture = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            var info = new BitmapInfo { Size = 40, Width = wide, Height = -high, Planes = 1, BitCount = 32 };
            memory = CreateCompatibleDC(screen);
            picture = CreateDIBSection(screen, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (memory == IntPtr.Zero || picture == IntPtr.Zero) return null;
            old = SelectObject(memory, picture);
            SetStretchBltMode(memory, 3 /* COLORONCOLOR: no filtering over the whole screen */);
            if (!StretchBlt(memory, 0, 0, wide, high, screen, 0, 0, GetDeviceCaps(screen, 8 /* HORZRES */), GetDeviceCaps(screen, 10 /* VERTRES */), 0x00CC0020)) return null;
            GdiFlush();
            var pixels = new byte[wide * high * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return Average(pixels, columns, rows);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memory, old);
            if (picture != IntPtr.Zero) DeleteObject(picture);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// Blue, green, red, unused per sample, Fine by Fine samples per position.
    internal static byte[] Average(byte[] pixels, int columns, int rows)
    {
        var colours = new byte[columns * rows * 3];
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                int r = 0, g = 0, b = 0;
                for (int y = 0; y < Fine; y++)
                    for (int x = 0; x < Fine; x++)
                    {
                        int at = ((row * Fine + y) * columns * Fine + column * Fine + x) * 4;
                        b += pixels[at]; g += pixels[at + 1]; r += pixels[at + 2];
                    }
                int to = (row * columns + column) * 3;
                (colours[to], colours[to + 1], colours[to + 2]) = ((byte)(r / (Fine * Fine)), (byte)(g / (Fine * Fine)), (byte)(b / (Fine * Fine)));
            }
        return colours;
    }

    public void Dispose()
    {
        stop.Cancel();
        worker.Join(3000);
        pipe?.Dispose();
        // The token source is left to the collector: a worker that did not end in time still waits on it.
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPerMeter, YPerMeter, Used, Important, Colours; }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, int fromWidth, int fromHeight, uint operation);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();

    /// Whether the display is on, told by Windows (GUID_CONSOLE_DISPLAY_STATE) without a window.
    static class DisplayPower
    {
        static readonly Lock gate = new();
        static volatile bool on = true;
        static bool listening;
        static readonly Callback told = (_, type, setting) =>
        {
            // POWERBROADCAST_SETTING: a GUID, the data's length, the data. 0 is off, 1 on, 2 dimmed.
            if (type == 0x8013 && setting != IntPtr.Zero) on = Marshal.ReadInt32(setting, 20) != 0;
            return 0;
        };

        internal static bool IsOn()
        {
            lock (gate)
                if (!listening)
                {
                    listening = true; // for the process's life; asked only while the effect is in use
                    var parameters = new Subscribe { Callback = Marshal.GetFunctionPointerForDelegate(told) };
                    var display = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");
                    PowerSettingRegisterNotification(ref display, 2 /* DEVICE_NOTIFY_CALLBACK */, ref parameters, out _);
                }
            return on;
        }

        delegate int Callback(IntPtr context, int type, IntPtr setting);
        [StructLayout(LayoutKind.Sequential)] struct Subscribe { public IntPtr Callback, Context; }
        [DllImport("powrprof.dll")] static extern int PowerSettingRegisterNotification(ref Guid setting, int flags, ref Subscribe recipient, out IntPtr handle);
    }
}
