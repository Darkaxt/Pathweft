using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace FileExplorer;

internal sealed class PerformanceProcessRow : INotifyPropertyChanged
{
    internal ProcessMetric Sample;
    public int Pid=>Sample.Pid;
    public long Started=>Sample.Started;
    public string Process=>Sample.Process;
    public double Usage=>Sample.Usage;
    public double SortUsage=>Math.Round(Sample.Usage*2);
    public long Memory=>Sample.Memory;
    public string Percent=>Observed?Sample.Percent:"—";
    public string MemoryText=>Observed?Sample.MemoryText:"—";
    public bool Pinned {get;internal set;}
    public string Pin=>Pinned?"\uE718":"";
    public bool Observed {get;internal set;}=true;
    public string State=>(Observed?Pinned?"Pinned · live":"Live":"No current observation")+(Sample.ParentEnded==true?" · parent ended":"");
    // MONITOR-23: unknown handle counts sort below every observed count.
    public int Handles=>Sample.Handles??-1;
    public string HandlesText=>Observed&&Sample.Handles is {} held?held.ToString("N0",CultureInfo.CurrentCulture):"—";
    public string ParentMark=>Sample.ParentEnded==true?"parent ended":"";
    public Visibility ParentMarkVisibility=>Sample.ParentEnded==true?Visibility.Visible:Visibility.Collapsed;
    public string ExecutablePath {get;internal set;}="Reading…";
    public string CommandLine {get;internal set;}="Reading…";
    public string MetadataIssue {get;internal set;}
    public string PathTooltip=>MetadataIssue??ExecutablePath;
    public string CommandTooltip=>MetadataIssue??CommandLine;
    internal bool MetadataRequested;
    // Only administrators may read this row's metadata; read again once administrator view is on.
    internal bool MetadataDenied;
    public event PropertyChangedEventHandler PropertyChanged;
    // Issue #13: raise only the properties whose shown values changed. Refreshing every binding of a
    // realized row each sample re-reads unchanged cells and tooltips for a listening automation client.
    static readonly (string Name,Func<PerformanceProcessRow,object> Value)[] Shown=
    [
        (nameof(Pid),x=>x.Pid),(nameof(Started),x=>x.Started),(nameof(Process),x=>x.Process),(nameof(Usage),x=>x.Usage),
        (nameof(SortUsage),x=>x.SortUsage),(nameof(Memory),x=>x.Memory),(nameof(Percent),x=>x.Percent),(nameof(MemoryText),x=>x.MemoryText),
        (nameof(Pinned),x=>x.Pinned),(nameof(Pin),x=>x.Pin),(nameof(Observed),x=>x.Observed),(nameof(State),x=>x.State),
        (nameof(Handles),x=>x.Handles),(nameof(HandlesText),x=>x.HandlesText),(nameof(ParentMark),x=>x.ParentMark),
        (nameof(ParentMarkVisibility),x=>x.ParentMarkVisibility),(nameof(ExecutablePath),x=>x.ExecutablePath),(nameof(CommandLine),x=>x.CommandLine),
        (nameof(MetadataIssue),x=>x.MetadataIssue),(nameof(PathTooltip),x=>x.PathTooltip),(nameof(CommandTooltip),x=>x.CommandTooltip),
    ];
    object[] shown;
    internal PerformanceProcessRow(ProcessMetric sample){Sample=sample;shown=Array.ConvertAll(Shown,x=>x.Value(this));}
    internal void Notify()
    {
        var handler=PropertyChanged;
        for(int i=0;i<Shown.Length;i++)
        {
            object value=Shown[i].Value(this);
            if(Equals(value,shown[i]))continue;
            shown[i]=value;handler?.Invoke(this,new PropertyChangedEventArgs(Shown[i].Name));
        }
    }
}

/// MONITOR-28: a Drive or Folder I/O table row. A pinned process's rows stay above the others, and it keeps a row
/// while it has no I/O in the sample, as a pinned process stays in the CPU and RAM tables.
internal sealed record PerformanceIoTableRow(string Process,int Pid,long Started,string File,double Read,double Write,string ReadText,string WriteText,string TotalText,bool Pinned)
{
    public string Pin=>Pinned?"\uE718":"";
    public double Total=>Read+Write;
    public string ParentMark=>"";
    public Visibility ParentMarkVisibility=>Visibility.Collapsed;
}

