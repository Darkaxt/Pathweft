using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace FileExplorer;

// Only Setup's persistent application/helper launches use the desktop context.
// Ordinary file Open remains Windows ShellExecute, with the user's associations.
static class DesktopLaunch
{
    const string Prefix="Pathweft-Setup-";
    static readonly TimeSpan ResultChannelStart=TimeSpan.FromMinutes(2);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    delegate int Launch([MarshalAs(UnmanagedType.LPWStr)]string file,[MarshalAs(UnmanagedType.LPWStr)]string arguments,[MarshalAs(UnmanagedType.LPWStr)]string directory,int show);
    /// UPDATE-06: Pathweft's own copy, or the integration module's (the same file) where an update that stopped half way took it.
    internal static IntPtr LoadShellLibrary()=>NativeLibrary.Load(ShellLibraryIn(AppContext.BaseDirectory));
    internal static string ShellLibraryIn(string folder)
    {
        string own=Path.Combine(folder,"PathweftShell-x64.dll"),module=Path.Combine(folder,"services","integration","PathweftShell-x64.dll");
        return !File.Exists(own)&&File.Exists(module)?module:own;
    }
    internal static void Start(string arguments,int show=1)
    {
        var library=LoadShellLibrary();
        try{Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<Launch>(NativeLibrary.GetExport(library,"PathweftLaunchDesktop"))(Environment.ProcessPath,arguments,AppContext.BaseDirectory,show));}
        finally{NativeLibrary.Free(library);}
    }
    internal static int FromSetup(bool resume,bool setDefault=false,bool fullUpdate=false)
    {
        // LIGHT-03: a light update that found changed files reopens Pathweft to install the full one.
        if(!resume&&!setDefault){Start(fullUpdate?"--front --full-update":"--front");return 0;}
        // Setup must receive the real resume result, not just COM acceptance.
        string name=Prefix+Guid.NewGuid().ToString("N");
        // The desktop child runs at medium integrity. It owns the pipe so the
        // elevated Setup client can read its result without a high-integrity
        // pipe rejecting the child's write.
        // CurrentUserOnly compares the token owner, which becomes Administrators
        // after UAC even when the desktop child belongs to the same signed-in user.
        using var client=new NamedPipeClientStream(".",name,PipeDirection.In);
        string arguments=(setDefault?"--set-default":"--resume-agent")+" --desktop-result="+name;
#if DEBUG
        if(resume&&Environment.GetEnvironmentVariable("PATHWEFT_DESKTOP_TEST_PROFILE") is {Length:>0} profile)
        {
            if(!Path.GetFullPath(profile).StartsWith(@"D:\Temp\pathweft-s8-delivery\appearance-",StringComparison.OrdinalIgnoreCase)||profile.Contains('"'))throw new ArgumentException("Owned desktop fixture required.");
            arguments+=" \"--desktop-test-profile="+profile+"\"";
        }
#endif
        Start(arguments,0);
        // The child opens its result channel right after starting; one that
        // exits first must not leave Setup waiting forever. The result itself
        // stays untimed: a child that dies later breaks the connected pipe.
        try{client.Connect(ResultChannelStart);}
        catch(TimeoutException){throw new IOException("Pathweft did not start its desktop result channel.");}
        // The channel's process must run as this user. Its token owner is not enough: with UAC turned
        // off (Windows Sandbox, some managed PCs) every process's owner is Administrators.
        using(var identity=WindowsIdentity.GetCurrent())
        {
            if(!AdministratorSession.ServerPid(client,out uint pid)||!identity.User.Equals(ProcessUser(pid)))
                throw new UnauthorizedAccessException("Desktop result channel belongs to another user.");
        }
        using var reader=new StreamReader(client);
        return int.TryParse(reader.ReadLine(),out var result)?result:1;
    }
    static SecurityIdentifier ProcessUser(uint pid)
    {
        try
        {
            using var process=System.Diagnostics.Process.GetProcessById((int)pid);
            if(!OpenProcessToken(process.Handle,0x0008,out var token))return null; // TOKEN_QUERY
            try{using var user=new WindowsIdentity(token);return user.User;}
            finally{CloseHandle(token);}
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return null;}
    }
    [DllImport("advapi32.dll",SetLastError=true)]static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    internal static int RunAndReport(string name,Func<int> run)
    {
        if(!name.StartsWith(Prefix,StringComparison.Ordinal)||!Guid.TryParseExact(name[Prefix.Length..],"N",out _))throw new ArgumentException("Invalid Setup result channel.");
        using var server=new NamedPipeServerStream(name,PipeDirection.Out,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
        // Setup connects right after launching this child; if it is gone, exit
        // instead of waiting forever. Disposing the server ends the pending wait.
        if(!server.WaitForConnectionAsync().Wait(ResultChannelStart))return 1;
        int result=1;
        try{result=run();return result;}
        finally
        {
            try{using var writer=new StreamWriter(server){AutoFlush=true};writer.WriteLine(result);}
            catch(IOException){/* Setup closed its result channel; it already reports failure. */}
        }
    }
}
