#if DEBUG
namespace FileExplorer;

using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;

// ARCHIVE-15: an archive inside an archive whose holding entry is encrypted (outer.zip\middle.zip\locked.zip with
// locked.zip an encrypted entry of middle.zip). A wrong password is rejected and asked for again, for the archive
// that actually failed; a cancelled prompt shows why instead of an empty folder, with a button to enter it; a wrong
// password on an extraction is forgotten so the next one asks.
public partial class MainWindow
{
    async Task VerifyArchivePassword182(string root, Action<bool,string> check)
    {
        string folder = Path.Combine(root, "archive-password-182");
        Directory.CreateDirectory(folder);
        string notes = Path.Combine(folder, "notes.txt");
        File.WriteAllText(notes, "inside the locked archive");
        string locked = Path.Combine(folder, "locked.zip"), middle = Path.Combine(folder, "middle.zip"), outer = Path.Combine(folder, "outer.zip"), second = Path.Combine(folder, "second.zip");
        Archive.Create(locked, new() { ["notes.txt"] = notes }, null, new ArchiveOptions { Format = "zip" });
        Archive.Create(middle, new() { ["locked.zip"] = locked }, null, new ArchiveOptions { Format = "zip", Password = "right-182", ZipCrypto = true });
        Archive.Create(outer, new() { ["middle.zip"] = middle }, null, new ArchiveOptions { Format = "zip" });
        File.Copy(outer, second);
        Archive.ForgetPasswords();

        var asked = new List<(string Archive, bool Wrong)>();
        var answers = new Queue<string>(new[] { "wrong-182", "right-182" });
        ArchivePasswordAnswerForVerification = archive => { asked.Add((archive, ArchivePasswordWrongForVerification)); return answers.Count > 0 ? answers.Dequeue() : null; };
        try
        {
            // wrong, then right: listed after the second answer
            string nested = outer + "\\middle.zip\\locked.zip";
            var listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Listed() { if (Left.Listed && Left.Items.Any(e => e.Name == "notes.txt")) listed.TrySetResult(); }
            Left.StatsChanged += Listed;
            try { Left.Navigate(nested); await listed.Task.WaitAsync(TimeSpan.FromSeconds(60)); }
            finally { Left.StatsChanged -= Listed; }
            check(asked.Count == 2 && asked.All(a => Path.GetFileName(a.Archive).Equals("middle.zip", StringComparison.OrdinalIgnoreCase)) && !asked[0].Wrong && asked[1].Wrong,
                $"ARCHIVE-15 a nested archive behind an encrypted entry asks for the holding archive's password, rejects a wrong one and asks again saying so (asked {asked.Count}: {string.Join(", ", asked.Select(a => Path.GetFileName(a.Archive) + (a.Wrong ? " wrong" : "")))})");
            check(Left.FolderFailurePanel.Visibility != Visibility.Visible && Left.EmptyState.Visibility != Visibility.Visible,
                "ARCHIVE-15 the listing after the right password shows no failure or empty state");

            // cancelled: the pane says the password is needed and offers it, not an empty folder
            asked.Clear(); answers.Clear();
            await S1Verification.Navigate(Left, folder);
            bool failed = false;
            string nestedSecond = second + "\\middle.zip\\locked.zip";
            try { await S1Verification.Navigate(Left, nestedSecond); } catch (IOException) { failed = true; }
            check(failed && asked.Count == 1 && !asked[0].Wrong && Left.FolderFailurePanel.Visibility == Visibility.Visible && Left.FolderFailureTitle.Text == "Password needed"
                  && Left.FolderAccessAction.Content as string == "Enter password" && Left.EmptyState.Visibility != Visibility.Visible,
                $"ARCHIVE-15 a cancelled password shows Password needed with Enter password instead of an empty folder (title '{Left.FolderFailureTitle.Text}', action '{Left.FolderAccessAction.Content}', asked {asked.Count})");
            answers.Enqueue("right-182");
            var unlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Unlocked() { if (Left.Listed && Left.Items.Any(e => e.Name == "notes.txt")) unlocked.TrySetResult(); }
            Left.StatsChanged += Unlocked;
            try { Left.FolderAccessAction.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await unlocked.Task.WaitAsync(TimeSpan.FromSeconds(60)); }
            finally { Left.StatsChanged -= Unlocked; }
            check(asked.Count == 2 && Left.FolderFailurePanel.Visibility != Visibility.Visible, "ARCHIVE-15 Enter password asks again and lists the archive");

            // an extraction with a wrong password forgets it, so the next read asks
            await S1Verification.Navigate(Left, folder);
            string output = Path.Combine(folder, "out");
            Archive.SetPassword(middle, "wrong-182");
            ArchivePasswordException rejected = null;
            try { Archive.Extract(middle, new[] { "locked.zip" }, "", output); } catch (ArchivePasswordException ex) { rejected = ex; }
            check(rejected is { Wrong: true } && !Archive.HasPassword(middle) && Archive.NeedsPassword(middle, new[] { "locked.zip" }) && !File.Exists(Path.Combine(output, "locked.zip")),
                $"ARCHIVE-15 a wrong password on extraction is reported as wrong, forgotten and asked again next time ({rejected?.Message ?? "no password failure"})");
        }
        finally { ArchivePasswordAnswerForVerification = null; Archive.ForgetPasswords(); }
    }
}
#endif
