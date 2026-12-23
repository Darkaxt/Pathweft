using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;

namespace FileExplorer;

// Self-update, the way Shelf does it (vault: Shelf/Self-update.md):
//   • check 3 s after launch and every 60 minutes — this app stays open for days, and a release
//     published in the morning was otherwise invisible until a restart;
//   • a check that fails (offline, timeout, GitHub rate limit or 5xx, an unreadable answer) throws,
//     so it is never mistaken for "nothing newer": the manual check says it couldn't check, the
//     automatic one stays quiet and tries again next hour;
//   • an automatic check that finds a release only lights the dot on the sidebar update button
//     (UPDATE-03); "Later" just closes the window and the dot stays;
//   • updating verifies the installer size and published SHA-256, then starts
//     the protected installer with this process's identity and installation path.
//     Setup waits for actual exit, stops only the owned helper, and restarts it.
public static class Updater
{
    public const string Repo = "Darkaxt/Pathweft";

    public record Release(Version Version, string Tag, string Notes, string AssetUrl, long AssetSize, string Sha256, LightAsset Light = null, LightAsset Older = null)
    {
        public Package Full => new(AssetUrl, AssetSize, Sha256, $"Pathweft-{Version}-setup.exe", false);
    }
    /// LIGHT-01: a light package of the release and its description (base versions, their file list hashes).
    public record LightAsset(string Name, string InfoUrl, string Url, long Size, string Sha256);
    /// What gets downloaded and run: the full installer or the light package.
    public record Package(string Url, long Size, string Sha256, string FileName, bool Light);
    /// LIGHT-02: the package chosen before downloading, and why the full installer when it is the full one.
    public record Choice(Package Package, string Reason);
    public record DownloadProgress(string Stage,long Received,long Total);

