using System.Runtime.InteropServices;

namespace FileExplorer;

/// Window placement and DPI reads shared by the hidden trial presentation and the debug verifications.
internal static class WindowNative
{
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
