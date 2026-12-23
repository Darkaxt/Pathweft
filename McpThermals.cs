using System.Globalization;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

// THERM-12 (docs/THERMALS.md): get_thermals, read only, from the hardware service's pipe (the same answers the taskbar
// readout and the Thermals page read) and the System log's stability events.
internal static partial class McpTools
{
    static async Task<JsonElement> Hardware(string op,object request,CancellationToken cancel)=>
        await HardwareClient.Shared.RequestAsync(op,request,cancel)??throw new InvalidOperationException((HardwareClient.Shared.LastError??"The Pathweft hardware service is not running.")+" Thermal data comes from that service, installed with Pathweft.");

    static async Task<object> ThermalsAnswer(Arguments arguments,int limit,CancellationToken cancel)
    {
        string metric=arguments.Text("metric",max:40)??"cpu_temp";
        if(!HardwareClient.HistoryMetrics.Contains(metric))throw new ArgumentException("metric must be one of "+string.Join(", ",HardwareClient.HistoryMetrics));
        var (start,end)=NetworkRange(arguments);
        var snapshot=await Hardware("snapshot",null,cancel);
        var health=await Hardware("health",null,cancel);
        var history=await Hardware("history",new{metric,from=DateTimeOffset.FromUnixTimeSeconds(start).ToString("O",CultureInfo.InvariantCulture),to=DateTimeOffset.FromUnixTimeSeconds(end).ToString("O",CultureInfo.InvariantCulture)},cancel);
        var spikes=await Hardware("spikes",new{limit=Math.Min(limit,1000)},cancel);
        // THERM-33: the cooler events of the range (THRM's timeline). Issue 109: when they cannot be read, events is null with
        // events_error saying why, never an empty list that reads as no events.
        object[] events=null;string eventsError=null;
        try
        {
            var timeline=await HardwareClient.TimelineAsync(DateTimeOffset.FromUnixTimeSeconds(start),DateTimeOffset.FromUnixTimeSeconds(end),cancel);
            if(timeline==null)eventsError=HardwareClient.Shared.LastError??"The hardware service did not answer.";
            else events=timeline.Select(e=>(object)new{time=DateTimeOffset.FromUnixTimeMilliseconds(e.T).ToString("O",CultureInfo.InvariantCulture),kind=e.Kind,@event=e.Label}).ToArray();
        }
        catch(InvalidOperationException ex){eventsError=ex.Message;}
        using var stability=new StabilityWatcher();
        stability.Start(TimeSpan.FromDays(7));
        var ack=ThermalsSettings.Read().StabilityAck;
        return new
        {
            status="The hardware service's latest reading (null values are unreadable, never 0; CPU temperature needs the PawnIO driver), the maximums since they were last reset, the service's health, the history of one metric over the range ([unix ms, average, maximum] points; the fan metrics in RPM), the cooler events in the range (connected, disconnected, automatic control on or off, curve switched, sleep, resume, service started; null with events_error when they could not be read), the newest spikes (a CPU temperature jump or a hot CPU, with the busiest processes) and the System log's stability events of the last 7 days. Read-only.",
            snapshot,health,history=new{metric,from=IsoSeconds(start),to=IsoSeconds(end),series=history},events,events_error=eventsError,spikes,
            stability_available=stability.Available,
            stability=stability.Since(null).Select(e=>new{time=e.Time.ToString("O",CultureInfo.InvariantCulture),@event=e.Title,serious=e.Serious,whea_id=e.WheaId==0?(int?)null:e.WheaId,@new=ack==null||e.Time>ack}).ToArray()
        };
    }
}
