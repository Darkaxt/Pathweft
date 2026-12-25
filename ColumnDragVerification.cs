#if DEBUG
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FileExplorer;
public partial class MainWindow
{
    // COLS-09: a press on a Details column header reaches WPF's column-reorder logic, so a header can be
    // dragged to a new place. Before the fix the header's content took the press and no drag could start.
    internal async Task VerifyColumnDrag(string root,Action<bool,string> check)
    {
        await S1Verification.Navigate(Left,root);SetActive(Left);
        Left.SetView(PaneView.ViewMode.Details);Left.SetSort("Size",true);
        await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var presenter=PreviewChildren<GridViewHeaderRowPresenter>(Left.List).First();
        var headers=PreviewChildren<GridViewColumnHeader>(presenter).Where(h=>h.Column!=null).ToArray();
        var size=headers.Single(h=>h.Content is ColumnHeading{Text:"Size"});
        var sized=(ColumnHeading)size.Content;
        var arrow=PreviewChildren<TextBlock>(size).FirstOrDefault(t=>t.Text==sized.Arrow);
        check(sized.Arrow!=null&&arrow?.IsVisible==true&&headers.Where(h=>h!=size).All(h=>h.Content is not ColumnHeading{Arrow:not null}),"The sorted column's header still shows its direction arrow, and only that header");
        var caption=PreviewChildren<TextBlock>(size).First(t=>t.Text=="Size");
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var preparing=typeof(GridViewHeaderRowPresenter).GetField("_prepareDragging",flags);
        var source=typeof(GridViewHeaderRowPresenter).GetField("_draggingSrcHeader",flags);
        caption.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.MouseDownEvent,Source=caption});
        bool armed=(bool)preparing.GetValue(presenter)&&source.GetValue(presenter)==size;
        preparing.SetValue(presenter,false);if(size.IsMouseCaptured)size.ReleaseMouseCapture();
        check(armed,"A press on a column header's caption arms WPF's column drag for that header");
        check(((GridView)Left.List.View).AllowsColumnReorder,"Details columns allow reordering");
        Left.SetSort("Name",false);
    }
    // COLS-10: a double-click on a column's edge fits the column at once, and the width stays when the folder is read again.
    internal async Task VerifyColumnFit(string root,Action<bool,string> report)
    {
        var faults=new List<string>();void check(bool passed,string criterion){if(passed)report(true,criterion);else faults.Add(criterion);}
        string folder=System.IO.Path.Combine(root,"fit-columns"),other=System.IO.Path.Combine(root,"fit-other");
        System.IO.Directory.CreateDirectory(folder);System.IO.Directory.CreateDirectory(other);
        string longest="A made-up file with a rather long name [0100000000000000][v0][Base][Extra].nsp";
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder,longest),"x");
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder,"short.nsp"),"x");
        System.IO.File.WriteAllText(System.IO.Path.Combine(other,"short.txt"),"x");
        async Task Settle()=>await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Settings.ColumnWidths.Remove("Name");Settings.ColumnWidths.Remove("Modified");
        SetSinglePane(true);SetActive(Left);
        await S1Verification.Navigate(Left,folder);Left.SetView(PaneView.ViewMode.Details);await Settle();
        Thumb Edge(string caption)=>PreviewChildren<Thumb>(PreviewChildren<GridViewHeaderRowPresenter>(Left.List).First()).First(t=>t.TemplatedParent is GridViewColumnHeader{Column:not null} h&&(caption=="Name"?h.Column==Left.NameColumn:(h.Content as ColumnHeading)?.Text==caption));
        void Double(Thumb edge)=>edge.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Control.MouseDoubleClickEvent,Source=edge});
        async Task<double[]> Steps(GridViewColumn column,Thumb edge)
        {
            var steps=new List<double>();
            Double(edge);steps.Add(column.ActualWidth);
            await Settle();steps.Add(column.ActualWidth);
            Left.Refresh(force:true);await Task.Delay(1500);await Settle();steps.Add(column.ActualWidth);
            await S1Verification.Navigate(Left,other);await S1Verification.Navigate(Left,folder);await Settle();steps.Add(column.ActualWidth);
            return steps.ToArray();
        }
        string Told(double[] steps)=>string.Join(", ",steps.Select(s=>s.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture)));
        double Natural(string text){var block=new TextBlock{Text=text,FontFamily=Left.List.FontFamily,FontSize=Left.List.FontSize};block.Measure(new(double.PositiveInfinity,double.PositiveInfinity));return block.DesiredSize.Width;}
        double needed=Natural(longest)+24;
        Left.NameColumn.Width=200;Settings.ColumnWidths["Name"]=200;await Settle();
        var name=await Steps(Left.NameColumn,Edge("Name"));
        check(name.All(w=>w>=needed&&w<needed+40)&&name.Distinct().Count()==1&&Settings.ColumnWidths.GetValueOrDefault("Name")==name[0],
            $"COLS-10: a double-click on Name's edge fits the longest name at once and it stays (needs {needed:0.#}; {Told(name)})");
        var edge=Edge("Date modified");var modified=((GridViewColumnHeader)edge.TemplatedParent).Column;
        modified.Width=60;await Settle();
        var dates=await Steps(modified,edge);
        check(dates[0]>120&&dates.Distinct().Count()==1&&Settings.ColumnWidths.GetValueOrDefault("Modified")==dates[0],$"COLS-10: a double-click on another column's edge does the same ({Told(dates)})");
        // Name fills the pane until it is sized: the room another column gives or takes is Name's at once.
        Settings.ColumnWidths.Remove("Name");modified.Width=300;Left.NameColumn.Width=double.NaN;await Settle();
        double before=Left.NameColumn.ActualWidth+modified.ActualWidth;
        Double(Edge("Date modified"));
        check(Settings.ColumnWidths.ContainsKey("Name")||Math.Abs(Left.NameColumn.ActualWidth+modified.ActualWidth-before)<1.5,$"COLS-10: Name takes the room the fitted column gives back in the same step ({before:0.#}, {Left.NameColumn.ActualWidth+modified.ActualWidth:0.#})");
        Settings.ColumnWidths.Remove("Name");Settings.ColumnWidths.Remove("Modified");
        if(faults.Count>0)report(false,string.Join(" | ",faults));
    }
}
#endif
