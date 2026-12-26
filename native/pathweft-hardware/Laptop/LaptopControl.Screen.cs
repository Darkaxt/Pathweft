// LN-14 (docs/LENOVO.md): the per-key keyboard shows the screen's colours. ScreenColours calls these on pipe threads.
using System.Diagnostics;

namespace Pathweft.Hardware.Laptop;

internal sealed partial class LaptopControl : IScreenLights
{
    private static readonly TimeSpan ScreenRefreshEvery = TimeSpan.FromSeconds(2);
    private readonly object screenSync = new();
    private (int Columns, int Rows)? screenWanted;
    private bool screenBoost;
    private long screenWantedAt;
    private int screenRefreshing, frameQueued;
    private (int Columns, int Rows, byte[] Colours)? pendingFrame;
    // Set by the control thread only.
    private volatile bool screenRunning, screenSending;
    private int screenProfile;

    private string ScreenState
    {
        get
        {
            if (screenRunning) return "running";
            lock (screenSync) return screenWanted != null ? "waiting" : "off";
        }
    }

    public bool IsKeyboard => true;

    /// AMB-22: colours are shown, on their way, or being ended.
    public bool ScreenHeld { get { lock (screenSync) return screenRunning || screenSending || pendingFrame != null; } }

    public (int Columns, int Rows)? ScreenWanted
    {
        get
        {
            if (host == null || stopped) return null;
            (int Columns, int Rows)? cached;
            bool stale;
            lock (screenSync)
            {
                cached = screenWanted;
                stale = screenWantedAt == 0 || Stopwatch.GetElapsedTime(screenWantedAt) >= ScreenRefreshEvery;
            }
            if (stale && Interlocked.CompareExchange(ref screenRefreshing, 1, 0) == 0)
                TryAdd(RefreshScreenWanted);
            return cached;
        }
    }

    public bool ScreenBoost
    {
        get
        {
            if (host == null || stopped) return false;
            lock (screenSync) return screenWanted != null && screenBoost;
        }
    }

    public void ScreenFrame(int columns, int rows, byte[] colours)
    {
        if (host == null || stopped) return;
        lock (screenSync) pendingFrame = (columns, rows, colours);
        if (Interlocked.CompareExchange(ref frameQueued, 1, 0) == 0)
            TryAdd(SendPendingFrame);
    }

    public void ScreenEnded()
    {
        lock (screenSync) pendingFrame = null;
        if (host != null && !stopped) TryAdd(() => StopScreenIfRunning());
    }

    private void RefreshScreenWanted()
    {
        try { RefreshScreenWantedNow(); }
        finally { Interlocked.Exchange(ref screenRefreshing, 0); }
    }

    private void RefreshScreenWantedNow()
    {
        (int Columns, int Rows)? wanted = null;
        bool boost = false;
        try
        {
            Detect();
            if (has != null && keyboard?.Kind == "keys" && Holder() == null)
            {
                int profile = keyboard.ActiveProfile();
                if (screenRunning && profile != screenProfile) StopScreenIfRunning(profile);
                var (effects, _) = keyboard.ReadProfile(profile);
                if (effects.FirstOrDefault(e => e.Type == "screen") is { } screen)
                {
                    var m = keyboard.Map();
                    if (m.Columns > 0 && m.Rows > 0)
                    {
                        wanted = (m.Columns, m.Rows);
                        boost = screen.Boost;
                        screenProfile = profile;
                    }
                }
                else StopScreenIfRunning(profile);
            }
            else StopScreenIfRunning();
        }
        catch (Exception ex) when (LenovoIo.Failed(ex) || ex is LaptopException) { StopScreenIfRunning(); }
        lock (screenSync)
        {
            screenWanted = wanted;
            screenBoost = boost;
            screenWantedAt = Stopwatch.GetTimestamp();
        }
    }

    private void SendPendingFrame()
    {
        (int Columns, int Rows, byte[] Colours)? frame;
        lock (screenSync)
        {
            frame = pendingFrame;
            pendingFrame = null;
            Interlocked.Exchange(ref frameQueued, 0);
            screenSending = frame != null;
        }
        if (frame is not { } f || stopped) { screenSending = false; return; }
        try
        {
            Detect();
            if (has == null || keyboard?.Kind != "keys") { StopScreenIfRunning(); return; }
            if (Holder() != null) { lock (screenSync) screenWanted = null; StopScreenIfRunning(); return; }
            lock (screenSync) if (screenWanted == null) return;
            if (!screenRunning)
            {
                int profile = keyboard.ActiveProfile();
                keyboard.ScreenStart(profile);
                screenRunning = true;
                screenProfile = profile;
            }
            keyboard.ScreenBitmap(f.Columns, f.Rows, f.Colours);
        }
        catch (Exception ex) when (LenovoIo.Failed(ex) || ex is LaptopException)
        {
            screenRunning = false;
            lock (screenSync) screenWanted = null;
        }
        finally { screenSending = false; }
    }

    private void StopScreenIfRunning(int? profile = null)
    {
        if (!screenRunning) return;
        try
        {
            if (keyboard?.Kind == "keys") keyboard.ScreenStop(profile ?? keyboard.ActiveProfile());
        }
        catch (Exception ex) when (LenovoIo.Failed(ex) || ex is LaptopException) { }
        finally { screenRunning = false; }
    }
}
