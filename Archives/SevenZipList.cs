using System.IO;
using System.Runtime.InteropServices;

namespace FileExplorer;

// ARCS-01: a 7z's list from 7-Zip's own reader (https://www.7-zip.org, IInArchive in 7z.dll), asked property by property.
// SharpSevenZip, which opens archives everywhere else, fills a time the archive does not have with the present one and
// a missing checksum with 0; here an absent property is absent.
static class SevenZipList
{
    static readonly Guid SevenZipFormat = new("23170F69-40C1-278A-1000-000110070000"), InArchive = new("23170F69-40C1-278A-0000-000600600000");
    enum Property : uint { Path = 3, IsFolder = 6, Size = 7, Packed = 8, Attributes = 9, Modified = 12, Encrypted = 15, Crc = 19 }
    static readonly long LastTime = DateTime.MaxValue.ToFileTimeUtc();

    /// Null when the whole list was read, otherwise what is wrong with the rest.
    internal static string Read(ArchiveSource source, ArchiveSink sink)
    {
        source.Position = 0;
        Marshal.ThrowExceptionForHR(create.Value(in SevenZipFormat, in InArchive, out var pointer));
        IInArchive archive;
        try { archive = (IInArchive)Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
        try
        {
            // 0: opened. Anything else, 1 (not such an archive) included, is a list 7-Zip cannot read.
            if (archive.Open(new Input(source), IntPtr.Zero, IntPtr.Zero) != 0 || archive.GetNumberOfItems(out uint count) != 0)
            { source.Rethrow(); throw new ArchiveDamagedException("The archive's list is damaged."); }
            for (uint i = 0; i < count; i++)
            {
                source.Check();
                Value path = default;
                try
                {
                    if (archive.GetProperty(i, Property.Path, ref path) != 0) { source.Rethrow(); return "The archive's list could not be read to its end."; }
                    string name = path.Type == 8 ? Marshal.PtrToStringBSTR((IntPtr)path.Number) : "";
                    uint attributes = (uint)(Number(archive, i, Property.Attributes) ?? 0);
                    bool link = (attributes & (uint)FileAttributes.ReparsePoint) != 0 || (attributes & 0x8000) != 0 && ((attributes >> 16) & 0xF000) == 0xA000;
                    // files packed together have one packed size: the first of them carries it, as in 7-Zip
                    sink.Add(name, Number(archive, i, Property.IsFolder) is > 0, Number(archive, i, Property.Size) ?? 0, Number(archive, i, Property.Packed), (uint?)Number(archive, i, Property.Crc), null,
                        Number(archive, i, Property.Modified) is { } time && time > 0 && time <= LastTime ? time : null, false, Number(archive, i, Property.Encrypted) is > 0, link);
                }
                finally { PropVariantClear(ref path); }
            }
            source.Rethrow();
            return null;
        }
        finally { archive.Close(); Marshal.ReleaseComObject(archive); }
    }

    /// A number, flag or time; null when the archive does not have it.
    static long? Number(IInArchive archive, uint index, Property property)
    {
        Value value = default;
        if (archive.GetProperty(index, property, ref value) != 0) return null;
        long? number = value.Type switch { 11 => value.Number & 0xFFFF, 19 => value.Number & 0xFFFFFFFF, 21 or 64 => value.Number < 0 ? null : value.Number, _ => null };
        PropVariantClear(ref value);
        return number;
    }

    delegate int CreateObject(in Guid format, in Guid kind, out IntPtr made);
    static readonly Lazy<CreateObject> create = new(() =>
        Marshal.GetDelegateForFunctionPointer<CreateObject>(NativeLibrary.GetExport(NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "SevenZip", "7z.dll")), "CreateObject")));

    [StructLayout(LayoutKind.Explicit, Size = 24)] struct Value { [FieldOffset(0)] internal ushort Type; [FieldOffset(8)] internal long Number; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref Value value);

    // The first methods of 7-Zip's interface, in its order; the rest are not called.
    [ComImport, Guid("23170F69-40C1-278A-0000-000600600000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IInArchive
    {
        [PreserveSig] int Open(IInStream stream, IntPtr maxCheckStartPosition, IntPtr callback);
        [PreserveSig] int Close();
        [PreserveSig] int GetNumberOfItems(out uint count);
        [PreserveSig] int GetProperty(uint index, Property property, ref Value value);
    }
    [ComImport, Guid("23170F69-40C1-278A-0000-000300030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IInStream
    {
        [PreserveSig] int Read(IntPtr data, uint size, IntPtr processed);
        [PreserveSig] int Seek(long offset, uint origin, IntPtr position);
    }
    /// 7-Zip reads through this; a failed read is remembered by the source, which throws it again afterwards.
    sealed class Input(ArchiveSource source) : IInStream
    {
        const int Failed = unchecked((int)0x80004005), BadSeek = unchecked((int)0x80030001);
        public unsafe int Read(IntPtr data, uint size, IntPtr processed)
        {
            int read = 0, result = 0;
            try { read = source.Read(new Span<byte>((void*)data, (int)Math.Min(size, int.MaxValue))); }
            catch (Exception) { result = Failed; }
            if (processed != IntPtr.Zero) Marshal.WriteInt32(processed, read);
            return result;
        }
        public int Seek(long offset, uint origin, IntPtr position)
        {
            long to = origin switch { 0 => 0, 1 => source.Position, 2 => source.Length, _ => -1 };
            if (to < 0 || offset > long.MaxValue - to || to + offset < 0) return BadSeek;
            source.Position = to + offset;
            if (position != IntPtr.Zero) Marshal.WriteInt64(position, source.Position);
            return 0;
        }
    }
}
