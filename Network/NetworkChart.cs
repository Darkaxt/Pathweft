using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-28: GlassWire's half-ring gauge: the download share from the left in the accent colour,
// the upload share after it in the second transfer colour, on a muted track.
internal sealed class NetworkGauge : FrameworkElement
{
    internal long Down{get;private set;}
    internal long Up{get;private set;}
    internal void Set(long down,long up){if(Down==down&&Up==up)return;Down=down;Up=up;InvalidateVisual();}
    protected override void OnRender(DrawingContext drawing)
    {
        double width=ActualWidth,height=ActualHeight;if(width<=0||height<=0)return;
        double thickness=Math.Clamp(height*0.14,3,6);
        double radius=Math.Min(width/2-thickness/2-1,height-thickness-2);if(radius<=2)return;
        var centre=new Point(width/2,height-thickness/2-1);
        Point At(double fraction)=>new(centre.X-radius*Math.Cos(Math.PI*fraction),centre.Y-radius*Math.Sin(Math.PI*fraction));
        void Arc(double from,double to,Brush brush)
        {
            if(to-from<0.0005)return;
            var geometry=new StreamGeometry();
            using(var context=geometry.Open()){context.BeginFigure(At(from),false,false);context.ArcTo(At(to),new Size(radius,radius),0,false,SweepDirection.Clockwise,true,false);}
            geometry.Freeze();drawing.DrawGeometry(null,new Pen(brush,thickness),geometry);
        }
        Arc(0,1,TryFindResource("Palette.12FFFFFF") as Brush??Brushes.Gray);
        double total=(double)Down+Up;if(total<=0)return;
        double split=Down/total;
        Arc(0,split,TryFindResource("Accent") as Brush??Brushes.DodgerBlue);
        Arc(split,1,TryFindResource("TransferWarn") as Brush??Brushes.HotPink);
    }
}

