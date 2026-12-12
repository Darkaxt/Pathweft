#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer;

// MONITOR-32 (#46 item 10): the Performance detail bar and the investigation table's cells. Runs in the network
// scenario with the CPU card open; fixture rows only, no history reads, elevated reads or traces.
public partial class MainWindow
{
    async Task VerifyPerformanceDetail163(Action<bool,string> check,Func<Task> settle)
    {
        Brush Brush(string key)=>(Brush)FindResource(key);
        string Show(PerformanceDetailBar.Shown shown)=>string.Join(", ",shown.Pills.Zip(shown.Tones).Select(p=>p.First+"="+p.Second))+" | note: "+shown.Note;

        // The bar: each sentence the panel writes, against its chips.
        var samples=new (string Text,string[] Pills,string[] Tones,string Note)[]
        {
            ("Paused at 10:20:30 · cards keep updating; Resume or Now returns to live",["Paused at 10:20:30"],["TransferWarn"],"cards keep updating; Resume or Now returns to live"),
            ("Measuring · 1,234 observations lost",["1,234 observations lost"],["TransferWarn"],"Measuring"),
            ("09/12/2026 10:00 – 09/12/2026 11:00 · observed peaks; gaps retained Showing 500 of 2,345 rows; refine the range. · 12 of 40 markers",
                ["09/12/2026 10:00 – 09/12/2026 11:00","Showing 500 of 2,345 rows","12 of 40 markers"],["Muted","TransferWarn","Accent"],"observed peaks; gaps retained"),
            ("Selected 09/12/2026 10:00 – 09/12/2026 10:05 · Top processes in the range; sampled",["Selected 09/12/2026 10:00 – 09/12/2026 10:05"],["Muted"],"Top processes in the range; sampled"),
            ("History unavailable: database is locked",["History unavailable"],["RiskHigh"],"database is locked"),
            ("CPU usage across all logical processors · inaccessible processes omitted",[],[],"CPU usage across all logical processors · inaccessible processes omitted"),
        };
        var wrong=new List<string>();
        foreach(var sample in samples)
        {
            var shown=performance.DetailBarForVerification(sample.Text);
            if(!shown.Pills.SequenceEqual(sample.Pills)||!shown.Tones.SequenceEqual(sample.Tones)||shown.Note!=sample.Note||performance.HistoryTextForVerification!=sample.Text
                ||!shown.Brushes.Zip(shown.Tones).All(p=>ReferenceEquals(p.First,Brush(p.Second))))wrong.Add(Show(shown));
        }
        check(wrong.Count==0,"MONITOR-32 the detail bar splits each sentence into a range pill, amber Paused, truncated and lost chips, a red error chip and an accent marker chip; plain lines stay a note; the panel keeps the whole sentence"+(wrong.Count==0?"":": "+string.Join(" || ",wrong)));

        // The table: a spike, two growth rows, a boot row with slow starters and a moment row with handles.
        var now=DateTimeOffset.Now;long start=now.AddHours(-3).UtcTicks;
        var spike=new PerformanceFact(now.AddMinutes(-40),"Usage spike",null,92,97,18,"CPU 97% · largest fixture-build 61% · sampled; not proof of cause"){PeakAt=now.AddMinutes(-39)};
        var growth=new PerformanceFact(now.AddMinutes(-30),"Memory growth",4120,null,null,64,"fixture-cache · growing steadily ~310 MB/min for 12 min · 1.2 GB → 4.9 GB working set"){Started=start,PeakAt=now.AddMinutes(-18)};
        var handles=new PerformanceFact(now.AddMinutes(-25),"Handle growth",4188,null,262144,80,"fixture-service · 262,144 handles at peak · reached 250,000 · sampled; not proof of cause"){Started=start,PeakAt=now.AddMinutes(-20),Handles=262144};
        var boot=new PerformanceFact(now.AddHours(-2),"Windows boot",null,41,73,12,"Seconds to desktop / settled boot · fixture-updater: +9.5s; fixture-sync: +4s"){SlowedBy=["fixture-updater: +9.5s","fixture-sync: +4s"]};
        string text=$"{now.AddHours(-1):g} – {now:g} · observed peaks; gaps retained Showing 4 of 950 rows; refine the range. · 4 of 31 markers";
        var table=performance.FactsForVerification([spike,growth,handles,boot],PerformanceCells.Kind.Events,"cpu",text);await settle();
        var headers=((GridView)table.View).Columns.Select(c=>c.Header is GridViewColumnHeader h?h.Content as string:c.Header as string).ToArray();
        check(headers.SequenceEqual(new[]{"Signal","Time","Event","PID","Average","Peak","Samples","Started","Handles","Details"}),"MONITOR-32/40 the events table has Signal, Started and Handles columns, and no Parent column when no parent ended: "+string.Join(", ",headers));
        T[] Inside<T>(DependencyObject root) where T:DependencyObject
        {
            var found=new List<T>();void Walk(DependencyObject node){for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var child=VisualTreeHelper.GetChild(node,i);if(child is T t)found.Add(t);Walk(child);}}
            if(root!=null)Walk(root);return found.ToArray();
        }
        DependencyObject Row(PerformanceFact fact)=>table.ItemContainerGenerator.ContainerFromItem(fact);
        Border Signal(PerformanceFact fact)=>Inside<Border>(Row(fact)).FirstOrDefault(b=>b.Tag as string==PerformanceCells.SignalTag);
        string[] Texts(PerformanceFact fact)=>Inside<TextBlock>(Row(fact)).Where(t=>t.IsVisible).Select(t=>t.Text).ToArray();
        bool Chip(PerformanceFact fact,string word,string tone)=>Signal(fact) is {IsVisible:true} chip&&ReferenceEquals(chip.BorderBrush,Brush(tone))&&chip.Child is TextBlock{Text:var shown}&&shown==word;
        check(Chip(spike,"Spike","RiskHigh")&&Chip(growth,"Growing","TransferWarn")&&Chip(handles,"Growing","TransferWarn")&&Signal(boot) is {IsVisible:false},
            "MONITOR-32 the Signal chip is red for a spike, amber for memory and handle growth, and absent on other rows");
        string started=new DateTime(start,DateTimeKind.Utc).ToLocalTime().ToString("G");
        check(Texts(handles).Contains(started)&&Texts(handles).Contains(262144.ToString("N0"))&&Texts(growth).Contains(started),"MONITOR-32 growth rows show the process start time and the handle count in their own columns: "+string.Join(" | ",Texts(handles)));
        var bootChips=Inside<ItemsControl>(Row(boot)).FirstOrDefault(i=>i.Tag as string==PerformanceCells.SlowedTag);
        var bootChipBorders=bootChips==null?Array.Empty<Border>():Inside<Border>(bootChips).Where(b=>b.Child is TextBlock).ToArray();
        check(boot.Note=="Seconds to desktop / settled boot"&&bootChipBorders.Length==2&&bootChipBorders.All(b=>ReferenceEquals(b.BorderBrush,Brush("TransferWarn")))
            &&bootChipBorders.Select(b=>((TextBlock)b.Child).Text).SequenceEqual(boot.SlowedBy),"MONITOR-32 a boot row lists its slow starters as amber chips after the note: "+string.Join(", ",bootChipBorders.Select(b=>((TextBlock)b.Child).Text)));
        var bar=performance.DetailBarForVerification(text);
        check(bar.Pills.Length==3&&bar.Tones.SequenceEqual(new[]{"Muted","TransferWarn","Accent"})&&!bar.PillsTrim&&bar.NoteIcon,"MONITOR-32/41 with fixture rows the bar shows the range, Showing 4 of 950 rows and 4 of 31 markers without trimming them, and the note behind an info icon: "+Show(bar));
        CaptureNetwork("performance-detail-bar");

