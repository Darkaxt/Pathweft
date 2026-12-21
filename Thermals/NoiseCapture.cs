// Acoustic analysis adapted from THRM frontend/src/app/lib/noise-test.ts (695dfb5), https://github.com/TIANLI0/THRM.
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FileExplorer.Thermals;

internal sealed record NoisePointResult(int Rpm, double Db);
internal sealed record NoiseSample(int TargetRpm, int ActualRpm, double Db);
internal sealed record NoiseResult(NoisePointResult[] Profile, double Rise, int? Knee, int? Resonance, double Prominence, bool LowConfidence);
internal static class NoiseAnalysis
{
    public const int Window = 4096;
    public const double Floor = -120;
    public static double AWeight(double f)
    {
        double f2 = f * f;
        return 20 * Math.Log10(12194d * 12194 * f2 * f2 / ((f2 + 20.6 * 20.6)
            * Math.Sqrt((f2 + 107.7 * 107.7) * (f2 + 737.9 * 737.9)) * (f2 + 12194d * 12194))) + 2;
    }

    public static double Level(ReadOnlySpan<float> pcm, int rate)
    {
        if (pcm.Length != Window || rate <= 0) return Floor;
        var fft = new Complex[Window];
        for (int i = 0, j = 0; i < Window; i++)
        {
            if (!float.IsFinite(pcm[i])) return Floor;
            double x = 2 * Math.PI * i / Window;
            fft[j] = pcm[i] * (.42 - .5 * Math.Cos(x) + .08 * Math.Cos(2 * x));
            int bit = Window >> 1;
            while (bit != 0 && (j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
        }
        for (int n = 2; n <= Window; n *= 2)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / n);
            for (int i = 0; i < Window; i += n)
            {
                var w = Complex.One;
                for (int j = 0; j < n / 2; j++, w *= step)
                {
                    var a = fft[i + j];
                    var b = fft[i + j + n / 2] * w;
                    fft[i + j] = a + b;
                    fft[i + j + n / 2] = a - b;
                }
            }
        }
        double energy = 0;
        for (int i = 1; i < Window / 2; i++)
        {
            double f = (double)i * rate / Window;
            if (f is < 40 or > 16000) continue;
            var bin = fft[i];
            energy += (bin.Real * bin.Real + bin.Imaginary * bin.Imaginary) / (Window * Window) * Math.Pow(10, AWeight(f) / 10);
        }
        return Math.Max(Floor, 10 * Math.Log10(energy));
    }

    public static (double Db, double Range) Summarize(IEnumerable<double> frames)
    {
        var valid = frames.Where(v => double.IsFinite(v) && v > Floor).Order().ToArray();
        if (valid.Length == 0) return (Floor, 0);
        return ((valid[(valid.Length - 1) / 2] + valid[valid.Length / 2]) / 2, valid[^1] - valid[0]);
    }

    public static (double Db, double Range) Choose((double Db, double Range) original, (double Db, double Range) repeat)
        => repeat.Db > Floor && repeat.Range < original.Range ? repeat : original;

    public static NoiseResult Analyze(IEnumerable<NoiseSample> samples)
    {
        var ordered = samples.Select(s => (Rpm: s.ActualRpm > 0 && Math.Abs(s.TargetRpm - s.ActualRpm) > Math.Max(120, s.TargetRpm * .06)
            ? (int)Math.Round(s.ActualRpm / 10d, MidpointRounding.AwayFromZero) * 10 : s.TargetRpm, s.Db)).OrderBy(s => s.Rpm).ToArray();
        if (ordered.Any(s => !double.IsFinite(s.Db) || s.Db <= Floor)) return null;
        List<(int Rpm, double Sum, int Count)> merged = [];
        foreach (var s in ordered)
        {
            if (merged.Count > 0 && s.Rpm - merged[^1].Rpm < 60)
            {
                var last = merged[^1]; merged[^1] = (last.Rpm, last.Sum + s.Db, last.Count + 1);
            }
            else merged.Add((s.Rpm, s.Db, 1));
        }
        if (merged.Count < 2) return null;
        double floor = merged.Min(s => s.Sum / s.Count);
        var profile = merged.Select(s => new NoisePointResult(s.Rpm, Math.Round(s.Sum / s.Count - floor, 1, MidpointRounding.AwayFromZero))).ToArray();
        double rise = profile.Max(s => s.Db), peak = 0;
        int? resonance = null, knee = null;
        for (int i = 1; i < profile.Length - 1; i++)
        {
            var a = profile[i - 1]; var b = profile[i]; var c = profile[i + 1];
            double prominence = b.Db - (a.Db + (c.Db - a.Db) * (b.Rpm - a.Rpm) / (c.Rpm - a.Rpm));
            if (prominence >= 2.5 && prominence > peak) { resonance = b.Rpm; peak = prominence; }
        }
        if (profile.Length >= 3 && rise >= 3)
        {
            double average = rise / (profile[^1].Rpm - profile[0].Rpm);
            for (int i = 0; i < profile.Length - 1; i++)
                if ((profile[i + 1].Db - profile[i].Db) / (profile[i + 1].Rpm - profile[i].Rpm) > average * 1.5 && rise - profile[i].Db >= 2)
                { knee = profile[i].Rpm; break; }
        }
        return new(profile, rise, knee, resonance, Math.Round(peak, 1), rise < 3);
    }
}

