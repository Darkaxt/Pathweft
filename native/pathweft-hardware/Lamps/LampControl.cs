// LN-16 (docs/LENOVO.md): Dynamic Lighting (HID LampArray) service controller.
// One thread owns all device I/O (discover, open, close, set), at most 30 updates/s only while moving, a screen frame
// arrived, or something changed; still pictures are written once. Never opens a device for writing before it is turned on.
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Controllers/LampArrayController.cs.
using System.Diagnostics;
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
    private readonly List<ManualResetEventSlim> discoverWaiters = [];
    private LampScreenFrame screenFrame;
    private long lastDiscoverStamp;
    private bool discoverRequested;
    private bool listStale;
    private bool reopen;
    private long lastTick;
    private bool screenDirty;
    private string lastLoopError;
    private volatile bool disposed;

    private sealed class ManagedDevice
    {
        public string Key { get; init; }
        public string Id { get; init; }
        public LampDeviceDescriptor Descriptor { get; set; }
        public LampBounds Bounds { get; set; }
        public ILampArrayDevice Handle { get; set; }
        public bool Connected { get; set; }
        /// AMB-22: it is open, or about to be: nobody else may write to it. Set under the lock together with the look at its switch.
        public volatile bool Held;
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
        // Keep the last screenFrame colours so the lights do not drop to black when frames pause.
    }

    public void DeviceArrived()
    {
        if (discovery == null) return;
        bool wakeNow;
        lock (sync)
        {
            bool anyOn = config.Devices.Values.Any(d => d.On);
            if (anyOn)
            {
                discoverRequested = true;
                wakeNow = true;
            }
            else
            {
                listStale = true;
                wakeNow = false;
            }
        }
        if (wakeNow) wake.Set();
    }

    private object Resumed() { Resume(); return new { ok = true }; }

    /// After sleep a device may have lost power and be back in its own effect: it is taken over again (LN-16).
    public void Resume()
    {
        lock (sync) reopen = true;
        DeviceArrived();
    }

    private void RunLoop()
    {
        while (!disposed)
        {
            try
            {
                bool doDiscover, takeAgain;
                lock (sync)
                {
                    (doDiscover, takeAgain) = (discoverRequested, reopen);
                    discoverRequested = reopen = false;
                }
                if (takeAgain) CloseAllHandles();
                if (doDiscover && discovery != null)
                {
                    DiscoverDevices();
                    SignalDiscoverWaiters();
                }

                // A request or a screen frame wakes the loop early; the lights still get no more than 30 updates a second.
                if (lastTick != 0 && MinFrameInterval - Stopwatch.GetElapsedTime(lastTick) is var early && early > TimeSpan.Zero) Thread.Sleep(early);
                long frameStart = lastTick = Stopwatch.GetTimestamp();
                bool anyAnimated = TickDevices();
                int waitMs = anyAnimated
                    ? Math.Max(1, (int)(MinFrameInterval - Stopwatch.GetElapsedTime(frameStart)).TotalMilliseconds)
                    : NextWaitMs();
                lastLoopError = null;
                wake.WaitOne(waitMs);
            }
            catch (Exception ex)
            {
                SignalDiscoverWaiters();
                if (ex.Message != lastLoopError)
                {
                    lastLoopError = ex.Message;
                    log.Write("Lamps: loop error: " + ex.Message);
                }
                wake.WaitOne(2000);
            }
        }
        SignalDiscoverWaiters();
        CloseAllHandles();
    }

    private void SignalDiscoverWaiters()
    {
        lock (sync)
        {
            foreach (var w in discoverWaiters)
            {
                try { w.Set(); } catch (ObjectDisposedException) { }
            }
            discoverWaiters.Clear();
        }
    }

    private int NextWaitMs()
    {
        lock (sync)
        {
            if (!config.Devices.Values.Any(d => d.On)) return Timeout.Infinite;
            int best = Timeout.Infinite;
            long now = Stopwatch.GetTimestamp();
            foreach (var d in devices.Values)
            {
                if (!d.Connected || d.Handle != null || !config.ForDevice(d.Key).On || d.NextRetryStamp == 0) continue;
                double ms = (d.NextRetryStamp - now) * 1000.0 / Stopwatch.Frequency;
                int rem = ms <= 0 ? 10 : Math.Min(30000, (int)Math.Ceiling(ms));
                if (best == Timeout.Infinite || rem < best) best = rem;
            }
            return best;
        }
    }

    private void DiscoverDevices()
    {
        List<LampDeviceDescriptor> found;
        try { found = discovery.Discover(); }
        catch (Exception ex) { log.Write("Lamps: discovery failed: " + ex.Message); return; }

        int? seed = discovery is FakeLampArrayDiscovery fake ? fake.ReadOverrides().Seed : null;

        lock (sync)
        {
            lastDiscoverStamp = Stopwatch.GetTimestamp();
            listStale = false;
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            var countByVp = found.GroupBy(f => (f.VendorId, f.ProductId)).ToDictionary(g => g.Key, g => g.Count());
            bool configChanged = false;

            // PC-12: with two or more units of a model, drop legacy ordinal entries once so neither unit inherits old opt-in.
            foreach (var ((vid, pid), count) in countByVp)
            {
                if (count <= 1) continue;
                for (int ord = 0; ord < count; ord++)
                {
                    if (config.Devices.Remove(LampConfig.DeviceKey(vid, pid, ord)))
                        configChanged = true;
                }
            }

            foreach (var desc in found.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                // PC-12: bind lighting opt-in to the unit's own device path/instance, never an ordinal that shifts when another unit is unplugged.
                string key = $"vid_{desc.VendorId:x4}_pid_{desc.ProductId:x4}_{LampConfig.DeviceId(desc.Path ?? "")}";
                // Upgrade from pre-PC-12 ordinal key only when exactly one unit of this model is present.
                if (!config.Devices.ContainsKey(key) && countByVp.GetValueOrDefault((desc.VendorId, desc.ProductId)) == 1)
                {
                    string legacyKey = LampConfig.DeviceKey(desc.VendorId, desc.ProductId, 0);
                    if (config.Devices.TryGetValue(legacyKey, out var legacyEntry))
                    {
                        config.Devices[key] = legacyEntry;
                        config.Devices.Remove(legacyKey);
                        configChanged = true;
                    }
                }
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
                    RebuildEffects(m, config.ForDevice(key), smooth: false, seed);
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

            if (configChanged)
                try { config.Save(configPath); }
                catch (IOException ex) { log.Write("Lamps: saving config failed: " + ex.Message); }
        }
    }

    private bool TickDevices()
    {
        bool anyAnimated = false;
        double? fakeClock = discovery is FakeLampArrayDiscovery fake ? fake.ReadOverrides().Clock : null;
        double time;
        int brightness;
        LampScreenFrame frame;
        bool hadScreenDirty;

        List<ManagedDevice> snapshot;
        lock (sync)
        {
            double baseSeconds = fakeClock ?? clock.Elapsed.TotalSeconds;
            time = baseSeconds * (config.Speed / 100.0);
            brightness = config.Brightness;
            frame = screenFrame;
            hadScreenDirty = screenDirty;
            screenDirty = false;
            snapshot = devices.Values.ToList();
        }

        foreach (var m in snapshot)
        {
            bool on;
            lock (sync)
            {
                on = config.ForDevice(m.Key).On;
                if (on && m.Connected) m.Held = true;
            }

            if (!on)
            {
                CloseHandle(m, logChange: true);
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
                    m.NextRetryStamp = 0;
                    m.Dirty = true;
                    if (m.FailCount == 0) log.Write($"Lamps: host control active ({m.Descriptor.Attributes.Kind}).");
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
            bool dirty;
            lock (sync)
            {
                // Cleared before the effects are looked at: a change made during the write below is written next time.
                dirty = m.Dirty;
                m.Dirty = false;
                animated = (m.RestEffect?.IsAnimated == true) || m.Overrides.Values.Any(e => e.IsAnimated);
                needsScreen = (m.RestEffect?.NeedsScreen == true) || m.Overrides.Values.Any(e => e.NeedsScreen);
                transitioning = m.Transitioning;
            }

            if (animated || transitioning) anyAnimated = true;
            if (!dirty && !animated && !transitioning && !(needsScreen && hadScreenDirty)) continue;

            var lamps = m.Descriptor.Lamps;
            var colours = new LampRgb[lamps.Length];
            double transitionT = 1.0;

            lock (sync)
            {
                if (m.Transitioning)
                {
                    double elapsed = (fakeClock ?? clock.Elapsed.TotalSeconds) - m.TransitionStart;
                    if (elapsed >= TransitionDuration.TotalSeconds) { m.Transitioning = false; m.PreviousColours = null; }
                    else transitionT = Math.Clamp(elapsed / TransitionDuration.TotalSeconds, 0, 1);
                }

                for (int i = 0; i < lamps.Length; i++)
                {
                    var eff = m.Overrides.TryGetValue(i, out var ov) ? ov : m.RestEffect;
                    var raw = eff != null ? eff.Sample(i, lamps[i].X, lamps[i].Y, time, m.Bounds, frame) : default;
                    // Apply brightness before blending with PreviousColours (which already have brightness applied).
                    var lit = LampEffects.ApplyBrightness(raw, brightness);
                    if (m.Transitioning && m.PreviousColours != null && i < m.PreviousColours.Length)
                        lit = LampEffects.Blend(m.PreviousColours[i], lit, transitionT);
                    colours[i] = lit;
                }
            }

            bool changed = dirty || m.LastSent == null || !colours.AsSpan().SequenceEqual(m.LastSent);
            if (!changed) continue;

            if (!m.Handle.SetColours(colours))
            {
                CloseHandle(m, logChange: false);
                ScheduleRetry(m, "The light device stopped answering.");
                continue;
            }
            // Only now it works: a device that opens but refuses colours is tried less and less often, and logged once.
            m.FailCount = 0;
            m.Error = null;
            lock (sync) m.LastSent = colours;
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
        try { h?.Dispose(); } catch (Exception) { }
        m.Held = false;
        if (h == null) return;
        if (logChange) log.Write($"Lamps: returned device to autonomous mode ({m.Descriptor.Attributes.Kind}).");
    }

    private void CloseAllHandles()
    {
        List<ManagedDevice> all;
        lock (sync) all = devices.Values.ToList();
        foreach (var m in all)
            CloseHandle(m, logChange: false);
    }

    private void RebuildEffects(ManagedDevice m, LampDeviceConfig cfg, bool smooth, int? seed)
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
        m.RestEffect = LampEffects.Create(cfg.Rest, seed);
        m.Overrides = [];
        foreach (var spec in cfg.Effects)
        {
            var inst = LampEffects.Create(spec, seed);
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
            // Verification only (the fake devices): the service's power event.
            "lamps_resume" when discovery is FakeLampArrayDiscovery => Resumed(),
            _ => throw new RequestException("unknown op"),
        };
    }

    private object Status()
    {
        if (discovery != null)
        {
            ManualResetEventSlim waiter = null;
            lock (sync)
            {
                bool shouldDiscover = listStale || lastDiscoverStamp == 0 || Stopwatch.GetElapsedTime(lastDiscoverStamp) >= StatusDiscoverCooldown;
                if (shouldDiscover)
                {
                    discoverRequested = true;
                    waiter = new ManualResetEventSlim(false);
                    discoverWaiters.Add(waiter);
                }
            }
            if (waiter != null)
            {
                wake.Set();
                waiter.Wait(TimeSpan.FromSeconds(4));
                lock (sync) discoverWaiters.Remove(waiter);
                waiter.Dispose();
            }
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
                    vendor = m.Descriptor.VendorId,
                    lamps = m.Descriptor.Attributes.LampCount,
                    on = cfg.On,
                    held = m.Held,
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

    // An answer, as laptop_set's: ok says that the request was understood.
    private static object Refused(string message) => new { ok = true, outcome = "refused", message };
    private static object Failed(string message) => new { ok = true, outcome = "failed", message };

    private object Set(JsonElement request)
    {
        int? seed = discovery is FakeLampArrayDiscovery fake ? fake.ReadOverrides().Seed : null;
        lock (sync)
        {
            int? nextBrightness = null;
            int? nextSpeed = null;
            bool? nextSmooth = null;
            ManagedDevice target = null;
            bool? nextOn = null;
            List<LampEffectSpec> nextEffects = null;
            LampEffectSpec nextRest = null;

            if (request.TryGetProperty("brightness", out var b))
            {
                if (b.ValueKind != JsonValueKind.Number || !b.TryGetInt32(out int bv) || bv is < 0 or > 100)
                    return Refused("Brightness must be between 0 and 100.");
                nextBrightness = bv;
            }
            if (request.TryGetProperty("speed", out var s))
            {
                if (s.ValueKind != JsonValueKind.Number || !s.TryGetInt32(out int sv) || sv is < 10 or > 500)
                    return Refused("Speed must be between 10 and 500.");
                nextSpeed = sv;
            }
            if (request.TryGetProperty("smooth", out var sm))
            {
                if (sm.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Refused("Smooth changes must be true or false.");
                nextSmooth = sm.GetBoolean();
            }
            if (request.TryGetProperty("id", out _))
            {
                target = RequireDevice(request);
                int lampCount = target.Descriptor.Lamps.Length;
                if (request.TryGetProperty("on", out var onEl))
                {
                    if (onEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return Refused("Device on state must be true or false.");
                    nextOn = onEl.GetBoolean();
                }
                if (request.TryGetProperty("effects", out var effEl))
                {
                    if (effEl.ValueKind != JsonValueKind.Array)
                        return Refused("Effects must be a list.");
                    if (effEl.GetArrayLength() > LampConfig.MaxEffects) return Refused($"There is room for {LampConfig.MaxEffects} effects.");
                    nextEffects = [];
                    foreach (var item in effEl.EnumerateArray())
                    {
                        if (!TryValidateEffect(item, allowLamps: true, lampCount, out var spec, out string err))
                            return Refused(err);
                        nextEffects.Add(spec);
                    }
                }
                if (request.TryGetProperty("rest", out var restEl))
                {
                    if (!TryValidateEffect(restEl, allowLamps: false, lampCount, out nextRest, out string err))
                        return Refused(err);
                }
            }

            bool changed = false;
            if (nextBrightness is int nb) { config.Brightness = nb; foreach (var d in devices.Values) d.Dirty = true; changed = true; }
            if (nextSpeed is int ns) { config.Speed = ns; changed = true; }
            if (nextSmooth is bool nsm) { config.Smooth = nsm; changed = true; }
            if (target != null)
            {
                var cfg = config.ForDevice(target.Key);
                if (nextOn is bool onVal)
                {
                    cfg.On = onVal;
                    if (onVal) { target.FailCount = 0; target.NextRetryStamp = 0; target.Error = null; target.Dirty = true; }
                    changed = true;
                }
                if (nextEffects != null || nextRest != null)
                {
                    if (nextEffects != null) cfg.Effects = nextEffects;
                    if (nextRest != null) cfg.Rest = nextRest;
                    RebuildEffects(target, cfg, smooth: true, seed);
                    changed = true;
                }
            }
            if (changed)
            {
                try { config.Save(configPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Failed("Could not save lighting settings: " + ex.Message); }
            }
        }
        wake.Set();
        return new { ok = true, outcome = "applied", message = "" };
    }

    private object ImportFile(JsonElement request)
    {
        string text = request.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : throw new RequestException("missing text");
        int? seed = discovery is FakeLampArrayDiscovery fake ? fake.ReadOverrides().Seed : null;
        lock (sync)
        {
            var m = RequireDevice(request);
            LampConfig.ImportResult imported;
            try { imported = LampConfig.Import(text, m.Descriptor.Attributes.Kind); }
            catch (RequestException ex) { return Refused(ex.Message); }

            if (imported.Brightness is int b) config.Brightness = b;
            if (imported.Speed is int s) config.Speed = s;
            if (imported.Smooth is bool sm) config.Smooth = sm;
            var cfg = config.ForDevice(m.Key);
            cfg.Effects = imported.Effects;
            cfg.Rest = imported.Rest;
            RebuildEffects(m, cfg, smooth: true, seed);
            try { config.Save(configPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Failed("Could not save lighting settings: " + ex.Message); }
            wake.Set();
            string msg = imported.LeftOut.Count > 0
                ? "Imported; left out: " + string.Join(", ", imported.LeftOut) + "."
                : "Imported.";
            return new { ok = true, outcome = "applied", message = msg };
        }
    }

    private static bool TryValidateEffect(JsonElement el, bool allowLamps, int lampCount, out LampEffectSpec spec, out string error)
    {
        spec = null;
        error = null;
        if (el.ValueKind != JsonValueKind.Object) { error = "Effect must be an object."; return false; }
        if (!el.TryGetProperty("type", out var tv) || tv.ValueKind != JsonValueKind.String || !LampEffects.Types.Contains(tv.GetString()))
        {
            error = "Unknown lighting effect type.";
            return false;
        }
        string type = tv.GetString();

        var colours = new List<string>();
        if (el.TryGetProperty("colours", out var cv) && cv.ValueKind != JsonValueKind.Null)
        {
            if (cv.ValueKind != JsonValueKind.Array) { error = "Effect colours must be a list."; return false; }
            foreach (var item in cv.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !LampEffects.TryParseHex(item.GetString(), out var rgb))
                {
                    error = "Invalid lighting colour.";
                    return false;
                }
                colours.Add(LampEffects.ToHex(rgb));
            }
        }

        string dir = null;
        if (el.TryGetProperty("direction", out var dv) && dv.ValueKind != JsonValueKind.Null)
        {
            if (dv.ValueKind != JsonValueKind.String || dv.GetString() is not ("left" or "right" or "up" or "down"))
            {
                error = "Invalid lighting direction.";
                return false;
            }
            dir = dv.GetString();
        }

        int[] lamps = null;
        if (allowLamps)
        {
            if (!el.TryGetProperty("lamps", out var lv) || lv.ValueKind != JsonValueKind.Array)
            {
                error = "Effect must list lamp numbers.";
                return false;
            }
            var lampList = new List<int>();
            foreach (var item in lv.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int n) || n < 0 || n >= lampCount)
                {
                    error = "Lamp number is out of range.";
                    return false;
                }
                lampList.Add(n);
            }
            if (lampList.Count == 0) { error = "Effect must select at least one lamp."; return false; }
            lamps = lampList.Distinct().OrderBy(n => n).ToArray();
        }

        spec = new LampEffectSpec { Type = type, Colours = colours.ToArray(), Direction = dir, Lamps = lamps }.Normalize(allowLamps);
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        wake.Set();
        thread.Join(TimeSpan.FromSeconds(5));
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
