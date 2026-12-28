// GAME-04, GAME-09b to GAME-09f (docs/GAMES.md, docs/GAMES-PICTURES.md): Nintendo Switch packages (.nsp, .nsz, .xci, .xcz).
// Written from the public PFS0 / HFS0 / XCI / NCA / NACP / Ticket specifications.
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace FileExplorer.Games;

internal sealed class SwitchFormat : IGameFormat
{
    static readonly byte[] Pfs0Magic = "PFS0"u8.ToArray();
    static readonly byte[] Hfs0Magic = "HFS0"u8.ToArray();
    static readonly byte[] HeadMagic = "HEAD"u8.ToArray();
    const int MaxXmlBytes = 64 * 1024;
    const int MaxNcasToScan = 64;

    /// Null, or an answer of null: without keys.
    internal static Func<SwitchKeys> Keys = SwitchKeyFile.Read;
    internal const string Unreadable = "The content could not be read";

    public string[] Extensions { get; } = [".nsp", ".nsz", ".xci", ".xcz"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 16) return null;
        byte[] head = file.Take(0, 16);
        if (head is null) return null;

        if (head.AsSpan(0, 4).SequenceEqual(Pfs0Magic))
            return ReadPackage(file, SwitchContent.ReadFsEntries(file, 0, Pfs0Magic, 24), null);

