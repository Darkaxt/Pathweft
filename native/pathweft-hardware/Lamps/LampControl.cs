// LN-16 (docs/LENOVO.md): Dynamic Lighting (HID LampArray) service controller.
// One thread, at most 30 updates/s only while moving, a screen frame arrived, or something changed; still pictures are
// written once. Never opens a device for writing before it is turned on.
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Controllers/LampArrayController.cs.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Pathweft.Hardware.Lamps;

internal sealed class LampControl : IScreenLights, IDisposable
{
    private static readonly TimeSpan MinFrameInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan StatusDiscoverCooldown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TransitionDuration = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    private readonly string configPath;
    private readonly ServiceLog log;
    private readonly ILampArrayDiscovery discovery;
    private readonly object sync = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread thread;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly IDisposable hidArrival;

    private LampConfig config;
    private readonly Dictionary<string, ManagedDevice> devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> idToKey = new(StringComparer.Ordinal);
    private LampScreenFrame screenFrame;
    private long lastDiscoverStamp;
    private bool discoverRequested;
    private bool screenDirty;
    private bool disposed;

    private sealed class ManagedDevice
    {
        public string Key { get; init; }
        public string Id { get; init; }
        public LampDeviceDescriptor Descriptor { get; set; }
        public LampBounds Bounds { get; set; }
        public ILampArrayDevice Handle { get; set; }
        public bool Connected { get; set; }
        public string Error { get; set; }
        public int FailCount { get; set; }
        public long NextRetryStamp { get; set; }
        public LampRgb[] LastSent { get; set; }
        public LampRgb[] PreviousColours { get; set; }
        public double TransitionStart { get; set; }
        public bool Transitioning { get; set; }
        public bool Dirty { get; set; }
        public LampEffectInstance RestEffect { get; set; }
        public Dictionary<int, LampEffectInstance> Overrides { get; set; } = [];
    }

    public LampControl(string directory, ServiceLog log, ILampArrayDiscovery discovery)
    {
        configPath = Path.Combine(directory, "lamps.json");
        this.log = log;
        this.discovery = discovery;
        config = LampConfig.Load(configPath, log);
        if (discovery is RealLampArrayDiscovery)
            hidArrival = HidArrivalWatch.Register(DeviceArrived, log);
        if (discovery != null && config.Devices.Values.Any(d => d.On))
            discoverRequested = true;
        thread = new Thread(RunLoop) { IsBackground = true, Name = "LampArray" };
        thread.Start();
    }

    public (int Columns, int Rows)? ScreenWanted
    {
        get
        {
            lock (sync)
            {
                foreach (var d in devices.Values)
                {
                    if (!d.Connected || !config.ForDevice(d.Key).On) continue;
                    if (d.RestEffect?.NeedsScreen == true || d.Overrides.Values.Any(e => e.NeedsScreen))
                        return (32, 18);
                }
                return null;
            }
        }
    }

    public void ScreenFrame(int columns, int rows, byte[] colours)
    {
        lock (sync)
        {
            screenFrame = new LampScreenFrame { Columns = columns, Rows = rows, Colours = colours };
            screenDirty = true;
        }
        wake.Set();
    }

    public void ScreenEnded()
    {
        lock (sync)
        {
            screenFrame = null;
            screenDirty = true;
        }
        wake.Set();
    }

    public void DeviceArrived()
    {
        if (discovery == null) return;
        lock (sync) discoverRequested = true;
        wake.Set();
    }

    public void Resume() => DeviceArrived();

    private void RunLoop()
    {
        while (!disposed)
        {
            bool doDiscover;
            lock (sync)
            {
                doDiscover = discoverRequested;
                discoverRequested = false;
            }
            if (doDiscover && discovery != null)
                DiscoverDevices();

            long frameStart = Stopwatch.GetTimestamp();
            bool anyAnimated = TickDevices();
            int waitMs = anyAnimated
                ? Math.Max(1, (int)(MinFrameInterval - Stopwatch.GetElapsedTime(frameStart)).TotalMilliseconds)
                : NextRetryWaitMs();
            wake.WaitOne(waitMs);
        }
        CloseAllHandles();
    }

