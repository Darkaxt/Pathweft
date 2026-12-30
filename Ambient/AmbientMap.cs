// AMB-26 (docs/AMBILIGHT.md): the light map as the page edits it: areas, selection, undo and the draft, without any drawing.
// After MapCanvas and OfficeLayout.h of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

/// A part of the picture, 0 to 1 from its upper left corner.
internal readonly record struct MapArea(double Left, double Top, double Right, double Bottom)
{
    internal double Width => Right - Left;
    internal double Height => Bottom - Top;
    internal bool Holds(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;

    /// Nothing can be drawn or looked at in an area that ends before it begins.
    internal static MapArea Read(JsonNode r)
    {
        var area = new MapArea((double)r[0], (double)r[1], (double)r[2], (double)r[3]);
        return area.Width >= 0 && area.Height >= 0 ? area : throw new FormatException("An area ends before it begins.");
    }

    internal static MapArea Around(IEnumerable<MapArea> all)
    {
        double left = 1, top = 1, right = 0, bottom = 0;
        foreach (var a in all) (left, top, right, bottom) = (Math.Min(left, a.Left), Math.Min(top, a.Top), Math.Max(right, a.Right), Math.Max(bottom, a.Bottom));
        return new(left, top, right, bottom);
    }
}

internal sealed record MapGroup(string Id, string Name, int First, int Count, bool Enabled);

/// One light. The place of an area in the list is the number of the LED in the device and never changes.
internal sealed record MapLight(string Id, string Name, bool Enabled, string[] Leds, MapArea[] Areas, int[] Turns, MapGroup[] Groups, JsonObject Source)
{
    internal static MapLight Read(JsonObject of)
    {
        var areas = (of["regions"] as JsonArray ?? []).Select(MapArea.Read).ToArray();
        var turns = of["rotation_quarters"] is JsonArray { } t && t.Count == areas.Length ? t.Select(q => (int)q).ToArray() : new int[areas.Length];
        var names = of["led_names"] is JsonArray { } n ? n.Select(x => (string)x).ToArray() : [];
        var groups = (of["groups"] as JsonArray ?? []).Select(g => new MapGroup(g["id"]?.ToString() ?? "", (string)g["name"] ?? "", (int)g["first"], (int)g["count"], g.Yes("enabled", true)));
        return new((string)of["id"], (string)of["name"], of.Yes("enabled", true), names, areas, turns, [.. groups], of);
    }

    /// What Pathweft does not know in it stays as it is.
    internal JsonObject Write()
    {
        var to = (JsonObject)Source.DeepClone();
        to["enabled"] = Enabled;
        to["regions"] = new JsonArray([.. Areas.Select(a => (JsonNode)new JsonArray(a.Left, a.Top, a.Right, a.Bottom))]);
        if (Turns.Any(q => q != 0) || to.ContainsKey("rotation_quarters")) to["rotation_quarters"] = new JsonArray([.. Turns.Select(q => (JsonNode)q)]);
        if (to["groups"] is JsonArray groups)
            for (int i = 0; i < Groups.Length; i++) (groups[i]["name"], groups[i]["enabled"]) = (Groups[i].Name, Groups[i].Enabled);
        return to;
    }
}

[Flags]
internal enum MapSide { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

internal enum MapEdge { Top, Right, Bottom, Left, Columns }

internal sealed class AmbientMap
{
    internal const double Smallest = 0.00001; // 0.001 percent, as the engine
    /// The lines of the grid and the steps of Snap, as a share of the picture.
    internal double Grid { get; set; } = 0.01;
    /// The proportions of the picture: a quarter turn keeps an area's shape on the screen, not in the numbers.
    internal double Aspect { get; set; } = 16.0 / 9;
    internal bool Snap { get; set; }

    readonly List<MapLight[]> undo = [], redo = [];
    MapLight[] saved = [], standard = [], now = [];
    JsonNode standardBase;
    /// A light, and one of its groups or -1 for all of it.
    readonly HashSet<(int Light, int Group)> picked = [];
    (MapLight[] Before, MapArea[] Areas, MapArea Box)? drag;

    /// What was given to the engine to save, until its answer is known.
    (MapLight[] Map, JsonNode Layout)? sent;

    internal IReadOnlyList<MapLight> Lights => now;
    /// The map this draft was begun on, as it was read.
    internal JsonNode Base { get; private set; }
    /// A single LED of the picked group, or -1.
    internal int Led { get; private set; } = -1;
    internal IReadOnlySet<(int Light, int Group)> Picked => picked;
    internal bool Changed => !ReferenceEquals(now, saved);
    internal int Edits { get; private set; }
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;
    internal event Action Edited;

    /// The lights of the draft that were changed elsewhere too, or are gone there. Nothing is saved while there are any.
    internal string[] Elsewhere { get; private set; } = [];
    JsonNode latest;

    /// The map as the engine has it. A light that is not changed here follows it. False: one was changed on both sides; the draft stays.
    internal bool Load(JsonNode snapshot, bool discard = false)
    {
        var layout = snapshot.At("layout") ?? new JsonArray();
        var defaults = snapshot.At("default_layout");
        // other settings change the revision too; only another map matters here
        if (!discard && Base != null && JsonNode.DeepEquals(layout, Base))
        {
            if (Elsewhere.Length > 0) { (Elsewhere, latest) = ([], null); Edited?.Invoke(); } // it was changed back there
            if (!JsonNode.DeepEquals(defaults, standardBase))
            {
                standard = Read(defaults);
                standardBase = defaults?.DeepClone();
                Edited?.Invoke();
            }
            return true;
        }
        // a save whose answer was lost did arrive
        if (!discard && sent is { } given && JsonNode.DeepEquals(layout, given.Layout)) { Accept(snapshot); return true; }
        if (Changed && !discard) return Follow(layout, defaults);
        saved = now = Read(layout);
        standard = Read(defaults);
        standardBase = defaults?.DeepClone();
        Base = layout.DeepClone();
        undo.Clear(); redo.Clear(); drag = null; sent = null; Elsewhere = [];
        picked.RemoveWhere(p => p.Light >= now.Length || p.Group >= now[p.Light].Groups.Length);
        foreach (var p in picked.Where(p => p.Group >= 0 && now[p.Light].Groups.Length < 2).ToArray()) { picked.Remove(p); picked.Add((p.Light, -1)); }
        if (picked.Count == 0 && now.Length > 0) picked.Add((0, -1));
        Led = -1;
        Edited?.Invoke();
        return true;
    }

    /// Under a draft: what was changed elsewhere comes in light by light, also into the steps back.
    bool Follow(JsonNode layout, JsonNode defaults)
    {
        if (drag != null) return Elsewhere.Length == 0; // when it is let go
        latest = layout.DeepClone();
        var theirs = Read(layout);
        bool Mine(MapLight light) => Array.IndexOf(saved, light) < 0;
        MapLight There(string id) => theirs.FirstOrDefault(t => t.Id == id);
        Elsewhere = [.. now.Where(Mine).Where(m => There(m.Id) is not { } t || !JsonNode.DeepEquals(t.Source, saved.FirstOrDefault(s => s.Id == m.Id)?.Source)).Select(m => m.Name)];
        if (Elsewhere.Length > 0) { Edited?.Invoke(); return false; }
        Rebase(theirs, layout, defaults);
        return true;
    }

    /// "Save all the same": the lights changed here stay as they are here; one that is gone there goes.
    internal void Insist()
    {
        if (latest == null || Elsewhere.Length == 0) return;
        Rebase(Read(latest), latest, null);
    }

    void Rebase(MapLight[] theirs, JsonNode layout, JsonNode defaults)
    {
        var before = saved;
        MapLight[] Over(MapLight[] mine) => [.. theirs.Select(t => mine.FirstOrDefault(m => m.Id == t.Id) is { } m && Array.IndexOf(before, m) < 0 && m.Areas.Length == t.Areas.Length ? m with { Source = t.Source } : t)];
        var marked = picked.Select(p => (now[p.Light].Id, p.Group)).ToArray();
        for (int i = 0; i < undo.Count; i++) undo[i] = Over(undo[i]);
        for (int i = 0; i < redo.Count; i++) redo[i] = Over(redo[i]);
        now = Over(now);
        saved = theirs;
        if (now.SequenceEqual(saved)) now = saved;
        if (defaults != null) (standard, standardBase) = (Read(defaults), defaults.DeepClone());
        Base = layout.DeepClone();
        (sent, Elsewhere) = (null, []);
        picked.Clear();
        foreach (var (id, group) in marked)
            if (Array.FindIndex(now, l => l.Id == id) is >= 0 and var at) picked.Add((at, group < now[at].Groups.Length ? group : -1));
        if (picked.Count == 0 && now.Length > 0) { picked.Add((0, -1)); Led = -1; }
        Edited?.Invoke();
    }

    static MapLight[] Read(JsonNode layout) => [.. (layout as JsonArray ?? []).OfType<JsonObject>().Select(MapLight.Read)];

    internal JsonArray Write() => new([.. now.Select(l => (JsonNode)l.Write())]);

    /// The map to save. What is changed after this is a new draft.
    internal JsonArray Send()
    {
        var layout = Write();
        sent = (now, layout.DeepClone());
        return layout;
    }

    /// The engine has saved what was sent. Newer changes stay, with the way back.
    internal void Accept(JsonNode snapshot)
    {
        if (sent is not { } given) return;
        if (drag == null && ReferenceEquals(now, given.Map)) { Load(snapshot.At("layout") == null ? new JsonObject { ["layout"] = given.Layout.DeepClone() } : snapshot, discard: true); return; }
        sent = null;
        saved = given.Map;
        Base = (snapshot.At("layout") ?? given.Layout).DeepClone();
        Edited?.Invoke();
    }

    /// Back to the map as it was last read or saved. keep: Undo brings the draft back.
    internal void Discard(bool keep = false)
    {
        // after a change on both sides, "as it is" is what the other one made of it
        if (Elsewhere.Length > 0 && latest is { } theirs) { Load(new JsonObject { ["layout"] = theirs.DeepClone(), ["default_layout"] = standardBase?.DeepClone() }, discard: true); return; }
        if (drag is { } from) now = from.Before;
        if (keep && Changed) undo.Add(now); else undo.Clear();
        now = saved;
        redo.Clear(); drag = null; sent = null; Elsewhere = [];
        Edited?.Invoke();
    }

    /// Another light program answers: the way back leads nowhere any more.
    internal void Forget() { undo.Clear(); redo.Clear(); Base = null; }

    // ---- AMB-44: what the Devices tab asks. group: a group's id, null for the whole light.

    int IndexOf(string light) => Array.FindIndex(now, l => l.Id == light);
    int GroupOf(int light, string group) => group == null ? -1 : Array.FindIndex(now[light].Groups, g => g.Id == group);

    /// Null: it is not in the map.
    internal bool? Enabled(string light, string group = null)
        => IndexOf(light) is not (>= 0 and var at) ? null : group == null ? now[at].Enabled : GroupOf(at, group) is >= 0 and var part ? now[at].Groups[part].Enabled : null;

    internal void Enable(string light, string group, bool on)
    {
        if (IndexOf(light) is >= 0 and var at && (group == null || GroupOf(at, group) >= 0)) Enable(at, GroupOf(at, group), on);
    }

    /// This light is changed here and not saved yet.
    internal bool Holds(string light) => IndexOf(light) is >= 0 and var at && Array.IndexOf(saved, now[at]) < 0;

    internal bool Pick(string light, string group)
    {
        if (IndexOf(light) is not (>= 0 and var at)) return false;
        Pick(at, Math.Max(-1, GroupOf(at, group)));
        return true;
    }

    // ---- what is picked

    int RowGroup(int light, int group) => now[light].Groups.Length < 2 ? -1 : group;

    internal void Pick(int light, int group = -1, bool more = false)
    {
        if (light < 0 || light >= now.Length || group >= now[light].Groups.Length) return;
        group = RowGroup(light, group);
        Led = -1;
        if (!more) picked.Clear();
        if (!picked.Remove((light, group))) picked.Add((light, group));
        if (picked.Count == 0) picked.Add((light, group)); // something is always picked
        if (group < 0) picked.RemoveWhere(p => p.Light == light && p.Group >= 0);
        else if (picked.Remove((light, -1)) && more) picked.Add((light, group));
        Edited?.Invoke();
    }

    /// Shift: everything between two rows of the list, which has a row for each light and one for each of its groups.
    internal void PickRange((int Light, int Group) from, (int Light, int Group) to)
    {
        if (now.Length == 0) return;
        if (from.CompareTo(to) > 0) (from, to) = (to, from);
        picked.Clear(); Led = -1;
        for (int light = Math.Max(0, from.Light); light <= to.Light && light < now.Length; light++)
        {
            int last = now[light].Groups.Length - 1, begin = light == from.Light ? from.Group : -1, end = light == to.Light ? to.Group : last;
            // the row of a light stands for all of it, unless the range ends among its groups
            if (last < 1 || (begin < 0 && (end < 0 || end >= last))) picked.Add((light, -1));
            else for (int group = Math.Max(0, begin); group <= Math.Min(end, last); group++) picked.Add((light, group));
        }
        if (picked.Count == 0) picked.Add((Math.Clamp(to.Light, 0, now.Length - 1), -1));
        Edited?.Invoke();
    }

    /// The one light that is picked, and its one group or -1; null: several.
    internal (int Light, int Group)? One => picked.Count == 1 && picked.First() is var p ? (p.Light, p.Group < 0 && now[p.Light].Groups.Length == 1 ? 0 : p.Group) : null;

    /// The first and the last LED of the one light that is picked.
    internal (int First, int Last)? Numbers => One is not { } one ? null : Targets().Select(t => t.Led).ToArray() is { Length: > 0 } leds ? (leds[0], leds[^1]) : null;

    internal bool IsRenamed(int light, int group) => standard.FirstOrDefault(s => s.Id == now[light].Id) is { } usual && group < usual.Groups.Length && usual.Groups[group].Name != now[light].Groups[group].Name;

    /// Its place was changed since the map was read or saved: the light still shows the colours of the old place.
    internal bool IsMoved(int light, int led) => !ReferenceEquals(now[light], saved[light]) && now[light].Areas[led] != saved[light].Areas[led];

    internal void PickLed(int light, int led)
    {
        if (light < 0 || light >= now.Length || led < 0 || led >= now[light].Areas.Length) return;
        picked.Clear();
        picked.Add((light, RowGroup(light, GroupOf(light, led))));
        Led = led;
        Edited?.Invoke();
    }

    internal int GroupOf(int light, int led) => Array.FindIndex(now[light].Groups, g => led >= g.First && led < g.First + g.Count);
    internal int RowOf(int light, int led) => RowGroup(light, GroupOf(light, led));

    internal bool IsPicked(int light, int led) => Led >= 0
        ? led == Led && picked.Any(p => p.Light == light)
        : picked.Any(p => p.Light == light && (p.Group < 0 || now[light].Groups[p.Group] is var g && led >= g.First && led < g.First + g.Count));

    IEnumerable<(int Light, int Led)> Targets()
    {
        for (int light = 0; light < now.Length; light++)
            if (picked.Any(p => p.Light == light))
                for (int led = 0; led < now[light].Areas.Length; led++)
                    if (IsPicked(light, led)) yield return (light, led);
    }

    internal MapArea[] Areas() => [.. Targets().Select(t => now[t.Light].Areas[t.Led])];
    /// Null: nothing is picked.
    internal MapArea? Box => Areas() is { Length: > 0 } all ? MapArea.Around(all) : null;
    /// Reversing and the edges need one row of LEDs.
    internal bool IsOneRow => picked.Count == 1 && Led < 0 && picked.First() is var p && (p.Group >= 0 || now[p.Light].Groups.Length <= 1);

    /// The uppermost LED at a place among those that are shown.
    internal (int Light, int Led)? At(double x, double y, Func<int, int, bool> shown)
    {
        for (int light = now.Length - 1; light >= 0; light--)
            for (int led = 0; led < now[light].Areas.Length; led++)
                if (now[light].Areas[led].Holds(x, y) && shown(light, led)) return (light, led);
        return null;
    }

    // ---- changes; each is one step back

    void Set(MapLight[] next, bool step = true)
    {
        Edits++;
        if (step) { undo.Add(now); redo.Clear(); }
        // a switch that was set back is no change
        for (int i = 0; i < next.Length && i < saved.Length; i++)
            if (!ReferenceEquals(next[i], saved[i]) && next[i].Groups.SequenceEqual(saved[i].Groups) && next[i] with { Groups = saved[i].Groups } == saved[i]) next[i] = saved[i];
        now = next.SequenceEqual(saved) ? saved : next;
        Edited?.Invoke();
    }

    MapLight[] With(MapArea[] areas, int turn = 0)
    {
        var next = (MapLight[])now.Clone();
        int at = 0;
        foreach (var light in Targets().GroupBy(t => t.Light).ToArray())
        {
            var all = (MapArea[])now[light.Key].Areas.Clone();
            var turns = (int[])now[light.Key].Turns.Clone();
            foreach (var (_, led) in light) { all[led] = areas[at++]; turns[led] = (turns[led] + turn) % 4; }
            next[light.Key] = now[light.Key] with { Areas = all, Turns = turns };
        }
        return next;
    }

    internal void Undo()
    {
        if (drag != null || undo.Count == 0) return;
        Edits++;
        redo.Add(now); now = undo[^1]; undo.RemoveAt(undo.Count - 1);
        Edited?.Invoke();
    }

    internal void Redo()
    {
        if (drag != null || redo.Count == 0) return;
        Edits++;
        undo.Add(now); now = redo[^1]; redo.RemoveAt(redo.Count - 1);
        Edited?.Invoke();
    }

    double Near(double value) => Math.Round(value / Grid) * Grid;

    static MapArea[] Moved(MapArea[] areas, MapArea box, double dx, double dy)
    {
        dx = Math.Clamp(dx, -box.Left, 1 - box.Right); dy = Math.Clamp(dy, -box.Top, 1 - box.Bottom);
        return [.. areas.Select(a => Inside(new(a.Left + dx, a.Top + dy, a.Right + dx, a.Bottom + dy)))];
    }

    /// Sums of fractions may end a hair outside, which the engine refuses.
    static MapArea Inside(MapArea a) => new(Math.Clamp(a.Left, 0, 1), Math.Clamp(a.Top, 0, 1), Math.Clamp(a.Right, 0, 1), Math.Clamp(a.Bottom, 0, 1));

    static MapArea[] Fitted(MapArea[] areas, MapArea from, MapArea to) => [.. areas.Select(a => Inside(new(
        to.Left + (a.Left - from.Left) / from.Width * to.Width, to.Top + (a.Top - from.Top) / from.Height * to.Height,
        to.Left + (a.Right - from.Left) / from.Width * to.Width, to.Top + (a.Bottom - from.Top) / from.Height * to.Height)))];

    internal void Nudge(double dx, double dy)
    {
        if (drag == null && Box is { } box) Set(With(Moved(Areas(), box, dx, dy)));
    }

    /// The whole selection into another rectangle, as typed.
    internal bool Place(MapArea to)
    {
        if (drag != null || Box is not { } box || to.Width < Smallest || to.Height < Smallest || to.Left < 0 || to.Top < 0 || to.Right > 1 + 1e-9 || to.Bottom > 1 + 1e-9) return false;
        Set(With(Fitted(Areas(), box, to)));
        return true;
    }

    /// A quarter to the right around its middle. False: turned, it would not fit into the picture.
    internal bool Turn()
    {
        if (drag != null || Box is not { } box) return false;
        double width = box.Height / Aspect, height = box.Width * Aspect;
        if (width > 1 || height > 1) return false;
        double left = Math.Clamp((box.Left + box.Right - width) / 2, 0, 1 - width), top = Math.Clamp((box.Top + box.Bottom - height) / 2, 0, 1 - height);
        MapArea One(MapArea a) => Inside(new(
            left + (box.Bottom - a.Bottom) / box.Height * width, top + (a.Left - box.Left) / box.Width * height,
            left + (box.Bottom - a.Top) / box.Height * width, top + (a.Right - box.Left) / box.Width * height));
        Set(With([.. Areas().Select(One)], 1));
        return true;
    }

    internal void Reverse()
    {
        if (drag == null && IsOneRow) Set(With([.. Areas().Reverse()]));
    }

    /// One row of LEDs along an edge, clockwise, or as columns over the whole height.
    internal void Along(MapEdge edge, double depth)
    {
        if (drag != null || !IsOneRow) return;
        depth = Math.Clamp(depth, Smallest, 1);
        double n = Areas().Length;
        Set(With([.. Enumerable.Range(0, (int)n).Select(i => (From: i / n, To: (i + 1) / n)).Select(p => edge switch
        {
            MapEdge.Top => new MapArea(p.From, 0, p.To, depth),
            MapEdge.Right => new(1 - depth, p.From, 1, p.To),
            MapEdge.Bottom => new(1 - p.To, 1 - depth, 1 - p.From, 1),
            MapEdge.Left => new(0, 1 - p.To, depth, 1 - p.From),
            _ => new(p.From, 0, p.To, 1),
        })]));
    }

    /// Every group as a strip across the picture, one under the other. LEDs in rows and columns keep their order in it.
    internal void Arrange()
    {
        int groups = now.Sum(l => l.Groups.Length), row = 0;
        if (drag != null || groups == 0) return;
        double height = Math.Min(0.08, 1.0 / groups);
        Set(now.Select(light =>
        {
            var all = (MapArea[])light.Areas.Clone();
            foreach (var group in light.Groups)
            {
                double top = (double)row++ / groups;
                if (group.Count < 1) continue;
                var part = all[group.First..(group.First + group.Count)];
                Fitted(part, MapArea.Around(part), new(0.05, top, 0.95, top + height)).CopyTo(all, group.First);
            }
            return light with { Areas = all };
        }).ToArray());
    }

    /// The program knows a usual place for one of the picked lights.
    internal bool CanReset => picked.Any(p => standard.Any(s => s.Id == now[p.Light].Id && s.Areas.Length == now[p.Light].Areas.Length));

    /// The picked lights as they come from the program.
    internal void Reset()
    {
        if (drag != null) return;
        var next = (MapLight[])now.Clone();
        foreach (int light in picked.Select(p => p.Light).Distinct())
            if (standard.FirstOrDefault(s => s.Id == now[light].Id) is { } usual && usual.Areas.Length == now[light].Areas.Length)
                next[light] = now[light] with { Areas = usual.Areas, Turns = usual.Turns };
        Set(next);
    }

    internal void Enable(int light, int group, bool on)
    {
        var next = (MapLight[])now.Clone();
        next[light] = group < 0 ? now[light] with { Enabled = on } : now[light] with { Groups = [.. now[light].Groups.Select((g, i) => i == group ? g with { Enabled = on } : g)] };
        Set(next);
    }

    /// Another whole map as a draft, one step back.
    internal void Put(JsonNode layout) { if (drag == null) Set(Read(layout)); }

    internal void Rename(int light, int group, string name)
    {
        if (group < 0 || string.IsNullOrWhiteSpace(name) || name.Length > 120 || name == now[light].Groups[group].Name) return;
        var next = (MapLight[])now.Clone();
        next[light] = now[light] with { Groups = [.. now[light].Groups.Select((g, i) => i == group ? g with { Name = name.Trim() } : g)] };
        Set(next);
    }

    // ---- dragging: many small moves from the same beginning, one step back

    internal void BeginDrag()
    {
        if (drag == null && Box is { } box) drag = (now, Areas(), box);
    }

    internal void Drag(MapSide sides, double dx, double dy)
    {
        if (drag is not { } from) return;
        var box = from.Box;
        MapArea[] areas;
        if (sides == MapSide.None)
        {
            if (Snap) (dx, dy) = (Near(box.Left + dx) - box.Left, Near(box.Top + dy) - box.Top);
            areas = Moved(from.Areas, box, dx, dy);
        }
        else
        {
            // the other side stays, is never crossed, and nothing leaves the picture
            double Side(double at, double by, double least, double most) => Math.Clamp(Snap ? Near(at + by) : at + by, least, most);
            double width = Math.Min(Smallest, box.Width), height = Math.Min(Smallest, box.Height);
            var to = new MapArea(
                sides.HasFlag(MapSide.Left) ? Side(box.Left, dx, 0, box.Right - width) : box.Left,
                sides.HasFlag(MapSide.Top) ? Side(box.Top, dy, 0, box.Bottom - height) : box.Top,
                sides.HasFlag(MapSide.Right) ? Side(box.Right, dx, box.Left + width, 1) : box.Right,
                sides.HasFlag(MapSide.Bottom) ? Side(box.Bottom, dy, box.Top + height, 1) : box.Bottom);
            areas = Fitted(from.Areas, box, to);
        }
        Set(With(areas), step: false);
    }

    /// cancel: as before the drag.
    internal void EndDrag(bool cancel = false)
    {
        if (drag is not { } from) return;
        drag = null;
        if (cancel) Set(from.Before, step: false);
        else if (!ReferenceEquals(now, from.Before)) { undo.Add(from.Before); redo.Clear(); Edited?.Invoke(); }
    }
}
