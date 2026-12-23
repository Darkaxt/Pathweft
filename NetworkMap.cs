using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-39: GlassWire's world map in Pathweft's palette: every country's outline in surface shades,
// countries with traffic lighter by their share, arcs in the accent colour from the home country,
// a marker with the host count at each country; wheel, drag and the zoom buttons zoom and pan,
// double-click resets.
// NET-52 (NET-46 revised): an arc is drawn in when it appears (the map shown, another view, a new
// country), growing towards home while the country mostly downloads and outwards otherwise, with an
// arrow head on its growing tip in the download or upload colour; once drawn it is a plain line. With
// Live Connections a country whose traffic a refresh changed pulses its line; nothing else moves.
// NET-48: a click on a country (not a drag) raises CountryClicked.
internal sealed class NetworkMap : FrameworkElement
{
    internal sealed record CountryTraffic(string Code,int Hosts,long In,long Out,string[] TopHosts);
    internal CountryTraffic[] Countries{get;private set;}=[];
    internal string Home{get;set;}
    internal double Zoom{get;private set;}=1;
    internal event Action<string,Point> CountryClicked;
    internal Func<string,CountryTraffic,string> Describe;
    Vector pan;Point? dragFrom;Vector dragPan;string hovered;bool dragged;
    const double MaxZoom=12;
    // NET-52: an arc takes Grow to draw in; a pulse lasts PulseTime.
    static readonly TimeSpan Grow=TimeSpan.FromSeconds(0.9),PulseTime=TimeSpan.FromSeconds(1.4);
    readonly Overlay overlay;
    readonly Dictionary<string,DateTime> pulses=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,DateTime> appeared=new(StringComparer.OrdinalIgnoreCase);
    TimeSpan lastFrame;bool animating,live,baseline;

    internal NetworkMap()
    {
        overlay=new Overlay(this){IsHitTestVisible=false};AddVisualChild(overlay);
        // NET-52: showing the map draws its arcs in again
        IsVisibleChanged+=(_,_)=>{if(IsVisible)DrawIn(Countries.Select(c=>c.Code));Animate();};
        Unloaded+=(_,_)=>Animate();Loaded+=(_,_)=>Animate();
    }

    /// NET-46: Live Connections on: a later refresh that changes a country's traffic pulses it.
    internal bool Live{get=>live;set{if(live==value)return;live=value;baseline=true;pulses.Clear();overlay.InvalidateVisual();Animate();}}

