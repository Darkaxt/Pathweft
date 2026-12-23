using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;

namespace FileExplorer;

// LN-19, LN-20 (docs/LENOVO.md): Lenovo update catalogue (download.lenovo.com) and support site (pcsupport.lenovo.com) readers.
// Ported from Lenovo Legion Toolkit (ab16eb1b) VantagePackageDownloader and PCSupportPackageDownloader.

internal sealed class VantageCatalogSource(Func<HttpMessageHandler> handlerFactory = null) : ILenovoCatalogSource
{
    const string CatalogBaseUrl = "https://download.lenovo.com/catalog";
    const int MaxConcurrency = 4;

    public string Name => "vantage";

    public async Task<LenovoCatalogResult> GetPackagesAsync(
        string machineType,
        LenovoOs os,
        LenovoMachineFacts facts,
        IProgress<(int Done, int Total)> progress,
        CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(machineType))
            throw new LenovoCatalogException(LenovoCatalogErrorKind.NotFound, "This PC does not report a Lenovo machine type.");

        string osString = os == LenovoOs.Windows11 ? "win11" : "win10";
        string catalogUrl = $"{CatalogBaseUrl}/{machineType}_{osString}.xml";

        using var client = LenovoUpdateHttp.CreateClient(handlerFactory?.Invoke());
        const string noList = "Lenovo's update catalogue has no list for this machine type and Windows version. The support site may have one.";
        string catalogXml;
        try { catalogXml = await LenovoUpdateHttp.GetStringCappedAsync(client, catalogUrl, cancel).ConfigureAwait(false); }
        catch (LenovoCatalogException ex) when (ex.Kind == LenovoCatalogErrorKind.NotFound)
        {
            throw new LenovoCatalogException(LenovoCatalogErrorKind.NotFound, noList, ex);
        }

