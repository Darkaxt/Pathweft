#if DEBUG
namespace FileExplorer;

using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Preview;

// PREVIEW-53: a preview that takes long says which step it waits on, offers Try again and logs its steps. The load is
// held at its first step by a verification hook; the picture is a fixture in the verification root.
public partial class MainWindow
{
    internal async Task VerifyPreviewTiming153(string root, Action<bool,string> check)
    {
        string png=Path.Combine(root,"timing153.png");
        var pixels=BitmapSource.Create(4,4,96,96,PixelFormats.Bgra32,null,new byte[4*4*4],16);
        using(var file=File.Create(png)){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(pixels));encoder.Save(file);}
        if(File.Exists(PreviewSession.TimingLog))File.Delete(PreviewSession.TimingLog);
        // The verification hook holds every preview, the other pane's too, so only the fixture's own lines count.
        string[] Lines()=>File.Exists(PreviewSession.TimingLog)?File.ReadAllLines(PreviewSession.TimingLog).Where(l=>l.Contains(": timing153.png [")).ToArray():[];
        string LastLog()=>Lines().LastOrDefault()??"";
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var saturate=new ManualResetEventSlim();
        try
        {
            await S1Verification.Navigate(Left,root);SetActive(Left);Settings.Preview=true;ApplyPreview();
            PreviewSession.StepDelayForVerification=()=>gate.Task;
            Left.List.SelectedItem=Left.Items.Single(e=>e.Path.Equals(png,StringComparison.OrdinalIgnoreCase));ApplyPreview();
            await Task.Delay(PreviewSession.SlowAfterMs+1500);
            var text=sidePreview.SlowTextForVerification;
            check(sidePreview.State=="loading"&&text!=null&&text.StartsWith("Still loading… ")&&text.Contains("Waiting for: starting")&&sidePreview.SlowChipShownForVerification&&sidePreview.TryAgainForVerification is {IsVisible:true},
                "PREVIEW-53, PREVIEW-57 a preview still loading after 3 s shows a timer chip and the step it waits on, with Try again: "+text);
            var still=LastLog();
            check(still.Contains("still loading after ")&&still.Contains("timing153.png")&&still.Contains("steps: starting at ")&&still.Contains("worker threads: "),
                "PREVIEW-53 the slow load is logged once with its steps and the worker threads: "+still);
            var held=sidePreview.Generation;
            sidePreview.TryAgainForVerification.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
            check(sidePreview.Generation>held&&sidePreview.State=="loading"&&sidePreview.SlowTextForVerification==null,"PREVIEW-53 Try again starts the preview over, showing Loading preview again");
            await Task.Delay(1200);
            PreviewSession.StepDelayForVerification=null;gate.SetResult();
            await sidePreview.Completion;
            var done=LastLog();
            check(sidePreview.State=="ready"&&sidePreview.ModuleId=="image"&&done.Contains("ready after ")&&done.Contains("choosing a viewer (waiting for a worker thread) at ")&&done.Contains("checking Images at ")&&done.Contains("rendering (Images) at ")&&done.Contains("[image]"),
                "PREVIEW-53 the load that finishes after more than a second logs every step, the wait for a worker thread included: "+done);
            int lines=Lines().Length;
            Left.List.SelectedItem=null;ApplyPreview();Left.List.SelectedItem=Left.Items.Single(e=>e.Path.Equals(png,StringComparison.OrdinalIgnoreCase));ApplyPreview();
            await sidePreview.Completion;
            check(sidePreview.State=="ready"&&Lines().Length==lines,"PREVIEW-53 a quick preview is not logged");

            // PREVIEW-55 (#49): the shared worker pool filled with blocked work (more items than it runs at once, so the
            // rest queue while it adds threads slowly); the preview still loads at once.
            int blocked=Environment.ProcessorCount*4+64;
            for(int i=0;i<blocked;i++)ThreadPool.UnsafeQueueUserWorkItem(_=>saturate.Wait(),null);
            int queued=(int)ThreadPool.PendingWorkItemCount;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            Left.List.SelectedItem=null;ApplyPreview();Left.List.SelectedItem=Left.Items.Single(e=>e.Path.Equals(png,StringComparison.OrdinalIgnoreCase));ApplyPreview();
            var loaded=sidePreview.Completion;
            // the timer behind Task.Delay also needs a pool thread, so the measured time decides, not the delay
            await Task.WhenAny(loaded,Task.Delay(5000));
            long ms=watch.ElapsedMilliseconds;
            saturate.Set();
            await loaded;
            check(queued>0&&ms<1000&&sidePreview.State=="ready"&&sidePreview.ModuleId=="image",
                $"PREVIEW-55 with the shared worker pool full ({queued} work items queued behind blocked threads) a picture preview is ready in {ms} ms, within a second");
        }
        finally
        {
            saturate.Set();
            PreviewSession.StepDelayForVerification=null;gate.TrySetResult();
            Left.List.SelectedItem=null;ApplyPreview();
        }
    }
}
#endif
