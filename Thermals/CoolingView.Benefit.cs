// Adapted from THRM frontend/src/app/components/CoolingBenefit.tsx (695dfb5), https://github.com/TIANLI0/THRM.
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer.Thermals;

internal sealed partial class CoolingView
{
    private void AddCoolingTests(Panel host)
    {
        var benefit = TestButton("Cooling benefit", host);
        var noise = TestButton("Noise profile", host);
        benefit.Click += (_, _) => OpenBenefit();
        noise.Click += (_, _) => OpenNoise();
    }

    private static Button TestButton(string name, Panel host)
    {
        var button = new Button { Content = name, Margin = new(0, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        host.Children.Add(button);
        return button;
    }

    private (Window Dialog, StackPanel Body) TestPanel(string name)
    {
        var panel = new StackPanel { Margin = new(16) };
        var dialog = new Window
        {
            Title = name, Width = 690, Height = 680, MinWidth = 460, MinHeight = 330,
            Owner = Window.GetWindow(this), ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        return (dialog, panel);
    }

    private static TextBlock TestText(Panel panel, string text = "")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
        panel.Children.Add(block);
        return block;
    }

    private void OpenBenefit()
    {
        var (dialog, panel) = TestPanel("Cooling benefit");
        TestText(panel, "Start a steady workload yourself and keep it running unchanged. The test needs at least 20 W of CPU plus GPU power.");
        var workload = new TextBox { MaxLength = 120, Margin = new(0, 0, 0, 8) }.Styled();
        TestText(panel, "Workload label (optional)"); panel.Children.Add(workload);
        var buttons = new WrapPanel(); panel.Children.Add(buttons);
        var start = TestButton("Start test", buttons); var abort = TestButton("Cancel test", buttons);
        var clear = TestButton("Clear report", buttons); var export = TestButton("Export text", buttons);
        var status = TestText(panel);
        var reportPanel = new StackPanel(); panel.Children.Add(reportPanel);
        CoolerClient.CoolingReport shown = null;
        CancellationTokenSource active = null;
        bool closed = false, closeRequested = false;
        var lifetime = new CancellationTokenSource();
        abort.IsEnabled = clear.IsEnabled = export.IsEnabled = start.IsEnabled = false;
        dialog.Closing += (_, e) =>
        {
            if (active == null) return;
            e.Cancel = true; closeRequested = true; active.Cancel();
        };
        dialog.Closed += (_, _) => { closed = true; lifetime.Cancel(); };

        void Display(JsonElement response)
        {
            var next = CoolerClient.BenefitReport(response);
            if (next?.Created != shown?.Created)
            {
                shown = next; reportPanel.Children.Clear();
                if (shown != null) AddBenefitReport(reportPanel, shown);
            }
            clear.IsEnabled = export.IsEnabled = active == null && shown != null;
            if (HardwareClient.Text(response, "restore_error") is { } restore) status.Text = restore;
            else if (HardwareClient.Text(response, "test_error") is { } error) status.Text = error;
            else if (HardwareClient.Text(response, "phase") is { } phase)
            {
                double seconds = (HardwareClient.Number(response, "elapsed_ms") ?? 0) / 1000;
                status.Text = $"Step {HardwareClient.Number(response, "step"):0}/6: {phase}, {HardwareClient.Number(response, "target_rpm"):N0} RPM · {seconds:F0} s";
            }
            else status.Text = HardwareClient.Text(response, "outcome") switch
            {
                "completed" => "Test completed; fan settings restored.",
                "cancelled" => "Cancelled; fan settings restored.",
                _ => "",
            };
        }

        async Task Read(string action)
        {
            start.IsEnabled = clear.IsEnabled = export.IsEnabled = false;
            try { Display(await CoolerClient.BenefitAsync(action, null, lifetime.Token)); }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception ex) when (TestError(ex)) { if (!closed) status.Text = ex.Message; }
            finally { if (!closed) start.IsEnabled = true; }
        }
        dialog.Loaded += async (_, _) => await Read("get");
        clear.Click += async (_, _) => await Read("clear");
        abort.Click += (_, _) => active?.Cancel();
        export.Click += async (_, _) =>
        {
            var file = new Microsoft.Win32.SaveFileDialog { Filter = "Text report (*.txt)|*.txt", FileName = "cooling-benefit.txt" };
            if (file.ShowDialog(dialog) != true) return;
            try
            {
                var result = await CoolerClient.BenefitAsync("export_text", null, lifetime.Token);
                await File.WriteAllTextAsync(file.FileName, HardwareClient.Text(result, "text") ?? "", lifetime.Token);
            }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception ex) when (TestError(ex)) { status.Text = ex.Message; }
        };
        start.Click += async (_, _) =>
        {
            using var cancel = new CancellationTokenSource();
            active = cancel;
            start.IsEnabled = clear.IsEnabled = export.IsEnabled = workload.IsEnabled = false;
            abort.IsEnabled = true;
            var owner = Guid.NewGuid();
            bool outcomeKnown = false;
            try
            {
                var next = await CoolerClient.BenefitAsync("start", owner, cancel.Token, workload.Text);
                Display(next);
                while (HardwareClient.Text(next, "phase") != null)
                {
                    await Task.Delay(750, cancel.Token);
                    next = await CoolerClient.BenefitAsync("get", owner, cancel.Token);
                    Display(next);
                }
                outcomeKnown = true;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex) when (TestError(ex))
            {
                status.Text = ex.Message;
                // A direct refusal means start was not accepted; a transport failure can leave the outcome unknown.
                outcomeKnown = ex is InvalidOperationException { InnerException: null } && !cancel.IsCancellationRequested;
            }
            finally
            {
                if (!outcomeKnown)
                {
                    try { Display(await CoolerClient.BenefitAsync("abort", owner, CancellationToken.None)); }
                    catch (Exception ex) when (TestError(ex)) { status.Text = "Fan restoration could not be confirmed: " + ex.Message; }
                }
                active = null;
                abort.IsEnabled = false;
                start.IsEnabled = workload.IsEnabled = true;
                clear.IsEnabled = export.IsEnabled = shown != null;
                if (closeRequested) dialog.Close();
            }
        };
        dialog.ShowDialog();
    }

