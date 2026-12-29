using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileExplorer;

// DL-04, DL-11, DL-14, DL-17..DL-21, DL-27..DL-29: settings.json schema and Credential Manager helpers for Downloads.
internal sealed class DownloadsSettings
{
    [JsonPropertyName("dir")] public string Dir { get; set; } = DefaultDir();
    [JsonPropertyName("max_concurrent")] public int MaxConcurrent { get; set; } = 5;
    /// DL-48: above 0 it counts instead of the number: one more starts while all together are slower.
    [JsonPropertyName("concurrent_below_kbps")] public int ConcurrentBelowKbps { get; set; }
    [JsonPropertyName("connections_per_server")] public int ConnectionsPerServer { get; set; } = 8;
    [JsonPropertyName("max_download_kbps")] public int MaxDownloadKbps { get; set; }
    [JsonPropertyName("max_upload_kbps")] public int MaxUploadKbps { get; set; }
    [JsonPropertyName("seeding")] public string Seeding { get; set; } = "none";
    [JsonPropertyName("seed_ratio")] public double SeedRatio { get; set; } = 1.0;
    [JsonPropertyName("seed_minutes")] public int SeedMinutes { get; set; } = 60;
    [JsonPropertyName("engine"), JsonConverter(typeof(EngineOptionsConverter))] public Dictionary<string, string> Engine { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("byparr")] public DownloadsByparrSettings Byparr { get; set; } = new();
    [JsonPropertyName("agent")] public DownloadsAgentSettings Agent { get; set; } = new();
    [JsonPropertyName("torbox")] public DownloadsTorBoxSettings TorBox { get; set; } = new();
    [JsonPropertyName("clicknload")] public DownloadsClickNLoadSettings ClickNLoad { get; set; } = new();
    [JsonPropertyName("proxy")] public DownloadsProxySettings Proxy { get; set; } = new();
    [JsonPropertyName("sites")] public List<DownloadsSiteSignIn> Sites { get; set; } = [];
    [JsonPropertyName("schedule")] public DownloadsScheduleSettings Schedule { get; set; } = new();
    [JsonPropertyName("folders")] public DownloadsFoldersSettings Folders { get; set; } = new();
    [JsonPropertyName("unpack")] public DownloadsUnpackSettings Unpack { get; set; } = new();
    [JsonPropertyName("hosts")] public DownloadsHostsSettings Hosts { get; set; } = new();
    [JsonPropertyName("mega")] public DownloadsMegaSettings Mega { get; set; } = new();
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }

    // #238: honor the Windows Downloads known folder (SHGetKnownFolderPath FOLDERID_Downloads).
    internal static string DefaultDir()
    {
        string known = MainWindow.DownloadsFolder();
        if (!string.IsNullOrWhiteSpace(known)) return known;
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(user) ? Path.Combine(Settings.Dir, "Downloads") : Path.Combine(user, "Downloads");
    }

    internal static List<DownloadsFolderRule> DefaultFolderRules() =>
    [
        new() { Name = "Video", Types = ["mkv", "mp4", "avi", "mov", "wmv", "webm", "m4v"], Dir = "Video" },
        new() { Name = "Audio", Types = ["mp3", "flac", "wav", "aac", "ogg", "m4a", "opus"], Dir = "Audio" },
        new() { Name = "Images", Types = ["jpg", "jpeg", "png", "gif", "webp", "bmp", "svg"], Dir = "Images" },
        new() { Name = "Documents", Types = ["pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "epub"], Dir = "Documents" },
        new() { Name = "Archives", Types = ["zip", "rar", "7z", "tar", "gz", "xz", "bz2", "iso"], Dir = "Archives" },
        new() { Name = "Programs", Types = ["exe", "msi", "msix", "appx", "bat", "ps1"], Dir = "Programs" },
        new() { Name = "Torrents", Types = ["torrent"], Dir = "Torrents" },
    ];

    internal void Normalize()
    {
        Dir = string.IsNullOrWhiteSpace(Dir) ? DefaultDir() : Dir;
        MaxConcurrent = Math.Clamp(MaxConcurrent, 1, 16);
        ConcurrentBelowKbps = Math.Max(0, ConcurrentBelowKbps);
        ConnectionsPerServer = Math.Clamp(ConnectionsPerServer, 1, 16);
        MaxDownloadKbps = Math.Max(0, MaxDownloadKbps);
        MaxUploadKbps = Math.Max(0, MaxUploadKbps);
        if (Seeding is not ("none" or "ratio1" or "hour1" or "until" or "always")) Seeding = "none";
        SeedRatio = Math.Max(0, SeedRatio);
        SeedMinutes = Math.Max(0, SeedMinutes);
        Engine ??= new(StringComparer.Ordinal);
        Byparr ??= new();
        if (string.IsNullOrWhiteSpace(Byparr.Url)) Byparr.Url = "http://localhost:8191";
        Agent ??= new();
        TorBox ??= new();
        if (TorBox.Use is not ("both" or "torrents" or "hosters")) TorBox.Use = "both";
        ClickNLoad ??= new();
        Proxy ??= new();
        Proxy.Bypass ??= [];
        Sites ??= [];
        Schedule ??= new();
        Schedule.Days ??= [1, 2, 3, 4, 5];
        Folders ??= new();
        Folders.Rules ??= [];
        Unpack ??= new();
        Hosts ??= new();
        Mega ??= new();
        Mega.FolderMinutes = Math.Clamp(Mega.FolderMinutes, 0, 60);
        if (Mega.Damaged is not ("keep" or "delete" or "again_keep" or "again_delete")) Mega.Damaged = "keep";
    }
}

internal sealed class DownloadsByparrSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; } = "http://localhost:8191";
}

