#if DEBUG
using System.IO;
using System.Reflection;
using System.Windows.Controls;
using FileExplorer.Preview;

namespace FileExplorer;
public partial class MainWindow
{
    // PREVIEW-BLEND: the real preview pane converts a Blender scene through the packaged
    // converter and renders it with F3D; files it cannot convert fall back with a reason.
    internal async Task VerifyBlendPreview(string root,Action<bool,string> check)
    {
        async Task Select(string path)
        {
            await S1Verification.Navigate(Left,Path.GetDirectoryName(path));SetActive(Left);
            Left.List.SelectedItem=Left.Items.Single(item=>item.Path.Equals(path,StringComparison.OrdinalIgnoreCase));ApplyPreview();
            await sidePreview.Completion;await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        string Fixture(string name)
        {
            string target=Path.Combine(root,name);
            using var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("FileExplorer.Fixtures."+name)!;
            using var file=File.Create(target);source.CopyTo(file);return target;
        }
        Settings.Preview=true;Settings.DisabledPreviewModules.Remove("f3d");ApplyPreview();
        check(BlendConverter.Available&&F3dViewer.SupportedExtensions.Contains(".blend"),"The packaged Blender converter is present and .blend files are offered to the 3D preview");
        string cube=Fixture("pathweft-cube.blend"),empty=Fixture("pathweft-no-mesh.blend"),broken=Path.Combine(root,"not-a-scene.blend");
        File.WriteAllBytes(broken,"BLENDER but not a Blender file"u8.ToArray());

        await Select(cube);
        var viewer=sidePreview.ViewerForVerification as F3dViewer;
        int drawn=viewer?.LastFrame is {} frame?Enumerable.Range(0,frame.Pixels.Length/4).Count(i=>frame.Pixels[i*4+3]>0):0;
        check(sidePreview.State=="ready"&&viewer!=null&&!viewer.ShowingBlendThumbnail&&drawn>1000,"A Blender scene is converted and rendered as an interactive 3D model in the actual preview");
        check(Directory.GetFiles(Path.Combine(DataFolder.Cache,"preview-blend"),"*.glb").Length>0,"The conversion is kept in the cache so the next selection does not convert again");
        sidePreview.Clear();await PreviewSession.DrainAsync();
        check(viewer!=null&&!viewer.WorkerAlive,"Leaving a converted Blender scene releases its renderer");

        await Select(empty);
        viewer=sidePreview.ViewerForVerification as F3dViewer;
        check(sidePreview.State=="ready"&&viewer?.ShowingBlendThumbnail==true&&PreviewChildren<TextBlock>(PreviewBody).Any(t=>t.Text.Contains("no mesh geometry")),"A Blender file without meshes explains why it cannot be shown instead of failing");
        await Select(broken);
        viewer=sidePreview.ViewerForVerification as F3dViewer;
        check(sidePreview.State=="ready"&&viewer?.ShowingBlendThumbnail==true&&PreviewChildren<TextBlock>(PreviewBody).Any(t=>t.Text.Contains("cannot be previewed")),"An unreadable .blend file shows the converter's reason instead of failing the preview");
        sidePreview.Clear();await PreviewSession.DrainAsync();
    }
}
#endif