internal sealed record PerformanceProcessMetadata(string ExecutablePath,string CommandLine,string Issue=null,bool Denied=false);
internal sealed record PerformanceProcessIdentity(int Pid,long Started);
internal sealed record PerformanceProcessMetadataEntry(int Pid,long Started,string ExecutablePath,string CommandLine);
internal static class PerformanceProcessMetadataReader
{
    // Documented local Win32_Process properties, queried only for visible
    // optional columns. Nothing is persisted and no privilege is requested.
    internal static Dictionary<(int Pid,long Started),PerformanceProcessMetadata> Read((int Pid,long Started)[] identities,CancellationToken cancel)
    {
        var result=new Dictionary<(int,long),PerformanceProcessMetadata>();
        var wanted=identities.ToLookup(x=>x.Pid);
        object locator=null,services=null,rows=null;
        try
        {
            locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true));
            services=((dynamic)locator).ConnectServer(".",@"root\cimv2");
            cancel.ThrowIfCancellationRequested();
            rows=((dynamic)services).ExecQuery("SELECT ProcessId,CreationDate,ExecutablePath,CommandLine FROM Win32_Process WHERE "+string.Join(" OR ",wanted.Select(x=>"ProcessId="+x.Key.ToString(CultureInfo.InvariantCulture))),"WQL",0);
            // SWbemObjectSet exposes ItemIndex, not a managed IEnumerable;
            // process properties belong to SWbemObject.Properties_.
            int count=Convert.ToInt32(((dynamic)rows).Count,CultureInfo.InvariantCulture);
            for(int index=0;index<count;index++)
            {
                cancel.ThrowIfCancellationRequested();object row=((dynamic)rows).ItemIndex(index);
                try
                {
                    int pid=Convert.ToInt32(Property(row,"ProcessId"),CultureInfo.InvariantCulture);
                    if(!wanted.Contains(pid))continue;
                    long? started=CreationTicks((string)Property(row,"CreationDate"));
                    foreach(var identity in wanted[pid])
                        if(started.HasValue&&started.Value/10==identity.Started/10)
                            result[identity]=new((string)Property(row,"ExecutablePath")??"Unavailable",(string)Property(row,"CommandLine")??"Unavailable");
                }
                finally{if(Marshal.IsComObject(row))Marshal.FinalReleaseComObject(row);}
            }
            // MONITOR-29: WMI withholds both values for any process of another account, even ones
            // Windows lets this user query (such as Windows Update's SetupHost); read those from the
            // process itself. The rest only administrators may read: say so instead of "Unavailable".
            foreach(var identity in identities)
            {
                cancel.ThrowIfCancellationRequested();
                if(result.TryGetValue(identity,out var known)&&known.ExecutablePath!="Unavailable"&&known.CommandLine!="Unavailable")continue;
                var (value,denied)=Native(identity.Pid,identity.Started);
                if(value!=null)result[identity]=known==null?value:new(known.ExecutablePath!="Unavailable"?known.ExecutablePath:value.ExecutablePath,known.CommandLine!="Unavailable"?known.CommandLine:value.CommandLine);
                else if(denied)result[identity]=new(NeedsAdministrator,NeedsAdministrator,DeniedReason,true);
            }
        }
        catch(Exception error)when(error is COMException or UnauthorizedAccessException or TypeLoadException)
        {foreach(var identity in identities)result.TryAdd(identity,new("Unavailable","Unavailable","Windows process metadata unavailable (0x"+error.HResult.ToString("X8")+"): "+error.Message));}
        finally
        {
            foreach(var value in new[]{rows,services,locator})if(value!=null&&Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);
        }
        return result;
    }
    internal const string NeedsAdministrator="Needs administrator view";
    internal const string DeniedReason="This process runs under another account (such as SYSTEM or a service), and Windows lets only administrators read its program file and command line. Turn on administrator view to show them.";
    // The administrator session's read of the same values (MONITOR-29); only processes that still have
    // the same identity are returned.
    internal static List<PerformanceProcessMetadataEntry> ReadElevated(PerformanceProcessIdentity[] identities,CancellationToken cancel)
    {
        var entries=new List<PerformanceProcessMetadataEntry>();
        foreach(var identity in identities)
        {
            cancel.ThrowIfCancellationRequested();
            if(Native(identity.Pid,identity.Started).Value is {} value)entries.Add(new(identity.Pid,identity.Started,value.ExecutablePath,value.CommandLine));
        }
        return entries;
    }
    // The program file and command line read from the process with the least access Windows offers
    // (PROCESS_QUERY_LIMITED_INFORMATION); null with Denied when Windows refuses that access.
    internal static (PerformanceProcessMetadata Value,bool Denied) Native(int pid,long started)
    {
        IntPtr process=OpenProcess(0x1000,false,pid);
        if(process==IntPtr.Zero)return (null,Marshal.GetLastWin32Error()==5);
        try
        {
            if(!GetProcessTimes(process,out long created,out _,out _,out _)||DateTime.FromFileTimeUtc(created).Ticks/10!=started/10)return (null,false);
            var name=new System.Text.StringBuilder(32768);int size=name.Capacity;
            string path=QueryFullProcessImageName(process,0,name,ref size)?name.ToString():null;
            string command=NativeCommandLine(process);
            return path==null&&command==null?(null,false):(new(path??"Unavailable",command??"Unavailable"),false);
        }
        finally{CloseHandle(process);}
    }
    // ProcessCommandLineInformation (60): a UNICODE_STRING followed by its text.
    static string NativeCommandLine(IntPtr process)
    {
        int length=4096;
        for(int attempt=0;attempt<2;attempt++)
        {
            IntPtr buffer=Marshal.AllocHGlobal(length);
            try
            {
                int status=NtQueryInformationProcess(process,60,buffer,length,out int needed);
                if(status is unchecked((int)0xC0000004) or unchecked((int)0xC0000023)&&needed>length){length=needed;continue;}
                if(status!=0)return null;
                int bytes=(ushort)Marshal.ReadInt16(buffer);IntPtr text=Marshal.ReadIntPtr(buffer,IntPtr.Size);
                return bytes==0||text==IntPtr.Zero?null:Marshal.PtrToStringUni(text,bytes/2);
            }
            finally{Marshal.FreeHGlobal(buffer);}
        }
        return null;
    }
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool QueryFullProcessImageName(IntPtr process,int flags,System.Text.StringBuilder name,ref int size);
    [DllImport("ntdll.dll")]static extern int NtQueryInformationProcess(IntPtr process,int information,IntPtr buffer,int length,out int returned);
    // WMI reports an empty property (a process that exited, or one whose path is hidden) as DBNull.
    internal static object Property(object row,string name)
    {
        object properties=null,property=null;
        try{properties=((dynamic)row).Properties_;property=((dynamic)properties).Item(name,0);object value=((dynamic)property).Value;return value is DBNull?null:value;}
        finally{foreach(var value in new[]{property,properties})if(value!=null&&Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);}
    }
    static long? CreationTicks(string value)
    {
        if(value?.Length!=25||!DateTime.TryParseExact(value[..21],"yyyyMMddHHmmss.ffffff",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)||!int.TryParse(value[22..],out int minutes))return null;
        return new DateTimeOffset(date,TimeSpan.FromMinutes(value[21]=='-'?-minutes:minutes)).UtcTicks;
    }
}

