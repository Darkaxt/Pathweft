#if DEBUG
namespace FileExplorer;

using System.IO;
using System.Text;
using Microsoft.Win32;
using MenuItems = FileExplorer.StartMenu.StartMenuItems;
using MenuWindow = FileExplorer.StartMenu.StartMenuWindow;
using MenuEntry = FileExplorer.StartMenu.Entry;

// SAB-31: pinned programs reorder by dragging, and a program dropped on the pinned list is pinned there. Run on a
// fixture pin list (a scratch registry key and folder), never on Windows' own.
public partial class MainWindow
{
    // SAB-32: Run as administrator for a packaged app whose Windows menu has it (Terminal), not for one without it
    // (Calculator) or a non-app Shell item. Only looks the verb up; nothing is started.
    internal static void VerifyStartRunAsAdmin184(Action<bool,string> check)
    {
        const string terminal=@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", calculator=@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
        bool hasTerminal=FileExplorer.StartMenu.StartMenuShell.DisplayName(terminal)!=null, hasCalculator=FileExplorer.StartMenu.StartMenuShell.DisplayName(calculator)!=null;
        bool terminalAdmin=MenuWindow.CanRunAsAdministrator(new MenuEntry("Terminal",FileExplorer.StartMenu.EntryKind.Shell,terminal));
        bool calculatorAdmin=MenuWindow.CanRunAsAdministrator(new MenuEntry("Calculator",FileExplorer.StartMenu.EntryKind.Shell,calculator));
        bool network=MenuWindow.CanRunAsAdministrator(new MenuEntry("Network",FileExplorer.StartMenu.EntryKind.Shell,"shell:NetworkPlacesFolder"));
        check(hasTerminal&&terminalAdmin&&(!hasCalculator||!calculatorAdmin)&&!network,
            $"SAB-32 Terminal offers Run as administrator from its Windows menu; Calculator and a Shell folder don't (terminal installed {hasTerminal}, admin {terminalAdmin}; calculator installed {hasCalculator}, admin {calculatorAdmin}; network {network})");
    }

    // SAB-33: the Start menu's item menu has a picture on every command and takes the Start menu's colours. Built from a
    // fixture skin; nothing is opened or started.
    internal static void VerifyStartItemMenu(Action<bool,string> check)
    {
        string[] headers=["Open","Run as administrator","Open file location","Pin to Start menu","Unpin from Start menu","Remove from this list","Properties"];
        var items=headers.Select(h=>MenuWindow.StartItem(h,null)).ToArray();
        check(items.All(i=>i.Icon is System.Windows.Controls.TextBlock{Text.Length:>0} or System.Windows.Controls.Image{Source:not null})&&items[1].Icon is System.Windows.Controls.Image,
            "SAB-33 every Start menu item command has a picture, Run as administrator the UAC shield: "+string.Join(",",items.Select(i=>i.Icon?.GetType().Name??"none")));
        var skin=FileExplorer.StartMenu.StartMenuSkin.For(new FileExplorer.StartMenu.StartMenuOptions{Dark=true,StartAccent=0x6A4A2A});
        var menu=new System.Windows.Controls.ContextMenu();
        MenuWindow.ThemeMenu(menu,skin);
        var back=(menu.Resources["Palette.1C2029"] as System.Windows.Media.SolidColorBrush)?.Color;
        var text=(menu.Resources["Palette.E8EEF6"] as System.Windows.Media.SolidColorBrush)?.Color;
        check(back==skin.Tint&&back!=System.Windows.Media.Color.FromRgb(0x1C,0x20,0x29)&&text==System.Windows.Media.Colors.White&&menu.Resources.Contains("AccentSelect"),
            $"SAB-33 the item menu takes the Start menu's tint behind it and its text colour (back {back}, tint {skin.Tint}, text {text})");
        var light=new System.Windows.Controls.ContextMenu();
        MenuWindow.ThemeMenu(light,FileExplorer.StartMenu.StartMenuSkin.For(new FileExplorer.StartMenu.StartMenuOptions{Dark=false}));
        check((light.Resources["Palette.E8EEF6"] as System.Windows.Media.SolidColorBrush)?.Color==System.Windows.Media.Colors.Black,"SAB-33 a light Start menu gives its item menu dark text");
    }