internal sealed class DownloadsProxySettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("address")] public string Address { get; set; } = "";
    [JsonPropertyName("user")] public string User { get; set; } = "";
    [JsonPropertyName("bypass")] public List<string> Bypass { get; set; } = [];
}

internal sealed class DownloadsSiteSignIn
{
    [JsonPropertyName("host")] public string Host { get; set; } = "";
    [JsonPropertyName("user")] public string User { get; set; } = "";
    /// Saved identity of this sign-in (MEGA-R1): new GUID on every save. Never shown in UI, logs or program answers.
    [JsonPropertyName("revision"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Revision { get; set; }
}

internal sealed class DownloadsScheduleSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("days")] public List<int> Days { get; set; } = [1, 2, 3, 4, 5];
    [JsonPropertyName("from")] public string From { get; set; } = "08:00";
    [JsonPropertyName("to")] public string To { get; set; } = "18:00";
    [JsonPropertyName("max_download_kbps")] public int MaxDownloadKbps { get; set; } = 1024;
    [JsonPropertyName("max_upload_kbps")] public int MaxUploadKbps { get; set; } = 256;
}

internal sealed class DownloadsFoldersSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("rules")] public List<DownloadsFolderRule> Rules { get; set; } = [];
}

internal sealed class DownloadsFolderRule
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("types")] public List<string> Types { get; set; } = [];
    [JsonPropertyName("dir")] public string Dir { get; set; } = "";
}

internal sealed class DownloadsHostsSettings
{
    [JsonPropertyName("dailyUpdate")] public bool DailyUpdate { get; set; }
}

/// MEGA-R7 to MEGA-R9.
internal sealed class DownloadsMegaSettings
{
    /// At the transfer limit every file of Mega waits, and not only the one that met it.
    [JsonPropertyName("allWait")] public bool AllWait { get; set; }
    [JsonPropertyName("largeNeedPaid")] public bool LargeNeedPaid { get; set; }
    /// How long a folder's list is kept; 0 for not at all.
    [JsonPropertyName("folderMinutes")] public int FolderMinutes { get; set; } = 5;
    /// keep, delete, again_keep or again_delete.
    [JsonPropertyName("damaged")] public string Damaged { get; set; } = "keep";
}

internal sealed class DownloadsUnpackSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("recycle")] public bool Recycle { get; set; }
}

/// DL-20, DL-21: Credential Manager storage for Downloads proxy and site passwords (never written to settings.json or logs).
/// DL-19: engine options as text. The service also takes a number or true and false written by hand, so the app does too.
internal sealed class EngineOptionsConverter : JsonConverter<Dictionary<string, string>>
{
    public override Dictionary<string, string> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("engine is not an object");
        foreach (var option in document.RootElement.EnumerateObject())
            map[option.Name] = option.Value.ValueKind == JsonValueKind.String ? option.Value.GetString() : option.Value.GetRawText(); // the service refuses a wrong one by name
        return map;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, string> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (name, text) in value) writer.WriteString(name, text);
        writer.WriteEndObject();
    }
}

internal static class DownloadsSecrets
{
    internal static string TargetPrefix = "Pathweft/Downloads/";

    internal static string ProxyTarget => TargetPrefix + "Proxy/v1";
    internal static string SiteTarget(string host) => TargetPrefix + "Site/" + (host ?? "").Trim().ToLowerInvariant() + "/v1";