internal sealed partial class PerformancePanel
{
    readonly Button columnsButton=new(){Content="Columns",MinHeight=32};
    readonly ContextMenu processColumnsMenu=new();
    // CPU and RAM keep their own column choices.
    static Dictionary<string,bool> DefaultProcessColumns()=>new(){["Process"]=true,["Pid"]=true,["Percent"]=true,["MemoryText"]=true,["ExecutablePath"]=false,["CommandLine"]=false,["State"]=false,["HandlesText"]=false};
    readonly Dictionary<string,bool> cpuColumns=SavedProcessColumns(Settings.CpuProcessColumns),ramColumns=SavedProcessColumns(Settings.RamProcessColumns);
    static Dictionary<string,bool> SavedProcessColumns(string[] shown)
    {
        var columns=DefaultProcessColumns();if(shown==null)return columns;
        foreach(var key in columns.Keys.ToArray())columns[key]=key=="Process"||shown.Contains(key);
        return columns;
    }
    Dictionary<string,bool> processColumns=>selected==Ram?ramColumns:cpuColumns;
    // MONITOR-23: CPU and RAM share the live process table; CPU% is CPU-only and Handles RAM-only.
    static readonly (string Label,string Property,double Width)[] processColumnSet=[("Process","Process",170d),("PID","Pid",70d),("CPU","Percent",90d),("Working set","MemoryText",120d),("Executable path","ExecutablePath",340d),("Command line","CommandLine",480d),("Status","State",170d),("Handles","HandlesText",100d)];
    bool Offered(string property)=>property switch{"Percent"=>selected!=Ram,"HandlesText"=>selected==Ram,_=>true};
    readonly Button handleTypesButton=new(){Content="Handle types",MinHeight=32,Visibility=Visibility.Collapsed},endProcessButton=new(){Content="End process…",MinHeight=32,Visibility=Visibility.Collapsed},openDriveButton=new(){Content="Open drive I/O",Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Left};
    readonly StackPanel processPanel=new(){Visibility=Visibility.Collapsed,Margin=new(0,9,0,1)};
    readonly TextBlock processActionText=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new(0,3,0,0)};
    PerformanceHandleTypes handleTypes;bool handleReading;Task handleWork=Task.CompletedTask;
    PerformanceProcessRow PinnedTarget=>ReferenceEquals(table.ItemsSource,processItems)&&table.SelectedItem is PerformanceProcessRow {Pinned:true,Observed:true} row?row:null;
    readonly Dictionary<(int Pid,long Started),PerformanceProcessRow> processRows=new();
    readonly ObservableCollection<PerformanceProcessRow> processItems=new();
    readonly TextBox processFilter=new(){MinWidth=120,MaxWidth=300,ToolTip="Filter processes, PIDs and visible metadata"};
    readonly CancellationTokenSource metadataStopped=new();
    Task metadataWork=Task.CompletedTask,metadataRead=Task.CompletedTask;
    void BuildProcessControls()
    {
        columnsButton.SetResourceReference(StyleProperty,"AuxiliaryAction");
        AutomationProperties.SetName(columnsButton,"Choose process columns");
        AutomationProperties.SetName(processFilter,"Filter processes in the graph and table");
        processFilter.SetResourceReference(StyleProperty,"PerformanceFilter");
        processFilter.TextChanged+=(_,_)=>ProcessFilterChanged();
        var rowStyle=new Style(typeof(ListViewItem),table.TryFindResource(typeof(ListViewItem)) as Style);
        rowStyle.Setters.Add(new Setter(AutomationProperties.ItemStatusProperty,new Binding("State")));
        table.ItemContainerStyle=rowStyle;
        // Issue #13: a row moved by a live sample reuses a row container instead of building a new one,
        // so a listening UI Automation client sees far fewer structure changes (rows keep their identity).
        VirtualizingPanel.SetVirtualizationMode(table,VirtualizationMode.Recycling);
        // A moved row's container leaves the panel and re-enters it, and its cells' automation peers are
        // rebuilt (one ChildAdded and one Name change per cell). Realizing only the visible rows, not a
        // page of off-screen rows on each side, keeps moves among unseen rows free of that rebuild.
        VirtualizingPanel.SetCacheLengthUnit(table,VirtualizationCacheLengthUnit.Item);
        VirtualizingPanel.SetCacheLength(table,new VirtualizationCacheLength(0));
        foreach(var (label,property,_) in processColumnSet)
        {
            var item=new MenuItem{Header=label,Tag=property,IsCheckable=true,IsChecked=processColumns[property],IsEnabled=property!="Process",StaysOpenOnClick=true};
            // The application's menu template shows the tick in the icon's place (MENU-12).
            item.Click+=(_,_)=>
            {
                processColumns[property]=item.IsChecked;
                var shown=processColumns.Where(x=>x.Value).Select(x=>x.Key).ToArray();
                if(selected==Ram)Settings.RamProcessColumns=shown;else Settings.CpuProcessColumns=shown;Settings.Save();
                ConfigureTable();RefreshProcessRows(monitor.Details);
            };
            processColumnsMenu.Items.Add(item);
        }
        columnsButton.Click+=(_,_)=>{processColumnsMenu.PlacementTarget=columnsButton;processColumnsMenu.Placement=PlacementMode.Bottom;processColumnsMenu.IsOpen=true;};
        foreach(var button in new[]{handleTypesButton,endProcessButton,openDriveButton})button.SetResourceReference(StyleProperty,"AuxiliaryAction");
        handleTypesButton.ToolTip="Count the pinned process's handles by type (read once, on demand)";
        endProcessButton.ToolTip="End the pinned process after confirmation; its PID and start time are rechecked first";
        openDriveButton.ToolTip="Most handles are files: open Drive I/O for the current folder's drive to see which files are read or written";
        handleTypesButton.Click+=(_,_)=>ShowHandleTypes();endProcessButton.Click+=(_,_)=>EndPinnedProcess();openDriveButton.Click+=(_,_)=>Select(Drive);
        table.SelectionChanged+=(_,_)=>UpdateProcessActions();
        var rowMenu=new ContextMenu();var pin=new MenuItem{Header="Pin / unpin process"};rowMenu.Items.Add(pin);
        var history=new MenuItem{Header="Inspect app history"};rowMenu.Items.Add(history);
        history.Click+=(_,_)=>
        {
            if(table.SelectedItem is not PerformanceProcessRow row)return;
            processFilter.Text=row.Process;filterDelay.Stop();SetView(2);
        };
        pin.Click+=(_,_)=>{if(table.SelectedItem is PerformanceIoTableRow io)ToggleIoPin(io);else ToggleProcessPin(table.SelectedItem as PerformanceProcessRow);};
        rowMenu.Opened+=(_,_)=>{pin.IsEnabled=table.SelectedItem is PerformanceProcessRow or PerformanceIoTableRow;history.IsEnabled=table.SelectedItem is PerformanceProcessRow;};
        table.ContextMenu=rowMenu;
        // As in Task Manager: right-clicking the header row chooses columns; blank space offers nothing.
        table.ContextMenuOpening+=(_,e)=>
        {
            if(!ReferenceEquals(table.ItemsSource,processItems)||e.OriginalSource is not DependencyObject source)return;
            for(var node=source;node!=null&&!ReferenceEquals(node,table);node=VisualTreeHelper.GetParent(node))
            {
                if(node is GridViewHeaderRowPresenter or GridViewColumnHeader)
                {
                    e.Handled=true;processColumnsMenu.PlacementTarget=table;processColumnsMenu.Placement=PlacementMode.MousePoint;processColumnsMenu.IsOpen=true;return;
                }
                if(node is ListViewItem)return;
            }
            e.Handled=true;
        };
        table.AddHandler(Mouse.MouseUpEvent,new MouseButtonEventHandler((_,e)=>
        {
            if(e.ChangedButton!=MouseButton.Left)return;
            var content=(ItemsControl.ContainerFromElement(table,e.OriginalSource as DependencyObject) as ListViewItem)?.Content;
            if(content is PerformanceProcessRow row)ToggleProcessPin(row);else if(content is PerformanceIoTableRow io)ToggleIoPin(io);
        }),true);
        table.PreviewKeyDown+=(_,e)=>{if(e.Key!=Key.Space)return;if(table.SelectedItem is PerformanceProcessRow row){ToggleProcessPin(row);e.Handled=true;}else if(table.SelectedItem is PerformanceIoTableRow io){ToggleIoPin(io);e.Handled=true;}};
        table.ToolTip="Click a process or press Space to pin/unpin it above the live list.";
    }
    void BuildProcessHeader(StackPanel title)
    {
        processActionText.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        AutomationProperties.SetName(processPanel,"Memory and process action details");
        BuildRamSummary(processPanel);processPanel.Children.Add(processActionText);BuildHandlePanel(processPanel);processPanel.Children.Add(openDriveButton);title.Children.Add(processPanel);
    }
    void UpdateProcessActions()
    {
        bool live=!Historical&&selected is Cpu or Ram;var target=PinnedTarget;
        processPanel.Visibility=endProcessButton.Visibility=live?Visibility.Visible:Visibility.Collapsed;
        handleTypesButton.Visibility=live&&selected==Ram?Visibility.Visible:Visibility.Collapsed;
        ramSummary.Visibility=selected==Ram?Visibility.Visible:Visibility.Collapsed;
        handleTypesButton.IsEnabled=endProcessButton.IsEnabled=target!=null&&!handleReading;
        // The breakdown belongs to one exact identity; drop it once another process is pinned.
        if(handleTypes!=null&&!handleReading&&(selected!=Ram||target==null||target.Pid!=handleTypes.Pid||target.Started!=handleTypes.Started))
        {handleTypes=null;openDriveButton.Visibility=handlePanel.Visibility=Visibility.Collapsed;}
        string actions=selected==Ram?"inspect its handle types or end it":"end it";
        // The how-to is a tooltip, not a line that pushes the page down when Right now opens (owner: no blurbs of text).
        if(!handleReading)processActionText.Text=target==null?"":$"Pinned {target.Process} (PID {target.Pid}) · actions apply to this exact process start.";
        processActionText.Visibility=string.IsNullOrEmpty(processActionText.Text)?Visibility.Collapsed:Visibility.Visible;
        endProcessButton.ToolTip=target==null?"Click a process to pin it, then end it.":"End the pinned process after confirmation; its PID and start time are rechecked first";
        handleTypesButton.ToolTip=target==null?"Click a process to pin it, then inspect its handle types.":"Count the pinned process's handles by type (read once, on demand)";
        ToolTipService.SetShowOnDisabled(endProcessButton,true);ToolTipService.SetShowOnDisabled(handleTypesButton,true);
        if(selected==Ram)ShowRamSummary(RamForVerification??monitor.Latest?.Ram);
    }
    async void ShowHandleTypes()
    {
        if(PinnedTarget is not {} row||handleReading)return;
        handleReading=true;openDriveButton.Visibility=handlePanel.Visibility=Visibility.Collapsed;processActionText.Text=$"Reading handle types for {row.Process} (PID {row.Pid})…";UpdateProcessActions();
        try
        {
            var work=Task.Run(()=>PerformanceProcessControl.HandleTypes(row.Pid,row.Started,metadataStopped.Token),metadataStopped.Token);handleWork=work;
            var types=await work;if(disposed)return;
            handleTypes=types;handleMoreOpen=false;ShowHandlePanel(row.Process,types);
            openDriveButton.Visibility=types.Dominant=="File"?Visibility.Visible:Visibility.Collapsed;
        }
        catch(OperationCanceledException)when(metadataStopped.IsCancellationRequested){}
        catch(OutOfMemoryException){handleTypes=new(row.Pid,row.Started,[],0,"Not enough memory to read the system handle table");if(!disposed)ShowHandlePanel(row.Process,handleTypes);}
        finally{handleReading=false;if(!disposed)UpdateProcessActions();}
    }
    void EndPinnedProcess()
    {
        if(PinnedTarget is not {} row)return;
        string question=$"End {row.Process} (PID {row.Pid})?\n\nUnsaved work in that process is lost. Pathweft first rechecks the PID and start time and refuses if the PID now belongs to another process.";
        if(MessageBox.Show(Window.GetWindow(this),question,"End process",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        // Explicit result: a refusal is shown; an ended process becomes "No current observation" on the next sample.
        if(PerformanceProcessControl.End(row.Pid,row.Started) is {} issue)MessageBox.Show(Window.GetWindow(this),issue,"End process",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    // MONITOR-23 parent-ended marker: a small badge at the end of the Process cell, apart from the name
    // (which trims first); the Status column and item status repeat it.
    internal static DataTemplate ProcessCell(string pin)
    {
        var body=new FrameworkElementFactory(typeof(DockPanel));body.SetValue(DockPanel.LastChildFillProperty,true);
        if(pin!=null)
        {
            var glyph=new FrameworkElementFactory(typeof(TextBlock));glyph.SetValue(TextBlock.FontFamilyProperty,new System.Windows.Media.FontFamily("Segoe Fluent Icons"));glyph.SetValue(TextBlock.FontSizeProperty,11d);glyph.SetValue(FrameworkElement.WidthProperty,18d);glyph.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);glyph.SetBinding(TextBlock.TextProperty,new Binding(pin));glyph.SetValue(DockPanel.DockProperty,Dock.Left);body.AppendChild(glyph);
        }
        var badge=new FrameworkElementFactory(typeof(Border));badge.SetValue(DockPanel.DockProperty,Dock.Right);badge.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));badge.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        badge.SetResourceReference(Border.BackgroundProperty,Appearance.ResourceKey("#14FFFFFF"));badge.SetResourceReference(Border.BorderBrushProperty,Appearance.ResourceKey("#2EFFFFFF"));
        badge.SetValue(Border.PaddingProperty,new Thickness(5,0,5,1));badge.SetValue(FrameworkElement.MarginProperty,new Thickness(8,0,0,0));badge.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        badge.SetBinding(UIElement.VisibilityProperty,new Binding("ParentMarkVisibility"));badge.SetValue(FrameworkElement.ToolTipProperty,"The process that started this one has exited (PID reuse checked by start time)");
        var mark=new FrameworkElementFactory(typeof(TextBlock));mark.SetBinding(TextBlock.TextProperty,new Binding("ParentMark"));mark.SetValue(TextBlock.FontSizeProperty,10.5d);mark.SetResourceReference(TextBlock.ForegroundProperty,"Muted");badge.AppendChild(mark);body.AppendChild(badge);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Process"));text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);body.AppendChild(text);
        return new DataTemplate{VisualTree=body};
    }
    void ConfigureProcessTable(GridView view)
    {
        foreach(MenuItem item in processColumnsMenu.Items){item.Visibility=Offered((string)item.Tag)?Visibility.Visible:Visibility.Collapsed;item.IsChecked=processColumns[(string)item.Tag];}
        foreach(var (label,property,width) in processColumnSet)
        {
            if(!processColumns[property]||!Offered(property))continue;
            var column=new GridViewColumn{Header=new GridViewColumnHeader{Content=label,Tag=property},Width=width};
            if(property=="Process")
            {
                column.CellTemplate=ProcessCell("Pin");
            }
            else column.DisplayMemberBinding=new Binding(property);
            if(property is "ExecutablePath" or "CommandLine")
            {
                column.DisplayMemberBinding=null;var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(property));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding(property=="ExecutablePath"?"PathTooltip":"CommandTooltip"));text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);column.CellTemplate=new DataTemplate{VisualTree=text};
            }
            view.Columns.Add(column);
        }
    }
    readonly HashSet<(int Pid,long Started)> ioPins=new();int ioPinChanges;
    void ToggleIoPin(PerformanceIoTableRow row)
    {
        if(row==null)return;
        if(ioPins.Remove((row.Pid,row.Started)))ioPinNames.Remove((row.Pid,row.Started));else{ioPins.Add((row.Pid,row.Started));ioPinNames[(row.Pid,row.Started)]=row.Process;}
        ioPinChanges++;
        // paused, the rows shown are pinned again; live, the next refresh shows them
        if(paused&&rowsSource is IoReport shownReport){ShowRows(shownReport,$"{selected}|{ioPinChanges}",()=>IoTableRows(shownReport.Rows));SortRows();}else Refresh();
        if(table.Items.Cast<object>().FirstOrDefault(x=>x is PerformanceIoTableRow r&&r.Pid==row.Pid&&r.Started==row.Started) is {} first){table.SelectedItem=first;table.ScrollIntoView(first);}
    }
    /// The I/O sample as table rows: pinned processes first (a row saying so while they have no I/O), then the rest.
    PerformanceIoTableRow[] IoTableRows(IoRow[] rows)
    {
        rows??=[];
        static string Rate(double bytes)=>MainWindow.Fmt((long)Math.Max(0,bytes))+"/s";
        PerformanceIoTableRow Row(IoRow x,bool pinned)=>new(x.Process,x.Pid,x.ProcessStarted,x.File,x.Read,x.Write,Rate(x.Read),Rate(x.Write),Rate(x.Total),pinned);
        var shown=new List<PerformanceIoTableRow>();
        foreach(var pin in ioPins.OrderBy(x=>x.Pid))
        {
            var own=rows.Where(x=>x.Pid==pin.Pid&&x.ProcessStarted==pin.Started).ToArray();
            if(own.Length>0)shown.AddRange(own.Select(x=>Row(x,true)));
            else
            {
                shown.Add(new(ioPinNames.GetValueOrDefault(pin,"PID "+pin.Pid),pin.Pid,pin.Started,"No I/O in this sample",0,0,"—","—","—",true));
            }
        }
        shown.AddRange(rows.Where(x=>!ioPins.Contains((x.Pid,x.ProcessStarted))).Select(x=>Row(x,false)));
        return shown.ToArray();
    }
    readonly Dictionary<(int Pid,long Started),string> ioPinNames=new();
    void ToggleProcessPin(PerformanceProcessRow row)
    {
        if(row==null)return;row.Pinned=!row.Pinned;row.Notify();SortRows(true);UpdateProcessActions();
        if(row.Pinned)table.ScrollIntoView(row);
    }
    ProcessMetric[] appliedSamples;
    void RefreshProcessRows(ProcessMetric[] samples)
    {
        // MONITOR-26: the counter sample also refreshes the panel; an unchanged process
        // sample leaves the rows, their bindings and the table untouched.
        if(ReferenceEquals(samples,appliedSamples)&&ReferenceEquals(table.ItemsSource,processItems))return;
        appliedSamples=samples;
        var observed=samples.Select(x=>(x.Pid,x.Started)).ToHashSet();
        foreach(var key in processRows.Keys.Where(key=>!observed.Contains(key)).ToArray())
        {
            var row=processRows[key];if(row.Pinned){row.Observed=false;row.Notify();}else processRows.Remove(key);
        }
        foreach(var sample in samples)
        {
            var key=(sample.Pid,sample.Started);
            if(!processRows.TryGetValue(key,out var row))processRows[key]=row=new(sample);
            // An identical sample (record equality covers every shown value) leaves the row quiet.
            else if(!row.Observed||row.Sample!=sample){row.Sample=sample;row.Observed=true;row.Notify();}
        }
        // Keep stable row objects and the selected identity across sampler ticks.
        var selection=table.SelectedItem as PerformanceProcessRow;
        var rows=processRows.Values.ToArray();var wanted=rows.ToHashSet();
        // SysOptimizer UpdateProcessRows: preserve containers while membership
        // changes instead of replacing the entire ItemsSource every tick.
        for(int i=processItems.Count-1;i>=0;i--)if(!wanted.Contains(processItems[i]))processItems.RemoveAt(i);
        var present=processItems.ToHashSet();foreach(var row in rows)if(present.Add(row))processItems.Add(row);
        if(!ReferenceEquals(table.ItemsSource,processItems))table.ItemsSource=processItems;
        if(selection!=null&&wanted.Contains(selection))table.SelectedItem=selection;
        SortRows();OrderProcessItems();LoadProcessMetadata();
    }
    void LoadProcessMetadata()
    {
        if(disposed||!Showing||selected is not (Cpu or Ram)||Historical||(!processColumns["ExecutablePath"]&&!processColumns["CommandLine"])||!metadataWork.IsCompleted)return;
        bool elevated=AdministratorSession.Available;
        var pending=processRows.Where(x=>x.Value.Observed&&(!x.Value.MetadataRequested||elevated&&x.Value.MetadataDenied)).Select(x=>x.Key).ToArray();
        if(pending.Length==0)return;
        foreach(var key in pending){processRows[key].MetadataRequested=true;processRows[key].MetadataDenied=false;}
        metadataWork=ResolveProcessMetadata(pending);
    }
    async Task ResolveProcessMetadata((int Pid,long Started)[] identities)
    {
        try
        {
            var read=Task.Run(()=>PerformanceProcessMetadataReader.Read(identities,metadataStopped.Token),metadataStopped.Token);metadataRead=read;
            var result=await read;
            if(disposed)return;
            var denied=result.Where(x=>x.Value.Denied).Select(x=>new PerformanceProcessIdentity(x.Key.Pid,x.Key.Started)).ToArray();
            if(denied.Length>0&&AdministratorSession.Available)
            {
                try
                {
                    if(await ElevatedReads.Read("process-metadata",metadataStopped.Token,System.Text.Json.JsonSerializer.Serialize(denied)) is {} json)
                        foreach(var entry in System.Text.Json.JsonSerializer.Deserialize<List<PerformanceProcessMetadataEntry>>(json)??[])
                            result[(entry.Pid,entry.Started)]=new(entry.ExecutablePath,entry.CommandLine);
                }
                catch(Exception error)when(ElevatedReads.Expected(error)){}
                if(disposed)return;
            }
            foreach(var key in identities)if(processRows.TryGetValue(key,out var row))
            {
                var value=result.GetValueOrDefault(key,new("Process exited or identity unavailable","Process exited or identity unavailable"));
                row.ExecutablePath=value.ExecutablePath;row.CommandLine=value.CommandLine;row.MetadataIssue=value.Issue;row.MetadataDenied=value.Denied&&!AdministratorSession.Available;row.Notify();
            }
        }
        catch(OperationCanceledException)when(metadataStopped.IsCancellationRequested){}
    }
}
