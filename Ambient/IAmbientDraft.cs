namespace FileExplorer.Ambient;

/// AMB-44 (docs/AMBILIGHT-PARITY.md): what the Devices tab asks of the light map, so a switch there joins a draft of the map instead
/// of conflicting with it. group: a group's id, null for the whole light.
internal interface IAmbientDraft
{
    /// There are changes that are not saved yet; the switches show them, and a switch adds to them.
    bool Changed { get; }
    bool Enabled(string light, string group);
    void Enable(string light, string group, bool on);
    /// Opens the Light map tab with this picked.
    void Show(string light, string group);
}
