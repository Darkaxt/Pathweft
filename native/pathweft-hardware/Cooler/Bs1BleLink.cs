// THERM-53 (docs/THERMALS-COOLER.md): BS1 Bluetooth LE transport via WinRT (BluetoothLEAdvertisementWatcher,
// FromBluetoothAddressAsync, FFF0/FFF1/FFF2, CCCD notify, write without response then with response, generation-bound
// callbacks, bounded RX queue), ported from THRM (github.com/TIANLI0/THRM, commit 695dfb5, internal/device/ble.go; MIT).
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace Pathweft.Hardware.Cooler;

internal sealed class BleUnavailableException(string message, Exception inner = null) : IOException(message, inner) { }

internal readonly record struct BleCandidate(ulong Address, BluetoothAddressType AddressType, string Name);

/// Pure candidate-selection state machine for BS1 BLE scanning (THRM ble.go:160-276):
/// - Case-sensitive name containing "BS1" -> accept immediately.
/// - Non-empty name without "BS1" -> never match by FFF0 service UUID alone.
/// - Unnamed FFF0 candidate matching lastAddress -> accept immediately.
/// - Otherwise remember first unnamed FFF0 candidate; accept unnamed after 3 s from scan start, or first remembered at 10 s deadline.
internal sealed class Bs1BleSelector(ulong? lastAddress)
{
    public static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan UnnamedAcceptDelay = TimeSpan.FromSeconds(3);

    private BleCandidate? firstUnnamed;

    public BleCandidate? Evaluate(ulong address, BluetoothAddressType addressType, string name, bool hasFff0, TimeSpan elapsed)
    {
        if (!string.IsNullOrEmpty(name))
        {
            return name.Contains("BS1", StringComparison.Ordinal)
                ? new BleCandidate(address, addressType, name)
                : null;
        }
        if (!hasFff0) return null;
        var candidate = new BleCandidate(address, addressType, null);
        if (lastAddress.HasValue && lastAddress.Value == address) return candidate;
        firstUnnamed ??= candidate;
        if (elapsed >= UnnamedAcceptDelay) return candidate;
        return null;
    }

    public BleCandidate? AtDeadline() => firstUnnamed;
}

internal static class Bs1BleLink
{
    public static readonly Guid ServiceUuid = new("0000fff0-0000-1000-8000-00805f9b34fb");
    public static readonly Guid NotifyUuid = new("0000fff1-0000-1000-8000-00805f9b34fb");
    public static readonly Guid WriteUuid = new("0000fff2-0000-1000-8000-00805f9b34fb");
    public const int QueueCapacity = 64;
    public const int AdmissionStatusTimeoutMs = 3000;

    /// Scans for a BS1 over BLE and admits it only after FFF0/FFF1/FFF2 discovery, CCCD Notify subscription, and
    /// a checksum-valid BS1 EF status frame. Throws BleUnavailableException if Bluetooth is unavailable in this session.
    public static ICoolerLink Open(ulong? lastAddress, out ulong? connectedAddress, CancellationToken cancel = default)
    {
        connectedAddress = null;
        BleCandidate? found;
        try { found = Scan(lastAddress, cancel); }
        catch (Exception ex) when (IsBluetoothUnavailable(ex))
        {
            throw new BleUnavailableException("Bluetooth unavailable", ex);
        }
        if (found is not { } candidate) return null;

        try
        {
            var link = ConnectAndAdmit(candidate, cancel);
            if (link != null) connectedAddress = candidate.Address;
            return link;
        }
        catch (Exception ex) when (IsBluetoothUnavailable(ex))
        {
            throw new BleUnavailableException("Bluetooth unavailable", ex);
        }
    }

    private static bool IsBluetoothUnavailable(Exception ex) =>
        ex is COMException or TypeLoadException or PlatformNotSupportedException or UnauthorizedAccessException or NotSupportedException
        || (ex is AggregateException agg && agg.InnerExceptions.Any(IsBluetoothUnavailable));

    private static BleCandidate? Scan(ulong? lastAddress, CancellationToken cancel)
    {
        var selector = new Bs1BleSelector(lastAddress);
        var found = new TaskCompletionSource<BleCandidate?>(TaskCreationOptions.RunContinuationsAsynchronously);
        long start = Stopwatch.GetTimestamp();
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };

