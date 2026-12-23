// THERM-53 (docs/THERMALS-COOLER.md): BS1 USB HID transport (VID 04A0, PID 2501, vendor usage page >= FF00,
// 2 s first-data probe, 20 s no-data timeout, 3 s close wait), ported from THRM (github.com/TIANLI0/THRM,
// commit 695dfb5, internal/device/bs1_hid.go; MIT).
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware.Cooler;

internal sealed class Bs1HidUnresponsiveException(string message) : IOException(message) { }

internal static class Bs1HidLink
{
    /// PC-11: the BS1 coolers on USB, without opening one for control.
    public static CoolerUnit[] Units()
    {
        var found = Candidates(out bool denied);
        if (found.Count == 0 && denied) found = ConsoleUser.Run(() => Candidates(out _)) ?? [];
        return found.GroupBy(c => CoolerUnit.OfPath(c.Path)).Select(g => new CoolerUnit(g.Key, "BS1", "usb", Bs1Protocol.ProductId, g.First().Path)).ToArray();
    }

    public static ICoolerLink Open(string unitId, out bool unresponsive)
    {
        unresponsive = false;
        var link = OpenAs(unitId, out bool denied, out unresponsive);
        if (link != null || unresponsive || !denied) return link;
        // N2: preserve unresponsive flag from console-user retry.
        bool retryUnresponsive = false;
        var retry = ConsoleUser.Run(() => OpenAs(unitId, out _, out retryUnresponsive));
        unresponsive = retryUnresponsive;
        return retry;
    }

