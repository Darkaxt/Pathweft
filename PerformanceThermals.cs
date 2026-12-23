using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer;

// THERM-10: the Performance strip's Thermals widget, shown while the hardware service answers (no empty placeholder):
// the CPU temperature, the GPU temperature in its subtitle and the last minute's CPU temperature line. It opens the
// Thermals page (ThermalsView with the spike table and the stability events). The CPU and GPU cards show their
// temperature in their subtitles.
internal sealed partial class PerformancePanel
{
    internal const int Thermals=6;
    readonly TextBlock thermalsValue=new(){Text="—",FontSize=20,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(5,0,0,0)};
    readonly TextBlock thermalsSubtitle=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock thermalsHeading=new(){Text="Thermals",FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    readonly PerformanceGraph thermalsGraph=new(){Height=18,Margin=new(0,5,0,0),Window=PerformanceGraph.CardWindow};
    readonly Queue<(DateTimeOffset Time,double? Value)> thermalsLine=new();
    readonly DispatcherTimer thermalsTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    Button thermalsCard;
    Grid thermalsPage;
    ThermalsView thermalsView;
    CoolingView coolingView;
    ComponentsView componentsView;
    Button[] thermalsTabs;
    int thermalsTab;
    bool coolerKnown,coolerRefused;
    StabilityWatcher thermalsStability;
    HardwareSnapshot thermalsSnapshot;
    bool thermalsBusy,thermalsLineLoaded;
#if DEBUG
    internal bool ThermalsCardShownForVerification=>cards.Children.Contains(thermalsCard);
    internal string ThermalsCardForVerification=>thermalsValue.Text+" | "+thermalsSubtitle.Text;
    internal int ThermalsLinePointsForVerification=>thermalsLine.Count;
    internal ThermalsView ThermalsViewForVerification=>thermalsView;
    /// Waits for a poll the timer or the page's first showing already started, then polls until the card has a reading (three tries).
    internal async Task ThermalsPollForVerification()
    {
        for(int i=0;i<3;i++)
        {
            while(thermalsBusy)await Task.Delay(50);
            await PollThermals();
            if(thermalsSnapshot!=null)return;
        }
    }
    internal string CpuSubtitleForVerification=>subtitles[Cpu].Text;
    internal string GpuSubtitleForVerification=>subtitles[Gpu].Text;
    internal CoolingView CoolingViewForVerification=>coolingView;
    internal FrameworkElement ThermalsHeadingForVerification=>thermalsPage?.Children[0] as FrameworkElement;
    internal FrameworkElement ThermalsTabForVerificationElement=>thermalsTabs?[0];
    internal ComponentsView ComponentsViewForVerification=>componentsView;
    internal void ThermalsTabForVerification(int index)=>ShowThermalsTab(index);
    internal int ThermalsTabShownForVerification=>thermalsTab;
    internal bool CoolingTabShownForVerification=>thermalsTabs?[3].Visibility==Visibility.Visible;
    internal bool CoolerRefusedForVerification=>coolerRefused;
    internal void ResetCoolingProbeForVerification(){coolerKnown=false;coolerRefused=false;}
    internal Task CheckCoolingForVerification(bool force=false)=>CheckCooling(force);
    internal string ThermalsTabLabelForVerification(int index)=>((TextBlock)((StackPanel)thermalsTabs[index].Content).Children[1]).Text;
#endif

    void BuildThermals()
    {
        var header=new Grid{MinHeight=27};header.RowDefinitions.Add(new(){Height=GridLength.Auto});header.RowDefinitions.Add(new(){Height=GridLength.Auto});header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        thermalsHeading.SetResourceReference(TextBlock.ForegroundProperty,"Muted");thermalsSubtitle.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        header.Children.Add(thermalsHeading);Grid.SetColumn(thermalsValue,1);header.Children.Add(thermalsValue);
        var body=new StackPanel();body.Children.Add(header);body.Children.Add(thermalsSubtitle);body.Children.Add(thermalsGraph);
        thermalsCard=new Button{Content=body,Padding=new Thickness(12,9,14,9),Margin=new Thickness(10,0,0,0),Focusable=true,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        thermalsCard.SetResourceReference(StyleProperty,"PerformanceCard");AutomationProperties.SetName(thermalsCard,"Thermals details");
        thermalsCard.Click+=(_,_)=>Select(Thermals);
        thermalsTimer.Tick+=async(_,_)=>await PollThermals();
        IsVisibleChanged+=(_,_)=>{if(Showing){thermalsTimer.Start();_ = PollThermals();}else thermalsTimer.Stop();};
        SizeChanged+=(_,_)=>
        {
            bool compact=ActualWidth<900,tight=ActualWidth<600;
            var head=(Grid)thermalsValue.Parent;head.MinHeight=compact?42:27;
            Grid.SetRow(thermalsValue,compact?1:0);Grid.SetColumn(thermalsValue,compact?0:1);Grid.SetColumnSpan(thermalsValue,compact?2:1);
            thermalsValue.FontSize=tight?11:compact?16:20;thermalsValue.Margin=new Thickness(compact?0:5,0,0,0);
            thermalsSubtitle.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            thermalsCard.Padding=tight?new Thickness(6,9,6,9):new Thickness(12,9,14,9);thermalsCard.Margin=new Thickness(tight?4:10,0,0,0);
        };
    }

    async Task PollThermals()
    {
        if(disposed||thermalsBusy||!Showing)return;
        thermalsBusy=true;
        try
        {
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            HardwareSnapshot now;
            try{now=await HardwareClient.SnapshotAsync(cancel.Token);}
            catch(Exception error)when(error is InvalidOperationException or OperationCanceledException){now=null;}
            if(disposed)return;
            if(now!=null&&!thermalsLineLoaded)
            {
                thermalsLineLoaded=true;var to=DateTimeOffset.UtcNow;
                try
                {
                    if(await HardwareClient.HistoryAsync("cpu_temp",to-PerformanceGraph.CardWindow,to,cancel.Token) is {} series)
                        foreach(var (t,avg,_) in series.Points)thermalsLine.Enqueue((DateTimeOffset.FromUnixTimeMilliseconds(t),avg));
                }
                catch(Exception error)when(error is InvalidOperationException or OperationCanceledException){}
            }
            ShowThermalsCard(now);
        }
        finally{thermalsBusy=false;}
    }

    void ShowThermalsCard(HardwareSnapshot now)
    {
        thermalsSnapshot=now;
        bool shown=now!=null;
        if(shown!=cards.Children.Contains(thermalsCard))
        {
            if(shown){int battery=cards.Children.IndexOf(batteryCard);cards.Children.Insert(battery<0?cards.Children.Count:battery,thermalsCard);}else{cards.Children.Remove(thermalsCard);thermalsLine.Clear();thermalsLineLoaded=false;coolerRefused=false;if(selected==Thermals)Select(-1);}
            cards.Columns=cards.Children.Count;
        }
        if(!shown){Refresh();return;}
        var r=now.Reading;var settings=ThermalsSettings.Read();
        // THERM-27: the CPU and the GPU side by side (the owner: several fans, so no single fan speed here); the colour
        // follows the part closer to its limits.
        thermalsValue.Text=now.Stale?"--°C":r.CpuTemp==null?ThermalsMetrics.Temp(r.GpuTemp):ThermalsMetrics.Temp(r.CpuTemp)+" · "+ThermalsMetrics.Temp(r.GpuTemp);
        // PC-17: name PawnIO only when the service says it is the reason.
        thermalsSubtitle.Text=now.Stale?"Reading is stale":r.CpuTemp==null?(now.CpuTempNeedsPawnIo==true?"GPU · CPU needs PawnIO":"GPU · CPU unavailable"):"CPU · GPU";
        int level=now.Stale?0:Math.Max(r.CpuTemp is {} c?(c>=settings.CpuHot?2:c>=settings.CpuWarn?1:0):0,r.GpuTemp is {} g?(g>=settings.GpuHot?2:g>=settings.GpuWarn?1:0):0);
        thermalsValue.SetResourceReference(TextBlock.ForegroundProperty,level==2?"RiskHigh":level==1?"TransferWarn":"Palette.E8EEF6");
        var at=now.Time??DateTimeOffset.UtcNow;
        if(thermalsLine.Count==0||thermalsLine.Last().Time<at)thermalsLine.Enqueue((at,now.Stale?null:r.CpuTemp));
        while(thermalsLine.Count>0&&at-thermalsLine.Peek().Time>PerformanceGraph.CardWindow)thermalsLine.Dequeue();
        thermalsGraph.Set(thermalsLine.ToArray(),110);
        // PC-20: stability events tell none, not readable and only a part apart, on the Performance card too.
        var stabilityState=thermalsView?.StabilityState??StabilityStatus.Loading;
        string stabilitySuffix=stabilityState==StabilityStatus.Unreadable?" · Stability events: not readable":stabilityState==StabilityStatus.Partial?" · Stability events: only a part":"";
        thermalsCard.ToolTip=$"Thermals · CPU {ThermalsMetrics.Temp(r.CpuTemp)} · GPU {ThermalsMetrics.Temp(r.GpuTemp)}"+(now.MaxCpu is {} max?$" · Max CPU {ThermalsMetrics.Temp(max)}":"")+stabilitySuffix;
        if(thermalsTabs!=null&&thermalsView!=null)
        {
            int fresh=thermalsView.NewStabilityEvents;
            ((TextBlock)((StackPanel)thermalsTabs[2].Content).Children[1]).Text=stabilityState switch
            {
                StabilityStatus.Unreadable=>"Stability events · not readable",
                StabilityStatus.Partial=>fresh>0?$"Stability events · {fresh} new (only a part)":"Stability events · only a part",
                _=>fresh>0?$"Stability events · {fresh} new":"Stability events",
            };
            if(!coolerKnown&&!coolerRefused&&selected==Thermals)_ = CheckCooling();
        }
        Refresh();
    }

    // The CPU and GPU cards' subtitles gain the temperature while the hardware service answers.
    void ThermalsSubtitles()
    {
        if(thermalsSnapshot is not {Stale:false} now)return;
        if(now.Reading.CpuTemp is {} cpu)subtitles[Cpu].Text=ThermalsMetrics.Temp(cpu)+" · "+subtitles[Cpu].Text;
        if(now.Reading.GpuTemp is {} gpu)subtitles[Gpu].Text=ThermalsMetrics.Temp(gpu)+" · "+subtitles[Gpu].Text;
    }

    void ShowThermals()
    {
        if(thermalsPage==null)
        {
            thermalsStability=new StabilityWatcher();
            var watcher=thermalsStability;_ = Task.Run(()=>watcher.Start(TimeSpan.FromDays(7)));
            thermalsPage=new Grid();foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star)})thermalsPage.RowDefinitions.Add(new(){Height=height});
            // THERM-19, THERM-23: the System analysis heading (below the caption buttons, where Back to files is,
            // issue 112), then the internal tabs in the middle of their own row, as Graph, Events and App on the CPU page.
            var heading=new DockPanel();
            var titles=new StackPanel();var category=new TextBlock{Text="System analysis",FontSize=11};category.SetResourceReference(TextBlock.ForegroundProperty,"Muted");titles.Children.Add(category);
            var title=new TextBlock{Text="Thermals",FontSize=18};title.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");titles.Children.Add(title);heading.Children.Add(titles);
            thermalsPage.Children.Add(heading);
            var bar=new Grid{Margin=new(0,10,0,6)};
            foreach(var width in new[]{new GridLength(1,GridUnitType.Star),GridLength.Auto,new GridLength(1,GridUnitType.Star)})bar.ColumnDefinitions.Add(new(){Width=width});
            (string Glyph,string Label)[] tabs=[(ThermalsView.TemperatureGlyph,"Temperatures"),("\uE950","Components"),("\uE7BA","Stability events"),("\uEC4A","Cooling")];
            thermalsTabs=tabs.Select((t,i)=>{var b=NetworkSegment(new Button(),t.Glyph,t.Label,"Thermals: "+t.Label);b.Click+=(_,_)=>ShowThermalsTab(i);return b;}).ToArray();
            thermalsTabs[3].Visibility=Visibility.Collapsed;
            var pill=NetworkPill(thermalsTabs);Grid.SetColumn(pill,1);bar.Children.Add(pill);
            Grid.SetRow(bar,1);thermalsPage.Children.Add(bar);
            thermalsView=new ThermalsView(true,thermalsStability);Grid.SetRow(thermalsView,2);thermalsPage.Children.Add(thermalsView);
            componentsView=new ComponentsView{Visibility=Visibility.Collapsed};Grid.SetRow(componentsView,2);thermalsPage.Children.Add(componentsView);
            coolingView=new CoolingView{Visibility=Visibility.Collapsed};Grid.SetRow(coolingView,2);thermalsPage.Children.Add(coolingView);
            ShowThermalsTab(0);
            _ = CheckCooling();
        }
        details.Child=thermalsPage;
    }

    /// The Cooling tab shows once the hardware service answers cooler_status (a service from before TH2 does not).
    /// PC-21: only "unknown op" (older service) suppresses probing until the service disconnects/restarts or Refresh.
    async Task CheckCooling(bool force=false)
    {
        if(force)coolerRefused=false;
        if(coolerKnown||coolerRefused||thermalsTabs==null)return;
        try
        {
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if(await CoolerClient.StatusAsync(cancel.Token)!=null){coolerKnown=true;thermalsTabs[3].Visibility=Visibility.Visible;}
        }
        catch(InvalidOperationException error)when(error.InnerException==null&&string.Equals(error.Message,"unknown op",StringComparison.OrdinalIgnoreCase)){coolerRefused=true;}
        catch(Exception error)when(error is InvalidOperationException or OperationCanceledException){}
    }

    void ShowThermalsTab(int index)
    {
        if(index>=3&&thermalsTabs[index].Visibility!=Visibility.Visible)index=0;
        thermalsTab=index;
        for(int i=0;i<thermalsTabs.Length;i++)thermalsTabs[i].Tag=i==index?"on":null;
        thermalsView.Visibility=index is 0 or 2?Visibility.Visible:Visibility.Collapsed;
        if(index is 0 or 2)thermalsView.ShowTab(index==0?0:1);
        componentsView.Visibility=index==1?Visibility.Visible:Visibility.Collapsed;
        coolingView.Visibility=index==3?Visibility.Visible:Visibility.Collapsed;
    }

    void DisposeThermals(){thermalsTimer.Stop();thermalsStability?.Dispose();}
}
