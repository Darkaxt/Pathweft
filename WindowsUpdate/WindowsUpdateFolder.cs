using System.IO;
using System.Text.Json;

namespace FileExplorer;

// #48 WU-09: what a manual download left in its folder. Install from folder refuses while any update there was skipped
// (no download address) or failed; a later download of the same update into the folder clears it.
internal sealed record WuFolderManifest(DateTime Date,string[] Downloaded,string[] Skipped,string[] Failed);

internal static class WindowsUpdateFolder
{
    internal const string Manifest="pathweft-download.json";

    internal static WuFolderManifest Read(string folder)
    {
        string file=Path.Combine(folder,Manifest);if(!File.Exists(file))return null;
        if(new FileInfo(file).Length>1024*1024)throw new InvalidDataException("The folder's download list is too large");
        return JsonSerializer.Deserialize<WuFolderManifest>(File.ReadAllText(file))??throw new InvalidDataException("The folder's download list is invalid");
    }

    // Merges one download run into the folder's list: the latest outcome of each update wins.
    internal static WuFolderManifest Record(string folder,IEnumerable<string> downloaded,IEnumerable<string> skipped,IEnumerable<string> failed)
    {
        WuFolderManifest previous;try{previous=Read(folder);}catch(Exception error)when(error is InvalidDataException or JsonException){previous=null;}
        var state=new Dictionary<string,int>(StringComparer.Ordinal);
        void Set(IEnumerable<string> titles,int value){foreach(string title in titles??[])state[title]=value;}
        Set(previous?.Downloaded,0);Set(previous?.Skipped,1);Set(previous?.Failed,2);Set(downloaded,0);Set(skipped,1);Set(failed,2);
        string[] With(int value)=>state.Where(x=>x.Value==value).Select(x=>x.Key).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        var manifest=new WuFolderManifest(DateTime.Now,With(0),With(1),With(2));
        File.WriteAllText(Path.Combine(folder,Manifest),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));
        return manifest;
    }

    // Null when the folder may be installed from; otherwise why not.
    internal static string Incomplete(string folder)
    {
        WuFolderManifest manifest;
        try{manifest=Read(folder);}catch(Exception error)when(error is InvalidDataException or JsonException){return "The folder's download list cannot be read: "+error.Message;}
        if(manifest==null||manifest.Skipped.Length+manifest.Failed.Length==0)return null;
        var parts=new List<string>();
        if(manifest.Skipped.Length>0)parts.Add($"{manifest.Skipped.Length:N0} update{(manifest.Skipped.Length==1?" was":"s were")} skipped (no download address)");
        if(manifest.Failed.Length>0)parts.Add($"{manifest.Failed.Length:N0} failed to download");
        return "Install from folder is refused: in this folder's download "+string.Join(" and ",parts)+". Download them again into this folder, or choose a complete folder.";
    }
}
