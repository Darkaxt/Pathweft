// AMB-22 (docs/AMBILIGHT.md): one writer per light. A light is driven either by the light engine or by Pathweft's own effects in the
// hardware service, and the side that has it lets go before the other one begins. The laptop's keyboard needs nothing here when the
// engine takes it: its effects are in the keyboard, and the engine waits until the service has stopped sending it the screen.
using System.Diagnostics;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal static class AmbientOwner
{
    internal static TimeSpan Patience = TimeSpan.FromSeconds(10);
    static readonly TimeSpan Look = TimeSpan.FromMilliseconds(100);

#if DEBUG
    /// The checks' lamps in place of the hardware service's; switching one off is told to the second.
    internal static Func<LampDeviceInfo[]> LampsForVerification;
    internal static Func<string, LampsAnswer> OffForVerification;
    /// What the hardware service answers when the laptop's keyboard is asked for.
    internal static Func<JsonElement> KeyboardForVerification;
#endif

    /// A service from before the ambient lights says neither who made a light nor when it has let go of it: silence is no consent.
    internal const string Old = "Pathweft's hardware service is an older one that does not say when it has let go of a light. Update Pathweft with its Setup, so that both are of one version.";

    internal static bool Same(LampDeviceInfo lamp, AmbientDevice light) => Same(lamp, light.Vendor, light.Kind);
    internal static bool Same(LampDeviceInfo lamp, int vendor, string kind) => vendor != 0 && (lamp.Vendor == vendor || lamp.Vendor == LampDeviceInfo.NotSaid) && lamp.Kind == kind;

    /// The Dynamic Lighting devices Pathweft sets now, for showing them. Not known: none.
    internal static async Task<LampDeviceInfo[]> LampsOnAsync()
    {
        try { return [.. (await LampsAsync().ConfigureAwait(false)).Where(d => d.On)]; }
        catch (InvalidOperationException) { return []; }
    }

    /// Those Pathweft sets, still writes to, or of which the service does not say whether it does. None only when that is certain; otherwise it is thrown in words.
    static async Task<LampDeviceInfo[]> LampsAsync()
    {
#if DEBUG
        if (LampsForVerification != null) return [.. LampsForVerification().Where(d => d.On || d.Held != false)];
#endif
        if (Settings.Profile != null) return [];
        try
        {
            using var cancel = new CancellationTokenSource(Patience);
            if (await LampsClient.StatusAsync(cancel.Token).ConfigureAwait(false) is { } lamps) return [.. lamps.Devices.Where(d => d.On || d.Held != false)];
            if (LampsClient.NoService()) return [];
        }
        catch (InvalidOperationException error) when (error.Message == LampsClient.NoSuchPart) { return []; }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { throw new InvalidOperationException(Silent, error); }
        throw new InvalidOperationException(Silent);
    }

    const string Silent = "The hardware service did not say which lights have Pathweft's own effects. Try again in a moment.";

    /// Before lights begin to follow the screen. A refusal is thrown in words, and nothing begins.
    internal static Task TakeAsync(AmbientState state, IEnumerable<string> ids)
    {
        var lights = ids.Select(state.Device).Where(d => d is { Vendor: not 0 }).ToArray();
        return TakeAsync(lamp => lights.Any(l => Same(lamp, l)), lights.Length > 0, lights.Any(l => l.Shared));
    }

    /// Those of `ids` that Pathweft's own effects have or may have. A light that follows the screen has been taken already. Thrown in words when that is not known.
    internal static async Task<string[]> TakenAsync(AmbientState state, IEnumerable<string> ids)
    {
        var lights = ids.Where(id => !state.Follows(id)).Select(state.Device).Where(d => d is { Vendor: not 0 }).ToArray();
        if (lights.Length == 0) return [];
        var lamps = await LampsAsync().ConfigureAwait(false);
        return [.. lights.Where(l => lamps.Any(p => Same(p, l))).Select(l => l.Id)];
    }

    /// keyboard: the laptop's keyboard may be among them. The engine takes that one itself, but only from a service that says when it is free.
    internal static async Task TakeAsync(Func<LampDeviceInfo, bool> which, bool any = true, bool keyboard = false)
    {
        if (!any) return;
        if (keyboard) await KnowsKeyboardAsync().ConfigureAwait(false);
        bool taken = false;
        var lamps = (await LampsAsync().ConfigureAwait(false)).Where(which).ToArray();
        if (lamps.Any(d => d.Held == null)) throw new InvalidOperationException(Old); // before any is switched off
        foreach (var lamp in lamps)
        {
            if (!lamp.On) continue;
            var answer = await OffAsync(lamp.Id).ConfigureAwait(false);
            if (!answer.Ok) throw new InvalidOperationException($"Pathweft's own effect on {lamp.Name} did not let go of it. " + answer.Message);
            taken = true;
        }
        // switched off is not yet let go of: a write may be under way
        for (var clock = Stopwatch.StartNew(); (await LampsAsync().ConfigureAwait(false)).FirstOrDefault(d => d.Held != false && which(d)) is { } held; await Task.Delay(Look).ConfigureAwait(false))
            if (clock.Elapsed > Patience) throw new InvalidOperationException($"Pathweft's own effect on {held.Name} has not let go of it yet. Try again in a moment.");
        if (taken) await NoteAsync().ConfigureAwait(false);
    }

    static async Task KnowsKeyboardAsync()
    {
        JsonElement? answer = null;
        try
        {
#if DEBUG
            if (KeyboardForVerification != null) answer = KeyboardForVerification();
#endif
            if (answer == null)
            {
                if (Settings.Profile != null) return;
                using var cancel = new CancellationTokenSource(Patience);
                answer = await LampsClient.Pipe.RequestAsync("lights_screen", new { keyboard = false }, cancel.Token).ConfigureAwait(false);
                if (answer == null && LampsClient.NoService()) return;
            }
        }
        catch (InvalidOperationException error) when (error.Message == LampsClient.NoSuchPart) { return; }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { throw new InvalidOperationException(Silent, error); }
        if (answer is not { } said) throw new InvalidOperationException(Silent);
        if (LightScreen.HasLeft(said) == null) throw new InvalidOperationException(Old);
    }

    static async Task<LampsAnswer> OffAsync(string id)
    {
#if DEBUG
        if (OffForVerification != null) return OffForVerification(id);
#endif
        try
        {
            using var cancel = new CancellationTokenSource(Patience);
            return await LampsClient.SetAsync(new { id, on = false }, cancel.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { return new(false, "failed", "The hardware service did not answer."); }
    }

    static async Task NoteAsync()
    {
        if (Settings.Profile != null) return;
        using var cancel = new CancellationTokenSource(Patience);
        try { await LightScreen.NoteAsync(cancel.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { } // asked again at the next change
    }

    /// Before Pathweft's own effects are switched on for a Dynamic Lighting device.
    internal static Task GiveUpAsync(AmbientClient client, LampDeviceInfo lamp) => GiveUpAsync(client, light => Same(lamp, light));

    /// Before an effect of the laptop's keyboard is written.
    internal static Task GiveUpKeyboardAsync(AmbientClient client) => GiveUpAsync(client, light => light.Shared);

    static async Task GiveUpAsync(AmbientClient client, Func<AmbientDevice, bool> which)
    {
        if (await client.StateAsync().ConfigureAwait(false) is not { Own: true } state)
        {
            if (AmbientEngine.IsElsewhere()) throw new InvalidOperationException("The ambient lights of another Windows session of yours have the lights. End them there first.");
            if (AmbientEngine.IsActive()) throw new InvalidOperationException(AmbientClient.NotAnswering);
            return;
        }
        // an effect chosen for it here is not held all the time, but the engine writes when all lights go dark or come back
        foreach (var light in state.Devices.Where(d => which(d) && (d.Held || d.Effect != null || state.Follows(d.Id))))
        {
            if (state.Follows(light.Id)) await client.EnableLightAsync(light.Id, false).ConfigureAwait(false);
            await client.LetGoAsync(light.Id).ConfigureAwait(false);
            for (var clock = Stopwatch.StartNew(); await HoldsAsync(client, light.Id).ConfigureAwait(false); await Task.Delay(Look).ConfigureAwait(false))
                if (clock.Elapsed > Patience) throw new InvalidOperationException("The ambient lights have not let go of this light yet. Try again in a moment.");
        }
    }

    static async Task<bool> HoldsAsync(AmbientClient client, string id)
        => await client.StateAsync().ConfigureAwait(false) is { Own: true } state ? state.Device(id) is { Held: true } : AmbientEngine.IsActive();
}
