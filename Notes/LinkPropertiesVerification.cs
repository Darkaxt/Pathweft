#if DEBUG
using System.Collections.Concurrent;
using System.Diagnostics;

namespace FileExplorer;

public partial class MainWindow
{
    /// #895 ("browse" scenario): Properties of a link reads it once, off the window's thread, and does not wait for a slow drive.
    /// Runs the real command; only the two windows at its end are stood in for.
    void VerifyLinkProperties895(string junction, string target, Action<bool, string> check)
    {
        var reads = new ConcurrentQueue<int>();
        var told = new List<(string Description, string Target)>();
        int answer = 1, windows = 0;
        var held = new ManualResetEventSlim();
        try
        {
            Links.ReadForVerification = path => { if (path == junction) reads.Enqueue(Environment.CurrentManagedThreadId); };
            LinkPropertiesDialog.AnswerForVerification = (description, resolved) => { told.Add((description, resolved)); return answer; };
            PropertiesForVerification = (_, paths) => { if (paths.Count == 1 && paths[0] == junction) windows++; };

            Properties(junction);
            check(told.Count == 1 && told[0].Description.StartsWith("Junction", StringComparison.Ordinal) && !told[0].Description.EndsWith("(broken)", StringComparison.Ordinal) && told[0].Target?.TrimEnd('\\') == target,
                $"#895 the link's Properties name its kind and target ({(told.Count > 0 ? told[0].Description : "not shown")})");
            check(reads.Count == 1 && !reads.Contains(Environment.CurrentManagedThreadId), $"#895 the link is read once and not on the window's thread ({reads.Count} reads)");
            check(windows == 1, "#895 Windows' own Properties follow when asked for");
            answer = -1;
            Properties(junction);
            check(told.Count == 2 && windows == 1, "#895 closing the link's Properties opens nothing more");

            // A drive that does not answer: the window goes on after the short wait, to Windows' own Properties.
            reads.Clear();
            BrowsedPath.SlowForVerification = () => held.Wait(20000);
            var clock = Stopwatch.StartNew();
            Properties(junction);
            check(clock.ElapsedMilliseconds < 5000 && told.Count == 2 && windows == 2 && reads.IsEmpty, $"#895 a link on a drive that does not answer does not hold the window ({clock.ElapsedMilliseconds} ms, {reads.Count} reads)");
        }
        finally
        {
            held.Set();
            BrowsedPath.SlowForVerification = null; Links.ReadForVerification = null; LinkPropertiesDialog.AnswerForVerification = null; PropertiesForVerification = null;
        }
    }
}
#endif
