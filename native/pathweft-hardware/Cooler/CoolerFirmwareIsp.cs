// THERM-54 (docs/THERMALS-COOLER.md): Windows USB ISP enumeration (4348:55E0 / 1A86:55E0), WinUSB bulk transport
// (endpoints 02/82), and WCH ISP flash protocol (identify, read config/UID, erase, key, 56-byte program, verify, reset).
// Ported from THRM (https://github.com/TIANLI0/THRM, commit 695dfb5, internal/fwflash/driver_windows.go,
// transport_windows.go, protocol.go, flash.go; MIT) which credits ch32-rs/wchisp.
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Pathweft.Hardware.Cooler;

internal sealed record IspDriverStatus(bool DevicePresent, bool WinUsbBound, string InstanceId, string HardwareId, int PresentCount);

internal interface IWinUsbIspTransport : IDisposable
{
    void SendRaw(byte[] data);
    byte[] RecvRaw(TimeSpan timeout);
}

internal interface IWinUsbIsp
{
    IspDriverStatus QueryStatus();
    IWinUsbIspTransport Open(string expectedInstanceId);
}

internal sealed class RealWinUsbIsp : IWinUsbIsp
{
    internal static readonly string[] IspHardwareIds = [@"USB\VID_4348&PID_55E0", @"USB\VID_1A86&PID_55E0"];
    private static readonly Guid LibwdiFallbackGuid = new(0xA7CF86DA, 0x49BA, 0x4B6C, 0x9B, 0xB9, 0x07, 0x73, 0x94, 0x13, 0x9B, 0xA1);

    private const byte EndpointOut = 0x02;
    private const byte EndpointIn = 0x82;
    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint FileFlagOverlapped = 0x40000000;
    private const int ErrorIoPending = 997;
    private const uint WaitObject0 = 0;