        // A RAM moment: working set in KB/MB/GB, Started, Handles and Parent split out of Details.
        var app=new PerformanceFact(now,"fixture-browser",5120,3.5*1024*1024*1024,null,1,$"Started {new DateTime(start,DateTimeKind.Utc):O} · 3.5 GB working set · 41,200 handles · parent ended"){Started=start,Handles=41200,ParentEnded=true};
        var small=new PerformanceFact(now,"fixture-helper",5132,48*1024*1024,null,1,$"Started {new DateTime(start,DateTimeKind.Utc):O} · 48 MB working set · 310 handles"){Started=start,Handles=310,ParentEnded=false};
        table=performance.FactsForVerification([app,small],PerformanceCells.Kind.Moment,"ram",$"Observed {now:G} · selected heavy apps; incomplete coverage, not proof of cause.");await settle();
        var ramHeaders=((GridView)table.View).Columns.Select(c=>c.Header is GridViewColumnHeader h?h.Content as string:c.Header as string).ToArray();
        check(ramHeaders.Contains("Working set")&&!ramHeaders.Contains("Working set (bytes)")&&Texts(app).Contains(MainWindow.Fmt((long)(3.5*1024*1024*1024)))&&Texts(small).Contains(MainWindow.Fmt(48L*1024*1024)),
            "MONITOR-32 a RAM moment shows the working set in KB/MB/GB, not raw bytes: "+string.Join(" | ",Texts(app)));
        check(Texts(app).Contains("Ended")&&!Texts(small).Contains("Ended")&&app.Note=="3.5 GB working set"&&Texts(app).Contains(41200.ToString("N0")),
            "MONITOR-32 the moment's Details keeps only what has no column; start, handles and parent ended have their own: "+app.Note);
        CaptureNetwork("performance-moment-ram");
        var paused=performance.DetailBarForVerification("Paused at 10:20:30 · cards keep updating; Resume or Now returns to live");
        check(paused.Pills.SequenceEqual(new[]{"Paused at 10:20:30"})&&!paused.PillsTrim,"MONITOR-32 Paused stays an amber chip: "+Show(paused));
        performance.EndFactsForVerification();await settle();
    }
}
#endif
