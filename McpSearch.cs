using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileExplorer.Search;

namespace FileExplorer;

// search_files (MCP-02, MCP-08, MCP-09; ARCS-07: what lies inside archives).
internal static partial class McpTools
{
    static async Task<object> Search(string query,SearchSwitches switches,string sort,bool descending,bool visibleOnly,int locations,string archives,int offset,int limit,CancellationToken cancel)
    {
        if(switches.Regex)_=new Regex(query.StartsWith("regex:",StringComparison.OrdinalIgnoreCase)?query[6..]:query);
        string asked=archives switch
        {
            null=>switches.Regex?null:IndexedQuery.Archives(query), // a crc32: or blake2sp: term looks inside archives by itself
            "hide"=>null,"include" or "only"=>archives,_=>throw new ArgumentException("archives must be hide, include or only")
        };
        if(asked!=null)await RequireArchives(cancel);
        var page=await IndexedSearch.SearchAsync(query,(uint)offset,(uint)limit,sort.ToLowerInvariant(),descending,switches,cancel,visibleOnly,locations,asked);
        // ARCS-07: what lies in an archive exists while the archive does.
        // SEARCH-11: each match probed on disk in the user's session; false = gone, null = its drive or share did not answer.
        var states=await Task.Run(()=>FileVisibility.ProbeAll(page.Hits.Select(x=>x.Archive?.Path??x.Path).ToArray(),cancel),cancel);
        return new
        {
            status=Paging(page.Engine+(page.Updating?" · index updating, results may be incomplete.":"."),page.Total,offset,page.Hits.Count,limit),
            // MCP-08: the service's own fields, so a client can tell "no match" from a store still loading.
            updating=page.Updating,updating_stores=page.UpdatingStores??[],elapsed_us=page.ElapsedUs,
            // MCP-09: the same paging fields as every other paged tool.
            total=page.Total,offset,limit,returned=page.Hits.Count,has_more=offset+page.Hits.Count<page.Total,
            next_offset=offset+page.Hits.Count<page.Total?offset+page.Hits.Count:(long?)null,
            rows=page.Hits.Select((x,i)=>new
            {
                path=x.Path,type=x.IsFolder?"folder":"file",size_bytes=x.Size>=0?x.Size:(long?)null,created=Time(x.Created),modified=Time(x.Modified),attributes=x.Attributes is {} a?((FileAttributes)a).ToString():null,visible=x.Visible,
                exists=states[i] switch{FileVisibility.OnDisk.Present=>true,FileVisibility.OnDisk.Missing=>false,_=>(bool?)null},
                // Where each matching chunk starts, as the content worker stored it; never the text (IDX-18).
                locations=locations>0&&!x.IsFolder?(x.Locations?.Select(l=>JsonSerializer.Deserialize<JsonElement>(l)).ToArray()??[]):null,
                archive=x.Archive is {} a2?new{path=a2.Path,stored=a2.Stored,index=a2.Index,checksum_type=a2.Algorithm,checksum=a2.Checksum,flags=a2.Flags,local_time=a2.Local}:null
            }).ToArray()
        };
    }
    static async Task RequireArchives(CancellationToken cancel)
    {
        var status=await IndexedSearch.ReadAsync(new{op="status"},"status",cancel);
        if(!status.GetProperty("status").TryGetProperty("protocol",out var protocol)||protocol.GetInt32()<3)throw new InvalidOperationException("This index service does not list the files inside archives (protocol 3 does); search without archives and without crc32: or blake2sp:.");
    }
}