// NET-15, NET-36: GlassWire's traffic graph in Pathweft's palette: download and upload per bucket as
// overlaid areas, download in the accent colour over upload in the second transfer colour, drawn as
// smooth curves through the bucket centres (NET-54, Curve). A bucket with no rows is zero
// traffic, except inside a recorded gap, where it is unknown and drawn blank. First-activity pins sit
// on the curve, those of finished downloads in the download colour (NET-100); a click opens the pin's card (NET-53). The navigator (OverviewOnly) shows the whole range with the shown window between two
// handles; dragging on either narrows the window, double-click or Escape returns to the whole range.
internal sealed class NetworkChart : FrameworkElement
{
    internal readonly record struct Bucket(DateTimeOffset Start,double? In,double? Out);
    internal readonly record struct Pin(DateTimeOffset Time,string Name,string Path=null,string Publisher=null,bool Signed=false,string Title=null,string Text=null,bool Download=false);
    Bucket[] buckets=[];string tier="minute";Pin[] pins=[];
    double a,b,shownTop=-1;double? hover;Point? pressed;bool overviewDrag,moving,overviewOnly;double grab,dragFrom,dragTo;string coverage;
    readonly List<(Rect Bounds,Pin[] Items)> groups=[];
    internal double Ceiling;
    // The other chart of the pair (graph and navigator) follows this one's window.
    internal NetworkChart Linked;
    internal event Action<DateTimeOffset,DateTimeOffset> RangeSelected;
    internal event Action RangeCleared;
    // The graph's top in bytes per bucket, for the scale button.
    internal event Action<double> TopShown;
    // NET-53: a click on a pin (or a group of pins) opens its card.
    internal event Action<Pin[],Rect> PinsClicked;
    // NET-94: a click beside the pins, without a drag: the slice, its end and the place. While the graph is zoomed it waits
    // for the double-click that shows the whole range again.
    internal event Action<Bucket,DateTimeOffset,Point> MomentClicked;
    System.Windows.Threading.DispatcherTimer momentWait;
    void Moment(Point at)
    {
        momentWait?.Stop();int index=Math.Clamp((int)Math.Floor(F(at.X)),0,buckets.Length-1);var bucket=buckets[index];var end=bucket.Start+Width(index);
        if(!Zoomed){MomentClicked?.Invoke(bucket,end,at);return;}
        momentWait=new(){Interval=TimeSpan.FromMilliseconds(GetDoubleClickTime())};
        momentWait.Tick+=(_,_)=>{momentWait.Stop();MomentClicked?.Invoke(bucket,end,at);};momentWait.Start();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern uint GetDoubleClickTime();
    internal void ClickMomentForVerification(int index)=>Moment(new Point(X(index+0.5),Head+20));
    // NET-73: the hovered slice (index, start, end), or -1 when the pointer leaves; the panel answers with SetHoverApps.
    internal readonly record struct HoverApp(string Name,ImageSource Icon,long In,long Out);
    internal event Action<int,DateTimeOffset,DateTimeOffset> BucketHovered;
    int hoverIndex=-1;HoverApp[] hoverApps;
    internal void SetHoverApps(int index,HoverApp[] apps){if(index!=hoverIndex)return;hoverApps=apps;InvalidateVisual();}
    internal HoverApp[] HoverAppsForVerification=>hoverApps;
    internal void HoverForVerification(int index){hover=index+0.5;Hovered(index);InvalidateVisual();}
    internal void LeaveForVerification(){hover=null;Hovered(-1);InvalidateVisual();}
    void Hovered(int index)
    {
        if(index==hoverIndex)return;
        hoverIndex=index;hoverApps=null;
        if(index<0||index>=buckets.Length)BucketHovered?.Invoke(-1,default,default);
        else BucketHovered?.Invoke(index,buckets[index].Start,buckets[index].Start+Width(index));
    }
    internal Bucket[] Points=>buckets;
    internal bool Zoomed=>buckets.Length>0&&(a>0.001||b<buckets.Length-0.001);
    internal Pin[] Pins=>pins;
    internal int PinGroupsForVerification=>groups.Count;
    internal (Rect Bounds,Pin[] Items)[] PinPlacesForVerification=>groups.ToArray();
    internal void ClickPinForVerification(int index){var g=groups[index];pinPress=true;PinRelease(new Point(g.Bounds.X+g.Bounds.Width/2,g.Bounds.Y+g.Bounds.Height/2));}
    internal void PressPinForVerification()=>pinPress=true;
    // A pin's card opens when the button is released over the pin, as the analysis graph's markers (NET-53, S206).
    bool pinPress;
    bool PinRelease(Point p)
    {
        if(!pinPress)return false;
        pinPress=false;var hit=groups.FirstOrDefault(g=>g.Bounds.Contains(p));
        if(hit.Items!=null)PinsClicked?.Invoke(hit.Items,hit.Bounds);
        return true;
    }
    internal bool OverviewOnly
    {
        get=>overviewOnly;
        init
        {
            overviewOnly=value;if(!value)return;
            Cursor=Cursors.SizeWE;
            AutomationProperties.SetName(this,"Network traffic navigator: the whole range with the shown window between two handles. Drag to choose a window; double-click for the whole range.");
        }
    }
    internal string CoverageText{get=>coverage;set{coverage=value;ToolTip=value;}}
    internal NetworkChart()
    {
        Focusable=true;ClipToBounds=true;Cursor=Cursors.Cross;
        AutomationProperties.SetName(this,"Network traffic graph: download and upload per time bucket, overlaid. Drag to zoom; double-click for the whole range.");
    }
    internal void Set(Bucket[] values,string unit,bool keepView=false)
    {
        bool keep=keepView&&Zoomed&&values.Length==buckets.Length;
        buckets=values;tier=unit;hover=null;hoverIndex=-1;hoverApps=null;
        if(!keep){a=0;b=values.Length;}
        InvalidateVisual();
    }
    internal void SetPins(Pin[] values){pins=values;InvalidateVisual();}
    // Shows a window chosen on the linked chart, without raising events.
    internal void View(double from,double to){a=Math.Clamp(from,0,buckets.Length);b=Math.Clamp(to,a,buckets.Length);InvalidateVisual();}
    const double Head=26,Axis=18,Labels=16;
    Rect Plot=>overviewOnly?Rect.Empty:new(0,Head,Math.Max(0,ActualWidth),Math.Max(0,ActualHeight-Head-Axis));
    Rect Overview=>overviewOnly?new(0,0,Math.Max(0,ActualWidth),Math.Max(0,ActualHeight-Labels)):Rect.Empty;
    double Span=>Math.Max(1e-6,b-a);
    double X(double f)=>(f-a)/Span*Plot.Width;
    double F(double x)=>a+Math.Clamp(x/Math.Max(1,Plot.Width),0,1)*Span;
    double NavX(double f)=>buckets.Length==0?0:f/buckets.Length*Overview.Width;
    double NavF(double x)=>Math.Clamp(x/Math.Max(1,Overview.Width),0,1)*buckets.Length;
    TimeSpan Width(int i)=>i+1<buckets.Length?buckets[i+1].Start-buckets[i].Start:i>0?buckets[i].Start-buckets[i-1].Start:TimeSpan.FromMinutes(1);
    internal DateTimeOffset TimeOf(double f)
    {
        if(buckets.Length==0)return default;
        int i=Math.Clamp((int)Math.Floor(f),0,buckets.Length-1);
        return buckets[i].Start+TimeSpan.FromTicks((long)(Width(i).Ticks*Math.Clamp(f-i,0,1)));
    }
    double IndexOf(DateTimeOffset t)
    {
        int lo=0,hi=buckets.Length-1;
        while(lo<hi){int mid=(lo+hi+1)/2;if(buckets[mid].Start<=t)lo=mid;else hi=mid-1;}
        return lo+Math.Clamp((t-buckets[lo].Start).TotalSeconds/Math.Max(1,Width(lo).TotalSeconds),0,1);
    }

    internal static Bucket[] Buckets(JsonElement series,string tier,DateTimeOffset start,DateTimeOffset end,NetworkGap[] gaps,int step=5)
    {
        var known=new Dictionary<DateTimeOffset,(long In,long Out)>();
        if(series.TryGetProperty("points",out var points)&&points.ValueKind==JsonValueKind.Array)
            foreach(var p in points.EnumerateArray())
                if(p.GetArrayLength()>=3&&Key(p[0].GetString(),tier) is {} at){
                    // Finer rows of a filtered graph add up in their day.
                    var slot=Floor(at,tier,step);var was=known.GetValueOrDefault(slot);known[slot]=(was.In+p[1].GetInt64(),was.Out+p[2].GetInt64());
                }
        var list=new List<Bucket>();
        for(var at=Floor(start,tier,step);at<end&&list.Count<2000;at=Next(at,tier,step))
        {
            var next=Next(at,tier,step);
            if(known.TryGetValue(at,out var v))list.Add(new(at,v.In,v.Out));
            else if(gaps.Any(g=>g.Start<next&&g.End>at))list.Add(new(at,null,null));
            else list.Add(new(at,0,0));
        }
        return list.ToArray();
    }
    internal static DateTimeOffset? Key(string text,string tier)
    {
        if(text==null)return null;
        if(tier is "minute" or "hour" or "fine")return DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var t)?t.ToUniversalTime():null;
        // Day and month keys are local calendar days (the service's local-day tiers).
        var format=tier=="day"?"yyyy-MM-dd":"yyyy-MM";
        return DateTime.TryParseExact(text,format,CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?new DateTimeOffset(DateTime.SpecifyKind(d,DateTimeKind.Local)).ToUniversalTime():DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var hour)?hour.ToUniversalTime():null;
    }
    static DateTimeOffset Floor(DateTimeOffset t,string tier,int step)
    {
        var u=t.ToUniversalTime();
        switch(tier)
        {
            case "fine":long ticks=TimeSpan.TicksPerSecond*step;return new DateTimeOffset(u.Ticks-u.Ticks%ticks,TimeSpan.Zero);
            case "minute":return new DateTimeOffset(u.Ticks-u.Ticks%TimeSpan.TicksPerMinute,TimeSpan.Zero);
            case "hour":return new DateTimeOffset(u.Ticks-u.Ticks%TimeSpan.TicksPerHour,TimeSpan.Zero);
            case "day":return new DateTimeOffset(DateTime.SpecifyKind(t.LocalDateTime.Date,DateTimeKind.Local)).ToUniversalTime();
            default:var l=t.LocalDateTime;return new DateTimeOffset(DateTime.SpecifyKind(new DateTime(l.Year,l.Month,1),DateTimeKind.Local)).ToUniversalTime();
        }
    }
    static DateTimeOffset Next(DateTimeOffset t,string tier,int step)=>tier switch
    {
        "fine"=>t.AddSeconds(step),
        "minute"=>t.AddMinutes(1),
        "hour"=>t.AddHours(1),
        "day"=>new DateTimeOffset(DateTime.SpecifyKind(t.LocalDateTime.Date.AddDays(1),DateTimeKind.Local)).ToUniversalTime(),
        _=>new DateTimeOffset(DateTime.SpecifyKind(new DateTime(t.LocalDateTime.Year,t.LocalDateTime.Month,1).AddMonths(1),DateTimeKind.Local)).ToUniversalTime()
    };

