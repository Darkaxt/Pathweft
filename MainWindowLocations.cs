using System.IO;

namespace FileExplorer;

public partial class MainWindow
{
    /// A folder or archive named elsewhere (a shortcut's target in the preview): opened in the active pane, the window
    /// brought back if it was minimized.
    internal void OpenLocation(string path)
    {
        Show();
        if(WindowState==System.Windows.WindowState.Minimized)WindowState=System.Windows.WindowState.Normal;
        if(Archive.IsArchiveName(path)&&BrowsedPath.Ask(()=>File.Exists(path),true)){active.NewTab();active.Navigate(path);}
        else OpenPath(active,path);
#if DEBUG
        if(!HiddenTrialPresentation.Enabled)
#endif
        {Activate();active.FocusList();}
    }

    /// An item shown selected in its folder: the tab already showing that folder, else a new one.
    internal void RevealItem(string path)
    {
        string parent=Path.GetDirectoryName(path.TrimEnd('\\'));
        if(string.IsNullOrEmpty(parent))return;
        string name=Path.GetFileName(path.TrimEnd('\\'));
        Show();if(WindowState==System.Windows.WindowState.Minimized)WindowState=System.Windows.WindowState.Normal;
        if(TabShowing(parent) is var (pane,index)){pane.ShowTab(index,name);SetActive(pane);}
        else{active.NewTab();active.Navigate(parent,name);}
#if DEBUG
        if(!HiddenTrialPresentation.Enabled)
#endif
        {Activate();active.FocusList();}
    }
}