    private int NextRetryWaitMs()
    {
        lock (sync)
        {
            int best = 5000;
            long now = Stopwatch.GetTimestamp();
            foreach (var d in devices.Values)
            {
                if (!d.Connected || d.Handle != null || !config.ForDevice(d.Key).On || d.NextRetryStamp == 0) continue;
                int rem = (int)Math.Ceiling(TimeSpan.FromTicks(Math.Max(0, d.NextRetryStamp - now)).TotalMilliseconds);
                // Use Stopwatch frequency conversion safely:
                double ms = (d.NextRetryStamp - now) * 1000.0 / Stopwatch.Frequency;
                rem = ms <= 0 ? 10 : (int)Math.Ceiling(ms);
                if (rem < best) best = rem;
            }
            return Math.Clamp(best, 10, 5000);
        }
    }

    private void DiscoverDevices()
    {
        List<LampDeviceDescriptor> found;
        try { found = discovery.Discover(); }
        catch (Exception ex) { log.Write("Lamps: discovery failed: " + ex.Message); return; }

        lock (sync)
        {
            lastDiscoverStamp = Stopwatch.GetTimestamp();
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            var ordinalByVp = new Dictionary<(ushort, ushort), int>();

            foreach (var desc in found.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                var vp = (desc.VendorId, desc.ProductId);
                int ord = ordinalByVp.GetValueOrDefault(vp);
                ordinalByVp[vp] = ord + 1;
                string key = LampConfig.DeviceKey(desc.VendorId, desc.ProductId, ord);
                string id = LampConfig.DeviceId(key);
                seenKeys.Add(key);
                idToKey[id] = key;

                if (!devices.TryGetValue(key, out var m))
                {
                    m = new ManagedDevice
                    {
                        Key = key,
                        Id = id,
                        Descriptor = desc,
                        Bounds = LampBounds.From(desc.Lamps, desc.Attributes),
                        Connected = true,
                        Dirty = true,
                    };
                    devices[key] = m;
                    RebuildEffects(m, config.ForDevice(key), smooth: false);
                    log.Write($"Lamps: device connected ({desc.Attributes.Kind}, {desc.Attributes.LampCount} lamps).");
                }
                else
                {
                    bool wasDisconnected = !m.Connected;
                    m.Descriptor = desc;
                    m.Bounds = LampBounds.From(desc.Lamps, desc.Attributes);
                    m.Connected = true;
                    if (wasDisconnected)
                    {
                        m.FailCount = 0;
                        m.NextRetryStamp = 0;
                        m.Error = null;
                        m.Dirty = true;
                        log.Write($"Lamps: device reconnected ({desc.Attributes.Kind}, {desc.Attributes.LampCount} lamps).");
                    }
                }
            }

            foreach (var m in devices.Values)
            {
                if (!seenKeys.Contains(m.Key) && m.Connected)
                {
                    m.Connected = false;
                    CloseHandle(m, logChange: false);
                    log.Write($"Lamps: device disconnected ({m.Descriptor.Attributes.Kind}).");
                }
            }
        }
    }

