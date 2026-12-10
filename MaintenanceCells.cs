using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using Typography = System.Windows.Documents.Typography;

namespace FileExplorer;

// #46 item 8 (MAINT-92): the Maintenance table's State, Result and Status cells carry a semantic dot
// before their word, and the Size cells a bar in proportion to the largest row of the list, instead of
// plain uncoloured text. The word stays, so the dot never carries the meaning alone.
internal static class MaintenanceCells
{
    internal const string SizeFillTag="SizeFill";
    internal static readonly string[] Tones=["NetworkAllowed","RiskHigh","RiskCaution","Accent","Muted"];

    internal static string Tone(string category,MaintenanceRow row)
    {
        string state=row.State??"";
        if(category=="Security check")
            return state==MaintenanceSecurity.Met?"NetworkAllowed":state==MaintenanceSecurity.NotMet?"RiskHigh":state==MaintenanceSecurity.NeedsAdmin?"RiskCaution":"Muted";
        if(category=="Cleanup")
            return state is "Unavailable" or "Cancelled" or "Access denied" or "Administrator review unavailable"?"RiskCaution":row.Bytes>0?"Accent":"Muted";
        if(category=="Startup"&&row.Type==MaintenanceStartup.LeftoverType)return "RiskCaution";
        // MAINT-99: an entry whose program is gone is red in the table, as in its explanation.
        if(category=="Startup"&&state==MaintenanceStartup.MissingState)return "RiskHigh";
        if(state is "Enabled" or "Running" or "Applied" or "Installed"||state.StartsWith("Installed ",StringComparison.Ordinal))return "NetworkAllowed";
        if(state=="Update available")return "Accent";
        if(state is "Needs review" or "Access denied" or "Unavailable" or "Still installed"||state==Maintenance.OutsideState||state.EndsWith(" pending",StringComparison.Ordinal))return "RiskCaution";
        return "Muted";
    }

    sealed class ToneOf(string category):IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>value is MaintenanceRow row?Tone(category,row):"Muted";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }

    // A dot in the row's tone, then the word.
    internal static DataTemplate StatusCell(string category,string property)
    {
        var tone=new ToneOf(category);
        var panel=new FrameworkElementFactory(typeof(StackPanel));panel.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var dot=new FrameworkElementFactory(typeof(Ellipse));
        dot.SetValue(FrameworkElement.WidthProperty,8d);dot.SetValue(FrameworkElement.HeightProperty,8d);
        dot.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,7,0));dot.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        dot.SetBinding(FrameworkElement.TagProperty,new Binding{Converter=tone});
        var style=new Style(typeof(Ellipse));style.Setters.Add(new Setter(Shape.FillProperty,new DynamicResourceExtension("Muted")));
        foreach(var key in Tones.Where(t=>t!="Muted"))
        {var trigger=new DataTrigger{Binding=new Binding{Converter=tone},Value=key};trigger.Setters.Add(new Setter(Shape.FillProperty,new DynamicResourceExtension(key)));style.Triggers.Add(trigger);}
        dot.SetValue(FrameworkElement.StyleProperty,style);panel.AppendChild(dot);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(property));
        text.SetBinding(FrameworkElement.ToolTipProperty,new Binding(property));text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);panel.AppendChild(text);
        return new DataTemplate{VisualTree=panel};
    }

    sealed class Inner:IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>value is double width?Math.Max(0,width-12):0d;
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }
    sealed class Share(Func<long> largest):IMultiValueConverter
    {
        public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
        {
            long most=largest();
            return values is [long bytes,double width]&&bytes>0&&most>0?Math.Max(2,Math.Max(0,width-12)*Math.Min(1,(double)bytes/most)):0d;
        }
        public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }

    // The size over a soft accent bar as wide as its share of the largest row; the bar follows the column's width.
    internal static DataTemplate SizeCell(GridViewColumn column,Func<long> largest)
    {
        var grid=new FrameworkElementFactory(typeof(Grid));
        grid.SetBinding(FrameworkElement.WidthProperty,new Binding("ActualWidth"){Source=column,Converter=new Inner()});
        var fill=new FrameworkElementFactory(typeof(Border));
        fill.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);fill.SetValue(Border.CornerRadiusProperty,new CornerRadius(2));
        fill.SetValue(FrameworkElement.MarginProperty,new Thickness(0,1,0,1));fill.SetValue(UIElement.OpacityProperty,.4);
        fill.SetValue(FrameworkElement.TagProperty,SizeFillTag);fill.SetResourceReference(Border.BackgroundProperty,"Accent");
        var width=new MultiBinding{Converter=new Share(largest)};width.Bindings.Add(new Binding("Bytes"){TargetNullValue=0L});width.Bindings.Add(new Binding("ActualWidth"){Source=column});
        fill.SetBinding(FrameworkElement.WidthProperty,width);grid.AppendChild(fill);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Size"));
        text.SetValue(TextBlock.TextAlignmentProperty,TextAlignment.Right);text.SetValue(FrameworkElement.MarginProperty,new Thickness(4,1,4,1));
        text.SetValue(Typography.NumeralAlignmentProperty,FontNumeralAlignment.Tabular);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        grid.AppendChild(text);
        return new DataTemplate{VisualTree=grid};
    }

#if DEBUG
    static IEnumerable<DependencyObject> Walk(DependencyObject node)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var child=VisualTreeHelper.GetChild(node,i);yield return child;foreach(var inner in Walk(child))yield return inner;}
    }
    internal static (string Tone,Brush Fill,MaintenanceRow Row)[] DotsForVerification(DependencyObject table)=>
        Walk(table).OfType<Ellipse>().Where(e=>e.Tag is string).Select(e=>((string)e.Tag,e.Fill,e.DataContext as MaintenanceRow)).ToArray();
    internal static (double Width,double Inner,MaintenanceRow Row)[] FillsForVerification(DependencyObject table)=>
        Walk(table).OfType<Border>().Where(b=>SizeFillTag.Equals(b.Tag)).Select(b=>(b.Width,(VisualTreeHelper.GetParent(b) as FrameworkElement)?.Width??double.NaN,b.DataContext as MaintenanceRow)).ToArray();
    internal static double ExpectedFill(MaintenanceRow row,double inner,long largest)=>row.Bytes is long bytes&&bytes>0&&largest>0?Math.Max(2,inner*Math.Min(1,(double)bytes/largest)):0;
#endif
    internal static long Largest(ItemsControl table)=>(table.ItemsSource as System.Collections.IEnumerable)?.OfType<MaintenanceRow>().Select(r=>r.Bytes??0).DefaultIfEmpty().Max()??0;
}
