#if DEBUG
namespace FileExplorer;

using System.IO;

// BROWSE-16: a folder without its own sort takes the nearest sorted folder's above it. Run on fixture folders in
// the verification root, with the scratch profile's settings; the fixture's remembered sorts are removed after.
public partial class MainWindow
{
    internal async Task VerifyFolderSortInheritance152(string root, Action<bool,string> check)
    {
        string top=Path.Combine(root,"sort152"),a=Path.Combine(top,"A"),b=Path.Combine(a,"B"),c=Path.Combine(b,"C");
        Directory.CreateDirectory(c);
        string older=Path.Combine(b,"older.txt"),newer=Path.Combine(b,"newer.txt");
        File.WriteAllText(older,"older");File.WriteAllText(newer,"newer");
        File.SetLastWriteTime(older,DateTime.Now.AddDays(-3));File.SetLastWriteTime(newer,DateTime.Now.AddDays(-1));
        File.WriteAllText(Path.Combine(c,"inside.txt"),"c");
        try
        {
            await S1Verification.Navigate(Left,a);
            Left.SetSort("Modified",true);
            await S1Verification.Navigate(Left,b);
            var files=Left.ListForVerification.Items.Cast<Entry>().Where(e=>!e.IsDir&&!e.IsUp).Select(e=>e.Name).ToArray();
            check(Left.SortKey=="Modified"&&Left.SortDescending&&!Settings.FolderSorts.ContainsKey(b)&&files.SequenceEqual(new[]{"newer.txt","older.txt"}),
                "BROWSE-16 a subfolder opens in the order chosen above it (Modified, newest first) without remembering one of its own: "+string.Join(",",files));
            await S1Verification.Navigate(Left,c);
            check(Left.SortKey=="Modified"&&Left.SortDescending,"BROWSE-16 the order reaches every level below the sorted folder");
            await S1Verification.Navigate(Left,b);
            Left.SetSort("Name",false);
            check(Settings.FolderSorts.TryGetValue(b,out var own)&&own==("Name",false),"BROWSE-16 by name chosen under a folder sorted otherwise is remembered for that subfolder");
            await S1Verification.Navigate(Left,c);
            check(Left.SortKey=="Name"&&!Left.SortDescending,"BROWSE-16 the nearest sorted folder above wins");
            await S1Verification.Navigate(Left,b);
            Left.SetSort("Modified",true);
            check(!Settings.FolderSorts.ContainsKey(b)&&Settings.FolderSorts.ContainsKey(a),"BROWSE-16 choosing the order the folder takes from above keeps nothing of its own");
            await S1Verification.Navigate(Left,top);
            check(Left.SortKey=="Name"&&!Left.SortDescending,"BROWSE-16 folders above or beside the sorted one keep their own order, by name here");
            check(InheritedSortFor(@"Z:\nowhere\deeper")==("Name",false)&&InheritedSortFor("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")==("Name",false),"BROWSE-16 a folder with nothing sorted above it, and a shell place, open by name");
        }
        finally
        {
            foreach(var k in Settings.FolderSorts.Keys.Where(k=>k.StartsWith(top,StringComparison.OrdinalIgnoreCase)).ToList())Settings.FolderSorts.Remove(k);
            Settings.Save();
            await S1Verification.Navigate(Left,root);
        }
    }

    static (string Key, bool Desc) InheritedSortFor(string path) => PaneView.InheritedSort(path);
}
#endif
