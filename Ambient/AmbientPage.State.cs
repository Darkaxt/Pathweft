// AMB-37 (docs/AMBILIGHT-PARITY.md): how the lights are doing, on the Lights tab, and what can be done about it.
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientPage
{
    readonly TextBlock doing = Words("", 13);
    readonly StackPanel facts = new() { Margin = new(0, 0, 0, 4) };
    readonly TextBox details = new() { IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, MaxHeight = 280, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    Button again, stopTest, openLog, detail, copy;

#if DEBUG
    internal string DoingForVerification => doing.Text;
    internal string[] FactsForVerification => [.. facts.Children.OfType<Grid>().Select(g => string.Join(": ", g.Children.OfType<TextBlock>().Select(t => t.Text)))];
    internal Button[] StateCommandsForVerification => [again, stopTest, openLog, detail, copy];
    internal TextBox DetailsForVerification => details;
#endif

    Border BuildState()
    {
        doing.FontWeight = FontWeights.SemiBold;
        doing.TextWrapping = TextWrapping.Wrap;
        details.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(details, "Everything the light program tells of itself");
        void Run(Func<AmbientClient, Task> change) => _ = RunAsync(change, State?.At);
        Button Do(string text, string tip, Action run)
        {
            var button = new Button { Content = text, ToolTip = tip, Margin = new(0, 0, 6, 0), MinHeight = 28, Padding = new(10, 3, 10, 3) };
            button.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(button, text);
            button.Click += (_, _) => run();
            return button;
        }
        again = Do("Start again", "Look for the picture and the lights anew", () => Run(c => c.RecoverAsync()));
        stopTest = Do("Stop the test", null, () => Run(c => c.StopTestAsync()));
        openLog = Do("Open the log", null, () => _ = OpenLogAsync());
        detail = Do("Details", "Everything the light program tells of itself", () =>
        {
            details.Visibility = details.IsVisible ? Visibility.Collapsed : Visibility.Visible;
            ShowDoing();
        });
        copy = Do("Copy", "Copy the details", () => { try { Clipboard.SetText(details.Text); } catch (System.Runtime.InteropServices.COMException) { refused = "Another program holds the clipboard. Try again."; ShowState(); } });
        var title = HeadingOf("State");
        (title.Margin, title.VerticalAlignment) = (new(0, 0, 12, 0), VerticalAlignment.Center);
        doing.VerticalAlignment = VerticalAlignment.Center;
        var heading = new DockPanel { Margin = new(0, 0, 0, 4), Children = { title, doing } };
        return Card(new StackPanel { Children = { heading, facts, new WrapPanel { Margin = new(-10, 0, 0, 0), Children = { again, stopTest, openLog, detail, copy } }, details, switches } });
    }

    void Fact(string name, string value, bool wrap = false)
    {
        if (string.IsNullOrEmpty(value)) return;
        var row = new Grid { Margin = new(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(96) }); row.ColumnDefinitions.Add(new());
        var label = Words(name, 12);
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        label.VerticalAlignment = VerticalAlignment.Top;
        var text = Words(value, 12);
        if (wrap) { text.TextWrapping = TextWrapping.Wrap; text.MaxHeight = 50; }
        text.ToolTip = value;
        Grid.SetColumn(text, 1);
        row.Children.Add(label); row.Children.Add(text);
        facts.Children.Add(row);
    }

    void ShowDoing()
    {
        if (State is not { } now) return;
        doing.Text = now.Doing;
        stopTest.Visibility = now.Testing is null or "" or "none" ? Visibility.Collapsed : Visibility.Visible;
        facts.Children.Clear();
        Fact("Program", now.Own ? "Pathweft" : "OpenRGB");
        if (now.Status is { } status)
        {
            Fact("Picture", status.Follows);
            if (status.Rate is { } rate) Fact("Updates", $"{rate:0.#} a second" + (status.Sent > 0 ? $", {status.Sent:N0} sent" : ""));
            if (now.Settings.Yes("follow_display_brightness", true)) Fact("Display", status.DisplaySay, wrap: true);
            Fact("Capture", status.CaptureError, wrap: true);
            Fact("Lights", status.LightsError, wrap: true);
            Fact("Log", status.LogError, wrap: true);
        }
        facts.Visibility = facts.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool open = details.Visibility == Visibility.Visible;
        detail.Tag = open ? "on" : null;
        copy.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        // what somebody is reading or marking stays as it is
        if (open && !(details.IsKeyboardFocusWithin && details.SelectionLength > 0))
        {
            string all = Lines(now.StatusTold);
            if (details.Text != all) { double at = details.VerticalOffset; details.Text = all; details.ScrollToVerticalOffset(at); }
        }
    }

    /// One line for each value, a name inside another one after a point.
    static string Lines(JsonNode of)
    {
        var text = new StringBuilder();
        void Add(string name, JsonNode value)
        {
            if (value is JsonObject inner) { foreach (var (key, each) in inner) Add(name == "" ? key : name + "." + key, each); return; }
            text.Append(name).Append(": ").AppendLine(value is JsonValue v && v.TryGetValue(out string s) ? s : value?.ToJsonString() ?? "none");
        }
        Add("", of);
        return text.ToString().TrimEnd();
    }

    async Task OpenLogAsync()
    {
        string folder = await AmbientPlace.FolderAsync(State);
        refused = AmbientPlace.Open(folder == null ? null : Path.Combine(folder, "logs"), "There is no log yet.");
        ShowState();
    }

    /// AMB-43: until a time, or a date with one.
    void AskAwake(AmbientEndpoint at)
    {
        if (State?.Awake is { } awake) AmbientWhen.Ask(Window.GetWindow(this), awake, until => AwakeUntilAsync(until, at));
    }

    /// A refusal goes to the window that asked.
    async Task AwakeUntilAsync(DateTime until, AmbientEndpoint at)
    {
        busy++; changes++;
        try { await AmbientWhen.KeepAsync(To(at), until); refused = null; }
        finally { busy--; changes++; _ = RefreshAsync(); }
    }

    void ShowOnMap(string light, string group)
    {
        Select(AmbientTab.Map);
        MapTab.Show(light, group);
    }
}
