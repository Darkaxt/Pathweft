using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

namespace FileExplorer;

// Explorer's installed vector artwork, read as data. No Windows assets are shipped.
// The glyph form keeps the supported Windows 10 path independent of these Win11 files.
internal static class ExplorerIcons
{
    static readonly (string Key,string File,string Glyph)[] icons =
    {
        ("Rename","windows.rename.svg","\uE8AC"),("Open","windows.openfolder.svg","\uE8E5"),
        ("Copy","windows.copy.svg","\uE8C8"),("Move","windows.sendto.svg","\uE8DE"),
        ("Cut","windows.cut.svg","\uE8C6"),("Paste","windows.paste.svg","\uE77F"),
        ("NewFolder","newfolder.svg","\uE8F4"),("NewFile",null,"\uEA1A"),
        ("Delete","windows.ribbondelete.svg","\uE74D"),("Terminal",null,"\uE756"),
        ("AnalyzeSpace",null,"\uE9F5"),("IndexContents",null,"\uE721"),
        ("Maintenance",null,"\uEA99"),("Lights",null,"\uEA80"),("LightsOff",null,"\uEA80"),
        ("Hidden","windows.showhiddenfiles.svg","\uE890"),("Panes",null,"\uE89F"),
        // These historical filenames are opposite to their visible roles.
        ("Preview","windows.readingpane.svg","\uE90D"),("DetailsPane","windows.previewpane.svg","\uE9F9"),
        ("Transfers",null,"\uE8AB"),("Sort","SortBy.svg","\uE8CB"),
        ("IconsXL","windows.iconsize.extralarge.svg","\uE7F4"),("IconsL","windows.iconsize.large.svg","\uE770"),
        ("IconsM","windows.iconsize.medium.svg","\uE770"),("List","windows.iconsize.list.svg","\uEA37"),
        ("Details","windows.iconsize.details.svg","\uE700")
    };
    static readonly Dictionary<(string Variant,string Key),DrawingImage> cache=new();
    static Color? cachedAccent;
    static string SourceRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "SystemApps","MicrosoftWindows.Client.FileExp_cw5n1h2txyewy","FileExplorerExtensions","Assets","images");

    internal static void Apply()
    {
        // Retain only the current accent's artwork as the color picker changes.
        var accent=Appearance.Accent;
        if(cachedAccent!=accent){cache.Clear();cachedAccent=accent;}
        Application.Current.Resources["CommandIcon.Performance"]=Performance();
        Application.Current.Resources["CommandIcon.Network"]=Network();
        Application.Current.Resources["CommandIcon.Administrator"]=Administrator();
        string variant=SystemParameters.HighContrast
            ? (SystemColors.WindowColor.R+SystemColors.WindowColor.G+SystemColors.WindowColor.B<384?"contrast-black":"contrast-white")
            : Appearance.Light?"contrast-standard/theme-light":"contrast-standard/theme-dark";
        foreach(var icon in icons)
        {
            // High-contrast colors can change without changing the variant name.
            if(SystemParameters.HighContrast||!cache.TryGetValue((variant,icon.Key),out var image))
            {
                image=Load(icon.File,variant)??Glyph(icon.Glyph);
                image=icon.Key switch
                {
                    "NewFile"=>NewFile(),
                    "Terminal"=>Terminal(),
                    "Delete"=>DeleteDetail(image),
                    "AnalyzeSpace"=>SmallerCog(),
                    "Lights"=>GlyphDetail("\uEA80",new RectangleGeometry(new Rect(0,0,16,11))),
                    "IndexContents"=>PageSearch(),
                    "Maintenance"=>GlyphDetail("\uEA99",Geometry.Parse("M4,6.5 L9.5,12").GetWidenedPathGeometry(new Pen(Brushes.Black,1.4))),
                    _=>image
                };
                if(!SystemParameters.HighContrast)cache[(variant,icon.Key)]=image;
            }
            Application.Current.Resources["CommandIcon."+icon.Key]=image;
        }
    }

    static DrawingImage Load(string name,string variant)
    {
        if(name==null)return null;
        string path=Path.Combine(SourceRoot,variant.Replace('/',Path.DirectorySeparatorChar),name);
        try
        {
            using var stream=File.OpenRead(path);
            using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536});
            var svg=XDocument.Load(reader).Root;
            if(svg?.Name.LocalName!="svg"||svg.Attribute("viewBox")?.Value!="0 0 16 16")return null;
            var drawing=new DrawingGroup{ClipGeometry=new RectangleGeometry(new Rect(0,0,16,16))};
            drawing.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,16,16))));
            // This finite system asset set contains path fills/strokes and full-viewBox
            // clipping only; unsupported future SVG structures use the glyph form.
            if(svg.Descendants().Any(e=>e.Name.LocalName is not ("path" or "g" or "defs" or "clipPath")))return null;
            foreach(var element in svg.Descendants().Where(e=>e.Name.LocalName=="path"&&!e.Ancestors().Any(a=>a.Name.LocalName=="defs")))
            {
                var geometry=Geometry.Parse((string)element.Attribute("d"));
                if(geometry is PathGeometry paths)paths.FillRule=(string)element.Attribute("fill-rule")=="evenodd"?FillRule.EvenOdd:FillRule.Nonzero;
                var fill=ColorBrush((string)element.Attribute("fill"));
                var stroke=ColorBrush((string)element.Attribute("stroke"));
                Pen pen=stroke==null?null:new(stroke,1);
                if(pen!=null&&(string)element.Attribute("stroke-linecap")=="round")pen.StartLineCap=pen.EndLineCap=PenLineCap.Round;
                var part=new DrawingGroup();
                if(element.Attribute("opacity") is {} opacity)part.Opacity=double.Parse(opacity.Value,CultureInfo.InvariantCulture);
                part.Children.Add(new GeometryDrawing(fill,pen,geometry));drawing.Children.Add(part);
            }
            drawing.Freeze();var result=new DrawingImage(drawing);result.Freeze();return result;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or XmlException or FormatException or ArgumentException or InvalidOperationException or NotSupportedException){return null;}
    }

    static Brush ColorBrush(string value)
    {
        if(value==null||value=="none")return null;
        var color=(Color)ColorConverter.ConvertFromString(value);
        if(SystemParameters.HighContrast)
        {
            bool sourceDark=SystemColors.WindowColor.R+SystemColors.WindowColor.G+SystemColors.WindowColor.B<384;
            bool ink=color.R+color.G+color.B>384;
            color=sourceDark==ink?SystemColors.WindowTextColor:SystemColors.WindowColor;
        }
        else if(color==Color.FromRgb(0,0x78,0xD4)||color==Color.FromRgb(0x4C,0xC2,0xFF))
            color=Appearance.Accent; // Map only Windows' blue details, never neutral ink.
        var brush=new SolidColorBrush(color);brush.Freeze();return brush;
    }

    internal static DrawingImage Glyph(string glyph)
    {
        Brush ink=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Appearance.Light?Color.FromRgb(70,70,70):Color.FromRgb(224,223,223));
        var text=new FormattedText(glyph,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),16,
            ink,1);
        var geometry=text.BuildGeometry(new Point());var bounds=geometry.Bounds;
        if(bounds.Width>0&&bounds.Height>0)
        {
            double scale=Math.Min(14/bounds.Width,14/bounds.Height);
            geometry.Transform=new MatrixTransform(scale,0,0,scale,8-(bounds.X+bounds.Width/2)*scale,8-(bounds.Y+bounds.Height/2)*scale);
        }
        var group=new DrawingGroup();group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,16,16))));
        group.Children.Add(new GeometryDrawing(ink,null,geometry));group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }

    static Brush CommandInk=>SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Appearance.Light?Color.FromRgb(70,70,70):Color.FromRgb(224,223,223));
    static Brush CommandAccent=>SystemParameters.HighContrast?CommandInk:new SolidColorBrush(Appearance.Accent);
    static DrawingImage NewFile()
    {
        var group=new DrawingGroup();group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,16,16))));
        var pen=new Pen(CommandInk,1){LineJoin=PenLineJoin.Round};
        group.Children.Add(new GeometryDrawing(null,pen,Geometry.Parse("M2,7 L2,2 Q2,1 3,1 L9,1 14,6 14,14 Q14,15 13,15 L9,15 M9,1 L9,5 Q9,6 10,6 L14,6")));
        group.Children.Add(new GeometryDrawing(CommandAccent,null,new EllipseGeometry(new Point(4,12),3.5,3.5)));
        var badgeInk=SystemParameters.HighContrast?SystemColors.WindowBrush:MainWindow.Contrast(Appearance.Accent,Colors.Black)>=MainWindow.Contrast(Appearance.Accent,Colors.White)?Brushes.Black:Brushes.White;
        group.Children.Add(new GeometryDrawing(null,new Pen(badgeInk,1){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},Geometry.Parse("M2,12 L6,12 M4,10 L4,14")));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    static DrawingImage Terminal()
    {
        // Keep the original terminal glyph, including its exact C:\ lettering.
        return GlyphDetail("\uE756",new RectangleGeometry(new Rect(3,5,10,7)));
    }
    static DrawingImage GlyphDetail(string glyph,Geometry detail)
    {
        var source=Glyph(glyph);
        return GlyphDetail(source,detail);
    }
    static DrawingImage SmallerCog()
    {
        var source=Glyph("\uE9F5");
        var shape=((GeometryDrawing)((DrawingGroup)source.Drawing).Children[1]).Geometry.GetFlattenedPathGeometry();
        // Use the actual two gear outlines and retain the smaller one's holes.
        // Their positions differ between Fluent Icons and the Win10 fallback.
        var parts=shape.Figures.Select(figure=>(Figure:figure,Bounds:new PathGeometry(new[]{figure}){Transform=shape.Transform}.Bounds)).ToArray();
        var smaller=parts.OrderByDescending(part=>part.Bounds.Width*part.Bounds.Height).Take(2).Last().Bounds;
        var detail=new PathGeometry(parts.Where(part=>smaller.Contains(part.Bounds)).Select(part=>part.Figure),shape.FillRule,shape.Transform);
        return GlyphDetail(source,detail);
    }
    static DrawingImage GlyphDetail(DrawingImage source,Geometry detail)
    {
        var shape=((GeometryDrawing)((DrawingGroup)source.Drawing).Children[1]).Geometry;
        var group=new DrawingGroup();group.Children.Add(source.Drawing);
        group.Children.Add(new GeometryDrawing(CommandAccent,null,new CombinedGeometry(GeometryCombineMode.Intersect,shape,detail)));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    // CONTENT-01: a page with an accent magnifier, the folder's file contents made searchable.
    static DrawingImage PageSearch()
    {
        var group=new DrawingGroup();group.Children.Add(Glyph("\uE8A5").Drawing);
        var pen=new Pen(CommandAccent,1.4){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        group.Children.Add(new GeometryDrawing(null,pen,new EllipseGeometry(new Point(10.2,10.2),2.6,2.6)));
        group.Children.Add(new GeometryDrawing(null,pen,Geometry.Parse("M12.1,12.1 L14.6,14.6")));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    static DrawingImage DeleteDetail(DrawingImage source)
    {
        // Keep Windows' outline (or the Win10 glyph) and accent its two inner slots.
        var group=new DrawingGroup();group.Children.Add(source.Drawing);
        group.Children.Add(new GeometryDrawing(null,new Pen(CommandAccent,1){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},Geometry.Parse("M6.5,6.5 L6.5,11.5 M9.5,6.5 L9.5,11.5")));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    internal static DrawingImage Performance()
    {
        var group=new DrawingGroup();group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,16,16))));
        var pen=new Pen(CommandInk,1.15){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        group.Children.Add(new GeometryDrawing(null,pen,new RectangleGeometry(new Rect(1.5,1.5,13,13),2.5,2.5)));
        group.Children.Add(new GeometryDrawing(null,new Pen(CommandAccent,1.15){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},Geometry.Parse("M2,9 L5,9 6.5,5 9,12 10.5,7 14,7")));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    // NET-14: the owner's chosen glyph for the Network button (Windows' wired
    // network icon): a monitor on its stand with a network plug (accent) on its
    // top-right corner, the cable forming the monitor's right edge.
    internal static DrawingImage Network()
    {
        var group=new DrawingGroup();group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,16,16))));
        Pen Line(Brush brush)=>new(brush,1.15){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        group.Children.Add(new GeometryDrawing(null,Line(CommandInk),Geometry.Parse("M11.25,1.5 L1.5,1.5 1.5,11.75 12.75,11.75 M5.5,11.75 L5.5,14.5 M9.75,11.75 L9.75,14.5 M3.5,14.5 L11.75,14.5")));
        group.Children.Add(new GeometryDrawing(null,Line(CommandAccent),Geometry.Parse("M11.25,1 L15,1 15,6.5 11.25,6.5 Z M11.25,3.5 L15,3.5 M13.125,6.5 L13.125,14.5")));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    internal static DrawingImage Crossed(DrawingImage source)
    {
        var group=new DrawingGroup();group.Children.Add(source.Drawing);
        group.Children.Add(new GeometryDrawing(null,new Pen(CommandAccent,1.5){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},new LineGeometry(new Point(2,14),new Point(14,2))));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    internal static DrawingImage PaneLayout(bool two)
    {
        var group=new DrawingGroup();group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,16,16))));
        var pen=new Pen(CommandInk,1);
        group.Children.Add(new GeometryDrawing(null,pen,new RectangleGeometry(new Rect(1,2,14,12),1.5,1.5)));
        if(two)group.Children.Add(new GeometryDrawing(null,new Pen(CommandAccent,1),new LineGeometry(new Point(8,2),new Point(8,14))));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }

    static DrawingImage Administrator()
    {
        // User-provided uac-shield.svg silhouette, simplified as requested:
        // accent-colored internal dividers, neutral outline, transparent quarters.
        var shield=Geometry.Parse("M12,2.15 C9.55,3.87 6.46,4.88 3.48,5.12 C3.20,7.37 3.20,9.72 3.48,12 C4.05,16.65 7.18,19.69 12,21.85 C16.82,19.69 19.95,16.65 20.52,12 C20.80,9.72 20.80,7.37 20.52,5.12 C17.54,4.88 14.45,3.87 12,2.15 Z");
        var group=new DrawingGroup{Transform=new ScaleTransform(2d/3,2d/3)};group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,24,24))));
        var quarters=new DrawingGroup{ClipGeometry=shield};var blue=CommandAccent;
        quarters.Children.Add(new GeometryDrawing(null,new Pen(blue,1.6),Geometry.Parse("M12,2.15 L12,21.85 M3.48,12 L20.52,12")));group.Children.Add(quarters);
        group.Children.Add(new GeometryDrawing(null,new Pen(CommandInk,1.6){LineJoin=PenLineJoin.Round},shield));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    internal static System.Windows.Controls.Image Image(string key,double size=14)
    {
        var image=new System.Windows.Controls.Image{Width=size,Height=size,Stretch=Stretch.Uniform,SnapsToDevicePixels=true};
        image.SetResourceReference(System.Windows.Controls.Image.SourceProperty,"CommandIcon."+key);return image;
    }
#if DEBUG
    internal static DrawingImage NativeForVerification(string key,string variant)=>Load(icons.Single(icon=>icon.Key==key).File,variant);
#endif
}
