// AMB-22 (docs/AMBILIGHT.md): one writer per light. A light is driven either by the light engine or by Pathweft's own effects in the
// hardware service, and the side that has it lets go before the other one begins. The laptop's keyboard needs nothing here when the
// engine takes it: its effects are in the keyboard, and the engine waits until the service has stopped sending it the screen.
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal static class AmbientOwner
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

#if DEBUG
    /// The checks' lamps in place of the hardware service's; switching one off is told to the second.
    internal static Func<LampDeviceInfo[]> LampsForVerification;
    internal static Func<string, LampsAnswer> OffForVerification;
#endif

    internal static bool Same(LampDeviceInfo lamp, AmbientDevice light) => light.Vendor != 0 && lamp.Vendor == light.Vendor && lamp.Kind == light.Kind;

    /// The Dynamic Lighting devices Pathweft sets now. No hardware service: nothing is set.
    internal static async Task<LampDeviceInfo[]> LampsOnAsync()
    {
#if DEBUG
        if (LampsForVerification != null) return [.. LampsForVerification().Where(d => d.On)];
#endif
        if (Settings.Profile != null) return [];
        try
        {
            using var cancel = new CancellationTokenSource(Patience);
            return await LampsClient.StatusAsync(cancel.Token).ConfigureAwait(false) is { } lamps ? [.. lamps.Devices.Where(d => d.On)] : [];
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { return []; }
    }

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
        foreach (var lamp in (await LampsOnAsync().ConfigureAwait(false)).Where(which))
        {
            var answer = await OffAsync(lamp.Id).ConfigureAwait(false);
            if (!answer.Ok) throw new InvalidOperationException($"Pathweft's own effect on {lamp.Name} did not let go of it. " + answer.Message);
            taken = true;
        }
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
        if (await client.StateAsync().ConfigureAwait(false) is not { Own: true } state) return;
        foreach (var light in state.Devices.Where(d => which(d) && state.Follows(d.Id)))
            await client.EnableLightAsync(light.Id, false).ConfigureAwait(false);
    }
}
