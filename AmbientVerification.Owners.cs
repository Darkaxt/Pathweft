#if DEBUG
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-10, AMB-22 (docs/AMBILIGHT.md): who may write to a light when the other side is an older one, does not answer, or runs in
// another Windows session. Everything is pretended: no service, light or screen is asked.
public partial class MainWindow
{
    static async Task VerifyAmbientOwners(string root, Action<bool, string> check)
    {
        using (var fake = new FakeLightProgram())
            try
            {
                fake.MakeOwn();
                var state = AmbientState.Parse(fake.Read(s => s));
                string more = "", on = "true";
                int offs = 0;
                const string answer = """{"devices":[{"id":"d1","name":"Desk mouse","kind":"mouse","lamps":8,"on":ON,"connected":true MORE}]}""";
                AmbientOwner.LampsForVerification = () => LampsStatusInfo.Parse(JsonDocument.Parse(answer.Replace("ON", on).Replace("MORE", more)).RootElement).Devices;
                AmbientOwner.OffForVerification = _ => { offs++; on = "false"; return new(true, "applied", ""); };
                Task<string> Take(string light) => AmbientError(() => AmbientOwner.TakeAsync(state, [light]));

                string older = await Take("l4");
                on = "false"; more = ",\"vendor\":1133";
                string off = await Take("l4");
                bool others = await Take("l3") == null;
                check(older == AmbientOwner.Old && off == AmbientOwner.Old && others && offs == 0, "AMB-22 a service that does not say whether it has let go of a light keeps it, and that it has to be updated is said: " + older);
                on = "true"; more = ",\"vendor\":1133,\"held\":false";
                check(await Take("l4") == null && offs == 1, "AMB-22 one that says so lets go of it");

                AmbientOwner.LampsForVerification = () => [];
                static JsonElement Said(string text) => JsonDocument.Parse(text).RootElement;
                AmbientOwner.KeyboardForVerification = () => Said("""{"ok":true,"wanted":null}""");
                older = await Take("l5");
                AmbientOwner.KeyboardForVerification = () => Said("""{"ok":true,"wanted":null,"keyboard_held":true}""");
                check(older == AmbientOwner.Old && await Take("l5") == null, "AMB-22 so also for the laptop's keyboard, which the engine itself waits for when the service says that it is held");
                check(LightScreen.HasLeft(Said("""{"ok":true}""")) == null && LightScreen.HasLeft(Said("""{"keyboard_held":null}""")) == null && LightScreen.HasLeft(Said("""{"keyboard_held":true}""")) == false
                    && LightScreen.HasLeft(Said("""{"keyboard_held":false}""")) == true, "AMB-22 only a plain no says that the keyboard is free");
            }
            finally { (AmbientOwner.LampsForVerification, AmbientOwner.OffForVerification, AmbientOwner.KeyboardForVerification) = (null, null, null); }

        // the file an engine keeps open, held here as by one whose names this session cannot see
        string folder = Path.Combine(root, "ambient", "elsewhere-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var copy = new AmbientEngine.Copy(Path.Combine(folder, "no-such-engine.exe"), folder, "-" + Path.GetFileName(folder), () => null);
        var nobody = new AmbientClient(() => null);
        bool never = AmbientEngine.IsActive(copy);
        File.WriteAllText(copy.Lock, "");
        bool free = !AmbientEngine.IsActive(copy);
        bool runs;
        bool? keyboard;
        using (new FileStream(copy.Lock, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            byte[] colours = AmbientEngine.Grid(nobody, 4, 2, out runs, out keyboard, copy);
            check(!never && free && AmbientEngine.IsActive(copy) && AmbientEngine.IsElsewhere(copy) && colours == null && runs && keyboard == null && AmbientEngine.HasKeyboard(nobody, copy) == null,
                "AMB-10 AMB-35 while an engine in another session has the lights, this one neither takes them for free nor looks at the screen");
        }
        AmbientEngine.Grid(nobody, 4, 2, out runs, out keyboard, copy);
        check(!AmbientEngine.IsActive(copy) && !runs && keyboard == false, "AMB-10 and when it has let go of them they are free");

        // the helper's reader: silent while another session has the lights, and careful until the engine has spoken
        var sent = new ConcurrentQueue<string>();
        int away = 1, spoken = 0;
        Task<JsonElement?> Service(object fields, CancellationToken cancel)
        {
            sent.Enqueue(JsonSerializer.Serialize(fields));
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true }));
        }
        bool? Holder() => Volatile.Read(ref spoken) == 0 ? null : false;
        using (new LightScreen(Service, (_, _) => null, () => true, Holder, () => Volatile.Read(ref away) == 1))
        {
            await Task.Delay(600);
            bool silent = sent.IsEmpty;
            Volatile.Write(ref away, 0);
            bool careful = await AmbientUntil(() => !sent.IsEmpty) && sent.TryPeek(out string first) && first == """{"keyboard":false}""";
            Volatile.Write(ref spoken, 1);
            check(silent && careful && await AmbientUntil(() => sent.Contains("null")), "AMB-22 the helper does not take the keyboard back while another session has the lights or before the engine has said that it does not need it: " + string.Join(" ", sent));
        }
    }
}
#endif