    private static bool TestError(Exception ex) => ex is InvalidOperationException or IOException or UnauthorizedAccessException
        or System.Runtime.InteropServices.COMException or JsonException;

    private static void AddBenefitReport(Panel panel, CoolerClient.CoolingReport report)
    {
        var a = report.Analysis;
        TestText(panel, $"{a.Regime} · {report.Created.ToLocalTime():g}");
        if (a.BaselineRpm != 0)
        {
            TestText(panel, $"{a.BaselineRpm:N0} to {a.TopRpm:N0} RPM: {a.TempDelta:+0.0;-0.0;0.0} °C, {a.PowerDelta:+0.0;-0.0;0.0} W, {a.FanDelta:+0;-0;0} RPM internal fan");
            TestText(panel, $"Per 1,000 RPM: {a.TempPer1000:+0.0;-0.0;0.0} °C, {a.PowerPer1000:+0.0;-0.0;0.0} W, {a.FanPer1000:+0.0;-0.0;0.0} RPM internal fan");
            TestText(panel, $"Diminishing returns: {a.KneeRpm:N0} RPM" + (a.WorthwhileRpm is int best ? $" · Best benefit per dB: {best:N0} RPM" : ""));
        }
        foreach (var warning in a.Warnings ?? []) TestText(panel, "Warning: " + warning);
        var steps = report.Steps.OrderBy(s => s.TargetRpm).ToArray();
        if (steps.Length > 0)
        {
            AddTestChart(panel, "Hottest temperature (°C)", steps.Select(s => (s.TargetRpm, s.Temperature)).ToArray(), "°C");
            AddTestChart(panel, "Total power (W)", steps.Select(s => (s.TargetRpm, s.Power)).ToArray(), "W");
            var table = new ListView { ItemsSource = steps, MaxHeight = 180, Margin = new(0, 0, 0, 8) };
            table.View = new GridView { Columns =
            {
                new GridViewColumn { Header = "Target RPM", DisplayMemberBinding = new Binding("TargetRpm") },
                new GridViewColumn { Header = "Actual RPM", DisplayMemberBinding = new Binding("ActualRpm") },
                new GridViewColumn { Header = "Hottest (°C)", DisplayMemberBinding = new Binding("Temperature") },
                new GridViewColumn { Header = "Total (W)", DisplayMemberBinding = new Binding("Power") },
            } };
            panel.Children.Add(table);
        }
        var sensors = a.SensorDeltas ?? [];
        foreach (var sensor in sensors.Take(2)) TestText(panel, $"{sensor.Name}: {sensor.Delta:+0.0;-0.0;0.0} °C");
        if (sensors.Length > 2)
        {
            var more = new Expander { Header = "More sensors" }; panel.Children.Add(more);
            var rows = new StackPanel(); more.Content = rows;
            foreach (var sensor in sensors.Skip(2).Take(4)) TestText(rows, $"{sensor.Name}: {sensor.Delta:+0.0;-0.0;0.0} °C");
        }
    }

