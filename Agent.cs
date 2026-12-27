using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text.Json;
using System.Security.Principal;
using Microsoft.Win32;

namespace FileExplorer;

// Optional, windowless helper for Win+E and Pathweft's Start menu (StartMenu/StartMenuHost.cs).
// Folder requests use Shell verbs; explicit Explorer launches, virtual locations and Open/Save dialogs stay native.
public static class Agent
{
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run",RunValue="Pathweft Agent";
    public const string StateKey=@"Software\Darkaxt\Pathweft";
    static string Scope=>WindowsIdentity.GetCurrent().User.Value+TrialSuffix;
    /// Another process of this user and profile asks the helper for something (Overlay/OsdHost.cs).
    internal static string RequestEventName(string request)=>"Local\\Pathweft-"+request+"-"+Scope;
    static string StopEventName=>"Local\\Pathweft-AgentStop-"+Scope;
    static string ReadyEventName=>"Local\\Pathweft-AgentReady-"+Scope;
    static string MutexName=>"Local\\Pathweft-Agent-"+Scope;
    static string OwnerPath=>Path.Combine(Settings.Dir,"agent-owner.json");
    static string TrialSuffix=>Trial?"-"+System.IO.Hashing.XxHash32.HashToUInt32(System.Text.Encoding.UTF8.GetBytes(Settings.Profile)).ToString("x8"):"";
    static bool Trial
    {
        get
        {
#if DEBUG
            return Settings.Profile?.StartsWith(@"D:\Temp\pathweft-s8-delivery\trial-",StringComparison.OrdinalIgnoreCase)==true && Environment.GetEnvironmentVariable("PATHWEFT_S8_AGENT_TRIAL")=="1";
#else
            return false;
#endif
        }
    }
    static string StartupKey=>Trial?@"Software\Darkaxt\Pathweft\S8Verification\Agent"+TrialSuffix:RunKey;
    sealed record Owner(int Pid,long Started,string Exe);
    static string Command(string exe)=>$"\"{exe}\" --agent";
    static Mutex single;
    static EventWaitHandle stop;
    static EventWaitHandle ready;
    static RegisteredWaitHandle waiting;
    static IntPtr hook;
    static LowLevelKeyboardProc callback;
    static Thread hookThread;
    static uint hookThreadId;
    static readonly object hookSync = new();
    static bool swallowUp;

