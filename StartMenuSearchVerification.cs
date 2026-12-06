#if DEBUG
using FileExplorer.StartMenu;

namespace FileExplorer;

// SAB-30: the Start menu's program results list the programs opened most first.
public partial class MainWindow
{
    internal static void VerifyStartSearchUsage132(Action<bool,string> check)
    {
        var archive=new Entry("Pass Archive Tool 2020 (64-bit)",EntryKind.Program,@"C:\Fixture\Pass Archive Tool.lnk");
        var vault=new Entry("Vault Pass",EntryKind.Shell,@"shell:AppsFolder\Fixture.VaultPass_abc!App"){Owner="Fixture.VaultPass_abc!App"};
        var other=new Entry("Passenger",EntryKind.Program,@"C:\Fixture\Passenger.lnk");
        var list=new[]{archive,vault,other};
        var byName=StartMenuSearch.Match(list,"pass");
        check(byName.Count==3&&byName[0]==other&&byName[1]==archive&&byName[2]==vault,"With no launches counted, programs starting with the text come first, shorter names first");
        var weights=new Dictionary<Entry,double>(ReferenceEqualityComparer.Instance){[vault]=1.7,[archive]=0.0};
        var byUse=StartMenuSearch.Match(list,"pass",e=>weights.TryGetValue(e,out var w)?w:0);
        check(byUse.Count==3&&byUse[0]==vault&&byUse[1]==other&&byUse[2]==archive,"The program opened most comes first though its name does not start with the text; never-opened ones keep the name order");
        var oneWord=StartMenuSearch.Match(list,"vault");
        check(oneWord.Count==1&&oneWord[0]==vault,"A word must still start a word of the name");
    }
}
#endif
