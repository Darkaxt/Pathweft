// QUICK-01: optional global hotkey for the quick controls panel (off by default, set in Settings -> Thermals).
// Follows CoolerHotkeys.cs; never registers a real hotkey during verification.
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FileExplorer.Thermals;

internal sealed class QuickControlsHotkeys : NativeWindow, IDisposable
{
    const int HotkeyId = 101;
    const uint NoRepeat = 0x4000;

    internal static QuickControlsHotkeys Current { get; private set; }
    internal static void Start() { if (Current == null) { Current = new QuickControlsHotkeys(); Current.Begin(); } }
    internal static void Stop() { Current?.Dispose(); Current = null; }

    // Verification hook: intercepts registration so tests never register a real global hotkey.
    internal Func<uint, uint, bool> RegisterForVerification;
    internal Action ToggleForVerification;
    internal bool IsRegistered => registered;

    ThermalsSettingsWatcher watcher;
    bool registered;
    bool disposed;

    internal QuickControlsHotkeys() { }

    void Begin()
    {
        CreateHandle(new CreateParams { Caption = "Pathweft quick controls hotkey", Parent = new IntPtr(-3) }); // HWND_MESSAGE
        watcher = new ThermalsSettingsWatcher(Bind);
        Bind();
    }

    internal void Bind()
    {
        if (disposed) return;
        if (registered)
        {
            if (RegisterForVerification == null && Handle != IntPtr.Zero) UnregisterHotKey(Handle, HotkeyId);
            registered = false;
        }
        var layout = QuickControlsConfig.Read();
        if (!layout.HotkeyEnabled) return;
        if (CoolerHotkeys.Parse(layout.Hotkey) is not { } key) return;
        if (RegisterForVerification != null)
        {
            registered = RegisterForVerification(key.Modifiers | NoRepeat, key.Key);
            return;
        }
        if (Handle != IntPtr.Zero)
            registered = RegisterHotKey(Handle, HotkeyId, key.Modifiers | NoRepeat, key.Key);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && (int)m.WParam == HotkeyId)
        {
            if (ToggleForVerification != null) ToggleForVerification();
            else if (ThermalsHost.Current is { } host) QuickControlsWindow.Toggle(host);
        }
        base.WndProc(ref m);
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        watcher?.Dispose();
        if (registered && RegisterForVerification == null && Handle != IntPtr.Zero) UnregisterHotKey(Handle, HotkeyId);
        registered = false;
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