        void OnReceived(BluetoothLEAdvertisementWatcher _, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            string name = args.Advertisement?.LocalName;
            bool hasFff0 = args.Advertisement?.ServiceUuids?.Contains(ServiceUuid) == true;
            var picked = selector.Evaluate(args.BluetoothAddress, args.BluetoothAddressType, name, hasFff0, Stopwatch.GetElapsedTime(start));
            if (picked.HasValue) found.TrySetResult(picked);
        }

        void OnStopped(BluetoothLEAdvertisementWatcher _, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        {
            if (args.Error != BluetoothError.Success)
                found.TrySetException(new BleUnavailableException("Bluetooth unavailable"));
            else
                found.TrySetResult(null);
        }

        watcher.Received += OnReceived;
        watcher.Stopped += OnStopped;
        try
        {
            watcher.Start();
            using var reg = cancel.Register(() => found.TrySetResult(null));
            if (found.Task.Wait(Bs1BleSelector.ScanTimeout))
                return found.Task.GetAwaiter().GetResult();
            return selector.AtDeadline();
        }
        finally
        {
            watcher.Received -= OnReceived;
            watcher.Stopped -= OnStopped;
            try { watcher.Stop(); } catch { }
        }
    }

    private static ICoolerLink ConnectAndAdmit(BleCandidate candidate, CancellationToken cancel)
    {
        BluetoothLEDevice device = null;
        GattDeviceService service = null;
        try
        {
            device = BluetoothLEDevice.FromBluetoothAddressAsync(candidate.Address, candidate.AddressType)
                .AsTask(cancel).GetAwaiter().GetResult();
            if (device == null) return null;

            var servicesResult = device.GetGattServicesForUuidAsync(ServiceUuid, BluetoothCacheMode.Uncached)
                .AsTask(cancel).GetAwaiter().GetResult();
            if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                return null;
            service = servicesResult.Services[0];

            var writeResult = service.GetCharacteristicsForUuidAsync(WriteUuid, BluetoothCacheMode.Uncached)
                .AsTask(cancel).GetAwaiter().GetResult();
            var notifyResult = service.GetCharacteristicsForUuidAsync(NotifyUuid, BluetoothCacheMode.Uncached)
                .AsTask(cancel).GetAwaiter().GetResult();
            if (writeResult.Status != GattCommunicationStatus.Success || writeResult.Characteristics.Count == 0
                || notifyResult.Status != GattCommunicationStatus.Success || notifyResult.Characteristics.Count == 0)
                return null;

            var writeChar = writeResult.Characteristics[0];
            var notifyChar = notifyResult.Characteristics[0];
            var link = new Link(device, service, writeChar, notifyChar, candidate.Name);
            device = null;
            service = null;

            if (!link.SubscribeAndWaitStatus(AdmissionStatusTimeoutMs, cancel))
            {
                link.Dispose();
                return null;
            }
            return link;
        }
        catch
        {
            service?.Dispose();
            device?.Dispose();
            throw;
        }
    }

    private sealed class Link : ICoolerLink
    {
        private readonly BluetoothLEDevice device;
        private readonly GattDeviceService service;
        private readonly GattCharacteristic writeChar;
        private readonly GattCharacteristic notifyChar;
        private readonly string advertisedName;
        private readonly object queueLock = new();
        private readonly object writeLock = new();
        private readonly Queue<byte[]> rxQueue = new();
        private readonly AutoResetEvent rxSignal = new(false);
        private int generation = 1;
        private volatile bool disposed;
        private Exception terminalError;

        public Link(BluetoothLEDevice device, GattDeviceService service, GattCharacteristic writeChar, GattCharacteristic notifyChar, string advertisedName)
        {
            this.device = device;
            this.service = service;
            this.writeChar = writeChar;
            this.notifyChar = notifyChar;
            this.advertisedName = advertisedName;
        }

        public ushort Product => Bs1Protocol.ProductId;
        public CoolerFamily Family => CoolerFamily.Bs1;
        public CoolerTransport Transport => CoolerTransport.Ble;

