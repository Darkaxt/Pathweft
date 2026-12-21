using System.Text.Json.Serialization;

namespace FileExplorer;

internal static partial class McpTools
{
    // Bounded page of rows: the total is always reported, and whether more remain.
    // MCP-09 (owner, 2026-11-24: "If you, the owner of this product, couldn't tell the pagination system in the MCP...
    // something needs improvement there"): every paged tool answers in one shape that says which rows it returned
    // and where the next page starts, so a full page of `limit` rows is never mistaken for a cap.
    internal sealed record Page(string Status,object[] Rows,int Total,int Offset,int Limit)
    {
        [JsonPropertyName("status")] public string Status{get;}=Paging(Status,Total,Offset,Rows.Length,Limit);
        [JsonPropertyName("rows")] public object[] Rows{get;}=Rows;
        [JsonPropertyName("total")] public int Total{get;}=Total;
        [JsonPropertyName("offset")] public int Offset{get;}=Offset;
        [JsonPropertyName("limit")] public int Limit{get;}=Limit;
        [JsonPropertyName("returned")] public int Returned=>Rows.Length;
        [JsonPropertyName("has_more")] public bool HasMore=>Offset+Rows.Length<Total;
        [JsonPropertyName("next_offset")] public int? NextOffset=>HasMore?Offset+Rows.Length:null;
    }
}
