// AMB-61 (docs/AMBILIGHT-PARITY.md, "Export"): what the picture run needs of the pages.
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient
{
    internal sealed partial class AmbientPage
    {
        internal AmbientMapTab Map => MapTab;
        internal AmbientDevicesTab Devices => DevicesTab;
        internal AmbientSundial Dial => DayTab.Dial;
        internal string Title => title.Text;
        internal bool SaveShown => bar.IsVisible;
        internal bool PressSave() => bar.Press();
        /// Why the draft was not saved.
        internal string Refused => bar.Refused;

        /// The parts that stand side by side on the tab that is shown.
        internal FrameworkElement[] Columns => tab switch
        {
            AmbientTab.Map => MapTab.Columns,
            AmbientTab.Day => DayTab.Columns,
            AmbientTab.Devices => DevicesTab.Columns,
            _ => [.. body.Children.OfType<FrameworkElement>()],
        };

        /// The page and the tab that is shown have read what is there now.
        internal async Task ReadyAsync()
        {
            await RefreshAsync();
            if (tab == AmbientTab.Map) await MapTab.ReadyAsync();
            if (tab == AmbientTab.Devices) await DevicesTab.ReadyAsync();
        }
    }

    internal sealed partial class AmbientMapTab
    {
        internal AmbientMapCanvas Canvas => canvas;
        internal bool HasPicture => canvas.HasPicture;
        internal FrameworkElement[] Columns => [canvas, side];

        internal async Task ReadyAsync()
        {
            while (reading) await Task.Delay(20); // it may have asked before
            await ReadAsync();
        }
    }

    internal sealed partial class AmbientDevicesTab
    {
        internal FrameworkElement[] Columns => [.. here.Children.OfType<FrameworkElement>().Take(MostCards)];
        /// The lights outside the light map.
        internal string[] OutsideMap => [.. (Old?.Others ?? []).Select(l => l.Id)];

        internal async Task ReadyAsync()
        {
            while (looking) await Task.Delay(20);
            await LookAsync();
        }

        /// Every dialog of a light, with each part it can be opened for. They are not shown yet.
        internal async Task<(string Part, Window Dialog)[]> DialogsAsync(string id)
        {
            if ((cards.GetValueOrDefault(id) ?? cards.GetValueOrDefault(Beside + id)) is not { } card) return [];
            var program = client();
            var device = state.Device(id);
            var old = Old is { } all ? (card.Mapped ? all.Lights : all.Others).FirstOrDefault(l => l.Id == id) : null;
            var groups = card.Mapped ? Groups(id) : [];
            int leds = card.Mapped ? Leds(id) : old?.LedNames.Length ?? 0;
            var facts = FactsOf(card, device?.Info ?? old?.Info, old, groups, leds, card.State.Text);
            LightEffectPart[] parts = state is { Own: true } ? device is { Online: true, Effects: true } ? await OwnPartsAsync(program, card) : []
                : old != null && HasEffects(old) ? (await OldPartsAsync(program, card)).Parts : [];
            var dialogs = new List<(string Part, Window Dialog)>
            {
                ("Device", new AmbientLightDialog(null, card.Name.Text, facts, parts, 0, null, program, old, groups, card.Mapped, initialTab: 0, totalLeds: leds)),
            };
            if (parts.Length > 0) dialogs.Add(("Effect", new AmbientLightDialog(null, card.Name.Text, facts, parts, 0, null, program, old, groups, card.Mapped, initialTab: 1, totalLeds: leds)));
            if (old?.Zones.Length > 0 || groups.Length > 0) dialogs.Add(("Zones", new AmbientLightDialog(null, card.Name.Text, facts, parts, 0, null, program, old, groups, card.Mapped, initialTab: 2, totalLeds: leds)));
            if (old != null && AmbientDriverWindow.Has(old)) dialogs.Add(("Driver", new AmbientLightDialog(null, card.Name.Text, facts, parts, 0, null, program, old, groups, card.Mapped, initialTab: 3, totalLeds: leds)));
            return [.. dialogs];
        }
    }
}

namespace FileExplorer.Thermals
{
    internal sealed partial class QuickControlsWindow
    {
        internal void ShowTilesForPictures() { activeChevronTileId = null; editMode = direct = false; Render(); }

        /// The levels of the lights. False: there are none.
        internal bool ShowLightsForPictures()
        {
            if (controller.Current?.Ambient == null) return false;
            activeChevronTileId = "ambient.lights";
            Render();
            return true;
        }
    }

    internal sealed partial class ThermalsHost
    {
        /// The helper's menu, without a helper.
        internal static System.Windows.Forms.ContextMenuStrip MenuForPictures()
        {
            var host = new ThermalsHost();
            host.BuildMenu();
            return host.menu;
        }
    }
}

namespace FileExplorer
{
    public partial class SettingsWindow
    {
        /// The rows of the lights in Settings.
        internal FrameworkElement LightsRows => AmbientHost.Content as FrameworkElement;
    }
}
