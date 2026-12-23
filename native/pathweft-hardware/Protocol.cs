using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Pathweft.Hardware;

internal sealed class RequestException(string message) : Exception(message) { }

internal static class Protocol
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly UTF8Encoding Utf8 = new(false, true);
    /// Connections at once: Pathweft, its helper and each MCP process keep up to two (the readings and the laptop's controls).
    private const int Listeners = 16;

    public static async Task Listen(string name, bool console, Func<JsonElement, object> dispatch, ServiceLog log, CancellationToken stop)
    {
        var acl = new PipeSecurity();
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.ReadWrite, AccessControlType.Deny));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        if (console)
        {
            using var identity = WindowsIdentity.GetCurrent();
            acl.AddAccessRule(new(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        }
        var listeners = new List<Task>();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            for (int i = 0; i < Listeners; i++)
                listeners.Add(ListenOne(Create(), lifetime.Token));
            // Every listener normally stays active until cancellation. Do not mask an early listener failure.
            await await Task.WhenAny(listeners).ConfigureAwait(false);
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(listeners).ConfigureAwait(false);
        }

        NamedPipeServerStream Create() => NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, Listeners,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, acl);

        async Task ListenOne(NamedPipeServerStream first, CancellationToken token)
        {
            var next = first;
            while (true)
            {
                using (var pipe = next)
                {
                    try
                    {
                        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                        await Serve(pipe, dispatch, log, token).ConfigureAwait(false);
                    }
                    catch (IOException) { /* Client closed or broke its connection. */ }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                }
                if (token.IsCancellationRequested) return;
                next = Create();
            }
        }
    }

    private static async Task Serve(Stream stream, Func<JsonElement, object> dispatch, ServiceLog log, CancellationToken stop)
    {
        // A request line holds a share code of up to 200,000 characters (MCP import_code and the paste box), JSON-escaped
        // (audit issue 96), and a local cooler firmware image of up to 2 MiB as base64 (THERM-54, audit issue 214).
        const int max = 3 * 1024 * 1024;
        byte[] buffer = new byte[4096];
        using var line = new MemoryStream();
        bool over = false;
        using var writer = new StreamWriter(stream, Utf8, leaveOpen: true) { NewLine = "\n" };
        while (true)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(), stop).ConfigureAwait(false);
            if (count == 0) return;
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (line.Length < max) line.WriteByte(buffer[i]);
                    else over = true;
                    continue;
                }
                string answer = over ? Error("bad request") : Answer(line.GetBuffer().AsMemory(0, (int)line.Length), dispatch, log);
                line.SetLength(0);
                over = false;
                await writer.WriteLineAsync(answer.AsMemory(), stop).ConfigureAwait(false);
                await writer.FlushAsync(stop).ConfigureAwait(false);
            }
        }
    }

    private static string Answer(ReadOnlyMemory<byte> line, Func<JsonElement, object> dispatch, ServiceLog log)
    {
        try
        {
            using var request = JsonDocument.Parse(line);
            var root = request.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) ||
                v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version != 1 ||
                !root.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String)
                return Error("bad request");
            return JsonSerializer.Serialize(dispatch(root), Json);
        }
        catch (JsonException) { return Error("bad request"); }
        catch (RequestException ex) { return Error(ex.Message); }
        catch (Exception ex) { log.Write("Request failed: " + ex.Message); return Error("request failed"); }
    }

    private static string Error(string text) => JsonSerializer.Serialize(new { ok = false, error = text }, Json);
}

internal sealed class ServiceLog(string directory)
{
    private readonly object sync = new();
    public volatile bool Verbose;

    public void Debug(string message)
    {
        if (Verbose) Write("[debug] " + message);
    }

    public void Write(string message)
    {
        lock (sync)
        {
            try
            {
                string path = Path.Combine(directory, "service.log");
                string line = $"{DateTimeOffset.UtcNow:O} {message.Replace('\r', ' ').Replace('\n', ' ')}{Environment.NewLine}";
                if (line.Length > 8192) line = line[..8192] + Environment.NewLine;
                if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(line) > 1024 * 1024)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
