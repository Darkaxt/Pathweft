using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Preview;

namespace FileExplorer;

/// HOST-05: the picture-in-picture panel over the downloads in which the user answers a file host's CAPTCHA. One at a time; the others wait in line.
internal sealed class CaptchaPanel : Border
{
    const double Gap = 12, LeastWidth = 300, LeastHeight = 120;
    readonly Func<DownloadsClient> client;
    readonly Action finished;
    readonly TextBlock title = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly ContentControl body = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    readonly HashSet<string> settled = new(StringComparer.Ordinal); // answered or closed here, until the service no longer lists them
    CaptchaAsk[] waiting = [];
    CaptchaPage page;
    long presentation;
    Size? chosen; // the size it was dragged to, until it shows something else
    bool question; // a picture question is open

    internal CaptchaAsk Shown { get; private set; }

    internal CaptchaPanel(Func<DownloadsClient> client, Action finished)
    {
        this.client = client; this.finished = finished;
        Visibility = Visibility.Collapsed;
        HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(Gap); CornerRadius = new CornerRadius(10); BorderThickness = new Thickness(1);
        Background = MainWindow.Hex("#161B24"); // over the list it needs a solid surface, as the previews have
        SetResourceReference(BorderBrushProperty, "Palette.1AFFFFFF");
        AutomationProperties.SetName(this, "CAPTCHA");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);

