#if DEBUG
namespace FileExplorer;

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

// MAINT-90/91: Security check rows apply their recommended registry value through the maintenance journal and restore
// it, and the table shows a Why column. Writes go only to a test-owned HKCU key and a journal in the verification root;
// no real Security check row is applied.
public partial class MainWindow
{
    internal async Task VerifySecurityApply154(string root,Action<bool,string> check)
    {
        string parent=@"Software\Pathweft-Verification-"+Guid.NewGuid().ToString("N"),key=parent+@"\Security",journal=Path.Combine(root,"security154-journal.json");
        try
        {
            using(var created=Registry.CurrentUser.CreateSubKey(key))created.SetValue("Value",0,RegistryValueKind.DWord);
            var dword=new SecurityRule("9154","Fixture","Fixture security setting","Registry","",@"HKCU:\"+key,"Value","","","0","1","=","High",900154);
            var text=dword with{Item="Level",Recommended="Block",Default="",Line=900155};
            var service=dword with{Method="service",Argument="FixtureSvc",Path="",Item="",Recommended="Disabled",Line=900156};
            var list=MaintenanceSecurity.List.Value;var applicable=list.Where(MaintenanceSecurity.Applicable).ToArray();
            bool refused;try{MaintenanceSecurity.Edits(service);refused=false;}catch(InvalidOperationException){refused=true;}
            check(applicable.Length>=290&&applicable.All(r=>r.Method=="Registry")&&!list.Where(r=>r.Method!="Registry").Any(MaintenanceSecurity.Applicable)&&
                  !MaintenanceSecurity.Applicable(service)&&refused&&!list.Where(r=>r.Item=="*").Any(MaintenanceSecurity.Applicable),
                $"MAINT-90 {applicable.Length} registry rows of the list can be applied; services, tasks, Defender, BitLocker and wildcard rows cannot");

            MaintenanceSecurity.FixtureForVerification=dword;
            var edits=Maintenance.TweakEdits("security:900154");
            check(edits.Length==1&&edits[0].Hive=="HKEY_CURRENT_USER"&&edits[0].Path==key&&edits[0].Name=="Value"&&edits[0].Kind==RegistryValueKind.DWord&&edits[0].Value.GetInt32()==1,
                "MAINT-90 a Security check row becomes one registry edit to its recommended value, keeping the value's type");
            Maintenance.ApplyRegistry("security:900154",edits,journal);
            int Read(){using var k=Registry.CurrentUser.OpenSubKey(key);return k?.GetValue("Value") is int v?v:-1;}
            bool again;try{Maintenance.ApplyRegistry("security:900154",Maintenance.TweakEdits("security:900154"),journal);again=true;}catch(IOException){again=false;}
            check(Read()==1&&Maintenance.Undo(journal).ContainsKey("security:900154")&&!again&&MaintenanceSecurity.Evaluate(dword,new("1")).Result==MaintenanceSecurity.Met,
                "MAINT-90 Apply sets the recommended value, saves the original in the journal and refuses a second Apply before Restore");
            Maintenance.RestoreRegistry("security:900154",journal);
            check(Read()==0&&!Maintenance.Undo(journal).ContainsKey("security:900154"),"MAINT-90 Restore puts the original value back and clears the saved state");

            MaintenanceSecurity.FixtureForVerification=text;
            var textEdits=Maintenance.TweakEdits("security:900155");
            Maintenance.ApplyRegistry("security:900155",textEdits,journal);
            string Level(){using var k=Registry.CurrentUser.OpenSubKey(key);return k?.GetValue("Level") as string;}
            bool applied=Level()=="Block"&&textEdits[0].Kind==RegistryValueKind.String;
            Maintenance.RestoreRegistry("security:900155",journal);
            using(var k=Registry.CurrentUser.OpenSubKey(key))check(applied&&k!=null&&!k.GetValueNames().Contains("Level"),"MAINT-90 a text recommendation is written as text, and Restore removes a value that did not exist");

            var notMet=new SecurityFinding("9154","Fixture","Fixture security setting","High",@"HKCU:\"+key+@"\Value","=","1","0",false,MaintenanceSecurity.NotMet,900155);
            check(MaintenancePanel.SecurityRow(notMet).CanChange&&!MaintenancePanel.SecurityRow(notMet with{Result=MaintenanceSecurity.Met,Current="1"}).CanChange&&
                  !MaintenancePanel.SecurityRow(notMet with{Line=900156}).CanChange,"MAINT-90 only a not-met row with a registry recommendation offers Apply");
        }
        finally
        {
            MaintenanceSecurity.FixtureForVerification=null;
            Registry.CurrentUser.DeleteSubKeyTree(parent,false);
            if(File.Exists(journal))File.Delete(journal);
        }

        // The table and buttons; nothing is clicked, so no real setting changes.
        EnsureMaintenance();
        MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;
        try
        {
            await maintenance.CategoryForVerification("Security check");UpdateLayout();
            var headers=((GridView)maintenance.Rows.View).Columns.Select(x=>System.Windows.Automation.AutomationProperties.GetName((GridViewColumnHeader)x.Header)).ToArray();
            check(headers.SequenceEqual(new[]{"Setting","Category","Current","Recommended","Result","Why"}),"MAINT-91 Security check shows a Why column: "+string.Join(", ",headers));
            var columns=((GridView)maintenance.Rows.View).Columns;double used=columns.Sum(c=>c.ActualWidth);
            check(columns[^1].ActualWidth>=220&&used<=maintenance.Rows.ActualWidth,$"MAINT-91 the Why column fills the rest of the table and is visible without scrolling: Why {columns[^1].ActualWidth:0} px, columns {used:0} of {maintenance.Rows.ActualWidth:0} px");
            var rows=maintenance.Rows.Items.Cast<MaintenanceRow>().ToArray();
            var open=rows.Where(r=>r.CanChange).Take(2).ToArray();var met=rows.FirstOrDefault(r=>r.State==MaintenanceSecurity.Met);
            check(open.Length==2&&met!=null&&rows.Where(r=>r.CanChange).All(r=>r.State==MaintenanceSecurity.NotMet),$"MAINT-90 {rows.Count(r=>r.CanChange)} not-met rows on this PC can be applied");
            if(open.Length==2&&met!=null)
            {
                maintenance.Rows.SelectedItem=open[0];UpdateLayout();
                var why=maintenance.FieldForegroundForVerification("Why") as SolidColorBrush;var normal=(SolidColorBrush)FindResource("Palette.E8EEF6");var muted=(SolidColorBrush)FindResource("Muted");
                check(maintenance.VisibleActionsForVerification.Contains("Apply recommended")&&maintenance.VisibleActionsForVerification.Contains("Restore")&&maintenance.CleanEnabledForVerification,
                    "MAINT-90 a not-met row offers Apply recommended and Restore: "+string.Join(", ",maintenance.VisibleActionsForVerification));
                check(why!=null&&why.Color==normal.Color&&why.Color!=muted.Color,"MAINT-91 the Why field uses the normal text colour, not the dim one");
                await S1Verification.Snapshot(this,root,"security-apply-one");
                maintenance.Rows.SelectedItems.Add(open[1]);UpdateLayout();
                check(maintenance.VisibleActionsForVerification.Contains("Apply 2 recommended")&&maintenance.CleanEnabledForVerification,"MAINT-90 several selected rows apply together");
                maintenance.Rows.SelectedItems.Add(met);UpdateLayout();
                check(!maintenance.CleanEnabledForVerification,"MAINT-90 a selection with a met row cannot be applied");
                maintenance.Rows.SelectedItem=met;UpdateLayout();
                check(!maintenance.CleanEnabledForVerification&&!maintenance.RestoreEnabledForVerification,"MAINT-90 a met row with nothing saved offers neither Apply nor Restore");
                await S1Verification.Snapshot(this,root,"security-apply-met");
            }
        }
        finally
        {
            MaintenanceCommand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await paneModeWork;
        }
    }
}
#endif
