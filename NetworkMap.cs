using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-39: GlassWire's world map in Pathweft's palette: every country's outline in surface shades,
// countries with traffic lighter by their share, arcs in the accent colour from the home country,
// a marker with the host count at each country; wheel, drag and the zoom buttons zoom and pan,
// double-click resets.
internal sealed class NetworkMap : FrameworkElement
{
    internal sealed record CountryTraffic(string Code,int Hosts,long In,long Out,string[] TopHosts);
    internal CountryTraffic[] Countries{get;private set;}=[];
    internal string Home{get;set;}
    internal double Zoom{get;private set;}=1;
    Vector pan;Point? dragFrom;Vector dragPan;string hovered;
    const double MaxZoom=12;

    internal void Set(CountryTraffic[] countries){Countries=countries;InvalidateVisual();ShowTip(hovered);}
    internal int Arcs=>Home==null?0:Countries.Count(c=>c.Code!=Home&&NetworkGeo.Shapes.ContainsKey(c.Code)&&NetworkGeo.Shapes.ContainsKey(Home));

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
        pan+=offset-offset*(next/Zoom);Zoom=next;Clamp();InvalidateVisual();
    }
    internal void ResetView(){Zoom=1;pan=default;InvalidateVisual();}
    void Clamp(){double x=ActualWidth*(Zoom-1)/2,y=ActualHeight*(Zoom-1)/2;pan=new(Math.Clamp(pan.X,-x,x),Math.Clamp(pan.Y,-y,y));}

    // A frozen copy of the theme brush: theme brushes can be animated or bound and cannot be frozen in place.
    Brush Res(string key,Brush fallback){var b=(TryFindResource(key) as Brush??fallback).CloneCurrentValue();if(b.CanFreeze)b.Freeze();return b;}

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
            if(traffic.TryGetValue(code,out var t))
            {
                var lit=accent.CloneCurrentValue();lit.Opacity=0.30+0.45*Math.Sqrt((double)(t.In+t.Out)/top);lit.Freeze();fill=lit;
            }
            if(code==hovered){var h=text.CloneCurrentValue();h.Opacity=.35;h.Freeze();fill=h;}
            drawing.DrawGeometry(fill,edge,shape.Shape);
        }
        drawing.Pop();
        Point At(string code)=>m.Transform(shapes[code].Label);
        if(Home!=null&&shapes.ContainsKey(Home))
        {
            var from=At(Home);
            var arc=new Pen(accent,1.6);arc.Freeze();
            foreach(var c in Countries.Where(c=>c.Code!=Home&&shapes.ContainsKey(c.Code)))
            {
                var to=At(c.Code);var mid=new Point((from.X+to.X)/2,(from.Y+to.Y)/2);double length=(to-from).Length;
                var control=new Point(mid.X,mid.Y-length*0.25);
                var geometry=new StreamGeometry();
                using(var g=geometry.Open()){g.BeginFigure(from,false,false);g.QuadraticBezierTo(control,to,true,true);}
                geometry.Freeze();drawing.DrawGeometry(null,arc,geometry);
            }
            drawing.DrawEllipse(accent,null,from,4,4);
        }
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // The count is dark ink on the light marker (CardBackground is a translucent tint, not a colour).
        var dark=new SolidColorBrush(Color.FromRgb(0x1B,0x1B,0x1B));dark.Freeze();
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
        ToolTip=c==null?NetworkGeo.Name(code)+(code==Home?" · home":"")+"\nNo traffic in this range"
            :$"{NetworkGeo.Name(code)}{(code==Home?" · home":"")}\n{c.Hosts} host{(c.Hosts==1?"":"s")} · ↓ {MainWindow.Fmt(c.In)} ↑ {MainWindow.Fmt(c.Out)}"+(c.TopHosts.Length>0?"\n"+string.Join("\n",c.TopHosts):"");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point=e.GetPosition(this);
        if(dragFrom is {} from&&e.LeftButton==MouseButtonState.Pressed){pan=dragPan+(point-from);Clamp();InvalidateVisual();return;}
        var code=CountryAt(point);
        if(code!=hovered){hovered=code;ShowTip(code);InvalidateVisual();}
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);if(hovered!=null){hovered=null;InvalidateVisual();}}
    protected override void OnMouseWheel(MouseWheelEventArgs e){base.OnMouseWheel(e);ZoomBy(e.Delta>0?1.25:0.8,e.GetPosition(this));e.Handled=true;}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(e.ClickCount==2){ResetView();e.Handled=true;return;}
        dragFrom=e.GetPosition(this);dragPan=pan;CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);dragFrom=null;ReleaseMouseCapture();}
    protected override void OnRenderSizeChanged(SizeChangedInfo info){base.OnRenderSizeChanged(info);Clamp();}
}
