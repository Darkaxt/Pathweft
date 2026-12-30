#if DEBUG
using System.IO;

namespace FileExplorer;

public partial class MainWindow
{
    /// #890 ("browse-120" scenario): with one pane open, comparing waits for the right pane's folder; before, it compared rows that were not there yet.
    async Task VerifyCompareOnePane890(string root, Action<bool, string> check)
    {
        string home = Path.Combine(root, "compare-one-pane");
        string Folder(string name, params string[] files)
        {
            string folder = Directory.CreateDirectory(Path.Combine(home, name)).FullName;
            foreach (string file in files)
            {
                File.WriteAllText(Path.Combine(folder, file), "same");
                File.SetLastWriteTimeUtc(Path.Combine(folder, file), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            }
            return folder;
        }
        string left = Folder("left", "a.txt", "b.txt"), same = Folder("same", "a.txt", "b.txt"), more = Folder("more", "a.txt", "b.txt", "c.txt"), elsewhere = Folder("elsewhere", "a.txt");
        string noFolder = Path.Combine(left, "a.txt");
        async Task<bool> Says(string text)
        {
            for (int i = 0; i < 200 && Status.Text != text; i++) await Task.Delay(50);
            return Status.Text == text;
        }
        const string Reading = "Reading the folders to compare…";
        bool single = Settings.SinglePane, hadTabs = Settings.Tabs.TryGetValue(Right.Name, out var tabs), hadActive = Settings.ActiveTab.TryGetValue(Right.Name, out var activeTab);
        string leftBefore = Left.Dir, rightBefore = Right.Dir;
        var held = new ManualResetEventSlim();
        // The right pane as it is before it was ever shown, with this folder in its only tab, and its reads held.
        void OnePane(string folder)
        {
            held.Reset();
            rightPaneLoaded = false;
            Settings.Tabs[Right.Name] = [folder];
            Settings.ActiveTab[Right.Name] = 0;
            Right.BeforeListingForVerification = path => { if (path == folder) held.Wait(20000); };
        }
        try
        {
            SetSinglePane(true); SetActive(Left);
            await S1Verification.Navigate(Left, left);
            await S1Verification.Navigate(Right, elsewhere);
            Left.SetSelection(_ => false);

            OnePane(same);
            ComparePanes();
            await Task.Delay(300);
            check(Status.Text == Reading && Left.Selected.Count == 0, "#890 with one pane open, nothing is compared before the right pane's folder is read: " + Status.Text);
            held.Set();
            check(await Says("The two folders have the same files") && Left.Selected.Count == 0, "#890 two equal folders are told as equal once both are read: " + Status.Text);

            OnePane(more);
            ComparePanes();
            held.Set();
            check(await Says("Different: 0 on the left, 1 on the right  ·  Ctrl+F5 copies the selection across") && Right.Selected.Count == 1 && Right.Selected[0].Name == "c.txt",
                "#890 a file only the right folder has is found and selected: " + Status.Text);

            OnePane(noFolder);
            ComparePanes();
            held.Set();
            check(await Says("Not compared: the right folder could not be read") && Left.Selected.Count == 0, "#890 a folder that cannot be read is not compared, and that is said: " + Status.Text);

            OnePane(same);
            ComparePanes();
            await S1Verification.Navigate(Left, elsewhere);
            check(await Says("Not compared: another folder was opened meanwhile"), "#890 going elsewhere meanwhile ends the comparison: " + Status.Text);
            held.Set();
            for (int i = 0; i < 200 && Right.ListingInProgress; i++) await Task.Delay(50);
            await Task.Delay(100);
            check(!Right.ListingInProgress && Left.Selected.Count == 0 && !Status.Text.StartsWith("Different", StringComparison.Ordinal), "#890 the read that ends later brings no result any more: " + Status.Text);
        }
        finally
        {
            held.Set();
            Right.BeforeListingForVerification = null;
            rightPaneLoaded = true;
            if (hadTabs) Settings.Tabs[Right.Name] = tabs; else Settings.Tabs.Remove(Right.Name);
            if (hadActive) Settings.ActiveTab[Right.Name] = activeTab; else Settings.ActiveTab.Remove(Right.Name);
            await S1Verification.Navigate(Left, leftBefore);
            if (rightBefore != "") await S1Verification.Navigate(Right, rightBefore);
            SetSinglePane(single);
        }
    }
}
#endif
