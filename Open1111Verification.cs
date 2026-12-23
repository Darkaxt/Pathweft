#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using System.Text.Json;
using System.Windows.Media;

namespace FileExplorer;

public partial class MainWindow
{
    // Diagnostic reproduction of the shared Open route; no associated user app
    // is launched and no media content is read.
    async Task VerifyOpen1111(string root, Action<bool,string> check)
    {
        var folder=Directory.CreateDirectory(Path.Combine(root,"open-routing")).FullName;
        var dispatches=new List<ProcessStartInfo>();
        bool editor=Settings.InternalEditor;
        try
        {
            Left.ExternalOpenForVerification=dispatches.Add;
            // a picture opens in the preview's own window since PREVIEW-43 (browse-120 scenario), not with its Windows association
            foreach(string name in new[]{"video.mp4","video.mkv","video.ts","sound.mp3","document.pdf","workbook.xlsx","unknown.pw1111","program.exe","script.cmd"})
                File.WriteAllBytes(Path.Combine(folder,name),name.EndsWith(".ts")?new byte[]{0,1,2,3}:Array.Empty<byte>());
            await S1Verification.Navigate(Left,folder);
            foreach(bool enabled in new[]{false,true})
            {
                Settings.InternalEditor=enabled;
                foreach(var entry in Left.Items.Where(e=>!e.IsDir&&!e.IsUp).ToArray())
                {
                    Left.List.SelectedItem=entry;
                    await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    Left.List.ScrollIntoView(entry);Left.List.UpdateLayout();
                    var row=(ListViewItem)Left.List.ItemContainerGenerator.ContainerFromItem(entry);
                    check(row!=null,"Generated file row: "+entry.Name);
                    int before=dispatches.Count;
                    Left.List.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Control.MouseDoubleClickEvent,Source=row});
                    check(dispatches.Count==before+1&&dispatches[^1].FileName==entry.Path,"Double-click dispatches "+entry.Name+"; editor="+enabled);
                    // The actual custom menu command uses the same method.
                    var menu=ItemMenu(Left,new(){entry});
                    try{((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
                    finally{menu.IsOpen=false;menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));}
                    check(dispatches.Count==before+2&&dispatches[^1].FileName==entry.Path,"Context Open dispatches "+entry.Name+"; editor="+enabled);
                    SetActive(Left);
                    OnPreviewKeyDown(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(this),Environment.TickCount,Key.F3){RoutedEvent=Keyboard.PreviewKeyDownEvent,Source=Left.List});
                    check(dispatches.Count==before+3&&dispatches[^1].FileName==entry.Path,"Shared Enter/F3 command dispatches "+entry.Name+"; editor="+enabled);
                }
            }
            check(dispatches.All(p=>p.UseShellExecute&&p.WorkingDirectory==folder),"All ordinary file types use Windows association dispatch with their containing directory");
            var failed=Left.Items.Single(e=>e.Name=="video.mp4");Left.List.SelectedItem=failed;
            bool HasMessage()=>((GridView)Left.List.View).Columns.Any(c=>Equals(c.Header,"Message")||colText(c.Header)=="Message");
            string colText(object header)=>header is Panel panel?string.Join("",panel.Children.OfType<TextBlock>().Select(t=>t.Text)):header?.ToString();
            IEnumerable<DependencyObject> Tree(DependencyObject node){for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var child=VisualTreeHelper.GetChild(node,i);yield return child;foreach(var descendant in Tree(child))yield return descendant;}}
            check(!HasMessage(),"Message column is absent while no row has a failure");
            string previousStatus=Status.Text;
            Left.ExternalOpenForVerification=_=>throw new System.ComponentModel.Win32Exception(unchecked((int)0x800401F5),"The registered application could not be found. Fixture launch error, with enough detail to test clipping and the complete tooltip.");
            Left.OpenSelected();await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            check(failed.Message.StartsWith("Could not open:")&&HasMessage()&&Status.Text==previousStatus,"A failed shared Open adds its row message and dynamic column without replacing the bottom path/status");
            Left.List.ScrollIntoView(failed);Left.List.UpdateLayout();
            check(Tree(Left.List).OfType<TextBlock>().Any(t=>t.Text==failed.Message&&Equals(t.ToolTip,failed.Message)),"The rendered Message cell binds full error text and complete tooltip");
            await S1Verification.Snapshot(this,root,"open-message-native-dark");
            Left.ExternalOpenForVerification=dispatches.Add;Left.OpenSelected();
            await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            check(failed.Message==""&&!HasMessage(),"Successful retry clears the row error and removes the now-empty Message column");
            string key=Guid.NewGuid().ToString("N"),extension=".pw1111"+key,progId="Pathweft.OpenProbe."+key;
            string classes=@"Software\Classes\";
            check(Registry.CurrentUser.OpenSubKey(classes+extension)==null&&Registry.CurrentUser.OpenSubKey(classes+progId)==null,"Unique synthetic association absent before trial");
            try
            {
                using(var association=Registry.CurrentUser.CreateSubKey(classes+extension))association.SetValue("",progId);
                using(var command=Registry.CurrentUser.CreateSubKey(classes+progId+@"\shell\open\command"))command.SetValue("","\""+Environment.ProcessPath+"\" \"--open1111-receiver=%1\"");
                foreach(string basename in new[]{"ordinary","name with spaces","unicode-ñ-文件"})
                {
                    string path=Path.Combine(folder,basename+extension);File.WriteAllText(path,"Synthetic association receiver fixture");
                }
                await S1Verification.Navigate(Left,folder);
                foreach(string target in Left.Items.Where(e=>Path.GetExtension(e.Path)==extension).Select(e=>e.Path).ToArray())
                {
                    // The previous receipt refreshes the live listing; select the current row for this path, not a replaced one.
                    var entry=Left.Items.First(e=>e.Path==target);
                    Left.List.SelectedItem=entry;
                    check(Left.Selected.Count==1&&Left.Selected[0].Path==target,"The receiver trial selects "+entry.Name);
                    Process receiver=null;
                    Left.ExternalOpenForVerification=start=>receiver=Process.Start(start)??throw new InvalidOperationException("Shell returned no receiver process");
                    Left.OpenSelected();
                    check(receiver!=null,"Real ShellExecute accepted synthetic file "+entry.Name);
                    using(receiver){await receiver.WaitForExitAsync();check(receiver.ExitCode==0,"Association receiver exited successfully");}
                    using var receipt=JsonDocument.Parse(File.ReadAllText(entry.Path+".receipt.json"));
                    check(receipt.RootElement.GetProperty("path").GetString()==entry.Path&&receipt.RootElement.GetProperty("directory").GetString()==folder,"Actual Windows association delivers intact path and working directory: "+entry.Name);
                }
            }
            finally{Registry.CurrentUser.DeleteSubKeyTree(classes+extension,false);Registry.CurrentUser.DeleteSubKeyTree(classes+progId,false);}
            check(Registry.CurrentUser.OpenSubKey(classes+extension)==null&&Registry.CurrentUser.OpenSubKey(classes+progId)==null,"Synthetic association removed without modifying user associations");
            Left.ExternalOpenForVerification=dispatches.Add;
            Directory.CreateDirectory(Path.Combine(folder,"child"));await S1Verification.Navigate(Left,folder);
            Left.List.SelectedItem=Left.Items.Single(e=>e.Name=="child");Left.OpenSelected();
            await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            check(Left.Dir==Path.Combine(folder,"child"),"Ordinary directories still navigate internally");
            string css=Path.Combine(folder,"plain.css");File.WriteAllText(css,"body { color: #336699; } /* Opening contract fixture */");
            Settings.InternalEditor=true;check(EditorWindow.TryOpen(css)&&EditorWindow.OwnsArchiveCopy(css),"Readable supported text retains the enabled editor contract");
            await EditorWindow.CaptureForVerification(Path.Combine(root,"open-editor-css"),light:false);
            await EditorWindow.CloseForVerification();
            // CORE-37: a web page opens in its browser on double-click and Enter, also with the editor setting on; F4 still edits it
            foreach(string page in new[]{"page.html","page.htm","image.svg"})File.WriteAllText(Path.Combine(folder,page),page.EndsWith(".svg")?"<svg xmlns=\"http://www.w3.org/2000/svg\"/>":"<html><body>Browser fixture</body></html>");
            await S1Verification.Navigate(Left,folder);
            foreach(string page in new[]{"page.html","page.htm","image.svg"})
            {
                int before=dispatches.Count;Left.List.SelectedItem=Left.Items.Single(e=>e.Name==page);Left.OpenSelected();
                await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                check(dispatches.Count==before+1&&dispatches[^1].FileName==Path.Combine(folder,page)&&!EditorWindow.HasOpenWindow,"Double-click opens "+page+" with its Windows association, not the editor, with the editor setting on");
            }
            check(EditorWindow.IsText(Path.Combine(folder,"page.html")),"A web page stays editable with F4 and Edit");
            Settings.InternalEditor=false;
            File.WriteAllBytes(Path.Combine(folder,"image.png"),Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
            string zip=Path.Combine(root,"open-fixture.zip");
            using(var archive=System.IO.Compression.ZipFile.Open(zip,System.IO.Compression.ZipArchiveMode.Create))System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive,Path.Combine(folder,"image.png"),"image.png");
            await S1Verification.Navigate(Left,zip);var archived=Left.Items.Single(e=>e.Name=="image.png");
            ArchiveConsumerForVerification=_=>throw new System.ComponentModel.Win32Exception(2,"Fixture archive consumer unavailable");
            await OpenArchiveEntry(Left,archived);await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            check(archived.Message.StartsWith("Could not open archive entry:")&&HasMessage(),"Archive working-copy launch failures use the same row message column");
            string consumed=null;ArchiveConsumerForVerification=path=>{consumed=path;return null;};
            await OpenArchiveEntry(Left,archived);await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            check(archived.Message==""&&!HasMessage()&&File.Exists(consumed),"Successful archive retry clears its failure and preserves the extracted consumer copy");
            check(ArchiveContent.Root.StartsWith(DataFolder.Bulk+"\\",StringComparison.OrdinalIgnoreCase),"New archive working copies use the explicit non-Roaming bulk root");
            Left.List.SelectedItem=archived;
            var cancelled=Left.CreateDragData();
            var exported=(string[])cancelled.GetData(DataFormats.FileDrop);
            check(exported.Length==1&&File.Exists(exported[0]),"External drag materializes the selected entry in bulk storage");
            Left.CompleteDrag(DragDropEffects.None);
            check(!File.Exists(exported[0]),"Cancelled or failed drag automatically discards its materialized copy");
            var accepted=Left.CreateDragData();var handed=(string[])accepted.GetData(DataFormats.FileDrop);
            Left.CompleteDrag(DragDropEffects.Copy);
            check(File.Exists(handed[0]),"An accepted external drag preserves the actual consumer copy");
            ArchiveContent.ReleaseStale(_=>false,DateTime.UtcNow.AddMinutes(30));
            check(File.Exists(handed[0]),"A handed-out copy stays for its first hour");
            using(File.Open(handed[0],FileMode.Open,FileAccess.Read,FileShare.Read))ArchiveContent.ReleaseStale(_=>false,DateTime.UtcNow.AddHours(2));
            check(File.Exists(handed[0]),"A stale handed-out copy stays while a program holds it open");
            ArchiveContent.ReleaseStale(f=>f==handed[0],DateTime.UtcNow.AddHours(2));
            check(File.Exists(handed[0]),"A stale handed-out copy stays while an editor tab owns it");
            ArchiveContent.ReleaseStale(_=>false,DateTime.UtcNow.AddHours(2));
            check(!Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(handed[0]))),"A handed-out copy is released automatically after an hour once nothing holds it");
            string legacy=Path.Combine(Settings.Dir,"archive-content",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(legacy,"data"));
            File.WriteAllText(Path.Combine(legacy,"data","legacy.txt"),"Retained external consumer");
            var legacyRecord=new ArchiveContent.Record(Path.GetFileName(legacy),zip,"opened file",new[]{@"data\legacy.txt"},new[]{"data"});
            File.WriteAllText(Path.Combine(legacy,"lease.json"),JsonSerializer.Serialize(legacyRecord));
            var retainedLegacy=ArchiveContent.Retained().Single(r=>r.Id==legacyRecord.Id);
            check(ArchiveContent.Location(retainedLegacy)==legacy&&File.Exists(Path.Combine(legacy,"data","legacy.txt")),"Legacy external copies keep their original paths after bulk storage changes");
            ArchiveContent.Release(retainedLegacy);
            check(!Directory.Exists(legacy),"Explicit release addresses the correct legacy copy rather than the new bulk root");
            string makeLease(string purpose,string file="item.txt")
            {
                string id=Guid.NewGuid().ToString("N"),dir=Path.Combine(ArchiveContent.Root,id);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir,file),"fixture");
                File.WriteAllText(Path.Combine(dir,"lease.json"),JsonSerializer.Serialize(new ArchiveContent.Record(id,zip,purpose,new[]{file},Array.Empty<string>())));
                return dir;
            }
            string previewDir=makeLease("preview"),nestedDir=makeLease("nested archive"),unsavedDir=makeLease(ArchiveContent.UnsavedNested),openedDir=makeLease("opened file"),dragDir=makeLease("drag export");
            ArchiveContent.ReleaseStale(_=>false,DateTime.UtcNow.AddDays(2));
            check(Directory.Exists(previewDir)&&Directory.Exists(nestedDir)&&Directory.Exists(unsavedDir),"ReleaseStale keeps preview, nested archive and unsaved nested copies even after a day");
            check(!Directory.Exists(openedDir)&&!Directory.Exists(dragDir),"ReleaseStale releases old opened-file and drag-export copies");
            string sharedDir=makeLease("opened file");
            using(File.Open(Path.Combine(sharedDir,"item.txt"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))ArchiveContent.ReleaseStale(_=>false,DateTime.UtcNow.AddDays(2));
            check(Directory.Exists(sharedDir)&&File.Exists(Path.Combine(sharedDir,"item.txt")),"ReleaseStale keeps a copy held open with FileShare.ReadWrite | FileShare.Delete");
            ArchiveContent.ReleaseStale(_=>false,DateTime.UtcNow.AddDays(2));
            string nullFilesId=Guid.NewGuid().ToString("N"),nullFilesDir=Path.Combine(ArchiveContent.Root,nullFilesId);
            Directory.CreateDirectory(nullFilesDir);
            File.WriteAllText(Path.Combine(nullFilesDir,"lease.json"),$"{{\"Id\":\"{nullFilesId}\",\"Archive\":\"x.zip\",\"Purpose\":\"opened file\",\"Files\":null,\"Directories\":[]}}");
            check(!ArchiveContent.Retained().Any(r=>r.Id==nullFilesId)&&Directory.Exists(nullFilesDir),"Retained skips a lease with null Files and leaves its folder intact");
            Directory.Delete(nullFilesDir,true);
            ArchiveContent.ReleaseNested();
            check(!Directory.Exists(nestedDir)&&Directory.Exists(unsavedDir),"ReleaseNested removes nested archive copies but keeps UnsavedNested copies");
            foreach(string keepDir in new[]{previewDir,unsavedDir})ArchiveContent.Release(ArchiveContent.Retained().Single(r=>r.Id==Path.GetFileName(keepDir)));
            string dropZip=Path.Combine(root,"drop-fixture.zip");
            using(var archive=System.IO.Compression.ZipFile.Open(dropZip,System.IO.Compression.ZipArchiveMode.Create)){System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive,zip,"inner.zip");System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive,Path.Combine(folder,"image.png"),"reports.zip/image.png");}
            check(!PaneView.DropTargetResolved(Path.Combine(dropZip,"inner.zip","sub"))&&PaneView.DropTargetResolved(Path.Combine(dropZip,"reports.zip"))&&PaneView.DropTargetResolved(folder),"DropTargetResolved refuses an unopened nested archive, accepts a folder named like an archive and a plain folder");
            string markDir=makeLease("nested archive");string markFile=Path.Combine(markDir,"item.txt");
            ArchiveContent.MarkUnsaved(markFile);bool marked=ArchiveContent.Retained().Single(r=>r.Id==Path.GetFileName(markDir)).Purpose==ArchiveContent.UnsavedNested;ArchiveContent.ReleaseNested();
            bool keptMarked=Directory.Exists(markDir);ArchiveContent.MarkUnsaved(markFile,unsaved:false);ArchiveContent.ReleaseNested();
            check(marked&&keptMarked&&!Directory.Exists(markDir),"A nested copy is protected before its edit is published and released only after its write-back is confirmed");
            string badId=Guid.NewGuid().ToString("N"),badDir=Path.Combine(ArchiveContent.Root,badId);Directory.CreateDirectory(badDir);File.WriteAllText(Path.Combine(badDir,"item.txt"),"fixture");
            File.WriteAllText(Path.Combine(badDir,"lease.json"),JsonSerializer.Serialize(new ArchiveContent.Record(badId,zip,"opened file",new[]{"item.txt"},new[]{"bad\0name"})));
            check(!ArchiveContent.Retained().Any(r=>r.Id==badId)&&ArchiveContent.ReleaseStale(_=>false,DateTime.UtcNow.AddDays(2))>=0&&File.Exists(Path.Combine(badDir,"item.txt")),"A record naming an invalid member is skipped and left intact by the sweep");
            Directory.Delete(badDir,true);
            string backup=Path.Combine(root,"link-target"),linkId=Guid.NewGuid().ToString("N"),linkCopy=Path.Combine(backup,"archive-content",linkId);Directory.CreateDirectory(linkCopy);
            File.WriteAllText(Path.Combine(linkCopy,"item.txt"),"backup");File.WriteAllText(Path.Combine(linkCopy,"lease.json"),JsonSerializer.Serialize(new ArchiveContent.Record(linkId,zip,"opened file",new[]{"item.txt"},Array.Empty<string>())));
            string junction=Path.Combine(root,"linked-bulk");using(var mk=Process.Start(new ProcessStartInfo("cmd.exe",$"/d /c mklink /J \"{junction}\" \"{backup}\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})){mk.WaitForExit();}
            bool refused=false;try{ArchiveContent.Release(new ArchiveContent.Record(linkId,zip,"opened file",new[]{"item.txt"},Array.Empty<string>()){StorageRoot=Path.Combine(junction,"archive-content")});}catch(IOException){refused=true;}
            check(Directory.Exists(junction)&&refused&&File.Exists(Path.Combine(linkCopy,"item.txt"))&&File.Exists(Path.Combine(linkCopy,"lease.json")),"A working copy reached through a linked storage folder is refused and its data and record survive");
            Directory.Delete(junction);Directory.Delete(backup,true);
            check(DataFolder.ResolveBulk(root,true)==Path.Combine(root,"Runtime"),"Isolated profiles remain self-contained");
            string configured=Path.Combine(root,"storage-choice");Directory.CreateDirectory(configured);
            File.WriteAllText(Path.Combine(configured,"data-root.txt"),Path.Combine(root,"chosen-data"));
            check(DataFolder.ResolveBulk(configured,false)==Path.Combine(root,"chosen-data"),"A small setting selects a non-system bulk directory");
            File.WriteAllText(Path.Combine(configured,"data-root.txt"),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            bool systemRefused=false;try{_ = DataFolder.ResolveBulk(configured,false);}catch(IOException){systemRefused=true;}
            check(systemRefused,"Unavailable/invalid bulk configuration never silently falls back to system storage");
            string sid=System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            check(DataFolder.DefaultBulk(@"C:\",[new DriveInfo("C")])==DataFolder.SystemFallback
                &&DataFolder.DefaultBulk(@"C:\",[new DriveInfo("D"),new DriveInfo("C")])==Path.Combine(@"D:\AppData\Pathweft",sid),"A first start uses the first local data drive, and local application data only when Windows' drive is the only one");
            File.WriteAllText(Path.Combine(configured,"data-root.txt"),DataFolder.SystemFallback);
            check(DataFolder.ResolveBulk(configured,false)==DataFolder.SystemFallback,"The recorded single-drive fallback is accepted on later starts");
            char missing=Enumerable.Range('E',22).Select(c=>(char)c).First(c=>!Directory.Exists(c+@":\"));
            File.WriteAllText(Path.Combine(configured,"data-root.txt"),missing+@":\Pathweft-data");
            bool missingRefused=false;try{_ = DataFolder.ResolveBulk(configured,false);}catch(IOException){missingRefused=true;}
            check(missingRefused,"A recorded data drive that is missing is reported rather than replaced");
            string fresh=Path.Combine(root,"storage-fresh");
            string first=DataFolder.ResolveBulk(fresh,false);
            check(first==Path.Combine(@"D:\AppData\Pathweft",sid)&&File.ReadAllText(Path.Combine(fresh,"data-root.txt"))==first&&DataFolder.ResolveBulk(fresh,false)==first,"A first start records its choice, so later starts cannot drift: "+first);
            var cacheFolder=Directory.CreateDirectory(Path.Combine(root,"cached-folder"));
            SizeCache.Set(cacheFolder.FullName,cacheFolder.LastWriteTimeUtc,12345);SizeCache.Save();
            check(SizeCache.Get(cacheFolder.FullName,cacheFolder.LastWriteTimeUtc)==12345&&File.Exists(SizeCache.FilePath)&&SizeCache.FilePath.StartsWith(DataFolder.Cache+"\\",StringComparison.OrdinalIgnoreCase),"Folder-size persistence writes actual data under the bulk cache root");
            check(Directory.Exists(DataFolder.WebView2)&&DataFolder.WebView2.StartsWith(DataFolder.Bulk+"\\",StringComparison.OrdinalIgnoreCase),"The actual served editor creates its WebView2 profile under bulk storage");
            await VerifyStorageLocation1111(root,check);
            check(HiddenTrialPresentation.ForegroundViolations==0,"Opening/error/editor checks did not activate a host test window");
            Environment.SetEnvironmentVariable("PATHWEFT_DESKTOP_TEST_PROFILE",Settings.Profile);
            try{check(DesktopLaunch.FromSetup(true)==0,"Desktop-context resume helper returns its actual completion through the current-user result channel without touching host settings");}
            finally{Environment.SetEnvironmentVariable("PATHWEFT_DESKTOP_TEST_PROFILE",null);}
        }
        finally{Left.ExternalOpenForVerification=null;ArchiveConsumerForVerification=null;Settings.InternalEditor=editor;if(EditorWindow.HasOpenWindow)await EditorWindow.CloseForVerification();}
    }
}
#endif
