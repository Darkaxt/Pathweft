using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Automations;

namespace FileExplorer.Thermals;

// AUTO-07 (docs/AUTOMATION.md): the automations run by hand that ask for it, as tiles.
internal sealed partial class QuickControlsController
{
    private void AddAutomationTiles(List<QuickControlTile> all)
    {
        foreach (var item in AutomationText.ForMenus())
            all.Add(new("automation." + item.Id, "\uE768", item.Name, "", Available: true, Active: false, Unavailable: false, UnavailableReason: null, async ct =>
            {
                try
                {
                    var run = await AutomationRunner.RunByHandAsync(item.Id, AutomationSteps.Of, AutomationHost.Notice, CancellationToken.None); // not the panel's: closing it does not end the run
                    LastError = run.Failed.Length > 0 ? string.Join(" ", run.Failed) : null;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { LastError = ex.Message; }
            }));
    }
}
