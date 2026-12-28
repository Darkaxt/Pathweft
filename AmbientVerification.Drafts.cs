#if DEBUG
using System.Text.Json.Nodes;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-52, AMB-62 (docs/AMBILIGHT-PARITY.md, "Drafts"): the two drafts without a page: what is sent and when, and what is changed elsewhere
// meanwhile, against FakeLightProgram.
public partial class MainWindow
{
    static async Task VerifyAmbientDraftModel(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        var client = AmbientClient.For(fake.Endpoint);
        var draft = AmbientDrafts.Shared;
        async Task Look() { var (root, at) = await client.LookAsync(new() { ["command"] = "snapshot" }); draft.Load(root, at); }
        async Task<string> Refused(Func<Task> what) { try { await what(); return null; } catch (InvalidOperationException error) { return error.Message; } }
        try
        {
            AmbientDrafts.RenewForVerification();
            draft = AmbientDrafts.Shared;
            await Look();
            fake.Take();
            check(!draft.Changed && draft.Output.Now.Number("saturation", 0) == 1.2 && draft.Map.Lights.Count == 5, "AMB-52 the drafts begin with what the light program has");

            // values and lights, one request
            draft.ChangeOutput("saturation", 1.4); draft.ChangeOutput("blur", 2.5);
            draft.Map.Enable(2, -1, false);
            await Look();
            bool held = fake.Take().Length == 0 && draft.LightsChanged && !draft.ScreenChanged && draft.Output.Now.Number("saturation", 0) == 1.4;
            long before = fake.Read(s => s["revision"]).GetValue<long>();
            await draft.SaveLightsAsync();
            var sent = fake.Take().Select(r => JsonNode.Parse(r)).ToArray();
            check(held && sent.Length == 1 && sent[0].Text("command") == "save" && sent[0].Whole("revision", 0) == before && sent[0].At("settings").Number("saturation", 0) == 1.4 && sent[0].At("settings").Number("blur", 0) == 2.5
                && !sent[0].At("layout")[2].Yes("enabled", true) && sent[0].At("settings").At("a_later_setting") != null && !draft.Changed, $"AMB-52 nothing is sent before Save, and Save sends the settings and the light map in one request: {sent.Length}");

            draft.ChangeOutput("fps", 30); draft.Map.Enable(0, -1, false);
            draft.DiscardLights();
            await Look();
            check(fake.Take().Length == 0 && !draft.Changed && draft.Output.Now.Number("fps", 0) == 15 && draft.Map.Lights[0].Enabled, "AMB-52 a discarded draft never reached the light program");
            draft.ChangeOutput("fps", 30); draft.ChangeOutput("fps", 15);
            check(!draft.Changed, "AMB-52 a value set back is no change");

            // changed elsewhere, another value and another light
            draft.ChangeOutput("fps", 30); draft.Map.Enable(0, -1, false);
            fake.Change(s => { s["settings"]["smoothing_ms"] = 300; s["layout"][3]["enabled"] = false; s["revision"] = s.Whole("revision", 0) + 1; });
            await Look();
            bool joined = draft.LightsHeld == null && draft.Output.Now.Number("smoothing_ms", 0) == 300 && draft.Output.Now.Number("fps", 0) == 30 && !draft.Map.Lights[3].Enabled && !draft.Map.Lights[0].Enabled;
            await draft.SaveLightsAsync();
            check(joined && fake.Read(s => s["settings"]["smoothing_ms"]).GetValue<int>() == 300 && fake.Read(s => s["settings"]["fps"]).GetValue<int>() == 30
                && !fake.Read(s => s["layout"][3]).Yes("enabled") && !fake.Read(s => s["layout"][0]).Yes("enabled") && !draft.Changed, "AMB-52 what is changed elsewhere joins the draft, and both are saved");

            // the same value and the same light
            draft.ChangeOutput("brightness", 0.5); draft.Map.Enable(4, -1, false);
            fake.Change(s => { s["settings"]["brightness"] = 0.8; s["layout"][4]["name"] = "Another name"; s["revision"] = s.Whole("revision", 0) + 1; });
            fake.Take();
            string why = await Refused(() => draft.SaveLightsAsync());
            check(why != null && why.Contains("Brightness") && why.Contains(draft.Map.Lights[4].Name) && fake.Take().Length == 0 && draft.LightsChanged && draft.LightsHeld == why && draft.CanInsist, $"AMB-52 a conflict is named, and nothing is sent: {why}");
            await draft.SaveLightsAsync(insist: true);
            check(fake.Read(s => s["settings"]["brightness"]).GetValue<double>() == 0.5 && !fake.Read(s => s["layout"][4]).Yes("enabled") && fake.Read(s => s["layout"][4]).Text("name") == "Another name" && !draft.Changed, "AMB-52 Save all the same keeps the draft's values and what else was changed there");
            draft.ChangeOutput("brightness", 0.7);
            fake.Change(s => { s["settings"]["brightness"] = 0.9; s["revision"] = s.Whole("revision", 0) + 1; });
            await Look();
            bool lost = draft.LightsHeld != null && draft.LosesLights;
            draft.DiscardLights();
            check(lost && !draft.Changed && draft.Output.Now.Number("brightness", 0) == 0.9, "AMB-52 a discarded conflict shows what is there now");

            // a change between the look and the save
            draft.ChangeOutput("fps", 20);
            fake.Take();
            fake.Meanwhile = s => { s["settings"]["scene_cut"] = 80; s["revision"] = s.Whole("revision", 0) + 1; };
            await draft.SaveLightsAsync();
            check(fake.Take().Length == 2 && fake.Read(s => s["settings"]["scene_cut"]).GetValue<int>() == 80 && fake.Read(s => s["settings"]["fps"]).GetValue<int>() == 20, "AMB-52 a change in the last moment is read before the draft is saved over it");

            // the warm screen by itself
            draft.ChangeOutput("fps", 25);
            draft.ChangeScreen(s => ((JsonObject)s["NightConfiguration"])["Temperature"] = 3000);
            fake.Change(s => { s["screen"]["settings"]["NightConfiguration"]["Brightness"] = 0.7; s["screen"]["revision"] = 12; });
            fake.Take();
            await draft.SaveScreenAsync();
            var alone = fake.Take();
            check(alone.Length == 1 && JsonNode.Parse(alone[0]).Text("command") == "screen" && fake.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Temperature", 0) == 3000
                && fake.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Brightness", 0) == 0.7 && draft.LightsChanged && !draft.ScreenChanged, "AMB-52 the warm screen is a draft of its own, with its own revision");
            draft.ChangeScreen(s => ((JsonObject)s["DayConfiguration"])["Temperature"] = 6000);
            fake.Change(s => s["screen"]["settings"]["DayConfiguration"]["Temperature"] = 6200);
            await Look();
            check(draft.ScreenHeld is { } both && both.Contains("Day colour temperature") && draft.LightsHeld == null, "AMB-52 a conflict in the warm screen does not hold up the lights");
            draft.DiscardScreen();

            // refused, no answer, no connection
            fake.Refuse = "Wrong setting";
            string refused = await Refused(() => draft.SaveLightsAsync());
            bool kept = draft.LightsChanged;
            var wait = AmbientClient.ReplyTimeout;
            AmbientClient.ReplyTimeout = TimeSpan.FromMilliseconds(400);
            fake.Silent = true;
            string silent = await Refused(() => draft.SaveLightsAsync());
            AmbientClient.ReplyTimeout = wait;
            check(refused == "Wrong setting." && kept && silent != null && draft.LightsChanged && !draft.Saving, $"AMB-52 a refused save and one without an answer keep the draft: {refused} {silent}");
            await draft.SaveLightsAsync();
            check(!draft.Changed && fake.Read(s => s["settings"]["fps"]).GetValue<int>() == 25, "AMB-52 the same draft can be saved again");

            // another light program
            using var other = new FakeLightProgram();
            other.MakeOwn();
            other.Change(s => s["settings"]["fps"] = 50);
            draft.ChangeOutput("fps", 40);
            var stranger = await AmbientClient.For(other.Endpoint).LookAsync(new() { ["command"] = "snapshot" });
            bool refusedOther = !draft.Load(stranger.Root, stranger.At) && draft.LightsHeld != null && !draft.CanInsist && draft.Output.Now.Number("fps", 0) == 40;
            other.Take(); fake.Take();
            string not = await Refused(() => draft.SaveLightsAsync());
            bool none = not != null && other.Take().Length == 0 && fake.Take().Length == 0;
            draft.DiscardLights();
            check(refusedOther && none && draft.Load(stranger.Root, stranger.At) && draft.Output.Now.Number("fps", 0) == 50 && !draft.Changed, $"AMB-52 a draft is never sent to another light program than its own: {not}");
        }
        finally { AmbientDrafts.RenewForVerification(); }
    }
}
#endif