        return ReadXci(file);
    }

    static GameInfo ReadXci(GameBytes file)
    {
        long keyArea = 0;
        byte[] h = file.Take(0x100, 0x100);
        if (h is null || !h.AsSpan(0, 4).SequenceEqual(HeadMagic))
        {
            keyArea = 0x1000;
            h = file.Take(keyArea + 0x100, 0x100);
            if (h is null || !h.AsSpan(0, 4).SequenceEqual(HeadMagic))
                return null;
        }

        string cartSize = h[0x0D] switch
        {
            0xFA => "1 GiB",
            0xF8 => "2 GiB",
            0xF0 => "4 GiB",
            0xE0 => "8 GiB",
            0xE1 => "16 GiB",
            0xE2 => "32 GiB",
            _ => null
        };

        long hfs0Off = (long)GameText.U64(h, 0x30);
        List<SwitchFsEntry> entries = null;
        if (hfs0Off > 0 && keyArea + hfs0Off + 16 <= file.Length)
        {
            entries = ReadXciSecureEntries(file, keyArea + hfs0Off)
                ?? SwitchContent.ReadFsEntries(file, keyArea + hfs0Off, Hfs0Magic, 64);
        }

        return ReadPackage(file, entries, cartSize);
    }

    static List<SwitchFsEntry> ReadXciSecureEntries(GameBytes file, long rootOff)
    {
        var root = SwitchContent.ReadFsEntries(file, rootOff, Hfs0Magic, 64);
        if (root is null) return null;
        foreach (var part in root)
        {
            if (part.Name.Equals("secure", StringComparison.OrdinalIgnoreCase))
                return SwitchContent.ReadFsEntries(file, part.Offset, Hfs0Magic, 64);
        }
        return null;
    }

    static GameInfo ReadPackage(GameBytes file, List<SwitchFsEntry> entries, string cartSize)
    {
        if (entries is null && cartSize is null) return null;

        SwitchKeys keys = Keys?.Invoke();
        if (keys is null)
            return ReadWithoutKeys(file, entries, cartSize);

        return ReadWithKeys(file, entries, cartSize, keys);
    }

    static GameInfo ReadWithoutKeys(GameBytes file, List<SwitchFsEntry> entries, string cartSize)
    {
        string titleId = null, keyGen = null, versionNum = null;
        if (entries is not null)
        {
            ReadCnmtXml(file, entries, out titleId, out versionNum);
            ExtractIds(entries, out string tikTitleId, out keyGen);
            titleId ??= tikTitleId;
        }

        var info = new GameInfo("Nintendo Switch") { Encrypted = true }
            .With("Title ID", titleId)
            .With("Version number", versionNum)
            .With("Key generation", keyGen);
        info.With("Keys", file.StartOnly ? null : SwitchKeyFile.WhyNone());
        if (entries is not null) info.With("Files", entries.Count.ToString());
        info.With("Cartridge size", cartSize);
        return info;
    }

    static GameInfo ReadWithKeys(GameBytes file, List<SwitchFsEntry> entries, string cartSize, SwitchKeys keys)
    {
        string fallbackTitleId = null, fallbackKeyGen = null, fallbackVer = null;
        var tickets = new List<SwitchTicket>();
        if (entries is not null)
        {
            ReadCnmtXml(file, entries, out fallbackTitleId, out fallbackVer);
            ExtractIds(entries, out string tikId, out fallbackKeyGen);
            fallbackTitleId ??= tikId;

            foreach (var e in entries)
            {
                if (e.Name.EndsWith(".tik", StringComparison.OrdinalIgnoreCase))
                {
                    if (SwitchContent.ReadTicket(file, e) is { } t) tickets.Add(t);
                }
            }
        }

        string titleKeyText = tickets.Count > 0
            ? Convert.ToHexString(tickets[0].EncryptedTitleKey)
            : "No ticket";

        if (keys.HeaderKey is null)
        {
            var noHdr = new GameInfo("Nintendo Switch") { Encrypted = true }
                .With("Title ID", fallbackTitleId)
                .With("Version number", fallbackVer)
                .With("Key generation", fallbackKeyGen)
                .With("Title key (encrypted)", titleKeyText)
                .With("Keys", "Missing header_key");
            if (entries is not null) noHdr.With("Files", entries.Count.ToString());
            noHdr.With("Cartridge size", cartSize);
            return noHdr;
        }

        SwitchMeta meta = null;
        SwitchControl control = null;
        string sdkVersion = null, keyGen = null, missingKey = null;
        bool wrongHeaderKey = false, sawNca = false;

        var metas = new List<(GameBytes Bytes, SwitchNcaHeader Header)>();
        var controls = new List<(GameBytes Bytes, SwitchNcaHeader Header)>();
        foreach (var e in (entries ?? []).Where(e => e.Name.EndsWith(".nca", StringComparison.OrdinalIgnoreCase)).Take(MaxNcasToScan))
        {
            var bytes = file.Part(e.Offset, e.Size);
            bool wrong = false;
            var header = GameBytes.Optional(() => SwitchContent.ReadNcaHeader(bytes, keys, out wrong));
            if (header is null)
            {
                sawNca = true;
                // the first one tells whether the key fits
                if (wrong && keyGen is null) { wrongHeaderKey = true; break; }
                continue;
            }
            sawNca = true;
            keyGen ??= header.KeyGenerationRaw.ToString(CultureInfo.InvariantCulture);
            if (header.ContentType is 0 or 2) sdkVersion ??= header.SdkVersion;
            if (header.ContentType == 1) metas.Add((bytes, header));
            else if (header.ContentType == 2) controls.Add((bytes, header));
        }

        // a cartridge or package with several: the first game, before updates and add-ons
        foreach (var (bytes, header) in metas)
        {
            var read = Open(bytes, header, SwitchContent.ReadMeta);
            meta ??= read;
            if (read?.Type != "Game") continue;
            meta = read;
            break;
        }
        // its own title and icon: an update and the parts of one game differ in the last three digits only
        string gameId = meta?.Type is "Update" or "DLC" ? meta.BelongsTo ?? meta.TitleId : meta?.TitleId ?? fallbackTitleId;
        // another game's title and picture would be wrong: the first ones are only taken when the package names no game
        int own = gameId is null ? 0 : controls.FindIndex(c => (c.Header.ProgramId ^ ulong.Parse(gameId, NumberStyles.HexNumber, CultureInfo.InvariantCulture)) >> 12 == 0);
        if (controls.Count > 0 && own >= 0)
        {
            var (bytes, header) = controls[own];
            control = Open(bytes, header, SwitchContent.ReadControl);
        }

        T Open<T>(GameBytes bytes, SwitchNcaHeader header, Func<GameBytes, SwitchNcaHeader, byte[], T> read) where T : class
        {
            byte[] key = SwitchContent.ResolveSectionKey(header, keys, tickets, out string missing);
            missingKey ??= missing;
            return key is null ? null : GameBytes.Optional(() => read(bytes, header, key));
        }

        bool nothingRead = sawNca && meta is null && control is null, noControl = controls.Count > 0 && own >= 0 && control is null;
        string keysRow = wrongHeaderKey ? "The key file does not fit"
            : missingKey is not null ? $"Missing {missingKey}"
            : (nothingRead || noControl) && !file.StartOnly ? Unreadable // of a packed game only the start is here: no fault of the keys
            : null;
        bool encrypted = wrongHeaderKey || missingKey is not null || nothingRead;

        string titleId = meta?.TitleId ?? fallbackTitleId;
        string versionNum = meta is not null ? $"v{meta.Version}" : fallbackVer;

        var info = new GameInfo("Nintendo Switch", control?.Title) { Icon = control?.Icon, Encrypted = encrypted }
            .With("Publisher", control?.Publisher)
            .With("Title ID", titleId)
            .With("Type", meta?.Type)
            .With("Belongs to", meta?.BelongsTo)
            .With("Version", control?.Version)
            .With("Version number", versionNum)
            .With("SDK", sdkVersion)
            .With("Key generation", keyGen ?? fallbackKeyGen)
            .With("Languages", control?.Languages)
            .With("Title key (encrypted)", titleKeyText)
            .With("Keys", keysRow);
        if (entries is not null) info.With("Files", entries.Count.ToString());
        info.With("Cartridge size", cartSize);
        return info;
    }

    static void ReadCnmtXml(GameBytes file, List<SwitchFsEntry> entries, out string titleId, out string versionNum)
    {
        titleId = null;
        versionNum = null;
        foreach (var e in entries)
        {
            if (!e.Name.EndsWith(".cnmt.xml", StringComparison.OrdinalIgnoreCase)) continue;
            if (e.Size <= 0 || e.Size > MaxXmlBytes) continue;
            byte[] bytes = file.Take(e.Offset, (int)e.Size);
            if (bytes is null) continue;
            try
            {
                using var ms = new MemoryStream(bytes, false);
                using var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var root = XDocument.Load(reader).Root;
                string id = root?.Element("Id")?.Value?.Trim();
                if (!string.IsNullOrEmpty(id))
                {
                    if (id.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) id = id[2..];
                    if (id.Length == 16 && IsHex(id)) titleId = id.ToUpperInvariant();
                }
                string ver = root?.Element("Version")?.Value?.Trim();
                if (uint.TryParse(ver, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint v))
                    versionNum = $"v{v}";
                if (titleId is not null || versionNum is not null) return;
            }
            catch (XmlException) { }
        }
    }

    static void ExtractIds(List<SwitchFsEntry> entries, out string titleId, out string keyGen)
    {
        titleId = null;
        keyGen = null;
        foreach (var e in entries)
        {
            string n = e.Name;
            if (n.EndsWith(".tik", StringComparison.OrdinalIgnoreCase) && n.Length >= 36 && IsHex(n.AsSpan(0, 32)))
            {
                titleId = n[..16].ToUpperInvariant();
                if (int.TryParse(n.AsSpan(30, 2), NumberStyles.HexNumber, null, out int kg) && kg > 0)
                    keyGen = kg.ToString(CultureInfo.InvariantCulture);
                return;
            }
        }
        foreach (var e in entries)
        {
            string n = e.Name;
            // Like the ticket it is named after the rights ID; a .cnmt.nca is named after its content.
            if (n.EndsWith(".cert", StringComparison.OrdinalIgnoreCase) && n.Length >= 37 && IsHex(n.AsSpan(0, 32)))
            {
                titleId = n[..16].ToUpperInvariant();
                return;
            }
        }
    }

    static bool IsHex(ReadOnlySpan<char> s)
    {
        foreach (char c in s)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        return true;
    }
}