    private bool TickDevices()
    {
        bool anyAnimated = false;
        double time;
        int brightness;
        LampScreenFrame frame;
        bool hadScreenDirty;

        List<ManagedDevice> snapshot;
        lock (sync)
        {
            time = clock.Elapsed.TotalSeconds * (config.Speed / 100.0);
            brightness = config.Brightness;
            frame = screenFrame;
            hadScreenDirty = screenDirty;
            screenDirty = false;
            snapshot = devices.Values.ToList();
        }

        foreach (var m in snapshot)
        {
            bool on;
            lock (sync) on = config.ForDevice(m.Key).On;

            if (!on)
            {
                if (m.Handle != null) CloseHandle(m, logChange: true);
                continue;
            }

            if (!m.Connected) continue;

            if (m.Handle == null)
            {
                long now = Stopwatch.GetTimestamp();
                if (m.NextRetryStamp != 0 && now < m.NextRetryStamp) continue;
                try
                {
                    m.Handle = discovery.Open(m.Descriptor);
                    m.FailCount = 0;
                    m.NextRetryStamp = 0;
                    m.Error = null;
                    m.Dirty = true;
                    log.Write($"Lamps: host control active ({m.Descriptor.Attributes.Kind}).");
                }
                catch (Exception ex)
                {
                    ScheduleRetry(m, ex.Message);
                    continue;
                }
            }

            bool animated;
            bool needsScreen;
            bool transitioning;
            lock (sync)
            {
                animated = (m.RestEffect?.IsAnimated == true) || m.Overrides.Values.Any(e => e.IsAnimated);
                needsScreen = (m.RestEffect?.NeedsScreen == true) || m.Overrides.Values.Any(e => e.NeedsScreen);
                transitioning = m.Transitioning;
            }

            if (animated || transitioning) anyAnimated = true;
            if (!m.Dirty && !animated && !transitioning && !(needsScreen && hadScreenDirty)) continue;

            var lamps = m.Descriptor.Lamps;
            var colours = new LampRgb[lamps.Length];
            double transitionT = 1.0;

            lock (sync)
            {
                if (m.Transitioning)
                {
                    double elapsed = clock.Elapsed.TotalSeconds - m.TransitionStart;
                    if (elapsed >= TransitionDuration.TotalSeconds) { m.Transitioning = false; m.PreviousColours = null; }
                    else transitionT = Math.Clamp(elapsed / TransitionDuration.TotalSeconds, 0, 1);
                }

                for (int i = 0; i < lamps.Length; i++)
                {
                    var eff = m.Overrides.TryGetValue(i, out var ov) ? ov : m.RestEffect;
                    var raw = eff != null ? eff.Sample(i, lamps[i].X, lamps[i].Y, time, m.Bounds, frame) : default;
                    if (m.Transitioning && m.PreviousColours != null && i < m.PreviousColours.Length)
                        raw = LampEffects.Blend(m.PreviousColours[i], raw, transitionT);
                    colours[i] = LampEffects.ApplyBrightness(raw, brightness);
                }
            }

            bool changed = m.Dirty || m.LastSent == null || !colours.AsSpan().SequenceEqual(m.LastSent);
            if (!changed) continue;

            if (!m.Handle.SetColours(colours))
            {
                CloseHandle(m, logChange: false);
                ScheduleRetry(m, "The light device stopped answering.");
                continue;
            }
            lock (sync)
            {
                m.LastSent = colours;
                m.Dirty = false;
            }
        }

        return anyAnimated;
    }