    // the self-test points this at an owned fixture installation
    internal static string InstalledRoot = AppContext.BaseDirectory;

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };

    // the self-test points this at an unreachable host or a local server that answers 403
    internal static string Feed = $"https://api.github.com/repos/{Repo}/releases/latest";

    public const string CheckFailed = "Couldn't check for updates — no connection or GitHub is busy. Try again later.";

    /// True for the exceptions a failed check throws (as opposed to a bug).
    public static bool Failed(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException;

    /// The latest release when it is newer than what's running, else null. Throws when the check
    /// itself failed (see Failed). LIGHT-03: reinstall also returns the running version, for the full
    /// installer after a light update whose written files didn't match.
    public static async Task<Release> Check(bool manual,CancellationToken token=default,bool reinstall=false)
    {
        var release = await Latest(token);
        if (release == null) return null;
        if (release.Version < Current || (release.Version == Current && !reinstall)) return null;
        return release;
    }

    /// The latest release as published, whatever its version; null when it has no installer.
    /// Throws when GitHub couldn't be asked or its answer couldn't be read.
    public static async Task<Release> Latest(CancellationToken token=default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
        request.Headers.UserAgent.ParseAdd("Pathweft");
        using var response = await http.SendAsync(request,token);
        response.EnsureSuccessStatusCode(); // 403 (rate limit) and 5xx are failures, not "nothing new"
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var root = json.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) throw new JsonException($"tag {tag} is not a version");
        var asset = root.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(a => (a.GetProperty("name").GetString() ?? "").EndsWith("setup.exe", StringComparison.OrdinalIgnoreCase));
        if (asset.ValueKind != JsonValueKind.Object) return null; // a release without an installer: nothing to install
        // GitHub publishes each asset's SHA-256 as "sha256:<hex>"; older assets have none
        static string Digest(JsonElement a) => a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { } value && value.StartsWith("sha256:") ? value[7..] : null;
        JsonElement Named(string name) => root.GetProperty("assets").EnumerateArray().FirstOrDefault(a => string.Equals(a.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase));
        LightAsset Light(string name)
        {
            var info = Named(name + ".json");
            var package = Named(name + ".exe");
            return info.ValueKind == JsonValueKind.Object && package.ValueKind == JsonValueKind.Object
                ? new(name + ".exe", info.GetProperty("browser_download_url").GetString(), package.GetProperty("browser_download_url").GetString(), package.GetProperty("size").GetInt64(), Digest(package)) : null;
        }
        return new Release(version, tag, root.GetProperty("body").GetString() ?? "",
                           asset.GetProperty("browser_download_url").GetString(), asset.GetProperty("size").GetInt64(),
                           Digest(asset), Light($"Pathweft-{version}-update"), Light($"Pathweft-{version}-update-older"));
    }

    /// LIGHT-02: decide before downloading. The light package only when this installation is exactly one of the
    /// releases it was built from (LIGHT-05: its "bases", the previous release and earlier ones, so a skipped release
    /// still gets it): the same version, the same release-manifest.json and every file it lists unchanged.
    /// Anything else means the full installer, with the reason. Only cancellation throws.
    /// LIGHT-06: the normal light package updates the newest releases, the older one those before them.
    public static async Task<Choice> Choose(Release release, IProgress<DownloadProgress> progress, CancellationToken token)
    {
        if (release.Light == null) return new(release.Full, "no light update was published for this release");
        var (choice, listed) = await Choose(release, release.Light, progress, token);
        if (!listed && release.Older != null) (choice, _) = await Choose(release, release.Older, progress, token);
        return choice;
    }

    /// Listed: false only when the package's description was read and does not name the installed version.
    static async Task<(Choice Choice, bool Listed)> Choose(Release release, LightAsset light, IProgress<DownloadProgress> progress, CancellationToken token)
    {
        (Choice, bool) Full(string reason, bool listed = true) => (new(release.Full, reason), listed);
        if (light.Sha256 == null) return Full("the light update has no published checksum");
        JsonElement description;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, light.InfoUrl);
            request.Headers.UserAgent.ParseAdd("Pathweft");
            using var response = await http.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            description = json.RootElement.Clone();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException || (error is TaskCanceledException && !token.IsCancellationRequested))
        { return Full("the light update's description couldn't be read"); }
        string baseText, manifestSha, installer, sha; long bytes;
        try
        {
            if (description.GetProperty("version").GetString() != release.Version.ToString()) return Full("the light update describes another release");
            baseText = description.GetProperty("base").GetString(); manifestSha = description.GetProperty("baseManifestSha256").GetString();
            installer = description.GetProperty("installer").GetString(); sha = description.GetProperty("sha256").GetString(); bytes = description.GetProperty("bytes").GetInt64();
            // LIGHT-05: every release the package updates; this installation's own entry when it is one of them
            if (description.TryGetProperty("bases", out var bases) && bases.ValueKind == JsonValueKind.Array)
            {
                var offered = bases.EnumerateArray().Select(b => (Version: b.GetProperty("version").GetString(), Sha: b.GetProperty("manifestSha256").GetString())).ToList();
                var mine = offered.FirstOrDefault(b => Version.TryParse(b.Version, out var v) && v == Current);
                if (mine.Version == null)
                    return Full(offered.Count == 1 ? $"the light update only updates {offered[0].Version}" : $"the light update updates {offered[^1].Version} to {offered[0].Version}, not {Current}", listed: false);
                baseText = mine.Version; manifestSha = mine.Sha;
            }
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException)
        { return Full("the light update's description is incomplete"); }
        if (!Version.TryParse(baseText, out var from) || installer != light.Name || bytes != light.Size || !string.Equals(sha, light.Sha256, StringComparison.OrdinalIgnoreCase))
            return Full("the light update's description doesn't match its download");
        if (from != Current) return Full($"the light update only updates {from}", listed: false);
        string listed = Path.Combine(InstalledRoot, "release-manifest.json");
        if (!File.Exists(listed)) return Full("this installation has no file list");
        byte[] manifest = await File.ReadAllBytesAsync(listed, token);
        if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(manifest)).Equals(manifestSha, StringComparison.OrdinalIgnoreCase))
            return Full($"the installed file list isn't the one of Pathweft {from}");
        var files = new List<(string Path, long Bytes, string Sha256)>();
        try
        {
            using var parsed = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(manifest).TrimStart((char)0xFEFF));
            foreach (var file in parsed.RootElement.GetProperty("files").EnumerateArray())
                files.Add((file.GetProperty("path").GetString(), file.GetProperty("bytes").GetInt64(), file.GetProperty("sha256").GetString()));
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        { return Full("the installed file list can't be read"); }
        string root = Path.GetFullPath(InstalledRoot);
        long total = files.Sum(file => file.Bytes), done = 0, reported = -1;
        string differs = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        progress?.Report(new("Checking installed files", 0, total));
        try
        {
            await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop.Token }, async (file, cancel) =>
            {
                string path = Path.GetFullPath(Path.Combine(root, file.Path));
                bool same = false;
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    same = stream.Length == file.Bytes && Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancel)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
                }
                if (!same) { Interlocked.CompareExchange(ref differs, file.Path, null); stop.Cancel(); return; }
                long now = Interlocked.Add(ref done, file.Bytes), percent = total > 0 ? now * 100 / total : 100;
                if (Interlocked.Exchange(ref reported, percent) != percent) progress?.Report(new("Checking installed files", now, total));
            });
        }
        catch (OperationCanceledException) when (differs != null && !token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Full("an installed file couldn't be read"); }
        if (differs != null) return Full($"an installed file differs from Pathweft {from} ({differs})");
        return (new(new(light.Url, light.Size, light.Sha256, installer, true), null), true);
    }


    /// Downloads the full installer, reporting progress. Returns its path.
    public static Task<string> Download(Release release, IProgress<DownloadProgress> progress, CancellationToken token) => Download(release.Full, progress, token);

    /// Downloads the chosen package (full installer or light update), reporting progress. Returns its path.
    public static async Task<string> Download(Package release, IProgress<DownloadProgress> progress, CancellationToken token)
    {
        var path = UpdateDownloads.Create(release.FileName);
        bool complete=false;
        try
        {
        using (var response = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, token))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? release.Size;
            using var source = await response.Content.ReadAsStreamAsync(token);
            using var file = File.Create(path);
            var buffer = new byte[128 * 1024];
            long done = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, token)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, n), token);
                done += n;
                progress?.Report(new("Downloading",done,total));
            }
        }
        // Size check, as in Shelf: a truncated download would otherwise be run as an installer.
        progress?.Report(new("Checking update",0,0));
        var length = new FileInfo(path).Length;
        if (length != release.Size)
        {
            File.Delete(path);
            throw new IOException($"Download is {MainWindow.Fmt(length)}, expected {MainWindow.Fmt(release.Size)}");
        }
        // The size catches a cut-off download; the checksum catches everything else. This file is about
        // to be run as an installer, so one that differs from what was published never is.
        if (release.Sha256 != null)
        {
            string actual;
            using (var file = File.OpenRead(path)) actual = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,token));
            if (!actual.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
                throw new IOException("The download doesn't match the checksum GitHub published for it");
            }
        }
        token.ThrowIfCancellationRequested();
        complete=true;return path;
        }
        finally{if(!complete)UpdateDownloads.Discard(path);}
    }

    /// Start the protected update. Setup observes this exact process's exit;
    /// manual installs do not force-close other windows or active transfers.
    public static bool InstallAndRestart(string installer,string expectedSha256,Version version)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(expectedSha256))throw new IOException("Protected updates require a published SHA-256 checksum.");
            // Keep the checked file non-writable from hashing through elevated
            // process creation, when Windows maps the installer image.
            using var held=new FileStream(installer,FileMode.Open,FileAccess.Read,FileShare.Read);
            string actual=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(held));
            if(!actual.Equals(expectedSha256,StringComparison.OrdinalIgnoreCase))throw new IOException("The installer changed after download verification.");
            var launch=new ProcessStartInfo(installer){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
            using var caller=Process.GetCurrentProcess();
            foreach(var argument in InstallationArguments(caller.Id,caller.StartTime.ToUniversalTime().ToFileTimeUtc(),AppContext.BaseDirectory))launch.ArgumentList.Add(argument);
            using var process=Process.Start(launch)??throw new IOException("The installer did not start.");
            try{UpdateDownloads.Handoff(installer,process);Started(version,process);}
            catch
            {
                // Setup is waiting for this exact caller to exit. If its durable
                // handoff cannot be saved, retire only that uncommitted launch.
                if(!process.HasExited)process.Kill(entireProcessTree:true);
                process.WaitForExit();Forget();throw;
            }
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; } // ERROR_CANCELLED: UAC declined
    }

    // UPDATE-04 (owner, 2026-11-24, after an update from 1.1.95 to 1.1.96 left 1.1.95 in place: "So it did crash on
    // the other update"): setup writes its log to SetupLog (the last attempt's is kept), and the update it was started for
    // is recorded. On its next start Pathweft compares its own version with that record and reports an update that was
    // not installed, or installed with a problem, with setup's reason and its log. A failed update reopens Pathweft.
    internal static string SetupLog=>Path.Combine(UpdateDownloads.Root,"setup.log");
    static string Record=>Path.Combine(UpdateDownloads.Root,"started-update.json");
    internal sealed record StartedUpdate(string Version,int Installer,long InstallerCreated);
    internal sealed record Outcome(Version Version,bool Installed,string Failure,string Log,string Excerpt);
    static void Started(Version version,Process setup)
    {
        string pending=Record+".new";
        File.WriteAllText(pending,JsonSerializer.Serialize(new StartedUpdate(version.ToString(3),setup.Id,setup.StartTime.ToUniversalTime().ToFileTimeUtc())));
        File.Move(pending,Record,true);
    }
    static void Forget(){try{File.Delete(Record);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){Trace.TraceWarning("Update record retained: "+error.Message);}}
    /// The update the last start of setup was for, once setup has exited; null when none was started or it was installed
    /// without a problem. The record is consumed: an outcome is reported once.
    internal static async Task<Outcome> TakeOutcomeAsync(CancellationToken token)
    {
        StartedUpdate started;
        try{started=JsonSerializer.Deserialize<StartedUpdate>(await File.ReadAllTextAsync(Record,token));}
        catch(Exception error)when(error is FileNotFoundException or DirectoryNotFoundException){return null;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){Trace.TraceWarning("Update record unreadable: "+error.Message);Forget();return null;}
        if(started==null||!Version.TryParse(started.Version,out var version)){Forget();return null;}
        // Setup reopens Pathweft just before it exits: its log is complete once it has.
        using(var setup=UpdateDownloads.Living(started.Installer,started.InstallerCreated))if(setup!=null)await setup.WaitForExitAsync(token);
        Forget();
        string[] lines=[];
        try
        {
            using var stream=new FileStream(SetupLog,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader=new StreamReader(stream);
            lines=(await reader.ReadToEndAsync(token)).Split('\n').Select(line=>line.TrimEnd('\r')).ToArray();
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){Trace.TraceWarning("Setup log unreadable: "+error.Message);}
        string failure=Failure(lines);bool installed=Current>=version;
        if(installed&&failure==null)return null;
        return new(version,installed,failure??"Setup ended without installing it and logged no reason.",File.Exists(SetupLog)?SetupLog:null,
            string.Join(Environment.NewLine,lines.Where(line=>line.Length>0).TakeLast(60).Select(Message)));
    }
    // Setup's log lines start with the date and time ("2026-11-24 14:41:20.123   Message"); a message box's text
    // follows on lines of its own, without one.
    static bool Stamped(string line)=>line.Length>23&&char.IsDigit(line[0])&&line[4]=='-'&&line[10]==' ';
    internal static string Message(string line)=>Stamped(line)?line[23..].TrimStart():line;
    /// The reason setup gave: the failure Pathweft's setup script logged, with the last error behind it Inno Setup
    /// logged (a message box, suppressed or answered, an exception or a failed file operation).
    internal static string Failure(IReadOnlyList<string> raw)
    {
        const string Marker="Pathweft update failure: ";
        var lines=raw.Select(Message).ToList();
        string failure=lines.LastOrDefault(line=>line.StartsWith(Marker,StringComparison.Ordinal))?[Marker.Length..];
        string Text(int at)=>string.Join(" ",raw.Skip(at+1).TakeWhile(line=>!Stamped(line)).Select(line=>line.Trim()).Where(line=>line.Length>0).Take(6));
        var causes=new List<string>();
        for(int i=0;i<raw.Count;i++)
        {
            if(!Stamped(raw[i]))continue;
            string line=lines[i],cause=null;
            if(line.Contains("message box (",StringComparison.OrdinalIgnoreCase))cause=Text(i);
            else if(line.StartsWith("Exception message:",StringComparison.Ordinal))cause=line["Exception message:".Length..].Trim() is {Length:>0} same?same:Text(i);
            else if(line.Contains(" failed. Error ",StringComparison.Ordinal))cause=line;
            if(!string.IsNullOrWhiteSpace(cause))causes.Add(cause);
        }
        // Setup's own failure window repeats the logged failure; the cause is the error before it.
        string reason=causes.LastOrDefault(cause=>failure==null||!(failure.Contains(cause,StringComparison.Ordinal)||cause.Contains(failure,StringComparison.Ordinal)));
        if(failure==null)return reason;
        return reason==null?failure:failure+" ("+reason.TrimEnd('.')+")";
    }
    internal static string[] InstallationArguments(int pid,long created,string directory)
    {
        static string ColorArgument(string name,Color value)=>"/UPDATE"+name+"="+(value.R|value.G<<8|value.B<<16);
        var background=Appearance.Background;
        var track=Appearance.Resolve("#1AFFFFFF");
        byte Blend(byte foreground,byte behind)=>(byte)((foreground*track.A+behind*(255-track.A)+127)/255);
        var opaqueTrack=Color.FromRgb(Blend(track.R,background.R),Blend(track.G,background.G),Blend(track.B,background.B));
        return new[]{"/VERYSILENT","/SUPPRESSMSGBOXES","/NORESTART","/RESTARTAPP=1","/LOG="+SetupLog,"/WAITPID="+pid,
            "/WAITCREATED="+created.ToString("X16"),"/DIR="+directory.TrimEnd('\\'),
            ColorArgument("BACK",Appearance.Background),ColorArgument("INK",Appearance.Resolve("#E8EEF6")),
            ColorArgument("MUTED",Appearance.Resolve("#8A97AA")),ColorArgument("ACCENT",Appearance.Accent),ColorArgument("TRACK",opaqueTrack)};
    }
}
