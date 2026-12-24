#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileExplorer;

// NET-96: off-screen verification for the mini network viewer (placement, opacity, singleton, light/dark rendering).
internal static class NetworkMiniVerification
{
    internal static Task RunAsync(string pictures, Action<bool, string> check)
    {
        var size = new Size(260, 110);
        var primary = new Rect(0, 0, 1920, 1040);
        var leftMonitor = new Rect(-1920, 0, 1920, 1040);
        Rect[] screens = [leftMonitor, primary];

        var remembered = NetworkMiniWindow.Place(400, 300, size, screens, primary);
        check(remembered == new Point(400, 300), "Place keeps a remembered on-screen position");

        var expectedDefault = new Point(primary.Right - size.Width - 16, primary.Bottom - size.Height - 16);
        var offScreen = NetworkMiniWindow.Place(5000, 5000, size, screens, primary);
        check(offScreen == expectedDefault, "Place falls back to primary bottom-right when saved position is off-screen");

        var halfVisible = NetworkMiniWindow.Place(1920 - 80, 1040 - 50, size, screens, primary);
        check(halfVisible == new Point(1840, 990), "Place keeps a half off-screen position when at least 60x40 DIP is visible");

        var barelyVisible = NetworkMiniWindow.Place(1920 - 40, 1040 - 30, size, screens, primary);
        check(barelyVisible == expectedDefault, "Place falls back when less than 60x40 DIP is visible");

        var negative = NetworkMiniWindow.Place(-600, 200, size, screens, primary);
        check(negative == new Point(-600, 200), "Place keeps valid negative coordinates on a secondary left monitor");

        var noSaved = NetworkMiniWindow.Place(null, null, size, screens, primary);
        check(noSaved == expectedDefault, "Place uses primary bottom-right with 16 DIP margin when no position is saved");

        check(NetworkMiniWindow.ClampOpacity(0.1) == 0.3
            && NetworkMiniWindow.ClampOpacity(1.5) == 1.0
            && NetworkMiniWindow.ClampOpacity(double.NaN) == 0.9
            && NetworkMiniWindow.ClampOpacity(0.75) == 0.75,
            "Opacity is clamped to [0.3, 1.0] and non-finite values fall back to 0.9");

        NetworkMiniWindow.ResetForVerification();
        var first = NetworkMiniWindow.RegisterForVerification();
        var second = NetworkMiniWindow.RegisterForVerification();
        check(ReferenceEquals(first, second) && ReferenceEquals(NetworkMiniWindow.Current, first),
            "Only one NetworkMiniWindow instance is registered at a time");
        check(!first.ShowActivated && !first.ShowInTaskbar && first.Topmost,
            "Mini window is topmost, hidden from taskbar, and never activates");
        NetworkMiniWindow.ResetForVerification();

        var saved = (Settings.NativeTheme, Settings.NativeMode, Settings.TextScale);
        try
        {
            if (!string.IsNullOrWhiteSpace(pictures)) Directory.CreateDirectory(pictures);
            Settings.TextScale = 1;
            foreach (string mode in new[] { "dark", "light" })
            {
                Settings.NativeTheme = true;
                Settings.NativeMode = mode;
                Appearance.Apply();

                var mini = new NetworkMiniWindow();
                var now = DateTimeOffset.UtcNow;
                var samples = new (DateTimeOffset Time, double In, double Out)[20];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = (now.AddSeconds(-(samples.Length - i) * 2), 120_000 + i * 25_000, 35_000 + (i % 5) * 10_000);
                mini.Update(samples, 540_000, 72_000);

                var root = mini.ContentForVerification;
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();

                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);

                bool savedPng = true;
                if (!string.IsNullOrWhiteSpace(pictures))
                {
                    string file = Path.Combine(pictures, $"network-mini-{mode}.png");
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(file);
                    encoder.Save(stream);
                    savedPng = new FileInfo(file).Length > 0;
                }
                check(savedPng && mini.GraphForVerification.Points.Length == samples.Length && mini.RatesTextForVerification.Contains("/s"),
                    $"Mini window content renders off-screen in {mode} theme without showing a window");
            }
        }
        finally
        {
            (Settings.NativeTheme, Settings.NativeMode, Settings.TextScale) = saved;
            Appearance.Apply();
        }

        return Task.CompletedTask;
    }
}
#endif