        XmlDocument catalogDoc;
        try { catalogDoc = LenovoUpdateHttp.LoadXmlSafe(catalogXml); }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Lenovo's update catalogue could not be read.", ex);
        }

        var defs = new List<(string Location, string Category)>();
        var nodes = catalogDoc.SelectNodes("/packages/package");
        if (nodes != null)
        {
            foreach (var el in nodes.OfType<XmlElement>())
            {
                string loc = el.SelectSingleNode("location")?.InnerText?.Trim();
                string cat = el.SelectSingleNode("category")?.InnerText?.Trim();
                if (!string.IsNullOrWhiteSpace(loc) && !string.IsNullOrWhiteSpace(cat))
                    defs.Add((loc, cat));
            }
        }

        int total = defs.Count;
        progress?.Report((0, total));
        // A machine type the catalogue does not know is answered with an empty list (<packages count="0" />), not with 404.
        if (total == 0)
            throw nodes is { Count: > 0 }
                ? new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Lenovo's update catalogue could not be read.")
                : new LenovoCatalogException(LenovoCatalogErrorKind.NotFound, noList);

        var packages = new LenovoPackage[total];
        int done = 0;
        int skipped = 0;
        LenovoCatalogException lost = null;
        using var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);

        var tasks = new Task[total];
        for (int i = 0; i < total; i++)
        {
            int index = i;
            var def = defs[i];
            tasks[i] = Task.Run(async () =>
            {
                await gate.WaitAsync(cancel).ConfigureAwait(false);
                try
                {
                    var pkg = await FetchPackageAsync(client, def.Location, def.Category, facts, cancel).ConfigureAwait(false);
                    if (pkg != null) packages[index] = pkg;
                    else Interlocked.Increment(ref skipped);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (ex is LenovoCatalogException { Kind: LenovoCatalogErrorKind.NoConnection } gone) Volatile.Write(ref lost, gone);
                    Interlocked.Increment(ref skipped);
                }
                finally
                {
                    gate.Release();
                    int finished = Interlocked.Increment(ref done);
                    progress?.Report((finished, total));
                }
            }, cancel);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        // The connection went away before any package was read: that is no connection, not an empty list.
        if (skipped == total && lost != null) throw lost;
        return new LenovoCatalogResult(packages.Where(p => p != null).ToArray(), skipped, Name);
    }

    async Task<LenovoPackage> FetchPackageAsync(
        HttpClient client,
        string location,
        string category,
        LenovoMachineFacts facts,
        CancellationToken cancel)
    {
        if (!LenovoUpdateHttp.IsAllowedUrl(location, out _))
            return null;

        int lastSlash = location.LastIndexOf('/');
        if (lastSlash <= 0) return null;
        string baseLocation = location[..lastSlash];

        string xml = await LenovoUpdateHttp.GetStringCappedAsync(client, location, cancel).ConfigureAwait(false);
        var doc = LenovoUpdateHttp.LoadXmlSafe(xml);

        string id = doc.SelectSingleNode("/Package/@id")?.InnerText?.Trim();
        string title = doc.SelectSingleNode("/Package/Title/Desc")?.InnerText?.Trim();
        string version = doc.SelectSingleNode("/Package/@version")?.InnerText?.Trim() ?? "";
        string fileName = doc.SelectSingleNode("/Package/Files/Installer/File/Name")?.InnerText?.Trim();
        string fileCrc = doc.SelectSingleNode("/Package/Files/Installer/File/CRC")?.InnerText?.Trim() ?? "";
        string sizeText = doc.SelectSingleNode("/Package/Files/Installer/File/Size")?.InnerText?.Trim();
        string dateText = doc.SelectSingleNode("/Package/ReleaseDate")?.InnerText?.Trim();

        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title) || string.IsNullOrEmpty(fileName))
            return null;

        long sizeBytes = long.TryParse(sizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long s) ? s : 0;
        string sizeDisplay = sizeBytes > 0 ? $"{sizeBytes / 1024.0 / 1024.0:0.00} MB" : "";
        DateTime releaseDate = DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var rd) ? rd : DateTime.MinValue;

        string fileUrl = $"{baseLocation}/{fileName}";
        if (!LenovoUpdateHttp.IsAllowedUrl(fileUrl, out _))
            return null;

        string readmeName = doc.SelectSingleNode("/Package/Files/Readme/File/Name")?.InnerText?.Trim();
        string readmeUrl = !string.IsNullOrEmpty(readmeName) ? $"{baseLocation}/{readmeName}" : null;
        if (readmeUrl != null && !LenovoUpdateHttp.IsAllowedUrl(readmeUrl, out _))
            readmeUrl = null;

        string rebootText = doc.SelectSingleNode("/Package/Reboot/@type")?.InnerText?.Trim();
        var reboot = int.TryParse(rebootText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)
            ? (LenovoRebootType)r
            : LenovoRebootType.NotRequired;

        var state = LenovoUpdateRules.Evaluate(doc, facts);

        return new LenovoPackage(
            id, title, "", version, category, fileName, sizeDisplay, sizeBytes,
            fileCrc, releaseDate, readmeUrl, fileUrl, state, reboot, Name);
    }
}

internal sealed class PcSupportCatalogSource(Func<HttpMessageHandler> handlerFactory = null) : ILenovoCatalogSource
{
    const string CatalogBaseUrl = "https://pcsupport.lenovo.com/us/en/api/v4/downloads/drivers?productId=";
    const string ReferrerUrl = "https://pcsupport.lenovo.com/";

    public string Name => "pcsupport";

    public async Task<LenovoCatalogResult> GetPackagesAsync(
        string machineType,
        LenovoOs os,
        LenovoMachineFacts facts,
        IProgress<(int Done, int Total)> progress,
        CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(machineType))
            throw new LenovoCatalogException(LenovoCatalogErrorKind.NotFound, "This PC does not report a Lenovo machine type.");

        string osString = os == LenovoOs.Windows11 ? "Windows 11" : "Windows 10";
        progress?.Report((0, 1));

        using var client = LenovoUpdateHttp.CreateClient(handlerFactory?.Invoke());
        string json = await LenovoUpdateHttp.GetStringCappedAsync(client, $"{CatalogBaseUrl}{Uri.EscapeDataString(machineType)}", cancel, ReferrerUrl).ConfigureAwait(false);

