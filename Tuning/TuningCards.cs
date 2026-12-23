using System.Windows.Controls;

namespace FileExplorer.Tuning;

/// TUNE-01, TUNE-04: what Performance shows under the charts of the processor and of the graphics card.
internal sealed class TuningCards : StackPanel
{
    readonly PowerPlanCard plans = new();
    readonly GraphicsTuneView graphics = new();

    internal TuningCards()
    {
        Children.Add(plans);
        Children.Add(graphics);
    }

    internal void Show(bool processor, bool graphicsCard)
    {
        plans.SetActive(processor);
        graphics.SetActive(graphicsCard);
    }
}
