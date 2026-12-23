using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's GameAutoListener.cs, ProcessAutoListener.cs, GameConfigStoreDetector.cs and
// EffectiveGameModeDetector.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal sealed class ProcessEventSource : IAutomationSource
{
    static readonly string[] SupportedKinds = ["game.started", "game.stopped", "program.started", "program.stopped"];
    public string[] Kinds => SupportedKinds;

    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan GameRestartGrace = TimeSpan.FromSeconds(5);

    internal static readonly HashSet<string> DefaultExcludedGames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Launchers and helpers
        "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "galaxyclient", "galaxyclienthelper",
        "galaxycommunicationservice", "eadesktop", "eabackgroundservice", "link2ea", "upc", "ubisoftconnect",
        "ubisoftgamelauncher", "battle.net", "battle.net helper", "agent", "riotclientservices", "riotclientux",
        "riotclientcrashhandler", "playnite.desktopapp", "playnite.fullscreenapp", "xboxpcapp",
        // Browsers
        "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera", "vivaldi", "helium", "waterfox", "librewolf",
        // Windows shell, tools, crash handlers and anti-cheat
        "explorer", "searchui", "searchhost", "lockapp", "textinputhost", "shellexperiencehost", "startmenuexperiencehost",
        "dwm", "csrss", "conhost", "svchost", "taskhostw", "dllhost", "wmiapsrv", "wmiprvse", "pathweft",
        "lenovo legion toolkit", "hwinfo64", "hwinfo32", "nvidia-smi", "nvngx_update",
        "crashreportclient", "unitycrashhandler64", "unitycrashhandler32", "ue4-crashtracker", "crs-handler",
        "cefsharp.browsersubprocess", "gameguard", "gameguard.des", "gamemon", "gamemon64",
        "easyanticheat", "easyanticheat_eos", "beservice", "beservice_x64", "vgc", "vgtray",
        "eaanticheat.gameservice", "eaanticheat.gameservicelauncher", "ace-base",
    };

    readonly object sync = new();
    Action<AutomationSignal> raise;
    bool wantGames, wantPrograms;
    HashSet<string> includedGames = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> excludedGames = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> watchedPrograms = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> knownGamePaths = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> knownGameNames = new(StringComparer.OrdinalIgnoreCase);

    GameStateTracker gameTracker = new();
    string lastAiGame;
    long lastAiLeaseTick;
    readonly Dictionary<int, string> runningPrograms = [];
    readonly Dictionary<int, Process> exitedHooks = [];

    Timer pollTimer;
    Timer graceTimer;
    IntPtr gameModeHandle;
    EffectivePowerModeCallback gameModeCallbackKeepAlive;
    bool gameModeActive;
    CancellationTokenSource regStop;
    Thread regThread;
    bool disposed;
    bool failedLogged;

    internal sealed record ProcessSnapshot(int Pid, string Name, string Path, bool IsFullScreenGameMode = false);

    public void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise)
    {
        Stop();
        if (wanted == null || wanted.Count == 0) return;

        lock (sync)
        {
            this.raise = raise;
            wantGames = wanted.Any(w => w.Kind is "game.started" or "game.stopped");
            wantPrograms = wanted.Any(w => w.Kind is "program.started" or "program.stopped");
            if (!wantGames && !wantPrograms) return;

            includedGames = new(StringComparer.OrdinalIgnoreCase);
            excludedGames = new(StringComparer.OrdinalIgnoreCase);
            watchedPrograms = new(StringComparer.OrdinalIgnoreCase);
            foreach (var w in wanted)
            {
                if (w.Kind is "game.started" or "game.stopped")
                {
                    foreach (var inc in w.List("include")) includedGames.Add(NormalizeName(inc));
                    foreach (var exc in w.List("exclude")) excludedGames.Add(NormalizeName(exc));
                }
                else if (w.Kind is "program.started" or "program.stopped")
                {
                    foreach (var p in w.List("programs")) watchedPrograms.Add(NormalizeName(p));
                }
            }

            gameTracker = new GameStateTracker();
            runningPrograms.Clear();
            if (wantGames) RefreshGameConfigStore();
            ScanProcesses(initial: true);
        }

        if (wantGames)
        {
            StartGameModeNotifications();
            StartGameConfigStoreWatcher();
        }

        // WMI Win32_ProcessStartTrace/StopTrace require administrator rights; poll every 5 s unelevated and hook Exited.
        pollTimer = new Timer(_ => PollTick(), null, PollInterval, PollInterval);
    }

    public bool Matches(AutomationPart wanted, AutomationSignal signal)
    {
        if (wanted == null || signal == null || wanted.Kind != signal.Kind) return false;
        if (wanted.Kind is "game.started" or "game.stopped") return true;
        if (wanted.Kind is "program.started" or "program.stopped")
        {
            var list = wanted.List("programs");
            if (list.Length == 0) return false;
            string name = NormalizeName(signal["program"]);
            if (string.IsNullOrEmpty(name)) return false;
            if (!list.Any(p => string.Equals(NormalizeName(p), name, StringComparison.OrdinalIgnoreCase))) return false;
            if (wanted.Kind == "program.stopped")
            {
                lock (sync) return !AnyWatchedRunning(list);
            }
            return true;
        }
        return false;
    }

    public bool? Holds(AutomationPart wanted)
    {
        if (wanted == null) return null;
        lock (sync)
        {
            return wanted.Kind switch
            {
                "game.started" => gameTracker.IsRunning,
                "game.stopped" => !gameTracker.IsRunning,
                "program.started" => AnyWatchedRunning(wanted.List("programs")),
                "program.stopped" => !AnyWatchedRunning(wanted.List("programs")),
                _ => null,
            };
        }
    }

    internal static string NormalizeName(string nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return "";
        string s = nameOrPath.Trim().Trim('"');
        try { s = Path.GetFileNameWithoutExtension(s); }
        catch { }
        return s.Trim();
    }

    internal static bool IsGame(ProcessSnapshot p, IReadOnlySet<string> knownPaths, IReadOnlySet<string> knownNames,
        IReadOnlySet<string> included, IReadOnlySet<string> excluded)
    {
        string name = NormalizeName(p.Name);
        if (string.IsNullOrEmpty(name)) return false;
        if (included != null && included.Contains(name)) return true;
        if (excluded != null && excluded.Contains(name)) return false;
        if (DefaultExcludedGames.Contains(name)) return false;
        if (p.IsFullScreenGameMode) return true;
        if (!string.IsNullOrEmpty(p.Path))
            return knownPaths != null && knownPaths.Contains(p.Path);
        return knownNames != null && knownNames.Contains(name);
    }

    /// Pure game state machine: tracks active PIDs and applies the 5-second restart grace window.
    internal sealed class GameStateTracker
    {
        readonly HashSet<int> active = [];
        DateTimeOffset? stopPendingSince;
        bool running;

        internal bool IsRunning => running;
        internal bool IsStopPending => stopPendingSince != null;
        internal int ActiveCount => active.Count;
        internal IReadOnlyCollection<int> ActivePids => active;

        internal string Seed(IEnumerable<int> initialPids)
        {
            active.Clear();
            foreach (int pid in initialPids) active.Add(pid);
            stopPendingSince = null;
            running = active.Count > 0;
            return null;
        }

        internal string OnStarted(int pid, DateTimeOffset now)
        {
            active.Add(pid);
            stopPendingSince = null;
            if (running) return null;
            running = true;
            return "game.started";
        }

        internal string OnStopped(int pid, DateTimeOffset now)
        {
            if (!active.Remove(pid)) return null;
            if (active.Count > 0 || !running) return null;
            stopPendingSince = now;
            return null;
        }

        internal string FlushGrace(DateTimeOffset now)
        {
            if (stopPendingSince is not { } since) return null;
            if (active.Count > 0) { stopPendingSince = null; return null; }
            if (now - since < GameRestartGrace) return null;
            stopPendingSince = null;
            if (!running) return null;
            running = false;
            return "game.stopped";
        }
    }

    // MODE-01: report running game to the hardware service for AI mode and renew the 60 s lease every 20 s.
    void SyncAiGame(string gameName)
    {
        long tick = Environment.TickCount64;
        bool changed = !string.Equals(gameName, lastAiGame, StringComparison.OrdinalIgnoreCase);
        bool renew = gameName != null && tick - lastAiLeaseTick >= 20_000;
        if (!changed && !renew) return;
        lastAiGame = gameName;
        lastAiLeaseTick = tick;
        _ = NotifyAiModeAsync(gameName);
    }

    static async Task NotifyAiModeAsync(string gameName)
    {
        try { await Thermals.LaptopClient.AiModeAsync(null, gameName, CancellationToken.None).ConfigureAwait(false); }
        catch { }
    }

    void PollTick()
    {
        lock (sync)
        {
            if (disposed || raise == null) return;
            ScanProcesses(initial: false);
            string graceEvent = gameTracker.FlushGrace(DateTimeOffset.UtcNow);
            if (graceEvent != null) Emit(graceEvent);
        }
    }

    void ScanProcesses(bool initial)
    {
        var live = new Dictionary<int, ProcessSnapshot>();
        int fgPid = gameModeActive ? ForegroundFullScreenPid() : 0;

        foreach (var proc in Process.GetProcesses())
        {
            bool keep = false;
            try
            {
                int pid = proc.Id;
                if (pid <= 4) continue;
                string name = proc.ProcessName;
                string norm = NormalizeName(name);
                string path = wantGames && knownGameNames.Contains(norm) ? TryGetProcessPath(proc) : null;
                var snap = new ProcessSnapshot(pid, name, path, pid == fgPid);
                live[pid] = snap;

                bool isGame = wantGames && IsGame(snap, knownGamePaths, knownGameNames, includedGames, excludedGames);
                bool isProg = wantPrograms && watchedPrograms.Contains(norm);
                if ((isGame || isProg) && !exitedHooks.ContainsKey(pid))
                {
                    keep = TryAttachExit(proc, pid);
                }
            }
            catch (InvalidOperationException) { }
            finally
            {
                if (!keep) proc.Dispose();
            }
        }

        var now = DateTimeOffset.UtcNow;
        if (wantGames)
        {
            var gamePids = live.Values
                .Where(s => IsGame(s, knownGamePaths, knownGameNames, includedGames, excludedGames))
                .Select(s => s.Pid)
                .ToList();
            if (initial)
            {
                gameTracker.Seed(gamePids);
                string firstGame = gamePids.Count > 0 && live.TryGetValue(gamePids[0], out var firstSnap) ? firstSnap.Name : null;
                SyncAiGame(firstGame);
            }
            else
            {
                foreach (int pid in gamePids)
                {
                    string ev = gameTracker.OnStarted(pid, now);
                    if (ev != null) Emit(ev);
                }
                string activeGame = gamePids.Count > 0 && live.TryGetValue(gamePids[0], out var activeSnap) ? activeSnap.Name : null;
                SyncAiGame(activeGame);
                bool anyStopped = false;
                foreach (int pid in gameTracker.ActivePids.Where(id => !live.ContainsKey(id)).ToArray())
                {
                    RemoveHook(pid);
                    gameTracker.OnStopped(pid, now);
                    anyStopped = true;
                }
                if (anyStopped && gameTracker.IsStopPending) ScheduleGraceFlush();
            }
        }

        if (wantPrograms)
        {
            foreach (var s in live.Values)
            {
                string norm = NormalizeName(s.Name);
                if (!watchedPrograms.Contains(norm)) continue;
                if (runningPrograms.TryAdd(s.Pid, norm) && !initial)
                    Emit("program.started", new Dictionary<string, string> { ["program"] = norm });
            }
            foreach (var pair in runningPrograms.Where(kv => !live.ContainsKey(kv.Key)).ToArray())
            {
                runningPrograms.Remove(pair.Key);
                RemoveHook(pair.Key);
                if (!initial)
                    Emit("program.stopped", new Dictionary<string, string> { ["program"] = pair.Value });
            }
        }
    }

    bool TryAttachExit(Process proc, int pid)
    {
        try
        {
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) => OnProcessExited(pid);
            exitedHooks[pid] = proc;
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    void OnProcessExited(int pid)
    {
        lock (sync)
        {
            RemoveHook(pid);
            if (wantGames)
            {
                gameTracker.OnStopped(pid, DateTimeOffset.UtcNow);
                if (gameTracker.IsStopPending) ScheduleGraceFlush();
            }
            if (wantPrograms && runningPrograms.Remove(pid, out string name))
            {
                Emit("program.stopped", new Dictionary<string, string> { ["program"] = name });
            }
        }
    }

    void ScheduleGraceFlush()
    {
        graceTimer?.Dispose();
        graceTimer = new Timer(_ =>
        {
            lock (sync)
            {
                string ev = gameTracker.FlushGrace(DateTimeOffset.UtcNow);
                if (ev != null) Emit(ev);
            }
        }, null, GameRestartGrace + TimeSpan.FromMilliseconds(150), Timeout.InfiniteTimeSpan);
    }

    void RemoveHook(int pid)
    {
        if (exitedHooks.Remove(pid, out var p)) p.Dispose();
    }

    bool AnyWatchedRunning(string[] list)
    {
        if (list == null || list.Length == 0) return false;
        foreach (string item in list)
        {
            string norm = NormalizeName(item);
            if (runningPrograms.Values.Any(v => string.Equals(v, norm, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    void RefreshGameConfigStore()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            if (root == null) return;
            foreach (string subName in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(subName);
                if (sub?.GetValue("MatchedExeFullPath") is not string raw || string.IsNullOrWhiteSpace(raw)) continue;
                string full = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                try { full = Path.GetFullPath(full); }
                catch { }
                paths.Add(full);
                string n = NormalizeName(full);
                if (!string.IsNullOrEmpty(n)) names.Add(n);
            }
        }
        catch { }
        knownGamePaths = paths;
        knownGameNames = names;
    }

    void StartGameConfigStoreWatcher()
    {
        regStop = new CancellationTokenSource();
        var ct = regStop.Token;
        regThread = new Thread(() => WatchRegistry(ct)) { IsBackground = true, Name = "Automation GameConfigStore" };
        regThread.Start();
    }

    void WatchRegistry(CancellationToken ct)
    {
        if (RegOpenKeyEx(HkeyCurrentUser, @"System\GameConfigStore\Children", 0, KeyNotify, out IntPtr key) != 0) return;
        using var ev = new AutoResetEvent(false);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (RegNotifyChangeKeyValue(key, true, RegNotifyChangeName | RegNotifyChangeLastSet, ev.SafeWaitHandle.DangerousGetHandle(), true) != 0)
                    break;
                int hit = WaitHandle.WaitAny([ev, ct.WaitHandle]);
                if (hit != 0) break;
                lock (sync)
                {
                    RefreshGameConfigStore();
                    ScanProcesses(initial: false);
                }
            }
        }
        catch { }
        finally { RegCloseKey(key); }
    }

    void StartGameModeNotifications()
    {
        try
        {
            gameModeCallbackKeepAlive = OnEffectivePowerModeChanged;
            int hr = PowerRegisterForEffectivePowerModeNotifications(2, gameModeCallbackKeepAlive, IntPtr.Zero, out IntPtr handle);
            if (hr == 0) lock (sync) gameModeHandle = handle;
            else LogOnce($"Could not register for Windows Game Mode notifications (code {hr}).");
        }
        catch (Exception ex)
        {
            LogOnce($"Windows Game Mode notifications unavailable: {ex.Message}");
        }
    }

    void OnEffectivePowerModeChanged(int mode, IntPtr context)
    {
        // EffectivePowerModeGameMode == 5 (MaxPerformance is 4).
        bool active = mode == 5;
        lock (sync)
        {
            gameModeActive = active;
            if (active && wantGames && raise != null) ScanProcesses(initial: false);
        }
    }

    static int ForegroundFullScreenPid()
    {
        IntPtr h = GetForegroundWindow();
        if (h == IntPtr.Zero || !GetWindowRect(h, out var wr)) return 0;
        IntPtr mon = MonitorFromWindow(h, MonitorDefaultToNearest);
        if (mon == IntPtr.Zero) return 0;
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(mon, ref mi)) return 0;
        bool covers = wr.Left <= mi.MonitorLeft && wr.Top <= mi.MonitorTop && wr.Right >= mi.MonitorRight && wr.Bottom >= mi.MonitorBottom;
        if (!covers) return 0;
        GetWindowThreadProcessId(h, out uint pid);
        return (int)pid;
    }

    static string TryGetProcessPath(Process proc)
    {
        try
        {
            IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(512);
                int len = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }
        catch { return null; }
    }

    void Emit(string kind, Dictionary<string, string> about = null) => raise?.Invoke(new AutomationSignal(kind, about));

    void LogOnce(string message)
    {
        if (failedLogged) return;
        failedLogged = true;
        Trace.WriteLine(message);
    }

    void Stop()
    {
        Timer pt, gt;
        IntPtr gm;
        CancellationTokenSource rs;
        Thread rt;
        lock (sync)
        {
            pt = pollTimer; pollTimer = null;
            gt = graceTimer; graceTimer = null;
            gm = gameModeHandle; gameModeHandle = IntPtr.Zero;
            rs = regStop; regStop = null;
            rt = regThread; regThread = null;
            raise = null;
            foreach (var p in exitedHooks.Values) p.Dispose();
            exitedHooks.Clear();
            runningPrograms.Clear();
        }
        pt?.Dispose();
        gt?.Dispose();
        if (gm != IntPtr.Zero) PowerUnregisterFromEffectivePowerModeNotifications(gm);
        rs?.Cancel();
        if (rt != null && rt != Thread.CurrentThread) rt.Join(1500);
        rs?.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }

    static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));
    const int KeyNotify = 0x0010, RegNotifyChangeName = 1, RegNotifyChangeLastSet = 4;
    const uint ProcessQueryLimitedInformation = 0x1000, MonitorDefaultToNearest = 2;

    delegate void EffectivePowerModeCallback(int mode, IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size, MonitorLeft, MonitorTop, MonitorRight, MonitorBottom, WorkLeft, WorkTop, WorkRight, WorkBottom; public uint Flags; }

    [DllImport("powrprof.dll")] static extern int PowerRegisterForEffectivePowerModeNotifications(uint version, EffectivePowerModeCallback callback, IntPtr context, out IntPtr handle);
    [DllImport("powrprof.dll")] static extern int PowerUnregisterFromEffectivePowerModeNotifications(IntPtr handle);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegOpenKeyEx(IntPtr hKey, string subKey, int options, int sam, out IntPtr result);
    [DllImport("advapi32.dll")] static extern int RegNotifyChangeKeyValue(IntPtr hKey, bool watchSubtree, int filter, IntPtr hEvent, bool async);
    [DllImport("advapi32.dll")] static extern int RegCloseKey(IntPtr hKey);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
