#if DEBUG
using System.IO;
using System.Windows.Threading;

namespace FileExplorer;
public partial class MainWindow
{
    // S120: CORE-44 (the shown folder moved, deleted or renamed outside Pathweft) and CORE-45 (type-to-find
    // extends one name prefix by the keys' own timestamps).
    internal async Task VerifyBrowse120(string root,Action<bool,string> check)
    {
        SetSinglePane(true);SetActive(Left);
        async Task<bool> Until(Func<bool> done,int ms=15000)
        {
            for(var started=Environment.TickCount64;Environment.TickCount64-started<ms;)
            {
                if(done())return true;
                await Task.Delay(100);
            }
            return done();
        }

        // CORE-44: moved away (what the Recycle Bin does), renamed in place, deleted.
        string parent=Directory.CreateDirectory(Path.Combine(root,"browse-120 parent")).FullName;
        string away=Directory.CreateDirectory(Path.Combine(root,"browse-120 elsewhere")).FullName;
        string shown=Directory.CreateDirectory(Path.Combine(parent,"overlaps")).FullName;
        for(int i=0;i<5;i++)File.WriteAllText(Path.Combine(shown,$"o{i:00}.png"),"x");
        File.WriteAllText(Path.Combine(parent,"decisions.json"),"{}");
        await S1Verification.Navigate(Left,shown);
        check(Left.Items.Count()==5,"CORE-44: the folder to be moved lists its five files");
        Directory.Move(shown,Path.Combine(away,"overlaps"));
        bool moved=await Until(()=>string.Equals(Left.Dir.TrimEnd('\\'),parent,StringComparison.OrdinalIgnoreCase)&&Left.Items.Any(e=>e.Name=="decisions.json"));
        check(moved&&!Left.Items.Any(e=>e.Name=="overlaps"),"CORE-44: a shown folder moved away outside Pathweft is noticed and the pane shows its parent, without the moved folder");

        string renamed=Directory.CreateDirectory(Path.Combine(parent,"stages")).FullName;
        File.WriteAllText(Path.Combine(renamed,"plate.sha256"),"0");
        await S1Verification.Navigate(Left,renamed);
        string newName=Path.Combine(parent,"stages renamed");
        Directory.Move(renamed,newName);
        bool followed=await Until(()=>string.Equals(Left.Dir.TrimEnd('\\'),newName,StringComparison.OrdinalIgnoreCase)&&Left.Items.Any(e=>e.Name=="plate.sha256"));
        check(followed,"CORE-44: a shown folder renamed in place outside Pathweft is followed to its new name");

        string deleted=Directory.CreateDirectory(Path.Combine(parent,"deleted")).FullName;
        File.WriteAllText(Path.Combine(deleted,"a.txt"),"a");
        await S1Verification.Navigate(Left,deleted);
        Directory.Delete(deleted,true);
        bool gone=await Until(()=>string.Equals(Left.Dir.TrimEnd('\\'),parent,StringComparison.OrdinalIgnoreCase)&&!Left.Items.Any(e=>e.Name=="deleted"));
        check(gone,"CORE-44: a shown folder deleted outside Pathweft is noticed and the pane shows its parent");

        // CORE-45: type-to-find.
        string names=Directory.CreateDirectory(Path.Combine(root,"browse-120 names")).FullName;
        foreach(var n in new[]{"alpha.txt","t1.txt","tab.txt","tra.txt","trim.txt","zz.txt"})File.WriteAllText(Path.Combine(names,n),n);
        await S1Verification.Navigate(Left,names);
        string Selected()=>(Left.List.SelectedItem as Entry)?.Name;
        int t=100000;
        Left.List.Find("t",t);Left.List.Find("r",t+300);
        check(Selected()=="tra.txt"&&Left.List.FindPrefix=="tr","CORE-45: typing t then r within the pause selects the first name starting with \"tr\"");
        Left.List.Find("i",t+600);
        check(Selected()=="trim.txt","CORE-45: a third letter narrows to \"tri\"");
        // The UI thread is held longer than the pause after a jump (as a slow preview would); the next key's own
        // timestamp is still within the pause, so it extends the prefix.
        Left.List.Find("t",t+5000);
        Thread.Sleep(FileList.FindPause+500);
        Left.List.Find("a",t+5200);
        check(Selected()=="tab.txt"&&Left.List.FindPrefix=="ta","CORE-45: a key typed within the pause but read after more than the pause (a busy UI thread) extends the prefix");
        Left.List.Find("z",t+9000);
        check(Selected()=="zz.txt"&&Left.List.FindPrefix=="z","CORE-45: after a pause a letter starts a new prefix");
        Left.List.Find("t",t+12000);var first=Selected();Left.List.Find("t",t+12200);var second=Selected();
        check(first=="t1.txt"&&second=="tab.txt","CORE-45: the same letter again steps to the next name starting with it");
        // Through the list's own text input, as keys arrive.
        await Task.Delay(FileList.FindPause+200);
        void Type(string text)=>Left.List.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current,Left.List,text)){RoutedEvent=System.Windows.Input.TextCompositionManager.TextInputEvent});
        Type("t");Type("r");
        check(Selected()=="tra.txt","CORE-45: t then r typed into the list select the first name starting with \"tr\"");
        string typed=HelpWindow.TextForVerification("Type a name")??"",elsewhere=HelpWindow.TextForVerification("Changes made elsewhere")??"";
        check(typed.Contains("within a second")&&typed.Contains("tr")&&typed.Contains("same letter again"),"CORE-45 Help: type a name");
        check(elsewhere.Contains("Recycle Bin")&&elsewhere.Contains("nearest folder that still exists")&&elsewhere.Contains("renamed"),"CORE-44 Help: a folder changed elsewhere");
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        await S1Verification.Snapshot(this,root,"browse-120-type-to-find");
        check(HiddenTrialPresentation.ForegroundViolations==0,"S120 browse checks do not activate the host desktop");
    }
}
#endif