    private void ScheduleRetry(ManagedDevice m, string error)
    {
        TimeSpan delay = Backoff[Math.Min(m.FailCount, Backoff.Length - 1)];
        m.FailCount++;
        m.NextRetryStamp = Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency);
        if (m.Error != error)
        {
            m.Error = error;
            log.Write($"Lamps: {error} Retrying in {(int)delay.TotalSeconds}s.");
        }
    }

    private void CloseHandle(ManagedDevice m, bool logChange)
    {
        var h = m.Handle;
        m.Handle = null;
        if (h == null) return;
        try { h.Dispose(); } catch (Exception) { }
        if (logChange) log.Write($"Lamps: returned device to autonomous mode ({m.Descriptor.Attributes.Kind}).");
    }

    private void CloseAllHandles()
    {
        lock (sync)
        {
            foreach (var m in devices.Values)
                CloseHandle(m, logChange: false);
        }
    }

    private void RebuildEffects(ManagedDevice m, LampDeviceConfig cfg, bool smooth)
    {
        if (smooth && config.Smooth && m.LastSent != null)
        {
            m.PreviousColours = (LampRgb[])m.LastSent.Clone();
            m.TransitionStart = clock.Elapsed.TotalSeconds;
            m.Transitioning = true;
        }
        else
        {
            m.Transitioning = false;
            m.PreviousColours = null;
        }
        m.RestEffect = LampEffects.Create(cfg.Rest);
        m.Overrides = [];
        foreach (var spec in cfg.Effects)
        {
            var inst = LampEffects.Create(spec);
            foreach (int lamp in spec.Lamps ?? [])
                m.Overrides[lamp] = inst;
        }
        m.Dirty = true;
    }

    public object Dispatch(JsonElement request)
    {
        string op = request.GetProperty("op").GetString();
        return op switch
        {
            "lamps_status" => Status(),
            "lamps_get" => Get(request),
            "lamps_set" => Set(request),
            "lamps_file" => ImportFile(request),
            _ => throw new RequestException("unknown op"),
        };
    }

    private object Status()
    {
        if (discovery != null)
        {
            bool shouldDiscover;
            lock (sync) shouldDiscover = lastDiscoverStamp == 0 || Stopwatch.GetElapsedTime(lastDiscoverStamp) >= StatusDiscoverCooldown;
            if (shouldDiscover) DiscoverDevices();
        }
        lock (sync)
        {
            var list = devices.Values.Select(m =>
            {
                var cfg = config.ForDevice(m.Key);
                return new
                {
                    id = m.Id,
                    name = m.Descriptor.Name,
                    kind = m.Descriptor.Attributes.Kind,
                    lamps = m.Descriptor.Attributes.LampCount,
                    on = cfg.On,
                    connected = m.Connected,
                    error = m.Error,
                };
            }).ToArray();
            return new { ok = true, devices = list, brightness = config.Brightness, speed = config.Speed, smooth = config.Smooth };
        }
    }

    private ManagedDevice RequireDevice(JsonElement request)
    {
        string id = request.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : throw new RequestException("missing id");
        if (!idToKey.TryGetValue(id, out string key) || !devices.TryGetValue(key, out var m))
            throw new RequestException("unknown light device");
        return m;
    }

    private object Get(JsonElement request)
    {
        string what = request.TryGetProperty("get", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : throw new RequestException("missing get");
        lock (sync)
        {
            var m = RequireDevice(request);
            if (what == "map")
            {
                var lamps = m.Descriptor.Lamps.Select(l => new
                {
                    n = l.Index,
                    x = Math.Round(l.X * 1000.0, 2),
                    y = Math.Round(l.Y * 1000.0, 2),
                    key = l.InputBinding,
                }).ToArray();
                return new
                {
                    ok = true,
                    width = Math.Round(m.Descriptor.Attributes.WidthUm / 1000.0, 2),
                    height = Math.Round(m.Descriptor.Attributes.HeightUm / 1000.0, 2),
                    lamps,
                };
            }
            if (what == "effects")
            {
                var cfg = config.ForDevice(m.Key);
                return new
                {
                    ok = true,
                    effects = cfg.Effects.Select(e => new { type = e.Type, colours = e.Colours, direction = e.Direction, lamps = e.Lamps }).ToArray(),
                    rest = new { type = cfg.Rest.Type, colours = cfg.Rest.Colours, direction = cfg.Rest.Direction },
                };
            }
            if (what == "state")
            {
                var colours = (m.LastSent ?? new LampRgb[m.Descriptor.Lamps.Length]).Select(LampEffects.ToHex).ToArray();
                return new { ok = true, colours };
            }
            throw new RequestException("unknown get");
        }
    }

    private object Set(JsonElement request)
    {
        lock (sync)
        {
            bool changed = false;
            if (request.TryGetProperty("brightness", out var b) && b.ValueKind == JsonValueKind.Number && b.TryGetInt32(out int bv))
            {
                config.Brightness = Math.Clamp(bv, 0, 100);
                foreach (var d in devices.Values) d.Dirty = true;
                changed = true;
            }
            if (request.TryGetProperty("speed", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out int sv))
            {
                config.Speed = Math.Clamp(sv, 10, 500);
                changed = true;
            }
            if (request.TryGetProperty("smooth", out var sm) && sm.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                config.Smooth = sm.GetBoolean();
                changed = true;
            }
            if (request.TryGetProperty("id", out _))
            {
                var m = RequireDevice(request);
                var cfg = config.ForDevice(m.Key);
                if (request.TryGetProperty("on", out var onEl) && onEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    bool nextOn = onEl.GetBoolean();
                    cfg.On = nextOn;
                    if (nextOn) { m.FailCount = 0; m.NextRetryStamp = 0; m.Error = null; m.Dirty = true; }
                    changed = true;
                }
                if (request.TryGetProperty("effects", out var effEl) || request.TryGetProperty("rest", out _))
                {
                    if (effEl.ValueKind == JsonValueKind.Array)
                    {
                        var list = new List<LampEffectSpec>();
                        foreach (var item in effEl.EnumerateArray())
                            list.Add(ParseEffectElement(item, allowLamps: true));
                        cfg.Effects = list.Where(e => e.Lamps is { Length: > 0 }).ToList();
                    }
                    if (request.TryGetProperty("rest", out var restEl) && restEl.ValueKind == JsonValueKind.Object)
                        cfg.Rest = ParseEffectElement(restEl, allowLamps: false);
                    RebuildEffects(m, cfg, smooth: true);
                    changed = true;
                }
            }
            if (changed) config.Save(configPath);
        }
        wake.Set();
        return new { ok = true, outcome = "applied", message = "" };
    }

    private object ImportFile(JsonElement request)
    {
        string text = request.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : throw new RequestException("missing text");
        lock (sync)
        {
            var m = RequireDevice(request);
            var imported = LampConfig.Import(text, m.Descriptor.Attributes.Kind);
            if (imported.Brightness is int b) config.Brightness = b;
            if (imported.Speed is int s) config.Speed = s;
            if (imported.Smooth is bool sm) config.Smooth = sm;
            var cfg = config.ForDevice(m.Key);
            cfg.Effects = imported.Effects;
            cfg.Rest = imported.Rest;
            RebuildEffects(m, cfg, smooth: true);
            config.Save(configPath);
            wake.Set();
            string msg = imported.LeftOut.Count > 0
                ? "Imported; left out: " + string.Join(", ", imported.LeftOut) + "."
                : "Imported.";
            return new { ok = true, outcome = "applied", message = msg };
        }
    }

    private static LampEffectSpec ParseEffectElement(JsonElement el, bool allowLamps)
    {
        string type = el.TryGetProperty("type", out var tv) && tv.ValueKind == JsonValueKind.String ? tv.GetString() : "static";
        string[] colours = el.TryGetProperty("colours", out var cv) && cv.ValueKind == JsonValueKind.Array
            ? cv.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray()
            : [];
        string dir = el.TryGetProperty("direction", out var dv) && dv.ValueKind == JsonValueKind.String ? dv.GetString() : null;
        int[] lamps = allowLamps && el.TryGetProperty("lamps", out var lv) && lv.ValueKind == JsonValueKind.Array
            ? lv.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray()
            : null;
        return new LampEffectSpec { Type = type, Colours = colours, Direction = dir, Lamps = lamps }.Normalize(allowLamps);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        wake.Set();
        if (!thread.Join(TimeSpan.FromSeconds(5))) CloseAllHandles();
        hidArrival?.Dispose();
        wake.Dispose();
    }

    private sealed class HidArrivalWatch : IDisposable
    {
        private static readonly Guid HidInterface = new("4d1e55b2-f16f-11cf-88cb-001111000030");
        private const int FilterTypeDeviceInterface = 0, ActionArrival = 0, ActionRemoval = 1;
        private readonly Action changed;
        private readonly Callback callback;
        private IntPtr handle;

        private HidArrivalWatch(Action changed) { this.changed = changed; callback = OnNotify; }

        public static HidArrivalWatch Register(Action changed, ServiceLog log)
        {
            var watch = new HidArrivalWatch(changed);
            var filter = new Filter { Size = Marshal.SizeOf<Filter>(), FilterType = FilterTypeDeviceInterface, ClassGuid = HidInterface };
            int res = CM_Register_Notification(ref filter, IntPtr.Zero, watch.callback, out watch.handle);
            if (res == 0) return watch;
            log.Write($"Lamps: HID device-change notices unavailable (CONFIGRET {res}).");
            return null;
        }

        private int OnNotify(IntPtr notify, IntPtr context, int action, IntPtr data, int size)
        {
            if (action is ActionArrival or ActionRemoval) changed();
            return 0;
        }

        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            CM_Unregister_Notification(handle);
            handle = IntPtr.Zero;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int Callback(IntPtr notify, IntPtr context, int action, IntPtr data, int size);

        [StructLayout(LayoutKind.Explicit, Size = 416)]
        private struct Filter
        {
            [FieldOffset(0)] public int Size;
            [FieldOffset(4)] public int Flags;
            [FieldOffset(8)] public int FilterType;
            [FieldOffset(12)] public int Reserved;
            [FieldOffset(16)] public Guid ClassGuid;
        }

        [DllImport("cfgmgr32.dll")] private static extern int CM_Register_Notification(ref Filter filter, IntPtr context, Callback callback, out IntPtr notify);
        [DllImport("cfgmgr32.dll")] private static extern int CM_Unregister_Notification(IntPtr notify);
    }
}
