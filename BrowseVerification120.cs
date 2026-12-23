#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace FileExplorer;
public partial class MainWindow
{
    // S120: CORE-44 (the shown folder moved, deleted or renamed outside Pathweft) and CORE-45 (type-to-find
    // extends one name prefix by the keys' own timestamps).
    static System.Windows.Controls.TextBox RenameField(System.Windows.DependencyObject from)
    {
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(from);i++)
        {
            var child=System.Windows.Media.VisualTreeHelper.GetChild(from,i);
            if(child is System.Windows.Controls.TextBox{IsVisible:true,Tag:Entry{Renaming:true}} box)return box;
            if(RenameField(child) is { } inner)return inner;
        }
        return null;
    }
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

        // BROWSE-18: the right-click menu of a text field takes the focus without ending the edit.
        static void RightPress(System.Windows.Controls.TextBox box)=>box.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Right){RoutedEvent=UIElement.PreviewMouseRightButtonDownEvent});
        static void FocusTo(System.Windows.Controls.TextBox box,System.Windows.IInputElement to)=>box.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,0,box,to){RoutedEvent=System.Windows.Input.Keyboard.LostKeyboardFocusEvent});
        // Windows' own way in: the opening event travels from the text up through the list, which must leave it to the box.
        static bool TakenByAnother(DependencyObject from)
        {
            var opening=(System.Windows.Controls.ContextMenuEventArgs)Activator.CreateInstance(typeof(System.Windows.Controls.ContextMenuEventArgs),
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,null,[from,true,4d,4d],null);
            ((UIElement)from).RaiseEvent(opening);return opening.Handled;
        }
        Left.EditPath();var address=Left.FilterBox;RightPress(address);
        var fieldMenu=address.ContextMenu;
        check(fieldMenu?.Items.OfType<System.Windows.Controls.MenuItem>().Select(i=>i.Header as string).SequenceEqual(["Cut","Copy","Paste","Select all"])==true
            &&fieldMenu.GetType()==typeof(System.Windows.Controls.ContextMenu),"BROWSE-18: a text field's right-click menu is Pathweft's own, with Cut, Copy, Paste and Select all");
        MenuIcons.Complete(fieldMenu);
        check(!TakenByAnother(address)&&!MenuIcons.NeedingIcons(fieldMenu).Any(i=>MenuIcons.Missing(i.Icon)),"BROWSE-18: nothing takes the address box's menu from it, and each of its commands has an icon");
        FocusTo(address,fieldMenu);
        check(address.IsVisible&&address.Text.TrimEnd('\\')==Left.Dir.TrimEnd('\\')&&address.SelectedText==address.Text,"BROWSE-18: opening that menu keeps the address box open with its text selected");
        Left.List.Focus();fieldMenu.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.ContextMenu.ClosedEvent));
        check(await Until(()=>!address.IsVisible,3000),"BROWSE-18: the address box closes when the focus is elsewhere after the menu");
        string kept=Directory.CreateDirectory(Path.Combine(root,"browse-120 rename")).FullName;File.WriteAllText(Path.Combine(kept,"before.txt"),"x");
        await S1Verification.Navigate(Left,kept);
        var renaming=Left.Items.Single(e=>e.Name=="before.txt");Left.List.SelectedItem=renaming;Left.BeginRename();
        System.Windows.Controls.TextBox renameField=null;
        await Until(()=>(renameField=RenameField(Left.List))!=null,3000);
        RightPress(renameField);
        check(!TakenByAnother(System.Windows.Media.VisualTreeHelper.GetChild(renameField,0))&&renaming.Renaming,"BROWSE-18: the file list leaves a right click in the name being typed to the name's own menu");
        FocusTo(renameField,renameField.ContextMenu);
        check(renaming.Renaming,"BROWSE-18: opening that menu does not end renaming a file");
        FocusTo(renameField,Left.List);
        check(!renaming.Renaming,"BROWSE-18: leaving the name for the list still ends the rename");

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
        // PREVIEW-43: double-clicking a picture shows it in the preview's own window, which follows the selection.
        string pictures=Directory.CreateDirectory(Path.Combine(root,"browse-120 pictures")).FullName;
        foreach(var (name,red) in new[]{("a.png",(byte)255),("b.png",(byte)0)})
        {
            byte[] pixels=Enumerable.Range(0,4).SelectMany(_=>new byte[]{(byte)(255-red),0,red,255}).ToArray();
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(2,2,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,8)));
            using var output=File.Create(Path.Combine(pictures,name));encoder.Save(output);
        }
        bool previewWas=Settings.Preview;Settings.Preview=false;ApplyPreview();
        await S1Verification.Navigate(Left,pictures);
        async Task Shown(){PreviewFollow();await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);await sidePreview.Completion;await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);}
        System.Diagnostics.ProcessStartInfo launched=null;Left.ExternalOpenForVerification=start=>launched=start;
        try
        {
            Left.List.SelectedItem=Left.Items.Single(x=>x.Name=="a.png");Left.OpenSelected();await Shown();
            var window=primary.Window;
            check(launched==null&&primary.Detached&&primary.Mode==PreviewMode.Windowed&&window!=null&&window.IsVisible&&sidePreview.Entry?.Name=="a.png","PREVIEW-43: double-clicking a picture shows it in the preview's own window, not the Windows app");
            Left.List.SelectedItem=Left.Items.Single(x=>x.Name=="b.png");await Shown();
            check(window!=null&&ReferenceEquals(window,primary.Window)&&window.IsVisible&&sidePreview.Entry?.Name=="b.png","PREVIEW-43: with the preview off, the window follows the next file selected in the list");
            // PREVIEW-44: the selection follow running while the window closes (the owner window takes the keyboard back).
            Exception thrown=null;
            if(window!=null)
            {
                window.Closing+=(_,_)=>{try{SetPreviewVisible(primary,false);PreviewFollow();}catch(Exception ex){thrown=ex;}};
                window.Close();await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
            }
            check(window!=null&&thrown==null,"PREVIEW-44: the selection follow while the preview window closes does not end Pathweft: "+thrown?.Message);
            check(!primary.Detached&&primary.Mode==PreviewMode.Sidebar&&primary.Window==null&&primary.Visibility!=System.Windows.Visibility.Visible&&sidePreview.Entry==null&&!Settings.Preview,"PREVIEW-43: closing the picture's window ends it; with the preview off the card goes away and the preview stays off");
            check(window!=null&&!window.IsVisible&&ReferenceEquals(primary.SpareWindow,window),"PREVIEW-45: the picture's window is hidden, not closed");
            // With the preview on and docked, a double-clicked picture's window hides and the card docks again.
            Settings.Preview=true;ApplyPreview();Left.List.SelectedItem=Left.Items.Single(x=>x.Name=="a.png");await Shown();
            // PREVIEW-50 (owner on 1.1.171, "Pathweft just crashed"): the window was left maximized when it was hidden; showing it again must not throw.
            window.WindowState=System.Windows.WindowState.Maximized;
            Left.OpenSelected();await Shown();
            check(primary.Detached&&primary.Mode==PreviewMode.Windowed&&ReferenceEquals(primary.Window,window)&&window.IsVisible,"PREVIEW-45: the next double-clicked picture shows in the same window again");
            check(window.WindowState==System.Windows.WindowState.Maximized&&!window.ShowActivated,"PREVIEW-50: a picture's window hidden while maximized shows again maximized without ending Pathweft");
            window.WindowState=System.Windows.WindowState.Normal;
            window.Close();await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
            check(Settings.Preview&&!primary.Detached&&primary.Mode==PreviewMode.Sidebar&&!window.IsVisible&&sidePreview.Entry?.Name=="a.png","PREVIEW-45: with the preview on, closing the picture's window hides it and the preview docks again, still on");
        }
        finally{Left.ExternalOpenForVerification=null;Settings.Preview=previewWas;ApplyPreview();}
        string pictureHelp=HelpWindow.TextForVerification("Double-click a picture")??"";
        check(pictureHelp.Contains("own window")&&pictureHelp.Contains("arrow"),"PREVIEW-43 Help: double-click a picture");
        string typed=HelpWindow.TextForVerification("Type a name")??"",elsewhere=HelpWindow.TextForVerification("Changes made elsewhere")??"";
        check(typed.Contains("within a second")&&typed.Contains("tr")&&typed.Contains("same letter again"),"CORE-45 Help: type a name");
        check(elsewhere.Contains("Recycle Bin")&&elsewhere.Contains("nearest folder that still exists")&&elsewhere.Contains("renamed"),"CORE-44 Help: a folder changed elsewhere");
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        await S1Verification.Snapshot(this,root,"browse-120-type-to-find");
        check(HiddenTrialPresentation.ForegroundViolations==0,"S120 browse checks do not activate the host desktop");
    }
}
#endif