    static Process OwnedProcess()
    {
        if(!File.Exists(OwnerPath))return null;
        Owner owner;
        try{owner=JsonSerializer.Deserialize<Owner>(File.ReadAllText(OwnerPath));}
        catch(JsonException ex){throw new InvalidDataException("The Win+E owner record is invalid.",ex);}
        Process process;
        try{process=Process.GetProcessById(owner.Pid);}
        catch(ArgumentException){return null;}
        try
        {
            // Retain the native process handle before requesting shutdown. A
            // GetProcessById wrapper cannot recover an exit code after the PID
            // has disappeared unless it already owns that handle.
            _=process.Handle;
            if(process.HasExited||process.StartTime.ToUniversalTime().Ticks!=owner.Started){process.Dispose();return null;}
            if(!string.Equals(process.MainModule.FileName,owner.Exe,StringComparison.OrdinalIgnoreCase)||!string.Equals(owner.Exe,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A different Pathweft copy owns the Pathweft helper.");
            return process;
        }
        catch{process.Dispose();throw;}
    }
    internal static bool IsReady
    {
        get
        {
            using var process=OwnedProcess();
            if(process==null||!EventWaitHandle.TryOpenExisting(ReadyEventName,out var signal))return false;
            using(signal)return signal.WaitOne(0)&&!process.HasExited;
        }
    }
    /// Whether the helper has anything to do: Win+E, the Start menu, the taskbar thermals readout or its alerts.
    internal static bool IsRunningHere => stop != null;
    internal static bool Wanted=>Settings.TakeWinE||Settings.OwnStartMenu||Thermals.ThermalsSettings.Read() is {Readout:true} or {Alerts:true} or {CoolerHotkeys:true} or {Rtss:true} or {Hwinfo:true} or {CoolerAccent:true} or {FnHold.Length:>0} or {LightScreen:true} or {KeepAwake:true} or {SyncBrightness:true} or {GameBalance:true} or {Ambient:true}||Overlay.OsdSettings.Read().Enabled||Automations.AutomationHost.Wanted||Thermals.SpecialKeyStore.Read().On||Macros.MacroStore.Read().On||Notices.NoticeSettings.Read().On||Tuning.ModePlansHost.Wanted||Tuning.GraphicsTuneHost.Wanted;
    /// THERM-06: the readout menu's "Start with Windows" is the helper's own sign-in entry (no UAC prompt).
    internal static bool StartsWithWindows=>OwnsStartup;
    internal static void SetStartsWithWindows(bool on)
    {
        if(Settings.Profile!=null&&!Trial)throw new InvalidOperationException("A test profile cannot change the Pathweft helper.");
        using var run=Registry.CurrentUser.CreateSubKey(StartupKey);
        var current=run.GetValue(RunValue) as string;
        if(current!=null&&current!=Command(Environment.ProcessPath))throw new InvalidOperationException("Another Pathweft copy owns the Pathweft helper.");
        if(on)run.SetValue(RunValue,Command(Environment.ProcessPath));else run.DeleteValue(RunValue,false);
    }
    /// The running helper after its thermals were turned off from its own menu: with nothing else to do it removes its
    /// sign-in entry and ends (Pathweft's window restarts it when a setting needs it again).
    internal static void RetireIfUnwanted()
    {
        if(stop==null||Wanted)return;
        try{if(OwnsStartup){using var run=Registry.CurrentUser.OpenSubKey(StartupKey,true);run?.DeleteValue(RunValue,false);}}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){Log("sign-in entry not removed: "+ex.GetType().Name);}
        stop.Set();
    }
    public static Task EnableAsync(string exe)=>Task.Run(()=>Enable(exe));
    internal static Task StartWithoutChangingSignInAsync(string exe)=>Task.Run(()=>Enable(exe, registerAtSignIn:false));
    /// After either setting changes: a running helper restarts with the new settings, or stops when neither is on.
    public static Task ApplyAsync(string exe)=>Task.Run(()=>
    {
        if(!Wanted){Disable();return;}
        if(Settings.Profile!=null&&!Trial)throw new InvalidOperationException("A test profile cannot register the Pathweft helper.");
        StopOwned();Enable(exe);
    });
    static void Enable(string exe, bool registerAtSignIn=true)
    {
        if(Settings.Profile!=null&&!Trial)throw new InvalidOperationException("A test profile cannot start the Pathweft helper.");
        using var run=registerAtSignIn?Registry.CurrentUser.CreateSubKey(StartupKey):Registry.CurrentUser.OpenSubKey(StartupKey);
        var previous=run?.GetValue(RunValue) as string;
        if(previous!=null && previous!=Command(exe))
            throw new InvalidOperationException("Another Pathweft copy owns the Pathweft helper (Win+E and the Start menu). Turn them off in that copy first.");
        bool added=previous==null;
        Process launched=null;
        try
        {
            // Establish actual hook readiness before creating a sign-in entry.
            if(!IsReady)
            {
                using var signal=new EventWaitHandle(false,EventResetMode.ManualReset,ReadyEventName);
                var launch=new ProcessStartInfo(exe,"--agent")
                {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(exe)};
                // Do not bind a continuing sign-in helper to a build/test's
                // disposable TEMP. Normal startup inherits the user's runtime.
                if(!Trial)
                    foreach(var name in new[]{"TEMP","TMP"})
                    {
                        var value=Environment.GetEnvironmentVariable(name,EnvironmentVariableTarget.User)??Environment.GetEnvironmentVariable(name,EnvironmentVariableTarget.Machine);
                        if(value!=null)launch.Environment[name]=Environment.ExpandEnvironmentVariables(value);else launch.Environment.Remove(name);
                    }
                Automations.AutomationHost.MarkSession(); // started by Pathweft, not by a sign-in (AUTO-02)
                var process=launched=Process.Start(launch)??throw new IOException("The Pathweft helper did not start.");
                IntPtr[] handles={signal.SafeWaitHandle.DangerousGetHandle(),process.Handle};
                uint result=WaitForMultipleObjects(2,handles,false,uint.MaxValue);
                if(result==uint.MaxValue)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if(result!=0||!IsReady)
                {
                    process.WaitForExit();
                    throw new IOException($"The Pathweft helper exited before its hooks were ready (exit {process.ExitCode}).");
                }
            }
            if(registerAtSignIn)run.SetValue(RunValue,Command(exe));
        }
        catch
        {
            if(launched!=null&&!launched.HasExited&&EventWaitHandle.TryOpenExisting(StopEventName,out var signal))
            {using(signal)signal.Set();launched.WaitForExit();}
            if(registerAtSignIn && added && run.GetValue(RunValue) as string==Command(exe))run.DeleteValue(RunValue,false);
            throw;
        }
        finally{launched?.Dispose();}
    }

    public static Task DisableAsync()=>Task.Run(Disable);
    internal static bool OwnsStartup
    {
        get{using var key=Registry.CurrentUser.OpenSubKey(StartupKey);return key?.GetValue(RunValue) as string==Command(Environment.ProcessPath);}
    }
    internal static void StopForUpdate()
    {
        Ambient.AmbientEngine.RefuseElsewhere(); // before anything of this session ends
        if(OwnsStartup)StopOwned();
        Ambient.AmbientEngine.End();
        Ambient.AmbientEngine.RefuseElsewhere(); // one may have begun meanwhile
    }
    static void StopOwned()
    {
        using var process=OwnedProcess();
        if(process==null)return;
        if(!EventWaitHandle.TryOpenExisting(StopEventName,out var signal))throw new IOException("The Pathweft helper has no shutdown signal.");
        using(signal)signal.Set();
        process.WaitForExit();
        if(process.ExitCode!=0)throw new IOException($"The Pathweft helper stopped with exit {process.ExitCode}.");
    }
    public static void Disable()
    {
        if(Settings.Profile!=null&&!Trial)throw new InvalidOperationException("A test profile cannot change the Pathweft helper.");
        using var run=Registry.CurrentUser.OpenSubKey(StartupKey,true);
        var current=run?.GetValue(RunValue) as string;
        if(current!=null && current!=Command(Environment.ProcessPath))
            throw new InvalidOperationException("Another Pathweft copy owns the Pathweft helper; its settings were left unchanged.");
        StopOwned();
        Ambient.AmbientEngine.End(); // AMB-10: after the helper, which would start it again
        run?.DeleteValue(RunValue,false);
    }

    /// KEY-02, KEY-04: installs the low-level keyboard hook on its own message-loop thread if not yet installed.
    internal static bool EnsureKeyboardHook(bool withStartMenuMouse = false)
    {
        lock(hookSync)
        {
            if(hookThread!=null)return hook!=IntPtr.Zero;
            bool mouse=false;
            using var installed=new ManualResetEventSlim();
            hookThread=new Thread(()=>
            {
                hookThreadId=GetCurrentThreadId();
                callback=Hook;
                hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
                if(hook!=IntPtr.Zero&&withStartMenuMouse)mouse=StartMenu.StartMenuHost.HookMouse();
                installed.Set();
                if(hook==IntPtr.Zero)return;
                while(GetMessage(out _,IntPtr.Zero,0,0)>0){ } // the hooks are called from inside this wait
                StartMenu.StartMenuHost.UnhookMouse();UnhookWindowsHookEx(hook);
            }){IsBackground=true,Name="Pathweft hooks"};
            hookThread.Start();
            installed.Wait();
            if(hook==IntPtr.Zero)hookThread=null; // tried again when it is next needed
            if(withStartMenuMouse&&!mouse)Log("start menu: mouse hook unavailable, Win and Ctrl+Esc only");
            return hook!=IntPtr.Zero;
        }
    }

    public static int Run(System.Windows.Application app)
    {
        Settings.Load();
        if(Settings.Profile!=null&&!Trial || !Wanted)return 0;
        single=new Mutex(true,MutexName,out bool first);
        if(!first){single.Dispose();single=null;return 0;}
        stop=new EventWaitHandle(false,EventResetMode.AutoReset,StopEventName);
        ready=new EventWaitHandle(false,EventResetMode.ManualReset,ReadyEventName);
        var thermals=Thermals.ThermalsSettings.Read();
        bool startMenu=Settings.OwnStartMenu,keys=Settings.TakeWinE||startMenu||thermals.FnHold.Length>0||Macros.MacroStore.Read().On||Notices.NoticeSettings.Read().On;
        Thermals.LaptopFnHold.Use(thermals.FnHold);
        Thermals.LightScreen.Use(thermals.LightScreen); // LN-14
        Ambient.AmbientEngine.Use(thermals.Ambient); // AMB-10
        GraphicsCards.KeepAwakeHost.Use(thermals); // GPU-03
        Tuning.ModePlansHost.Use(Tuning.ModePlansHost.Wanted); // TUNE-02
        var planWatcher = new Thermals.ThermalsSettingsWatcher(() => Tuning.ModePlansHost.Use(Tuning.ModePlansHost.Wanted), "power-plans.json");
        Tuning.GraphicsTuneHost.Start(); // TUNE-04: idle until something is asked or kept
        Thermals.GameBalance.Use(thermals.GameBalance); // MODE-01
        Automations.BrightnessSync.Use(thermals.SyncBrightness); // MODE-04
        if(startMenu)
        {
            // the menu follows Pathweft's colours (the whole palette, as the main window has it, and its changes);
            // its window is made now so the first press only shows it
            Appearance.Initialize();
            StartMenu.StartMenuHost.Start();
        }
        // CORE-40: the low-level hooks live on a thread of their own that does nothing but answer them.
        if(keys&&!EnsureKeyboardHook(startMenu)){StartMenu.StartMenuHost.Stop();ready.Dispose();stop.Dispose();single.ReleaseMutex();single.Dispose();return 1;}
        // THERM-05: the taskbar readout, its alerts and the stability notices (Thermals/ThermalsHost.cs), on this UI thread.
        if(thermals.Readout||thermals.Alerts||thermals.Rtss||thermals.Hwinfo||thermals.CoolerAccent||thermals.Ambient){if(!startMenu)Appearance.Initialize();Thermals.ThermalsHost.Start();}
        var accentWatcher = new Thermals.ThermalsSettingsWatcher(() =>
        {
            if (Thermals.ThermalsHost.Current == null && Thermals.ThermalsSettings.Read() is { CoolerAccent: true } or { Ambient: true })
            {
                if (!startMenu) Appearance.Initialize();
                Thermals.ThermalsHost.Start();
            }
            var latest = Thermals.ThermalsSettings.Read();
            Thermals.LaptopFnHold.Use(latest.FnHold); // LN-13
            Thermals.LightScreen.Use(latest.LightScreen);
            Ambient.AmbientEngine.Use(latest.Ambient);
            GraphicsCards.KeepAwakeHost.Use(latest); // GPU-03
            Thermals.GameBalance.Use(latest.GameBalance);
            Automations.BrightnessSync.Use(latest.SyncBrightness);
        });
        var lightsWatcher = new Thermals.ThermalsSettingsWatcher(() => Ambient.AmbientEngine.Use(Thermals.ThermalsSettings.Read().Ambient), Ambient.AmbientEnd.FileName); // AMB-53
        // THERM-43: the cooler's hotkeys, on this UI thread too.
        if(thermals.CoolerHotkeys)Thermals.CoolerHotkeys.Start();
        Overlay.OsdHost.Start(); // OSD-01: idle until enabled or shown by automation
        Automations.AutomationHost.Start(); // AUTO-04
        Thermals.SpecialKeys.Start(); // KEY-01
        Macros.MacroPlayer.Start(); // KEY-02
        Macros.MacroRequests.Start();
        Notices.ScreenNotice.Start(); // KEY-04
        var soundMuteWatch = Automations.AutomationSound.WatchMuteChanges((key, muted) => // KEY-03, KEY-04
        {
            _ = Thermals.LaptopClient.SetKeyLightAsync(key, muted);
            if (key == "microphone") Notices.ScreenNotice.Show("microphone", "Microphone", muted ? "Muted" : "Unmuted");
        });
        Thermals.QuickControlsHotkeys.Start(); // QUICK-01: registers its shortcut only while it is on in Settings
        waiting=ThreadPool.RegisterWaitForSingleObject(stop,(_,_)=>app.Dispatcher.BeginInvoke(()=>app.Shutdown()),null,-1,true);
        app.ShutdownMode=System.Windows.ShutdownMode.OnExplicitShutdown;
        app.Exit+=(_,_)=>
        {
            ready.Reset();
            // KEY-02: release any held macro keys before unhooking the keyboard hook.
            Macros.MacroRequests.Stop();
            Macros.MacroPlayer.Stop();
            if(hookThread!=null){PostThreadMessage(hookThreadId,0x12,IntPtr.Zero,IntPtr.Zero);hookThread.Join(2000);} // WM_QUIT: unhooked on their thread
            accentWatcher.Dispose();
            lightsWatcher.Dispose();
            planWatcher.Dispose();
            Tuning.ModePlansHost.Use(false);
            Tuning.GraphicsTuneHost.Stop(); // a trial goes back
            soundMuteWatch.Dispose();
            Notices.ScreenNotice.Stop();
            Thermals.SpecialKeys.Stop();
            Automations.AutomationHost.Stop();
            Thermals.LaptopFnHold.Use("");
            Thermals.LightScreen.Use(false);
            Ambient.AmbientEngine.Leave();
            GraphicsCards.KeepAwakeHost.Stop();
            Thermals.GameBalance.Use(false);
            Automations.BrightnessSync.Use(false);
            Thermals.ThermalsHost.Stop();Overlay.OsdHost.Stop();Thermals.CoolerHotkeys.Stop();Thermals.QuickControlsHotkeys.Stop();StartMenu.StartMenuHost.Stop();waiting.Unregister(null);stop.Dispose();ready.Dispose();
            File.Delete(OwnerPath);
            single.ReleaseMutex();single.Dispose();Log("stopped");
        };
        Directory.CreateDirectory(Settings.Dir);
        using(var self=Process.GetCurrentProcess())Settings.WriteAllLines(OwnerPath,new[]{JsonSerializer.Serialize(new Owner(self.Id,self.StartTime.ToUniversalTime().Ticks,Environment.ProcessPath))});
        Log("started");ready.Set();
        return -1; // ownership lasts until app.Exit, not until this method returns
    }

    internal static bool Matches(bool windows,bool control,bool alt,bool shift)=>windows&&!control&&!alt&&!shift;
    static IntPtr Hook(int code,IntPtr message,IntPtr data)
    {
        if(code>=0)
        {
            bool down=message==(IntPtr)0x100||message==(IntPtr)0x104,up=message==(IntPtr)0x101||message==(IntPtr)0x105;
            if(down||up)
            {
                int vk=Marshal.ReadInt32(data),flags=Marshal.ReadInt32(data,8);
                if(Thermals.LaptopFnHold.Current is { } fnHold)fnHold.OnKey(vk,down);
                if(Macros.MacroPlayer.OnHookKey(vk,flags,down))return (IntPtr)1;
                Notices.ScreenNotice.OnLockKey(vk,down);
            }
        }
        if(code>=0&&Settings.OwnStartMenu)
        {
            bool pressed=message==(IntPtr)0x100||message==(IntPtr)0x104,released=message==(IntPtr)0x101||message==(IntPtr)0x105;
            if(StartMenu.StartMenuHost.Keyboard(Marshal.ReadInt32(data),pressed,released,Marshal.ReadIntPtr(data,16)))return (IntPtr)1;
        }
        if(code>=0 && Settings.TakeWinE && Marshal.ReadInt32(data)==0x45)
        {
            bool down=message==(IntPtr)0x100||message==(IntPtr)0x104;
            if(down && Matches(Held(0x5b)||Held(0x5c),Held(0x11),Held(0x12),Held(0x10)))
            {
                if(!swallowUp)
                {
                    swallowUp=true;TapUnassigned();AllowSetForegroundWindow(-1);
                    ThreadPool.QueueUserWorkItem(_=>
                    {
                        if(Program.Running&&Program.HandOff(""))return;
                        try{using var p=Process.Start(new ProcessStartInfo(Environment.ProcessPath,"--front"){UseShellExecute=false});}
                        catch(System.ComponentModel.Win32Exception ex){Log("launch failed: "+ex.NativeErrorCode);}
                    });
                }
                return (IntPtr)1;
            }
            if(!down&&swallowUp){swallowUp=false;return (IntPtr)1;}
        }
        return CallNextHookEx(hook,code,message,data);
    }
    static bool Held(int key)=>(GetAsyncKeyState(key)&0x8000)!=0;
    static void TapUnassigned()
    {
        var input=new INPUT[2];input[0].type=input[1].type=1;
        input[0].key=input[1].key=0xe8;input[1].flags=2;
        SendInput(2,input,Marshal.SizeOf<INPUT>());
    }
    internal static void Log(string state)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);var path=Path.Combine(Settings.Dir,"agent.log");
            if(File.Exists(path)&&new FileInfo(path).Length>65536)File.WriteAllText(path,"");
            File.AppendAllText(path,$"{DateTime.UtcNow:O} pid={Environment.ProcessId} {state}\n");
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ }
    }
    [StructLayout(LayoutKind.Explicit,Size=40)]struct INPUT
    {
        [FieldOffset(0)]public uint type;[FieldOffset(8)]public ushort key;
        [FieldOffset(12)]public uint flags;
    }
    delegate IntPtr LowLevelKeyboardProc(int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll",SetLastError=true)]static extern IntPtr SetWindowsHookEx(int id,LowLevelKeyboardProc fn,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")]static extern uint SendInput(uint count,INPUT[] input,int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string name);
    [StructLayout(LayoutKind.Sequential)]struct MSG{public IntPtr hwnd;public uint message;public IntPtr wParam,lParam;public uint time;public int x,y;}
    [DllImport("user32.dll")]static extern int GetMessage(out MSG msg,IntPtr hwnd,uint min,uint max);
    [DllImport("user32.dll")]static extern bool PostThreadMessage(uint thread,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll",SetLastError=true)]static extern uint WaitForMultipleObjects(uint count,IntPtr[] handles,bool all,uint milliseconds);
}
