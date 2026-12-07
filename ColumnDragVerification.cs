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
}
#endif
