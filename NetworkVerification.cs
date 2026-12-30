#if DEBUG
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FileExplorer;

// NET-10 verification (specialist scenario "network"): the Network card and view
// against a fake NET-07 pipe that answers with fixed data, then with no service.
public partial class MainWindow
{
    // Issue 112: the caption slot left of Minimize is Back to files while a view replaces the files, History otherwise.
    bool BackToFilesShown()=>Equals(HistoryButton.Content,"\uE72B")&&Equals(HistoryButton.ToolTip,"Back to files")&&System.Windows.Automation.AutomationProperties.GetName(HistoryButton)=="Back to files";
    bool HistoryShown()=>Equals(HistoryButton.Content,"\uE81C")&&Equals(HistoryButton.ToolTip,HistoryTip)&&System.Windows.Automation.AutomationProperties.GetName(HistoryButton)=="History";
    // SERVICES-01: Settings > Services shows both services; the network section from the fake service's health and Protect answers.
    async Task VerifyServicesPage134(FakeNetworkService fake,Action<bool,string> check,Func<Task> settle)
    {
        var settings=new SettingsWindow(this);HiddenTrialPresentation.Prepare(settings);
        using var client=new NetworkClient(fake.Name);
        settings.ServicesNetwork=client;
        try
        {
            settings.Show();settings.Body.Visibility=Visibility.Visible;settings.ShowPage(SettingsWindow.SettingsPage.Network);await settle();
            await settings.RefreshServices();await settle();
            check(settings.NetworkCard.IsVisible&&!settings.WindowsCard.IsVisible&&settings.IndexStatus.IsDescendantOf(settings.IndexCard)&&settings.ContentIndexPanel.IsDescendantOf(settings.IndexCard)
                &&!settings.IndexStatus.IsDescendantOf(settings.WindowsCard),
                "SETTINGS-03 Settings has dedicated File index and Network monitor pages; each service lives on its own page");
            check(settings.NetworkServiceChips.IsVisible&&!settings.IndexChips.IsVisible&&!settings.HardwareServiceChips.IsVisible&&!settings.ControlDBox.IsVisible,
                "SETTINGS-03 Network monitor shows only the network service");
            settings.ShowPage(SettingsWindow.SettingsPage.Thermals);await settle();
            check(settings.HardwareServiceChips.IsVisible&&!settings.NetworkServiceChips.IsVisible&&!settings.IndexChips.IsVisible,
                "SETTINGS-03 Thermals shows the hardware service at the end");
            settings.ShowPage(SettingsWindow.SettingsPage.Index);await settle();
            check(settings.IndexChips.IsVisible&&!settings.HardwareServiceChips.IsVisible,"SETTINGS-03 File index shows the index service alone");
            settings.ShowPage(SettingsWindow.SettingsPage.Network);await settle();
            for(int i=0;i<50&&settings.NetworkServiceStatus.IsVisible;i++){await Task.Delay(100);await settle();} // the page reads its status when it opens
            string text=settings.ServicesTextForVerification();
            check(text.Contains("Network monitor: Running · Recording")&&text.Contains($"Capture: {123456:N0} events recorded · 0 events lost · 40 ms longest delivery lag (slowest event 850 µs)")
                &&text.Contains("Writing · last write")&&text.Contains($"{4321:N0} rows written since the service started · 12 rows waiting · 0 write errors")
                &&text.Contains("Database: "+MainWindow.Fmt(52_428_800)+" used of "+MainWindow.Fmt(1024L*1024*1024)+" (5%) · bar 0.049 · "+MainWindow.Fmt(60_817_408)+" on disk · ")&&text.Contains(" added a day, about")
                &&text.Contains("History: Each connection since")&&text.Contains("kept 14 days")&&text.Contains("Per month since")&&text.Contains("kept always")
                &&text.Contains("Seen: ")&&text.Contains("812 hosts")&&text.Contains("Protect: ")&&text.Contains("GlassWire move: "),
                "SERVICES-01 the network monitor's state, capture, writing, database, history, Protect and last move: "+text.Replace("\n"," | "));
            check((settings.NetworkDatabaseTiles.ItemsSource as System.Collections.ICollection)?.Count==2&&settings.NetworkDatabaseTiles.IsVisible,"SERVICES-04 the database's size on disk and daily growth are two tiles under its usage bar");
            // SERVICES-02: chips, tiles three to a row, the size bar, the history table and the move row, not lines of text.
            var tiles=settings.NetworkCaptureTiles.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
            var chip=settings.NetworkServiceChips.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
            check(settings.NetworkServiceDetails.IsVisible&&settings.NetworkServiceChips.Items.Count>=2&&chip?.ActualWidth<settings.NetworkServiceChips.ActualWidth/2
                &&settings.NetworkCaptureTiles.Items.Count==3&&settings.NetworkWritingTiles.Items.Count==3&&settings.NetworkSeenTiles.Items.Count==3&&settings.NetworkProtectTiles.Items.Count==3
                &&tiles!=null&&tiles.ActualWidth>40&&tiles.ActualWidth<settings.NetworkCaptureTiles.ActualWidth/2.5
                &&settings.NetworkDatabaseBar.IsVisible&&settings.NetworkDatabaseBar.Value>0.04&&settings.NetworkDatabaseBar.Value<0.06
                &&settings.NetworkHistoryRows.Items.Count==5&&!settings.NetworkServiceStatus.IsVisible,
                "SERVICES-02 the network monitor shows state chips, tiles three to a row, a size bar and a history table");
            CaptureNetwork("9-services",settings.Content as FrameworkElement);
            settings.NetworkServiceDetails.BringIntoView();await settle();
            CaptureNetwork("9b-services-network",settings.Content as FrameworkElement);
            await settings.VerifyNetworkServiceReads892(check);
        }
        finally{settings.Close();}
    }

