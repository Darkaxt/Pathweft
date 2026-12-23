using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;

namespace Pathweft.Hardware;

internal static class Program
{
    public const string Service = "PathweftHardware";
    public const string Pipe = "Pathweft.Hardware.v1";
    public static string Version => typeof(Program).Assembly.GetName().Version!.ToString(3);

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                using var service = new HardwareService();
                ServiceBase.Run(service);
            }
            else if (args[0] == "run") RunConsole(args);
            else if (args is ["dump", var file]) Dump(file);
            else if (args.Length == 1) ServiceCommands.Execute(args[0]);
            else throw new ArgumentException("Expected install, uninstall, start, stop, status, dump <file>, or run --console --pipe <name> --data <dir>.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message.Replace('\r', ' ').Replace('\n', ' '));
            return 1;
        }
    }

    private static void RunConsole(string[] args)
    {
        if (args.Length < 2 || args[1] != "--console") throw new ArgumentException("run requires --console --pipe <name> --data <dir>.");
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || args[i] is not ("--pipe" or "--data" or "--fixture" or "--step-ms" or "--cooler-fake" or "--thrm-pipe" or "--laptop-fake" or "--flydigi-fake" or "--fan-wmi-fake" or "--drives-fake" or "--laptop-host-fake" or "--lamps-fake" or "--frames-fake") || !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException("Invalid console options.");
        }
        if (!options.TryGetValue("--pipe", out string pipe) || string.IsNullOrWhiteSpace(pipe) || pipe.Contains('\\') || pipe.Contains('/') ||
            !options.TryGetValue("--data", out string directory) || string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Supply a local --pipe name and --data directory.");
        options.TryGetValue("--fixture", out string fixture);
        int step = 1000;
        if (options.TryGetValue("--step-ms", out string text) &&
            (fixture == null || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1))
            throw new ArgumentException("--step-ms requires a fixture and a positive integer.");
        if (fixture != null && !File.Exists(fixture)) throw new FileNotFoundException("Fixture not found.", fixture);
        // Console mode never opens a real cooler: only the emulator (THERM-14), whose frames go to the given log.
        options.TryGetValue("--cooler-fake", out string coolerFake);
        options.TryGetValue("--thrm-pipe", out string thrmPipe);
        // Nor the laptop's firmware: only the fake (THERM-24), a state file the verification controls.
        options.TryGetValue("--laptop-fake", out string laptopFake);
        // Nor the cooler's device entries or the laptop's WMI fan methods (THERM-32): only fixtures.
        options.TryGetValue("--flydigi-fake", out string flydigiFake);
        options.TryGetValue("--fan-wmi-fake", out string fanWmiFake);
        // Nor the drives (THERM-36, THERM-37): without --drives-fake the console instance runs no drive watch at all.
        options.TryGetValue("--drives-fake", out string drivesFake);
        // Nor the laptop's controls (LN-11): without --laptop-host-fake the console instance reports no laptop.
        options.TryGetValue("--laptop-host-fake", out string laptopHostFake);
        // Nor the Dynamic Lighting devices (LN-16): without --lamps-fake the console instance finds no devices.
        options.TryGetValue("--lamps-fake", out string lampsFake);
        // Nor the ETW frames session (OSD-03): without --frames-fake the console instance runs no ETW trace.
        options.TryGetValue("--frames-fake", out string framesFake);
        Directory.CreateDirectory(directory);
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            var run = Run(directory, pipe, fixture, step, stop.Token, console: true, coolerFake, thrmPipe, laptopFake, flydigiFake, fanWmiFake, drivesFake, laptopHostFake, lampsFake, framesFake);
            var input = Task.Run(() => { while (!stop.IsCancellationRequested && Console.ReadLine() != null) { } });
            Task.WhenAny(run, input).GetAwaiter().GetResult();
            stop.Cancel();
            run.GetAwaiter().GetResult();
        }
        finally { Console.CancelKeyPress -= handler; }
    }

    /// The running cooler control, for the service's power events.
    public static volatile Cooler.CoolerControl ActiveCooler;
    /// The running laptop controls, for the service's power events and the pipe.
    public static volatile Laptop.LaptopControl ActiveLaptop;
    /// LN-14: the screen's colours for the lights that show them.
    public static volatile ScreenColours ActiveScreen;
    /// LN-16: Dynamic Lighting (HID LampArray) devices.
    public static volatile Lamps.LampControl ActiveLamps;
    /// OSD-03: real-time ETW frame-rate tracker.
    public static volatile FrameTracker ActiveFrames;

    public static async Task Run(string directory, string pipe, string fixture, int step, CancellationToken stop, bool console = false,
        string coolerFake = null, string thrmPipe = null, string laptopFake = null, string flydigiFake = null, string fanWmiFake = null, string drivesFake = null, string laptopHostFake = null, string lampsFake = null, string framesFake = null)
    {
        var log = new ServiceLog(directory);
        Cooler.CoolerOpener open = !console ? Cooler.CoolerDiscovery.OpenReal : coolerFake == null ? null : (allowBle, lastBle, confirmed) => Cooler.CoolerDiscovery.OpenFake(coolerFake, allowBle, lastBle, confirmed);
        Cooler.ILaptopFirmware laptop = !console ? new Cooler.WmiLaptopFirmware() : laptopFake == null ? null : new Cooler.FakeLaptopFirmware(laptopFake);
        Cooler.IFlydigiHost flydigi = !console ? new Cooler.RegistryFlydigiHost() : flydigiFake == null ? null : new Cooler.FakeFlydigiHost(flydigiFake);
        Func<LaptopFanReader> laptopFans = !console ? () => new LaptopFanReader(new ManagementWmiCall(), log)
            : fanWmiFake == null ? null : () =>
            {
                var fake = new FakeWmiCall(fanWmiFake);
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                return new LaptopFanReader(fake, log, () => System.Diagnostics.Stopwatch.GetElapsedTime(start) + fake.Skew);
            };
        using var cooler = new Cooler.CoolerControl(directory, log, open, thrmPipe, laptop, flydigi);
        ActiveCooler = cooler;
        Laptop.ILenovoHost laptopHost = !console ? new Laptop.LenovoHost() : laptopHostFake == null ? null : new Laptop.FakeLenovoHost(laptopHostFake);
        using var controls = new Laptop.LaptopControl(directory, log, laptopHost, laptop, cooler.SetLaptopTable, polled: console);
        ActiveLaptop = controls;
        Lamps.ILampArrayDiscovery lampDiscovery = !console ? new Lamps.RealLampArrayDiscovery() : lampsFake == null ? null : new Lamps.FakeLampArrayDiscovery(lampsFake);
        using var lamps = new Lamps.LampControl(directory, log, lampDiscovery);
        ActiveLamps = lamps;
        using var screen = new ScreenColours(controls, lamps);
        ActiveScreen = screen;
        IFrameTrace frameTrace = !console ? new EtwFrameTrace() : framesFake == null ? null : new FakeFrameTrace(framesFake);
        using var frames = frameTrace != null ? new FrameTracker(frameTrace, log) : null;
        ActiveFrames = frames;
        // THERM-29: the service reconnects as soon as Windows reports a cooler plugged in. The console instance registers too (it
        // opens nothing; its cooler is the fake), so the verification sees the native registration and removal succeed.
        using var arrival = Cooler.CoolerArrival.Register(cooler.DeviceArrived, log);
        var sampler = new Sampler(directory, fixture, step, log, cooler, laptopFans, fakeLaptopFans: console && fanWmiFake != null,
            canStartPawnIo: !console);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task server = Protocol.Listen(pipe, console, sampler.Dispatch, log, lifetime.Token);
        if (server.IsCompleted) { await server.ConfigureAwait(false); return; }
        Task sample = Task.Factory.StartNew(() => sampler.Run(lifetime.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        // THERM-36, THERM-37: the drive watch on its own thread at storage cadence; the console instance only with its fake.
        var drives = !console || drivesFake != null ? new DriveWatch(directory, log, drivesFake) : null;
        Task watch = drives == null ? Task.CompletedTask : Task.Factory.StartNew(() => drives.Run(lifetime.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        log.Write("Started " + Version);
        try { await Task.WhenAny(sample, server).ConfigureAwait(false); }
        finally
        {
            lifetime.Cancel();
            try { await Task.WhenAll(sample, server, watch).ConfigureAwait(false); }
            finally { ActiveCooler = null; ActiveLaptop = null; ActiveLamps = null; ActiveScreen = null; ActiveFrames = null; log.Write("Stopped"); }
        }
    }

    private static void Dump(string file)
    {
        using var reader = new SensorReader();
        reader.Read();
        using var output = File.CreateText(file);
        foreach (var node in reader.Inventory()) WriteNode(node, "");
        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(1000);
            string fields = JsonSerializer.Serialize(reader.Read(), Protocol.Json);
            output.WriteLine($"{DateTimeOffset.UtcNow:O} {fields}");
        }
        void WriteNode(HardwareNode node, string indent)
        {
            output.WriteLine($"{indent}[{node.Type}] {node.Name}");
            foreach (var s in node.Sensors) output.WriteLine($"{indent}  {s.Type} {s.Name}: {s.Value?.ToString(CultureInfo.InvariantCulture) ?? "null"}");
            foreach (var child in node.Sub) WriteNode(child, indent + "  ");
        }
    }
}

internal sealed class HardwareService : ServiceBase
{
    private CancellationTokenSource stop;
    private Task run;

    public HardwareService() { ServiceName = Program.Service; CanStop = true; CanShutdown = true; CanHandlePowerEvent = true; AutoLog = false; }

    /// THERM-15: sleep hands the cooler off (optionally fan and lights off first) and resume reconnects it. THERM-28: an
    /// automatic wake (nobody at the PC) waits for you, or 10 minutes, with the fan held quiet.
    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        var cooler = Program.ActiveCooler;
        if (status == PowerBroadcastStatus.Suspend) { cooler?.Suspend(); Program.ActiveLaptop?.Suspend(); }
        else if (status == PowerBroadcastStatus.ResumeAutomatic) cooler?.ResumeAutomatic();
        else if (status == PowerBroadcastStatus.ResumeSuspend) { cooler?.Resume(); Program.ActiveLaptop?.Resume(); Program.ActiveLamps?.Resume(); }
        else if (status == PowerBroadcastStatus.PowerStatusChange) Program.ActiveLaptop?.PowerChanged();
        return true;
    }

    protected override void OnStart(string[] args)
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        // Beside the network and index services' folders: %ProgramData%\Pathweft\services\hardware.
        string top = Path.Combine(root, "Pathweft"), parent = Path.Combine(top, "services");
        string directory = Path.Combine(parent, "hardware");
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        Add(WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
        Add(WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
        Add(WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);
        foreach (string folder in new[] { top, parent })
        {
            Directory.CreateDirectory(folder);
            RejectReparse(folder);
            RequireProtected(new DirectoryInfo(folder).GetAccessControl(), FileSystemRights.DeleteSubdirectoriesAndFiles);
        }
        var info = new DirectoryInfo(directory);
        if (Path.Exists(directory))
        {
            RejectReparse(directory);
            RequireProtected(info.GetAccessControl(), FileSystemRights.Write | FileSystemRights.DeleteSubdirectoriesAndFiles);
            info.SetAccessControl(acl);
        }
        else info.Create(acl);
        foreach (string name in new[] { "history-10s.bin", "history-60s.bin", "history-3600s.bin", "spikes.csv", "config.json", "service.log", "service.log.1",
            "history-10s.bin.tmp", "history-60s.bin.tmp", "history-3600s.bin.tmp", "config.json.tmp", "cooler.json", "cooler.json.tmp", "laptop.json", "laptop.json.tmp", "laptop.json.bad", "lamps.json", "lamps.json.tmp", "lamps.json.bad",
            "fans-10s.bin", "fans-60s.bin", "fans-3600s.bin", "fans-10s.bin.tmp", "fans-60s.bin.tmp", "fans-3600s.bin.tmp", "timeline.jsonl", "timeline.jsonl.tmp",
            DriveWatch.FileName, DriveWatch.FileName + ".tmp", DriveWatch.FileName + ".bad" })
        {
            var file = new FileInfo(Path.Combine(directory, name));
            if (!Path.Exists(file.FullName)) continue;
            RejectReparse(file.FullName);
            RequireProtected(file.GetAccessControl(), FileSystemRights.Write);
        }
        stop = new();
        run = Program.Run(directory, Program.Pipe, null, 1000, stop.Token);
        if (run.IsCompleted) run.GetAwaiter().GetResult();
        _ = run.ContinueWith(failed =>
        {
            new ServiceLog(directory).Write(failed.Exception.GetBaseException().Message);
            if (!stop.IsCancellationRequested) Environment.Exit(1); // Let SCM apply the configured recovery policy.
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

        void Add(WellKnownSidType sid, FileSystemRights rights) => acl.AddAccessRule(new(new SecurityIdentifier(sid, null), rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
    }

    private static void RequireProtected(FileSystemSecurity security, FileSystemRights modify)
    {
        static bool Trusted(SecurityIdentifier sid) => sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        if (!Trusted((SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier))))
            throw new IOException("Hardware data paths must be owned by SYSTEM or Administrators.");
        modify |= FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                (rule.FileSystemRights & modify) != 0 && !Trusted((SecurityIdentifier)rule.IdentityReference))
                throw new IOException("Unsafe write or delete permission on a hardware data path.");
    }

    private static void RejectReparse(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Hardware data paths must not be reparse points.");
    }

    protected override void OnStop()
    {
        stop?.Cancel();
        run?.Wait(TimeSpan.FromSeconds(25));
    }
    /// THERM-28 (THRM session_end.go): at Windows shutdown the cooler's fan stops and its light strip goes off first.
    protected override void OnShutdown()
    {
        Program.ActiveCooler?.Shutdown();
        OnStop();
    }
}
