// AMB-61 (docs/AMBILIGHT-PARITY.md, "Export"): the change of the light map that is saved, read back and taken back, and the menus and dialogs.
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileExplorer.Thermals;
using Forms = System.Windows.Forms;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientPictures
{
    const string Checked = " [save check]";

    // ---- the light map, changed as a user does it

    /// Whether one area and whether several went to the program and back. The map is as before, also when something goes wrong.
    async Task<(bool One, bool Several)> ExerciseAsync()
    {
        var drafts = AmbientDrafts.Shared;
        var map = drafts.Map;
        var before = (await StateAsync()).Root;
        var old = before.At("layout").DeepClone();
        long revision = before.Whole("revision", 0);
        if (old is not JsonArray { Count: > 0 }) throw new InvalidOperationException("The light map has no lights to change.");
        try
        {
            Turn(map);
            int turned = map.Lights[0].Turns[map.Lights[0].Groups.Length > 0 ? map.Lights[0].Groups[0].First : 0];
            string name = map.Lights[0].Groups is [var group, ..] ? group.Name + Checked : null;
            if (name != null) map.Rename(0, 0, name);
            var now = await SaveAsync(revision + 1, "the changed map");
            var light = MapLight.Read((JsonObject)now.Root.At("layout")[0]);
            if (name != null && light.Groups[0].Name != name) throw new InvalidOperationException("The new name of the group did not come back.");
            if (light.Turns[light.Groups.Length > 0 ? light.Groups[0].First : 0] != turned) throw new InvalidOperationException("The turn of the area did not come back.");
            await BackAsync(old, revision + 2);

            int at = Enumerable.Range(0, map.Lights.Count).FirstOrDefault(i => map.Lights[i].Groups.Length > 1, -1);
            if (at < 0) return (true, false);
            map.Pick(at, 0);
            for (int i = 1; i < map.Lights[at].Groups.Length; i++) map.Pick(at, i, more: true);
            var picked = map.Picked.ToHashSet();
            var box = map.Box.Value;
            const double Step = 0.05, Room = 0.001;
            var (dx, dy) = box.Left > Room ? (-Step, 0.0) : box.Right < 1 - Room ? (Step, 0.0) : box.Top > Room ? (0.0, -Step) : box.Bottom < 1 - Room ? (0.0, Step) : (0.0, 0.0);
            if (dx == 0 && dy == 0) { map.Place(new(0, 0, 0.9, 0.9)); (dx, dy) = (Step, 0); } // it fills the picture
            map.Nudge(dx, dy);
            var put = map.Lights[at].Areas;
            now = await SaveAsync(revision + 3, "the moved areas");
            var back = MapLight.Read((JsonObject)now.Root.At("layout")[at]).Areas;
            if (back.Length != put.Length || !back.Zip(put).All(p => Same(p.First, p.Second))) throw new InvalidOperationException("The areas that were moved together did not come back where they were put.");
            if (!map.Picked.SetEquals(picked)) throw new InvalidOperationException("The areas that were moved are not chosen any more.");
            await BackAsync(old, revision + 4);
            return (true, true);
        }
        finally { await RestoreAsync(old); }
    }

    /// The program may keep fewer digits.
    static bool Same(MapArea a, MapArea b) => new[] { a.Left - b.Left, a.Top - b.Top, a.Right - b.Right, a.Bottom - b.Bottom }.All(d => Math.Abs(d) < 1e-6);

    /// Save, as it stands in the heading of the page.
    async Task<AmbientState> SaveAsync(long revision, string what)
    {
        var drafts = AmbientDrafts.Shared;
        await SettleAsync();
        if (!page.SaveShown || !page.PressSave()) throw new InvalidOperationException($"Save was not offered for {what}.");
        if (!await UntilAsync(() => !drafts.Saving && (!drafts.LightsChanged || page.Refused != null))) throw new InvalidOperationException($"The light program did not save {what}.");
        if (page.Refused is { } why) throw new InvalidOperationException($"The light program did not save {what}: {why}");
        var now = await StateAsync();
        return now.Revision == revision ? now : throw new InvalidOperationException($"After saving {what} the revision is {now.Revision} and not {revision}: something else changed the lights meanwhile.");
    }

    async Task BackAsync(JsonNode old, long revision)
    {
        AmbientDrafts.Shared.Map.Put(old);
        if (!JsonNode.DeepEquals((await SaveAsync(revision, "the old map")).Root.At("layout"), old)) throw new InvalidOperationException("The old map did not come back as it was.");
    }

    static async Task RestoreAsync(JsonNode old)
    {
        var drafts = AmbientDrafts.Shared;
        await UntilAsync(() => !drafts.Saving);
        drafts.DiscardLights();
        var now = await StateAsync();
        if (JsonNode.DeepEquals(now.Root.At("layout"), old)) return;
        drafts.Load(now);
        drafts.Map.Put(old);
        await drafts.SaveLightsAsync(insist: true);
        if (!JsonNode.DeepEquals((await StateAsync()).Root.At("layout"), old)) throw new InvalidOperationException("The light map could not be put back as it was.");
    }

    static async Task<AmbientState> StateAsync() => await AmbientClient.Shared.StateAsync() ?? throw new InvalidOperationException(AmbientClient.NotAnswering);

    // ---- dialogs

    async Task DialogsAsync()
    {
        var views = List(told, "hardware_views");
        page.Select(AmbientTab.Devices);
        await page.ReadyAsync();
        foreach (var light in page.State.Levels.Lights.Select(l => l.Id).Concat(page.Devices.OutsideMap).ToArray())
        {
            int number = views.Count;
            try
            {
                foreach (var (part, dialog) in await page.Devices.DialogsAsync(light))
                    views.Add(new JsonObject { ["device"] = light, ["part"] = part, ["title"] = dialog.Title, ["path"] = await ShotAsync(dialog, $"hardware-{number++}") });
            }
            catch (InvalidOperationException error) { views.Add(new JsonObject { ["device"] = light, ["error"] = error.Message }); } // it does not answer, or was unplugged
        }

        var when = AmbientWhen.Build(null, page.State.Awake, out var field);
        told["awake_expiration"] = new JsonObject { ["path"] = await ShotAsync(when, "awake-expiration"), ["calendar"] = Save(field.Month(), "awake-calendar") };
    }

    async Task<string> ShotAsync(Window dialog, string name)
    {
        Hide(dialog);
        dialog.Show();
        await SettleAsync();
        try { return Save((FrameworkElement)dialog.Content, name); }
        finally { dialog.Close(); }
    }

    // ---- menus

    async Task TrayAsync()
    {
        await AmbientTray.LookAsync(null);
        var tray = List(told, "tray");
        foreach (var (name, menu) in new[] { ("window", window.TrayForPictures()), ("helper", ThermalsHost.MenuForPictures()) })
            using (menu)
            {
                tray.Add(new JsonObject { ["menu"] = name, ["path"] = Save(menu, "tray-" + name), ["entries"] = Entries(menu.Items) });
                int open = 0;
                foreach (var item in menu.Items.OfType<Forms.ToolStripMenuItem>().Where(i => i.HasDropDownItems))
                    tray.Add(new JsonObject { ["menu"] = $"{name}-{++open}", ["path"] = Save(menu, $"tray-{name}-{open}", item), ["entries"] = Entries(item.DropDownItems) });
            }
        foreach (var (name, menu) in new[] { ("lights", page.LightsMenu()), ("warm-screen", page.ScreenMenu()), ("keep-awake", page.AwakeMenu()) }) Add(menu, name);

        void Add(ContextMenu menu, string name)
        {
            var entries = Entries(menu.Items);
            menu.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            menu.Arrange(new(menu.DesiredSize));
            tray.Add(new JsonObject { ["menu"] = name, ["path"] = Save(menu, "menu-" + name), ["entries"] = entries });
            int part = 0;
            foreach (var item in menu.Items.OfType<MenuItem>().Where(i => i.Items.Count > 0).ToArray())
            {
                var under = new ContextMenu();
                foreach (var each in item.Items.Cast<object>().ToArray()) { item.Items.Remove(each); under.Items.Add(each); }
                Add(under, $"{name}-{++part}");
            }
        }
    }

    static JsonArray Entries(ItemCollection of) => new([.. of.Cast<object>().Select(i => (JsonNode)(i is MenuItem item
        ? Entry(item.Header?.ToString().Replace("__", "_"), item.IsChecked, item.IsEnabled, item.Items.Count == 0 ? null : Entries(item.Items)) : new JsonObject { ["separator"] = true }))]);

    static JsonArray Entries(Forms.ToolStripItemCollection of) => new([.. of.Cast<Forms.ToolStripItem>().Select(i => (JsonNode)(i is Forms.ToolStripSeparator ? new JsonObject { ["separator"] = true }
        : Entry(i.Text, i is Forms.ToolStripMenuItem { Checked: true }, i.Enabled, i is Forms.ToolStripMenuItem { HasDropDownItems: true } more ? Entries(more.DropDownItems) : null)))]);

    static JsonObject Entry(string text, bool marked, bool enabled, JsonArray under)
    {
        var entry = new JsonObject { ["text"] = text, ["separator"] = false, ["marked"] = marked, ["enabled"] = enabled };
        if (under != null) entry["children"] = under;
        return entry;
    }

    /// open: its entries are beside the menu.
    string Save(Forms.ContextMenuStrip menu, string name, Forms.ToolStripMenuItem open = null)
    {
        static void Lay(Forms.ToolStripDropDown part) { part.CreateControl(); part.Size = part.GetPreferredSize(System.Drawing.Size.Empty); part.PerformLayout(); }
        Lay(menu);
        var (whole, at) = (menu.Size, System.Drawing.Point.Empty);
        if (open != null)
        {
            Lay(open.DropDown);
            at = new(menu.Width, open.Bounds.Top);
            whole = new(menu.Width + open.DropDown.Width, Math.Max(menu.Height, at.Y + open.DropDown.Height));
        }
        using var bitmap = new System.Drawing.Bitmap(whole.Width, whole.Height);
        menu.DrawToBitmap(bitmap, new(System.Drawing.Point.Empty, menu.Size));
        open?.DropDown.DrawToBitmap(bitmap, new(at, open.DropDown.Size));
        string path = Path.Combine(wish.Folder, name + ".png");
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        return path;
    }
}
