using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Typography = System.Windows.Documents.Typography;

namespace FileExplorer;

// #46 item 6 (MONITOR-31): the RAM summary as a composition bar with a legend and a system handle badge,
// and the pinned process's handle types as a panel of proportional bars instead of a line of text.
internal sealed partial class PerformancePanel
{
    // Handle growth is reported from 250,000 handles (PerformanceInvestigation); half of that is a warning.
    const int HandleWarn=125_000,HandleHigh=250_000,HandleTypesShown=8;
    readonly StackPanel ramSummary=new(){Margin=new(0,0,0,2)};
    readonly TextBlock ramHeadline=new(){FontSize=12,FontWeight=FontWeights.SemiBold};
    readonly Grid ramBar=new(){Height=8,Margin=new(0,4,0,5)};
    readonly WrapPanel ramLegend=new();
    readonly Border handlePanel=new(){CornerRadius=new(6),Padding=new(10,8,10,8),Margin=new(0,6,0,0),MaxWidth=560,HorizontalAlignment=HorizontalAlignment.Left,Visibility=Visibility.Collapsed};
    readonly TextBlock handleTitle=new(){FontSize=12,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock handleTotalText=new(){FontSize=11,FontWeight=FontWeights.SemiBold};
    readonly Border handleTotal=new(){CornerRadius=new(9),BorderThickness=new(1),Padding=new(7,1,7,1),Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    readonly Grid handleRows=new(){Margin=new(0,6,0,0)};
    readonly TextBlock handleIssue=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    readonly Button handleMore=new(){Margin=new(0,4,0,0),HorizontalAlignment=HorizontalAlignment.Left,Padding=new(8,1,8,1)};
    readonly Button handleHide=new(){Content="Hide",Padding=new(8,1,8,1),Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center,ToolTip="Hide the handle types; Handle types reads them again"};
    string handleTypesProcess;bool handleMoreOpen;
    internal RamReading RamForVerification;

    void BuildRamSummary(Panel host)
    {
        ramHeadline.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        AutomationProperties.SetName(ramBar,"Memory in use");AutomationProperties.SetName(ramLegend,"Memory legend");
        ramSummary.Children.Add(ramHeadline);ramSummary.Children.Add(ramBar);ramSummary.Children.Add(ramLegend);host.Children.Add(ramSummary);
    }
    void BuildHandlePanel(Panel host)
    {
        handlePanel.SetResourceReference(Border.BackgroundProperty,"Palette.0AFFFFFF");
        handleTitle.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
        handleTotal.SetResourceReference(Border.BackgroundProperty,"Palette.14FFFFFF");handleTotal.Child=handleTotalText;
        Typography.SetNumeralAlignment(handleTotalText,FontNumeralAlignment.Tabular);
        handleIssue.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        foreach(var button in new[]{handleMore,handleHide})button.SetResourceReference(StyleProperty,"AuxiliaryAction");
        handleRows.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(120)});
        handleRows.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=160});
        handleRows.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        handleMore.Click+=(_,_)=>{handleMoreOpen=!handleMoreOpen;if(handleTypes!=null)ShowHandlePanel(handleTypesProcess,handleTypes);};
        handleHide.Click+=(_,_)=>handlePanel.Visibility=Visibility.Collapsed;
        var header=new DockPanel();DockPanel.SetDock(handleHide,Dock.Right);header.Children.Add(handleHide);
        header.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Children={handleTitle,handleTotal}});
        AutomationProperties.SetName(handlePanel,"Handle types");AutomationProperties.SetName(handleRows,"Handles by type");
        handlePanel.Child=new StackPanel{Children={header,handleRows,handleMore,handleIssue}};
        host.Children.Add(handlePanel);
    }
    static Border Swatch(string brush,bool outline)
    {
        var swatch=new Border{Width=9,Height=9,CornerRadius=new(2),Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,BorderThickness=new(outline?1:0)};
        swatch.SetResourceReference(Border.BackgroundProperty,brush);if(outline)swatch.SetResourceReference(Border.BorderBrushProperty,"Muted");return swatch;
    }
    void ShowRamSummary(RamReading ram)
    {
        ramBar.Children.Clear();ramBar.ColumnDefinitions.Clear();ramLegend.Children.Clear();
        if(ram==null||ram.Total<=0){ramHeadline.Text="Memory counters unavailable";ramBar.Visibility=ramLegend.Visibility=Visibility.Collapsed;return;}
        ramBar.Visibility=ramLegend.Visibility=Visibility.Visible;
        long used=Math.Clamp(ram.Used,0,ram.Total);
        long? pools=ram is {KernelPaged:{} paged,KernelNonpaged:{} nonpaged}?Math.Min(paged+nonpaged,used):null;
        ramHeadline.Text=$"{MainWindow.Fmt(used)} of {MainWindow.Fmt(ram.Total)} in use ({used*100d/ram.Total:0}%)";
        var parts=new List<(string Name,long Bytes,string Brush,string Detail)>{("Programs and Windows",used-(pools??0),"Accent",null)};
        if(pools is {} kernel)parts.Add(("Kernel pools",kernel,"TransferWarn",$"paged {MainWindow.Fmt(ram.KernelPaged.Value)}, non-paged {MainWindow.Fmt(ram.KernelNonpaged.Value)}"));
        parts.Add(("Free",ram.Total-used,"Palette.0AFFFFFF",null));
        foreach(var part in parts)
        {
            string text=$"{part.Name}: {MainWindow.Fmt(part.Bytes)}"+(part.Detail==null?"":$" ({part.Detail})");
            if(part.Bytes>0)
            {
                ramBar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(part.Bytes,GridUnitType.Star)});
                var segment=new Border{CornerRadius=new(2),ToolTip=text,Margin=new(0,0,part.Name=="Free"?0:2,0)};
                segment.SetResourceReference(Border.BackgroundProperty,part.Brush);
                if(part.Name=="Free"){segment.BorderThickness=new(1);segment.SetResourceReference(Border.BorderBrushProperty,"Palette.14FFFFFF");}
                Grid.SetColumn(segment,ramBar.ColumnDefinitions.Count-1);ramBar.Children.Add(segment);
            }
            var name=new TextBlock{Text=part.Name,FontSize=11,Margin=new(0,0,5,0),VerticalAlignment=VerticalAlignment.Center};name.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
            var value=new TextBlock{Text=MainWindow.Fmt(part.Bytes)+(part.Detail==null?"":" · "+part.Detail),FontSize=11,VerticalAlignment=VerticalAlignment.Center};value.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            Typography.SetNumeralAlignment(value,FontNumeralAlignment.Tabular);
            var item=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,14,3),Children={Swatch(part.Brush,part.Name=="Free"),name,value}};
            AutomationProperties.SetName(item,text);ramLegend.Children.Add(item);
        }
        if(pools==null)
        {
            var missing=new TextBlock{Text="Kernel pools unavailable",FontSize=11,Margin=new(0,0,14,3),VerticalAlignment=VerticalAlignment.Center};missing.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            AutomationProperties.SetName(missing,missing.Text);ramLegend.Children.Add(missing);
        }
        if(ram.Handles is {} handles)
        {
            var count=new TextBlock{Text=$"{handles:N0} handles",FontSize=11,FontWeight=FontWeights.SemiBold};count.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");
            Typography.SetNumeralAlignment(count,FontNumeralAlignment.Tabular);
            var badge=new Border{CornerRadius=new(9),BorderThickness=new(1),Padding=new(7,0,7,1),Margin=new(0,0,0,3),VerticalAlignment=VerticalAlignment.Center,Child=count,ToolTip="Handles open across the whole system"};
            badge.SetResourceReference(Border.BorderBrushProperty,"Muted");badge.SetResourceReference(Border.BackgroundProperty,"Palette.14FFFFFF");
            AutomationProperties.SetName(badge,$"System handles: {handles:N0}");ramLegend.Children.Add(badge);
        }
    }
    static string HandleBrush(int total)=>total>=HandleHigh?"RiskHigh":total>=HandleWarn?"TransferWarn":null;
    void ShowHandlePanel(string process,PerformanceHandleTypes types)
    {
        handleTypesProcess=process;handlePanel.Visibility=Visibility.Visible;
        handleTitle.Text=$"{process} (PID {types.Pid})";
        string alert=HandleBrush(types.Total);
        handleTotalText.Text=$"{types.Total:N0} handles";handleTotalText.SetResourceReference(TextBlock.ForegroundProperty,alert??"Palette.E8EEF6");
        handleTotal.SetResourceReference(Border.BorderBrushProperty,alert??"Muted");
        handleTotal.ToolTip=alert=="RiskHigh"?"250,000 handles or more: Pathweft reports this as Handle growth":alert!=null?"Over half of the 250,000 handles at which Pathweft reports Handle growth":"Handles this process has open";
        handleTotal.Visibility=types.Issue==null?Visibility.Visible:Visibility.Collapsed;
        AutomationProperties.SetName(handleTotal,$"Total: {types.Total:N0} handles");
        handleIssue.Text=types.Issue??(types.Types.Length==0?"No handles attributed to this process":"");
        handleIssue.Visibility=handleIssue.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        handleRows.Children.Clear();handleRows.RowDefinitions.Clear();
        var shown=handleMoreOpen?types.Types:types.Types.Take(HandleTypesShown).ToArray();
        int max=Math.Max(1,types.Types.Select(x=>x.Count).DefaultIfEmpty(1).Max());
        for(int i=0;i<shown.Length;i++)
        {
            var (type,count)=shown[i];handleRows.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var name=new TextBlock{Text=type,FontSize=11,Margin=new(0,1,8,1),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            name.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(name,$"{type}: {count:N0}");
            var track=new Grid{Height=6,VerticalAlignment=VerticalAlignment.Center};track.SetResourceReference(Panel.BackgroundProperty,"Palette.14FFFFFF");
            track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(count,GridUnitType.Star)});
            track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(max-count,GridUnitType.Star)});
            // Near a leak threshold the largest type, the likely leak, takes the alert colour.
            var fill=new Border{CornerRadius=new(2)};fill.SetResourceReference(Border.BackgroundProperty,i==0&&alert!=null?alert:"Accent");track.Children.Add(fill);
            var figure=new TextBlock{Text=$"{count:N0}",FontSize=11,MinWidth=56,TextAlignment=TextAlignment.Right,Margin=new(8,1,0,1),VerticalAlignment=VerticalAlignment.Center};
            figure.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Typography.SetNumeralAlignment(figure,FontNumeralAlignment.Tabular);
            Grid.SetRow(name,i);Grid.SetRow(track,i);Grid.SetRow(figure,i);Grid.SetColumn(track,1);Grid.SetColumn(figure,2);
            handleRows.Children.Add(name);handleRows.Children.Add(track);handleRows.Children.Add(figure);
        }
        int hidden=types.Types.Length-HandleTypesShown;
        handleMore.Visibility=hidden>0?Visibility.Visible:Visibility.Collapsed;
        handleMore.Content=handleMoreOpen?"Fewer types":$"More types ({hidden})";
    }

