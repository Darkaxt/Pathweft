#if DEBUG
using System.IO;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileExplorer;

public partial class PaneView
{
    /// Puts the pane in the state of one that was never shown ("") and back.
    internal void SetFolderForVerification(string dir) => tabs[tab] = dir;
}

public partial class MainWindow
{
    // #759: with one pane the other has no folder until it is first shown. A rename refreshes both panes, and reading
    // "" left "The path is empty" in the status line.
    async Task VerifyRenameOnePane759(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "rename-one-pane")).FullName;
        File.WriteAllText(Path.Combine(folder, "before.txt"), "x");
        SetSinglePane(true);
        SetActive(Left);
        await S1Verification.Navigate(Left, folder);
        async Task<bool> Until(Func<bool> done)
        {
            for (int i = 0; i < 100 && !done(); i++) await Task.Delay(50);
            return done();
        }
        string other = Right.Dir;
        var errors = new List<string>();
        void Failed(string message) => errors.Add(message);
        Left.Error += Failed; Right.Error += Failed;
        Right.SetFolderForVerification("");
        try
        {
            var row = Left.Items.Single(e => e.Name == "before.txt");
            Left.List.SelectedItem = row;
            Rename();
            TextBox box = null;
            await Until(() => (box = RenameField(Left.List)) != null);
            if (box != null)
            {
                box.Text = "after.txt";
                box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, Left.List) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            }
            bool renamed = await Until(() => File.Exists(Path.Combine(folder, "after.txt")) && Left.Items.Any(e => e.Name == "after.txt"));
            RefreshPanes(); // hidden files on or off refreshes both panes too
            check(renamed && errors.Count == 0 && Right.Dir == "",
                "#759: with one pane, a rename and a refresh of both panes put no error in the status line (renamed " + renamed + "; " + string.Join(" | ", errors) + ")");
        }
        finally
        {
            Left.Error -= Failed; Right.Error -= Failed;
            Right.SetFolderForVerification(other);
        }
    }
}
#endif