    /// The next Set is a new view (another app or WAN & LAN), not a refresh: nothing pulses.
    internal void Rebase()=>baseline=true;
    internal void Set(CountryTraffic[] countries)
    {
        // the first load after Live Connections turns on is the baseline, not a change
        if(live&&!baseline&&Countries.Length>0)
        {
            var before=Countries.ToDictionary(c=>c.Code,StringComparer.OrdinalIgnoreCase);
            var now=DateTime.UtcNow;
            foreach(var c in countries)if(!before.TryGetValue(c.Code,out var old)||old.In!=c.In||old.Out!=c.Out)pulses[c.Code]=now;
        }
        // NET-52: a new view draws every arc in; a refresh only the countries it brings
        var known=Countries.Select(c=>c.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        DrawIn(countries.Select(c=>c.Code).Where(code=>baseline||!known.Contains(code)));
        baseline=false;
        Countries=countries;InvalidateVisual();overlay.InvalidateVisual();ShowTip(hovered);Animate();
    }
    internal int Arcs=>Home==null?0:Countries.Count(c=>c.Code!=Home&&NetworkGeo.Shapes.ContainsKey(c.Code)&&NetworkGeo.Shapes.ContainsKey(Home));
    void DrawIn(IEnumerable<string> codes){var now=DateTime.UtcNow;foreach(var code in codes)appeared[code]=now;}
    bool Growing(DateTime now)=>appeared.Values.Any(at=>now-at<Grow);
    internal bool AnimatingForVerification=>animating;
    internal int GrowingForVerification=>appeared.Values.Count(at=>DateTime.UtcNow-at<Grow);
    internal string[] PulsingForVerification=>pulses.Where(p=>DateTime.UtcNow-p.Value<PulseTime).Select(p=>p.Key).ToArray();
    internal int ArrowsDrawnForVerification{get;private set;}
    internal void ClickForVerification(string code){if(NetworkGeo.Shapes.TryGetValue(code,out var s))CountryClicked?.Invoke(code,Transform().Transform(s.Label));}

    protected override int VisualChildrenCount=>1;
    protected override Visual GetVisualChild(int index)=>overlay;
    protected override Size ArrangeOverride(Size size){overlay.Arrange(new Rect(size));return size;}
    protected override Size MeasureOverride(Size available){overlay.Measure(available);return default;}

    // The arcs move only while the map is shown; a hidden map costs no frames.
    void Animate()
    {
        bool want=IsVisible&&IsLoaded&&Arcs>0&&(Growing(DateTime.UtcNow)||pulses.Count>0);
        if(want==animating)return;
        animating=want;
        if(want)CompositionTarget.Rendering+=Frame;else CompositionTarget.Rendering-=Frame;
    }
    void Frame(object sender,EventArgs e)
    {
        // about 30 frames a second: the overlay (arcs, arrows, markers) is drawn again, the land is not
        var at=e is RenderingEventArgs r?r.RenderingTime:TimeSpan.Zero;
        if(at-lastFrame<TimeSpan.FromMilliseconds(30))return;
        lastFrame=at;
        if(Window.GetWindow(this) is {WindowState:WindowState.Minimized})return;
        var now=DateTime.UtcNow;
        foreach(var old in pulses.Where(p=>now-p.Value>=PulseTime).Select(p=>p.Key).ToArray())pulses.Remove(old);
        overlay.InvalidateVisual();
        if(!Growing(now)&&pulses.Count==0)Animate();
    }

    static Rect bounds=Rect.Empty;
    static Rect Bounds
    {
        get
        {
            if(bounds.IsEmpty){var r=Rect.Empty;foreach(var s in NetworkGeo.Shapes.Values)r.Union(s.Shape.Bounds);bounds=r.IsEmpty?new Rect(0,0,1000,730):r;}
            return bounds;
        }
    }

    // Map units to the control: fit the world, then zoom and pan.
    Matrix Transform()
    {
        var b=Bounds;double fit=Math.Min(ActualWidth/b.Width,ActualHeight/b.Height);if(!(fit>0))fit=1;
        double scale=fit*Zoom;
        var m=Matrix.Identity;m.Translate(-b.X-b.Width/2,-b.Y-b.Height/2);m.Scale(scale,scale);
        m.Translate(ActualWidth/2+pan.X,ActualHeight/2+pan.Y);return m;
    }

    internal void ZoomBy(double factor,Point? at=null)
    {
        double next=Math.Clamp(Zoom*factor,1,MaxZoom);if(next==Zoom)return;
        var centre=at??new Point(ActualWidth/2,ActualHeight/2);
        // Keep the point under the cursor in place.
        var offset=centre-new Point(ActualWidth/2+pan.X,ActualHeight/2+pan.Y);
        pan+=offset-offset*(next/Zoom);Zoom=next;Clamp();Redraw();
    }
    internal void ResetView(){Zoom=1;pan=default;Redraw();}
    void Redraw(){InvalidateVisual();overlay.InvalidateVisual();}
    void Clamp(){double x=ActualWidth*(Zoom-1)/2,y=ActualHeight*(Zoom-1)/2;pan=new(Math.Clamp(pan.X,-x,x),Math.Clamp(pan.Y,-y,y));}

    // A frozen copy of the theme brush: theme brushes can be animated or bound and cannot be frozen in place.
    Brush Res(string key,Brush fallback){var b=(TryFindResource(key) as Brush??fallback).CloneCurrentValue();if(b.CanFreeze)b.Freeze();return b;}
    static Brush Faded(Brush brush,double opacity){var b=brush.CloneCurrentValue();b.Opacity=opacity;b.Freeze();return b;}

    protected override void OnRender(DrawingContext drawing)
    {
        if(ActualWidth<10||ActualHeight<10)return;
        drawing.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,ActualWidth,ActualHeight));
        var shapes=NetworkGeo.Shapes;var m=Transform();double scale=m.M11;
        var land=Res("CardBorder",Brushes.DimGray);var accent=Res("Accent",Brushes.SteelBlue);var text=Res("Palette.E8EEF6",Brushes.White);
        var edge=new Pen(Res("CardBackground",Brushes.Black),0.6/scale);edge.Freeze();
        long top=Math.Max(1,Countries.Length==0?1:Countries.Max(c=>c.In+c.Out));
        var traffic=Countries.ToDictionary(c=>c.Code,StringComparer.OrdinalIgnoreCase);
        drawing.PushClip(new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight)));
        drawing.PushTransform(new MatrixTransform(m));
        foreach(var (code,shape) in shapes)
        {
            Brush fill=land;
            if(traffic.TryGetValue(code,out var t))fill=Faded(accent,0.30+0.45*Math.Sqrt((double)(t.In+t.Out)/top));
            if(code==hovered)fill=Faded(text,.35);
            drawing.DrawGeometry(fill,edge,shape.Shape);
        }
        drawing.Pop();
        // NET-49: country names as on GlassWire's map: every country with traffic (under its marker), then the others
        // by size where the name fits inside the country and clear of the names already drawn.
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;var muted=Res("Muted",Brushes.Gray);var face=new Typeface("Segoe UI");
        var taken=new List<Rect>();int names=0;
        foreach(var (code,shape) in shapes.OrderByDescending(e=>traffic.ContainsKey(e.Key)).ThenByDescending(e=>e.Value.Shape.Bounds.Width*e.Value.Shape.Bounds.Height))
        {
            var box=shape.Shape.Bounds;box.Transform(m);
            bool busy=traffic.ContainsKey(code);
            var name=new FormattedText(NetworkGeo.Name(code),CultureInfo.CurrentCulture,FlowDirection.LeftToRight,face,10.5,busy?text:muted,dpi);
            if(!busy&&(name.Width+8>box.Width||name.Height+4>box.Height))continue;
            var at=m.Transform(shape.Label);
            var place=new Rect(at.X-name.Width/2,busy?at.Y+10:at.Y-name.Height/2,name.Width,name.Height);
            if(place.Right<0||place.Left>ActualWidth||place.Bottom<0||place.Top>ActualHeight)continue;
            var room=place;room.Inflate(3,1);
            if(taken.Any(r=>r.IntersectsWith(room)))continue;
            taken.Add(room);drawing.DrawText(name,place.TopLeft);names++;
        }
        NamesDrawnForVerification=names;
        drawing.Pop();
    }
    internal int NamesDrawnForVerification{get;private set;}

    // The arcs, their arrows, the markers and the pulses, drawn again on each animation frame.
    void RenderOverlay(DrawingContext drawing)
    {
        if(ActualWidth<10||ActualHeight<10)return;
        var shapes=NetworkGeo.Shapes;var m=Transform();
        var accent=Res("Accent",Brushes.SteelBlue);var up=Res("TransferWarn",Brushes.Orange);var text=Res("Palette.E8EEF6",Brushes.White);
        var now=DateTime.UtcNow;
        double Pulse(string code)=>pulses.TryGetValue(code,out var at)&&now-at<PulseTime?1-(now-at).TotalMilliseconds/PulseTime.TotalMilliseconds:0;
        drawing.PushClip(new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight)));
        Point At(string code)=>m.Transform(shapes[code].Label);
        int arrows=0;
        if(Home!=null&&shapes.ContainsKey(Home))
        {
            var home=At(Home);
            foreach(var c in Countries.Where(c=>c.Code!=Home&&shapes.ContainsKey(c.Code)))
            {
                var there=At(c.Code);var mid=new Point((home.X+there.X)/2,(home.Y+there.Y)/2);double length=(there-home).Length;
                var control=new Point(mid.X,mid.Y-length*0.25);
                double pulse=Pulse(c.Code);
                // downloads come home; uploads go out: the arc grows from where the traffic starts
                bool inward=c.In>=c.Out;var start=inward?there:home;var end=inward?home:there;
                double grown=appeared.TryGetValue(c.Code,out var since)?Math.Clamp((now-since).TotalMilliseconds/Grow.TotalMilliseconds,0,1):1;
                grown=1-(1-grown)*(1-grown);
                // the part of the quadratic Bezier up to grown (de Casteljau)
                var c1=start+(control-start)*grown;var c2=control+(end-control)*grown;var tip=c1+(c2-c1)*grown;
                var arc=new Pen(Faded(accent,0.55+0.45*pulse),1.4+1.6*pulse);arc.Freeze();
                var geometry=new StreamGeometry();
                using(var g=geometry.Open()){g.BeginFigure(start,false,false);g.QuadraticBezierTo(c1,tip,true,true);}
                geometry.Freeze();drawing.DrawGeometry(null,arc,geometry);
                if(grown>=1)continue;
                var d=c2-c1;if(d.Length<0.001)continue;d.Normalize();
                var side=new Vector(-d.Y,d.X);double size=6;
                var head=new StreamGeometry();
                using(var g=head.Open()){g.BeginFigure(tip+d*size,true,true);g.LineTo(tip-d*size*0.8+side*size*0.75,true,true);g.LineTo(tip-d*size*0.4,true,true);g.LineTo(tip-d*size*0.8-side*size*0.75,true,true);}
                head.Freeze();drawing.DrawGeometry(inward?accent:up,null,head);arrows++;
            }
            drawing.DrawEllipse(accent,null,home,4,4);
        }
        ArrowsDrawnForVerification=arrows;
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // The count contrasts with the marker: Palette.20242A is a dark surface where Palette.E8EEF6 is light ink, and the other way round in Light.
        var dark=Res("Palette.20242A",Brushes.Black);
        foreach(var c in Countries.Where(c=>shapes.ContainsKey(c.Code)))
        {
            var at=At(c.Code);
            var label=new FormattedText(c.Hosts.ToString(CultureInfo.CurrentCulture),CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI Semibold"),11,dark,dpi);
            double r=Math.Max(9,label.Width/2+5);
            drawing.DrawEllipse(text,null,at,r,r);
            drawing.DrawText(label,new Point(at.X-label.Width/2,at.Y-label.Height/2));
        }
        drawing.Pop();
    }

    // The country under a point of the control, or null.
    internal string CountryAt(Point point)
    {
        var m=Transform();if(!m.HasInverse)return null;
        // Markers first: they sit over the shapes.
        foreach(var c in Countries)if(NetworkGeo.Shapes.TryGetValue(c.Code,out var s)&&(m.Transform(s.Label)-point).Length<=11)return c.Code;
        m.Invert();var p=m.Transform(point);
        foreach(var (code,shape) in NetworkGeo.Shapes)if(shape.Shape.Bounds.Contains(p)&&shape.Shape.FillContains(p))return code;
        return null;
    }

    void ShowTip(string code)
    {
        if(code==null){ToolTip=null;return;}
        var c=Countries.FirstOrDefault(x=>x.Code==code);
        // CTRLD-06: the Control D map describes a country by its questions instead of its traffic.
        if(Describe!=null){ToolTip=Describe(code,c);return;}
        ToolTip=c==null?NetworkGeo.Name(code)+(code==Home?" · home":"")+"\nNo traffic in this range"
            :$"{NetworkGeo.Name(code)}{(code==Home?" · home":"")}\n{c.Hosts} host{(c.Hosts==1?"":"s")} · ↓ {MainWindow.Fmt(c.In)} ↑ {MainWindow.Fmt(c.Out)}"+(c.TopHosts.Length>0?"\n"+string.Join("\n",c.TopHosts)+"\nClick for every host":"");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point=e.GetPosition(this);
        if(dragFrom is {} from&&e.LeftButton==MouseButtonState.Pressed)
        {
            if((point-from).Length>4)dragged=true;
            if(dragged){pan=dragPan+(point-from);Clamp();Redraw();}
            return;
        }
        var code=CountryAt(point);
        if(code!=hovered){hovered=code;ShowTip(code);InvalidateVisual();}
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);if(hovered!=null){hovered=null;InvalidateVisual();}}
    protected override void OnMouseWheel(MouseWheelEventArgs e){base.OnMouseWheel(e);ZoomBy(e.Delta>0?1.25:0.8,e.GetPosition(this));e.Handled=true;}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(e.ClickCount==2){ResetView();e.Handled=true;return;}
        dragFrom=e.GetPosition(this);dragPan=pan;dragged=false;CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        bool click=dragFrom!=null&&!dragged;dragFrom=null;ReleaseMouseCapture();
        if(!click)return;
        var point=e.GetPosition(this);
        // NET-48: a country with traffic in the range lists its hosts
        if(CountryAt(point) is {} code&&Countries.Any(c=>string.Equals(c.Code,code,StringComparison.OrdinalIgnoreCase)))CountryClicked?.Invoke(code,point);
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo info){base.OnRenderSizeChanged(info);Clamp();overlay.InvalidateVisual();}

    sealed class Overlay(NetworkMap map) : FrameworkElement
    {
        protected override void OnRender(DrawingContext drawing)=>map.RenderOverlay(drawing);
    }
}
