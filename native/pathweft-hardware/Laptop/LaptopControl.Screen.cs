// LN-14 (docs/LENOVO.md): the per-key keyboard shows the screen's colours. ScreenColours calls these on pipe threads.
namespace Pathweft.Hardware.Laptop;

internal sealed partial class LaptopControl : IScreenLights
{
    public (int Columns, int Rows)? ScreenWanted => null;
    public void ScreenFrame(int columns, int rows, byte[] colours) { }
    public void ScreenEnded() { }
}