// Owns all capture COM objects on a background worker; only a rolling FFT window and the latest dB value are kept.
internal sealed class NoiseCapture : IAsyncDisposable
{
    internal sealed record Endpoint(string Id, string Name);
    private static readonly Guid EnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task worker;
    private double level = NoiseAnalysis.Floor;

    public NoiseCapture(string endpoint) => worker = Task.Run(() => Capture(endpoint));
    public Task Ready => ready.Task;
    public double ReadLevel()
    {
        if (worker.IsFaulted) worker.GetAwaiter().GetResult();
        return Volatile.Read(ref level);
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await worker.ConfigureAwait(false); }
        finally { stop.Dispose(); }
    }
    private static DeviceEnumerator CreateEnumerator() => (DeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClass, true));
    private static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    public static Endpoint[] Endpoints()
    {
        var enumerator = CreateEnumerator();
        DeviceCollection collection = null;
        try
        {
            Check(enumerator.EnumAudioEndpoints(1, 1, out collection)); // eCapture, DEVICE_STATE_ACTIVE
            Check(collection.GetCount(out uint count));
            List<Endpoint> result = [];
            for (uint i = 0; i < count; i++)
            {
                Check(collection.Item(i, out var device));
                PropertyStore store = null;
                try
                {
                    Check(device.GetId(out string id));
                    string name = $"Microphone {i + 1}";
                    if (device.OpenPropertyStore(0, out store) >= 0)
                    {
                        var key = new PropertyKey { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
                        if (store.GetValue(ref key, out var property) >= 0)
                        {
                            try { if (property.Type == 31 && property.Pointer != IntPtr.Zero) name = Marshal.PtrToStringUni(property.Pointer) ?? name; }
                            finally { PropVariantClear(ref property); }
                        }
                    }
                    result.Add(new(id, name));
                }
                finally { Release(store); Release(device); }
            }
            return result.ToArray();
        }
        finally { Release(collection); Release(enumerator); }
    }

    private void Capture(string id)
    {
        DeviceEnumerator enumerator = null;
        Device device = null;
        AudioClient client = null;
        CaptureClient capture = null;
        IntPtr format = IntPtr.Zero;
        bool started = false;
        try
        {
            enumerator = CreateEnumerator();
            Check(enumerator.GetDevice(id, out device));
            client = Activate(device);
            // RAW bypasses endpoint APO processing where supported. Fall back only if RAW setup fails.
            var raw = new AudioProperties { Size = 16, Options = 1 };
            bool useRaw = client.SetClientProperties(ref raw) >= 0;
            Check(client.GetMixFormat(out format));
            int hr = client.Initialize(0, 0, 1_000_000, 0, format, IntPtr.Zero);
            if (hr < 0 && useRaw)
            {
                Marshal.FreeCoTaskMem(format); format = IntPtr.Zero;
                Release(client); client = null;
                client = Activate(device);
                Check(client.GetMixFormat(out format));
                hr = client.Initialize(0, 0, 1_000_000, 0, format, IntPtr.Zero);
            }
            Check(hr);
            int tag = (ushort)Marshal.ReadInt16(format, 0);
            int channels = (ushort)Marshal.ReadInt16(format, 2), rate = Marshal.ReadInt32(format, 4);
            int alignment = (ushort)Marshal.ReadInt16(format, 12), bits = (ushort)Marshal.ReadInt16(format, 14);
            if (tag == 0xfffe && (ushort)Marshal.ReadInt16(format, 16) >= 22) tag = Marshal.ReadInt32(format, 24);
            int width = bits / 8;
            if (channels <= 0 || rate <= 0 || bits % 8 != 0 || alignment != channels * width
                || !(tag == 3 && bits == 32 || tag == 1 && bits is 16 or 24 or 32))
                throw new InvalidOperationException("The selected microphone uses an unsupported sample format.");
            var iid = typeof(CaptureClient).GUID;
            Check(client.GetService(ref iid, out object service));
            capture = (CaptureClient)service;
            stop.Token.ThrowIfCancellationRequested();
            Check(client.Start()); started = true;
            var ring = new float[NoiseAnalysis.Window];
            var ordered = new float[NoiseAnalysis.Window];
            int index = 0, buffered = 0;
            var clock = Stopwatch.StartNew();
            long next = 0, lastPacket = -1000;
            ready.TrySetResult(true);
            while (!stop.IsCancellationRequested)
            {
                Check(capture.GetNextPacketSize(out uint frames));
                while (frames > 0 && !stop.IsCancellationRequested)
                {
                    Check(capture.GetBuffer(out IntPtr data, out frames, out uint flags, out _, out _));
                    lastPacket = clock.ElapsedMilliseconds;
                    try
                    {
                        if ((flags & 1) != 0) { buffered = 0; index = 0; }
                        for (int f = 0; f < frames; f++)
                        {
                            double mono = 0;
                            if ((flags & 2) == 0)
                                for (int c = 0; c < channels; c++) mono += Decode(data, f * alignment + c * width, tag, bits);
                            ring[index] = (float)(mono / channels);
                            index = (index + 1) % ring.Length;
                            buffered = Math.Min(buffered + 1, ring.Length);
                        }
                    }
                    finally { Check(capture.ReleaseBuffer(frames)); }
                    Check(capture.GetNextPacketSize(out frames));
                }
                if (clock.ElapsedMilliseconds >= next)
                {
                    next = clock.ElapsedMilliseconds + 100;
                    if (buffered == ring.Length && clock.ElapsedMilliseconds - lastPacket < 250)
                    {
                        Array.Copy(ring, index, ordered, 0, ring.Length - index);
                        Array.Copy(ring, 0, ordered, ring.Length - index, index);
                        Volatile.Write(ref level, NoiseAnalysis.Level(ordered, rate));
                    }
                    else Volatile.Write(ref level, NoiseAnalysis.Floor);
                }
                stop.Token.WaitHandle.WaitOne(10);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { ready.TrySetCanceled(); }
        catch (Exception ex) { ready.TrySetException(ex); throw; }
        finally
        {
            if (started) client.Stop();
            if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            Release(capture); Release(client); Release(device); Release(enumerator);
        }
    }

    private static AudioClient Activate(Device device)
    {
        var iid = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"); // IAudioClient; query IAudioClient2 on the RCW.
        Check(device.Activate(ref iid, 23, IntPtr.Zero, out object value));
        try { return (AudioClient)value; }
        catch { Release(value); throw; }
    }

    private static double Decode(IntPtr data, int offset, int tag, int bits) => (tag, bits) switch
    {
        (3, 32) => BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, offset)),
        (1, 16) => Marshal.ReadInt16(data, offset) / 32768d,
        (1, 24) => (Marshal.ReadByte(data, offset) | Marshal.ReadByte(data, offset + 1) << 8
            | (sbyte)Marshal.ReadByte(data, offset + 2) << 16) / 8388608d,
        _ => Marshal.ReadInt32(data, offset) / 2147483648d,
    };

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }
    [StructLayout(LayoutKind.Sequential)] private struct AudioProperties { public uint Size; public int Offload; public int Category; public uint Options; }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant property);
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out DeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out Device device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out Device device);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-C0A3FA31C6EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out Device device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Device
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsctx, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int OpenPropertyStore(uint mode, out PropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface PropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }
    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioClient // IAudioClient2, including all base vtable slots.
    {
        [PreserveSig] int Initialize(int mode, uint flags, long duration, long periodicity, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long standard, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ref AudioProperties properties);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface CaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong counter);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
