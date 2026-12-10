#if DEBUG
namespace FileExplorer;

using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Preview;
using FileExplorer.Preview.Ebook;

// PREVIEW-56 (#43): Markdown is parsed, ebook chapters parsed and their pictures decoded, and archive preview copies
// extracted and deleted off the UI thread; a preview's extraction stops when the preview is left. Fixtures are made
// here, in the verification root.
public partial class MainWindow
{
    internal async Task VerifyPreviewThreads156(string root, Action<bool,string> check)
    {
        int ui = Environment.CurrentManagedThreadId;
        string zip = Path.Combine(root, "threads156.zip"), epub = Path.Combine(root, "threads156.epub");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("notes156.md").Open()))
            writer.Write("# Threads\n\nSome *Markdown* in an archive.\n\n- one\n- two\n");
        File.WriteAllBytes(epub, FixtureEpub(false));
        var body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var window = new Window { Content = body, Width = 520, Height = 760, ShowInTaskbar = false, Background = new SolidColorBrush(Appearance.Background) };
        HiddenTrialPresentation.Prepare(window); window.Show();
        static async Task<bool> Until(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++) await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task.ContinueWith(_ => Task.Delay(25)).Unwrap();
            return condition();
        }
        try
        {
            using (var session = new PreviewSession(this, body, _ => { }))
            {
                // Markdown inside an archive: extracted to a preview copy, parsed off the UI thread, the copy deleted off it.
                MarkdownContent.ParseThreadForVerification = ArchiveContent.ReleaseThreadForVerification = 0;
                string inner = Path.Combine(zip, "notes156.md");
                session.Show(new Entry { Path = inner, Name = "notes156.md", Size = 60 }); await session.Completion;
                var text = PreviewChildren<FlowDocumentScrollViewer>(body).FirstOrDefault()?.Document is { } document ? new TextRange(document.ContentStart, document.ContentEnd).Text : "";
                check(session.State == "ready" && session.ModuleId == "markdown" && text.Contains("Threads") && text.Contains("Markdown")
                    && MarkdownContent.ParseThreadForVerification is not 0 && MarkdownContent.ParseThreadForVerification != ui,
                    $"PREVIEW-56 Markdown from an archive is parsed off the UI thread (thread {MarkdownContent.ParseThreadForVerification}, UI {ui}) and shown: {session.State} {session.ModuleId}");
                session.Clear(); await PreviewSession.DrainAsync();
                check(!ArchiveContent.Retained().Any(r => r.Purpose == "preview") && ArchiveContent.ReleaseThreadForVerification is not 0 && ArchiveContent.ReleaseThreadForVerification != ui,
                    $"PREVIEW-56 the archive preview copy is deleted off the UI thread when the preview is left (thread {ArchiveContent.ReleaseThreadForVerification})");

                // EPUB: the first part and the next one are each parsed, and their pictures decoded, off the UI thread.
                EbookFlow.PrepareThreadForVerification = 0;
                session.Show(new Entry { Path = epub, Name = "threads156.epub", Size = new FileInfo(epub).Length }); await session.Completion;
                var viewer = session.ViewerForVerification as EbookViewer;
                int first = EbookFlow.PrepareThreadForVerification;
                check(session.State == "ready" && viewer?.ChapterForVerification == 0 && viewer.PagesForVerification.Document != null && first is not 0 && first != ui,
                    $"PREVIEW-56 an ebook's first part is prepared off the UI thread (thread {first}) and laid out: {session.State} part {viewer?.ChapterForVerification}");
                EbookFlow.PrepareThreadForVerification = 0;
                for (int i = 0; i < 400 && viewer != null && viewer.ChapterForVerification == 0; i++) { viewer.NextForVerification(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
                bool second = viewer != null && await Until(() => viewer.ChapterForVerification == 1 && viewer.LabelForVerification.Text.StartsWith("Page "));
                check(second && EbookFlow.PrepareThreadForVerification is not 0 && EbookFlow.PrepareThreadForVerification != ui,
                    $"PREVIEW-56 the next part is prepared off the UI thread too (thread {EbookFlow.PrepareThreadForVerification}): {viewer?.LabelForVerification.Text}");
                session.Clear();
            }

            // A preview's extraction stops when its preview is left: a cancelled extraction leaves no working copy.
            int before = ArchiveContent.Retained().Count(), folders = Directory.Exists(ArchiveContent.Root) ? Directory.GetDirectories(ArchiveContent.Root).Length : 0;
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            bool stopped = false;
            try { ArchiveContent.Extract(zip, new[] { "notes156.md" }, "", "preview", token: cancelled.Token).Dispose(); }
            catch (OperationCanceledException) { stopped = true; }
            int after = Directory.Exists(ArchiveContent.Root) ? Directory.GetDirectories(ArchiveContent.Root).Length : 0;
            check(stopped && ArchiveContent.Retained().Count() == before && after == folders,
                $"PREVIEW-56 a cancelled preview extraction stops and leaves no working copy ({folders} folders before, {after} after)");
        }
        finally { window.Close(); }
    }
}
#endif