    private static void AddTestChart(Panel panel, string title, (int Rpm, double Value)[] points, string unit)
    {
        TestText(panel, title);
        panel.Children.Add(new TestSpeedPlot(points, unit) { Height = 105, Margin = new(0, 0, 0, 8) });
    }

    // Reuse the Thermals/Network drawing primitives; the x-axis here is speed, not a time series.
    private sealed class TestSpeedPlot((int Rpm, double Value)[] points, string unit) : FrameworkElement
    {
        private int hover = -1;

        protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            double width = ActualWidth - 60;
            if (width <= 0 || points.Length == 0) return;
            double rpm = points[0].Rpm + Math.Clamp((e.GetPosition(this).X - 46) / width, 0, 1) * (points[^1].Rpm - points[0].Rpm);
            hover = Enumerable.Range(0, points.Length).MinBy(i => Math.Abs(points[i].Rpm - rpm));
            InvalidateVisual();
        }

        protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
        { base.OnMouseLeave(e); hover = -1; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            double width = ActualWidth - 60, height = ActualHeight - 22;
            if (width <= 0 || height <= 0 || points.Length == 0) return;
            var ink = TryFindResource("Palette.E8EEF6") as Brush ?? Brushes.White;
            var muted = TryFindResource("Muted") as Brush ?? Brushes.Gray;
            var accent = TryFindResource("Accent") as Brush ?? Brushes.SteelBlue;
            var guideline = new Pen(NetworkChart.Tint(muted, 0x40), 1);
            double low = Math.Floor(points.Min(p => p.Value)), high = Math.Max(low + 1, Math.Ceiling(points.Max(p => p.Value)));
            int first = points[0].Rpm, last = points[^1].Rpm;
            double X(int rpm) => 46 + width * (rpm - first) / Math.Max(1, last - first);
            double Y(double value) => height - (height - 13) * (value - low) / (high - low);
            dc.DrawLine(guideline, new(46, Y(low)), new(46 + width, Y(low)));
            dc.DrawLine(guideline, new(46, Y(high)), new(46 + width, Y(high)));
            NetworkChart.DrawText(this, dc, $"{high:0.#} {unit}", new(0, 0), muted);
            NetworkChart.DrawText(this, dc, $"{low:0.#} {unit}", new(0, height - 11), muted);
            NetworkChart.DrawText(this, dc, $"{first:N0} RPM", new(46, height + 4), ink);
            if (last != first) NetworkChart.DrawText(this, dc, $"{last:N0} RPM", new(36 + width - 49, height + 4), ink);
            Point? previous = null;
            var pen = new Pen(accent, 2);
            foreach (var p in points)
            {
                Point here = new(X(p.Rpm), Y(p.Value));
                if (previous is Point from) dc.DrawLine(pen, from, here);
                dc.DrawEllipse(accent, null, here, 4, 4);
                previous = here;
            }
            if (hover >= 0)
            {
                var p = points[hover];
                double x = X(p.Rpm);
                dc.DrawLine(guideline, new(x, 16), new(x, height));
                NetworkChart.DrawText(this, dc, $"{p.Rpm:N0} RPM · {p.Value:0.0} {unit}", new(70, 0), ink);
            }
        }
    }
}
