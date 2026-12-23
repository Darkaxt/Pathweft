using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace FileExplorer.Thermals;

// RTSS shared-memory contract from https://github.com/TIANLI0/THRM (695dfb51ccdfbd31a2a6d89c53d6006086179a66), internal/rtss.
internal sealed class RtssPublisher : IDisposable
{
    const string Mapping = "RTSSSharedMemoryV2";
    const int MaxSize = 64 * 1024 * 1024;
    internal const int BackoffMs = 30_000, BusyMs = 1000;
    static readonly byte[] Owner = "Pathweft\0"u8.ToArray();
    string mapping = Mapping;
    long next, lastWrite;
    string published;
    bool releasePending = true;
    long retryClearAt;
    int clearAttempts;
    internal enum RtssState { Off, Running, NotRunning, Rejected, Busy }
    internal RtssState State { get; private set; }
    internal bool NotRunning => State is RtssState.NotRunning or RtssState.Rejected;
    internal string StatusText => State switch
    {
        RtssState.NotRunning => "RTSS is not running",
        RtssState.Rejected => "RTSS does not take the value",
        _ => null,
    };
    internal bool ReleasePending => releasePending && clearAttempts < 20;
#if DEBUG
    int probeCount;
    internal int ProbeCountForVerification => probeCount;
    internal RtssPublisher(string mapping) => this.mapping = mapping;
#endif
    internal RtssPublisher()
    {
#if DEBUG
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE")))
            mapping = "Pathweft-RTSS-isolated-" + Guid.NewGuid().ToString("N");
#endif
    }

    /// PC-19: explicit Refresh checks again at once.
    internal void RefreshNow() => next = 0;

    internal void Update(long now, ThermalsSettings.Values settings, int? rpm)
    {
        if (!settings.Rtss || rpm is not >= 0) { if (!settings.Rtss) State = RtssState.Off; Clear(now); return; }
        if (now < next) return;
        string prefix = settings.RtssCustom ? FormattableString.Invariant($"<P={settings.RtssX},{settings.RtssY}>") : "";
        string text = prefix + FormattableString.Invariant($"<C><S>Cooler Fan: {rpm} RPM");
        next = now + settings.RtssInterval;
        if (text == published && now - lastWrite < 5000) return;
        var outcome = Access(text);
        if (outcome == RtssState.Running) { State = RtssState.Running; releasePending = true; clearAttempts = 0; retryClearAt = 0; published = text; lastWrite = now; }
        else if (outcome == RtssState.Busy) next = now + BusyMs; // it is drawing: soon again, and nothing is said
        else { State = outcome; next = now + BackoffMs; }
    }

    void Clear(long now)
    {
        if (ReleasePending && now >= retryClearAt)
        {
            clearAttempts++;
            releasePending = Access(null) != RtssState.Running;
            retryClearAt = now + 250;
        }
        published = null;
        next = 0;
    }

    public void Dispose()
    {
        // Bounded final retry when the helper itself is exiting and no timer will remain.
        for (int attempt = 0; releasePending && attempt < 20; attempt++)
        {
            releasePending = Access(null) != RtssState.Running;
            if (releasePending && attempt < 19) Thread.Sleep(10);
        }
    }

    RtssState Access(string text)
    {
#if DEBUG
        if (text != null) probeCount++;
#endif
        try
        {
            using var file = MemoryMappedFile.OpenExisting(mapping, MemoryMappedFileRights.ReadWrite);
            using var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            if (view.Capacity is < 40 or > MaxSize) return text == null ? RtssState.Running : RtssState.Rejected;
            return AccessView(view, text);
        }
        catch (FileNotFoundException) { return text == null ? RtssState.Running : RtssState.NotRunning; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return RtssState.Rejected; }
    }

    static unsafe RtssState AccessView(MemoryMappedViewAccessor view, string text)
    {
        byte* ptr = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        try
        {
            ptr += view.PointerOffset;
            var bytes = new Span<byte>(ptr, (int)view.Capacity);
            uint version = view.ReadUInt32(4);
            int size = view.ReadInt32(20), start = view.ReadInt32(24), count = view.ReadInt32(28);
            if (view.ReadUInt32(0) != 0x52545353 || version >> 16 != 2 || size < 512 || start < 40 || count <= 1
                || start + (long)size * count > bytes.Length) return text == null ? RtssState.Running : RtssState.Rejected;

            ref int flags = ref *(int*)(ptr + 36);
            bool lockNeeded = version >= 0x0002000e;
            if (lockNeeded)
            {
                int attempts = text == null ? 10 : 1;
                while (true)
                {
                    int seen = Volatile.Read(ref flags);
                    if ((seen & 1) == 0 && Interlocked.CompareExchange(ref flags, seen | 1, seen) == seen) break;
                    if (--attempts == 0) return RtssState.Busy;
                    Thread.Sleep(1);
                }
            }
            try
            {
                int selected = -1;
                bool changed = false;
                for (int i = count - 1; i > 0; --i)
                {
                    var entry = bytes.Slice(start + i * size, size);
                    var owner = entry.Slice(256, 256);
                    bool own = owner.StartsWith(Owner);
                    if (text != null && selected < 0 && (own || owner[0] == 0)) { selected = i; continue; }
                    if (own) { entry.Clear(); changed = true; }
                }
                if (selected >= 0)
                {
                    var entry = bytes.Slice(start + selected * size, size);
                    WriteText(entry[..256], text);
                    if (version >= 0x00020007 && size >= 512 + 4096) WriteText(entry.Slice(512, 4096), text);
                    if (version >= 0x00020014 && size >= 266752 + 32768) WriteText(entry.Slice(266752, 32768), text);
                    entry.Slice(256, 256).Clear();
                    Owner.AsSpan().CopyTo(entry[256..]);
                    changed = true;
                }
                if (changed) Interlocked.Increment(ref *(int*)(ptr + 32));
                return text == null || selected >= 0 ? RtssState.Running : RtssState.Rejected;
            }
            finally { if (lockNeeded) Interlocked.And(ref flags, ~1); }
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    static void WriteText(Span<byte> destination, string text)
    {
        destination.Clear();
        Encoding.ASCII.GetBytes(text.AsSpan(), destination);
    }
}