    internal static void VerifyStartPins151(Action<bool,string> check)
    {
        string id=Guid.NewGuid().ToString("N"), sub=@"Software\Pathweft\Verification\StartPage2-"+id, key=@"HKEY_CURRENT_USER\"+sub;
        string folder=Path.Combine(Path.GetTempPath(),"pathweft-pins-"+id);
        Directory.CreateDirectory(folder);
        try
        {
            foreach(var n in new[]{"Alpha","Bravo","Charlie","Delta","Echo"})File.WriteAllText(Path.Combine(folder,n+".url"),"[InternetShortcut]\r\nURL=https://example.com/"+n+"\r\n");
            // a record as Windows writes it: 0, the item ID list's size, the list (here: a filler item holding the name and its NUL, then the end)
            static byte[] Record(string file,int shift)
            {
                var name=Encoding.Unicode.GetBytes(file+"\0");
                var item=new byte[2+6+shift+name.Length];BitConverter.GetBytes((ushort)item.Length).CopyTo(item,0);name.CopyTo(item,8+shift);
                var list=item.Concat(new byte[2]).ToArray();
                return new byte[]{0}.Concat(BitConverter.GetBytes(list.Length)).Concat(list).ToArray();
            }
            static byte[] Slot(params byte[] data)=>BitConverter.GetBytes(data.Length).Concat(data).ToArray();
            var records=new List<byte[]>{Record("Alpha.url",0),Record("Bravo.url",1),Record("Gone.url",0),Record("Charlie.url",0)};
            var slots=new List<byte[]>{Slot(),Slot(7,7,7),Slot(),Slot()};
            void Write(){Registry.SetValue(key,"Favorites",records.SelectMany(r=>r).Append((byte)0xFF).ToArray(),RegistryValueKind.Binary);
                Registry.SetValue(key,"FavoritesResolve",slots.SelectMany(s=>s).Concat(new byte[8]).ToArray(),RegistryValueKind.Binary);}
            Write();Registry.SetValue(key,"FavoritesChanges",5,RegistryValueKind.DWord);
            string Names()=>string.Join(",",MenuItems.PinnedRecords(key,folder).Select(p=>Path.GetFileNameWithoutExtension(p.Entry.Target)));
            MenuEntry Shown(string n)=>MenuItems.PinnedRecords(key,folder).First(p=>Path.GetFileNameWithoutExtension(p.Entry.Target)==n).Entry;
            string Stored()=>string.Join(",",MenuItems.FavoriteRecords((byte[])Registry.GetValue(key,"Favorites",null)).Select(r=>new[]{"Alpha","Bravo","Gone","Charlie","Echo"}.First(n=>Encoding.Unicode.GetString(r,0,r.Length&~1).Contains(n+".url\0")||Encoding.Unicode.GetString(r,1,(r.Length-1)&~1).Contains(n+".url\0"))));
            var shown=MenuItems.PinnedRecords(key,folder);
            check(Names()=="Alpha,Bravo,Charlie"&&string.Join(",",shown.Select(p=>p.Record))=="0,1,3","SAB-31 the pinned list is read record by record, in Windows' order, with a name at either byte alignment and a record without its shortcut left out: "+Names());
            check(MenuItems.MovePinned(Shown("Charlie"),0,key,folder)&&Names()=="Charlie,Alpha,Bravo"&&Stored()=="Charlie,Alpha,Bravo,Gone","SAB-31 a pinned program dragged to the top moves first; the record without a shortcut keeps its place among the rest: "+Stored());
            var resolve=(byte[])Registry.GetValue(key,"FavoritesResolve",null);var moved=MenuItems.ResolveSlots(resolve,4);
            check(moved!=null&&moved[2].Skip(4).SequenceEqual(new byte[]{7,7,7})&&resolve.Length==slots.Sum(s=>s.Length)+8&&(int)Registry.GetValue(key,"FavoritesChanges",0)==6,
                "SAB-31 the resolve data moves with its record, its length is kept and FavoritesChanges counts the change");
            check(MenuItems.MovePinned(Shown("Charlie"),3,key,folder)&&Names()=="Alpha,Bravo,Charlie","SAB-31 dropped after the last pinned program, it moves last: "+Names());
            check(MenuItems.MovePinned(Shown("Bravo"),2,key,folder)&&Names()=="Alpha,Bravo,Charlie"&&(int)Registry.GetValue(key,"FavoritesChanges",0)==7,"SAB-31 dropped on its own place, nothing is written");
            int pins=0;
            void FakePin(MenuEntry e)
            {
                pins++;var current=MenuItems.FavoriteRecords((byte[])Registry.GetValue(key,"Favorites",null));var cs=MenuItems.ResolveSlots((byte[])Registry.GetValue(key,"FavoritesResolve",null),current.Count);
                records=current.Append(Record(Path.GetFileName(e.Target),0)).ToList();slots=cs.Append(Slot()).ToList();Write();
            }
            var echo=MenuItems.Program(Path.Combine(folder,"Echo.url"));
            MenuItems.PinAt(echo,1,FakePin,key,folder);
            check(pins==1&&Names()=="Alpha,Echo,Bravo,Charlie","SAB-31 a program dropped between two pinned ones is pinned there: "+Names());
            MenuItems.PinAt(MenuItems.Program(Path.Combine(folder,"Charlie.url")),0,FakePin,key,folder);
            check(pins==1&&Names()=="Charlie,Alpha,Echo,Bravo","SAB-31 a program already pinned that is dropped again only moves: "+Names());
            var rows=new List<(double,double)>{(0,30),(30,30),(60,30)};
            check(MenuWindow.InsertionIndex(rows,10)==0&&MenuWindow.InsertionIndex(rows,20)==1&&MenuWindow.InsertionIndex(rows,74)==2&&MenuWindow.InsertionIndex(rows,89)==3,"SAB-31 the drop goes before the first row whose middle is below the pointer");
            check(MenuWindow.InPinnedArea(rows,100,30)&&!MenuWindow.InPinnedArea(rows,110,30)&&MenuWindow.InPinnedArea([],10,30)&&!MenuWindow.InPinnedArea([],40,30),"SAB-31 a program not pinned yet drops on the pinned rows or just below them, and on an empty list at its top");
            check(MenuItems.CanPin(echo)&&!MenuItems.CanPin(new MenuEntry("Fixture",FileExplorer.StartMenu.EntryKind.Shell,@"shell:AppsFolder\Fixture!App"))&&!MenuItems.CanPin(new MenuEntry("Notes",FileExplorer.StartMenu.EntryKind.Program,@"C:\Fixture\notes.txt")),
                "SAB-31 shortcuts and programs can be dragged onto the pinned list; Store apps and documents cannot");
            // Windows leaves the empty slots at the end out of FavoritesResolve: 5 records (Gone among them), slots for the first 2 only
            Registry.SetValue(key,"FavoritesResolve",Slot(9,9).Concat(Slot()).ToArray(),RegistryValueKind.Binary);
            check(MenuItems.MovePinned(Shown("Bravo"),0,key,folder)&&Names()=="Bravo,Charlie,Alpha,Echo","SAB-31 a pin list whose resolve data leaves out the empty slots at the end can be reordered: "+Names());
            var full=MenuItems.ResolveSlots((byte[])Registry.GetValue(key,"FavoritesResolve",null),5);
            check(full!=null&&full[1].Skip(4).SequenceEqual(new byte[]{9,9})&&full.Count(s=>s.Length==4)==4,"SAB-31 the left-out slots are written as empty ones and the resolve data moves with its record");
            var alpha=Shown("Alpha");
            Registry.SetValue(key,"Favorites",new byte[]{1,2,3},RegistryValueKind.Binary);
            check(!MenuItems.MovePinned(alpha,2,key,folder)&&((byte[])Registry.GetValue(key,"Favorites",null)).Length==3,"SAB-31 a pin list in another shape is left alone and the order is not changed");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(sub,false);
            Directory.Delete(folder,true);
        }
    }
}
#endif
