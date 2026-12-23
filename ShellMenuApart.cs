using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FileExplorer;

/// CORE-50: on Google Drive other programs' menu commands are asked for on a thread of their own. An extension may read the file
/// to decide what to offer, and there reading means downloading. The menu opens after AnswerMs at the latest; commands that come
/// later wait in a submenu. The commands also run on that thread, where the shell made them.
public static partial class ShellMenu
{
    /// What the shell's calls need from the window, readable on any thread.
    internal sealed record Host(IntPtr Window, Dispatcher Ui, bool Extended)
    {
        internal static Host Of(Window owner) => new(new WindowInteropHelper(owner).Handle, owner.Dispatcher, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    const int AnswerMs = 1000;
#if DEBUG
    internal static Func<Extensions> LoadForVerification; // instead of the shell, on the extensions' thread
#endif

    /// `items` (all in one folder), or none for the background menu of `folder`.
    public static Extensions LoadExtensions(Window owner, IReadOnlyList<string> items, string folder = null)
    {
        var host = Host.Of(owner);
        return CloudVolumes.OnGoogleDrive(items.Count > 0 ? items[0] : folder) ? LoadApart(host, items, folder) : Load(host, items, folder);
    }

    static Extensions LoadApart(Host host, IReadOnlyList<string> items, string folder)
    {
        Dispatcher apart = null;
        Extensions loaded = null;
        var started = new ManualResetEventSlim();
        var answered = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            apart = Dispatcher.CurrentDispatcher;
            started.Set();
            try
            {
#if DEBUG
                loaded = LoadForVerification?.Invoke() ?? Load(host, items, folder);
#else
                loaded = Load(host, items, folder);
#endif
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or System.IO.IOException) { } // a broken extension costs only the commands
            answered.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Pathweft menu commands" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        started.Wait();

        var found = new Extensions
        {
            Closing = () => apart.InvokeAsync(() =>
            {
                loaded?.Dispose();
                // a command may still have a window or a transfer on this thread
                var rest = new DispatcherTimer(DispatcherPriority.Background, apart) { Interval = TimeSpan.FromMinutes(1) };
                rest.Tick += (_, _) => { rest.Stop(); apart.BeginInvokeShutdown(DispatcherPriority.Background); };
                rest.Start();
            }),
        };
        if (answered.Wait(AnswerMs))
        {
            if (loaded == null) return found;
            foreach (var (name, nodes) in loaded.Found) found.Found[name] = nodes.Select(Across).ToList();
            found.Others.AddRange(loaded.Others.Select(Across));
        }
        else
            found.Others.Add(new Node("Other programs", null, null, null, null, () => answered.IsSet && loaded != null
                ? Tidy(loaded.Found.Values.SelectMany(nodes => nodes.Append(new Node(null, null, null, null, null))).Concat(loaded.Others).Select(Across).ToList())
                : [], "Google Drive has not answered yet. Open this again in a moment."));
        return found;

        Node Across(Node n) => n with
        {
            Children = n.Children?.Select(Across).ToList(),
            Run = n.Run == null ? null : () => apart.InvokeAsync(n.Run),
            Fill = n.Fill == null ? null : () =>
            {
                var asked = apart.InvokeAsync(n.Fill);
                return asked.Wait(TimeSpan.FromMilliseconds(AnswerMs)) == DispatcherOperationStatus.Completed ? asked.Result.Select(Across).ToList() : [];
            },
        };
    }
}
