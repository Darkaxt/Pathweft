// AMB-52, AMB-62 (docs/AMBILIGHT-PARITY.md, "Drafts"): settings that are edited first and count when they are saved, without any drawing.
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

/// What two sides made of the same thing. Before: what the draft stands on now; a value both changed keeps the one from before the
/// change, so that it stays a conflict.
internal static class AmbientMerge
{
    /// where: the names of the values both changed, like "DayConfiguration/Temperature".
    internal static (JsonObject Before, JsonObject Mine) Of(JsonObject before, JsonObject mine, JsonObject theirs, List<string> where, string under = "")
    {
        JsonObject nextBefore = [], nextMine = [];
        void Keep(string key, JsonNode of, JsonNode my, bool ofIs, bool myIs)
        {
            if (ofIs) nextBefore[key] = of?.DeepClone();
            if (myIs) nextMine[key] = my?.DeepClone();
        }
        foreach (string key in theirs.Select(p => p.Key).Concat(mine.Select(p => p.Key)).Concat(before.Select(p => p.Key)).Distinct().ToArray())
        {
            bool b = before.ContainsKey(key), m = mine.ContainsKey(key), t = theirs.ContainsKey(key);
            var (of, my, other) = (before.At(key), mine.At(key), theirs.At(key));
            bool Same(bool one, JsonNode x, bool two, JsonNode y) => one == two && JsonNode.DeepEquals(x, y);
            if (Same(m, my, b, of)) Keep(key, other, other, t, t);
            else if (Same(t, other, b, of) || Same(t, other, m, my)) Keep(key, other, my, t, m);
            else if (of is JsonObject ofAll && my is JsonObject myAll && other is JsonObject otherAll)
            {
                var (inner, own) = Of(ofAll, myAll, otherAll, where, under + key + "/");
                (nextBefore[key], nextMine[key]) = (inner, own);
            }
            else { Keep(key, of, my, b, m); where.Add(under + key); }
        }
        return (nextBefore, nextMine);
    }
}

/// The settings of one part of a light program, with the changes that are not saved yet.
internal sealed class AmbientValues
{
    JsonObject stored = [], before = [], now = [];

    /// As they would be saved.
    internal JsonObject Now => now;
    internal bool Changed => !JsonNode.DeepEquals(now, before);
    /// The values of the draft that were changed elsewhere too. Nothing is saved while there are any.
    internal string[] Elsewhere { get; private set; } = [];

    /// What the light program has. A value that is not in the draft follows it.
    internal void Load(JsonObject settings)
    {
        if (JsonNode.DeepEquals(settings, stored)) return;
        stored = (JsonObject)settings.DeepClone();
        if (!Changed) { (before, now, Elsewhere) = (stored, (JsonObject)stored.DeepClone(), []); return; }
        List<string> where = [];
        (before, now) = AmbientMerge.Of(before, now, stored, where);
        Elsewhere = [.. where];
    }

    internal int Edits { get; private set; }

    internal void Change(Action<JsonObject> what)
    {
        Edits++;
        what(now);
        if (Elsewhere.Length > 0) Compare(); // it may have gone back to what is there
    }

    void Compare()
    {
        List<string> where = [];
        (before, now) = AmbientMerge.Of(before, now, stored, where);
        Elsewhere = [.. where];
    }

    /// "Save all the same": the draft was seen beside what is there now.
    internal void Insist() => (before, Elsewhere) = ((JsonObject)stored.DeepClone(), []);

    internal void Discard() => (before, now, Elsewhere) = (stored, (JsonObject)stored.DeepClone(), []);

    /// What goes to the light program. What is changed after this is a new draft.
    internal JsonObject Send() => (JsonObject)now.DeepClone();

    /// The light program has saved what was sent.
    internal void Accept(JsonObject sent) => (stored, before, Elsewhere) = (sent, (JsonObject)sent.DeepClone(), []);
}