    private static List<(string Path, bool Preferred)> Candidates(out bool denied)
    {
        denied = false;
        var list = new List<(string, bool)>();
        foreach (string path in HidPaths())
        {
            using var probe = Native.CreateFile(path, 0, Native.ShareReadWrite, IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
            if (probe.IsInvalid) { denied |= Refused(path); continue; }
            var attrs = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
            if (!Native.HidD_GetAttributes(probe, ref attrs)) continue;
            if (attrs.VendorId != Bs1Protocol.VendorId || attrs.ProductId != Bs1Protocol.ProductId) continue;

            ushort usagePage = 0;
            if (Native.HidD_GetPreparsedData(probe, out IntPtr preparsed))
            {
                try
                {
                    if (Native.HidP_GetCaps(preparsed, out var caps) == Native.HidpStatusSuccess)
                        usagePage = caps.UsagePage;
                }
                finally { Native.HidD_FreePreparsedData(preparsed); }
            }
            if (!Bs1Protocol.IsValidHidCandidate(attrs.VendorId, attrs.ProductId, usagePage)) continue;

            string productName = ReadString(probe, Native.HidD_GetProductString);
            list.Add((path, productName != null && productName.Contains(Bs1Protocol.ProductNameMatch, StringComparison.Ordinal)));
        }
        return list;
    }

    private static ICoolerLink OpenAs(string unitId, out bool denied, out bool unresponsive)
    {
        unresponsive = false;
        var mine = Candidates(out denied).Where(c => CoolerUnit.OfPath(c.Path) == unitId).ToArray();
        string chosen = mine.FirstOrDefault(c => c.Preferred).Path ?? mine.FirstOrDefault().Path;
        if (chosen == null) return null;

        var handle = Native.CreateFile(chosen, Native.GenericRead | Native.GenericWrite, Native.ShareReadWrite, IntPtr.Zero,
            Native.OpenExisting, Native.FlagOverlapped, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            denied |= Refused(chosen);
            handle.Dispose();
            return null;
        }

        var link = new Link(handle);
        if (!link.ProbeFirstStatus(Bs1Protocol.HidProbeTimeoutMs))
        {
            link.Dispose();
            unresponsive = true;
            return null;
        }
        return link;
    }

    private static bool Refused(string path) =>
        Marshal.GetLastPInvokeError() == 5 && path.Contains("04a0", StringComparison.OrdinalIgnoreCase);

    private static string ReadString(SafeFileHandle handle, Func<SafeFileHandle, byte[], int, bool> get)
    {
        var buffer = new byte[256];
        if (handle.IsClosed || !get(handle, buffer, buffer.Length)) return null;
        string text = Encoding.Unicode.GetString(buffer);
        int end = text.IndexOf('\0');
        text = (end >= 0 ? text[..end] : text).Trim();
        return text.Length > 0 ? text : null;
    }

    private static IEnumerable<string> HidPaths()
    {
        Native.HidD_GetHidGuid(out Guid guid);
        IntPtr set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, Native.DigcfPresent | Native.DigcfDeviceInterface);
        if (set == new IntPtr(-1)) yield break;
        try
        {
            var data = new Native.SpDeviceInterfaceData { Size = Marshal.SizeOf<Native.SpDeviceInterfaceData>() };
            for (uint i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4);
                    if (!string.IsNullOrEmpty(path)) yield return path;
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
    }

    private sealed class Link(SafeFileHandle handle) : ICoolerLink
    {
        private readonly FileStream stream = new(handle, FileAccess.ReadWrite, 0, isAsync: true);
        private readonly object writeLock = new();
        private readonly byte[] inbound = new byte[64];
        private readonly Queue<byte[]> prefetched = new();
        private Task<int> pending;
        private volatile bool disposed;

        public ushort Product => Bs1Protocol.ProductId;
        public CoolerFamily Family => CoolerFamily.Bs1;
        public CoolerTransport Transport => CoolerTransport.Usb;
        public TimeSpan SilenceTimeout => TimeSpan.FromMilliseconds(Bs1Protocol.HidNoDataTimeoutMs);

        /// 2 s first-data probe requiring a checksum-valid BS1 status (EF) frame.
        public bool ProbeFirstStatus(int timeoutMs)
        {
            long start = Stopwatch.GetTimestamp();
            var buf = new byte[64];
            while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < timeoutMs)
            {
                int left = Math.Max(1, timeoutMs - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                int count;
                // A1: ReadRaw/pending.Wait can throw AggregateException on a faulted probe read.
                try { count = ReadRaw(buf, Math.Min(left, Bs1Protocol.HidReadPollMs)); }
                catch (Exception ex) when (ex is IOException or AggregateException or ObjectDisposedException) { return false; }
                if (count <= 0) continue;
                if (Bs1Protocol.TryParseIncoming(buf.AsSpan(0, count), out var frame)
                    && frame.ChecksumOk && frame.Command == Cmd.Status && frame.Payload.Length >= 7)
                {
                    var copy = new byte[count];
                    Array.Copy(buf, copy, count);
                    prefetched.Enqueue(copy);
                    return true;
                }
            }
            return false;
        }

        public void Write(byte[] report, int timeoutMs, CancellationToken cancel)
        {
            if (report.Length != Bs1Protocol.UsbReportLength)
                throw new IOException($"BS1 USB report must be {Bs1Protocol.UsbReportLength} bytes.");
            lock (writeLock)
            {
                if (disposed) throw new IOException("BS1 USB link is closed.");
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(timeoutMs);
                try { stream.WriteAsync(report, 0, report.Length, limit.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw new IOException("The write was cancelled for shutdown."); }
                catch (OperationCanceledException) { throw new IOException($"BS1 USB did not accept a report within {timeoutMs} ms."); }
                catch (Exception ex) when (ex is not IOException) { throw new IOException("Writing to BS1 USB failed: " + ex.Message, ex); }
            }
        }

        public int Read(byte[] buffer, int timeoutMs)
        {
            if (prefetched.Count > 0)
            {
                byte[] next = prefetched.Dequeue();
                int copied = Math.Min(next.Length, buffer.Length);
                Array.Copy(next, buffer, copied);
                return copied;
            }
            return ReadRaw(buffer, timeoutMs);
        }

        private int ReadRaw(byte[] buffer, int timeoutMs)
        {
            pending ??= stream.ReadAsync(inbound, 0, inbound.Length);
            if (!pending.Wait(timeoutMs)) return 0;
            var done = pending;
            pending = null;
            int count = done.GetAwaiter().GetResult();
            if (count == 0) throw new IOException("BS1 USB closed its HID handle.");
            int copied = Math.Min(count, buffer.Length);
            Array.Copy(inbound, buffer, copied);
            return copied;
        }

        public CoolerHidInfo Describe()
        {
            var attrs = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
            string release = !handle.IsClosed && Native.HidD_GetAttributes(handle, ref attrs)
                ? $"{attrs.VersionNumber >> 8:X}.{attrs.VersionNumber & 0xFF:X2}" : null;
            return new(ReadString(handle, Native.HidD_GetManufacturerString),
                ReadString(handle, Native.HidD_GetProductString),
                ReadString(handle, Native.HidD_GetSerialNumberString), release);
        }

        public void Dispose()
        {
            lock (writeLock)
            {
                if (disposed) return;
                disposed = true;
                stream.Dispose();
            }
            try { pending?.Wait(Bs1Protocol.HidCloseWaitMs); } catch (AggregateException) { }
        }
    }

    private static class Native
    {
        public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ShareReadWrite = 3, OpenExisting = 3, FlagOverlapped = 0x40000000;
        public const int DigcfPresent = 2, DigcfDeviceInterface = 0x10, HidpStatusSuccess = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct HiddAttributes { public int Size; public ushort VendorId, ProductId, VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SpDeviceInterfaceData { public int Size; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HidpCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps,
                NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetAttributes(SafeFileHandle device, ref HiddAttributes attributes);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetManufacturerString(SafeFileHandle device, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetProductString(SafeFileHandle device, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetSerialNumberString(SafeFileHandle device, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, out HidpCaps caps);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, uint index, ref SpDeviceInterfaceData data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
