// AMB-22 (docs/AMBILIGHT.md): one writer per light. A light is driven either by the light engine or by Pathweft's own effects in the
// hardware service, and the side that has it lets go before the other one begins. The laptop's keyboard needs nothing here when the
// engine takes it: its effects are in the keyboard, and the engine waits until the service has stopped sending it the screen.
using System.Diagnostics;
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
#endif

    internal static bool Same(LampDeviceInfo lamp, AmbientDevice light) => light.Vendor != 0 && lamp.Vendor == light.Vendor && lamp.Kind == light.Kind;

    /// The Dynamic Lighting devices Pathweft sets now, for showing them. Not known: none.
    internal static async Task<LampDeviceInfo[]> LampsOnAsync()
    {
        try { return [.. (await LampsAsync().ConfigureAwait(false)).Where(d => d.On)]; }
        catch (InvalidOperationException) { return []; }
    }

    /// Those Pathweft sets, or still writes to. None only when that is certain; otherwise it is thrown in words.
    static async Task<LampDeviceInfo[]> LampsAsync()
    {
#if DEBUG
        if (LampsForVerification != null) return [.. LampsForVerification().Where(d => d.On || d.Held)];
#endif
        if (Settings.Profile != null) return [];
        try
        {
            using var cancel = new CancellationTokenSource(Patience);
            if (await LampsClient.StatusAsync(cancel.Token).ConfigureAwait(false) is { } lamps) return [.. lamps.Devices.Where(d => d.On || d.Held)];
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
        return TakeAsync(lamp => lights.Any(l => Same(lamp, l)), lights.Length > 0);
    }

    internal static async Task TakeAsync(Func<LampDeviceInfo, bool> which, bool any = true)
    {
        if (!any) return;
        bool taken = false;
        foreach (var lamp in (await LampsAsync().ConfigureAwait(false)).Where(which))
        {
            if (!lamp.On) continue;
            var answer = await OffAsync(lamp.Id).ConfigureAwait(false);
            if (!answer.Ok) throw new InvalidOperationException($"Pathweft's own effect on {lamp.Name} did not let go of it. " + answer.Message);
            taken = true;
        }
        // switched off is not yet let go of: a write may be under way
        for (var clock = Stopwatch.StartNew(); (await LampsAsync().ConfigureAwait(false)).FirstOrDefault(d => d.Held && which(d)) is { } held; await Task.Delay(Look).ConfigureAwait(false))
            if (clock.Elapsed > Patience) throw new InvalidOperationException($"Pathweft's own effect on {held.Name} has not let go of it yet. Try again in a moment.");
        if (taken) await NoteAsync().ConfigureAwait(false);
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
            if (AmbientEngine.IsActive()) throw new InvalidOperationException(AmbientClient.NotAnswering);
            return;
        }
        foreach (var light in state.Devices.Where(d => which(d) && (d.Held || state.Follows(d.Id))))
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
