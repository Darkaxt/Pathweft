using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Typography = System.Windows.Documents.Typography;

namespace FileExplorer;

// #46 items 7 and 15 (NET-68): the Protect and Network Scanner widgets show a proportional bar in the
// slot the Traffic Monitor widget uses for its graph, instead of a static line of text. Protect shows
// allowed against blocked apps and a badge of the apps new this week (the new-app digest, whose
// separate panel is gone since the Log tab was dropped); Network Scanner shows online against offline devices.
internal sealed partial class PerformancePanel
{
    readonly Grid protectCardBar=new(){Height=6,VerticalAlignment=VerticalAlignment.Center};
    readonly Grid scannerCardBar=new(){Height=6,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock protectCardBadgeText=new(){FontSize=11,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
    readonly Border protectCardBadge=new(){CornerRadius=new(8),BorderThickness=new(1),Padding=new(6,0,6,0),Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed};
#if DEBUG
    internal (string Brush,double Share)[] ProtectBarForVerification=>WidgetBarParts(protectCardBar);
    internal (string Brush,double Share)[] ScannerBarForVerification=>WidgetBarParts(scannerCardBar);
    internal string ProtectBadgeForVerification=>protectCardBadge.Visibility==Visibility.Visible?protectCardBadgeText.Text:null;
    internal string ProtectBadgeTipForVerification=>protectCardBadge.ToolTip as string;
    internal bool ProtectBadgeWarnForVerification=>ReferenceEquals(protectCardBadge.BorderBrush,TryFindResource("TransferWarn"));
    static (string,double)[] WidgetBarParts(Grid bar)=>bar.Visibility!=Visibility.Visible?[]:bar.Children.OfType<Border>().Select(b=>((string)b.Tag,bar.ColumnDefinitions[Grid.GetColumn(b)].Width.Value)).ToArray();
#endif

    // The foot row keeps the 18 pixels of the Traffic Monitor widget's graph slot (NET-31).
    FrameworkElement WidgetFoot(Grid bar,Border badge)
    {
        var foot=new DockPanel{Height=18,Margin=new Thickness(0,5,0,0),LastChildFill=true};
        if(badge!=null)
        {
            badge.SetResourceReference(Border.BackgroundProperty,"Palette.14FFFFFF");badge.SetResourceReference(Border.BorderBrushProperty,"TransferWarn");
            protectCardBadgeText.SetResourceReference(TextBlock.ForegroundProperty,"TransferWarn");Typography.SetNumeralAlignment(protectCardBadgeText,FontNumeralAlignment.Tabular);
            badge.Child=protectCardBadgeText;DockPanel.SetDock(badge,Dock.Right);foot.Children.Add(badge);
        }
        bar.SetResourceReference(Panel.BackgroundProperty,"Palette.0AFFFFFF");
        foot.Children.Add(bar);return foot;
    }

    static void ShowWidgetBar(Grid bar,params (string Name,int Count,string Brush)[] parts)
    {
        bar.Children.Clear();bar.ColumnDefinitions.Clear();
        var shown=parts.Where(p=>p.Count>0).ToArray();
        bar.Visibility=shown.Length==0?Visibility.Hidden:Visibility.Visible;
        for(int i=0;i<shown.Length;i++)
        {
            var (name,count,brush)=shown[i];
            bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(count,GridUnitType.Star)});
            var segment=new Border{CornerRadius=new(2),Margin=new Thickness(0,0,i==shown.Length-1?0:2,0),Tag=brush,ToolTip=$"{count:N0} {name}"};
            segment.SetResourceReference(Border.BackgroundProperty,brush);Grid.SetColumn(segment,i);bar.Children.Add(segment);
        }
        AutomationProperties.SetName(bar,string.Join(", ",parts.Select(p=>$"{p.Count:N0} {p.Name}")));
    }

    void ShowProtectWidgetBar(int allowed,int blocked,int fresh,int review)
    {
        if(protectLoaded)ShowWidgetBar(protectCardBar,("allowed",allowed,"NetworkAllowed"),("blocked",blocked,"RiskHigh"));else ShowWidgetBar(protectCardBar);
        protectCardBadge.Visibility=fresh>0?Visibility.Visible:Visibility.Collapsed;
        protectCardBadgeText.Text=$"{fresh:N0} new";
        string tip=$"{fresh:N0} app{(fresh==1?"":"s")} new this week"+(review>0?$", {review:N0} to review":"");
        protectCardBadge.ToolTip=tip;AutomationProperties.SetName(protectCardBadge,tip);
    }

    void ShowScannerWidgetBar(int online,int known,bool scanned)
    {
        if(scanned)ShowWidgetBar(scannerCardBar,("online",online,"NetworkAllowed"),("offline",known-online,"Muted"));else ShowWidgetBar(scannerCardBar);
    }
}
