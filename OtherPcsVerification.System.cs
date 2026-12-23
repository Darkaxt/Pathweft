#if DEBUG
using System.IO;

namespace FileExplorer;

// PC-23 to PC-29 (docs/OTHER-PCS.md).
public partial class MainWindow
{
    async Task CheckSystemPcsAsync(string root, Action<bool, string> check)
    {
        await Task.CompletedTask;
    }
}
#endif