        JsonNode root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException ex)
        {
            throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Lenovo's support site returned an unreadable answer.", ex);
        }

        if (root is not JsonObject answer)
            throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Lenovo's support site returned an unexpected answer.");
        // The site answers a machine type it does not know with no items and no product.
        var body = answer["body"] as JsonObject;
        if (body?["DownloadItems"] is not JsonArray items || items.Count == 0 && string.IsNullOrEmpty(body["ProductId"]?.ToString()))
            throw new LenovoCatalogException(LenovoCatalogErrorKind.NotFound, "Lenovo's support site lists nothing for this machine type.");

        var packages = new List<LenovoPackage>();
        int skipped = 0;

        foreach (var node in items)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (node == null || !IsCompatible(node, osString)) continue;
                var pkg = ParsePackage(node);
                if (pkg != null) packages.Add(pkg);
                else skipped++;
            }
            catch (Exception)
            {
                skipped++;
            }
        }

        progress?.Report((1, 1));
        return new LenovoCatalogResult([.. packages], skipped, Name);
    }

    LenovoPackage ParsePackage(JsonNode node)
    {
        string id = node["ID"]?.ToString()?.Trim();
        string category = node["Category"]?["Name"]?.ToString()?.Trim() ?? "";
        string title = node["Title"]?.ToString()?.Trim();
        string summary = node["Summary"]?.ToString()?.Trim() ?? "";
        string version = node["SummaryInfo"]?["Version"]?.ToString()?.Trim() ?? "";

        var files = node["Files"] as JsonArray;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title) || files == null || files.Count == 0)
            return null;

        var mainFile = files.FirstOrDefault(n => string.Equals(n?["TypeString"]?.ToString(), "exe", StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault(n => string.Equals(n?["TypeString"]?.ToString(), "zip", StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault();

        string fileUrl = mainFile?["URL"]?.ToString()?.Trim();
        if (!LenovoUpdateHttp.IsAllowedUrl(fileUrl, out var parsedFileUri))
            return null;

        string fileName = parsedFileUri.Segments.LastOrDefault()?.Trim('/') ?? "file";
        string fileSize = mainFile["Size"]?.ToString()?.Trim() ?? "";
        string sha256 = mainFile["SHA256"]?.ToString()?.Trim() ?? "";

        DateTime releaseDate = DateTime.MinValue;
        string unixText = mainFile["Date"]?["Unix"]?.ToString();
        if (long.TryParse(unixText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unixMs))
            releaseDate = DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime;

        var readmeNode = files.FirstOrDefault(n => string.Equals(n?["TypeString"]?.ToString(), "txt readme", StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault(n => string.Equals(n?["TypeString"]?.ToString(), "html", StringComparison.OrdinalIgnoreCase));
        string readmeUrl = readmeNode?["URL"]?.ToString()?.Trim();
        if (readmeUrl != null && !LenovoUpdateHttp.IsAllowedUrl(readmeUrl, out _))
            readmeUrl = null;

        string description = string.Equals(title, summary, StringComparison.Ordinal) ? "" : summary;

        return new LenovoPackage(
            id, title, description, version, category, fileName, fileSize, 0,
            sha256, releaseDate, readmeUrl, fileUrl, LenovoPackageState.None, LenovoRebootType.NotRequired, Name);
    }

    static bool IsCompatible(JsonNode node, string osString)
    {
        var osKeys = node["OperatingSystemKeys"] as JsonArray;
        if (osKeys == null || osKeys.Count == 0) return true;
        foreach (var key in osKeys)
        {
            string val = key?.ToString();
            if (string.IsNullOrEmpty(val)) continue;
            if (val.Equals("OS Independent", StringComparison.OrdinalIgnoreCase)) return true;
            // "Windows 11 ARM (64-bit)" is another processor's package.
            if (val.StartsWith(osString, StringComparison.OrdinalIgnoreCase)
                && val.Contains(" ARM", StringComparison.OrdinalIgnoreCase) == (RuntimeInformation.OSArchitecture == Architecture.Arm64))
                return true;
        }
        return false;
    }
}
