#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-26 (docs/AMBILIGHT.md): the light map: its model, the gestures on the picture, and the tab with its draft, against FakeLightProgram.
public partial class MainWindow
{
    static void AmbientClick(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static void AmbientTick(CheckBox box) { box.IsChecked = box.IsChecked != true; AmbientClick(box); }
    static void AmbientLeave(TextBox box, string text)
    {
        box.Text = text;
        box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null) { RoutedEvent = UIElement.LostKeyboardFocusEvent });
    }

    static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
    static bool Near(MapArea? a, double left, double top, double right, double bottom) => a is { } at && Near(at.Left, left) && Near(at.Top, top) && Near(at.Right, right) && Near(at.Bottom, bottom);

    static void VerifyAmbientMapModel(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        var root = fake.Read(s => s);
        var map = new AmbientMap();
        check(map.Load(root) && map.Lights.Count == 5 && map.Picked.SetEquals([(0, -1)]) && Near(map.Box, 0, 0.02, 1, 0.08) && !map.Changed, "AMB-26 the map is read, and its first light is selected");

        map.Pick(0, 1);
        bool half = Near(map.Box, 0.5, 0.02, 1, 0.08);
        map.BeginDrag(); map.Drag(MapSide.None, -0.2, 0.1); map.Drag(MapSide.None, -0.25, 0.2); map.EndDrag();
        bool moved = Near(map.Box, 0.25, 0.22, 0.75, 0.28) && Near(map.Lights[0].Areas[0].Left, 0);
        map.Undo();
        check(half && moved && Near(map.Box, 0.5, 0.02, 1, 0.08) && !map.Changed && map.CanRedo, "AMB-26 a group is dragged by itself, and the whole drag is one step back");
        map.Redo();
        map.BeginDrag(); map.Drag(MapSide.None, 5, 5); map.EndDrag();
        check(Near(map.Box, 0.5, 0.94, 1, 1), "AMB-26 nothing leaves the picture, and its size stays");
        map.Snap = true; map.Place(new(0.503, 0.402, 0.603, 0.502));
        map.BeginDrag(); map.Drag(MapSide.None, 0.031, 0.037); map.EndDrag(); map.Snap = false;
        check(Near(map.Box, 0.53, 0.44, 0.63, 0.54), $"AMB-26 with Snap an area lands on whole hundredths: {map.Box}");

        map.Load(root, discard: true); map.Pick(0);
        map.BeginDrag(); map.Drag(MapSide.Right | MapSide.Bottom, -0.5, 0.1); map.EndDrag();
        bool sized = Near(map.Box, 0, 0.02, 0.5, 0.18) && Near(map.Lights[0].Areas[0].Width, 1 / 16.0);
        map.BeginDrag(); map.Drag(MapSide.Right, -3, 0);
        bool thin = map.Box is { } narrow && Near(narrow.Width, AmbientMap.Smallest);
        map.EndDrag(cancel: true);
        check(sized && thin && Near(map.Box, 0, 0.02, 0.5, 0.18), "AMB-26 a corner resizes all LEDs together, a side never crosses the other one, and a cancelled drag leaves nothing");
        check(!map.Place(new(0.9, 0, 1.2, 0.1)) && !map.Place(new(0.5, 0.5, 0.5, 0.6)), "AMB-26 a typed area outside the picture or without size is refused");

        map.Pick(0, 1); map.Place(new(0.4, 0.4, 0.6, 0.6));
        var first = map.Areas()[0];
        map.Turn();
        bool quarter = map.Box is { } t && Near(t.Width, 0.2 / map.Aspect) && Near(t.Height, 0.2 * map.Aspect) && map.Lights[0].Turns[4] == 1 && map.Lights[0].Turns[0] == 0 && Near(map.Areas()[0].Top, t.Top);
        map.Turn(); map.Turn(); map.Turn();
        check(quarter && Near(map.Box, 0.4, 0.4, 0.6, 0.6) && Near(map.Areas()[0].Left, first.Left) && map.Lights[0].Turns.All(q => q == 0), "AMB-26 a quarter turn keeps the shape on the screen, and four of them lead back");
        map.Place(new(0, 0.4, 1, 0.6));
        check(!map.Turn() && Near(map.Box, 0, 0.4, 1, 0.6), "AMB-26 a turn that would not fit is not made");

        var last = map.Areas()[^1];
        map.Reverse();
        bool reversed = map.Areas()[0] == last;
        map.Along(MapEdge.Top, 0.1);
        bool top = Near(map.Areas()[0], 0, 0, 0.25, 0.1);
        map.Along(MapEdge.Left, 0.1);
        bool left = Near(map.Areas()[0], 0, 0.75, 0.1, 1);
        map.Along(MapEdge.Columns, 0.1);
        bool columns = Near(map.Areas()[3], 0.75, 0, 1, 1);
        map.Pick(0);
        check(reversed && top && left && columns && !map.IsOneRow, "AMB-26 reverse and the edges work on one row of LEDs");
        map.Reset();
        check(Near(map.Box, 0, 0.02, 1, 0.08), "AMB-26 a light goes back to where the program had it");

        map.Arrange();
        double[] tops = [.. map.Lights.SelectMany(l => l.Groups.Select(g => l.Areas[g.First].Top))];
        check(tops.Zip(tops.Skip(1)).All(p => p.First < p.Second) && map.Lights.All(l => l.Areas.All(a => a.Left >= 0.049 && a.Right <= 0.951 && a.Bottom <= 1.0001)), "AMB-40 Arrange all lays every group as a strip, one under the other");
        map.Grid = 0.05; map.Snap = true; map.Pick(0, 1); map.Place(new(0.503, 0.402, 0.603, 0.502));
        map.BeginDrag(); map.Drag(MapSide.None, 0.031, 0.037); map.EndDrag(); map.Snap = false;
        check(map.Box is { } wide && Near(wide.Left, 0.55) && Near(wide.Top, 0.45), $"AMB-40 the steps of Snap are those of the grid: {map.Box}");
        bool shifted = map.IsMoved(0, 4);
        var draft = map.Box;
        map.Discard(keep: true);
        bool dropped = !map.Changed && !map.IsMoved(0, 4);
        map.Undo();
        check(shifted && dropped && map.Changed && map.Box == draft, "AMB-40 a draft that was dropped comes back with Undo, and a moved LED is known as such");

        VerifyAmbientMapDraft(root, check);
    }

    static void VerifyAmbientMapDraft(JsonNode root, Action<bool, string> check)
    {
        var map = new AmbientMap();
        map.Load(root);
        map.Pick(0, 0); map.Pick(0, 1, more: true);
        bool both = map.Picked.SetEquals([(0, 0), (0, 1)]);
        map.Pick(0, -1, more: true);
        bool whole = map.Picked.SetEquals([(0, -1)]);
        map.PickRange((3, -1), (1, -1));
        bool range = map.Picked.SetEquals([(1, 0), (1, 1), (2, -1), (3, -1)]) || map.Picked.SetEquals([(1, -1), (2, -1), (3, -1)]);
        map.PickRange((0, 1), (2, 0));
        range &= map.Picked.SetEquals([(0, 1), (1, -1), (2, 0)]);
        map.PickLed(0, 5);
        check(both && whole && range && map.Led == 5 && map.Areas().Length == 1 && map.IsPicked(0, 5) && !map.IsPicked(0, 4), "AMB-26 groups, a whole light, a range of lights and one LED are selected");

        var untouched = map.Write();
        check(JsonNode.DeepEquals(untouched, root["layout"]), "AMB-26 a map that was not changed is written as it was read");
        map.Nudge(0, 0.005); map.Enable(1, -1, false); map.Enable(0, 1, false); map.Rename(0, 0, " Desk "); map.Rename(0, 0, "  ");
        var written = map.Write();
        check(!written[1].Yes("enabled", true) && !written[0]["groups"][1].Yes("enabled", true) && written[0]["groups"][0].Text("name") == "Desk" && Near((double)written[0]["regions"][5][1], 0.025)
            && written[0].At("a_later_value").Number("y") == 2.5 && written[0].At("rotation_quarters") == null, "AMB-26 what was changed is written, and what Pathweft does not know stays");

        var other = root.DeepClone();
        other["revision"] = 99; other["settings"]["fps"] = 30;
        bool same = map.Load(other) && map.Changed;
        other = other.DeepClone(); // each answer is another one
        other["layout"][2]["enabled"] = false;
        bool joined = map.Load(other) && map.Changed && !map.Lights[2].Enabled && !map.Lights[1].Enabled;
        other = other.DeepClone();
        other["layout"][0]["regions"][0][1] = 0.05;
        bool conflict = !map.Load(other) && map.Changed && !Near(map.Lights[0].Areas[0].Top, 0.05) && map.Elsewhere.SequenceEqual([map.Lights[0].Name]);
        check(same && joined && conflict && map.Load(other, discard: true) && !map.Changed && !map.Lights[2].Enabled && !map.CanUndo, "AMB-26 AMB-52 a draft stays when other settings change, takes in another light that was changed elsewhere, is not replaced when the same one was, and is dropped by Discard");
        var broken = other.DeepClone(); broken["layout"][0]["regions"][0][3] = 0.01; // it ends above its beginning
        bool refused = false;
        try { map.Load(broken); } catch (FormatException) { refused = true; }
        check(refused && Near(map.Lights[0].Areas[0].Top, 0.05), "AMB-26 a map with an area that cannot be drawn is refused, and the one shown stays");
        // a save under way
        map.Pick(0); map.Nudge(0, 0.01);
        var sent = map.Send();
        map.Nudge(0, 0.01);
        double newest = map.Box.Value.Top;
        var stored = other.DeepClone(); stored["layout"] = sent.DeepClone();
        map.Accept(stored);
        bool newer = map.Changed && Near(map.Box.Value.Top, newest) && JsonNode.DeepEquals(map.Base, sent);
        map.Undo();
        check(newer && !map.Changed && Near(map.Box.Value.Top, newest - 0.01), "AMB-26 what is changed during a save stays a draft on the saved map, with the way back");
        map.Nudge(0, 0.01); sent = map.Send(); map.Nudge(0, 0.01);
        stored["layout"] = sent.DeepClone();
        check(map.Load(stored) && map.Changed && JsonNode.DeepEquals(map.Base, sent), "AMB-26 a save whose answer was lost but which arrived is no change made elsewhere");
        map.Load(other, discard: true);
        other["layout"] = new JsonArray();
        check(map.Load(other) && map.Box == null && !map.Turn() && map.Picked.Count == 0, "AMB-26 a map without lights is no fault");
    }

    static void VerifyAmbientCanvas(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        var map = new AmbientMap();
        map.Load(fake.Read(s => s));
        var canvas = new AmbientMapCanvas(map);
        canvas.Measure(new(664, 400)); canvas.Arrange(new(0, 0, 664, 400));
        canvas.SetLive([], [], [true, false, true, true, true]);
        Point At(double x, double y) => new(canvas.Picture.X + x * canvas.Picture.Width, canvas.Picture.Y + y * canvas.Picture.Height);
        void Drag(Point from, Point to) { canvas.Press(from, ModifierKeys.None); canvas.MoveTo(to); canvas.Release(); }
        check(Near(canvas.Picture.Width / canvas.Picture.Height, 16 / 9.0) && canvas.Picture.Left >= 0 && canvas.Picture.Bottom <= canvas.ActualHeight, "AMB-26 the whole picture is shown in its own shape");

        map.Pick(0, 1); map.Place(new(0.4, 0.4, 0.6, 0.6));
        Drag(At(0.5, 0.45), At(0.6, 0.55));
        bool moved = Near(map.Box, 0.5, 0.5, 0.7, 0.7);
        Drag(At(0.7, 0.7), At(0.8, 0.8));
        check(moved && Near(map.Box, 0.5, 0.5, 0.8, 0.8), $"AMB-26 dragging the middle moves, dragging a corner resizes: {map.Box}");
        var grip = At(0.65, 0.5); grip.Y -= 30;
        canvas.Press(grip, ModifierKeys.None);
        check(map.Lights[0].Turns[4] == 1, "AMB-26 the round handle turns by a quarter");
        map.Undo();
        canvas.Press(At(0.6, 0.6), ModifierKeys.None); canvas.MoveTo(At(0.2, 0.2));
        bool dragging = !Near(map.Box, 0.5, 0.5, 0.8, 0.8);
        check(dragging && canvas.HandleKey(Key.Escape, ModifierKeys.None) && Near(map.Box, 0.5, 0.5, 0.8, 0.8) && !canvas.HandleKey(Key.Escape, ModifierKeys.None), "AMB-26 Esc drops a drag, and otherwise is left to the page");

        canvas.HandleKey(Key.Right, ModifierKeys.None); canvas.HandleKey(Key.Down, ModifierKeys.Shift);
        bool keys = Near(map.Box, 0.505, 0.501, 0.805, 0.801);
        canvas.HandleKey(Key.Z, ModifierKeys.Control); canvas.HandleKey(Key.Z, ModifierKeys.Control);
        bool back = Near(map.Box, 0.5, 0.5, 0.8, 0.8);
        canvas.HandleKey(Key.Y, ModifierKeys.Control);
        check(keys && back && Near(map.Box, 0.505, 0.5, 0.805, 0.8), "AMB-26 arrow keys move, finer with Shift, and Ctrl+Z and Ctrl+Y step back and forth");

        canvas.Shown = MapShown.All;
        canvas.Press(At(0.06, 0.14), ModifierKeys.None); canvas.Release();
        bool away = map.Picked.SetEquals([(0, 1)]);
        canvas.Press(At(0.06, 0.23), ModifierKeys.None); canvas.Release();
        bool other = map.Picked.SetEquals([(2, 0)]);
        canvas.Press(At(0.06, 0.41), ModifierKeys.Control);
        check(away && other && map.Picked.SetEquals([(2, 0), (4, 0)]), "AMB-26 a click selects the light under it, not one that is away, and Ctrl adds another");
        int refused = 0;
        canvas.TurnRefused += () => refused++;
        map.Pick(2); canvas.HandleKey(Key.R, ModifierKeys.None);
        check(refused == 1, "AMB-26 a turn that does not fit is told");

        // one LED, by clicks alone; a hand that trembles moves nothing
        map.Pick(0, 1); map.Place(new(0.4, 0.4, 0.6, 0.6));
        var before = map.Box;
        void Tap(double x, double y) { var p = At(x, y); canvas.Press(p, ModifierKeys.None); canvas.MoveTo(new(p.X + 1, p.Y + 1)); canvas.Release(); }
        Tap(0.43, 0.5); int one = map.Led;
        Tap(0.48, 0.5); int beside = map.Led;
        Tap(0.48, 0.5); bool group = map.Led < 0 && map.Picked.SetEquals([(0, 1)]);
        check(one == 4 && beside == 5 && group && map.Box == before, $"AMB-39 a click into a group picks its LED, another one beside it, and the next click the group again: {one}, {beside}, {group}");
        canvas.MoveTo(At(0.43, 0.5));
        check(canvas.Over is { Length: > 0 }, "AMB-40 the LED under the pointer is named: " + canvas.Over);
        Point? put = null;
        canvas.MiddleSet += p => put = p;
        canvas.Middle = new(0.5, 0.75); canvas.Press(At(0.5, 0.75), ModifierKeys.None); canvas.MoveTo(At(0.25, 0.875)); canvas.Release();
        check(put is { } set && Near(set.X, 0.25) && Near(set.Y, 0.875) && map.Box == before, "AMB-40 the middle of the turning effect is dragged in the picture, and the lights stay");
        canvas.Middle = null;

        var spot = At(0.25, 0.75);
        canvas.ZoomBy(2, spot);
        bool zoomed = Near(canvas.Zoom, 2) && (At(0.25, 0.75) - spot).Length < 0.01;
        canvas.ZoomBy(100); bool most = Near(canvas.Zoom, 8);
        canvas.Fit();
        check(zoomed && most && Near(canvas.Zoom, 1) && (At(0.25, 0.75) - spot).Length < 0.01, "AMB-26 the wheel zooms where it points, up to eight times, and Whole picture leads back");
    }

    async Task VerifyAmbientMapTab(Action<bool, string> check)
    {
        var fake = new FakeLightProgram();
        fake.MakeOwn();
        AmbientDrafts.RenewForVerification();
        AmbientDraftBar.AskForVerification = _ => true;
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await LookForLightsForVerification();
        if (Mode != SpecialMode.None) await ToggleMode(Mode);
        await ToggleMode(SpecialMode.Lights);
        var page = LightsPageForVerification;
        try
        {
            page.Select(AmbientTab.Map);
            var tab = page.MapForVerification;
            var map = tab.MapForVerification;
            var bar = page.BarForVerification;
            JsonNode Stored(int light) => fake.Read(s => s["layout"][light]);
            string Line() => page.CardsForVerification[(int)AmbientTab.Map].Line.Text;
            check(await AmbientUntil(() => map.Lights.Count == 5 && tab.GenerationForVerification == FakeLightProgram.Generation) && !bar.IsVisible && tab.MessageForVerification == null, "AMB-26 the tab shows the map and the picture, without Save while nothing is changed");
            check(tab.ListForVerification.Children.Count == 14, $"AMB-26 every light is listed with its groups: {tab.ListForVerification.Children.Count}");

            map.Pick(0); map.Nudge(0, 0.005);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            bool draft = bar.SaveForVerification.IsVisible && bar.DiscardForVerification.IsVisible && !bar.InsistForVerification.IsVisible && Line() == "Unsaved changes" && Near((double)Stored(0)["regions"][0][1], 0.02);
            fake.Change(s => { s["settings"]["fps"] = 30; s["revision"] = s.Whole("revision", 0) + 1; });
            bar.Press();
            bool saved = await AmbientUntil(() => !map.Changed);
            check(draft && saved && Near((double)Stored(0)["regions"][0][1], 0.025) && fake.Read(s => s["settings"]) is { } o && o.Number("fps") == 30 && o.At("a_later_setting") != null,
                "AMB-26 a change is a draft until Save, which leaves a setting changed meanwhile alone");

            void Elsewhere(Action<JsonObject> what) => fake.Change(s => { what(s); s["revision"] = s.Whole("revision", 0) + 1; });
            map.Nudge(0, 0.005);
            double mine = map.Lights[0].Areas[0].Top;
            Elsewhere(s => s["layout"][2]["enabled"] = false);
            bool joins = await AmbientUntil(() => !map.Lights[2].Enabled) && map.Changed && bar.ReasonForVerification == null && bar.SaveForVerification.IsEnabled;
            Elsewhere(s => s["layout"][0]["regions"][0][1] = 0.021);
            bool told = await AmbientUntil(() => bar.ReasonForVerification?.StartsWith("Changed elsewhere too: " + map.Lights[0].Name, StringComparison.Ordinal) == true);
            bool blocked = !bar.SaveForVerification.IsVisible && bar.InsistForVerification.IsVisible && map.Changed && !bar.Press();
            AmbientClick(bar.InsistForVerification);
            check(joins && told && blocked && await AmbientUntil(() => !map.Changed) && Near((double)Stored(0)["regions"][0][1], mine) && !Stored(2).Yes("enabled", true), $"AMB-26 AMB-52 another light changed elsewhere joins the draft; the same one is said, and is overwritten only when that is wanted: {joins}, {told}, {blocked}");
            map.Nudge(0, 0.005);
            Elsewhere(s => s["layout"][0]["regions"][0][1] = 0.022);
            told = await AmbientUntil(() => bar.InsistForVerification.IsVisible);
            AmbientClick(bar.DiscardForVerification);
            check(told && await AmbientUntil(() => !map.Changed && Near(map.Lights[0].Areas[0].Top, 0.022) && !bar.IsVisible && bar.ReasonForVerification == null), "AMB-26 and Discard shows what is there");

            using var held = new ManualResetEventSlim();
            bool under = false;
            map.Pick(0); map.Nudge(0, 0.005);
            fake.Take();
            fake.Meanwhile = _ => { under = true; held.Wait(5000); }; // the program has the save and has not answered; nothing may read the fake until then
            bar.Press();
            await AmbientUntil(() => under);
            bool waits = !bar.SaveForVerification.IsEnabled && !bar.DiscardForVerification.IsEnabled;
            map.Nudge(0, 0.005);
            double during = map.Lights[0].Areas[0].Top;
            held.Set();
            await AmbientUntil(() => Near((double)Stored(0)["regions"][0][1], during - 0.005));
            await AmbientUntil(() => bar.SaveForVerification.IsEnabled);
            await tab.ReadForVerification(); await tab.ReadForVerification();
            check(waits && map.Changed && Near(map.Lights[0].Areas[0].Top, during) && Near((double)Stored(0)["regions"][0][1], during - 0.005) && bar.ReasonForVerification == null, "AMB-26 a change made while a save is under way is not lost");
            bar.Press();
            check(await AmbientUntil(() => !map.Changed) && Near((double)Stored(0)["regions"][0][1], during), "AMB-26 and is saved with the next one");

            // The program ends between the look and the write: nothing may look saved, and nothing goes to another program.
            using (var other = new FakeLightProgram())
            {
                other.MakeOwn();
                int looks = 0;
                var leaving = new AmbientClient(() => Interlocked.Increment(ref looks) == 1 ? fake.Endpoint with { Pipe = fake.Endpoint.Pipe + "-gone" } : other.Endpoint);
                string lost = await AmbientError(() => leaving.SaveMapAsync(map.Base, map.Write()));
                fake.Meanwhile = null;
                var state = await AmbientClient.Shared.StateAsync();
                other.Take();
                await AmbientClient.For(state.At).LevelAsync(null, 70);
                check(lost == AmbientClient.NotAnswering && other.Take().Length == 0 && fake.Read(s => s["intensity"]["master"]).ToJsonString() == "70", "AMB-26 AMB-30 a change goes to the program that was looked at or is refused in words: " + lost);
            }

            // Review focus: two windows edit the same map.
            var second = new AmbientMapTab(() => AmbientClient.Shared);
            await second.ReadForVerification();
            bool shares = second.MapForVerification == map;
            map.Nudge(0, 0.01);
            Elsewhere(s => s["layout"][0]["regions"][0][1] = 0.05); // the page has not looked since
            var after = Stored(0);
            fake.Take();
            bar.Press();
            bool refused = await AmbientUntil(() => bar.ReasonForVerification?.StartsWith("Changed elsewhere too: ", StringComparison.Ordinal) == true && !AmbientDrafts.Shared.Saving);
            check(shares && refused && map.Changed && fake.Take().Length == 0 && JsonNode.DeepEquals(after, Stored(0)), "AMB-26 two windows have the same draft, and what another program changed a moment before is not overwritten: " + bar.ReasonForVerification);
            AmbientClick(bar.DiscardForVerification);
            check(!map.Changed && Near(map.Lights[0].Areas[0].Top, 0.05), "AMB-26 Discard shows at once what the other one made of it, so the next change is no conflict: " + map.Lights[0].Areas[0].Top);

            map.Pick(0, 1);
            AmbientLeave(tab.NumbersForVerification[0], "10");
            bool typed = map.Box is { } box && Near(box.Left, 0.1) && Near(box.Width, 0.5);
            AmbientLeave(tab.NumbersForVerification[0], "200");
            check(typed && tab.MessageForVerification?.Contains("inside the picture") == true && tab.NumbersForVerification[0].Text == "10", "AMB-26 a place can be typed in percent; one outside the picture is put back and said");
            string fine = 12.345.ToString();
            AmbientLeave(tab.NumbersForVerification[0], fine);
            check(map.Box is { } exact && Near(exact.Left, 0.12345) && tab.NumbersForVerification[0].Text == fine, "AMB-58 a place has three places after the point: " + tab.NumbersForVerification[0].Text);
            AmbientLeave(tab.NumbersForVerification[0], "20");

            page.Select(AmbientTab.Lights);
            await ToggleMode(SpecialMode.Lights); await ToggleMode(SpecialMode.Lights);
            bool kept = Line() == "Unsaved changes";
            page.Select(AmbientTab.Map);
            check(kept && map.Changed && Near(map.Box.Value.Left, 0.2), "AMB-26 a draft stays when the tab or the page is left, and its card says so");

            // Review focus: the light program ends and comes back during a draft.
            fake.Dispose();
            bool gone = await AmbientUntil(() => page.State == null && tab.MessageForVerification == "The light program is not running.");
            check(gone && page.Tab == AmbientTab.Map && map.Changed && bar.IsVisible && !bar.SaveForVerification.IsEnabled && bar.ReasonForVerification?.Contains("does not answer") == true, $"AMB-26 AMB-62 a draft outlives the light program: {gone}, {page.Tab}, {tab.MessageForVerification}, {bar.IsVisible}, {bar.ReasonForVerification}");
            var begunOn = map.Base.DeepClone();
            fake = new FakeLightProgram(); fake.MakeOwn();
            fake.Change(s => s["layout"] = begunOn.DeepClone()); // the same map, as after a restart
            bool another = await AmbientUntil(() => page.State != null && bar.ReasonForVerification?.StartsWith("Another light program", StringComparison.Ordinal) == true);
            await tab.ReadForVerification();
            fake.Take();
            bool turnedDown = !bar.Press() && !bar.InsistForVerification.IsVisible;
            await tab.ReadForVerification();
            check(another && turnedDown && map.Changed && Near(map.Box.Value.Left, 0.2) && fake.Take().Length == 0 && JsonNode.DeepEquals(begunOn, fake.Read(s => s["layout"])),
                "AMB-07 AMB-26 a draft is never saved to the program that comes after the one it was made for, also when both have the same map: " + bar.ReasonForVerification);
            AmbientClick(bar.DiscardForVerification);
            await tab.ReadForVerification();
            bool cleared = await AmbientUntil(() => !map.Changed && bar.ReasonForVerification == null);
            map.Pick(0); map.Nudge(0, 0.005);
            bar.Press();
            check(cleared && await AmbientUntil(() => !map.Changed) && fake.Take().Length == 1, "AMB-26 after Discard the map is that of the program that runs now, and is saved to it");
        }
        finally
        {
            page.Select(AmbientTab.Lights);
            if (Mode == SpecialMode.Lights) await ToggleMode(SpecialMode.Lights);
            fake.Dispose();
            AmbientDraftBar.AskForVerification = null;
            AmbientDrafts.RenewForVerification();
        }
    }
}
#endif
