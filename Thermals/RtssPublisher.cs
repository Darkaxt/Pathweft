using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace FileExplorer.Thermals;

// RTSS shared-memory contract from https://github.com/TIANLI0/THRM (695dfb51ccdfbd31a2a6d89c53d6006086179a66), internal/rtss.
internal sealed class RtssPublisher : IDisposable
{
    const string Mapping = "RTSSSharedMemoryV2";
    const int MaxSize = 64 * 1024 * 1024;
    static readonly byte[] Owner = "Pathweft\0"u8.ToArray();
    string mapping = Mapping;
    long next, lastWrite;
    string published;
    bool ownsSlot;
#if DEBUG
    internal RtssPublisher(string mapping) => this.mapping = mapping;
#endif
    internal RtssPublisher() { }

    internal void Update(long now, ThermalsSettings.Values settings, int? rpm)
    {
        if (!settings.Rtss || rpm is not >= 0) { Clear(); return; }
        if (now < next) return;
        string prefix = settings.RtssCustom ? FormattableString.Invariant($"<P={settings.RtssX},{settings.RtssY}>") : "";
        string text = prefix + FormattableString.Invariant($"<C><S>Cooler Fan: {rpm} RPM");
        next = now + settings.RtssInterval;
        if (text == published && now - lastWrite < 5000) return;
        if (Access(text)) { ownsSlot = true; published = text; lastWrite = now; }
        else next = now + 2000;
    }

    void Clear()
    {
        if (ownsSlot && !Access(null)) return;
        ownsSlot = false;
        published = null;
        next = 0;
    }

    public void Dispose() => Clear();

    bool Access(string text)
    {
        try
        {
            using var file = MemoryMappedFile.OpenExisting(mapping, MemoryMappedFileRights.ReadWrite);
            using var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            if (view.Capacity is < 40 or > MaxSize) return text == null;
            return AccessView(view, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return text == null; }
    }

    static unsafe bool AccessView(MemoryMappedViewAccessor view, string text)
    {
        byte* ptr = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        try
        {
            ptr += view.PointerOffset;
            var bytes = new Span<byte>(ptr, (int)view.Capacity);
            uint version = view.ReadUInt32(4);
            int size = view.ReadInt32(20), start = view.ReadInt32(24), count = view.ReadInt32(28);
            if (view.ReadUInt32(0) != 0x52545353 || version < 0x00020000 || size < 512 || start < 40 || count <= 1
                || start + (long)size * count > bytes.Length) return text == null;

            ref int flags = ref *(int*)(ptr + 36);
            bool lockNeeded = version >= 0x0002000e;
            if (lockNeeded)
            {
                int attempts = text == null ? 10 : 1;
                while (true)
                {
                    int seen = Volatile.Read(ref flags);
                    if ((seen & 1) == 0 && Interlocked.CompareExchange(ref flags, seen | 1, seen) == seen) break;
                    if (--attempts == 0) return false;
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
                return text == null || selected >= 0;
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