        var close = new Button { Content = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 10, MinWidth = 32, MinHeight = 32, ToolTip = "Close; the download stops until Try again" };
        close.Does("cancel_captcha").SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(close, "Close the CAPTCHA");
        close.Click += async (_, _) => await SettleAsync(null);
        var header = new DockPanel { Margin = new Thickness(12, 6, 6, 4) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close); header.Children.Add(title);
        var card = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        card.Children.Add(header); card.Children.Add(body);
        Child = new Grid { Children = { card, Grip() } };
        // Nothing of it runs while the Downloads view is not shown; it opens anew with the view.
        IsVisibleChanged += (_, e) => { if (e.NewValue is false && Visibility == Visibility.Visible) Drop(); };
    }

    Thumb Grip()
    {
        var line = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        line.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M0,7 L7,0 M0,3.5 L3.5,0"));
        line.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.2);
        line.SetValue(MarginProperty, new Thickness(3, 3, 0, 0));
        line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Muted");
        var area = new FrameworkElementFactory(typeof(Border));
        area.SetValue(BackgroundProperty, Brushes.Transparent);
        area.AppendChild(line);
        var grip = new Thumb { Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.SizeNWSE, ToolTip = "Drag to size the panel", Template = new ControlTemplate(typeof(Thumb)) { VisualTree = area } };
        AutomationProperties.SetName(grip, "Resize the CAPTCHA");
        grip.DragDelta += (_, e) => { chosen = new Size(Math.Max(LeastWidth, ActualWidth - e.HorizontalChange), Math.Max(LeastHeight, ActualHeight - e.VerticalChange)); Fit(); };
        return grip;
    }

    /// HOST-14: the size of what is shown: the provider's box with the line above it, and room for a picture question only while one is open.
    internal static Size Wanted(CaptchaAsk ask, bool question)
    {
        if (ask?.Kind is "image" or "text") return new(340, 260);
        if (question) return new(430, 640);
        bool button = ask is { Invisible: true } or { Kind: "recaptcha3" };
        double box = ask?.Kind == "turnstile" ? 69 + (button ? 44 : 0) : button ? 40 : 80;
        return new(304 + 24 + 2, box + 24 + 42 + 2); // the page's edges, the header, the border
    }

    /// Never larger than the list under it.
    internal void Fit()
    {
        if (Parent is not Grid { ActualWidth: > 0, ActualHeight: > 0 } room) return;
        var wanted = chosen ?? Wanted(Shown, question);
        Width = Math.Clamp(wanted.Width, 0, Math.Max(0, room.ActualWidth - 2 * Gap));
        Height = Math.Clamp(wanted.Height, 0, Math.Max(0, room.ActualHeight - 2 * Gap));
    }

    /// The service's list as it is now. The one shown stays until it is answered, closed or gone.
    internal void Show(CaptchaAsk[] asks)
    {
        if (asks == null) return; // unavailable is not a withdrawal
        settled.RemoveWhere(id => asks.All(a => a.Id != id));
        waiting = [.. asks.Where(a => !settled.Contains(a.Id))];
        if (Shown != null && waiting.Any(a => a.Id == Shown.Id)) { ShowTitle(); return; }
        Open(waiting.FirstOrDefault());
    }

    /// The waiting CAPTCHA of this row, when it has one.
    internal bool ShowJob(string job)
    {
        if (waiting.FirstOrDefault(a => a.Job == job) is not { } ask) return false;
        if (Shown?.Id != ask.Id) Open(ask);
        return true;
    }

    void ShowTitle() => title.ToolTip = title.Text = Shown == null ? "" : Shown.Host + (Shown.File.Length > 0 ? " · " + Shown.File : "") + (waiting.Length > 1 ? $" · {waiting.Length - 1} more" : "");

    void Drop()
    {
        presentation++;
        page?.Dispose(); page = null;
        body.Content = null; Shown = null; chosen = null; question = false;
    }

    void Open(CaptchaAsk ask)
    {
        Drop();
        Shown = ask; ShowTitle();
        Visibility = ask == null ? Visibility.Collapsed : Visibility.Visible;
        if (ask == null) return;
        Fit();
        if (ask.Kind is "image" or "text") { body.Content = Picture(ask); return; }
        long shown = presentation;
        page = new CaptchaPage(ask, token => { if (shown == presentation) _ = SettleAsync(token); }, why => { if (shown == presentation) Say(why, ask); },
            stage => { if (shown != presentation || stage is not ("question" or "box")) return; question = stage == "question"; chosen = null; Fit(); });
        body.Content = page.View;
        _ = page.OpenAsync();
    }

    void Say(string text, CaptchaAsk ask)
    {
        long shown = ++presentation;
        page?.Dispose(); page = null;
        chosen = new(340, 190); Fit();
        var again = new Button { Content = "Load again", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        again.Does("window:reload_captcha").SetResourceReference(StyleProperty, "Tab");
        again.Click += (_, _) => { if (shown == presentation) Open(ask); };
        body.Content = new StackPanel { Margin = new Thickness(12, 4, 12, 12), Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, again } };
    }

    FrameworkElement Picture(CaptchaAsk ask)
    {
        FrameworkElement question;
        if (ask.Kind == "text") question = new TextBlock { Text = ask.Text, FontSize = 40, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        else try
        {
            var source = new BitmapImage();
            source.BeginInit(); source.CacheOption = BitmapCacheOption.OnLoad; source.StreamSource = new MemoryStream(Convert.FromBase64String(ask.ImageData ?? "")); source.EndInit();
            question = new Image { Source = source, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException or InvalidOperationException or ArgumentException) { return new TextBlock { Text = "The picture of this CAPTCHA could not be read.", Margin = new Thickness(12, 4, 12, 12), TextWrapping = TextWrapping.Wrap }; }
        AutomationProperties.SetName(question, "CAPTCHA picture");
        var box = new TextBox().Styled(narrow: true).Does("owner:answer_captcha");
        AutomationProperties.SetName(box, "Text in the picture");
        var send = new Button { Content = "Send", Margin = new Thickness(6, 0, 0, 0) };
        send.Does("owner:answer_captcha").SetResourceReference(StyleProperty, "Tab");
        long shown = presentation;
        async Task Send() { if (box.Text.Trim() is { Length: > 0 } text && shown == presentation) await SettleAsync(text); }
        send.Click += async (_, _) => await Send();
        box.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Send(); } };
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(send, Dock.Right); DockPanel.SetDock(row, Dock.Bottom);
        row.Children.Add(send); row.Children.Add(box);
        return new DockPanel { Margin = new Thickness(12, 4, 12, 12), Children = { row, question } };
    }

    /// The user's answer, or null when the panel was closed; then the next one in line.
    internal async Task SettleAsync(string answer)
    {
        if (Shown is not { } ask || !settled.Add(ask.Id)) return;
        long shown = presentation;
        string problem = null;
        try
        {
            if (answer == null) await client().CancelCaptchaAsync(ask.Id);
            else await client().AnswerCaptchaAsync(ask.Id, answer);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { problem = ex.Message; }
        if (shown != presentation) return;
        if (problem != null) { settled.Remove(ask.Id); Say("The downloads service did not take it: " + problem, ask); return; }
        waiting = [.. waiting.Where(a => a.Id != ask.Id)];
        Open(waiting.FirstOrDefault());
        finished();
    }

#if DEBUG
    /// What it shows only when it asks or has failed.
    internal DependencyObject[] PartsForVerification() { Say("", null); var again = (DependencyObject)body.Content; body.Content = null; Visibility = Visibility.Collapsed; return [this, again, Picture(new("", "", "", "", "text", "", "", "", false, null, "?"))]; }
    internal string TitleForVerification => title.Text;
    internal object BodyForVerification => body.Content;
#endif
}