    // Design review only: with PATHWEFT_NETWORK_CAPTURE set, the scenario renders the window to PNGs there.
    void CaptureNetwork(string name,FrameworkElement element=null)
    {
        string dir=Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE");
        if(string.IsNullOrEmpty(dir)||(element??Content) is not FrameworkElement content||content.ActualWidth<1)return;
        Directory.CreateDirectory(dir);
        var dpi=VisualTreeHelper.GetDpi(content);
        var bitmap=new RenderTargetBitmap((int)(content.ActualWidth*dpi.DpiScaleX),(int)(content.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(content);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(dir,name+".png"));png.Save(file);
    }

    internal async Task VerifyNetwork106(string root,Action<bool,string> check)
    {
        VerifyRollingCard30(check);
        performance.AutomaticIo=false;Settings.Stats=2;ApplyStats();SetSinglePane(true);SetActive(Left);
        await S1Verification.Navigate(Left,root);
        async Task Settle()=>await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        var fake=new FakeNetworkService("Pathweft.Network.Verify."+Guid.NewGuid().ToString("N"));
        using var stop=new CancellationTokenSource();
        var serving=fake.Serve(stop.Token);
        using var client=new NetworkClient(fake.Name);
        // NET-32: a request cancelled while its answer is pending must not hand that answer to the next request.
        fake.Delay=TimeSpan.FromMilliseconds(400);
        using(var cancelled=new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
            try{await client.RequestAsync("hosts",new{start=0,end=1},cancelled.Token);}catch(OperationCanceledException){}
        fake.Delay=TimeSpan.Zero;
        var afterCancel=await client.RequestAsync("live",new{seconds=10},CancellationToken.None);
        check(afterCancel is {} answerAfterCancel&&answerAfterCancel.TryGetProperty("apps",out _)&&!answerAfterCancel.TryGetProperty("hosts",out _),"NET-32 after a cancelled request, the next request gets its own answer, not the cancelled one's");
        performance.UseNetworkClientForVerification(client);
        var started=DateTimeOffset.UtcNow;string Utc(DateTimeOffset t)=>t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        fake.Apps.Add(new{id=24,key="signed:curl",kind="app",name="The curl executable",path=@"C:\Windows\System32\curl.exe",publisher="Microsoft Windows",version="8.9.1",signed=true,first_seen=Utc(started.AddMinutes(-20)),last_seen=Utc(started)});
        fake.Apps.Add(new{id=30,key="signed:svchost",kind="app",name="Host Process for Windows Services",path=@"C:\Windows\System32\svchost.exe",publisher="Microsoft Windows",version="10.0",signed=true,first_seen=Utc(started.AddDays(-40)),last_seen=Utc(started)});
        fake.Apps.Add(new{id=32,key=@"path:c:\tools\foreign.exe",kind="app",name="foreign.exe",path=@"C:\Tools\foreign.exe",publisher=(string)null,version=(string)null,signed=false,first_seen=Utc(started.AddDays(-40)),last_seen=Utc(started)});
        fake.Apps.Add(new{id=33,key=@"path:c:\missing\old.exe",kind="app",name="old.exe",path=@"C:\Missing\old.exe",publisher=(string)null,version=(string)null,signed=false,first_seen=Utc(started.AddDays(-40)),last_seen=Utc(started.AddDays(-35))});
        lock(fake.Rules)fake.Rules.Add((33,"out",@"C:\Missing\old.exe"));
        fake.Apps.Add(new{id=31,key=@"path:c:\tools\refused.exe",kind="app",name="refused.exe",path=@"C:\Tools\refused.exe",publisher=(string)null,version=(string)null,signed=false,first_seen=Utc(started.AddDays(-40)),last_seen=Utc(started)});
        NetworkCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
        check(NetworkMode&&!PerformanceMode&&performance.NetworkOnly&&performance.NetworkCardsForVerification.IsVisible&&!performance.PerformanceCardsShownForVerification,"NET-26 the Network button shows the network widgets as its own mode, without the performance cards");
        check(performance.Selected<0&&!performance.Analysis.IsVisible&&PaneArea.IsVisible&&performance.IsVisible,"NET-30 the Network button only swaps the bottom strip; the files stay in the main pane");
        check(NetworkCommand.IsEnabled&&PerformanceCommand.IsEnabled&&MaintenanceCommand.IsEnabled&&TerminalCommand.IsEnabled&&HiddenToggle.IsEnabled&&AdministratorCommand.IsEnabled&&TransfersButton.IsEnabled&&System.Windows.Automation.AutomationProperties.GetName(NetworkCommand)=="Show folder statistics","TOOLBAR-03 the network widgets with the files shown leave every command enabled");
        PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
        check(PerformanceMode&&!NetworkMode&&performance.PerformanceCardsShownForVerification&&PaneArea.IsVisible&&NetworkCommand.IsEnabled,"TOOLBAR-03 from the network widgets, the Performance button switches straight to the performance cards");
        NetworkCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
        check(NetworkMode&&!PerformanceMode&&performance.NetworkCardsForVerification.IsVisible&&performance.Selected<0,"TOOLBAR-03 and the Network button switches back to the network widgets");
        {
            // NET-57: a widget opens its tab at once while the widgets' first loads still run, and those loads finish into it.
            fake.Delay=TimeSpan.FromMilliseconds(150);
            NetworkCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
            NetworkCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;
            var loading=performance.ProtectLoadForVerification;bool pending=!loading.IsCompleted;
            var clock=Stopwatch.StartNew();
            performance.NetworkCardsForVerification.Children.OfType<Button>().ElementAt(1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            long clickMs=clock.ElapsedMilliseconds;
            bool opened=performance.Selected==PerformancePanel.Network&&performance.NetworkTabForVerification==1&&performance.Analysis.IsVisible;
            bool kept=ReferenceEquals(loading,performance.ProtectLoadForVerification);
            await loading;await performance.NetworkLoadForVerification;fake.Delay=TimeSpan.Zero;await Settle();
            int filled=performance.ProtectRowsForVerification.Length;
            check(pending&&opened&&kept&&clickMs<500&&filled>0,$"NET-57 the Protect widget opens its tab at once ({clickMs} ms, opened: {opened}) while its first load runs (running: {pending}), and that load is kept, not restarted (kept: {kept}), filling {filled} rows");
            performance.Select(-1);await Settle();
        }
        performance.NetworkCardsForVerification.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        check(performance.Analysis.IsVisible&&NetworkCommand.IsEnabled&&!PerformanceCommand.IsEnabled&&!MaintenanceCommand.IsEnabled&&!TerminalCommand.IsEnabled&&!HiddenToggle.IsEnabled&&!AdministratorCommand.IsEnabled&&!TransfersButton.IsEnabled,"TOOLBAR-03 with the Network view open, every command except Network is disabled");
        performance.Select(-1);await Settle();
        var widgets=performance.NetworkCardsForVerification.Children.OfType<Button>().Where(w=>w.Visibility==Visibility.Visible).ToArray();
        widgets[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        check(performance.Selected==PerformancePanel.Network&&performance.Analysis.IsVisible&&performance.Analysis.Child is Grid&&!PaneArea.IsVisible,"NET-30 the Network card opens the Network view in the main pane");
        check(widgets.Length==3&&System.Windows.Automation.AutomationProperties.GetName(widgets[0])=="Traffic Monitor"&&widgets.All(w=>ReferenceEquals(w.Style,TryFindResource("PerformanceCard"))),"NET-26, NET-35 three network widgets in the performance cards' style: Traffic Monitor, Protect, Network Scanner");
        check(performance.NetworkTabForVerification==0&&(string)widgets[0].Tag=="on"&&widgets[1].Tag==null&&widgets[2].Tag==null&&performance.NetworkTitleForVerification.StartsWith("Traffic Monitor"),"NET-35 the Traffic Monitor widget opens its tab and is marked as the selected one");
        var header=performance.NetworkHeaderForVerification;
        check(header is Grid row&&!row.Children.OfType<Border>().Any()&&!row.Children.OfType<Button>().Any()&&header.ActualHeight<=40&&performance.Analysis.Padding.Top<=12,"NET-35 one compact header row: the title, no tabs (the widgets select) and no Back button of its own: "+header.ActualHeight);
        {
            Rect headerRect=header.TransformToAncestor(this).TransformBounds(new Rect(header.RenderSize)),captionRect=CaptionButtons.TransformToAncestor(this).TransformBounds(new Rect(CaptionButtons.RenderSize));
            check(!headerRect.IntersectsWith(captionRect)&&BackToFilesShown(),$"NET-27, issue 112 the header clears the window's caption buttons ({headerRect} vs {captionRect}), and the caption's History button is Back to files");
            var upBrush=TryFindResource("TransferWarn") as SolidColorBrush;
            check(upBrush!=null&&upBrush.Color!=((SolidColorBrush)FindResource("Accent")).Color,"NET-28 the upload colour TransferWarn is defined and differs from the download accent");
        }
        await performance.NetworkLoadForVerification;await Settle();
        check(performance.NetworkRangeIndexForVerification==3&&performance.NetworkRangeTextForVerification=="3 hours"&&fake.Requests.Any(r=>r.Contains("\"op\":\"series\"")&&!r.Contains("\"step\"")),"MONITOR-46 the Traffic Monitor opens on 3 hours: "+performance.NetworkRangeTextForVerification);
        check(performance.NetworkRangesForVerification.SequenceEqual(TimeWindows.All.Select(w=>w.Label).Append(PerformancePanel.AllHistory).Append(PerformancePanel.ChoosePeriod)),"MONITOR-46, NET-95 the Traffic Monitor offers every shared window, 5 minutes to 12 months, then All and a chosen period: "+string.Join(", ",performance.NetworkRangesForVerification));
        CaptureNetwork("0-traffic-3-hours");
        await performance.NetworkPollNowForVerification();await Settle();
        {
            var history=performance.NetworkHistoryForVerification;
            check(history.Length>=700&&history.All(h=>h.Value!=null)&&history[^1].Time-history[0].Time>=TimeSpan.FromMinutes(55),"NET-33 the card's history is seeded with the last hour of the fine tier, one continuous line: "+history.Length+" points, "+(history.Length==0?"":(history[^1].Time-history[0].Time).TotalMinutes.ToString("0")+" min"));
        }
        performance.NetworkRangeForVerification("5 minutes");await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        check(performance.NetworkCardForVerification.StartsWith("1.5 KB/s"),"NET-10 card: live rate of all apps without tunnel overhead: "+performance.NetworkCardForVerification);
        check(performance.NetworkCardForVerification.Contains("↓")&&performance.NetworkCardForVerification.Contains("↑"),"NET-10 card shows download and upload");
        await performance.NetworkLoadForVerification;await Settle();
        check(performance.Analysis.Child is Grid&&performance.Analysis.Visibility==Visibility.Visible,"NET-10 the Network view shows in the analysis area");
        var live=performance.NetworkAppsForVerification;
        check(live.Length==2&&live[0].Name=="The curl executable"&&live[0].DownText.EndsWith("/s"),"NET-10 live per-app rates: "+string.Join("; ",live.Select(r=>r.Name+" "+r.DownText+" "+r.UpText)));
        check(performance.NetworkTabForVerification==0,"NET-14 the Network view opens on Traffic Monitor");
        var fine=performance.NetworkChartForVerification.Points;
        check(fake.Requests.Any(r=>r.Contains("\"op\":\"series\"")&&r.Contains("\"step\":5"))&&fine.Length is >= 60 and <= 61&&fine.Any(b=>b.In==700&&b.Out==70)&&fine.Any(b=>b.In==0),"NET-15 the 5-minute view uses 5-second buckets of the fine tier: "+fine.Length);
        // MONITOR-46: 15 minutes reads the range's totals and 5-second buckets of the fine tier.
        int beforeFifteen=fake.Requests.Count;
        performance.NetworkRangeForVerification("15 minutes");await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        check(fake.Requests.Skip(beforeFifteen).Any(r=>r.Contains("\"op\":\"series\"")&&r.Contains("\"step\":5"))&&fake.Requests.Skip(beforeFifteen).Any(r=>r.Contains("\"op\":\"usage\"")),
            "MONITOR-46 15 minutes reads usage totals and 5-second series buckets");
        performance.NetworkRangeForVerification("1 hour");await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        var apps=performance.NetworkAppsForVerification;
        check(apps.Length==3&&apps[0].Name=="The curl executable"&&apps[0].In==20_037_999&&apps[0].Out==5_008_208,"NET-10 per-app totals for the range: "+string.Join("; ",apps.Select(r=>r.Name+" "+r.In+"/"+r.Out)));
        check(apps.Any(r=>r.Name=="Windows PowerShell 5.1"&&r.Local==12_000_000&&r.In==0),"NET-10 loopback-only app shows its Local traffic");
        string split=performance.NetworkSplitForVerification;
        check(split.Contains("Internet ↓ 20 MB")&&split.Contains("LAN")&&split.Contains("Tailscale")&&split.Contains("Local ↓ 6 MB"),"NET-10 Internet/LAN/Tailscale/Local split: "+split);
        var buckets=performance.NetworkChartForVerification.Points;
        check(buckets.Length is >= 60 and <= 61,"NET-10 graph has one bucket per minute of the hour: "+buckets.Length);
        check(buckets.Count(b=>b.In==null)>=4&&buckets.Any(b=>b.In==1000)&&buckets.Any(b=>b.In==0),"NET-10 gaps stay blank while quiet minutes are zero: nulls "+buckets.Count(b=>b.In==null));
        var legend=performance.NetworkLegendForVerification;var gapList=performance.NetworkGapListForVerification;
        check(legend.Contains("Per minute")&&legend.Any(t=>t.EndsWith(" gap")||t.EndsWith(" gaps"))&&gapList.Any(g=>g.Contains("service stopped"))&&performance.NetworkChartForVerification.CoverageText==null&&!performance.NetworkStatusShownForVerification,
            "NET-10, NET-71 the legend under the graph shows its resolution and gaps, the gap list names the recorded gap; the status line stays hidden without an error: "+string.Join(" | ",legend)+" / "+string.Join(" | ",gapList));
        var pins=performance.NetworkChartForVerification.Pins;
        check(pins.Length==1&&pins[0].Name=="The curl executable","NET-15 first network activity in the range is pinned: "+pins.Length);
        CaptureNetwork("1-traffic-hour");
        // NET-53 (owner on 1.1.158: "interaction is missing in the traffic graph", with GlassWire's pin event cards): a click
        // on a pin opens its card; grouped pins page through a strip of markers.
        var trafficChart=performance.NetworkChartForVerification;
        check(trafficChart.PinGroupsForVerification==1,"NET-53 the pin is drawn: "+trafficChart.PinGroupsForVerification);
        trafficChart.PressPinForVerification();await Settle();
        check(!performance.NetworkPinPopupForVerification.IsOpen,"NET-53 pressing a pin opens nothing until the button is released over it, so the card stays open after the click");
        trafficChart.ClickPinForVerification(0);await Settle();
        string pinCard=performance.NetworkPinCardForVerification;
        check(performance.NetworkPinPopupForVerification.IsOpen&&pinCard.Contains("|New app on the network|")&&pinCard.Contains("Publisher: Microsoft Windows.")&&pinCard.Contains("|The curl executable|")&&pinCard.EndsWith("|False"),
            "NET-53 a click on a pin opens its card: the time, what happened, the app: "+pinCard);
        CaptureNetwork("1b-traffic-pin",performance.NetworkPinPopupForVerification.Child as FrameworkElement);
        performance.NetworkPinPopupForVerification.IsOpen=false;
        var pinAt=pins[0].Time;
        trafficChart.SetPins([pins[0],new(pinAt.AddSeconds(20),"foreign.exe",@"C:\Tools\foreign.exe",null,false),new(pinAt.AddSeconds(40),"refused.exe",@"C:\Tools\refused.exe",null,false)]);await Settle();
        trafficChart.ClickPinForVerification(0);await Settle();
        performance.NetworkPinStepForVerification(1);await Settle();
        pinCard=performance.NetworkPinCardForVerification;
        check(trafficChart.PinGroupsForVerification==1&&performance.NetworkPinIndexForVerification==1&&pinCard.Contains("2 of 3")&&pinCard.Contains("|foreign.exe|")&&pinCard.Contains("Unsigned.")&&pinCard.EndsWith("|3|True"),
            "NET-53 grouped pins page through a strip of markers: "+pinCard);
        CaptureNetwork("1c-traffic-pins-group",performance.NetworkPinPopupForVerification.Child as FrameworkElement);
        performance.NetworkPinPopupForVerification.IsOpen=false;trafficChart.SetPins(pins);await Settle();
        // NET-100 (owner, 2026-12-25: "add another event that represents when each file finish downloading").
        {
            var wasClient=performance.DownloadsClientInstance;var finishedNow=DateTimeOffset.UtcNow;
            long Ago(double minutes)=>finishedNow.AddMinutes(-minutes).ToUnixTimeSeconds();
            var finishedAnswer=JsonSerializer.SerializeToElement(new{finished=new[]{new{time=Ago(100),name="older.zip",size=5L,dir=@"D:\Fixture"},new{time=Ago(50),name="first.zip",size=734_003_200L,dir=@"D:\Fixture"},
                new{time=Ago(12.3),name="second.zip",size=1_048_576L,dir=@"D:\Fixture"},new{time=Ago(12),name="third.zip",size=0L,dir=@"D:\Fixture"}}});
            performance.DownloadsClientInstance=new DownloadsClient(Path.Combine(Path.GetTempPath(),"pathweft-finished-"+Guid.NewGuid().ToString("N"))){ResolverOverrideForVerification=(_,_)=>Task.FromResult(finishedAnswer)};
            async Task Reload(){performance.ForgetFinishedForVerification();foreach(var range in new[]{"3 hours","1 hour"}){performance.NetworkRangeForVerification(range);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();}}
            await Reload();
            var places=trafficChart.PinPlacesForVerification;var finishedPlaces=places.Where(p=>p.Items[0].Download).ToArray();
            check(finishedPlaces.Length==2&&finishedPlaces[0].Items is [{Name:"first.zip"}]&&finishedPlaces[1].Items is [{Name:"second.zip"},{Name:"third.zip"}]&&places.Any(p=>p.Items is [{Name:"The curl executable",Download:false}])
                &&!places.Any(p=>places.Any(q=>q!=p&&q.Bounds.IntersectsWith(p.Bounds))),"NET-100 finished downloads have marks of their own at their times, close ones one with their count, clear of the network events: "+string.Join(" ",places.Select(p=>string.Join("+",p.Items.Select(i=>i.Name)))));
            CaptureNetwork("1d-traffic-finished");
            trafficChart.ClickPinForVerification(Array.FindIndex(places,p=>p.Items[0].Name=="first.zip"));await Settle();
            string finishedCard=performance.NetworkPinCardForVerification;
            check(finishedCard.Contains("|Download finished|"+MainWindow.Fmt(734_003_200)+@", in D:\Fixture|first.zip|"),"NET-100 a click opens the card with name, size and time: "+finishedCard);
            CaptureNetwork("1e-traffic-finished-card",performance.NetworkPinPopupForVerification.Child as FrameworkElement);
            performance.NetworkPinPopupForVerification.IsOpen=false;
            performance.DownloadsClientInstance=wasClient;await Reload();
        }
        // NET-73 (owner on 1.1.206: "do in the network graph what we do already in the cpu graph? Showing which process was
        // triggering most of the acitivty at a given time"): hovering a slice lists its top apps, asked on a connection of its own.
        {
            int slice=Array.FindIndex(trafficChart.Points,b=>b.In>0);int hoverFrom=fake.Connections.Count;
            trafficChart.HoverForVerification(slice);await Task.Delay(400);await performance.NetworkHoverReadyForVerification;await Settle();
            var hoverTop=trafficChart.HoverAppsForVerification;
            var hoverAsked=fake.Connections.Skip(hoverFrom).Where(c=>c.Line.Contains("\"op\":\"usage\"")).ToArray();
            check(slice>=0&&hoverTop is [{Name:"The curl executable",In:20_037_999,Out:5_008_208}]&&hoverAsked.Length==1,
                "NET-73 hovering a slice of the traffic graph lists its top apps, without tunnel overhead or idle apps: "+(hoverTop==null?"none":string.Join("; ",hoverTop.Select(a=>a.Name+" "+a.In+"/"+a.Out))));
            CaptureNetwork("1d-traffic-hover");
            trafficChart.LeaveForVerification();trafficChart.HoverForVerification(slice);await Settle();
            check(trafficChart.HoverAppsForVerification is {Length:1}&&fake.Connections.Skip(hoverFrom).Count(c=>c.Line.Contains("\"op\":\"usage\""))==1,"NET-73 a slice already read is shown again without another request once it is old enough");
            trafficChart.LeaveForVerification();await Settle();
        }
        // NET-54 (owner: the graph "looks very squared compared to the softer curves in glasswire"): a lone peak is round,
        // reaches its value exactly and does not sit on a plateau as wide as its bucket
        var peak=NetworkChart.Curve([0f,10f,0f],k=>10+k*20,20,v=>100-v*5,100).GetFlattenedPathGeometry(0.05,ToleranceType.Absolute);
        var top=peak.Figures.SelectMany(f=>f.Segments).SelectMany(g=>g is PolyLineSegment line?line.Points.ToArray():g is LineSegment one?new[]{one.Point}:Array.Empty<System.Windows.Point>()).Where(q=>q.Y<peak.Bounds.Top+0.5).ToArray();
        check(Math.Abs(peak.Bounds.Top-50)<0.01&&top.Length>0&&top.Max(q=>q.X)-top.Min(q=>q.X)<6,$"NET-54 the graph draws soft curves through the bucket centres: top {peak.Bounds.Top:0.##}, flat {top.Max(q=>q.X)-top.Min(q=>q.X):0.#} px of a 20 px bucket");
        var gauge=performance.NetworkGaugeForVerification.Split('|');var shares=gauge[5].Split('/').Select(long.Parse).ToArray();
        check(shares[0]>0&&shares[1]>0&&gauge[0]==Fmt(shares[0])&&gauge[3]==Fmt(shares[1])&&gauge[2]==Fmt(shares[0]+shares[1])&&gauge[1].EndsWith("/s")&&gauge[4].EndsWith("/s"),"NET-17, NET-28 gauge: download and upload totals with rates, the total in the arc: "+performance.NetworkGaugeForVerification);
        string scopes=performance.NetworkScopesForVerification;
        check(scopes.StartsWith("WAN ")&&scopes.Contains(": download 20 MB")&&scopes.Contains(" · LAN ")&&scopes.Contains(" · Tailscale "),"NET-29 WAN, LAN and Tailscale bars: "+scopes);
        check(performance.NetworkSummaryShownForVerification&&performance.ScopeBarsBesideFiguresForVerification,"NET-31, NET-35 the gauge row is under the graph; each WAN, LAN and Tailscale bar starts right of its figure");
        var pills=performance.NetworkToolbarForVerification.Children.OfType<Border>().ToArray();
        check(pills.Length==1&&ReferenceEquals(pills[0].Style,TryFindResource("NetworkPill"))&&((StackPanel)pills[0].Child).Children.OfType<Button>().Count(b=>ReferenceEquals(b.Style,TryFindResource("NetworkSegment")))==4,"NET-27, NET-39, NET-77 Graph, Columns, the map and Lookups are one icon pill");
        check(pills[0].UseLayoutRounding&&((StackPanel)pills[0].Child).Children.OfType<Button>().All(b=>b.FocusVisualStyle!=null),"NET-47 the pill keeps whole-pixel edges; a click leaves no ring, the keyboard's focus has its own");
        // NET-63 (owner on 1.1.165: "the filter should be disabled by default"): the apps panel starts closed, Columns too.
        check(!Settings.NetworkAppsPanel&&!performance.NetworkFilterPanelShownForVerification&&performance.NetworkFilterButtonShownForVerification,"NET-63 the apps panel starts closed with Filter shown");
        int columnsFrom=fake.Connections.Count;
        performance.NetworkShowColumnsForVerification(true);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        check(!performance.NetworkFilterPanelShownForVerification&&performance.NetworkFilterButtonShownForVerification&&performance.NetworkColumnsForVerification.Children.Count==3,"NET-63 Columns opens without the apps panel by default");
        // NET-65 (owner on 1.1.165: "the 3 columns take a while to load"): the traffic types are asked for on a connection
        // of their own, beside the hosts, and the columns show them.
        var columnsAsked=fake.Connections.Skip(columnsFrom).ToArray();
        var hostsOn=columnsAsked.Where(c=>c.Line.Contains("\"op\":\"hosts\"")).Select(c=>c.Connection).ToArray();
        var portsOn=columnsAsked.Where(c=>c.Line.Contains("\"op\":\"ports\"")).Select(c=>c.Connection).ToArray();
        check(hostsOn.Length>0&&portsOn.Length>0&&!portsOn.Intersect(hostsOn).Any()&&performance.NetworkPortsForVerification.Length==3&&performance.NetworkHostsForVerification.Length>0,
            $"NET-65 Columns asks for the traffic types on their own connection beside the hosts: hosts on {string.Join(",",hostsOn.Distinct())}, ports on {string.Join(",",portsOn.Distinct())}");
        performance.NetworkShowColumnsForVerification(false);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        performance.NetworkFilterPanelForVerification(true);await Settle();
        check(performance.NetworkFilterPanelShownForVerification&&!performance.NetworkFilterButtonShownForVerification&&Settings.NetworkAppsPanel,"NET-16, NET-36, NET-63 Filter shows the apps panel, hides itself while it is open and is remembered");
        CaptureNetwork("2-traffic-filter-panel");
        int zoomFrom=fake.Requests.Count;var z0=started.AddMinutes(-40);var z1=started.AddMinutes(-20);
        performance.NetworkZoomForVerification(z0,z1);await performance.NetworkLoadForVerification;await Settle();
        var zoomAsked=fake.Requests.Skip(zoomFrom).ToArray();
        check(zoomAsked.Any(r=>r.Contains("\"op\":\"usage\"")&&r.Contains("\"start\":"+z0.ToUnixTimeSeconds())&&r.Contains("\"end\":"+z1.ToUnixTimeSeconds()))&&!zoomAsked.Any(r=>r.Contains("\"op\":\"series\"")),"NET-15 a narrowed window reloads totals and apps for it, keeping the graph");
        check(performance.NetworkLegendForVerification.Count(t=>t.StartsWith("Zoomed "))==1&&performance.NetworkLegendForVerification.Contains("Per minute"),"NET-71 the legend shows the zoomed period with its clear: "+string.Join(" | ",performance.NetworkLegendForVerification));
        performance.NetworkShowColumnsForVerification(true);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        CaptureNetwork("3-traffic-columns");
        var ports=performance.NetworkPortsForVerification;
        check(ports.Length==3&&ports[0].Name=="Hypertext Transfer Protocol over SSL/TLS (HTTPS)"&&ports.Any(p=>p.Name=="Domain Name System (DNS)")&&ports.Any(p=>p.Name=="Other")&&performance.NetworkColumnsForVerification.Children.Count==3,"NET-18, NET-41 columns: hosts, traffic types with GlassWire's long names, countries: "+string.Join(", ",ports.Select(p=>p.Name)));
        double beforeScroll=performance.NetworkColumnScrollForVerification(0,offset:1,maxHeight:40);
        try
        {
            performance.RefreshNetworkColumnsForVerification();await Settle();
            double afterScroll=performance.NetworkColumnScrollForVerification(0);
            check(beforeScroll>0&&Math.Abs(afterScroll-beforeScroll)<0.01,$"M6 refreshing network columns keeps a non-zero scroll offset ({beforeScroll:0.##} -> {afterScroll:0.##})");
        }
        finally{performance.NetworkColumnScrollForVerification(0,maxHeight:double.PositiveInfinity);}
        check(performance.NetworkNavigatorForVerification.IsVisible&&!performance.NetworkSummaryShownForVerification,"NET-36 Columns keeps the navigator and sets the graph and gauge row aside");
        // NET-40, NET-41: countries from the shipped table, the apps panel as the left column, WAN & LAN, export, an app's columns.
        check(performance.NetworkFilterPanelShownForVerification&&performance.NetworkAppsCloseShownForVerification&&!performance.NetworkFilterButtonShownForVerification&&performance.NetworkExportShownForVerification,"NET-41, NET-45 in Columns the apps panel is the left column with its close button; Export is beside the range");
        // NET-45: the panel collapses; the columns take the width and Filter brings the panel back.
        double narrow=performance.NetworkColumnsWidthForVerification;
        performance.NetworkClickForVerification(true);await Settle();
        double wide=performance.NetworkColumnsWidthForVerification;
        check(!performance.NetworkFilterPanelShownForVerification&&performance.NetworkFilterButtonShownForVerification&&!Settings.NetworkAppsPanel&&wide>narrow+200&&performance.NetworkColumnsForVerification.Children.Count==3,$"NET-45, NET-63 closing the apps panel in Columns shows Filter and widens the columns: {narrow:0} -> {wide:0}");
        CaptureNetwork("3a-traffic-columns-collapsed");
        // NET-51 (owner on 1.1.158: the filter "seems to reopen itself when I switch to the global view a few time"):
        // the closed panel stays closed when the map and then Columns are shown again
        for(int i=0;i<2;i++){performance.NetworkModeForVerification(2);await performance.NetworkLoadForVerification;await Settle();performance.NetworkModeForVerification(1);await performance.NetworkLoadForVerification;await Settle();}
        check(!performance.NetworkFilterPanelShownForVerification&&performance.NetworkFilterButtonShownForVerification,"NET-51 the closed apps panel stays closed after switching to the map and back to Columns twice");
        performance.NetworkClickForVerification(false);await Settle();
        check(performance.NetworkFilterPanelShownForVerification&&!performance.NetworkFilterButtonShownForVerification&&performance.NetworkColumnsWidthForVerification<wide-200,"NET-45 Filter opens the apps panel again in Columns");
        var located=performance.NetworkHostsForVerification;
        check(located.FirstOrDefault(h=>h.Address=="8.8.8.8")?.Country=="US"&&located.FirstOrDefault(h=>h.Address=="1.1.1.1")?.Country=="AU"&&located.Where(h=>h.Address is "2001:db8::da" or "192.168.1.1").All(h=>h.Country==null),
            "NET-40 hosts get their country from the shipped table; documentation and private addresses get none: "+string.Join(", ",located.Select(h=>h.Address+"="+h.Country)));
        check(NetworkGeo.Country("10.1.2.3")==null&&NetworkGeo.Country("100.101.102.103")==null&&NetworkGeo.Country("fe80::1")==null&&NetworkGeo.Country("203.0.113.9")==null&&NetworkGeo.Flag("US")!=null&&NetworkGeo.Flag("AU")!=null
            &&NetworkGeo.Shapes.Count>=200&&NetworkGeo.Shapes.ContainsKey("ES")&&NetworkGeo.Shapes.ContainsKey("US"),"NET-40 private, Tailscale, link-local and documentation addresses have no country; flags and outlines load: "+NetworkGeo.Shapes.Count);
        string csv=performance.NetworkCsvForVerification;string[] Lines(string text,string section)=>text.Split("\r\n").Where(l=>l.StartsWith(section+",")).ToArray();
        check(csv.StartsWith("Section,Name,Country,Download bytes,Upload bytes\r\n")&&csv.Contains("\r\nApp,The curl executable,,20037999,5008208\r\n")&&csv.Contains("\r\nHost,dns.google,US,")&&csv.Contains("\r\nHost,one.one.one.one,AU,")
            &&Lines(csv,"Traffic type").Length==3&&csv.Contains($"\r\nCountry,{NetworkGeo.Name("US")},US,")&&Lines(csv,"Country").Length==2&&Lines(csv,"Host").Length==4,"NET-41 the export: app totals, hosts with their country, traffic types and countries: "+csv.Replace("\r\n"," | "));
        performance.NetworkWanLanForVerification(1);await Settle();
        string wan=performance.NetworkCsvForVerification;
        performance.NetworkWanLanForVerification(2);await Settle();
        string lan=performance.NetworkCsvForVerification;
        check(Lines(wan,"Host").Length==3&&Lines(wan,"Country").Length==2&&Lines(lan,"Host").Length==1&&Lines(lan,"Host")[0].StartsWith("Host,192.168.1.1,")&&Lines(lan,"Country").Length==0&&Lines(lan,"App").SequenceEqual(Lines(wan,"App")),
            "NET-41 WAN shows internet hosts and their countries, LAN the rest; the app totals stay the range's");
        performance.NetworkWanLanForVerification(0);await Settle();
        int appFrom=fake.Requests.Count;
        performance.NetworkAppForVerification(0);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        var appAsked=fake.Requests.Skip(appFrom).ToArray();
        check(appAsked.Any(r=>r.Contains("\"op\":\"hosts\"")&&r.Contains("\"app\":24"))&&appAsked.Any(r=>r.Contains("\"op\":\"ports\"")&&r.Contains("\"app\":24"))&&performance.NetworkHostsForVerification.Length==1,"NET-41 choosing an app in Columns shows its hosts, traffic types and countries");
        CaptureNetwork("3b-traffic-columns-app");
        performance.NetworkAppForVerification(-1);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        // NET-77: Lookups lists every app's DNS lookups, failed ones included, and names an app known only through its lookups.
        // The zoom from NET-15 (z0..z1) is still applied here, and Lookups follows the shown range, so the spans sit inside it.
        long lookedAt=z1.ToUnixTimeSeconds();int lookupsFrom=fake.Requests.Count;
        fake.DnsOnlyApps.Add(new{id=42,key=@"path:c:\tools\lookup-only.exe",kind="app",name="lookup-only.exe",path=@"C:\Tools\lookup-only.exe",publisher=(string)null,version=(string)null,signed=false,first_seen=Utc(started),last_seen=Utc(started)});
        lock(fake.LookupSpans)
        {
            fake.LookupSpans.Add((24,"speed.cloudflare.com","A","answered",lookedAt-600,lookedAt-590,4));
            fake.LookupSpans.Add((24,"blocked.example.com","A","zero",lookedAt-300,lookedAt-300,2));
            fake.LookupSpans.Add((42,"missing.example.org","AAAA","nxdomain",lookedAt-200,lookedAt-190,3));
        }
        performance.NetworkModeForVerification(3);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        var lookups=performance.NetworkLookupRowsForVerification;NetworkLookupRow Lookup(string name)=>lookups.FirstOrDefault(r=>r.Name==name);
        check(performance.NetworkLookupsShownForVerification&&!performance.NetworkSummaryShownForVerification&&!performance.NetworkChartForVerification.IsVisible&&performance.NetworkNavigatorForVerification.IsVisible&&lookups.Length==3
            &&Lookup("blocked.example.com") is {AppName:"The curl executable",OutcomeText:"0.0.0.0 answer",Failed:0,Count:2,Type:"A"}
            &&Lookup("missing.example.org") is {AppName:"lookup-only.exe",OutcomeText:"No such name",Failed:3,Count:3,Type:"AAAA"},
            "NET-77 Lookups lists each app's DNS lookups with the latest outcome and the failed ones, and names an app known only through its lookups: "+string.Join(" | ",lookups.Select(r=>$"{r.AppName} {r.Domain} {r.CountText} {r.OutcomeText}"))+" requests: "+string.Join(" | ",fake.Requests.Skip(lookupsFrom).Where(r=>r.Contains("\"op\":\"lookups\"")||r.Contains("\"op\":\"apps\""))));
        CaptureNetwork("3b-traffic-lookups");
        // NET-39: the world map, with the home country fixed for the check.
        var map=performance.NetworkMapForVerification;map.Home="ES";
        // NET-64 (owner on 1.1.165: "It doesn't remember the Live Connections togle, by default it should be enabled").
        check(Settings.NetworkMapLive&&performance.NetworkMapLiveOnForVerification,"NET-64 Live Connections is on by default");
        performance.NetworkMapLiveForVerification(false);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        check(!Settings.NetworkMapLive&&!performance.NetworkMapLiveOnForVerification,"NET-64 turning Live Connections off is remembered");
        performance.NetworkModeForVerification(2);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        string caption=performance.NetworkMapCaptionForVerification;
        check(performance.NetworkMapShownForVerification&&map.Countries.Select(c=>c.Code).OrderBy(c=>c).SequenceEqual(new[]{"AU","US"})&&map.Countries.All(c=>c.Hosts==1)&&map.Arcs==2&&caption.StartsWith("2 countries · 2 hosts"),
            "NET-39 the map: the countries of the internet hosts, an arc from home to each, the caption: "+caption);
        check(performance.NetworkSummaryShownForVerification&&performance.NetworkNavigatorForVerification.IsVisible&&!performance.NetworkChartForVerification.IsVisible&&!performance.NetworkExportShownForVerification&&performance.NetworkAppsCloseShownForVerification,
            "NET-39 the gauge row and the navigator stay under the map; the graph steps aside");
        check(map.CountryAt(new System.Windows.Point(-50,-50))==null&&map.ActualWidth>100,"NET-39 the map has room and nothing outside it is a country");
        double zoomed=map.Zoom;map.ZoomBy(2);bool zoomIn=map.Zoom==zoomed*2;map.ResetView();
        check(zoomIn&&map.Zoom==1,"NET-39 zoom in, and double-click's reset");
        CaptureNetwork("3c-traffic-map");
        check(!performance.NetworkMapCaptionShownForVerification&&performance.NetworkMapUnderToolbarForVerification&&performance.NetworkLiveSwitchForVerification&&performance.NetworkZoomOrderForVerification.SequenceEqual(new[]{"Zoom in","Zoom out"})&&map.NamesDrawnForVerification>=2,
            $"NET-49 the map as GlassWire's: no caption, under the toolbar, Live Connections with its switch, + then -, country names ({map.NamesDrawnForVerification})");
        // NET-52 (owner on 1.1.158: animations "should reflect live activity, not history"; arrows "only during the starting
        // line"; "the ongoing activity should be just the pulsating line"): the arcs draw in once, then stand still without arrows
        await Task.Delay(1200);await Settle();
        check(!map.AnimatingForVerification&&map.GrowingForVerification==0&&map.ArrowsDrawnForVerification==0,$"NET-52 once drawn in, the arcs stand still without arrows and the map runs no animation: {map.ArrowsDrawnForVerification} arrows");
        CaptureNetwork("3c-traffic-map-drawn");
        performance.NetworkModeForVerification(1);await Settle();performance.NetworkModeForVerification(2);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        check(map.GrowingForVerification>0&&map.AnimatingForVerification,"NET-52 showing the map again draws its arcs in, with a head on each growing tip");
        await Task.Delay(1200);await Settle();
        int liveFrom=fake.Requests.Count;
        performance.NetworkMapLiveForVerification(true);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        bool lastTwoMinutes=fake.Requests.Skip(liveFrom).Where(r=>r.Contains("\"op\":\"hosts\"")).Select(r=>System.Text.RegularExpressions.Regex.Match(r,"\"start\":(\\d+),\"end\":(\\d+)")).Any(m=>m.Success&&long.Parse(m.Groups[2].Value)-long.Parse(m.Groups[1].Value)==120);
        check(Settings.NetworkMapLive,"NET-64 turning Live Connections on is remembered");
        check(lastTwoMinutes&&performance.NetworkMapCaptionForVerification.Contains("last 2 minutes"),"NET-39 Live Connections asks for the hosts of the last 2 minutes: "+performance.NetworkMapCaptionForVerification);
        check(map.PulsingForVerification.Length==0,"NET-46 turning Live Connections on pulses nothing");
        await Task.Delay(1200);await Settle();
        performance.NetworkReloadForVerification();await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        var pulsing=map.PulsingForVerification;
        check(pulsing.SequenceEqual(new[]{"US"}),"NET-46 a live refresh pulses the country whose traffic changed, only it: "+string.Join(",",pulsing));
        await Task.Delay(120);await Settle();
        check(map.AnimatingForVerification&&map.ArrowsDrawnForVerification==0,$"NET-52 live activity is the pulsing line, no arrows: {map.ArrowsDrawnForVerification} arrows");
        CaptureNetwork("3d-traffic-map-pulse");
        performance.NetworkMapLiveForVerification(false);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        // NET-48: a click on a country lists its hosts with their apps
        var countryPopup=performance.NetworkCountryPopupForVerification;
        map.ClickForVerification("US");await Settle();
        var countryRows=performance.NetworkCountryRowsForVerification;
        check(countryPopup.IsOpen&&performance.NetworkCountryTitleForVerification==NetworkGeo.Name("US")+" (1 host)"&&countryRows.Length==2&&countryRows[0].StartsWith("All: download")&&countryRows[1].StartsWith("dns.google: 2 apps (+1), download"),
            "NET-48 clicking a country lists All and its hosts with flag, apps and +N: "+performance.NetworkCountryTitleForVerification+" | "+string.Join(" | ",countryRows));
        CaptureNetwork("3e-traffic-map-country",countryPopup.Child as FrameworkElement);
        countryPopup.IsOpen=false;
        map.ClickForVerification("AU");await Settle();
        countryRows=performance.NetworkCountryRowsForVerification;
        check(countryPopup.IsOpen&&countryRows.Length==2&&countryRows[1].StartsWith("one.one.one.one: 1 app, download"),"NET-48 another country lists its own hosts: "+string.Join(" | ",countryRows));
        countryPopup.IsOpen=false;
        performance.NetworkWanLanForVerification(2);await Settle();
        check(map.Countries.Length==0&&performance.NetworkMapCaptionForVerification.Contains("no country"),"NET-41 LAN on the map: LAN and Tailscale hosts have no country");
        performance.NetworkWanLanForVerification(0);await Settle();
        performance.NetworkShowColumnsForVerification(false);performance.NetworkZoomForVerification(null,null);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        // On 5 Minutes the graph reloads every 5 seconds; paused, it holds.
        performance.NetworkRangeForVerification("5 minutes");await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        performance.NetworkPauseForVerification(true);int paused=fake.Requests.Count;
        for(int i=0;i<4;i++){await Task.Delay(2100);await performance.NetworkPollNowForVerification();}
        check(performance.NetworkPausedForVerification&&!fake.Requests.Skip(paused).Any(r=>r.Contains("\"op\":\"hosts\"")),"NET-34 Pause holds the graph: no reloads while paused");
        performance.NetworkPauseForVerification(false);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        check(!performance.NetworkPausedForVerification&&fake.Requests.Skip(paused).Any(r=>r.Contains("\"op\":\"hosts\"")),"NET-34 Resume reloads the graph");
        int before=fake.Requests.Count;
        performance.NetworkAppForVerification(0);await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
        var asked=fake.Requests.Skip(before).ToArray();
        check(asked.Any(r=>r.Contains("\"op\":\"hosts\"")&&r.Contains("\"app\":24"))&&asked.Any(r=>r.Contains("\"op\":\"series\"")&&r.Contains("\"app\":24")),"NET-10 selecting an app drills down to its hosts and history");
        var hosts=performance.NetworkHostsForVerification;
        check(hosts.Length==1&&hosts[0].Host=="speed.cloudflare.com"&&hosts[0].Scope=="internet"&&hosts[0].Ports=="443","NET-10 host rows: name, address, scope, ports");
        await VerifyNetworkProtect116(fake,check,Settle);
        await VerifyProtectMigration125(fake,check,Settle);
        await VerifyServicesPage134(fake,check,Settle);
        await VerifyControlD185(check,Settle,fake); // CTRLD-01..05 against a fake Control D, with this fake network service naming the apps
        stop.Cancel();await serving;
        using(var absent=new NetworkClient("Pathweft.Network.Absent."+Guid.NewGuid().ToString("N")))
        {
            performance.UseNetworkClientForVerification(absent);
            performance.NetworkTabSelectForVerification(0);
            performance.NetworkRangeForVerification("24 hours");await Task.Delay(50);await performance.NetworkLoadForVerification;await Settle();
            check(performance.NetworkStatusForVerification.Contains("not running"),"NET-10 an absent service is stated: "+performance.NetworkStatusForVerification);
            performance.NetworkTabSelectForVerification(1);
            await performance.NetworkPollNowForVerification();await Settle();
            check(performance.NetworkCardForVerification.StartsWith("—"),"NET-10 card shows no rate without the service: "+performance.NetworkCardForVerification);
            check(NetworkCommand.IsEnabled&&!PerformanceCommand.IsEnabled&&!MaintenanceCommand.IsEnabled,"TOOLBAR-03 the Network view keeps only the Network button enabled on every tab");
            NetworkCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
            PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
            check(PerformanceMode&&!NetworkMode&&!performance.NetworkOnly&&performance.PerformanceCardsShownForVerification&&!performance.NetworkCardsForVerification.IsVisible&&performance.Selected<0,"NET-26 Performance shows only its five cards, without the Network card or widgets");
            double cardHeight=performance.PerformanceCardHeightForVerification;
            performance.Select(PerformancePanel.Cpu);await Settle();
            check(performance.Analysis.Child is ScrollViewer&&performance.Analysis.Padding.Top==48,"NET-10 other cards get the analysis view back");
            check(PerformanceCommand.IsEnabled&&!NetworkCommand.IsEnabled&&!MaintenanceCommand.IsEnabled,"TOOLBAR-03 a Performance view leaves only the Performance button enabled");
            await VerifyPerformanceDetail163(check,Settle); // MONITOR-32, with the CPU card's analysis open
            await VerifyOperationHistory164(check,Settle); // OPUS-11, the Operation history window with fixture records
            PerformanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
            check(!PerformanceMode&&StatsRow.IsVisible&&NetworkCommand.IsEnabled,"TOOLBAR-03 Performance's button leads back to the folder statistics from its view");
            NetworkCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
            check(NetworkMode&&!PerformanceMode&&performance.Selected<0&&!performance.Analysis.IsVisible&&PaneArea.IsVisible&&performance.NetworkCardsForVerification.IsVisible&&(string)NetworkCommand.Tag=="on"&&PerformanceCommand.Tag==null,"NET-30 the Network button swaps the statistics for the network widgets and shows the files");
            check(cardHeight>0&&widgets.All(w=>Math.Abs(w.ActualHeight-cardHeight)<0.5)&&widgets.All(w=>w.Content is FrameworkElement body&&body.ActualHeight<=w.ActualHeight-w.Padding.Top-w.Padding.Bottom+0.5),"NET-31 the three widgets are exactly the performance cards' height ("+cardHeight.ToString("0.#")+" px: "+string.Join(", ",widgets.Select(w=>w.ActualHeight.ToString("0.#")))+")");
            widgets[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
            check(performance.Analysis.Child is Grid&&!PaneArea.IsVisible&&performance.NetworkTabForVerification==1&&performance.NetworkTitleForVerification=="Protect"&&(string)widgets[1].Tag=="on"&&widgets[0].Tag==null,"NET-35 the Protect widget opens the Network view on Protect");
            widgets[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
            check(performance.NetworkTabForVerification==2&&performance.NetworkTitleForVerification=="Network Scanner"&&(string)widgets[2].Tag=="on"&&widgets[1].Tag==null,"NET-35 the Network Scanner widget switches the open view to the scanner");
            await VerifyNetworkScanner138(check,Settle); // with the view open on the scanner, so its capture shows it
            widgets[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
            check(performance.NetworkTabForVerification==0&&performance.NetworkTitleForVerification.StartsWith("Traffic Monitor"),"NET-35 and the Traffic Monitor widget back to the graph");
            bool backFocusable=HistoryButton.Focusable;widgets[0].Focus();
            HistoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
            check(NetworkMode&&performance.NetworkCardsForVerification.IsVisible&&!performance.Analysis.IsVisible&&PaneArea.IsVisible&&HistoryShown(),"NET-30, issue 112 the caption's Back to files returns to the files, keeps the network widgets and is History again");
            // Audit issues 116, 117: the hidden window has no keyboard focus, so this checks the logical focus and the tab order.
            var backFocus=System.Windows.Input.FocusManager.GetFocusedElement(this) as DependencyObject;var files=active.ListForVerification;
            check(backFocusable&&!HistoryButton.Focusable&&backFocus!=null&&(ReferenceEquals(backFocus,files)||backFocus is Visual focusedVisual&&files.IsAncestorOf(focusedVisual)),"Issue 112 Back to files is in the tab order while it shows, History is not, and going back from the Traffic widget leaves the focus in the file list: "+backFocus?.GetType().Name);
            NetworkCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;await Settle();
            check(!NetworkMode&&!PerformanceMode&&NetworkCommand.Tag==null&&!performance.IsVisible&&PaneArea.IsVisible,"NET-14, NET-30 the Network button again leads back to the folder statistics");
            performance.UseNetworkClientForVerification(NetworkClient.Shared);
        }
        await VerifyNetworkDigest111(check);
        await VerifyNetworkMcp112(check);
        await VerifyFirewallMcp(check);
        VerifyNetworkHelp113(check);
        await VerifyDownloadsShowInPane(root,check);
    }

    // DL-06: Show in Pathweft (the Downloads row action) opens the file's folder in a tab of the files pane
    // with the file selected; the real hand-off, in this real window, on a scratch file.
    async Task VerifyDownloadsShowInPane(string root,Action<bool,string> check)
    {
        string dir=System.IO.Path.Combine(root,"dl-show");Directory.CreateDirectory(dir);
        string file=System.IO.Path.Combine(dir,"finished.bin");File.WriteAllBytes(file,new byte[16]);
        bool handed=performance.ShowDownloadFileInPathweft(file);
        bool Selected()=>Left.Listed&&Left.Dir.Equals(dir,StringComparison.OrdinalIgnoreCase)&&!Left.InSearch
            &&Left.List.SelectedItems.Count==1&&Left.List.SelectedItem is Entry e&&e.Name=="finished.bin";
        var deadline=DateTime.UtcNow.AddSeconds(15);
        while(DateTime.UtcNow<deadline&&!Selected())await Task.Delay(100);
        check(handed&&Selected(),"DL-06 Show in Pathweft opens the download's folder in the files pane with the finished file selected");
        if(handed)Left.CloseTab();
    }

    // NET-19, NET-20: Protect's table and its pills against the fake service; the Log tab.
    async Task VerifyNetworkProtect116(FakeNetworkService fake,Action<bool,string> check,Func<Task> settle)
    {
        var realSource=FirewallState.Source;var realExists=FirewallState.Exists;
        var firewall=new FirewallState{CurrentProfiles=FirewallRule.Private,Rules=[
            new("GlassWire foreign out","",@"C:\Tools\foreign.exe","out",true,true,0x7FFFFFFF,false),
            new("GlassWire foreign out copy","",@"C:\Tools\foreign.exe","out",true,true,0x7FFFFFFF,false),
            new("Foreign allow","",@"C:\Tools\foreign.exe","out",false,true,0x7FFFFFFF,false),
            new("Public only","",@"C:\Tools\refused.exe","in",true,true,FirewallRule.Public,false),
            new("Old tool","",@"C:\Missing\gone.exe","out",true,true,FirewallRule.All,false),
            new("Policy rule","",@"C:\Tools\policy.exe","out",true,true,FirewallRule.All,true),
            new("Pathweft Protect 33 out","",@"C:\Missing\old.exe","out",true,true,FirewallRule.All,false)]};
        FirewallState.Source=()=>{lock(fake.Rules)return new FirewallState{CurrentProfiles=firewall.CurrentProfiles,DefaultBlockIn=firewall.DefaultBlockIn,DefaultBlockOut=firewall.DefaultBlockOut,
            Rules=[..firewall.Rules,..fake.Allows.Select(a=>new FirewallRule($"Pathweft Protect a{a.App} {a.Dir}","",a.Path,a.Dir,false,true,FirewallRule.All,false))]};};
        FirewallState.Exists=path=>path.IndexOf("missing",StringComparison.OrdinalIgnoreCase)<0;
        try{await VerifyNetworkProtectRows116(fake,check,settle);}
        finally{FirewallState.Source=realSource;FirewallState.Exists=realExists;}
    }

    async Task VerifyNetworkProtectRows116(FakeNetworkService fake,Action<bool,string> check,Func<Task> settle)
    {
        performance.NetworkTabSelectForVerification(1);await Task.Delay(50);await performance.ProtectLoadForVerification;await settle();
        CaptureNetwork("4-protect");
        var rows=performance.ProtectRowsForVerification;
        var curl=rows.FirstOrDefault(r=>r.Id==24);var svchost=rows.FirstOrDefault(r=>r.Id==30);var refused=rows.FirstOrDefault(r=>r.Id==31);
        check(curl!=null&&curl.Down==20_037_999&&curl.PublisherText=="Microsoft Windows · 8.9.1"&&curl.HostsText=="speed.cloudflare.com  +2 more"&&curl.InText=="Blocked"&&curl.InTip.Contains("default")&&curl.OutText=="Allowed"&&curl.DownRateText.EndsWith("/s"),
            "NET-19 Protect rows: traffic, publisher and version, top host, pills, rates: "+(curl==null?"missing":curl.PublisherText+" | "+curl.HostsText+" | "+curl.DownRateText));
        check(svchost!=null&&!svchost.Changeable&&svchost.InTip.Contains("never blocked"),"NET-19 svchost.exe cannot be blocked and says why");
        // NET-50: Protect as GlassWire's: the bar, the hosts button and list, the time chart, the group, the shield.
        check(performance.ProtectSwitchInsideForVerification&&!performance.ProtectShowComboShownForVerification,"NET-50 the Firewall switch shows ON or OFF inside its track; Filter replaces the Show list");
        var rulesMenu=performance.ProtectRulesMenuForVerification;
        check(rulesMenu.Contains("Rules report")&&rulesMenu.Contains("Block a folder")&&rulesMenu.Contains("Open Windows Defender Firewall"),"NET-50 one Rules menu holds the report, folder blocks and Windows Defender Firewall: "+string.Join(", ",rulesMenu));
        check(performance.ProtectStatusLineForVerification.Length==0&&performance.ProtectSwitchTipForVerification.Contains("Protect is on"),"NET-50 no status sentence after a plain load; the summary is the switch's tooltip: "+performance.ProtectStatusLineForVerification);
        check(curl!=null&&curl.TopFlag!=null&&curl.MoreText=="+2 more"&&curl.DownRateText is var rate&&(rate.EndsWith(" B/s")||rate.EndsWith(" KB/s")||rate.EndsWith(" MB/s")),"NET-50 the Hosts cell has the top host's flag and a +N more button; short rates: "+curl?.DownRateText);
        check(curl?.Series is {Length:>=48} series&&series.Sum(x=>x.In)==20_037_999&&series.Count(x=>x.In>0)==2,"NET-50 the Traffic column charts the app's half hours: "+(curl?.Series==null?"none":string.Join(",",curl.Series.Where(x=>x.In>0).Select(x=>x.In))));
        check(svchost!=null&&svchost.Fixed&&svchost.InState is "allowed" or "blocked","NET-50 an app Pathweft cannot block keeps its Allowed or Blocked colour with the shield");
        check(performance.ProtectColumnsWidthForVerification<=performance.ProtectListWidthForVerification-20,$"NET-50 every Protect column fits the view as GlassWire's: {performance.ProtectColumnsWidthForVerification} of {performance.ProtectListWidthForVerification}");
        check(performance.ProtectGroupsForVerification.SequenceEqual(new[]{"Active Apps"}),"NET-50 the list's group header: "+string.Join(", ",performance.ProtectGroupsForVerification));
        await performance.ProtectShowHostsForVerification(curl);await settle();
        var hostRows=performance.ProtectHostRowsForVerification;
        check(performance.ProtectHostsPopupForVerification.IsOpen&&hostRows.Length==1&&hostRows[0].StartsWith("speed.cloudflare.com:443: download"),"NET-50 +N more lists the app's hosts with port, app, download and upload: "+string.Join(" | ",hostRows));
        CaptureNetwork("4e-protect-hosts",performance.ProtectHostsPopupForVerification.Child as FrameworkElement);
        performance.ProtectHostsPopupForVerification.IsOpen=false;
        // NET-66 (owner on 1.1.165: "for the epxanded app row you can use your guts on what could be useful"): a click
        // opens the row's details under it: the program, its firewall state and its hosts of the last 24 hours.
        performance.ProtectExpandForVerification(curl);await settle();
        var details=performance.ProtectDetailsForVerification;
        if(details!=null)await details.HostsLoad;await settle();
        string detailText=details?.TextForVerification??"";
        check(details!=null&&details.IsVisible&&detailText.Contains("PROGRAM")&&detailText.Contains("FIREWALL")&&detailText.Contains("HOSTS, LAST 24 HOURS")&&detailText.Contains("Open file location")&&detailText.Contains("Show in Traffic Monitor")&&details.HostRowsForVerification>=1,
            $"NET-66 the expanded row: program, firewall and its hosts ({details?.HostRowsForVerification} rows, visible {details?.IsVisible}, panel {details?.PanelFoundForVerification}): {detailText}");
        var fit=details?.FitForVerification??(double.NaN,double.NaN);
        check(fit.Right<=fit.Viewport+1,$"NET-66 the expanded row fits the visible width: right edge {fit.Right:0}, visible {fit.Viewport:0}");
        CaptureNetwork("4f-protect-expanded");
        performance.ProtectRefreshForVerification();await settle();
        check(performance.ProtectExpandedForVerification==24&&performance.ProtectDetailsForVerification?.IsVisible==true,"NET-66 the row stays expanded across a refresh");
        performance.ProtectExpandForVerification(null);await settle();
        check(performance.ProtectExpandedForVerification==null,"NET-66 the row folds away again");
        check(refused!=null&&performance.ProtectShownForVerification.All(r=>r.Down+r.Up>0||r.DownRate+r.UpRate>0||r.InBlocked||r.OutBlocked),"NET-19 Active filter by default");
        check(performance.ProtectShownForVerification.Zip(performance.ProtectShownForVerification.Skip(1)).All(p=>p.First.Hosts>=p.Second.Hosts)&&performance.ProtectShownForVerification.FirstOrDefault()?.Id==24,"NET-37 apps with the most hosts first");
        {
            // NET-76 (owner: "allow doesn't work", "What BS is that?"): Allow on a pill Windows Firewall's default blocks
            // adds Pathweft's allow rule; no "only adds block rules".
            int asked=fake.Requests.Count;
            var curlIn=performance.ProtectPillMenuForVerification(curl,"in");
            check(curlIn.Any(m=>m.Header=="Allow"&&!m.Checked&&m.Enabled)&&curlIn.Any(m=>m.Header=="Block"&&m.Checked),"NET-76 a default-blocked pill's menu has Allow enabled and Block checked: "+string.Join(", ",curlIn.Select(m=>m.Header+(m.Checked?" (checked)":""))));
            await performance.ProtectPillChooseForVerification(curl,"in","Allow");await settle();
            var allowedCurl=performance.ProtectRowsForVerification.First(r=>r.Id==24);var allowSaid=performance.ProtectStatusBarForVerification;
            check(fake.Requests.Skip(asked).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"app\":24")&&r.Contains("\"dir\":\"in\"")&&r.Contains("\"allow\":true"))
                &&allowedCurl.InText=="Allowed"&&allowedCurl.InTip.Contains("Allowed by Pathweft's rule")&&allowSaid.Pills.Contains("Incoming allowed")
                &&!performance.ProtectStatusForVerification.Contains("only adds block rules")&&!allowedCurl.InTip.Contains("only adds block rules"),
                "NET-76 Allow on a default-blocked pill adds Pathweft's allow rule and the pill reads Allowed: "+allowedCurl.InText+" | "+allowedCurl.InTip+" | "+string.Join(", ",allowSaid.Pills));
            asked=fake.Requests.Count;
            await performance.ProtectPillChooseForVerification(allowedCurl,"in","Block");await settle();
            allowedCurl=performance.ProtectRowsForVerification.First(r=>r.Id==24);
            check(fake.Requests.Skip(asked).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"dir\":\"in\"")&&r.Contains("\"block\":true"))&&allowedCurl.InText=="Blocked"&&!allowedCurl.InExtra.Any(x=>x.Allowed),
                "NET-76 Block replaces Pathweft's allow rule with its block: "+allowedCurl.InText);
            await performance.ProtectToggleForVerification(allowedCurl,"in");await settle();
            allowedCurl=performance.ProtectRowsForVerification.First(r=>r.Id==24);
            check(allowedCurl.InText=="Allowed"&&allowedCurl.InExtra.Any(x=>x.Allowed),"NET-76 clicking the blocked pill removes the block and allows it with Pathweft's allow rule: "+allowedCurl.InText);
            var foreignRow=performance.ProtectRowsForVerification.First(r=>r.Id==32);
            check(performance.ProtectPillMenuForVerification(foreignRow,"out").Any(m=>m.Header=="Open Windows Defender Firewall"&&m.Enabled)
                &&!performance.ProtectPillMenuForVerification(allowedCurl,"out").Any(m=>m.Header=="Open Windows Defender Firewall"),
                "NET-76 a pill another program's rule blocks offers Open Windows Defender Firewall; others do not");
            curl=allowedCurl;
            var allowed=new FirewallState{CurrentProfiles=FirewallRule.Private,DefaultBlockIn=FirewallRule.All,Rules=[new("curl in","",@"C:\Windows\System32\curl.exe","in",false,true,FirewallRule.All,false)]};
            check(!allowed.DefaultBlocks(@"C:\Windows\System32\curl.exe","in")&&allowed.DefaultBlocks(@"C:\Tools\other.exe","in"),"NET-37 an enabled allow rule on the current network lifts the default block; another program stays blocked");
        }
        int before=fake.Requests.Count;
        await performance.ProtectToggleForVerification(svchost,"out");
        check(!fake.Requests.Skip(before).Any(r=>r.Contains("protect_set")),"NET-19 a never-block app sends no request");
        await performance.ProtectToggleForVerification(curl,"out");await settle();
        check(fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"app\":24")&&r.Contains("\"dir\":\"out\"")&&r.Contains("\"block\":true"))
            &&performance.ProtectRowsForVerification.First(r=>r.Id==24).OutBlocked&&performance.ProtectStatusForVerification.Contains("outgoing traffic blocked"),"NET-19 clicking Out blocks it and the table reads the rule back: "+performance.ProtectStatusForVerification);
        var protectShown=performance.ProtectStatusBarForVerification;
        check(protectShown.Pills.Contains(curl?.Name)&&protectShown.Pills.Contains("Outgoing blocked")&&protectShown.Tones.Contains("TransferError")&&!protectShown.TextShown,
            "NET-72 Protect's result is the app as a chip and the result as a coloured pill, not a sentence: "+string.Join(", ",protectShown.Pills)+" / "+string.Join(", ",protectShown.Tones));
        performance.ProtectFilterForVerification(2);await settle();
        var blockedShown=performance.ProtectShownForVerification;
        check(blockedShown.Length==4&&blockedShown.Any(r=>r.Id==24)&&blockedShown.All(r=>r.InBlocked||r.OutBlocked),"NET-19 Blocked filter, with apps other rules block (NET-22): "+string.Join(", ",blockedShown.Select(r=>r.Name)));
        performance.ProtectFilterForVerification(0);
        await performance.ProtectToggleForVerification(performance.ProtectRowsForVerification.First(r=>r.Id==24),"out");await settle();
        check(fake.Requests.Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"block\":false"))&&!performance.ProtectRowsForVerification.First(r=>r.Id==24).OutBlocked,"NET-19 clicking Blocked allows it again");
        {
            // NET-74: the pill opens Allow / Block instead of acting on the click; the one-entry Firewall Mode list is gone.
            var row=performance.ProtectRowsForVerification.First(r=>r.Id==24);var pillMenu=performance.ProtectPillMenuForVerification(row,"out");
            check(pillMenu.Length==2&&pillMenu[0]==("Allow",true,true)&&pillMenu[1]==("Block",false,true)&&!performance.ProtectModeListShownForVerification,
                "NET-74 an Allowed pill's menu offers Allow (checked) and Block, and no Firewall Mode list shows: "+string.Join(", ",pillMenu.Select(m=>$"{m.Header} {m.Checked} {m.Enabled}")));
            int asked=fake.Requests.Count;
            await performance.ProtectPillChooseForVerification(row,"out","Allow");
            check(!fake.Requests.Skip(asked).Any(r=>r.Contains("protect_set")),"NET-74 choosing the current state sends nothing");
            await performance.ProtectPillChooseForVerification(row,"out","Block");await settle();
            row=performance.ProtectRowsForVerification.First(r=>r.Id==24);pillMenu=performance.ProtectPillMenuForVerification(row,"out");
            check(fake.Requests.Skip(asked).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"app\":24")&&r.Contains("\"block\":true"))&&row.OutBlocked&&pillMenu[1].Checked&&!pillMenu[0].Checked,
                "NET-74 Block in the menu blocks the app and the menu then checks Block");
            await performance.ProtectPillChooseForVerification(row,"out","Allow");await settle();
            check(fake.Requests.Skip(asked).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"block\":false"))&&!performance.ProtectRowsForVerification.First(r=>r.Id==24).OutBlocked,"NET-74 Allow in the menu allows it again");
            var fixedMenu=performance.ProtectPillMenuForVerification(svchost,"out");
            check(fixedMenu.Length==3&&fixedMenu[0].Header.StartsWith("Cannot be blocked")&&fixedMenu.All(m=>!m.Enabled),"NET-74 an app Pathweft cannot block shows why in its menu with both choices disabled: "+string.Join(", ",fixedMenu.Select(m=>m.Header)));
        }
        await performance.ProtectToggleForVerification(refused,"in");await settle();
        check(performance.ProtectStatusForVerification.Contains("netsh could not add"),"NET-19 a refused change states the service's reason: "+performance.ProtectStatusForVerification);
        await performance.ProtectSwitchForVerification();await settle();
        check(fake.Requests.Any(r=>r.Contains("\"op\":\"protect_enable\"")&&r.Contains("\"on\":false"))&&!performance.ProtectOnForVerification&&performance.ProtectStatusForVerification.Contains("Protect is off"),"NET-19 the Protect switch turns the rules off: "+performance.ProtectStatusForVerification);
        await performance.ProtectSwitchForVerification();await settle();
        check(performance.ProtectOnForVerification,"NET-19 and on again");
        await VerifyProtectOptimizer122(fake,check,settle);
        await performance.NetworkDigestCheckNowForVerification();await settle();
        // NET-42: no card; First Seen and Last Seen; Show New apps; the review mark; mute and snooze from the row's menu.
        var headers=performance.ProtectHeadersForVerification;int version=Array.IndexOf(headers,"Version");
        check(version>=0&&headers.ElementAtOrDefault(version+1)=="First Seen"&&headers.ElementAtOrDefault(version+2)=="Last Seen"&&headers.Contains("Traffic"),"NET-42 Protect has no digest card; First Seen and Last Seen follow Version, Traffic is the total: "+string.Join(", ",headers));
        var seen=performance.ProtectRowsForVerification.First(r=>r.Id==24);
        check(seen.FirstSeen!=null&&seen.LastSeen>seen.FirstSeen&&seen.FirstSeenText.Length>0&&seen.LastSeenText.Length>0&&seen.Review==null&&seen.ReviewVisibility!=Visibility.Visible,"NET-42 the dates come from the service's apps; a signed new program is not marked: "+seen.FirstSeenText+" / "+seen.LastSeenText);
        performance.ProtectFilterForVerification(3);await settle();
        var newApps=performance.ProtectShownForVerification;
        check(newApps.Length==1&&newApps[0].Id==24,"NET-42 Show New apps: programs first seen in the last 7 days: "+string.Join(", ",newApps.Select(r=>r.Name)));
        performance.ProtectFilterForVerification(0);await settle();
        string now=DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        fake.Apps.Add(new{id=41,key=@"path:c:\tools\fresh.exe",kind="app",name="fresh.exe",path=@"C:\Tools\fresh.exe",publisher=(string)null,version=(string)null,signed=false,first_seen=now,last_seen=now});
        await performance.NetworkDigestCheckNowForVerification();await performance.ProtectReloadForVerification();await settle();
        var fresh=performance.ProtectRowsForVerification.FirstOrDefault(r=>r.Id==41);
        check(fresh?.Review!=null&&fresh.ReviewVisibility==Visibility.Visible&&fresh.ReviewTip.StartsWith("To review: ")&&fresh.FirstSeenTip.StartsWith("First seen "),"NET-42 a new program to review is marked with its reason: "+fresh?.ReviewTip);
        var marks=fresh==null?default:await performance.ProtectReviewMarkForVerification(fresh);var unmarked=await performance.ProtectReviewMarkForVerification(seen);
        check(marks.Apps&&!marks.FirstSeen&&!unmarked.Apps&&!unmarked.FirstSeen,"NET-59 the review mark is at the end of the app's row header (Apps), not in First Seen: "+marks);
        CaptureNetwork("5-protect-seen");
        string digestFile=Path.Combine(Settings.Dir,"network-digest.json");
        bool Stored(string list)=>JsonDocument.Parse(File.ReadAllText(digestFile)).RootElement.GetProperty(list) is var e&&(e.ValueKind==JsonValueKind.Array?e.EnumerateArray().Any(m=>m.GetString()==@"c:\tools\fresh.exe"):e.EnumerateObject().Any(m=>m.Name==@"c:\tools\fresh.exe"));
        MenuItem[] Menu()=>performance.ProtectMenuForVerification(performance.ProtectRowsForVerification.First(r=>r.Id==41));
        var menu=Menu();
        check(menu.Length==2&&(string)menu[0].Header=="Snooze notices"&&menu[0].IsEnabled&&(string)menu[1].Header=="Mute notices","NET-42 the row's menu: Snooze notices, Mute notices");
        menu[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await settle();
        menu=Menu();
        check(Stored("Muted")&&performance.ProtectRowsForVerification.First(r=>r.Id==41).Review==null&&(string)menu[1].Header=="Unmute notices"&&!menu[0].IsEnabled,"NET-42 Mute notices is kept in the profile and clears the mark");
        menu[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await settle();
        Menu()[0].Items.OfType<MenuItem>().First(i=>(string)i.Header=="7 days").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await settle();
        menu=Menu();
        check(!Stored("Muted")&&Stored("Snoozed")&&((string)menu[0].Header).StartsWith("Notices snoozed until")&&menu[0].IsEnabled&&(string)menu[1].Header=="Mute notices","NET-42 Unmute, then Snooze notices for 7 days, kept in the profile: "+menu[0].Header);
        var protectRowsNow=performance.ProtectRowsForVerification;int protectBlocked=protectRowsNow.Count(x=>x.InBlocked||x.OutBlocked),protectTotal=protectRowsNow.Count(),weekApps=performance.NetworkDigestForVerification.Length;
        check(performance.ProtectCardForVerification==$"On | {protectBlocked:N0} of {protectTotal:N0} app{(protectTotal==1?"":"s")} blocked","NET-35, NET-68 the Protect widget: state and blocked apps of all apps: "+performance.ProtectCardForVerification);
        var protectBar=performance.ProtectBarForVerification;
        var protectExpected=new[]{("NetworkAllowed",(double)(protectTotal-protectBlocked)),("RiskHigh",(double)protectBlocked)}.Where(p=>p.Item2>0).ToArray();
        check(protectTotal>0&&protectBar.SequenceEqual(protectExpected),"NET-68 the Protect widget's bar: allowed apps green, blocked apps red, in proportion: "+string.Join(", ",protectBar.Select(p=>p.Brush+" "+p.Share)));
        check(weekApps>0&&performance.ProtectBadgeForVerification==$"{weekApps:N0} new"&&performance.ProtectBadgeWarnForVerification&&performance.ProtectBadgeTipForVerification.StartsWith($"{weekApps:N0} app"),"NET-68 the Protect widget's badge: the apps new this week, amber (TransferWarn): "+performance.ProtectBadgeForVerification+" / "+performance.ProtectBadgeTipForVerification);
        CaptureNetwork("7-network-widgets-protect");
    }

    // NET-22: the optimizer, against fixed firewall rules: effective state from any
    // enabled block rule, intent kept by Pathweft's own rule, stale rules, the report.
    async Task VerifyProtectOptimizer122(FakeNetworkService fake,Action<bool,string> check,Func<Task> settle)
    {
        var rows=performance.ProtectRowsForVerification;
        var foreign=rows.First(r=>r.Id==32);var refused=rows.First(r=>r.Id==31);var curl=rows.First(r=>r.Id==24);
        check(!performance.NetworkStatusShownForVerification&&performance.NetworkTitleForVerification=="Protect","Protect shows neither the Traffic Monitor graph note nor its selected app: "+performance.NetworkTitleForVerification);
        check(foreign.OutText=="Blocked"&&foreign.OutState=="blocked"&&foreign.OutTip.Contains("GlassWire foreign out")&&foreign.OutTip.Contains("not created by Pathweft")&&foreign.InText=="Blocked"&&foreign.InTip.Contains("default"),
            "NET-22 an app another rule blocks shows Blocked and names the rule: "+foreign.OutTip);
        check(refused.InText=="Blocked: Public"&&refused.InTip.Contains("not on the current network"),"NET-22 a block on some networks only says which: "+refused.InText+" | "+refused.InTip);
        check(curl.OutText=="Allowed"&&curl.OutTip.StartsWith("Allowed: no enabled Windows Firewall rule"),"NET-22 Allowed means no enabled rule blocks it");
        int before=fake.Requests.Count;
        await performance.ProtectToggleForVerification(foreign,"out");await settle();
        check(fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"app\":32")&&r.Contains("\"block\":true"))&&performance.ProtectStatusForVerification.Contains("stays blocked if \"GlassWire foreign out\" is removed"),
            "NET-22 blocking in Pathweft too records the owner's intent as Pathweft's own rule: "+performance.ProtectStatusForVerification);
        await performance.ProtectToggleForVerification(performance.ProtectRowsForVerification.First(r=>r.Id==32),"out");await settle();
        check(performance.ProtectStatusForVerification.Contains("still blocks it")&&performance.ProtectRowsForVerification.First(r=>r.Id==32).OutText=="Blocked",
            "NET-22 removing Pathweft's block says another rule still blocks: "+performance.ProtectStatusForVerification);
        check(performance.ProtectStaleForVerification==1,"NET-22 a Pathweft rule for a program no longer on disk is offered for removal: "+performance.ProtectStaleForVerification);
        string report=performance.ProtectReportForVerification;
        System.Windows.Media.Brush Key(string key)=>(System.Windows.Media.Brush)FindResource(key);
        var tileBrushes=performance.ProtectReportTileBrushesForVerification;var reportChecks=performance.ProtectReportChecksForVerification;
        // NET-76: curl keeps Pathweft's allow rule from the checks above, so the fixture's 7 rules are 8, with 2 allows.
        check(report.Contains("rules: 8")&&report.Contains("enabled: 8")&&report.Contains("block: 6")&&report.Contains("allow: 2")&&report.Contains("Pathweft: 2 rules")&&report.Contains("GlassWire: 2 rules")
            &&report.Contains("Duplicates: 1")&&report.Contains("Missing programs: 2")&&report.Contains("Overridden allows: 1")&&report.Contains("Group Policy locked: 1")&&report.Contains("Stale Pathweft rules: 1"),
            "NET-22, NET-67 Rules report as tiles, owners and checks: "+report);
        check(tileBrushes.Length==4&&tileBrushes[2]==Key("RiskHigh")&&tileBrushes[3]==Key("NetworkAllowed")&&performance.ProtectReportOwnerSegmentsForVerification>=2
            &&reportChecks.Length==5&&reportChecks.All(c=>c.Badge==Key("RiskCaution"))&&performance.ProtectReportRemoveShownForVerification
            &&performance.ProtectReportOwnerShadesForVerification.Zip(performance.ProtectReportOwnerShadesForVerification.Skip(1)).All(p=>p.First-p.Second>=.2),
            "NET-67 block tile red, allow tile green, an owner bar of segments, five checks with caution badges and Remove stale on the stale row: "+string.Join(", ",reportChecks.Select(c=>c.Name)));
        performance.ProtectReportShownForVerification=true;await settle();CaptureNetwork("4b-protect-rules");performance.ProtectReportShownForVerification=false;
        before=fake.Requests.Count;
        await performance.ProtectRemoveStaleForVerification();await settle();
        check(fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_set\"")&&r.Contains("\"app\":33")&&r.Contains("\"block\":false"))&&performance.ProtectStaleForVerification==0,"NET-22 Remove stale rules deletes Pathweft's stale rule");
        var staleCheck=performance.ProtectReportChecksForVerification.FirstOrDefault(c=>c.Name.StartsWith("Stale Pathweft rules"));
        check(staleCheck.Name=="Stale Pathweft rules: 0"&&staleCheck.Badge==Key("NetworkAllowed")&&!performance.ProtectReportRemoveShownForVerification,
            "NET-67 with no stale rules left the check's badge is green and Remove stale is gone: "+staleCheck.Name);
        var gpo=FirewallState.ParsePolicy(@"v2.30|Action=Block|Active=TRUE|Dir=Out|Profile=Public|Profile=Private|App=C:\Tools\x.exe|Name=Policy x|");
        check(gpo is {Locked:true,Block:true,Dir:"out",Profiles:FirewallRule.Public|FirewallRule.Private}&&gpo.Name=="Policy x","NET-22 Group Policy rules are read as locked");
    }

    // NET-23..NET-25: the GlassWire migration against fixed rules covering every case of
    // the golden rule, the before/after check (identical, then a mismatch), Undo, the
    // pills of kept rules, and folder blocks.
    async Task VerifyProtectMigration125(FakeNetworkService fake,Action<bool,string> check,Func<Task> settle)
    {
        var realSource=FirewallState.Source;var realExists=FirewallState.Exists;var realRunning=PerformancePanel.GlassWireRunning;var realPoll=PerformancePanel.MigrationPoll;
        var realAttributes=FirewallState.Attributes;var realRoot=FirewallState.RootAvailable;
        FirewallRule Gw(string name,string program,string dir,bool block,int profiles=0x7FFFFFFF,bool enabled=true,bool any=true)=>new(name,"GlassWire",program,dir,block,enabled,profiles,false,any);
        FirewallRule[] original=[
            Gw("GlassWire.out.app_1.profile_7.mode_0",@"C:\Apps\cr.exe","out",true),
            Gw("GlassWire.in.app_2.profile_7.mode_0",@"C:\Apps\edge.exe","in",true),
            new("Edge mDNS-In","@{Microsoft.Edge}",@"C:\Apps\edge.exe","in",false,true,FirewallRule.All,false,false),
            Gw("GlassWire.in.app_3.profile_6.mode_1",@"C:\Apps\p2p.exe","in",false,FirewallRule.Private|FirewallRule.Public),
            Gw("GlassWire.out.app_4.profile_7.mode_1",@"C:\Apps\app.exe","out",false),
            Gw("GlassWire.in.app_5.profile_7.mode_0",@"C:\Missing\old.exe","in",true),
            Gw("GlassWire.in.app_6.profile_7.mode_0",@"C:\Apps\quiet.exe","in",true),
            Gw("GlassWire.in.app_7.profile_7.mode_1",@"C:\Apps\svc.exe","in",false,any:false),
            Gw("GlassWire.in.app_8.profile_7.mode_0",@"C:\Apps\off.exe","in",true,enabled:false),
            Gw("GlassWire.in.app_9.profile_2.mode_1",@"C:\Apps\split.exe","in",false,FirewallRule.Private),
            Gw("GlassWire.in.app_9.profile_4.mode_0",@"C:\Apps\split.exe","in",true,FirewallRule.Public),
            new("Photo out","",@"C:\Apps\photo.exe","out",true,true,FirewallRule.All,false)];
        bool dropOne=false;
        FirewallState State()
        {
            if(!fake.Migrated)return new FirewallState{Rules=original,CurrentProfiles=FirewallRule.Private|FirewallRule.Public};
            var removes=new HashSet<string>(fake.StagedRemoves);int i=0;
            var created=fake.StagedCreates.Skip(dropOne?1:0).Select(c=>new FirewallRule($"Pathweft Protect m{fake.Stamp}-{++i} {c.Dir}","Pathweft Protect",c.Path,c.Dir,c.Action=="block",true,c.Profiles,false));
            var repaired=fake.Repaired.Select((c,n)=>new FirewallRule($"Pathweft Protect m{fake.Stamp}-r1-{n+1} {c.Dir}","Pathweft Protect",c.Path,c.Dir,c.Action=="block",true,c.Profiles,false));
            return new FirewallState{Rules=[..original.Where(r=>!(FirewallMigration.IsGlassWire(r)&&removes.Contains(r.Name))),..created,..repaired],CurrentProfiles=FirewallRule.Private|FirewallRule.Public};
        }
        FirewallState.Source=State;FirewallState.Exists=path=>path.IndexOf("missing",StringComparison.OrdinalIgnoreCase)<0;
        PerformancePanel.GlassWireRunning=()=>true;PerformancePanel.MigrationPoll=TimeSpan.FromMilliseconds(10);
        string seen=DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        fake.Apps.Add(new{id=40,key=@"path:c:\apps\cr.exe",kind="app",name="Crash reporter",path=@"C:\Apps\cr.exe",publisher=(string)null,version=(string)null,signed=false,first_seen=seen,last_seen=seen});
        try
        {
            var plan=FirewallMigration.Plan(State());
            var creates=plan.Creates.Select(c=>$"{System.IO.Path.GetFileName(c.Path)} {c.Dir} {c.Action} {c.Profiles}").OrderBy(x=>x).ToArray();
            check(string.Join(", ",creates)=="cr.exe out block 7, edge.exe in block 7, p2p.exe in allow 6, split.exe in allow 2",
                "NET-25 golden rule plan: an outgoing block the default would allow, an incoming block overriding another allow, GlassWire-only incoming allows with their profiles: "+string.Join(", ",creates));
            check(plan.Removes.Length==9&&plan.Left.Length==1&&plan.Left[0].Name.Contains("app_7")&&plan.Missing==1&&plan.Disabled==1&&plan.Redundant==3&&plan.GlassWire==10,
                $"NET-25 dropped and left in place: removes {plan.Removes.Length}, left {plan.Left.Length}, missing {plan.Missing}, disabled {plan.Disabled}, redundant {plan.Redundant}");
            check(plan.Creates.First(c=>c.Path.EndsWith("edge.exe")).Reason.Contains("overrides another rule")&&plan.Creates.First(c=>c.Path.EndsWith("cr.exe")).Reason.Contains("default would allow")
                &&plan.Creates.First(c=>c.Path.EndsWith("p2p.exe")).Reason.Contains("no other rule allows it"),"NET-25 each kept rule says why");
            // NET-55 (found by the Network Index service thread's review): a program-less rule limited to a Store app or to
            // listed users is not a rule for every program, so GlassWire's own allow and block stay kept
            FirewallRule[] scoped=[
                new("Store app in","@{Store}","","in",false,true,FirewallRule.Domain|FirewallRule.Private,false,true,AppScoped:true),
                Gw("GlassWire.in.app_20.profile_7.mode_1",@"C:\Apps\share.exe","in",false),
                new("Listed users block","","","out",true,true,FirewallRule.All,false,false),
                Gw("GlassWire.out.app_21.profile_7.mode_0",@"C:\Apps\service.exe","out",true)];
            var scopedPlan=FirewallMigration.Plan(new FirewallState{Rules=scoped,CurrentProfiles=FirewallRule.Private|FirewallRule.Public});
            var scopedCreates=scopedPlan.Creates.Select(c=>$"{System.IO.Path.GetFileName(c.Path)} {c.Dir} {c.Action} {c.Profiles}").OrderBy(x=>x).ToArray();
            check(string.Join(", ",scopedCreates)=="service.exe out block 7, share.exe in allow 7","NET-55 a Store app's allow and a listed users' block do not stand in for GlassWire's rules: "+string.Join(", ",scopedCreates));
            var storeRule=FirewallState.ParsePolicy(@"v2.30|Action=Allow|Active=TRUE|Dir=In|AppPkgId=S-1-15-2-1-2-3|LUOwn=S-1-5-21-1-2-3-1001|Name=Store|");
            var listedRule=FirewallState.ParsePolicy(@"v2.30|Action=Block|Active=TRUE|Dir=Out|LUAuth=O:LSD:(A;;CC;;;S-1-5-21-1-2-3-1002)|Name=Listed|");
            check(storeRule is {AppScoped:true,AnyScope:true}&&listedRule is {AppScoped:false,AnyScope:false},"NET-55 Group Policy rules keep their app-container and user conditions");
            // NET-60 (found by the Network Index service thread): a program under another account's profile (access denied),
            // on a drive that is not connected or on a share that is offline is not "no longer on disk"; only one reported
            // not found on a drive that is there is.
            FirewallState.Exists=FirewallState.Present;
            FirewallState.Attributes=path=>path.Contains(@"\users\other\",StringComparison.OrdinalIgnoreCase)?throw new UnauthorizedAccessException("Access to the path is denied.")
                :path.StartsWith(@"x:\",StringComparison.OrdinalIgnoreCase)?throw new DirectoryNotFoundException("Could not find a part of the path.")
                :path.StartsWith(@"\\nas\",StringComparison.OrdinalIgnoreCase)?throw new IOException("The network path was not found.")
                :path.Contains("missing",StringComparison.OrdinalIgnoreCase)?throw new FileNotFoundException("Could not find file."):FileAttributes.Normal;
            FirewallState.RootAvailable=root=>!root.StartsWith(@"x:",StringComparison.OrdinalIgnoreCase);
            check(FirewallState.Present(@"C:\Apps\a.exe")&&FirewallState.Present(@"C:\Users\other\jdk\bin\java.exe")&&FirewallState.Present(@"X:\Tools\tool.exe")&&FirewallState.Present(@"\\nas\share\app.exe")
                &&!FirewallState.Present(@"C:\Missing\gone.exe"),"NET-60 access denied, a drive not connected and an offline share count as present; not found on a connected drive counts as gone");
            FirewallRule[] hidden=[
                new("Port allow","","","in",false,true,FirewallRule.All,false,false),
                Gw("GlassWire.in.app_30.profile_7.mode_0",@"C:\Users\other\jdk\bin\java.exe","in",true),
                Gw("GlassWire.out.app_31.profile_7.mode_0",@"X:\Tools\tool.exe","out",true),
                Gw("GlassWire.out.app_32.profile_7.mode_0",@"\\nas\share\app.exe","out",true),
                Gw("GlassWire.out.app_33.profile_7.mode_0",@"C:\Missing\gone.exe","out",true)];
            var hiddenPlan=FirewallMigration.Plan(new FirewallState{Rules=hidden,CurrentProfiles=FirewallRule.Private|FirewallRule.Public});
            var hiddenCreates=hiddenPlan.Creates.Select(c=>$"{System.IO.Path.GetFileName(c.Path)} {c.Dir} {c.Action} {c.Profiles}").OrderBy(x=>x).ToArray();
            check(string.Join(", ",hiddenCreates)=="app.exe out block 7, java.exe in block 7, tool.exe out block 7"&&hiddenPlan.Missing==1,
                $"NET-60 the plan keeps the blocks of programs it cannot read or reach, drops only the one not found (missing {hiddenPlan.Missing}): "+string.Join(", ",hiddenCreates));
            FirewallState.Exists=path=>path.IndexOf("missing",StringComparison.OrdinalIgnoreCase)<0;
            performance.NetworkTabSelectForVerification(1);await Task.Delay(50);await performance.ProtectLoadForVerification;await settle();
            check(performance.ProtectMigrateShownForVerification,"NET-25 the GlassWire rules button shows when GlassWire rules exist");
            performance.ProtectOpenMigrationForVerification();await settle();
            string preview=performance.ProtectMigrationTextForVerification;
            check(preview.Contains("GlassWire rules: 10")&&preview.Contains("Removed from Windows Firewall: 9")&&preview.Contains("Kept as Pathweft block rules: 2")&&preview.Contains("Kept as Pathweft allow rules: 2")
                &&preview.Contains("Left in place: 1")&&preview.Contains("Kept as Pathweft allows (2) | p2p.exe | Incoming | Private, Public")&&preview.Contains("Left in place (1) | ")&&preview.Contains("Undo the move")&&preview.Contains("GlassWire is running"),
                "NET-25 preview: "+preview.Replace("\n"," | ")[..Math.Min(900,preview.Length)]);
            // NET-62: the card reads as a dialog: a filled primary Move to Pathweft, outlined Cancel, figures and the grouped table.
            check(performance.ProtectMigrationButtonsForVerification=="Move to Pathweft:DialogPrimary, Cancel:DialogSecondary"&&performance.ProtectMigrationTableForVerification is >= 5,
                "NET-62 the card's buttons and table: "+performance.ProtectMigrationButtonsForVerification+", rows "+performance.ProtectMigrationTableForVerification);
            CaptureNetwork("4c-protect-migration");
            int before=fake.Requests.Count;
            await performance.ProtectMigrateForVerification();await settle();
            var asked=fake.Requests.Skip(before).ToArray();
            check(asked.Count(r=>r.Contains("\"op\":\"protect_migrate_stage\""))==1&&asked.Any(r=>r.Contains("\"reset\":true")&&r.Contains("GlassWire.in.app_3.profile_6.mode_1")&&r.Contains("\"action\":\"allow\"")&&r.Contains("\"profiles\":6"))
                &&asked.Any(r=>r.Contains("\"op\":\"protect_migrate_start\""))&&asked.Any(r=>r.Contains("\"op\":\"protect_migrate_status\"")),"NET-23 the plan is staged, started and followed to the end");
            string result=performance.ProtectMigrationResultForVerification;
            check(result.StartsWith("Moved")&&result.Contains("GlassWire rules removed: 9")&&result.Contains("Pathweft rules created: 4")&&result.Contains("Check: Identical")&&result.Contains("Undo the move"),"NET-25 the before/after check is identical: "+result);
            var tones=performance.ProtectMigrationTonesForVerification;var progress=performance.ProtectMigrationProgressForVerification;
            check(tones.Contains("pill:Moved=NetworkAllowed")&&tones.Contains("tile:Check=NetworkAllowed")&&!progress.Shown&&performance.ProtectMigrationChangesForVerification=="","NET-69 the result is a green Moved pill with count tiles and no changed-outcome list; the progress strip is gone: "+string.Join(", ",tones)+$", progress {progress.Shown}");
            CaptureNetwork("4f-protect-moved");
            var cr=performance.ProtectRowsForVerification.First(r=>r.Id==40);
            check(cr.OutText=="Blocked"&&cr.OutTip.Contains("Pathweft keeps GlassWire's outgoing block")&&cr.InText=="Blocked"&&performance.ProtectUndoShownForVerification,"NET-23 a kept block counts as Pathweft's own: "+cr.OutTip);
            before=fake.Requests.Count;
            await performance.ProtectToggleForVerification(cr,"out");await settle();
            check(fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_rule_remove\"")&&r.Contains("Pathweft Protect m1700-1 out"))&&!fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_set\"")),
                "NET-23 clicking a kept block removes that rule: "+performance.ProtectStatusForVerification);
            // Undo, then a move where one kept rule is missing afterwards: the check names it.
            await performance.ProtectUndoForVerification();await settle();
            check(fake.Requests.Any(r=>r.Contains("\"op\":\"protect_migrate_undo\"")&&r.Contains("\"stamp\":1700"))&&performance.ProtectMigrationResultForVerification.StartsWith("Undone")&&performance.ProtectMigrationResultForVerification.Contains("GlassWire rules restored: 9")
                &&FirewallMigration.Verify(plan,State()).Differences.Length==0,"NET-23 Undo restores GlassWire's rules: "+performance.ProtectMigrationResultForVerification);
            dropOne=true;
            await performance.ProtectMigrateForVerification();await settle();
            result=performance.ProtectMigrationResultForVerification;
            string changes=performance.ProtectMigrationChangesForVerification;tones=performance.ProtectMigrationTonesForVerification;
            check(result.Contains("Check: 3 changed")&&changes.StartsWith("Changed outcomes (3)")&&changes.Contains("cr.exe outgoing")&&tones.Contains("tile:Check=TransferWarn"),"NET-25, NET-69 the check names every changed outcome in its list: "+result+" / "+changes);
            // NET-61: the card offers the rule the move left out, from the move's backup, and adds it without Undo.
            fake.Backup=()=>new{v=1,ok=true,stamp=fake.Stamp,
                rules=original.Where(r=>FirewallMigration.IsGlassWire(r)&&fake.StagedRemoves.Contains(r.Name)).Select(r=>new{name=r.Name,program=r.Program,dir=r.Dir,action=r.Block?"block":"allow",profiles=r.ProfileMask,enabled=r.Enabled}).ToArray(),
                created=fake.StagedCreates.Skip(1).Concat(fake.Repaired).Select(c=>new{path=c.Path,dir=c.Dir,action=c.Action,profiles=c.Profiles}).ToArray()};
            performance.ProtectOpenMigrationForVerification();await performance.ProtectRepairLoadForVerification;await settle();
            string offer=performance.ProtectRepairTextForVerification;
            check(offer.Contains("1 rule is missing from the last move")&&offer.Contains("cr.exe outgoing block")&&performance.ProtectRepairShownForVerification,"NET-61 the card offers the rule the move left out: "+offer);
            var list=performance.ProtectRepairListForVerification;
            check(list.Shown&&list.Open&&list.Header=="The missing rule"&&list.Rows==1&&!list.Tooltip,$"NET-69 the missing rule is listed in an open expander, not a tooltip: {list}");
            CaptureNetwork("4e-protect-repair");
            before=fake.Requests.Count;
            await performance.ProtectRepairForVerification();await settle();
            check(fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_migrate_repair\"")&&r.Contains("\"stamp\":1700")&&r.Contains("cr.exe")&&r.Contains("\"action\":\"block\"")&&r.Contains("\"profiles\":7"))
                &&performance.ProtectMigrationResultForVerification.StartsWith("Added")&&performance.ProtectMigrationResultForVerification.Contains("Rules added: 1")&&!performance.ProtectRepairShownForVerification
                &&FirewallMigration.Verify(plan,State()).Differences.Length==0,"NET-61 Add sends the left-out rule; afterwards nothing is missing and every outcome matches the plan: "+performance.ProtectMigrationResultForVerification);
            fake.Backup=null;
            dropOne=false;await performance.ProtectUndoForVerification();await settle();
            // Folder blocks.
            before=fake.Requests.Count;
            await performance.ProtectBlockFolderForVerification(@"C:\Blocked","out");await settle();
            check(fake.Requests.Skip(before).Any(r=>r.Contains("\"op\":\"protect_folder\"")&&r.Contains("\"dir\":\"out\"")&&r.Contains("\"block\":true"))&&performance.ProtectFoldersShownForVerification==1
                &&performance.ProtectStatusForVerification.Contains("every 10 minutes"),"NET-24 Block folder sends the folder and Rules lists it: "+performance.ProtectStatusForVerification);
            performance.ProtectReportShownForVerification=true;await settle();CaptureNetwork("4d-protect-folders");performance.ProtectReportShownForVerification=false;
            await performance.ProtectRemoveFolderForVerification(@"C:\Blocked");await settle();
            check(fake.Requests.Any(r=>r.Contains("\"op\":\"protect_folder\"")&&r.Contains("\"block\":false"))&&performance.ProtectFoldersShownForVerification==0,"NET-24 Remove deletes the folder block");
            var gpo=FirewallState.ParsePolicy(@"v2.30|Action=Allow|Active=TRUE|Dir=In|Protocol=17|LPort=5353|App=C:\x.exe|Name=mDNS|");
            check(gpo is {AnyScope:false}&&FirewallState.ParsePolicy(@"v2.30|Action=Block|Active=TRUE|Dir=In|App=C:\x.exe|Name=x|") is {AnyScope:true},"NET-25 Group Policy rules limited to ports are not any-scope");
        }
        finally{FirewallState.Source=realSource;FirewallState.Exists=realExists;FirewallState.Attributes=realAttributes;FirewallState.RootAvailable=realRoot;PerformancePanel.GlassWireRunning=realRunning;PerformancePanel.MigrationPoll=realPoll;}
    }

    // NET-13: Help describes the Network view, what is measured, the no-blocking default and where data is kept.
    static void VerifyNetworkHelp113(Action<bool,string> check)
    {
        string view=HelpWindow.TextForVerification("Network")??"",none=HelpWindow.TextForVerification("Protect")??"",apps=HelpWindow.TextForVerification("New apps")??"",scanner=HelpWindow.TextForVerification("Network Scanner")??"";
        check(view.Contains("Network view")&&view.Contains("Internet, LAN, Tailscale and Local")&&view.Contains("no driver")&&view.Contains(@"C:\ProgramData\Pathweft\services\network")&&view.Contains("14 days"),"NET-13 Help: the Network view, what is measured and where data is kept");
        check(none.Contains("never blocks anything on its own")&&none.Contains("Windows Firewall rule")&&none.Contains("protect-reset")&&none.Contains("uninstalled")&&apps.Contains("Mute notices")&&apps.Contains("Snooze notices (1, 3 or 12 hours"),"NET-13, NET-21 Help: Protect (explicit blocks, Windows Firewall rules, reset, uninstall); new apps with mute and snooze");
        check(apps.Contains("end of its Apps cell")&&!apps.Contains("First Seen column")&&scanner.Contains("a ring when it did not")&&scanner.Contains("also after Pathweft restarts")&&view.Contains("while the widgets are still loading"),"NET-57..NET-59 Help: the review mark in the Apps cell, the scanner's status dot and online state after a restart, widgets usable while loading");
        check(none.Contains("Firewall switch")&&none.Contains("In Connections")&&none.Contains("default")&&scanner.Contains("ARP")&&scanner.Contains("Auto-scan")&&scanner.Contains("First Seen")&&view.Contains("tab selectors")&&view.Contains("3 hours (the default)")&&view.Contains("Pause"),"NET-34..38, MONITOR-46 Help: the widgets select the tabs, 3 hours by default and Pause, Protect's switch, pills and default blocks, the scanner");
        check(view.Contains("Network button")&&view.Contains("Traffic Monitor")&&view.Contains("Columns")&&view.Contains("navigator"),"NET-21 Help: the Network button and the Traffic Monitor");
        check((HelpWindow.TextForVerification("Performance, Network and Maintenance")??"") is {} modes&&modes.Contains("every other toolbar button is disabled")&&modes.Contains("only the cards or widgets"),"TOOLBAR-03 Help: a mode's view disables the rest of the toolbar; with only its cards or widgets every button stays enabled");
        check(view.Contains("separate from Performance")&&view.Contains("three network widgets")&&view.Contains("works like Performance")&&view.Contains("gauge")&&view.Contains("WAN, LAN and Tailscale bars")&&!(HelpWindow.TextForVerification("Performance")??"").Contains("folder I/O and Network"),"NET-26..29 Help: the Network view's own widgets; Performance without the Network card");
        check(view.Contains("world map")&&view.Contains("Live Connections")&&view.Contains("IP Geolocation by DB-IP (https://db-ip.com)")&&view.Contains("Natural Earth")&&view.Contains("WAN & LAN")&&view.Contains("Export")&&view.Contains("Countries")
            &&none.Contains("First Seen")&&none.Contains("New apps")&&!apps.Contains(" card ")&&scanner.Contains("Description")&&scanner.Contains("mDNS")&&scanner.Contains("IEEE")&&scanner.Contains("System"),"NET-39..NET-44 Help: the map and its data credit, WAN & LAN and Export, Protect's dates and New apps, the scanner's names and types");
        check(view.Contains("close the apps panel")&&view.Contains("Filter button"),"NET-45 Help: the apps panel in Columns collapses and Filter opens it again");
        check(view.Contains("Arrows run along the arcs")&&view.Contains("pulses")&&view.Contains("Click a country"),"NET-46, NET-48 Help: the map's arrows and pulses, a country's host list");
        check(none.Contains("Filter button")&&none.Contains("Rules menu")&&none.Contains("+N more")&&none.Contains("time chart")&&none.Contains("shield")&&none.Contains("Active Apps"),"NET-50 Help: Protect's Filter, Rules menu, hosts button, Traffic chart, shield and group");
        check(view.Contains("country names")&&view.Contains("Live Connections switch"),"NET-49 Help: the map's country names and the Live Connections switch");
        check(view.Contains("apps panel starts closed")&&view.Contains("remembers whether it is open")&&view.Contains("on by default and remembered")&&none.Contains("expand it under the row")&&none.Contains("Hosts, last 24 hours")&&none.Contains("Show in Traffic Monitor"),"NET-63..NET-66 Help: the apps panel closed by default, Live Connections remembered, Protect's expanded row");
        check((HelpWindow.TextForVerification("Agents (MCP)")??"").Contains("network usage"),"NET-13 Help: the MCP reads network usage");
        check((HelpWindow.TextForVerification("Control D")??"") is {} controlD&&controlD.Contains("Read token")&&controlD.Contains("Credential Manager")&&controlD.Contains("controld.db")&&controlD.Contains("1,000")&&controlD.Contains("Write token needed")&&controlD.Contains("review")&&controlD.Contains("Confirmed or Not confirmed")&&controlD.Contains("except a rule you choose in the tab or apply in a review")&&controlD.Contains("All devices")&&controlD.Contains("Device column")&&controlD.Contains("busiest domains")&&controlD.Contains("Window chip")&&controlD.Contains("Explorer, the decisions grouped")&&controlD.Contains("CSV file")&&controlD.Contains("Map, the countries")&&controlD.Contains("Policy switches apply at once"),"CTRLD-06, CTRLD-08 Help: the Log, Explorer, Map and Policy views; Control D's token in Credential Manager, the widget and tab, the collection into controld.db, and changes only through a review with a Write token");
        string move=HelpWindow.TextForVerification("GlassWire rules")??"";
        check(move.Contains("Move to Pathweft")&&move.Contains("Check, Identical in green")&&move.Contains("Undo the move")&&move.Contains("before uninstalling")&&move.Contains("Block a folder")&&move.Contains("10 minutes"),"NET-23..NET-25 Help: moving GlassWire's rules, the check, Undo, uninstall and folder blocks");
        check(move.Contains("missing from the last move")&&move.Contains("Add button")&&move.Contains("not connected"),"NET-60, NET-61 Help: unreadable or disconnected programs count as there, the repair of the last move");
        string index=HelpWindow.TextForVerification("Settings → File index")??"",monitor=HelpWindow.TextForVerification("Settings → Network monitor")??"";
        check(index.Contains("Pathweft index")&&index.Contains("Indexed contents")&&monitor.Contains("Capture")&&monitor.Contains("GlassWire move"),"SETTINGS-03 Help: the File index and Network monitor pages");
    }

    // NET-12: get_network_usage and get_network_connections on the --performance-mcp server, through the pipe.
    static async Task VerifyNetworkMcp112(Action<bool,string> check)
    {
        var fake=new FakeNetworkService("Pathweft.Network.Verify."+Guid.NewGuid().ToString("N"));
        fake.Apps.Add(new{id=24,key="signed:curl",kind="app",name="The curl executable",path=@"C:\Windows\System32\curl.exe",publisher="Microsoft Windows",signed=true});
        using var stop=new CancellationTokenSource();
        var serving=fake.Serve(stop.Token);
        string profile=Path.Combine(Settings.Dir,"mcp-network");Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile,"settings.txt"),"performance.record=0\n");
        async Task Session(string pipe,Func<Func<string,object,Task<JsonElement>>,Task> body)
        {
            var start=new ProcessStartInfo(Program.Executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add("--performance-mcp");start.Environment["PATHWEFT_PROFILE"]=profile;start.Environment["PATHWEFT_VERIFY_NETWORK_PIPE"]=pipe;
            using var child=Process.Start(start);var errors=child.StandardError.ReadToEndAsync();int id=0;
            async Task<JsonElement> Call(string method,object parameters)
            {
                await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=++id,method,@params=parameters}));await child.StandardInput.FlushAsync();
                using var response=JsonDocument.Parse(await child.StandardOutput.ReadLineAsync()??"{}");return response.RootElement.Clone();
            }
            await Call("initialize",new{protocolVersion="2025-06-18",capabilities=new{},clientInfo=new{name="Pathweft NET-12 check",version="1"}});
            await child.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");await child.StandardInput.FlushAsync();
            await body(Call);
            child.StandardInput.Close();await child.WaitForExitAsync();
            check(child.ExitCode==0&&(await errors).Length==0,"NET-12 MCP server exits cleanly");
        }
        static (bool Error,JsonElement Data,string Text) Result(JsonElement reply)
        {
            var result=reply.GetProperty("result");string text=result.GetProperty("content")[0].GetProperty("text").GetString();
            bool error=result.GetProperty("isError").GetBoolean();
            return(error,error?default:JsonDocument.Parse(text).RootElement.Clone(),text);
        }
        try
        {
            await Session(fake.Name,async call=>
            {
                var tools=(await call("tools/list",new{})).GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
                var usageTool=tools.FirstOrDefault(t=>t.GetProperty("name").GetString()=="get_network_usage");
                var rowsTool=tools.FirstOrDefault(t=>t.GetProperty("name").GetString()=="get_network_connections");
                check(usageTool.ValueKind==JsonValueKind.Object&&rowsTool.ValueKind==JsonValueKind.Object&&usageTool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()
                    &&rowsTool.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("iface",out _),"NET-12 both network tools are listed, read-only, with their filters");
                var usage=Result(await call("tools/call",new{name="get_network_usage",arguments=new{last_minutes=60,limit=2}}));
                check(!usage.Error&&usage.Data.GetProperty("total").GetInt32()==3&&usage.Data.GetProperty("returned").GetInt32()==2&&usage.Data.GetProperty("next_offset").GetInt32()==2
                    &&usage.Data.GetProperty("rows")[0].GetProperty("in").GetInt64()==20_037_999&&usage.Data.GetProperty("tier").GetString()=="minute","NET-12 get_network_usage: per-app totals, paged: "+usage.Text[..Math.Min(300,usage.Text.Length)]);
                int before=fake.Requests.Count;
                var rows=Result(await call("tools/call",new{name="get_network_connections",arguments=new{app=24,port=443,iface="physical",limit=2}}));
                var asked=fake.Requests.Skip(before).FirstOrDefault(r=>r.Contains("\"op\":\"rows_range\""))??"";
                check(!rows.Error&&rows.Data.GetProperty("returned").GetInt32()==2&&rows.Data.GetProperty("has_more").GetBoolean()&&rows.Data.GetProperty("next_after").GetInt64()==2
                    &&rows.Data.GetProperty("rows")[0].GetProperty("app_name").GetString()=="The curl executable"&&rows.Data.GetProperty("rows")[0].GetProperty("dns").GetString()=="speed.cloudflare.com",
                    "NET-12 get_network_connections: rows with app names and a continuation: "+rows.Text[..Math.Min(300,rows.Text.Length)]);
                check(asked.Contains("\"app\":24")&&asked.Contains("\"port\":443")&&asked.Contains("\"iface\":\"physical\"")&&asked.Contains("\"limit\":2"),"NET-12 filters reach the service: "+asked);
                var badIface=Result(await call("tools/call",new{name="get_network_connections",arguments=new{iface="wifi"}}));
                var badIp=Result(await call("tools/call",new{name="get_network_connections",arguments=new{ip="not-an-ip"}}));
                var badArg=await call("tools/call",new{name="get_network_usage",arguments=new{delete=true}});
                var tooLong=Result(await call("tools/call",new{name="get_network_usage",arguments=new{from="2024-01-01T00:00:00Z",to="2026-01-01T00:00:00Z"}}));
                check(badIface.Error&&badIp.Error&&tooLong.Error&&(badArg.TryGetProperty("error",out _)||badArg.GetProperty("result").GetProperty("isError").GetBoolean()),"NET-12 invalid interface, address, unknown argument and a range over 366 days are refused");
            });
            await Session("Pathweft.Network.Absent."+Guid.NewGuid().ToString("N"),async call=>
            {
                var absent=Result(await call("tools/call",new{name="get_network_usage",arguments=new{}}));
                check(absent.Error&&absent.Text.Contains("not running"),"NET-12 an absent service is a stated error: "+absent.Text);
            });
        }
        finally{stop.Cancel();await serving;}
    }

    // NET-38: the Network Scanner against a fake adapter and fake scans; the owner's LAN is never scanned here.
    async Task VerifyNetworkScanner138(Action<bool,string> check,Func<Task> settle)
    {
        var realAdapters=PerformancePanel.ScannerAdapters;var realScan=PerformancePanel.ScanSource;var realProbe=PerformancePanel.ScannerProbe;var realGateway=PerformancePanel.ScannerGateway;
        int round=0;var probed=new List<string[]>();
        PerformancePanel.ScannerAdapters=()=>[("Ethernet","192.0.2.10",24)];
        // NET-43: a Samsung TV (OUI 00-07-AB) and an Epson printer (OUI 00-26-AB) answer the fake probes; 192.0.2.1 is the gateway.
        PerformancePanel.ScanSource=(address,_)=>Task.FromResult(++round==1
            ?new[]{("192.0.2.1","02:00:00:00:00:01","router.example"),("192.0.2.20","02:00:00:00:00:14","printer.example"),("192.0.2.30","02:00:00:00:00:1E","Generic"),("192.0.2.40","00:07:AB:00:00:28",(string)null),("192.0.2.50","00:26:AB:00:00:32",(string)null)}
            :new[]{("192.0.2.1","02:00:00:00:00:01","router.example"),("192.0.2.21","02:00:00:00:00:14","Generic"),("192.0.2.40","00:07:AB:00:00:28",(string)null),("192.0.2.50","00:26:AB:00:00:32",(string)null)});
        PerformancePanel.ScannerProbe=(adapter,devices,_)=>
        {
            lock(probed)probed.Add(devices.Select(d=>d.Ip).ToArray());
            return Task.FromResult<IReadOnlyDictionary<string,ScannerInfo>>(new Dictionary<string,ScannerInfo>
            {
                ["192.0.2.40"]=new(){FriendlyName="[TV] Living Room",Manufacturer="Samsung Electronics",Model="UE50TEST",DeviceType="urn:schemas-upnp-org:device:MediaRenderer:1",Server="Tizen/4.0 UPnP/1.0"},
                ["192.0.2.50"]=new(){Services=["_ipp._tcp"],FriendlyName="EPSON ET-0000 Series"}
            });
        };
        PerformancePanel.ScannerGateway=_=>"192.0.2.1";
        File.Delete(Path.Combine(Settings.Dir,"network-devices.json"));performance.ResetScannerForVerification();
        try
        {
            performance.NetworkTabSelectForVerification(2);await settle();
            check(performance.ScannerRowsForVerification.Length==0&&performance.ScannerCardForVerification.Contains("Not scanned yet")&&performance.ScannerBarForVerification.Length==0&&probed.Count==0,"NET-38, NET-43 nothing is scanned or asked until Scan is clicked: "+performance.ScannerCardForVerification);
            await performance.ScanForVerification();await settle();
            var rows=performance.ScannerRowsForVerification;
            check(rows.Length==5&&rows.All(r=>r.Online)&&rows[0].Ip=="192.0.2.1"&&rows[0].Name=="router.example"&&rows[0].Mac=="02:00:00:00:00:01"&&!rows.Any(r=>r.Name=="Generic"),"NET-38, NET-43 a scan lists each device with name, IP and MAC, none Generic: "+string.Join("; ",rows.Select(r=>r.Name+" "+r.Ip+" "+r.Mac)));
            check(probed.Count==1&&probed[0].OrderBy(x=>x).SequenceEqual(new[]{"192.0.2.1","192.0.2.20","192.0.2.30","192.0.2.40","192.0.2.50"}),"NET-43 only the devices that answered the scan are asked for their names: "+string.Join(" | ",probed.Select(p=>string.Join(",",p))));
            var tv=rows.First(r=>r.Ip=="192.0.2.40");var epson=rows.First(r=>r.Ip=="192.0.2.50");var router=rows.First(r=>r.Ip=="192.0.2.1");var phone=rows.First(r=>r.Ip=="192.0.2.30");
            check(tv.Name=="[TV] Living Room"&&tv.Type=="TV"&&tv.System=="Tizen"&&tv.Description=="Samsung, UE50TEST"&&tv.Glyph==ScannerRules.Glyph("TV"),"NET-43 a UPnP TV: its name, type, system, maker from the IEEE registry and model: "+tv.Name+" | "+tv.Type+" | "+tv.System+" | "+tv.Description);
            check(epson.Name=="EPSON ET-0000 Series"&&epson.Type=="Printer"&&epson.Description=="Epson","NET-43 an mDNS printer with the brand name, not the registry's: "+epson.Type+" | "+epson.Description);
            check(router.Type=="Router"&&router.Description=="Private MAC address"&&phone.Name=="Phone"&&phone.Type=="Phone"&&phone.Description=="Private MAC address"&&rows.First(r=>r.Ip=="192.0.2.20").Type=="Printer",
                "NET-43 the gateway is the router; a private MAC with no name is named by its type and says so: "+phone.Name+" | "+phone.Description);
            string first=rows.First(r=>r.Mac.EndsWith("14")).FirstSeenText;
            await performance.ScanForVerification();await settle();
            rows=performance.ScannerRowsForVerification;
            var printer=rows.FirstOrDefault(r=>r.Mac.EndsWith("14"));var gone=rows.FirstOrDefault(r=>r.Mac.EndsWith("1E"));
            check(rows.Length==5&&printer!=null&&printer.Online&&printer.Ip=="192.0.2.21"&&printer.Name=="printer.example"&&printer.FirstSeenText==first&&rows.First(r=>r.Ip=="192.0.2.40").Type=="TV","NET-38, NET-43 a device is kept by MAC: new address, name, type and first seen kept");
            var muted=TryFindResource("Muted");var printerFore=performance.ScannerForegroundForVerification(printer);var goneFore=performance.ScannerForegroundForVerification(gone);
            check(gone!=null&&!gone.Online&&rows[^1]==gone&&gone.Dot==Brushes.Transparent&&gone.Ring==muted&&gone.NameWeight==FontWeights.Normal&&ReferenceEquals(goneFore,muted),"NET-38, NET-58 a device missing from the last scan stays listed as offline: a ring for its status and the muted text");
            check(printer.Dot==TryFindResource("NetworkAllowed")&&printer.Ring==printer.Dot&&printer.NameWeight==FontWeights.SemiBold&&printerFore!=null&&!ReferenceEquals(printerFore,muted),"NET-58 an online device has a filled green dot, a semibold name and the list's bright text, not the muted text");
            check(performance.ScannerCardForVerification.StartsWith("4 devices | 5 known · scanned"),"NET-35, NET-38 the Network Scanner widget: online devices, known devices, last scan: "+performance.ScannerCardForVerification);
            var scannerBar=performance.ScannerBarForVerification;
            check(scannerBar.SequenceEqual(new[]{("NetworkAllowed",4d),("Muted",1d)}),"NET-68 the Network Scanner widget's bar: 4 online green, 1 offline muted: "+string.Join(", ",scannerBar.Select(p=>p.Brush+" "+p.Share)));
            CaptureNetwork("7b-network-widgets-scanner");
            performance.ReloadScannerForVerification();await settle();
            rows=performance.ScannerRowsForVerification;
            check(rows.Length==5&&rows.Count(r=>r.Online)==4&&!rows.First(r=>r.Mac.EndsWith("1E")).Online&&performance.ScannerCardForVerification.StartsWith("4 devices"),"NET-58 read again from the profile without a scan (as after a restart), the devices of the last scan stay online: "+performance.ScannerCardForVerification);
            var saved=JsonDocument.Parse(File.ReadAllText(Path.Combine(Settings.Dir,"network-devices.json"))).RootElement;
            check(saved.GetProperty("Devices").GetArrayLength()==5&&saved.GetProperty("AutoScan").GetBoolean()==false&&saved.GetProperty("Devices").EnumerateArray().Any(d=>d.GetProperty("Vendor").GetString()=="Samsung"&&d.GetProperty("Model").GetString()=="UE50TEST"),"NET-38, NET-43 devices with their maker and model are kept in the profile; Auto-scan is off by default");
            check(performance.Analysis.IsVisible&&performance.NetworkTitleForVerification=="Network Scanner","NET-38 the scan shows in the open Network view on the scanner");
            CaptureNetwork("6-scanner");
        }
        finally{PerformancePanel.ScannerAdapters=realAdapters;PerformancePanel.ScanSource=realScan;PerformancePanel.ScannerProbe=realProbe;PerformancePanel.ScannerGateway=realGateway;}
    }

    // NET-11: new identities grouped, notifications only for notable ones, mute and snooze per program path.
    async Task VerifyNetworkDigest111(Action<bool,string> check)
    {
        check(NetworkDigest.BuildOrScratch(@"D:\Projects\x\target\release\tool.exe")&&NetworkDigest.BuildOrScratch(@"D:\a\obj\Debug\x.exe")&&NetworkDigest.BuildOrScratch(@"C:\Users\u\AppData\Local\Temp\setup.exe")
            &&!NetworkDigest.BuildOrScratch(@"C:\Program Files\App\app.exe")&&!NetworkDigest.BuildOrScratch(@"C:\Tools\build.exe"),"NET-11 build and scratch origins: target, obj and temp folders; not Program Files or a file named build.exe");
        var fake=new FakeNetworkService("Pathweft.Network.Verify."+Guid.NewGuid().ToString("N"));
        using var stop=new CancellationTokenSource();
        var serving=fake.Serve(stop.Token);
        using var client=new NetworkClient(fake.Name);
        performance.StopNetworkDigestForVerification();
        File.Delete(Path.Combine(Settings.Dir,"network-digest.json"));performance.ResetNetworkDigestForVerification();
        performance.UseNetworkClientForVerification(client);
        var notices=new List<string>();void Notice(string text)=>notices.Add(text);
        performance.NetworkNotice+=Notice;
        try
        {
            var now=DateTimeOffset.UtcNow;
            void App(long id,string kind,string name,string path,string publisher,double daysAgo)=>fake.Apps.Add(new{id,key=(publisher!=null?"signed:"+publisher+"|"+name:"path:"+(path??name)).ToLowerInvariant(),kind,name,path,publisher,signed=publisher!=null,
                first_seen=now.AddDays(-daysAgo).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),last_seen=now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")});
            App(1,"app","Windows PowerShell",@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe","Microsoft Windows",10);
            App(2,"app","tool.exe",@"D:\Projects\x\target\release\tool.exe",null,1);
            App(3,"app","VLC media player",@"C:\Program Files\VideoLAN\VLC\vlc.exe","VideoLAN",1);
            App(4,"service","Service: Dnscache",null,null,1);
            App(5,"system","System (SMB, kernel)",null,null,1);
            await performance.NetworkDigestCheckNowForVerification();
            var digest=performance.NetworkDigestForVerification;
            check(notices.Count==0&&digest.Length==3&&digest.All(i=>i.Reason==null),"NET-11 the first check is a baseline: new identities listed, none announced: "+string.Join("; ",digest.Select(i=>i.App.Name+" > "+i.Group)));
            check(digest.Any(i=>i.App.Id==2&&i.Group==NetworkDigest.BuildGroup)&&digest.Any(i=>i.App.Id==3&&i.Group=="VideoLAN")&&digest.Any(i=>i.App.Id==4&&i.Group==NetworkDigest.ServiceGroup)&&!digest.Any(i=>i.App.Id==1),
                "NET-11 build programs grouped, signed apps by publisher, services together; older apps not in the 7-day digest");
            App(6,"app","odd.exe",@"C:\Users\u\Downloads\odd.exe",null,0);
            App(7,"app","vlc.exe",@"C:\Program Files\VideoLAN\VLC\vlc.exe",null,0);
            await performance.NetworkDigestCheckNowForVerification();
            digest=performance.NetworkDigestForVerification;
            check(notices.Count==1&&notices[0].Contains("2 programs")&&notices[0].Contains("Nothing was blocked"),"NET-11 one notification for the notable new programs: "+string.Join(" | ",notices));
            check(digest.Any(i=>i.App.Id==6&&i.Reason!=null&&i.Reason.StartsWith("Unsigned"))&&digest.Any(i=>i.App.Id==7&&i.Reason=="Publisher changed: was VideoLAN, now unsigned"),"NET-11 notable: unsigned outside build folders, and a changed publisher at a known path");
            check(performance.ProtectBadgeForVerification==$"{digest.Length:N0} new"&&performance.ProtectBadgeTipForVerification.EndsWith(", 2 to review"),"NET-11, NET-68 the Protect widget's badge counts the new apps and its tooltip the 2 to review: "+performance.ProtectBadgeForVerification+" / "+performance.ProtectBadgeTipForVerification);
            performance.NetworkMuteForVerification(@"c:\users\u\downloads\odd.exe",true);
            performance.NetworkSnoozeForVerification(@"c:\program files\videolan\vlc\vlc.exe");
            App(8,"app","Odd tool",@"C:\Users\u\Downloads\odd.exe","Odd Corp",0);
            App(9,"app","VLC",@"C:\Program Files\VideoLAN\VLC\vlc.exe","Someone Else",0);
            App(10,"app","setup.exe",@"C:\Users\u\AppData\Local\Temp\setup.exe",null,0);
            await performance.NetworkDigestCheckNowForVerification();
            check(notices.Count==1,"NET-11 a muted path, a snoozed path and a temp-folder program raise no notification: "+string.Join(" | ",notices));
            App(11,"app","new.exe",@"C:\Tools\new.exe",null,0);
            await performance.NetworkDigestCheckNowForVerification();
            check(notices.Count==2&&notices[1].Contains("new.exe"),"NET-11 the next notable program is announced by name: "+notices.LastOrDefault());
            var saved=JsonDocument.Parse(File.ReadAllText(Path.Combine(Settings.Dir,"network-digest.json"))).RootElement;
            check(saved.GetProperty("After").GetInt64()==11&&saved.GetProperty("Muted").EnumerateArray().Any(m=>m.GetString()==@"c:\users\u\downloads\odd.exe")&&saved.GetProperty("Snoozed").EnumerateObject().Any(),"NET-11 last reviewed identity, mute and snooze kept in the profile");
            performance.NetworkMuteForVerification(@"c:\users\u\downloads\odd.exe",false);
            check(!JsonDocument.Parse(File.ReadAllText(Path.Combine(Settings.Dir,"network-digest.json"))).RootElement.GetProperty("Muted").EnumerateArray().Any(),"NET-11 unmute");
        }
        finally
        {
            performance.NetworkNotice-=Notice;
            stop.Cancel();await serving;
            performance.UseNetworkClientForVerification(NetworkClient.Shared);
        }
    }
}

internal sealed partial class PerformancePanel
{
    internal void UseNetworkClientForVerification(NetworkClient client){networkClient=client;networkRate=null;networkHistory.Clear();}
    internal void StopNetworkDigestForVerification(){AutomaticNetworkDigest=false;networkDigestTimer.Stop();networkAlertTimer.Stop();}
}

// Answers NET-07 requests with fixed data shaped like console run 3.
internal sealed class FakeNetworkService(string name)
{
    internal string Name=>name;
    internal readonly ConcurrentQueue<string> Requests=new();
    internal readonly List<object> Apps=new();
    // Answers first; null leaves the call to the fixed answers below.
    internal Func<JsonObject,object> Extra;
    // NET-77: DNS lookup spans, and apps the service knows only through their lookups (answered when asked for by id).
    internal readonly List<(long App,string Name,string Type,string Outcome,long First,long Last,long Count)> LookupSpans=new();
    internal readonly List<object> DnsOnlyApps=new();
    internal readonly ConcurrentQueue<(int Connection,string Line)> Connections=new();
    int connections;
    internal TimeSpan Delay;
    internal async Task Serve(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            // Unlimited instances, as the network service: Traffic Monitor and Protect keep a connection each (NET-57),
            // and connections closed by a cancelled request stay open on this side until their delayed answer.
            var server=new NamedPipeServerStream(name,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
            try{await server.WaitForConnectionAsync(token);}
            catch(OperationCanceledException){server.Dispose();return;}
            int connection=Interlocked.Increment(ref connections);
            _=Task.Run(async()=>
            {
                using(server)
                using(var reader=new StreamReader(server,new UTF8Encoding(false),false,1<<16,true))
                {
                    try
                    {
                        while(await reader.ReadLineAsync(token) is {} line)
                        {
                            Requests.Enqueue(line);Connections.Enqueue((connection,line));
                            if(Delay>TimeSpan.Zero)await Task.Delay(Delay,token);
                            var bytes=Encoding.UTF8.GetBytes(Answer(JsonNode.Parse(line)!.AsObject())+"\n");
                            await server.WriteAsync(bytes,token);await server.FlushAsync(token);
                        }
                    }
                    catch(Exception error)when(error is IOException or OperationCanceledException){}
                }
            });
        }
    }
    internal readonly List<(long App,string Dir,string Path)> Rules=new();
    internal bool ProtectOn=true;
    long liveHosts;
    static string Minute(DateTimeOffset t)=>new DateTimeOffset(t.UtcTicks-t.UtcTicks%TimeSpan.TicksPerMinute,TimeSpan.Zero).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    string Answer(JsonObject request)
    {
        if(Extra?.Invoke(request) is {} other)return JsonSerializer.Serialize(other);
        string op=(string)request["op"];long? app=request["app"]?.GetValue<long>();
        var now=DateTimeOffset.UtcNow;
        // NET-46: each Live Connections load (the last 2 minutes) finds more traffic to dns.google, so a refresh changes the US
        long liveGrow=op=="hosts"&&request["start"]!=null&&request["end"]!=null&&request["end"].GetValue<long>()-request["start"].GetValue<long>()==120?++liveHosts*100L:0;
        object answer=op switch
        {
            "live"=>new{v=1,ok=true,window=10,latest=Minute(now),lag_s=1,apps=new object[]{
                new{app=24,name="The curl executable",kind="app",@in=10000,@out=5000,in_per_s=1000.0,out_per_s=500.0},
                new{app=9,name="Tailscale tunnel overhead",kind="tunnel",@in=2000,@out=0,in_per_s=200.0,out_per_s=0.0}}},
            "usage"=>new{v=1,ok=true,tier="minute",apps=new object[]{
                new{app=24,name="The curl executable",kind="app",@in=20_037_999,@out=5_008_208,by_iface=new{physical=new{@in=20_037_999,@out=5_008_208}}},
                new{app=9,name="Tailscale tunnel overhead",kind="tunnel",@in=69_088,@out=21_520,by_iface=new{physical=new{@in=69_088,@out=21_520}}},
                new{app=7,name="Windows PowerShell 5.1",kind="app",@in=0,@out=0,by_iface=new{loopback=new{@in=6_000_000,@out=6_000_000}}}},
                totals=new{loopback=new{@in=6_000_000,@out=6_000_000}},gaps=Array.Empty<object>()},
            "series" when request["step"]!=null=>new{v=1,ok=true,tier="fine",step=5,app,coverage_from=Minute(now.AddHours(-2)),covered=true,
                points=Enumerable.Range(1,24).Select(i=>new object[]{new DateTimeOffset(now.UtcTicks-now.UtcTicks%(5*TimeSpan.TicksPerSecond),TimeSpan.Zero).AddSeconds(-5*i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),700L,70L}).ToArray(),
                gaps=Array.Empty<object>()},
            "series"=>new{v=1,ok=true,tier="minute",app,coverage_from=Minute(now.AddHours(-2)),
                points=Enumerable.Range(0,10).Select(i=>new object[]{Minute(now.AddMinutes(-30+i)),1000L,100L}).ToArray(),
                gaps=new[]{new[]{Minute(now.AddMinutes(-15)),Minute(now.AddMinutes(-10)),"service_stopped"}}},
            "hosts"=>new{v=1,ok=true,source="fine",app,
                hosts=app==24?new object[]{new{ip="2001:db8::da",name="speed.cloudflare.com",scope="internet",@in=20_037_999,@out=5_008_208,ports=new[]{443}}}:
                    new object[]{new{ip="2001:db8::da",name="speed.cloudflare.com",scope="internet",@in=20_037_999,@out=5_008_208,ports=new[]{443}},new{ip="192.168.1.1",name=(string)null,scope="lan",@in=1200,@out=800,ports=new[]{53}},
                        new{ip="8.8.8.8",name="dns.google",scope="internet",@in=4000+liveGrow,@out=1000,ports=new[]{443},apps=new long[]{24,7}},new{ip="1.1.1.1",name="one.one.one.one",scope="internet",@in=3000,@out=900,ports=new[]{443},apps=new long[]{24}}},
                scopes=new{internet=new{@in=20_037_999,@out=5_008_208},lan=new{@in=1200,@out=800},tailscale=new{@in=0,@out=0}},gaps=Array.Empty<object>()},
            "apps" when request["ids"]!=null=>new{v=1,ok=true,apps=Apps.Concat(DnsOnlyApps).ToArray(),truncated=false},
            "apps"=>new{v=1,ok=true,apps=Apps.ToArray(),truncated=false},
            "lookups"=>Lookups(request),
            "rows_range"=>new{v=1,ok=true,rows=Enumerable.Range(1,2).Select(i=>new{id=i,t=Minute(now.AddMinutes(-5)),app=24,ip="2001:db8::da",port=443,proto="tcp",iface="physical",@in=1000*i,@out=100*i,dns="speed.cloudflare.com",dns_match="same-pid-answer"}).ToArray(),
                truncated=true,next_after=2,retention_from=Minute(now.AddHours(-2)),complete_coverage=true,gaps=Array.Empty<object>()},
            "ports"=>new{v=1,ok=true,app,coverage_from=Minute(now.AddHours(-2)),covered=true,ports=new object[]{
                new{proto="tcp",port=443,@in=20_000_000,@out=5_000_000},new{proto="udp",port=53,@in=1200,@out=800},new{proto="tcp",port=51234,@in=900,@out=100}}},
            "app_hosts"=>new{v=1,ok=true,coverage_from=Minute(now.AddHours(-2)),covered=true,apps=new object[]{new{app=24,hosts=3,top="speed.cloudflare.com",top_ip="1.1.1.1",top_in=20_037_999,top_out=5_008_208}}},
            // NET-50: the Traffic column's chart: app 24 in two half hours of the last 24 hours.
            "app_series"=>new{v=1,ok=true,step=1800,covered=true,coverage_from=Minute(now.AddHours(-2)),apps=new object[]{new{app=24,points=new object[]{
                new long[]{request["start"].GetValue<long>()+1800*40,15_000_000,4_000_000},new long[]{request["start"].GetValue<long>()+1800*46,5_037_999,1_008_208}}}}},
            "health"=>new{v=1,ok=true,runtime=new{session=new{running=true,callbacks=123456L,callback_max_us=850L,delivery_lag_max_ms=40L,losses=new{events=0L,realtime_buffers=0L,log_buffers=0L}},pending_rows=12L,
                writer=new{last_write=Minute(now),rows_written=4321L,new_apps=3L,errors=0L,last_error=(string)null}},
                store=new{used_bytes=52_428_800L,file_bytes=60_817_408L,bytes_per_day_estimate=3_500_000L,apps=(long)Apps.Count,hosts=812L,names=640L,
                    tiers=new{fine=new{from=Minute(now.AddDays(-14)),to=Minute(now)},minute=new{from=Minute(now.AddHours(-48)),to=Minute(now)},hour=new{from=Minute(now.AddDays(-90)),to=Minute(now)},day=new{from="2026-01-01",to="2026-12-07"},month=new{from="2026-01",to="2026-12"},day_hosts=new{from=(string)null,to=(string)null}}},
                retention=new{fine_days=14,minute_hours=48,hour_days=90,day_days=730,top_hosts_days=90,top_hosts_per_app=20,size_cap_mb=1024}},
            "protect_list"=>ListRules(),
            "protect_enable"=>Enable((bool)request["on"]),
            "protect_set"=>Set(app??0,(string)request["dir"],(bool)request["block"],request["allow"] is {} allowNode&&(bool)allowNode),
            "protect_migrate_stage"=>Stage(request),
            "protect_migrate_start"=>Migrate(true),
            "protect_migrate_undo"=>Migrate(false),
            "protect_migrate_status"=>Status(),
            "protect_migrate_backup"=>Backup?.Invoke()??new{v=1,ok=false,error="no backup"},
            "protect_migrate_repair"=>Repair(request),
            "protect_folder"=>Folder((string)request["path"],(string)request["dir"],(bool)request["block"]),
            "protect_rule_remove"=>new{v=1,ok=true,rule=(string)request["rule"],removed=true},
            _=>new{v=1,ok=false,error="unknown op "+op}
        };
        return JsonSerializer.Serialize(answer);
    }
    object Lookups(JsonObject request)
    {
        long start=request["start"].GetValue<long>(),end=request["end"].GetValue<long>();long? app=request["app"]?.GetValue<long>();
        var names=request["names"]?.AsArray().Select(n=>(string)n).ToHashSet(StringComparer.OrdinalIgnoreCase);
        (long App,string Name,string Type,string Outcome,long First,long Last,long Count)[] spans;
        lock(LookupSpans)spans=LookupSpans.Where(s=>s.Last>=start&&s.First<end&&(app==null||s.App==app)&&(names==null||names.Contains(s.Name))).ToArray();
        if(request["detail"] is {} detail&&(bool)detail)
            return new{v=1,ok=true,spans=spans.OrderByDescending(s=>s.Last).Select(s=>new{app=s.App,name=s.Name,type=s.Type,outcome=s.Outcome,first=s.First,last=s.Last,count=s.Count}).ToArray(),truncated=false};
        return new{v=1,ok=true,truncated=false,gaps=Array.Empty<object>(),lookups=spans.GroupBy(s=>(s.App,s.Name,s.Type)).Select(g=>new{app=g.Key.App,name=g.Key.Name,type=g.Key.Type,
            count=g.Sum(s=>s.Count),failed=g.Where(s=>s.Outcome is "nxdomain" or "refused" or "timeout" or "failed").Sum(s=>s.Count),
            first=g.Min(s=>s.First),last=g.Max(s=>s.Last),outcome=g.MaxBy(s=>s.Last).Outcome}).OrderByDescending(r=>r.count).ThenBy(r=>r.name,StringComparer.Ordinal).ToArray()};
    }
    object ListRules()
    {
        lock(Rules)
        {
            var extra=(Migrated?StagedCreates.Select((c,i)=>new{rule=$"Pathweft Protect m{Stamp}-{i+1} {c.Dir}",path=c.Path,dir=c.Dir,action=c.Action,profiles=c.Profiles,origin=$"migration:{Stamp}"}):[])
                .Concat(Folders.Select(f=>new{rule=@"Pathweft Protect f1 1 out",path=f.Path+@"\a.exe",dir="out",action="block",profiles=7,origin="folder:1"}))
                .Concat(Allows.Select(a=>new{rule=$"Pathweft Protect a{a.App} {a.Dir}",path=a.Path,dir=a.Dir,action="allow",profiles=7,origin=$"allow:{a.App}"})).ToArray();
            return new{v=1,ok=true,on=ProtectOn,rules=Rules.Select(r=>new{app=r.App,dir=r.Dir,path=r.Path,rule=$"Pathweft Protect {r.App} {r.Dir}",present=true}).ToArray(),extra,
                folders=Folders.Select((f,i)=>new{id=i+1,path=f.Path,dir=f.Dir,rules=1}).ToArray()};
        }
    }
    // NET-23, NET-24 in the fake: the staged plan, a migration that finishes at once, folders.
    internal readonly List<string> StagedRemoves=new();
    internal readonly List<(string Path,string Dir,string Action,int Profiles)> StagedCreates=new();
    internal readonly List<(string Path,string Dir)> Folders=new();
    internal bool Migrated;internal long Stamp=1700;string lastJob;
    // NET-61: the move's backup as protect_migrate_backup answers it, and the rules repairs added.
    internal Func<object> Backup;
    internal readonly List<(string Path,string Dir,string Action,int Profiles)> Repaired=new();
    object Repair(JsonObject request)
    {
        lock(Rules)
        {
            foreach(var c in request["creates"]!.AsArray())Repaired.Add(((string)c["path"],(string)c["dir"],(string)c["action"],c["profiles"].GetValue<int>()));
            lastJob="repair";return new{v=1,ok=true,started=true,mode="repair",stamp=Stamp};
        }
    }
    object Stage(JsonObject request)
    {
        lock(Rules)
        {
            if(request["reset"]?.GetValue<bool>()==true){StagedRemoves.Clear();StagedCreates.Clear();}
            foreach(var c in request["creates"]?.AsArray()??new JsonArray())StagedCreates.Add(((string)c["path"],(string)c["dir"],(string)c["action"],c["profiles"].GetValue<int>()));
            foreach(var n in request["removes"]?.AsArray()??new JsonArray())StagedRemoves.Add((string)n);
            return new{v=1,ok=true,creates=StagedCreates.Count,removes=StagedRemoves.Count};
        }
    }
    object Migrate(bool apply){lock(Rules){Migrated=apply;lastJob=apply?"apply":"undo";Repaired.Clear();return new{v=1,ok=true,started=true,mode=lastJob,stamp=Stamp};}}
    object Status()
    {
        lock(Rules)
        {
            object job=lastJob switch
            {
                "apply"=>new{mode="apply",stamp=Stamp,state="done",result=new{ok=true,removed=StagedRemoves.Count,remaining=0,created=StagedCreates.Select(c=>new{path=c.Path}).ToArray()}},
                "undo"=>new{mode="undo",stamp=Stamp,state="done",result=new{ok=true,restored=StagedRemoves.Count,removed=StagedCreates.Count}},
                "repair"=>new{mode="repair",stamp=Stamp,state="done",result=new{ok=true,created=Repaired.Select(c=>new{path=c.Path}).ToArray()}},
                _=>new{state="idle"}
            };
            object[] migrations=lastJob==null?[]:[new{stamp=Stamp,removed=StagedRemoves.Count,created=StagedCreates.Count,undone=!Migrated,undo_available=Migrated}];
            if(lastJob=="repair")migrations=[new{stamp=Stamp,removed=StagedRemoves.Count,created=StagedCreates.Count+Repaired.Count,undone=false,undo_available=true}];
            return new{v=1,ok=true,job,staged=new{creates=StagedCreates.Count,removes=StagedRemoves.Count},migrations};
        }
    }
    object Folder(string path,string dir,bool block)
    {
        lock(Rules)
        {
            Folders.RemoveAll(f=>f.Path==path);
            if(block)Folders.Add((path,dir));
            return block?new{v=1,ok=true,folder=1L,path,dir,blocked=true,syncing=true,removed=0}:new{v=1,ok=true,folder=1L,path,dir=(string)null,blocked=false,syncing=false,removed=1};
        }
    }
    object Enable(bool on){lock(Rules){ProtectOn=on;return new{v=1,ok=true,on,rules=Rules.Count,failures=Array.Empty<object>()};}}
    // NET-76: Pathweft's allow rules, as the service keeps them (origin allow:<app>); a block replaces one.
    internal readonly List<(long App,string Dir,string Path)> Allows=new();
    object Set(long app,string dir,bool block,bool allow)
    {
        lock(Rules)
        {
            if(app==31)return new{v=1,ok=false,error=$"netsh could not add the firewall rule Pathweft Protect {app} {dir} (exit 1)"};
            if(block&&allow)return new{v=1,ok=false,error="block and allow cannot both be true"};
            string path=app==24?@"C:\Windows\System32\curl.exe":@"C:\x.exe";
            Rules.RemoveAll(r=>r.App==app&&r.Dir==dir);
            if(block)Allows.RemoveAll(a=>a.App==app&&a.Dir==dir);
            if(block)Rules.Add((app,dir,path));
            if(allow&&!Allows.Any(a=>a.App==app&&a.Dir==dir))Allows.Add((app,dir,path));
            return new{v=1,ok=true,app,dir,rule=$"Pathweft Protect {app} {dir}",blocked=block,allowed=allow};
        }
    }
}
#endif