    Brush Find(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    internal static Brush Tint(Brush brush,byte alpha){var c=(brush as SolidColorBrush)?.Color??Colors.Gray;var b=new SolidColorBrush(Color.FromArgb(alpha,c.R,c.G,c.B));b.Freeze();return b;}
    void Text(DrawingContext dc,string text,Point where,Brush brush,double size=11,double? width=null)=>DrawText(this,dc,text,where,brush,size,width);
    double TextWidth(string text,double size)=>MeasureText(this,text,size);
    // Shared with the Control D graph (CTRLD-04), which draws in this graph's style.
    internal static void DrawText(FrameworkElement owner,DrawingContext dc,string text,Point where,Brush brush,double size=11,double? width=null)
    {
        var formatted=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,brush,VisualTreeHelper.GetDpi(owner).PixelsPerDip){MaxTextWidth=Math.Max(1,Math.Min(width??double.MaxValue,owner.ActualWidth-where.X)),MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
        dc.DrawText(formatted,where);
    }
    internal static double MeasureText(FrameworkElement owner,string text,double size)=>new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,Brushes.Black,VisualTreeHelper.GetDpi(owner).PixelsPerDip).Width;
    string Format=>tier is "fine"?"T":tier is "minute" or "hour"?"g":tier=="day"?"d":"Y";
    (float[] Downs,float[] Ups) Series()
    {
        var downs=new float[buckets.Length];var ups=new float[buckets.Length];
        for(int i=0;i<buckets.Length;i++){downs[i]=buckets[i].In is {} d?(float)d:float.NaN;ups[i]=buckets[i].Out is {} u?(float)u:float.NaN;}
        return(downs,ups);
    }

