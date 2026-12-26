// HOST-14 (docs/DOWNLOADS-HOSTS.md): Cloudflare's check runs out of sight first, because most of the time it asks nothing of the user.
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FileExplorer.Preview;

/// One check at a time for the whole program, whatever view is open. What needs a click, fails or takes too long goes to the user. Window thread only.
internal static class CaptchaQuiet
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    static readonly HashSet<string> forUser = new(StringComparer.Ordinal), answered = new(StringComparer.Ordinal);
    static CaptchaAsk current;
    static IDisposable run;
    static object runIdentity;
    static readonly HashSet<Window> owners = [];
    static long ownerGeneration, requestNumber, lastApplied;

    internal static void Attach(Window window)
    {
        if (!owners.Add(window)) return;
        window.Closed += Closed;
        void Closed(object sender, EventArgs e)
        {
            window.Closed -= Closed;
            if (!owners.Remove(window) || owners.Count != 0) return;
            ownerGeneration++;
            Stop();
            forUser.Clear(); answered.Clear();
        }
    }

    internal static async Task<CaptchaAsk[]> ReadForUserAsync(DownloadsClient client)
    {
        long generation = ownerGeneration, request = ++requestNumber;
        var asks = await client.CaptchasAsync();
        if (generation != ownerGeneration || request < lastApplied || asks == null) return null;
        lastApplied = request;
        return ForUser(client, asks);
    }

    /// A check has ended: the next one may start, or one waits for the user now.
    internal static event Action Changed;

    /// The box is Cloudflare's own and visible on the site's page; the kinds that wait for Continue stay with the user.
    static bool CanBeQuiet(CaptchaAsk ask) => ask.Kind == "turnstile" && !ask.Invisible;

    /// A check for this download runs out of sight.
    internal static bool Busy(string job) => current?.Job == job;

    /// The ones the user has to answer; the others are begun or wait for their turn here.
    internal static CaptchaAsk[] ForUser(DownloadsClient client, CaptchaAsk[] asks)
    {
        forUser.RemoveWhere(id => asks.All(a => a.Id != id));
        answered.RemoveWhere(id => asks.All(a => a.Id != id));
        if (current != null && asks.All(a => a.Id != current.Id)) Stop(); // removed, paused or timed out
        if (current == null && asks.FirstOrDefault(a => CanBeQuiet(a) && !forUser.Contains(a.Id) && !answered.Contains(a.Id)) is { } next) Start(client, next);
        return [.. asks.Where(a => !CanBeQuiet(a) || forUser.Contains(a.Id))];
    }

    static void Start(DownloadsClient client, CaptchaAsk ask)
    {
        current = ask;
        var identity = runIdentity = new object();
        bool IsCurrent() => ReferenceEquals(identity, runIdentity);
        void ToUser()
        {
            if (!IsCurrent()) return;
            forUser.Add(ask.Id); Stop(); Changed?.Invoke();
        }
        async void Answer(string token)
        {
            if (!IsCurrent() || !answered.Add(ask.Id)) return;
            bool accepted = false;
            try { accepted = await client.AnswerCaptchaAsync(ask.Id, token); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException) { }
            if (!IsCurrent()) return;
            if (!accepted) { answered.Remove(ask.Id); ToUser(); return; }
            Stop();
            Changed?.Invoke();
        }
        IDisposable started;
#if DEBUG
        if (StartForVerification != null) started = StartForVerification(ask, Answer, ToUser);
        else
#endif
        started = new Check(ask, Answer, ToUser);
        if (IsCurrent()) run = started; else started?.Dispose();
    }

    internal static void Stop() { var ended = run; run = null; current = null; runIdentity = null; ended?.Dispose(); }

#if DEBUG
    internal static Func<CaptchaAsk, Action<string>, Action, IDisposable> StartForVerification;
#endif

    /// The page in a window beyond every screen: the check does not run in a page that is hidden.
    sealed class Check : IDisposable
    {
        readonly CaptchaPage page;
        readonly Window window;
        readonly DispatcherTimer patience = new() { Interval = Patience };

        internal Check(CaptchaAsk ask, Action<string> answer, Action toUser)
        {
            page = new CaptchaPage(ask, answer, _ => toUser(), stage => { if (stage is "asked" or "trouble") toUser(); });
            window = new Window
            {
                Title = "Pathweft", Width = 360, Height = 160, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Focusable = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 8192, Top = SystemParameters.VirtualScreenTop, Content = page.View,
            };
            window.SourceInitialized += (_, _) => { nint h = new WindowInteropHelper(window).Handle; SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000080); }; // no activation, not in Alt+Tab
            window.Closed += (_, _) => page.Dispose();
            patience.Tick += (_, _) => toUser();
            window.Show();
            patience.Start();
            _ = page.OpenAsync();
        }

        public void Dispose() { patience.Stop(); page.Dispose(); window.Close(); }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(nint window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(nint window, int index, int value);
    }
}
