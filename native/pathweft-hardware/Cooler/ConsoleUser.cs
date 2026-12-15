// THERM-14: runs a call as the user signed in at the console, for devices whose DACL refuses LocalSystem
// (THRM's Flydigi compatibility setting). Only opening happens under the user's token; the handle then stays the service's.
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware.Cooler;

internal static class ConsoleUser
{
    /// Returns default when nobody is signed in at the console or the service cannot take that user's token.
    public static T Run<T>(Func<T> call)
    {
        uint session = WTSGetActiveConsoleSessionId();
        if (session == 0xFFFFFFFF || !WTSQueryUserToken(session, out IntPtr primary)) return default;
        try
        {
            if (!DuplicateTokenEx(primary, TokenQuery | TokenImpersonate | TokenDuplicate, IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out IntPtr impersonation))
                return default;
            using var token = new SafeAccessTokenHandle(impersonation);
            return WindowsIdentity.RunImpersonated(token, call);
        }
        finally { CloseHandle(primary); }
    }

    private const uint TokenDuplicate = 0x0002, TokenImpersonate = 0x0004, TokenQuery = 0x0008;
    private const int SecurityImpersonation = 2, TokenImpersonation = 2;

    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr existing, uint access, IntPtr attributes, int level, int type, out IntPtr token);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
