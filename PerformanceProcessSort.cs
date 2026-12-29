using System.ComponentModel;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    // Pinned first, then the chosen column (default: CPU or RAM use, descending), then name,
    // PID and start time, the same order the view's sort descriptions gave.
    static Comparison<PerformanceProcessRow> ProcessKeyComparer(string property)=>property switch
    {
        nameof(PerformanceProcessRow.Pid)=>(a,b)=>a.Pid.CompareTo(b.Pid),
        nameof(PerformanceProcessRow.Started)=>(a,b)=>a.Started.CompareTo(b.Started),
        nameof(PerformanceProcessRow.Process)=>(a,b)=>string.Compare(a.Process,b.Process,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Usage)=>(a,b)=>a.Usage.CompareTo(b.Usage),
        nameof(PerformanceProcessRow.SortUsage)=>(a,b)=>a.SortUsage.CompareTo(b.SortUsage),
        nameof(PerformanceProcessRow.Memory)=>(a,b)=>a.Memory.CompareTo(b.Memory),
        nameof(PerformanceProcessRow.Percent)=>(a,b)=>string.Compare(a.Percent,b.Percent,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.MemoryText)=>(a,b)=>string.Compare(a.MemoryText,b.MemoryText,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Pinned)=>(a,b)=>a.Pinned.CompareTo(b.Pinned),
        nameof(PerformanceProcessRow.Pin)=>(a,b)=>string.Compare(a.Pin,b.Pin,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Observed)=>(a,b)=>a.Observed.CompareTo(b.Observed),
        nameof(PerformanceProcessRow.State)=>(a,b)=>string.Compare(a.State,b.State,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Handles)=>(a,b)=>a.Handles.CompareTo(b.Handles),
        nameof(PerformanceProcessRow.HandlesText)=>(a,b)=>string.Compare(a.HandlesText,b.HandlesText,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.ExecutablePath)=>(a,b)=>string.Compare(a.ExecutablePath,b.ExecutablePath,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.CommandLine)=>(a,b)=>string.Compare(a.CommandLine,b.CommandLine,StringComparison.CurrentCulture),
        _=>null
    };

    int CompareProcessRows(PerformanceProcessRow a,PerformanceProcessRow b,Comparison<PerformanceProcessRow> key)
    {
        int c=b.Pinned.CompareTo(a.Pinned);if(c!=0)return c;
        if(key!=null)
        {
            c=key(a,b);
            if(sortProperty==null||sortDirection==ListSortDirection.Descending)c=-c;
            if(c!=0)return c;
        }
        c=string.Compare(a.Process,b.Process,StringComparison.CurrentCulture);if(c!=0)return c;
        c=a.Pid.CompareTo(b.Pid);return c!=0?c:a.Started.CompareTo(b.Started);
    }

    // Moves only the rows outside the longest run already in order, each directly after its
    // ordered predecessor: one changed row is one Move, and unchanged rows stay in place.
    void OrderProcessItems()
    {
        int n=processItems.Count;if(n<2)return;
        var key=ProcessKeyComparer(sortProperty??(selected==Ram?"Memory":"SortUsage"));
        var target=processItems.OrderBy(x=>x,Comparer<PerformanceProcessRow>.Create((a,b)=>CompareProcessRows(a,b,key))).ToArray();
        var rank=new Dictionary<PerformanceProcessRow,int>(n);for(int i=0;i<n;i++)rank[target[i]]=i;
        var ranks=processItems.Select(x=>rank[x]).ToArray();
        // Longest increasing subsequence of the current ranks (patience sorting).
        var tails=new List<int>();var previous=new int[n];
        for(int i=0;i<n;i++)
        {
            int lo=0,hi=tails.Count;
            while(lo<hi){int mid=(lo+hi)/2;if(ranks[tails[mid]]<ranks[i])lo=mid+1;else hi=mid;}
            previous[i]=lo>0?tails[lo-1]:-1;
            if(lo==tails.Count)tails.Add(i);else tails[lo]=i;
        }
        if(tails.Count==n)return;
        var keep=new HashSet<int>();for(int i=tails[^1];i>=0;i=previous[i])keep.Add(ranks[i]);
        for(int t=0;t<n;t++)
        {
            if(keep.Contains(t))continue;
            int from=processItems.IndexOf(target[t]),to=0;
            if(t>0){int p=processItems.IndexOf(target[t-1]);to=from<p?p:p+1;}
            if(from!=to)processItems.Move(from,to);
        }
    }
}