#if DEBUG
    internal (string Headline,string[] Legend,(double Weight,Brush Fill)[] Segments) RamSummaryForVerification=>
        (ramHeadline.Text,ramLegend.Children.Cast<FrameworkElement>().Select(AutomationProperties.GetName).ToArray(),
         ramBar.Children.OfType<Border>().Select(b=>(ramBar.ColumnDefinitions[Grid.GetColumn(b)].Width.Value,b.Background)).ToArray());
    internal (bool Shown,string Title,string Total,Brush TotalBrush,string[] Rows,Brush[] Fills,string More) HandlePanelForVerification=>
        (handlePanel.Visibility==Visibility.Visible,handleTitle.Text,handleTotal.Visibility==Visibility.Visible?handleTotalText.Text:null,handleTotal.BorderBrush,
         handleRows.Children.OfType<TextBlock>().Where(t=>Grid.GetColumn(t)==0).Select(AutomationProperties.GetName).ToArray(),
         handleRows.Children.OfType<Grid>().Select(g=>((Border)g.Children[0]).Background).ToArray(),
         handleMore.Visibility==Visibility.Visible?handleMore.Content as string:null);
    internal void RefreshRamSummaryForVerification()=>UpdateProcessActions();
    internal PerformanceProcessRow PinOwnProcessForVerification()
    {
        var row=processItems.FirstOrDefault(x=>x.Pid==Environment.ProcessId);if(row==null)return null;
        if(!row.Pinned)ToggleProcessPin(row);table.SelectedItem=row;UpdateProcessActions();return row;
    }
    internal Task ReadHandleTypesForVerification(){handleTypesButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));return handleWork;}
    internal void ShowHandleTypesForVerification(string process,PerformanceHandleTypes types){handleTypes=types;handleMoreOpen=false;ShowHandlePanel(process,types);}
    internal void ClickHandleMoreForVerification()=>handleMore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    internal void UnpinForVerification(PerformanceProcessRow row){if(row.Pinned)ToggleProcessPin(row);table.SelectedItem=null;UpdateProcessActions();}
#endif
}