    // NET-54: GlassWire's soft curves. A monotone cubic (Fritsch-Carlson) through the bucket centres: peaks are
    // round, the curve never overshoots a bucket's value or dips below zero, and a gap (NaN) breaks it; each run
    // runs flat for half a bucket at both ends.
    internal static StreamGeometry Curve(float[] values,Func<int,double> x,double step,Func<double,double> y,double baseline)
    {
        var geometry=new StreamGeometry();int n=values.Length;
        using(var c=geometry.Open())
        {
            int i=0;
            while(i<n)
            {
                if(float.IsNaN(values[i])){i++;continue;}
                int j=i;while(j<n&&!float.IsNaN(values[j]))j++;
                int m=j-i;var px=new double[m];var py=new double[m];
                for(int k=0;k<m;k++){px[k]=x(i+k);py[k]=y(values[i+k]);}
                var t=Tangents(py,step);
                c.BeginFigure(new Point(px[0]-step/2,baseline),true,true);
                c.LineTo(new Point(px[0]-step/2,py[0]),false,true);
                c.LineTo(new Point(px[0],py[0]),true,true);
                for(int k=0;k<m-1;k++)c.BezierTo(new Point(px[k]+step/3,py[k]+t[k]*step/3),new Point(px[k+1]-step/3,py[k+1]-t[k+1]*step/3),new Point(px[k+1],py[k+1]),true,true);
                c.LineTo(new Point(px[m-1]+step/2,py[m-1]),true,true);
                c.LineTo(new Point(px[m-1]+step/2,baseline),false,true);
                i=j;
            }
        }
        geometry.Freeze();return geometry;
    }
    static double[] Tangents(double[] y,double h)
    {
        int n=y.Length;var m=new double[n];if(n<2||h<=0)return m;
        var d=new double[n-1];for(int k=0;k<n-1;k++)d[k]=(y[k+1]-y[k])/h;
        for(int k=1;k<n-1;k++)m[k]=d[k-1]*d[k]<=0?0:(d[k-1]+d[k])/2;
        for(int k=0;k<n-1;k++)
        {
            if(d[k]==0){m[k]=m[k+1]=0;continue;}
            double a=m[k]/d[k],b=m[k+1]/d[k],r=a*a+b*b;
            if(r>9){double tau=3/Math.Sqrt(r);m[k]=tau*a*d[k];m[k+1]=tau*b*d[k];}
        }
        return m;
    }

