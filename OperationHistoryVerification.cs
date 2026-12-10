#if DEBUG
using System.Windows;
using System.Windows.Media;

namespace FileExplorer;

// OPUS-11 (#46 item 11): the Operation history window's state pills and detail card. Runs in the network scenario
// with fixture records handed to the window; the history file is neither read nor written.
public partial class MainWindow
{
    async Task VerifyOperationHistory164(Action<bool,string> check,Func<Task> settle)
    {
        Brush Brush(string key)=>(Brush)FindResource(key);
        var now=DateTime.Now;
        var done=new OperationRecord{What="Copy of 3 items",Result="done",When=now.AddMinutes(-5),Sources=[@"C:\Fixture\Photos\a.jpg",@"C:\Fixture\Photos\b.jpg",@"C:\Fixture\Photos\c.jpg"],Destination=@"C:\Fixture\Backup",Items=3};
        var failed=new OperationRecord{What="Move of report.docx",Result="failed",When=now.AddMinutes(-15),Sources=[@"C:\Fixture\Docs\report.docx"],Destination=@"C:\Fixture\Locked",Items=1,Error="Access to the path is denied."};
        var partial=new OperationRecord{What="Copy of 60 items",Result="partial",When=now.AddMinutes(-25),Sources=Enumerable.Range(1,50).Select(i=>$@"C:\Fixture\Music\track{i:00}.flac").ToList(),Destination=@"C:\Fixture\Player",Items=60,Error="track51.flac: There is not enough space on the disk."};
        var cancelled=new OperationRecord{What="Copy of 4 items",Result="cancelled",When=now.AddMinutes(-35),Sources=[@"C:\Fixture\One\a.txt",@"C:\Fixture\Two\b.txt"],Destination=@"C:\Fixture\Out",Items=4};
        var undone=new OperationRecord{What="Rename of notes.txt",Result="done",When=now.AddMinutes(-45),Sources=[@"C:\Fixture\notes.txt"],Items=1,UndoWhen=now.AddMinutes(-45),UndoWhat="rename of notes.txt",Undone=now.AddMinutes(-40)};
        var replaced=new OperationRecord{What="New folder",Result="done",When=now.AddMinutes(-55),Sources=[@"C:\Fixture\New folder"],Items=1,UndoWhen=now.AddYears(-3),UndoWhat="new folder"};
        var window=new OperationHistoryWindow(this,[done,failed,partial,cancelled,undone,replaced]);
        HiddenTrialPresentation.Prepare(window);window.Show();
        try
        {
            await settle();
            var rows=window.RowsForVerification;
            var tones=new[]{"NetworkAllowed","TransferError","TransferWarn","TransferWarn","Muted","NetworkAllowed"};
            check(rows.Select(r=>r.State).SequenceEqual(new[]{"Done","Failed","Partly done","Cancelled","Undone","Done"})&&rows.Select(r=>r.Tone).SequenceEqual(tones)
                &&rows.All(r=>ReferenceEquals(r.Brush,Brush(r.Tone))),
                "OPUS-11 the list's state column is a pill: green done, red failed, amber partly done and cancelled, grey undone: "+string.Join(", ",rows.Select(r=>r.State+"="+r.Tone)));
            string Fields(OperationHistoryWindow.Card c)=>string.Join(" | ",c.Fields.Select(f=>f.Label+": "+f.Value));
            string Value(OperationHistoryWindow.Card c,string label)=>c.Fields.FirstOrDefault(f=>f.Label==label).Value;

            window.SelectForVerification(0);await settle();
            var card=window.CardForVerification;
            check(card.Pill=="Done"&&ReferenceEquals(card.PillBrush,Brush("NetworkAllowed"))&&Value(card,"When")==done.When.ToString("F")&&Value(card,"From")==@"C:\Fixture\Photos"
                &&Value(card,"To")==@"C:\Fixture\Backup"&&Value(card,"Items")=="3 items"&&Value(card,"Undo")=="Nothing to undo"&&card.Error==null&&card.ItemsHeader=="Affected items (3)"&&!card.ItemsOpen&&!card.HasTooltipFacts,
                "OPUS-11 the card shows the status pill, the full time, From, To, Items and Undo as rows, with the items folded and no facts left in a tooltip: "+Fields(card));
            CaptureNetwork("operation-history-done",window.Content as FrameworkElement);

            window.SelectForVerification(1);await settle();
            card=window.CardForVerification;
            check(card.Pill=="Failed"&&ReferenceEquals(card.PillBrush,Brush("TransferError"))&&card.Error=="Access to the path is denied."&&ReferenceEquals(card.ErrorBrush,Brush("TransferError"))
                &&Value(card,"From")==@"C:\Fixture\Docs\report.docx"&&card.ItemsHeader=="Affected item",
                "OPUS-11 a failed operation's first problem is a red callout in the card: "+card.Error+" | "+Fields(card));
            CaptureNetwork("operation-history-failed",window.Content as FrameworkElement);

            window.SelectForVerification(2);await settle();window.OpenItemsForVerification();await settle();
            card=window.CardForVerification;
            check(card.Pill=="Partly done"&&ReferenceEquals(card.PillBrush,Brush("TransferWarn"))&&card.ItemsOpen&&card.ItemsHeader=="Affected items (60)"&&card.Items.Length==51
                &&card.Items[0]==@"C:\Fixture\Music\track01.flac"&&card.Items[^1]=="…and 10 more, not kept in the history"&&card.Error!=null,
                "OPUS-11 the affected items open into the 50 kept paths and a count of the rest: "+card.ItemsHeader+", "+card.Items.Length+" lines");
            CaptureNetwork("operation-history-items",window.Content as FrameworkElement);

            window.SelectForVerification(3);await settle();
            card=window.CardForVerification;
            check(card.Pill=="Cancelled"&&ReferenceEquals(card.PillBrush,Brush("TransferWarn"))&&Value(card,"From")=="2 folders","OPUS-11 a cancelled operation is amber and From counts the folders it came from: "+Fields(card));

            window.SelectForVerification(4);await settle();
            card=window.CardForVerification;
            check(card.Pill=="Undone"&&ReferenceEquals(card.PillBrush,Brush("Muted"))&&Value(card,"Undo")==$"Undone {undone.Undone:g}"&&Value(card,"To")==null,
                "OPUS-11 an undone operation is grey and says when it was undone: "+Fields(card));

            window.SelectForVerification(5);await settle();
            card=window.CardForVerification;
            check(card.Pill=="Done"&&Value(card,"Undo")=="No longer available: newer operations replaced it","OPUS-11 an operation whose Undo was replaced says so: "+Fields(card));
        }
        finally{window.Close();}
        await settle();
    }
}
#endif
