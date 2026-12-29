#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileExplorer.Search;

namespace FileExplorer;

public partial class MainWindow
{
    internal async Task VerifySpaceStartup23(string root,Action<bool,string> check)
    {
        Settings.Preview=false;ApplyPreview();SetActive(Left);
        string folder=Directory.CreateDirectory(Path.Combine(root,"occupied SDK é 子")).FullName;
        string nested=Directory.CreateDirectory(Path.Combine(folder,"nested")).FullName;
        File.WriteAllBytes(Path.Combine(folder,"direct.bin"),new byte[17]);
        File.WriteAllBytes(Path.Combine(nested,"nested.bin"),new byte[304]);
        Left.SetSizingSuspended(true);Right.SetSizingSuspended(true);
        await Task.WhenAll(Left.StopSizingAsync(),Right.StopSizingAsync());
        await S1Verification.Navigate(Left,folder);
        // CORE-32: a held index service (it reads requests and never answers) is waited for, never replaced by a
        // disk walk on a timer; Ctrl+R stops the wait and measures on disk.
        using var slow=new FakeIndexService{Hold=true};
        var service=IndexedSearch.ServiceOverride;
        IndexedSearch.ServiceOverride=new IndexServiceClient(slow.Name);
        var visits=new System.Collections.Concurrent.ConcurrentBag<string>();
        try
        {
            SpaceScan.BeforeEnumeration=(path,token)=>visits.Add(path);
            AnalyzeSpaceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(Left.SpaceActivity.Visibility==Visibility.Visible&&!Left.SpaceActivity.IsIndeterminate,"Reduced-motion initial loading remains visible while startup is active");
            await Task.Delay(TimeSpan.FromSeconds(6)); // longer than the 5-second wait that used to start a disk walk
            check(!Left.SpaceCompletion.IsCompleted&&visits.IsEmpty&&!slow.Requests.IsEmpty,"While the index service does not answer, the analysis waits for it and reads no folder on disk ("+visits.Count+" read)");
            Left.Refresh(force:true,measure:true);
            await Left.SpaceCompletion;
            check(Left.FolderTotal==321&&Left.Items.Count()==2&&Left.Items.OfType<SpaceEntry>().All(row=>row.State==SpaceState.Complete),"Ctrl+R stops waiting for the index and measures the nested fixture on disk to exact totals");
            check(Left.SpaceActivity.Visibility==Visibility.Collapsed,"Actual completion ends the initial loading indicator");
        }
        finally
        {
            SpaceScan.BeforeEnumeration=null;IndexedSearch.ServiceOverride=service;slow.Hold=false;
            await Left.EndSpaceAsync();
        }
        var previous=Left.SpaceAdmission;
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Left.SpaceAdmission=()=>held.Task;
        try
        {
            Settings.Animations=true;
            AnalyzeSpaceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(Left.SpaceActivity.Visibility==Visibility.Visible&&Left.SpaceActivity.IsIndeterminate==Motion.On,"Initial loading follows application and Windows motion preferences during real held admission");
            await VerifyCapacityColors23(root,check);
        }
        finally{held.TrySetResult();await Left.SpaceCompletion;await Left.EndSpaceAsync();Left.SpaceAdmission=previous;Settings.Animations=false;}
        string reported=@"D:\Tools\Modern VLC";
        if(Directory.Exists(reported))
        {
            await S1Verification.Navigate(Left,reported);
            AnalyzeSpaceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Left.SpaceCompletion;
            check(Left.Items.Any()&&Left.SpaceSummary.Status is "Measured" or "Indexed"&&Left.SpaceActivity.Visibility==Visibility.Collapsed,"Read-only analysis of the reported Modern VLC path reaches a populated terminal tree");
            await Left.EndSpaceAsync();
        }
        // L8: lazy row tooltip populates on open, suppresses tip-less rows, and updates on recycled icon-view tiles.
        var tipDir = Path.Combine(root, "tip-check");
        Directory.CreateDirectory(tipDir);
        for (int i = 0; i < 60; i++) File.WriteAllText(Path.Combine(tipDir, $"item-{i:D2}.txt"), "x");
        await S1Verification.Navigate(Left, tipDir);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var upItem = Left.List.Items.OfType<Entry>().FirstOrDefault(e => e.IsUp);
        var fileItem = Left.Items.FirstOrDefault(e => !e.IsUp);
        var fileRow = fileItem != null ? Left.List.ItemContainerGenerator.ContainerFromItem(fileItem) as ListViewItem : null;
        check(fileRow != null && !Left.OpenToolTipForVerification(fileRow) && Equals(fileRow.ToolTip, fileItem.Tip), "Lazy tooltip populates Entry.Tip on ToolTipOpening");
        var upRow = upItem != null ? Left.List.ItemContainerGenerator.ContainerFromItem(upItem) as ListViewItem : null;
        if (upRow != null) upRow.ToolTip = "stale-tip";
        check(upRow != null && Left.OpenToolTipForVerification(upRow) && string.IsNullOrEmpty(upRow.ToolTip as string), "Lazy tooltip suppresses rows without a tip and clears stale tips");
        Left.SetView(PaneView.ViewMode.IconsL);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var lastItem = Left.Items.Last();
        Left.List.ScrollIntoView(lastItem);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var lastTile = Left.List.ItemContainerGenerator.ContainerFromItem(lastItem) as ListViewItem;
        check(lastTile != null && !Left.OpenToolTipForVerification(lastTile) && Equals(lastTile.ToolTip, lastItem.Tip), "Recycled icon tile shows the new item's tooltip after scrolling");
        Left.SetView(PaneView.ViewMode.Details);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
    async Task VerifyCapacityColors23(string root,Action<bool,string> check)
    {
        Settings.WindowsAccent=false;Settings.Accent="#D45D82";
        foreach(string theme in new[]{"dark","light"})
        {
            Settings.NativeMode=theme;ApplyAppearance();
            foreach(long free in new[]{201L,200L,100L})
            {
                var row=new DriveRow("D:\\","Test","NTFS",1000,free,false,"Test",DriveType.Fixed);
                var expected=DrivePresentation.Fill(1000,free);
                var button=DriveButton(row);
                var fill=((Grid)button.Content).Children.OfType<Grid>().Single(grid=>grid.Height==2).Children.OfType<Border>().Last();
                shownDrives=new(){row};UpdateStats();
                check(ReferenceEquals(fill.Background,expected)&&ReferenceEquals(DriveFill.Background,expected),"Sidebar and summary disk bars share capacity colors without a duplicate address strip: "+theme+"/"+free);
            }
            var firstRow=new DriveRow("D:\\","Test","NTFS",1000_000_000_000,201_000_000_000,false,"Test",DriveType.Fixed);
            var secondRow=new DriveRow("D:\\","Test","NTFS",1000_000_000_000,100_000_000_000,false,"Test",DriveType.Fixed);
            ApplyDriveRows(new(){firstRow});
            var firstButton=Drives.Children.OfType<Button>().Single();
            ApplyDriveRows(new(){secondRow});
            var updatedButton=Drives.Children.OfType<Button>().Single();
            var updatedText=((Grid)updatedButton.Content).Children.OfType<TextBlock>().Last().Text;
            var updatedFill=((Grid)updatedButton.Content).Children.OfType<Grid>().Single(grid=>grid.Height==2).Children.OfType<Border>().Last().Background;
            check(ReferenceEquals(firstButton,updatedButton)&&updatedText.StartsWith("900",StringComparison.Ordinal)&&ReferenceEquals(updatedFill,DrivePresentation.Fill(secondRow.Total,secondRow.Free)),"Drive free-space refresh updates the existing sidebar button in place: "+theme);
            Settings.TextScale=1;ApplyAppearance();
            await S1Verification.Snapshot(this,root,"space-starting-"+theme);
        }
        // L9: drive connection cache hits on internal drives when only free space changes, and reloads after clear.
        ClearDriveConnectionCache();
        DriveConnectionReadsForVerification = 0;
        DriveConnectionsReaderForVerification = names => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var r1 = new DriveRow("C:\\", "System", "NTFS", 500_000_000_000, 200_000_000_000, false, "System", DriveType.Fixed);
            var r2 = new DriveRow("C:\\", "System", "NTFS", 500_000_000_000, 199_000_000_000, false, "System", DriveType.Fixed);
            var out1 = AttachDriveConnections(new() { r1 });
            var out2 = AttachDriveConnections(new() { r2 });
            check(DriveConnectionReadsForVerification == 1 && out1[0].Connection == "" && out2[0].Connection == "", "Drive connection cache skips re-probing internal drives when only free space changes");
            ClearDriveConnectionCache();
            AttachDriveConnections(new() { r2 });
            check(DriveConnectionReadsForVerification == 2, "Clearing drive connection cache forces a fresh probe");
        }
        finally
        {
            DriveConnectionsReaderForVerification = null;
            ClearDriveConnectionCache();
        }
        check(((SolidColorBrush)DrivePresentation.Fill(79.9)).Color==Color.FromRgb(0,120,212)&&((SolidColorBrush)new Entry{DriveTotal=1000,DriveFree=201}.DriveColor).Color==Color.FromRgb(0,120,212),"Healthy blue and the This PC binding remain independent of the custom accent");
    }
}
#endif