        public bool SubscribeAndWaitStatus(int timeoutMs, CancellationToken cancel)
        {
            int gen = Volatile.Read(ref generation);
            notifyChar.ValueChanged += OnValueChanged;
            var status = notifyChar.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(cancel).GetAwaiter().GetResult();
            if (status != GattCommunicationStatus.Success)
                return false;

            long start = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < timeoutMs && !cancel.IsCancellationRequested)
            {
                if (Volatile.Read(ref generation) != gen || disposed) return false;
                lock (queueLock)
                {
                    foreach (var pkt in rxQueue)
                    {
                        if (Bs1Protocol.TryParseIncoming(pkt, out var frame)
                            && frame.ChecksumOk && frame.Command == Cmd.Status && frame.Payload.Length >= 7)
                            return true;
                    }
                }
                rxSignal.WaitOne(100);
            }
            return false;
        }

        private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            int gen = Volatile.Read(ref generation);
            if (disposed || gen != 1) return;
            var reader = DataReader.FromBuffer(args.CharacteristicValue);
            var bytes = new byte[reader.UnconsumedBufferLength];
            reader.ReadBytes(bytes);
            Enqueue(gen, bytes);
        }

        private void Enqueue(int callbackGen, byte[] bytes)
        {
            lock (queueLock)
            {
                if (disposed || callbackGen != generation) return;
                if (rxQueue.Count >= QueueCapacity) rxQueue.Dequeue();
                rxQueue.Enqueue(bytes);
                rxSignal.Set();
            }
        }

        public void Write(byte[] report, int timeoutMs, CancellationToken cancel)
        {
            lock (writeLock)
            {
                if (disposed) throw new IOException("BS1 Bluetooth link is closed.");
                using var writer = new DataWriter();
                writer.WriteBytes(report);
                IBuffer buffer = writer.DetachBuffer();

                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(timeoutMs);
                try
                {
                    var res = writeChar.WriteValueAsync(buffer, GattWriteOption.WriteWithoutResponse)
                        .AsTask(limit.Token).GetAwaiter().GetResult();
                    if (res == GattCommunicationStatus.Success) return;

                    res = writeChar.WriteValueAsync(buffer, GattWriteOption.WriteWithResponse)
                        .AsTask(limit.Token).GetAwaiter().GetResult();
                    if (res != GattCommunicationStatus.Success)
                        throw new IOException($"BS1 Bluetooth write failed ({res}).");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    throw new IOException("The Bluetooth write was cancelled for shutdown.");
                }
                catch (OperationCanceledException)
                {
                    throw new IOException($"BS1 Bluetooth write timed out after {timeoutMs} ms.");
                }
                catch (Exception ex) when (ex is not IOException)
                {
                    throw new IOException("BS1 Bluetooth write failed: " + ex.Message, ex);
                }
            }
        }

        public int Read(byte[] buffer, int timeoutMs)
        {
            lock (queueLock)
            {
                if (terminalError != null) throw new IOException("BS1 Bluetooth link failed.", terminalError);
                if (rxQueue.TryDequeue(out var pkt))
                {
                    int copied = Math.Min(pkt.Length, buffer.Length);
                    Array.Copy(pkt, buffer, copied);
                    return copied;
                }
                if (disposed) throw new IOException("BS1 Bluetooth link is closed.");
            }
            if (!rxSignal.WaitOne(timeoutMs)) return 0;
            lock (queueLock)
            {
                if (terminalError != null) throw new IOException("BS1 Bluetooth link failed.", terminalError);
                if (rxQueue.TryDequeue(out var pkt))
                {
                    int copied = Math.Min(pkt.Length, buffer.Length);
                    Array.Copy(pkt, buffer, copied);
                    return copied;
                }
                if (disposed) throw new IOException("BS1 Bluetooth link is closed.");
                return 0;
            }
        }

        public CoolerHidInfo Describe() => new("Flydigi", string.IsNullOrEmpty(advertisedName) ? "Flydigi BS1" : advertisedName, null, null);

        public void Dispose()
        {
            lock (queueLock)
            {
                if (disposed) return;
                disposed = true;
                generation++;
                rxQueue.Clear();
                rxSignal.Set();
            }
            try { notifyChar.ValueChanged -= OnValueChanged; } catch { }
            try { service.Dispose(); } catch { }
            try { device.Dispose(); } catch { }
            rxSignal.Dispose();
        }
    }
}
