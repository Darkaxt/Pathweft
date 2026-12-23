#if DEBUG
using System.IO;

namespace FileExplorer;

// PC-01 to PC-09 (docs/OTHER-PCS.md).
public partial class MainWindow
{
    async Task CheckFilesPcsAsync(string root, Action<bool, string> check)
    {
        await Task.CompletedTask;
    }
}
#endif
