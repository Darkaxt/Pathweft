#if DEBUG
using System.IO;

namespace FileExplorer;

// PC-10 to PC-22 (docs/OTHER-PCS.md).
public partial class MainWindow
{
    async Task CheckDevicesPcsAsync(string root, Action<bool, string> check)
    {
        await Task.CompletedTask;
    }
}
#endif
