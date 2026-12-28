using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

/// DL-48: how many downloads run at once, by number or by speed. The same control stands on the Downloads page and in Settings, Downloads.
internal sealed class DownloadsAtOnce : StackPanel
{
    internal const string Label = "Simultaneous downloads";
    const int Other = -1;
    static readonly int[] Speeds = [1024, 2048, 5120, 10240, 25600, 51200, 102400];
    /// The speed chosen last, so that a look at By number does not lose it.
    static int below = 5120;
    /// One place saved: the other shows it.
    static event Action Changed;

    readonly Func<Task<DownloadsSettings>> read;
    readonly Func<Action<DownloadsSettings>, Task<bool>> save;
    readonly ComboBox mode = new() { Width = 116, Margin = new Thickness(0, 0, 6, 0) }, value = new() { Width = 128, DisplayMemberPath = "Value" };
    int number = 5;
    int readSeq, saving;
    bool showing;

    internal DownloadsAtOnce(Func<Task<DownloadsSettings>> read, Func<Action<DownloadsSettings>, Task<bool>> save)
    {
        (this.read, this.save) = (read, save);
        Orientation = Orientation.Horizontal;
        mode.Sets("max_concurrent", "concurrent_below_kbps");
        mode.Items.Add("By number");
        mode.Items.Add("By speed");
        foreach (var (box, name) in new[] { (mode, Label), (value, Label + ", how many or until which speed") })
        {
            box.SetResourceReference(StyleProperty, "PreviewClipCombo");
            box.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(box, name);
            Children.Add(box);
        }
        mode.ToolTip = "By number: always so many. By speed: one more starts while all downloads together are slower than the speed you choose, up to 16.";
        value.ToolTip = mode.ToolTip;
        Show(new DownloadsSettings());
        mode.SelectionChanged += async (_, _) =>
        {
            if (showing) return;
            bool bySpeed = mode.SelectedIndex == 1;
            int target = bySpeed ? below : 0;
            FillChoices(bySpeed);
            await KeepAsync(s => s.ConcurrentBelowKbps = target);
        };
        value.SelectionChanged += async (_, _) => { if (!showing && value.SelectedItem is KeyValuePair<int, string> chosen) await ChosenAsync(chosen.Key); };
        Loaded += async (_, _) => { Changed -= Again; Changed += Again; await LoadAsync(); };
        Unloaded += (_, _) => Changed -= Again;
    }

    async void Again() => await LoadAsync();

    internal async Task LoadAsync()
    {
        int seq = ++readSeq;
        if (await read() is { } s && seq == readSeq) ShowInternal(s);
    }

    internal void Show(DownloadsSettings s)
    {
        ++readSeq;
        ShowInternal(s);
    }

    void ShowInternal(DownloadsSettings s)
    {
        number = s.MaxConcurrent;
        bool bySpeed = s.ConcurrentBelowKbps > 0;
        if (bySpeed) below = s.ConcurrentBelowKbps;
        bool was = showing;
        showing = true;
        try
        {
            mode.SelectedIndex = bySpeed ? 1 : 0;
            FillChoices(bySpeed);
        }
        finally { showing = was; }
    }

    void FillChoices(bool bySpeed)
    {
        bool was = showing;
        showing = true;
        try
        {
            var choices = bySpeed
                ? [.. Speeds.Append(below).Distinct().Order().Select(k => (k, Until(k))), (Other, "Other…")]
                : Enumerable.Range(1, 16).Select(n => (n, n.ToString(CultureInfo.InvariantCulture))).ToArray();
            value.Sets(bySpeed ? "concurrent_below_kbps" : "max_concurrent");
            value.Items.Clear();
            foreach (var (key, text) in choices) value.Items.Add(new KeyValuePair<int, string>(key, text));
            value.SelectedIndex = Array.FindIndex(choices, c => c.Item1 == (bySpeed ? below : number));
        }
        finally { showing = was; }
    }

    static string Until(int kbps) => kbps % 1024 == 0 ? $"Until {(kbps / 1024).ToString("N0", CultureInfo.CurrentCulture)} MB/s" : $"Until {kbps.ToString("N0", CultureInfo.CurrentCulture)} KB/s";

    async Task ChosenAsync(int chosen)
    {
        if (mode.SelectedIndex != 1) { await KeepAsync(s => s.MaxConcurrent = chosen); return; }
        if (chosen == Other)
        {
            string typed = PromptDialog.Ask(Window.GetWindow(this), Label, "Start one more while all together are slower than (KB/s):", below.ToString(CultureInfo.InvariantCulture), "Set");
            if (!int.TryParse(typed?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out chosen) || chosen <= 0) { await LoadAsync(); return; }
        }
        await KeepAsync(s => s.ConcurrentBelowKbps = chosen);
    }

    async Task KeepAsync(Action<DownloadsSettings> change)
    {
        ++readSeq;
        saving++;
        mode.IsEnabled = value.IsEnabled = false;
        bool kept;
        try
        {
            kept = await save(change);
            await LoadAsync(); // what is in force, also when it could not be saved
        }
        finally
        {
            if (--saving == 0) mode.IsEnabled = value.IsEnabled = true;
        }
        if (kept) Changed?.Invoke();
    }

#if DEBUG
    internal (string Mode, string Value) ShownForVerification => ((string)mode.SelectedItem, value.SelectedItem is KeyValuePair<int, string> v ? v.Value : null);
    internal string[] ValuesForVerification => [.. value.Items.Cast<KeyValuePair<int, string>>().Select(v => v.Value)];
    internal void ChooseForVerification(int? modeIndex, string text)
    {
        if (modeIndex is int m) mode.SelectedIndex = m;
        if (text != null) value.SelectedItem = value.Items.Cast<KeyValuePair<int, string>>().First(v => v.Value == text);
    }
#endif
}
