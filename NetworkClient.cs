using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// NET-07 client: the network monitor service's local pipe (THERM-01: also the hardware service's, HardwareClient) (docs/NETWORK-MONITOR.md
// section 5). One JSON request per line, one JSON answer per line, on one kept
// connection; requests take turns. A pipe that does not connect within
// ConnectTimeout means "absent" (null), remembered for AbsentFor.
internal sealed class NetworkClient(string pipeName, string serviceName = "network monitor service") : IDisposable
{
    internal const string ServicePipe = "Pathweft.Network.v1";
#if DEBUG
    // Verification points the MCP server process at a fake service.
    internal static NetworkClient Shared { get; } = new(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_NETWORK_PIPE") is { Length: > 0 } pipe ? pipe : ServicePipe);
#else
    internal static NetworkClient Shared { get; } = new(ServicePipe);
#endif
    internal static TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(250), ReplyTimeout = TimeSpan.FromSeconds(15), AbsentFor = TimeSpan.FromSeconds(5);
    readonly SemaphoreSlim turn = new(1, 1);
    NamedPipeClientStream pipe;
    StreamReader reader;
    long absentUntil;
    internal string PipeName => pipeName;
    // Why the last request failed (absent service, access denied, service error).
    internal string LastError { get; private set; }

    // The answer's root, or null when the service is absent. A service refusal
    // (ok:false) throws InvalidOperationException with its error text.
    internal async Task<JsonElement?> RequestAsync(string op, object arguments, CancellationToken token)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref absentUntil)) return null;
        var request = (arguments == null ? null : JsonSerializer.SerializeToNode(arguments) as JsonObject) ?? new JsonObject();
        request["v"] = 1; request["op"] = op;
        string line = request.ToJsonString();
        await turn.WaitAsync(token).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                bool fresh = pipe == null, sent = false;
                if (fresh && !await ConnectAsync(token).ConfigureAwait(false)) return null;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(ReplyTimeout);
                    var bytes = Encoding.UTF8.GetBytes(line + "\n");
                    await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
                    // Audit issue 156: the service acts on the newline the write delivered, so the request counts as sent here.
                    sent = true;
                    await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
                    string answer = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) ?? throw new IOException("the service closed the connection");
                    using var document = JsonDocument.Parse(answer);
                    var root = document.RootElement.Clone();
                    if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                    {
                        string error = root.TryGetProperty("error", out var e) ? e.GetString() : "request refused";
                        LastError = error;
                        throw new InvalidOperationException(error);
                    }
                    LastError = null;
                    return root;
                }
                catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    Close();
                    // NET-32: a request cancelled by its caller leaves its answer unread on the kept connection;
                    // reusing it would hand every later request the previous request's answer.
                    if (token.IsCancellationRequested) throw;
                    // A kept connection may have been closed by a service restart: retry once on a new one, but only when the
                    // request never reached the pipe; once sent, a lost answer is reported, never sent again (audit issue 156: a
                    // repeated cooler change or curve would be applied twice).
                    if (fresh || attempt > 0 || sent) { LastError = error is OperationCanceledException ? $"The {serviceName} did not answer in time." : error.Message; throw new InvalidOperationException(LastError, error); }
                }
            }
        }
        finally { turn.Release(); }
    }

    async Task<bool> ConnectAsync(CancellationToken token)
    {
        // Read and write only: an InOut client asks GENERIC_WRITE, which includes creating a pipe instance, and the hardware
        // service grants Authenticated Users read/write without it (THERM-01). Identification: the service may learn who
        // asks but cannot act as them.
        var client = new NamedPipeClientStream(".", pipeName, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            await client.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        {
            client.Dispose();
            LastError = error is UnauthorizedAccessException ? $"Access to the {serviceName} was denied for this user." : $"The {serviceName} is not running.";
            Interlocked.Exchange(ref absentUntil, Environment.TickCount64 + (long)AbsentFor.TotalMilliseconds);
            return false;
        }
        pipe = client;
        reader = new StreamReader(client, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
        return true;
    }

    void Close()
    {
        reader?.Dispose(); reader = null;
        pipe?.Dispose(); pipe = null;
    }

    internal void ForgetAbsence() => Interlocked.Exchange(ref absentUntil, 0);

    public void Dispose()
    {
        turn.Wait();
        try { Close(); } finally { turn.Release(); }
    }
}

// Parsed answers used by the Network view and the MCP tools.
internal sealed record NetworkTraffic(long In, long Out)
{
    internal long Total => In + Out;
    internal static NetworkTraffic Of(JsonElement e) => new(Long(e, "in"), Long(e, "out"));
    internal static long Long(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
}

internal sealed record NetworkGap(DateTimeOffset Start, DateTimeOffset End, string Reason)
{
    internal static NetworkGap[] Parse(JsonElement root)
    {
        if (!root.TryGetProperty("gaps", out var gaps) || gaps.ValueKind != JsonValueKind.Array) return [];
        var list = new List<NetworkGap>();
        foreach (var g in gaps.EnumerateArray())
            if (g.ValueKind == JsonValueKind.Array && g.GetArrayLength() >= 3 && DateTimeOffset.TryParse(g[0].GetString(), out var s) && DateTimeOffset.TryParse(g[1].GetString(), out var e))
                list.Add(new(s, e, g[2].GetString()));
        return list.ToArray();
    }
    internal static string Describe(string reason) => reason switch
    {
        "service_stopped" => "service stopped",
        "lost_events" => "events lost",
        "sleep" => "sleep",
        "clock_change" => "clock change",
        "cleared" => "cleared",
        _ => reason
    };
}