    internal static bool Saved(string target)
    {
        try { return RemoteCredentials.Read(target) is { Length: > 0 }; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    internal static void Save(string target, string user, string secret) =>
        RemoteCredentials.Write(target, string.IsNullOrWhiteSpace(user) ? "Downloads" : user.Trim(), secret);

    internal static void Remove(string target) => RemoteCredentials.Delete(target);
}

/// DL-21: shared site sign-in storage used by both the Downloads settings page and the Add box.
internal static class DownloadSignIns
{
    internal const string Mega = "mega.nz";

    static readonly object endingLock = new();
    static Task ending = Task.CompletedTask;

    /// Saved revision of the Mega sign-in (null when none is saved; "" when saved by an older version without one).
    internal static string MegaRevision(DownloadsClient client = null)
    {
        var site = (client ?? DownloadsClient.Shared).ReadSettings().Sites
            .FirstOrDefault(s => string.Equals(s.Host, Mega, StringComparison.OrdinalIgnoreCase));
        return site == null ? null : site.Revision ?? "";
    }

    /// Done once the service has let go of the session of a sign-in that was saved or removed here. Never fails.
    internal static Task Ending { get { lock (endingLock) return ending; } }

    /// A site with an account of its own kind: the session that was made with the former sign-in ends, at the site too (MEGA-R1).
    static void EndSession(string host, DownloadsClient client)
    {
        if (host != Mega) return;
        client ??= DownloadsClient.Shared;
        lock (endingLock)
        {
            Task previous = ending;
            ending = Task.Run(async () =>
            {
                await previous;
                try
                {
                    if (client.Enabled && await client.IsAliveAsync()) { await client.ForgetSiteAsync(host); return; }
                }
                catch (InvalidOperationException) { return; } // the site could not be told; nothing is kept here
                catch (IOException) { }
                try { DownloadsSecrets.Remove(DownloadsSecrets.TargetPrefix + "Site/" + host + "/session/v1"); }
                catch (System.ComponentModel.Win32Exception) { } // it opens only with the password that is gone
            });
        }
    }

    internal static string NormalizeHost(string input)
    {
        string host = HostOf(input), bare = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
        // One account, whatever name of the site was typed.
        return new[] { Mega, "mega.co.nz", "mega.io" }.Any(m => bare == m || bare.EndsWith("." + m, StringComparison.Ordinal)) ? Mega : host;
    }

    static string HostOf(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        string raw = input.Trim();
        if (raw.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(raw, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            return uri.Host.ToLowerInvariant();
        bool wildcard = raw.StartsWith("*.", StringComparison.Ordinal);
        string body = wildcard ? raw[2..] : raw;
        int slash = body.IndexOfAny(['/', '?', '#']);
        if (slash >= 0) body = body[..slash];
        int colon = body.IndexOf(':');
        if (colon >= 0) body = body[..colon];
        body = body.Trim().ToLowerInvariant();
        if (body.Length == 0) return "";
        return wildcard ? "*." + body : body;
    }

    internal static List<DownloadsSiteSignIn> List(DownloadsClient client = null) =>
        (client ?? DownloadsClient.Shared).ReadSettings().Sites
            .Select(s => new DownloadsSiteSignIn { Host = s.Host, User = s.User })
            .ToList();

    static string ReadSecretOrNull(string target)
    {
        try { return RemoteCredentials.Read(target); }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    static void RestoreSecret(string target, string prevUser, string prevSecret)
    {
        try
        {
            if (prevSecret != null) DownloadsSecrets.Save(target, prevUser, prevSecret);
            else DownloadsSecrets.Remove(target);
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal static string Save(string host, string user, string password, DownloadsClient client = null) =>
        SaveWithRollback(host, user, password, client).Revision;

    /// Saves credential, settings entry and a new revision in one hold of the settings mutex, and returns a rollback that
    /// puts the former sign-in back (with a new revision) only if the saved revision is still the one written here.
    internal static (string Revision, Action Rollback) SaveWithRollback(string host, string user, string password, DownloadsClient client = null)
    {
        string normalized = NormalizeHost(host);
        if (normalized.Length == 0) throw new ArgumentException("Enter a host name.", nameof(host));
        string trimmedUser = (user ?? "").Trim();
        if (trimmedUser.Length == 0) throw new ArgumentException("Enter a user name.", nameof(user));
        client ??= DownloadsClient.Shared;
        string target = DownloadsSecrets.SiteTarget(normalized);
        string revision = Guid.NewGuid().ToString("N");
        DownloadsSiteSignIn prevSite = null;
        string prevSecret = null;
        client.WithSettingsLock(() =>
        {
            prevSite = client.ReadSettings().Sites.FirstOrDefault(x => string.Equals(x.Host, normalized, StringComparison.OrdinalIgnoreCase));
            prevSecret = ReadSecretOrNull(target);
            DownloadsSecrets.Save(target, trimmedUser, password ?? "");
            try
            {
                client.UpdateSettings(s =>
                {
                    s.Sites.RemoveAll(x => string.Equals(x.Host, normalized, StringComparison.OrdinalIgnoreCase));
                    s.Sites.Add(new DownloadsSiteSignIn { Host = normalized, User = trimmedUser, Revision = revision });
                });
            }
            catch
            {
                RestoreSecret(target, prevSite?.User ?? trimmedUser, prevSecret);
                throw;
            }
            return true;
        });
        EndSession(normalized, client);
        Action rollback = () =>
        {
            bool restored = client.WithSettingsLock(() =>
            {
                var current = client.ReadSettings().Sites.FirstOrDefault(x => string.Equals(x.Host, normalized, StringComparison.OrdinalIgnoreCase));
                if (current == null || !string.Equals(current.Revision, revision, StringComparison.Ordinal)) return false;
                string curSecret = ReadSecretOrNull(target);
                if (prevSite != null && prevSecret != null)
                {
                    string backRev = Guid.NewGuid().ToString("N");
                    DownloadsSecrets.Save(target, prevSite.User, prevSecret);
                    try
                    {
                        client.UpdateSettings(s =>
                        {
                            s.Sites.RemoveAll(x => string.Equals(x.Host, normalized, StringComparison.OrdinalIgnoreCase));
                            s.Sites.Add(new DownloadsSiteSignIn { Host = prevSite.Host, User = prevSite.User, Revision = backRev });
                        });
                    }
                    catch
                    {
                        RestoreSecret(target, current.User, curSecret);
                        throw;
                    }
                }
                else
                {
                    DownloadsSecrets.Remove(target);
                    try
                    {
                        client.UpdateSettings(s => s.Sites.RemoveAll(x => string.Equals(x.Host, normalized, StringComparison.OrdinalIgnoreCase)));
                    }
                    catch
                    {
                        RestoreSecret(target, current.User, curSecret);
                        throw;
                    }
                }
                return true;
            });
            if (restored) EndSession(normalized, client);
        };
        return (revision, rollback);
    }

    /// MEGA-R1: asks the service once after an explicit save of a mega.nz sign-in (never per file).
    /// Returns the answer while its revision still matches the saved one, or null when not Mega, service is off/unreachable, or superseded.
    internal static async Task<SiteAccount> CheckAfterSaveAsync(string host, string savedRevision, DownloadsClient client = null, CancellationToken cancel = default, bool quietOnError = true)
    {
        if (NormalizeHost(host) != Mega) return null;
        client ??= DownloadsClient.Shared;
        await Ending;
        if (!string.Equals(savedRevision, MegaRevision(client), StringComparison.Ordinal)) return null;
#if DEBUG
        bool overridden = client.ResolverOverrideForVerification != null;
#else
        bool overridden = false;
#endif
        if (!overridden && (!client.Enabled || !await client.IsAliveAsync(cancel))) return null;
        try
        {
            var answer = await client.CheckSiteAsync(Mega, cancel: cancel);
            string answerRev = answer.Revision ?? savedRevision;
            return string.Equals(answerRev, MegaRevision(client), StringComparison.Ordinal) ? answer : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            return quietOnError ? null : new(false, false, ex.Message, Revision: savedRevision);
        }
    }

    internal static async Task<(SiteAccount Checked, Action Rollback)> SaveAndCheckAsync(string host, string user, string password, DownloadsClient client = null, CancellationToken cancel = default)
    {
        var (rev, rollback) = SaveWithRollback(host, user, password, client);
        var checkedAccount = await CheckAfterSaveAsync(host, rev, client, cancel);
        return (checkedAccount, rollback);
    }

    internal static string TroubleOf(SiteAccount account) =>
        account is { Ok: false, Message: { Length: > 0 } msg } ? msg : null;

    internal static void Remove(string host, DownloadsClient client = null)
    {
        string normalized = NormalizeHost(host);
        if (normalized.Length == 0) return;
        client ??= DownloadsClient.Shared;
        string target = DownloadsSecrets.SiteTarget(normalized);
        client.WithSettingsLock(() =>
        {
            var prevSite = client.ReadSettings().Sites.FirstOrDefault(x => string.Equals(x.Host, normalized, StringComparison.OrdinalIgnoreCase));
            string prevSecret = ReadSecretOrNull(target);
            DownloadsSecrets.Remove(target);
            try
            {
                client.UpdateSettings(s => s.Sites.RemoveAll(x => string.Equals(x.Host, normalized, StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                RestoreSecret(target, prevSite?.User, prevSecret);
                throw;
            }
            return true;
        });
        EndSession(normalized, client);
    }
}
