// AMB-44, AMB-45, AMB-59, AMB-62 (docs/AMBILIGHT-PARITY.md): the window of a light, and what it does to the light. Hardware and Effect open
// the same one on another tab; the light it was opened for is the only one it writes to.
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientDevicesTab
{
    const string WithoutEffects = "This light has no effects to choose here.", NotThere = "The light is not connected.";
    const string NotNow = "Not while the lights are off, resting, tested or looked for";

    /// What the tab says of its lights is new.
    internal event Action Showed;

    /// The light as the OpenRGB program told it last, in the light map or beside it.
    AmbientOldLight Known(LightCard card) => Old is { } all ? (card.Mapped ? all.Lights : all.Others).FirstOrDefault(l => l.Id == card.Id) : null;

    /// Why the light is not asked for its effects now, or null: the one rule for the card's Effect and for the window's tab.
    string NoEffects(LightCard card)
    {
        if (state == null) return AmbientClient.NotAnswering;
        var (device, old) = (state.Device(card.Id), Known(card));
        if (state.Own)
        {
            if (device == null) return NotThere;
            if (device.Shared) return "Edit effects on its card opens this keyboard's effects.";
            if (!device.Effects) return WithoutEffects;
            if (lamps.Any(l => AmbientOwner.Same(l, device))) return "Pathweft's own effect has this light.";
            bool followed = state.Follows(card.Id);
            if (!device.Online && (followed || device.Network == null)) return NotThere; // a network light that is left alone was not asked yet
            return device.CanIdentify == null && followed ? "This light engine tells no effects while the light follows the screen." : null;
        }
        if (card.Mapped && state.Levels.Lights.FirstOrDefault(l => l.Id == card.Id) is not { Online: true }) return NotThere;
        if (old == null) return Old == null ? "The light program has not told its lights yet." : NotThere;
        return !HasEffects(old) ? WithoutEffects : Refuses ? NotNow + "." : null;
    }

    /// Opens the window of a light on one of its tabs. What was refused last and not done since is said on the page.
    async Task OpenAsync(AmbientClient program, LightCard card, int tab)
    {
        if (state == null) throw new InvalidOperationException(AmbientClient.NotAnswering);
        var window = new AmbientLightDialog(Window.GetWindow(this), new LightWork(this, program, card), tab);
#if DEBUG
        if (WindowForVerification != null) { await WindowForVerification(window); window.Close(); }
        else if (PickForVerification != null) { await window.DriveForVerification(PickForVerification); window.Close(); }
        else
#endif
        window.ShowDialog();
        await window.Working; // it may be closed while the light still answers
        if (window.Refusal is { } why) throw new InvalidOperationException(why);
    }

    /// The page and the OpenRGB program's hardware are read again.
    async Task AfterAsync()
    {
        await refresh();
        if (state is { Own: false }) await LookAsync();
        else Show(state);
    }

    /// One light while its window is open: what it is, and every change to it. What is refused is thrown in words, and nothing was written then.
    internal sealed class LightWork
    {
        const string Exchanged = "Another light is there now than the one this was chosen for.";

        readonly AmbientDevicesTab tab;
        readonly AmbientClient program;
        readonly LightCard card;
        readonly AmbientEndpoint at;
        readonly bool own;
        readonly DispatcherTimer open = new() { Interval = TimeSpan.FromSeconds(2) };
        AmbientOldLight[] targets = [];
        /// Pathweft's engine: the light it was opened for, or the first one that was told of.
        string identity;
        bool ended;
        /// The light as it was after an effect that it keeps only when it is told to.
        AmbientOldLight applied;

        internal LightWork(AmbientDevicesTab tab, AmbientClient program, LightCard card)
        {
            (this.tab, this.program, this.card, at, own) = (tab, program, card, tab.state.At, tab.state.Own);
            (Name, Light, identity) = (card.Name.Text, tab.Known(card), tab.state.Device(card.Id)?.Identity);
            Groups = card.Mapped ? tab.Groups(card.Id) : [];
            Leds = card.Mapped ? tab.Leds(card.Id) : Light?.LedNames.Length ?? 0;
            // the light is opened for its effects, which takes a moment, and stays open while the window is there
            open.Tick += async (_, _) => { try { await program.EffectsAsync(card.Id); } catch (InvalidOperationException) { } }; // Apply says what is wrong
        }

        internal string Name { get; }
        internal bool Mapped => card.Mapped;
        internal JsonNode[] Groups { get; }
        internal int Leds { get; }
        /// The light of the OpenRGB program every change is meant for.
        internal AmbientOldLight Light { get; private set; }
        /// Said once after the effects were read: they are another light's than the window was opened for.
        internal string Notice { get; private set; }

        bool Here => tab.state?.At == at;

        internal event Action Changed { add => tab.Showed += value; remove => tab.Showed -= value; }
        internal void End() { ended = true; open.Stop(); }
        internal Task AfterAsync() => tab.AfterAsync();

        // ---- what it is

        /// Who has it now, as its card says it.
        internal string Says => !Here ? AmbientClient.NotAnswering : tab.cards.GetValueOrDefault(Mapped ? card.Id : Beside + card.Id) is not { } now ? NotThere
            : now.Says is { Length: > 0 } says ? says : Mapped ? "" : "Not in the light map";

        /// Null: not known now.
        internal (string Label, string Value)[] Facts()
        {
            if (!Here) return null;
            var old = tab.Known(card) ?? Light;
            return tab.FactsOf(card, tab.state.Device(card.Id)?.Info ?? old?.Info, old, Groups, Mapped ? tab.Leds(card.Id) : old?.LedNames.Length ?? 0, Says);
        }

        internal string NoEffects() => Here ? tab.NoEffects(card) : AmbientClient.NotAnswering;

        /// Why its zones and its driver cannot be set now, or null.
        internal string NoSetting() => !Here ? AmbientClient.NotAnswering : tab.Refuses ? NotNow + "." : null;

        /// The program's hardware was not read yet when the window opened. True: it is known now.
        internal bool Found() => Light == null && Here && (Light = tab.Known(card)) != null;

        /// The light is this one from now on: another size makes it another one for the program, and an exchange has been said.
        internal void Adopt(AmbientOldLight now)
        {
            if (Light?.Identity != now.Identity) (applied, targets) = (null, []);
            Light = now;
        }

        // ---- its effects

        /// Asks the light. None: it has none; no answer is thrown.
        internal async Task<LightEffectPart[]> ReadAsync()
        {
            if (!Here) throw new InvalidOperationException(AmbientClient.NotAnswering);
            Notice = null;
            const string Other = "Another light is there now than when this window was opened.";
            if (!own)
            {
                var (there, now, read) = await tab.OldPartsAsync(program, card);
                if (Light != null && Light.Identity != there.Identity) Notice = Other;
                if (Light?.Identity != there.Identity) Adopt(there);
                targets = now;
                return read;
            }
            KeepDraft(tab.state.Follows(card.Id) && tab.drafts.Map.Holds(card.Id));
            var parts = await tab.OwnPartsAsync(program, card);
            string found = (await program.StateAsync())?.Device(card.Id)?.Identity; // known once the light is open
            if (found != null && identity != null && found != identity) Notice = Other;
            identity = found ?? identity;
            if (!ended) open.Start();
            return parts;
        }

        /// What a light can show is read again after this: another one is there, or the program's numbers may be others.
        internal bool Rereads(InvalidOperationException refused) => !own || refused is AmbientChangedException;

        internal async Task ApplyAsync(int part, LightEffectChoice choice)
        {
            applied = null;
            if (!own) { await ApplyOldAsync(part, choice); return; }
            if (await program.StateAsync() is not { } fresh) throw new InvalidOperationException(AmbientClient.NotAnswering);
            KeepDraft(fresh.Follows(card.Id) && tab.drafts.Map.Holds(card.Id));
            if (fresh.Device(card.Id)?.Identity is { } there && identity != null && there != identity) throw new AmbientChangedException(Exchanged + " Apply it again if it is meant for this one.", null);
            await AmbientOwner.TakeAsync(fresh, [card.Id]); // AMB-22: one writer
            await program.EffectsAsync(card.Id, AmbientEffects.Write(choice), identity);
            // while the lights are dark it is kept, and shown when they come back
            bool dark = tab.state != null && tab.Darkness() != null;
            var after = await UntilAsync(program, card.Id, e => !e.Busy || dark);
            if (after.Error is { Length: > 0 } error) throw new InvalidOperationException(AmbientClient.Sentence(error));
            if (after.Busy && !dark) throw new InvalidOperationException("The light has not taken the effect yet.");
        }

        async Task ApplyOldAsync(int part, LightEffectChoice choice)
        {
            if (NoSetting() is { } not) throw new InvalidOperationException(not);
            if (part >= targets.Length) throw new InvalidOperationException("The light does not have this effect any more.");
            var target = targets[part];
            await SameAsync(target);
            await program.ShowOldAsync(target, choice);
            if (target.Zone >= 0) return;
            try
            {
                var all = await program.HardwareAsync();
                applied = (Mapped ? all?.Lights : all?.Others)?.FirstOrDefault(l => l.Id == target.Id && l.Identity == target.Identity && l.Keepable != null);
            }
            catch (InvalidOperationException) { } // it has the effect; only Keep is not offered
        }

        async Task<AmbientOldLight> SameAsync(AmbientOldLight light)
        {
            try { return await program.ThereAsync(light); }
            catch (AmbientChangedException changed) { throw new AmbientChangedException(Exchanged + " Apply it again if it is meant for this one.", changed.Now); }
        }

        // ---- whose it is

        /// The card's switch would give it back to the screen.
        internal bool CanFollow => Here && Mapped && !tab.Follows(card.Id) && !(tab.Refuses && tab.OldLight(card.Id) is { Own: true });

        /// As the card's switch: an effect of the OpenRGB program ends at once, everything else joins the draft of the light map.
        internal async Task FollowAsync()
        {
            applied = null;
            if (tab.OldLight(card.Id) is not { Own: true } || Light == null) { tab.Follow(card.Id, null, true); return; }
            if (NoSetting() is { } not) throw new InvalidOperationException(not);
            AmbientOldLight there;
            try { there = await program.ThereAsync(Light); }
            catch (AmbientChangedException changed) { Adopt(changed.Now); throw; }
            tab.Draft(card.Id, null, true);
            await program.GiveBackAsync(there);
        }

        /// The effect that was applied here last is unchanged, and the light keeps it only when it is told to.
        internal bool CanKeep => applied != null && NoSetting() == null && !(tab.Known(card) is { } now && now.Identity != applied.Identity);

        internal void Withdraw() => applied = null;

        internal async Task KeepAsync()
        {
            var meant = applied ?? throw new InvalidOperationException("Apply the effect first.");
            applied = null;
            var there = await program.ThereAsync(meant);
            if (!there.Own || !JsonNode.DeepEquals(there.Shown, meant.Shown)) throw new InvalidOperationException("The light shows another effect now. Nothing was written into it.");
            await program.KeepAsync(there);
        }

        // ---- its zones and its driver

        internal Task ResizeAsync(AmbientZone zone, int count) => SetAsync(() => program.ResizeAsync(Light, zone, count));

        internal Task ChangeOptionsAsync(int zone, (AmbientOption Option, JsonNode Seen)[] chosen, AmbientOptions wanted) => SetAsync(() => program.ChangeOptionsAsync(Light, zone, chosen, wanted));

        /// The light is read again after a change: another size makes it another light for the program.
        async Task SetAsync(Func<Task> change)
        {
            if (NoSetting() is { } not) throw new InvalidOperationException(not);
            await change();
            Adopt((await program.HardwareAsync())?.Others.FirstOrDefault(l => l.Id == card.Id) ?? throw new InvalidOperationException("The light is not connected any more."));
        }
    }
}