    // The time axis: ticks at a round interval with at most one label per 90 px.
    static readonly TimeSpan[] Steps=[TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(15),TimeSpan.FromSeconds(30),TimeSpan.FromMinutes(1),TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),TimeSpan.FromMinutes(10),TimeSpan.FromMinutes(15),TimeSpan.FromMinutes(30),TimeSpan.FromHours(1),TimeSpan.FromHours(2),TimeSpan.FromHours(3),
        TimeSpan.FromHours(6),TimeSpan.FromHours(12),TimeSpan.FromDays(1),TimeSpan.FromDays(2),TimeSpan.FromDays(7),TimeSpan.FromDays(14)];
    internal static void Ticks(FrameworkElement owner,DrawingContext dc,DateTimeOffset from,DateTimeOffset to,Func<DateTimeOffset,double> x,double width,double y,Brush muted)
    {
        if(to<=from||width<60)return;
        int most=Math.Max(2,(int)(width/90));var span=to-from;
        var step=Steps.FirstOrDefault(s=>span.Ticks/s.Ticks<=most);int months=0;
        if(step==default)months=new[]{1,2,3,6,12,24,60}.FirstOrDefault(m=>span.TotalDays/(30.44*m)<=most,60);
        var local=from.ToLocalTime().DateTime;DateTime t;
        if(months>0){t=new DateTime(local.Year,local.Month,1);t=t.AddMonths(-((t.Year*12+t.Month-1)%months));}
        else if(step>=TimeSpan.FromDays(1))t=local.Date;
        else t=local.Date+TimeSpan.FromTicks((local-local.Date).Ticks/step.Ticks*step.Ticks);
        string format=months>0?"MMM yyyy":step>=TimeSpan.FromDays(1)?"MMM d":step<TimeSpan.FromMinutes(1)?"T":"t";
        var pen=new Pen(Tint(muted,0x60),1);double lastRight=double.NegativeInfinity;
        for(int guard=0;guard<400;guard++)
        {
            var at=new DateTimeOffset(DateTime.SpecifyKind(t,DateTimeKind.Local));
            if(at>to)break;
            if(at>=from)
            {
                double px=x(at);string label=t.ToString(format,CultureInfo.CurrentCulture);double w=MeasureText(owner,label,10);
                double lx=Math.Clamp(px-w/2,0,Math.Max(0,width-w));
                dc.DrawLine(pen,new(px,y),new(px,y+4));
                if(lx>lastRight+6){DrawText(owner,dc,label,new(lx,y+3),muted,10);lastRight=lx+w;}
            }
            t=months>0?t.AddMonths(months):step>=TimeSpan.FromDays(1)?t.AddDays(step.TotalDays):t+step;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));groups.Clear();
        if(overviewOnly){RenderOverview(dc);return;}
        if(ActualWidth<120||ActualHeight<80)return;
        var plot=Plot;
        var muted=Find("Muted",Brushes.Gray);var down=Find("Accent",Brushes.DodgerBlue);var up=Find("TransferWarn",Brushes.DarkOrange);var ink=Find("Palette.E8EEF6",Brushes.White);
        int first=Math.Max(0,(int)Math.Floor(a)),last=Math.Min(buckets.Length,(int)Math.Ceiling(b));
        double visibleMax=1;for(int i=first;i<last;i++)visibleMax=Math.Max(visibleMax,Math.Max(buckets[i].In??0,buckets[i].Out??0));
        double max=Ceiling>0?Ceiling:visibleMax*1.08;
        if(max!=shownTop){shownTop=max;Dispatcher.BeginInvoke(new Action(()=>TopShown?.Invoke(max)));}
        var grid=new Pen(Tint(muted,0x2A),1);dc.DrawLine(grid,new(0,plot.Top),new(plot.Right,plot.Top));dc.DrawLine(grid,new(0,plot.Bottom),new(plot.Right,plot.Bottom));
        if(buckets.Length==0)
        {
            const string empty="No network records in this range";
            Text(dc,empty,new(Math.Max(0,plot.Width/2-TextWidth(empty,11)/2),plot.Top+plot.Height/2-8),muted);return;
        }
        var (downs,ups)=Series();
        double Y(double v)=>plot.Bottom-Math.Clamp(v/max,0,1)*plot.Height;
        double step=plot.Width/Span;
        dc.PushClip(new RectangleGeometry(plot));
        for(int i=first;i<last;i++)
            if(buckets[i].In==null){dc.PushOpacity(.10);dc.DrawRectangle(muted,null,new Rect(X(i),plot.Top,Math.Max(1,X(i+1)-X(i)),plot.Height));dc.Pop();}
        dc.DrawGeometry(Tint(up,0x78),null,Curve(ups,k=>X(k+0.5),step,Y,plot.Bottom));
        dc.DrawGeometry(Tint(down,0x8C),null,Curve(downs,k=>X(k+0.5),step,Y,plot.Bottom));
        if(pressed!=null&&!overviewDrag&&Math.Abs(dragTo-dragFrom)>0)
        {
            double l=X(Math.Min(dragFrom,dragTo)),r=X(Math.Max(dragFrom,dragTo));
            dc.DrawRectangle(Tint(ink,0x18),new Pen(Tint(ink,0x60),1),new Rect(l,plot.Top,Math.Max(1,r-l),plot.Height));
        }
        dc.Pop();
        // Pins on the curve, grouped with those of their kind when closer than 30 px.
        var caution=Find("RiskCaution",Brushes.Orange);var back=Find("Palette.20242A",Brushes.Black);
        var visible=pins.Where(p=>p.Time>=TimeOf(a)&&p.Time<=TimeOf(b)).OrderBy(p=>p.Time).ToArray();
        var pinGroups=new List<List<Pin>>();
        foreach(var kind in new[]{false,true})
        {
            double from=double.NegativeInfinity;
            foreach(var pin in visible.Where(p=>p.Download==kind)){double px=X(IndexOf(pin.Time));if(px-from>30){pinGroups.Add(new());from=px;}pinGroups[^1].Add(pin);}
        }
        foreach(var group in pinGroups)
        {
            bool finished=group[0].Download;var fill=finished?down:caution;var rim=finished?new Pen(back,1):null;
            double f=IndexOf(group[0].Time);int i=Math.Clamp((int)Math.Floor(f),0,buckets.Length-1);
            double px=Math.Clamp(X(f),10,Math.Max(10,plot.Right-10));
            double py=Y(Math.Max(buckets[i].In??0,buckets[i].Out??0));
            double cy=Math.Max(plot.Top+9,py-15);
            // A finished download beside a network event stands clear of it.
            if(finished&&groups.Any(g=>Math.Abs(g.Bounds.X+9-px)<20&&Math.Abs(g.Bounds.Y+9-cy)<20))cy=cy-20>=plot.Top+9?cy-20:cy+20;
            var bounds=new Rect(px-9,cy-9,18,18);groups.Add((bounds,group.ToArray()));
            var tip=new StreamGeometry();
            using(var context=tip.Open()){context.BeginFigure(new(px-5,cy+5.5),true,true);context.LineTo(new(px,Math.Max(cy+10,Math.Min(py,plot.Bottom))),true,false);context.LineTo(new(px+5,cy+5.5),true,false);}
            tip.Freeze();dc.DrawGeometry(fill,null,tip);dc.DrawEllipse(fill,rim,new(px,cy),9,9);
            string count=group.Count==1?finished?"↓":"i":group.Count.ToString(CultureInfo.CurrentCulture);Text(dc,count,new(px-TextWidth(count,10)/2,cy-7),back,10);
        }
        // The hovered bucket's time and figures at the top centre.
        if(hover is {} h)
        {
            var bucket=buckets[Math.Clamp((int)Math.Floor(h),0,buckets.Length-1)];string V(double? v)=>v is {} x?MainWindow.Fmt((long)x):"not recorded";
            string when=bucket.Start.ToLocalTime().ToString(Format),downText="↓ "+V(bucket.In),upText="↑ "+V(bucket.Out);
            double ww=TextWidth(when,11)+14,dw=TextWidth(downText,12)+12,uw=TextWidth(upText,12);
            double x0=Math.Max(0,plot.Width/2-(ww+dw+uw)/2);
            Text(dc,when,new(x0,5),ink,11);Text(dc,downText,new(x0+ww,4),down,12);Text(dc,upText,new(x0+ww+dw,4),up,12);
            double hx=X(h);dc.DrawLine(new Pen(Tint(ink,0x90),1){DashStyle=DashStyles.Dash},new(hx,plot.Top),new(hx,plot.Bottom));
            if(hoverApps is {Length:>0} apps&&pressed==null)HoverCard(dc,apps,hx,plot,ink,muted,down,up);
        }
        Ticks(this,dc,TimeOf(a),TimeOf(b),t=>X(IndexOf(t)),plot.Width,plot.Bottom,muted);
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(down,1){DashStyle=DashStyles.Dot},new Rect(1,0,Math.Max(0,ActualWidth-2),Math.Max(0,ActualHeight-1)));
    }

    // NET-73: the hovered slice's top apps beside the cursor line: icon, name, download and upload, share bar.
    void HoverCard(DrawingContext dc,HoverApp[] apps,double hx,Rect plot,Brush ink,Brush muted,Brush down,Brush up)
    {
        const double W=250,Row=22;double h=24+apps.Length*Row;
        double x=hx+12+W<=plot.Right?hx+12:Math.Max(plot.Left,hx-12-W),y=plot.Top+4;
        if(plot.Width<W+24||plot.Height<h)return;
        dc.DrawRoundedRectangle(Find("Palette.1C2029",Brushes.Black),new Pen(Find("Palette.2EFFFFFF",Brushes.Gray),1),new Rect(x,y,W,h),8,8);
        Text(dc,"Top apps in this slice",new(x+10,y+5),muted,11,W-20);
        long most=Math.Max(1,apps.Max(a=>a.In+a.Out));
        for(int n=0;n<apps.Length;n++)
        {
            var app=apps[n];double ry=y+22+n*Row;
            if(app.Icon!=null)dc.DrawImage(app.Icon,new Rect(x+10,ry+1,14,14));
            string d="↓ "+MainWindow.Fmt(app.In),u="↑ "+MainWindow.Fmt(app.Out);
            double uw=TextWidth(u,11),dw=TextWidth(d,11);
            Text(dc,u,new(x+W-10-uw,ry),up,11);Text(dc,d,new(x+W-16-uw-dw,ry),down,11);
            Text(dc,app.Name??"Unknown app",new(x+30,ry),ink,11.5,Math.Max(20,W-56-uw-dw));
            double bar=(W-40)*(app.In+app.Out)/(double)most;
            dc.DrawRectangle(Tint(down,0x30),null,new Rect(x+30,ry+16,W-40,2));dc.DrawRectangle(down,null,new Rect(x+30,ry+16,Math.Max(2,bar),2));
        }
    }

    // The navigator: the whole range, the shown window between two round handles.
    void RenderOverview(DrawingContext dc)
    {
        if(ActualWidth<60||ActualHeight<24)return;
        var nav=Overview;
        var muted=Find("Muted",Brushes.Gray);var down=Find("Accent",Brushes.DodgerBlue);var up=Find("TransferWarn",Brushes.DarkOrange);var ink=Find("Palette.E8EEF6",Brushes.White);
        dc.DrawRectangle(Tint(muted,0x12),null,nav);
        if(buckets.Length==0)return;
        var (downs,ups)=Series();
        double top=Math.Max(1,buckets.Max(x=>Math.Max(x.In??0,x.Out??0)));
        double NY(double v)=>nav.Bottom-Math.Clamp(v/top,0,1)*(nav.Height-2);
        double navStep=nav.Width/buckets.Length;
        dc.PushClip(new RectangleGeometry(nav));
        dc.DrawGeometry(Tint(up,0x60),null,Curve(ups,k=>NavX(k+0.5),navStep,NY,nav.Bottom));
        dc.DrawGeometry(Tint(down,0x80),null,Curve(downs,k=>NavX(k+0.5),navStep,NY,nav.Bottom));
        var caution=Find("RiskCaution",Brushes.Orange);
        foreach(var pin in pins)dc.DrawEllipse(pin.Download?down:caution,null,new(NavX(IndexOf(pin.Time)),nav.Top+(pin.Download?10:4)),2.5,2.5);
        double l=NavX(a),r=NavX(b);var outside=Tint(muted,0x40);
        dc.DrawRectangle(outside,null,new Rect(0,nav.Top,Math.Max(0,l),nav.Height));
        dc.DrawRectangle(outside,null,new Rect(r,nav.Top,Math.Max(0,nav.Width-r),nav.Height));
        dc.Pop();
        var edge=new Pen(ink,1.5);
        foreach(var x in new[]{Math.Clamp(l,1,nav.Width-1),Math.Clamp(r,1,nav.Width-1)})
        {
            dc.DrawLine(edge,new(x,nav.Top),new(x,nav.Bottom));
            dc.DrawEllipse(down,edge,new(Math.Clamp(x,6,Math.Max(6,nav.Width-6)),nav.Top+nav.Height/2),5,5);
        }
        Ticks(this,dc,TimeOf(0),TimeOf(buckets.Length),t=>NavX(IndexOf(t)),nav.Width,nav.Bottom,muted);
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(down,1){DashStyle=DashStyles.Dot},new Rect(1,0,Math.Max(0,ActualWidth-2),Math.Max(0,ActualHeight-1)));
    }

    void Choose(double from,double to)
    {
        from=Math.Clamp(from,0,buckets.Length);to=Math.Clamp(to,0,buckets.Length);
        if(to-from<2){double mid=(from+to)/2;from=Math.Max(0,mid-1);to=Math.Min(buckets.Length,from+2);}
        a=from;b=to;InvalidateVisual();Linked?.View(a,b);
        if(Zoomed)RangeSelected?.Invoke(TimeOf(a),TimeOf(b));else RangeCleared?.Invoke();
    }
    internal void Reset(){if(!Zoomed)return;a=0;b=buckets.Length;InvalidateVisual();Linked?.View(a,b);RangeCleared?.Invoke();}
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(buckets.Length==0)return;var p=e.GetPosition(this);
        if(pressed is {} start&&e.LeftButton==MouseButtonState.Pressed)
        {
            if(overviewDrag)
            {
                if(moving){double width=b-a;a=Math.Clamp(NavF(p.X)-grab,0,buckets.Length-width);b=a+width;}
                else{a=Math.Min(NavF(start.X),NavF(p.X));b=Math.Max(NavF(start.X),NavF(p.X));if(b-a<1)b=Math.Min(buckets.Length,a+1);}
                Linked?.View(a,b);
            }
            else dragTo=F(p.X);
            InvalidateVisual();return;
        }
        if(overviewOnly)return;
        hover=Plot.Contains(p)?F(p.X):null;
        Hovered(hover is {} at?Math.Clamp((int)Math.Floor(at),0,buckets.Length-1):-1);
        var group=groups.FirstOrDefault(g=>g.Bounds.Contains(p));
        ToolTip=group.Items==null?coverage:null;Cursor=group.Items==null?Cursors.Cross:Cursors.Hand;
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);hover=null;Hovered(-1);InvalidateVisual();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);Focus();pinPress=false;momentWait?.Stop();if(buckets.Length==0)return;var p=e.GetPosition(this);
        var hit=groups.FirstOrDefault(g=>g.Bounds.Contains(p));
        if(!overviewOnly&&hit.Items!=null){pinPress=true;e.Handled=true;return;}
        if(e.ClickCount>=2){Reset();e.Handled=true;return;}
        if(overviewOnly){overviewDrag=true;moving=Zoomed&&NavF(p.X)>=a&&NavF(p.X)<=b;grab=NavF(p.X)-a;}
        else if(Plot.Contains(p)){overviewDrag=false;dragFrom=dragTo=F(p.X);}
        else return;
        pressed=p;CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);if(PinRelease(e.GetPosition(this))){e.Handled=true;return;}if(pressed is not {} start)return;
        var end=e.GetPosition(this);pressed=null;ReleaseMouseCapture();
        if(overviewDrag){if(Math.Abs(end.X-start.X)>3||moving)Choose(a,b);}
        else if(Math.Abs(end.X-start.X)>5)Choose(Math.Min(dragFrom,dragTo),Math.Max(dragFrom,dragTo));
        else if(buckets.Length>0)Moment(start);
        InvalidateVisual();e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);pressed=null;InvalidateVisual();}
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e){base.OnMouseRightButtonUp(e);if(Zoomed){Reset();e.Handled=true;}}
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);if(buckets.Length<3||!Plot.Contains(e.GetPosition(this)))return;
        double at=F(e.GetPosition(this).X),ratio=(at-a)/Span,span=Math.Clamp(Span*Math.Pow(.8,e.Delta/120d),2,buckets.Length);
        double from=Math.Clamp(at-span*ratio,0,buckets.Length-span);Choose(from,from+span);e.Handled=true;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(e.Key==System.Windows.Input.Key.Escape&&Zoomed){Reset();e.Handled=true;}
    }
}