internal sealed partial class PerformancePanel
{
    CaptchaPanel captchaPanel;
    static long downloadsSeenAt;

    /// A Downloads view is open somewhere, so its panel shows the CAPTCHA and no notice is needed.
    internal static bool DownloadsInView => downloadsSeenAt != 0 && Environment.TickCount64 - downloadsSeenAt < 2500;

    void BuildCaptchaPanel()
    {
        captchaPanel = new(() => DownloadsClientInstance, () => { if (downloadsRefreshTask.IsCompleted) downloadsRefreshTask = RefreshDownloadsAsync(); });
        // The width and height of the list and the pane below it, so that a short list does not squeeze a tall picture question.
        Grid.SetRow(captchaPanel, 0); Grid.SetRowSpan(captchaPanel, 6);
        Panel.SetZIndex(captchaPanel, 5);
        downloadsPage.Children.Add(captchaPanel);
        downloadsPage.SizeChanged += (_, _) => captchaPanel.Fit();
    }

    /// Asked only while a row says so or the panel is open.
    async Task RefreshCaptchasAsync(IEnumerable<DownloadItem> items)
    {
        downloadsSeenAt = Environment.TickCount64;
        if (captchaPanel == null || captchaPanel.Shown == null && items.All(i => i.ModuleNote != DownloadsClient.CaptchaNote)) return;
        captchaPanel.Show(await DownloadsClientInstance.CaptchasForUserAsync());
    }

    void ShowDownloadsCardText(string text, bool captcha, bool failed)
    {
        downloadsCardText.Text = captcha ? DownloadsClient.CaptchaNote : text;
        downloadsCardText.SetResourceReference(TextBlock.ForegroundProperty, captcha || failed ? "TransferWarn" : "Muted");
    }

    /// What the downloads do, in one line: "3.2 MB/s · 2 failed", "12 failed · 2 waiting", "Idle" when nothing is left to do.
    internal static string DownloadsLine(IReadOnlyCollection<DownloadItem> downloads)
    {
        var items = DownloadSets.Lines(downloads);
        if (items.Length == 0) return "No downloads";
        long speed = items.Sum(i => i.PayloadSpeed);
        var parts = new List<string>();
        if (speed > 0) parts.Add(FmtSpeed(speed));
        foreach (var group in downloads.Where(i => i.HasDeadline).GroupBy(i => i.DisplayPhase == "recheck"))
            parts.Add(DownloadRow.ActivityOf(group.MinBy(i => i.Again)));
        void Count(string activity, string word) { int n = items.Count(i => DownloadRow.ActivityOf(i) == activity); if (n > 0) parts.Add($"{n} {word}"); }
        int failed = items.Count(i => i.Status == "error");
        if (failed > 0) parts.Add($"{failed} failed");
        Count("Waiting for data", "waiting for data");
        Count("Fetching at TorBox", "fetching at TorBox");
        Count("Waiting at TorBox", "waiting at TorBox");
        Count("Sending link", "sending links");
        int programChoices = downloads.Where(i => i.ProgramCandidates > 0 && i.Status == "paused").Select(i => i.Chooses).Distinct().Count();
        if (programChoices > 0) parts.Add($"{programChoices} waiting for requesting program");
        Count("Choose files", "waiting for file choice");
        Count("Seeding", "seeding");
        if (speed == 0) { Count("Waiting", "waiting"); Count("Paused", "paused"); }
        return parts.Count == 0 ? "Idle" : string.Join(" · ", parts);
    }

#if DEBUG
    internal CaptchaPanel CaptchaPanelForVerification => captchaPanel;
    internal string DownloadsCardTextForVerification => downloadsCardText.Text;
#endif
}
