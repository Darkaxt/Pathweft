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
            _ => body.Heads,
        };

        /// The page and the tab that is shown have read what is there now.
        internal async Task ReadyAsync()
        {
            await RefreshAsync();
            if (tab == AmbientTab.Lights && screenCard.IsVisible) await screenFeed.ReadyAsync();
            if (tab == AmbientTab.Map) await MapTab.ReadyAsync();
            if (tab == AmbientTab.Devices) await DevicesTab.ReadyAsync();
        }
    }

    internal sealed partial class AmbientMapTab
    {
        internal AmbientMapCanvas Canvas => canvas;
        internal bool HasPicture => canvas.HasPicture;
        internal FrameworkElement[] Columns => [listSide, canvas, side];

        internal Task ReadyAsync() => feed.ReadyAsync();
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
            var dialogs = new List<(string Part, Window Dialog)>();
            AmbientLightDialog Open(int tab) => new(null, new LightWork(this, client(), card), tab);
            dialogs.Add(("Device", Open(AmbientLightDialog.DeviceTab)));
            // the tab opens the light for its effects, so it is built only for one that is known to be there and to have some
            var device = state?.Device(id);
            bool open = device == null || device is { Online: true, Effects: true } && (device.Network == null || state.Follows(id));
            if (open && NoEffects(card) == null)
            {
                var effect = Open(AmbientLightDialog.EffectTab);
                if (await effect.ReadyAsync() || effect.Refusal != null) dialogs.Add(("Effect", effect));
                else effect.Close();
            }
            var old = Known(card);
            if (old?.Zones.Length > 0 || card.Mapped && Groups(id).Length > 0) dialogs.Add(("Zones", Open(AmbientLightDialog.ZonesTab)));
            if (old != null && AmbientLightDialog.Sets(old)) dialogs.Add(("Driver", Open(AmbientLightDialog.DriverTab)));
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
