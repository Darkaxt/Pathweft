using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using Shape = System.Windows.Shapes.Shape;
using UniformGrid = System.Windows.Controls.Primitives.UniformGrid;
using Typography = System.Windows.Documents.Typography;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    // #46 item 4: the drive's health as a strip: name with a coloured health pill, life and temperature bars, and tiles.
    readonly Border driveHealthPanel=new(){Visibility=Visibility.Collapsed,Margin=new(0,9,0,1),CornerRadius=new(6),BorderThickness=new(1),Padding=new(10,8,10,8),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=360};
    readonly TextBlock driveName=new(){FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
    readonly Border drivePill=new(){CornerRadius=new(4),Padding=new(7,2,7,2),Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    readonly Ellipse drivePillDot=new(){Width=7,Height=7,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock drivePillText=new(){FontSize=11};
    readonly Grid driveMeters=new(){Margin=new(0,8,0,0)};
    readonly (TextBlock Label,ProgressBar Bar,TextBlock Value) driveLife=DriveMeter("Life remaining"),driveTemp=DriveMeter("Temperature");
    readonly UniformGrid driveTiles=new(){Rows=1,Margin=new(0,6,-6,0)};
    readonly TextBlock driveFacts=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new(0,6,0,0)};
    readonly Button drivePermission=new(){Content="Use administrator access",Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,6,0,0)};
    DriveHealth driveHealth;uint? healthDisk;bool healthElevated,healthReading;DateTimeOffset healthAt;
    Task healthWork=Task.CompletedTask;
    static (TextBlock,ProgressBar,TextBlock) DriveMeter(string label)
    {
        var caption=new TextBlock{Text=label,FontSize=11,Margin=new(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};caption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        var bar=new ProgressBar{Height=5,Minimum=0,Maximum=1,VerticalAlignment=VerticalAlignment.Center};
        var value=new TextBlock{FontSize=11,Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};value.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        Typography.SetNumeralAlignment(value,FontNumeralAlignment.Tabular);
        AutomationProperties.SetName(bar,label);return (caption,bar,value);
    }
    void BuildDriveHeader(StackPanel title)
    {
        driveHealthPanel.SetResourceReference(Border.BackgroundProperty,"CardBackground");driveHealthPanel.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        drivePill.SetResourceReference(Border.BackgroundProperty,"Palette.14FFFFFF");drivePillText.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        driveName.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        drivePill.Child=new StackPanel{Orientation=Orientation.Horizontal,Children={drivePillDot,drivePillText}};
        var header=new DockPanel();DockPanel.SetDock(drivePill,Dock.Right);header.Children.Add(drivePill);header.Children.Add(driveName);
        driveMeters.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});driveMeters.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=140});driveMeters.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        int row=0;
        foreach(var (label,bar,value) in new[]{driveLife,driveTemp})
        {
            driveMeters.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            label.Margin=new(0,row==0?0:5,10,0);bar.Margin=new(0,row==0?0:5,0,0);value.Margin=new(10,row==0?0:5,0,0);
            Grid.SetRow(label,row);Grid.SetRow(bar,row);Grid.SetRow(value,row);Grid.SetColumn(bar,1);Grid.SetColumn(value,2);
            driveMeters.Children.Add(label);driveMeters.Children.Add(bar);driveMeters.Children.Add(value);row++;
        }
        driveFacts.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        drivePermission.SetResourceReference(StyleProperty,"AuxiliaryAction");
        driveHealthPanel.Child=new StackPanel{Children={header,driveMeters,driveTiles,driveFacts,drivePermission}};
        AutomationProperties.SetName(driveHealthPanel,"Current physical drive health");
        drivePermission.Click+=async(_,_)=>
        {
            drivePermission.IsEnabled=false;
            try{if(await AdministratorSession.Enable()){healthAt=default;Refresh();}}
            finally{drivePermission.IsEnabled=true;}
        };
        title.Children.Add(driveHealthPanel);
    }
    static string HealthBrush(string level)=>level switch{"bad"=>"TransferError","warn"=>"TransferWarn","ok"=>"NetworkAllowed",_=>"Muted"};
    static string LifeBrush(double life)=>life<=5?"TransferError":life<=10?"TransferWarn":"NetworkAllowed";
    static string TempBrush(double temp,double limit)=>temp>=limit?"TransferError":temp>=limit-10?"TransferWarn":"NetworkAllowed";
    void ShowDriveHealth(DriveHealth health)
    {
        drivePill.Visibility=Visibility.Visible;
        var (text,level)=health?.Status??("Reading health…","none");
        drivePillText.Text=text;drivePillDot.SetResourceReference(Shape.FillProperty,HealthBrush(level));
        driveName.Text=health?.Name??$"Physical drive {diskNumber}";
        bool life=health?.LifePercent is not null,temp=health?.TempC is not null;
        driveLife.Label.Visibility=driveLife.Bar.Visibility=driveLife.Value.Visibility=life?Visibility.Visible:Visibility.Collapsed;
        driveTemp.Label.Visibility=driveTemp.Value.Visibility=temp?Visibility.Visible:Visibility.Collapsed;
        driveTemp.Bar.Visibility=temp&&health.WarnTempC is not null?Visibility.Visible:Visibility.Hidden;
        driveMeters.Visibility=life||temp?Visibility.Visible:Visibility.Collapsed;
        if(life)
        {
            double value=health.LifePercent.Value;
            driveLife.Bar.Value=Math.Clamp(value/100,0,1);driveLife.Bar.SetResourceReference(Control.ForegroundProperty,LifeBrush(value));driveLife.Value.Text=$"{value:0}%";
        }
        if(temp)
        {
            double value=health.TempC.Value;
            if(health.WarnTempC is {} limit&&limit>0)
            {
                driveTemp.Bar.Value=Math.Clamp(value/limit,0,1);driveTemp.Bar.SetResourceReference(Control.ForegroundProperty,TempBrush(value,limit));
                driveTemp.Value.Text=$"{value:0.#}°C · warns at {limit:0.#}°C";
            }
            else driveTemp.Value.Text=$"{value:0.#}°C";
        }
        driveTiles.Children.Clear();
        if(health?.PowerOnHours is {} hours)driveTiles.Children.Add(StatTile($"{hours:N0} h","powered on",null));
        if(health?.WrittenTB is {} written)driveTiles.Children.Add(StatTile($"{written:0.##} TB","written",null));
        // THERM-37: the lifetime media error count, and the rise since Pathweft first saw the drive (the baseline).
        if(health?.MediaErrors is {} media)driveTiles.Children.Add(StatTile($"{media:N0}","media errors",media>0?"TransferWarn":null));
        if(health?.Errors is {Rise:>0} risen)driveTiles.Children.Add(StatTile($"+{risen.Rise:N0}",$"since {risen.BaselineAt.ToLocalTime():d}","TransferError"));
        if(health?.WindowsHealth is {} windows)driveTiles.Children.Add(StatTile(windows,"Windows Storage",windows switch{"Healthy"=>"NetworkAllowed","Warning"=>"TransferWarn","Unhealthy"=>"TransferError",_=>null}));
        driveTiles.Visibility=driveTiles.Children.Count>0?Visibility.Visible:Visibility.Collapsed;
        bool details=life||temp||driveTiles.Children.Count>0;
        driveFacts.Text=health?.Errors is {} tracked?ErrorHistory(tracked):health==null||details?"":health.PermissionRequired?"Additional health details require administrator access.":health.Issue??"This device does not expose additional health details through Windows.";
        driveFacts.Visibility=driveFacts.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        driveHealthPanel.ToolTip=health==null?null:$"Physical drive {health.Disk} · {health.Source??"Windows Storage"} · {health.Observed.ToLocalTime():G}"+(health.Issue==null?"":"\n"+health.Issue)+"\nCurrent health; independent of the activity timeline. TB uses decimal bytes. All partitions on this physical unit contribute to I/O.";
    }
    // THERM-37: the tracked count's last check, its baseline and its latest changes, kept apart from the SMART status pill.
    internal static string ErrorHistory(FileExplorer.Thermals.DriveTracking t)=>string.Join(" · ",new[]{
        $"Media errors last checked {t.LastAt.ToLocalTime():g}",
        $"{t.Baseline:N0} when first seen on {t.BaselineAt.ToLocalTime():d} (earlier errors are history, not a new incident)",
        t.UnavailableAt is {} gone?$"not readable at {gone.ToLocalTime():g}":null}
        .Concat(t.Events.TakeLast(3).Select(e=>e.Kind=="increase"?$"{e.At.ToLocalTime():g}: {e.From:N0} → {e.To:N0} (+{e.To-e.From:N0})"
            :$"{e.At.ToLocalTime():g}: the count fell from {e.From:N0} to {e.To:N0}; new baseline"))
        .Where(s=>s!=null));
    // A figure over its caption, used by the drive strip and the firewall rules report.
    static Border StatTile(string value,string label,string brush)
    {
        var figure=new TextBlock{Text=value,FontSize=15,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
        figure.SetResourceReference(TextBlock.ForegroundProperty,brush??"Palette.E8EEF6");Typography.SetNumeralAlignment(figure,FontNumeralAlignment.Tabular);
        var caption=new TextBlock{Text=label,FontSize=11};caption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        var tile=new Border{CornerRadius=new(4),Padding=new(8,4,8,5),Margin=new(0,0,6,0),Child=new StackPanel{Children={figure,caption}}};
        tile.SetResourceReference(Border.BackgroundProperty,"Palette.14FFFFFF");AutomationProperties.SetName(tile,label+": "+value);return tile;
    }
    void RefreshDrive(PerformanceSample[] samples)
    {
        driveHealthPanel.Visibility=selected==Drive?Visibility.Visible:Visibility.Collapsed;
        // MONITOR-36: the drive graph is read from history with the rest of the window (ReadHistory).
        if(selected!=Drive)analysisGraph.SetDrive(null);
        if(selected!=Drive)return;
        if(healthDisk!=diskNumber||healthElevated!=AdministratorSession.Available)
        {driveHealth=null;healthAt=default;healthDisk=diskNumber;healthElevated=AdministratorSession.Available;}
        if(diskNumber==null)
        {
            driveName.Text="Physical drive unavailable";drivePill.Visibility=Visibility.Collapsed;driveMeters.Visibility=driveTiles.Visibility=Visibility.Collapsed;
            driveFacts.Text="This path is virtual, remote, unavailable or spans physical drives. Its host drive's measurements are not substituted.";driveFacts.Visibility=Visibility.Visible;
            driveHealthPanel.ToolTip=null;drivePermission.Visibility=Visibility.Collapsed;return;
        }
        ShowDriveHealth(driveHealth);
        drivePermission.Visibility=driveHealth?.PermissionRequired==true&&!AdministratorSession.Available?Visibility.Visible:Visibility.Collapsed;
        if(!healthReading&&Showing&&(healthAt==default||DateTimeOffset.UtcNow-healthAt>=TimeSpan.FromMinutes(1)))ReadDriveHealth(diskNumber.Value,AdministratorSession.Available);
    }
    // THERM-36, THERM-37: what the hardware service read for the same disk (a USB drive's temperature, the tracked media
    // error count); one bounded read, and nothing changes when the service is not there.
    static async Task<DriveHealth> WithService(DriveHealth health)
    {
        try
        {
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var drives=await FileExplorer.Thermals.HardwareClient.DrivesAsync(cancel.Token).ConfigureAwait(false);
            return WindowsDriveHealth.WithService(health,drives?.Drives.FirstOrDefault(d=>d.Disk==health.Disk));
        }
        catch(Exception error)when(error is InvalidOperationException or OperationCanceledException or IOException or System.Text.Json.JsonException){return health;}
    }
    async void ReadDriveHealth(uint number,bool elevated)
    {
        healthReading=true;
        // One finite read in flight, no inventory watcher, timer, retained device
        // handle or unbounded cache. Hidden/tray views never poll SMART.
        var work=Task.Run(async()=>
        {
            DriveHealth read;
            if(!elevated)read=WindowsDriveHealth.Read(number);
            else
            {
                await using var client=new MaintenanceClient();
                var reply=await client.Start(new("disk-health",number.ToString(System.Globalization.CultureInfo.InvariantCulture),null,null),true).ConfigureAwait(false);
                read=reply.Ok&&reply.Health!=null?reply.Health:throw new IOException(reply.Message);
            }
            return await WithService(read).ConfigureAwait(false);
        });healthWork=work;
        DriveHealth health;
        try{health=await work;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or TypeLoadException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {health=new(number,$"Physical drive {number}",DateTimeOffset.UtcNow,Issue:error.Message,PermissionRequired:error is UnauthorizedAccessException);}
        finally{healthReading=false;}
        if(disposed)return;
        if(diskNumber==number&&AdministratorSession.Available==elevated){driveHealth=health;healthAt=DateTimeOffset.UtcNow;}
        Refresh();
    }
#if DEBUG
    internal Task DriveReadyForVerification=>healthWork;
    internal DriveHealth DriveHealthForVerification=>driveHealth;
    internal string DriveFactsForVerification=>driveName.Text+" · "+(drivePill.Visibility==Visibility.Visible?drivePillText.Text+" · ":"")+driveFacts.Text;
    // #46 item 4: show a given reading, as a finished read would, and report what the strip shows.
    internal void ShowDriveHealthForVerification(DriveHealth health)
    {
        driveHealth=health;healthAt=health==null?default:DateTimeOffset.UtcNow;healthDisk=diskNumber;healthElevated=AdministratorSession.Available;Refresh();
    }
    internal (string Pill,Brush Dot,double Life,Brush LifeBar,double Temp,Brush TempBar,string TempText,string[] Tiles,bool Meters) DriveStripForVerification=>
        (drivePillText.Text,drivePillDot.Fill,driveLife.Bar.Visibility==Visibility.Visible?driveLife.Bar.Value:-1,driveLife.Bar.Foreground,
         driveTemp.Bar.Visibility==Visibility.Visible?driveTemp.Bar.Value:-1,driveTemp.Bar.Foreground,driveTemp.Value.Text,
         driveTiles.Children.OfType<Border>().Select(t=>AutomationProperties.GetName(t)).ToArray(),driveMeters.Visibility==Visibility.Visible);
#endif
}