    public IspDriverStatus QueryStatus()
    {
        IspDriverStatus first = null;
        int count = 0;
        foreach (string hwid in IspHardwareIds)
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + hwid, writable: false);
            if (key == null) continue;
            foreach (string inst in key.GetSubKeyNames())
            {
                string instanceId = hwid + @"\" + inst;
                if (!IsDevNodePresent(instanceId)) continue;
                count++;
                if (first != null) continue;
                using var instKey = key.OpenSubKey(inst, writable: false);
                string service = instKey?.GetValue("Service") as string;
                first = new(true, string.Equals(service, "WinUSB", StringComparison.OrdinalIgnoreCase), instanceId, hwid, 1);
            }
        }
        return first == null ? new(false, false, "", "", 0) : first with { PresentCount = count };
    }

    public IWinUsbIspTransport Open(string expectedInstanceId)
    {
        var status = QueryStatus();
        if (!status.DevicePresent)
            throw new InvalidOperationException("No cooler in download mode was found. Hold the button on the cooler, then plug in USB.");
        if (status.PresentCount > 1)
            throw new InvalidOperationException("More than one cooler in download mode was found. Disconnect the other device first.");
        if (!string.IsNullOrEmpty(expectedInstanceId) && !string.Equals(status.InstanceId, expectedInstanceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The download-mode device changed before flashing started.");
        if (!status.WinUsbBound)
            throw new InvalidOperationException("The WinUSB driver is not bound to the download-mode device.");

        string path = FindDevicePath(status.InstanceId);
        nint handle = CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, 0, OpenExisting, FileAttributeNormal | FileFlagOverlapped, 0);
        if (handle == -1 || handle == 0)
            throw new InvalidOperationException($"Could not open the WinUSB device handle (Win32 error {Marshal.GetLastWin32Error()}).");

        if (!WinUsb_Initialize(handle, out nint winusb))
        {
            int err = Marshal.GetLastWin32Error();
            CloseHandle(handle);
            throw new InvalidOperationException($"WinUsb_Initialize failed (Win32 error {err}).");
        }
        return new RealWinUsbTransport(handle, winusb);
    }

    private static bool IsDevNodePresent(string instanceId)
        => CM_Locate_DevNodeW(out _, instanceId, 0) == 0;

    private static List<Guid> CandidateInterfaceGuids()
    {
        var seen = new HashSet<Guid>();
        var list = new List<Guid>();
        void Add(string s)
        {
            if (!string.IsNullOrWhiteSpace(s) && Guid.TryParse(s.Trim(), out var g) && seen.Add(g))
                list.Add(g);
        }
        foreach (string hwid in IspHardwareIds)
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + hwid, writable: false);
            if (key == null) continue;
            foreach (string inst in key.GetSubKeyNames())
            {
                using var dp = key.OpenSubKey(inst + @"\Device Parameters", writable: false);
                if (dp == null) continue;
                if (dp.GetValue("DeviceInterfaceGUIDs") is string[] guids)
                    foreach (string g in guids) Add(g);
                if (dp.GetValue("DeviceInterfaceGUID") is string single) Add(single);
            }
        }
        if (seen.Add(LibwdiFallbackGuid)) list.Add(LibwdiFallbackGuid);
        return list;
    }

    /// PC-10: verify the opened WinUSB interface path belongs to the confirmed device instance.
    internal static bool PathMatchesInstance(string devicePath, string instanceId)
    {
        if (string.IsNullOrWhiteSpace(devicePath) || string.IsNullOrWhiteSpace(instanceId)) return false;
        string p = devicePath.StartsWith(@"\\?\", StringComparison.Ordinal) ? devicePath[4..] : devicePath;
        int guidStart = p.IndexOf("#{", StringComparison.Ordinal);
        if (guidStart > 0) p = p[..guidStart];
        return string.Equals(p.Replace('#', '\\'), instanceId, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindDevicePath(string expectedInstanceId)
    {
        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var guid in CandidateInterfaceGuids())
        {
            var g = guid;
            nint hDevInfo = SetupDiGetClassDevsW(ref g, 0, 0, DigcfPresent | DigcfDeviceInterface);
            if (hDevInfo == -1 || hDevInfo == 0) continue;
            try
            {
                for (uint i = 0; ; i++)
                {
                    var ifData = new SpDeviceInterfaceData { cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
                    if (!SetupDiEnumDeviceInterfaces(hDevInfo, 0, ref g, i, ref ifData)) break;
                    SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifData, 0, 0, out uint required, 0);
                    if (required == 0) continue;
                    nint buf = Marshal.AllocHGlobal((int)required);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifData, buf, required, out _, 0))
                        {
                            string path = Marshal.PtrToStringUni(buf + 4);
                            if (!string.IsNullOrEmpty(path) && PathMatchesInstance(path, expectedInstanceId))
                                matches.Add(path);
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(hDevInfo); }
        }
        if (matches.Count == 0)
            throw new InvalidOperationException("Could not open the WinUSB interface for the confirmed download-mode device.");
        if (matches.Count > 1)
            throw new InvalidOperationException("More than one matching WinUSB interface was found; flashing stopped before writing.");
        return matches.First();
    }

    private sealed class RealWinUsbTransport(nint fileHandle, nint winusb) : IWinUsbIspTransport
    {
        private nint fileHandle = fileHandle;
        private nint winusb = winusb;

        public void SendRaw(byte[] data)
        {
            if (data == null || data.Length == 0) return;
            DoPipe(write: true, EndpointOut, data, TimeSpan.FromSeconds(2));
        }

        public byte[] RecvRaw(TimeSpan timeout)
        {
            byte[] buf = new byte[64];
            uint n = DoPipe(write: false, EndpointIn, buf, timeout);
            byte[] result = new byte[n];
            Buffer.BlockCopy(buf, 0, result, 0, (int)n);
            return result;
        }

        private uint DoPipe(bool write, byte pipe, byte[] buf, TimeSpan timeout)
        {
            nint ev = CreateEventW(0, true, false, null);
            if (ev == 0) throw new InvalidOperationException("CreateEventW failed.");
            var pinned = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                var ov = new NativeOverlapped { EventHandle = ev };
                bool ok = write
                    ? WinUsb_WritePipe(winusb, pipe, pinned.AddrOfPinnedObject(), (uint)buf.Length, out uint transferred, ref ov)
                    : WinUsb_ReadPipe(winusb, pipe, pinned.AddrOfPinnedObject(), (uint)buf.Length, out transferred, ref ov);
                if (ok) return transferred;
                int err = Marshal.GetLastWin32Error();
                if (err != ErrorIoPending)
                    throw new InvalidOperationException($"USB pipe 0x{pipe:X2} I/O failed (Win32 error {err}).");

                uint ms = (uint)Math.Max(1, (long)timeout.TotalMilliseconds);
                if (WaitForSingleObject(ev, ms) != WaitObject0)
                {
                    WinUsb_AbortPipe(winusb, pipe);
                    throw new TimeoutException($"USB pipe 0x{pipe:X2} timed out.");
                }
                if (!WinUsb_GetOverlappedResult(winusb, ref ov, out transferred, false))
                    throw new InvalidOperationException($"USB pipe 0x{pipe:X2} overlapped result failed (Win32 error {Marshal.GetLastWin32Error()}).");
                return transferred;
            }
            finally
            {
                pinned.Free();
                CloseHandle(ev);
            }
        }

        public void Dispose()
        {
            if (winusb != 0) { WinUsb_Free(winusb); winusb = 0; }
            if (fileHandle != 0 && fileHandle != -1) { CloseHandle(fileHandle); fileHandle = 0; }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOverlapped
    {
        public nint InternalLow;
        public nint InternalHigh;
        public int OffsetLow;
        public int OffsetHigh;
        public nint EventHandle;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SetupDiGetClassDevsW(ref Guid classGuid, nint enumerator, nint hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(nint deviceInfoSet, nint deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(nint deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData, nint detailData, uint detailDataSize, out uint requiredSize, nint deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateEventW(nint attributes, bool manualReset, bool initialState, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(nint deviceHandle, out nint interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(nint interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(nint interfaceHandle, byte pipeId, nint buffer, uint length, out uint transferred, ref NativeOverlapped overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(nint interfaceHandle, byte pipeId, nint buffer, uint length, out uint transferred, ref NativeOverlapped overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_AbortPipe(nint interfaceHandle, byte pipeId);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_GetOverlappedResult(nint interfaceHandle, ref NativeOverlapped overlapped, out uint transferred, bool wait);
}

internal static class WchIspProtocol
{
    internal const byte CmdIdentify = 0xA1;
    internal const byte CmdIspEnd = 0xA2;
    internal const byte CmdIspKey = 0xA3;
    internal const byte CmdErase = 0xA4;
    internal const byte CmdProgram = 0xA5;
    internal const byte CmdVerify = 0xA6;
    internal const byte CmdReadConfig = 0xA7;
    internal const byte CfgMaskAll = 0x1F;
    internal const int ProgramChunk = 56;
    internal const int IspKeySeedLength = 0x1E;

    internal static byte[] BuildIdentify(byte deviceId = 0, byte deviceType = 0)
    {
        byte[] magic = Encoding.ASCII.GetBytes("MCU ISP & WCH.CN");
        byte[] buf = new byte[5 + magic.Length];
        buf[0] = CmdIdentify; buf[1] = 0x12; buf[2] = 0x00; buf[3] = deviceId; buf[4] = deviceType;
        Buffer.BlockCopy(magic, 0, buf, 5, magic.Length);
        return buf;
    }

    internal static byte[] BuildIspEnd(byte reason = 1) => [CmdIspEnd, 0x01, 0x00, reason];

    internal static byte[] BuildIspKey(byte[] seed)
    {
        byte[] buf = new byte[3 + seed.Length];
        buf[0] = CmdIspKey; buf[1] = (byte)seed.Length; buf[2] = 0x00;
        Buffer.BlockCopy(seed, 0, buf, 3, seed.Length);
        return buf;
    }

    internal static byte[] BuildErase(uint sectors) =>
    [
        CmdErase, 0x04, 0x00,
        (byte)sectors, (byte)(sectors >> 8), (byte)(sectors >> 16), (byte)(sectors >> 24),
    ];

    internal static byte[] BuildReadConfig(byte mask = CfgMaskAll) => [CmdReadConfig, 0x02, 0x00, mask, 0x00];

    internal static byte[] BuildProgramLike(byte cmd, uint address, byte padding, ReadOnlySpan<byte> data)
    {
        ushort size = (ushort)(5 + data.Length);
        byte[] buf = new byte[3 + size];
        buf[0] = cmd;
        buf[1] = (byte)size;
        buf[2] = (byte)(size >> 8);
        buf[3] = (byte)address;
        buf[4] = (byte)(address >> 8);
        buf[5] = (byte)(address >> 16);
        buf[6] = (byte)(address >> 24);
        buf[7] = padding;
        data.CopyTo(buf.AsSpan(8));
        return buf;
    }

    internal static byte[] XorKey(ReadOnlySpan<byte> uid, byte chipId)
    {
        byte sum = 0;
        foreach (byte b in uid) sum += b;
        byte[] key = new byte[8];
        Array.Fill(key, sum);
        key[7] = (byte)(key[7] + chipId);
        return key;
    }

    internal static byte KeyChecksum(ReadOnlySpan<byte> key)
    {
        byte sum = 0;
        foreach (byte b in key) sum += b;
        return sum;
    }

    internal static byte[] XorInto(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        byte[] outBuf = new byte[data.Length];
        for (int i = 0; i < data.Length; i++) outBuf[i] = (byte)(data[i] ^ key[i % 8]);
        return outBuf;
    }

    internal static bool UidChecksumValid(ReadOnlySpan<byte> uid)
    {
        if (uid.Length != 8) return false;
        int u0 = uid[0] | uid[1] << 8, u2 = uid[2] | uid[3] << 8, u4 = uid[4] | uid[5] << 8, u6 = uid[6] | uid[7] << 8;
        return (ushort)(u0 + u2 + u4) == u6;
    }

    internal static byte[] ParseResponse(byte expectedCmd, byte[] raw)
    {
        if (raw == null || raw.Length < 4) throw new InvalidOperationException("ISP reply is too short.");
        if (raw[0] != expectedCmd) throw new InvalidOperationException($"ISP reply opcode mismatch: expected 0x{expectedCmd:X2}, got 0x{raw[0]:X2}.");
        int len = raw[2] | (raw[3] << 8);
        if (4 + len > raw.Length) throw new InvalidOperationException("ISP reply length exceeds received bytes.");
        byte[] payload = new byte[len];
        Buffer.BlockCopy(raw, 4, payload, 0, len);
        return payload;
    }
}

internal sealed class WchIspFlasher : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan EraseTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ProgramTimeout = TimeSpan.FromMilliseconds(300);

    private readonly IWinUsbIspTransport transport;
    private readonly Action<string> log;
    private readonly Action<string, int, int> progress;
    private readonly TimeSpan eraseDelay;
    private readonly TimeSpan postProgramDelay;

    internal CoolerFirmwareChip Chip { get; }
    internal byte[] Uid { get; }
    internal byte[] BootVersion { get; }

    private WchIspFlasher(IWinUsbIspTransport transport, Action<string> log, Action<string, int, int> progress,
        CoolerFirmwareChip chip, byte[] uid, byte[] bootVersion, TimeSpan eraseDelay, TimeSpan postProgramDelay)
    {
        this.transport = transport;
        this.log = log ?? (_ => { });
        this.progress = progress ?? ((_, _, _) => { });
        Chip = chip;
        Uid = uid;
        BootVersion = bootVersion;
        this.eraseDelay = eraseDelay;
        this.postProgramDelay = postProgramDelay;
    }

    internal static WchIspFlasher Open(IWinUsbIspTransport transport, Action<string> log, Action<string, int, int> progress,
        TimeSpan? eraseDelay = null, TimeSpan? postProgramDelay = null)
    {
        byte[] id = Transfer(transport, WchIspProtocol.BuildIdentify(), DefaultTimeout);
        if (id.Length < 2) throw new InvalidOperationException("Chip identify reply is too short.");
        var chip = CoolerFirmwareChip.Find(id[0], id[1])
            ?? throw new InvalidOperationException($"Unsupported chip: chipID=0x{id[0]:X2}, deviceType=0x{id[1]:X2} (only CH591/CH592 are supported).");

        byte[] cfg = Transfer(transport, WchIspProtocol.BuildReadConfig(), DefaultTimeout);
        if (cfg.Length < 18 + chip.UidSize)
            throw new InvalidOperationException($"Read config reply is too short ({cfg.Length} bytes).");

        byte[] btver = cfg[14..18];
        byte[] uid = cfg[18..(18 + chip.UidSize)];
        if (chip.SupportsCodeFlashProtect && cfg.Length > 2 && cfg[2] != 0xA5)
            throw new InvalidOperationException("Chip code-flash read protection is enabled.");
        if (!WchIspProtocol.UidChecksumValid(uid))
            throw new InvalidOperationException("Chip UID checksum failed; aborting before any erase or write.");

        return new(transport, log, progress, chip, uid, btver,
            eraseDelay ?? TimeSpan.FromSeconds(1), postProgramDelay ?? TimeSpan.FromMilliseconds(500));
    }

    internal string InfoString()
        => string.Format(CultureInfo.InvariantCulture, "Chip: {0}[0x{1:X2}{2:X2}] (Code Flash: {3} KiB) BTVER: {4:x}{5:x}.{6:x}{7:x}",
            Chip.Name, Chip.ChipId, Chip.DeviceType, Chip.FlashSize / 1024, BootVersion[0], BootVersion[1], BootVersion[2], BootVersion[3]);

    internal void Flash(byte[] raw, bool verify = true, bool reset = true)
    {
        CoolerFirmwareImage.ValidateForChip(raw, Chip);
        byte[] bin = CoolerFirmwareImage.PadToSectorBoundary(raw);
        uint sectors = Math.Max(Chip.MinEraseSectors, (uint)(bin.Length / CoolerFirmwareImage.SectorSize) + 1u);

        log($"Erasing {sectors} sectors ({bin.Length} bytes)...");
        Transfer(transport, WchIspProtocol.BuildErase(sectors), EraseTimeout);
        log($"Erased {sectors} code-flash sectors.");
        if (eraseDelay > TimeSpan.Zero) Thread.Sleep(eraseDelay);

        byte[] key = WchIspProtocol.XorKey(Uid, Chip.ChipId);

        log("Writing firmware...");
        SendIspKey(key);
        uint addr = 0;
        for (int off = 0; off < bin.Length; off += WchIspProtocol.ProgramChunk)
        {
            int len = Math.Min(WchIspProtocol.ProgramChunk, bin.Length - off);
            byte[] xored = WchIspProtocol.XorInto(bin.AsSpan(off, len), key);
            Transfer(transport, WchIspProtocol.BuildProgramLike(WchIspProtocol.CmdProgram, addr, RandomByte(), xored), ProgramTimeout);
            addr += (uint)len;
            progress("write", (int)addr, bin.Length);
        }
        Transfer(transport, WchIspProtocol.BuildProgramLike(WchIspProtocol.CmdProgram, addr, RandomByte(), []), ProgramTimeout);
        log($"Wrote {addr} bytes.");
        if (postProgramDelay > TimeSpan.Zero) Thread.Sleep(postProgramDelay);

        if (verify)
        {
            log("Verifying firmware...");
            SendIspKey(key);
            addr = 0;
            for (int off = 0; off < bin.Length; off += WchIspProtocol.ProgramChunk)
            {
                int len = Math.Min(WchIspProtocol.ProgramChunk, bin.Length - off);
                byte[] xored = WchIspProtocol.XorInto(bin.AsSpan(off, len), key);
                byte[] reply = Transfer(transport, WchIspProtocol.BuildProgramLike(WchIspProtocol.CmdVerify, addr, RandomByte(), xored), DefaultTimeout);
                if (reply.Length < 1 || reply[0] != 0x00)
                    throw new InvalidOperationException($"Firmware verification mismatch at 0x{addr:X8}.");
                addr += (uint)len;
                progress("verify", (int)addr, bin.Length);
            }
            log("Verification passed.");
        }

        if (reset)
        {
            log("Resetting cooler...");
            Transfer(transport, WchIspProtocol.BuildIspEnd(1), DefaultTimeout);
            log("Flashing done, device reset.");
        }
    }

    private void SendIspKey(byte[] key)
    {
        byte[] reply = Transfer(transport, WchIspProtocol.BuildIspKey(new byte[WchIspProtocol.IspKeySeedLength]), DefaultTimeout);
        if (reply.Length < 1 || reply[0] != WchIspProtocol.KeyChecksum(key))
            throw new InvalidOperationException("ISP key checksum verification failed.");
    }

    private static byte[] Transfer(IWinUsbIspTransport transport, byte[] cmd, TimeSpan timeout)
    {
        transport.SendRaw(cmd);
        byte[] raw = transport.RecvRaw(timeout);
        return WchIspProtocol.ParseResponse(cmd[0], raw);
    }

    private static byte RandomByte()
    {
        Span<byte> b = stackalloc byte[1];
        RandomNumberGenerator.Fill(b);
        return b[0];
    }

    public void Dispose() => transport.Dispose();
}
