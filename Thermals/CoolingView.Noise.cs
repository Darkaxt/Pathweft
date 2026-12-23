// Adapted from THRM frontend/src/app/components/NoiseTest.tsx and lib/noise-test.ts (695dfb5), https://github.com/TIANLI0/THRM.
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

internal sealed partial class CoolingView
{
    private void OpenNoise()
    {
        var (dialog, panel) = TestPanel("Noise profile");
        TestText(panel, "Use a quiet room and put the microphone 20–30 cm from the cooler. Results are relative dB above the quietest speed, not an absolute sound level. No audio is stored.");
        var choice = new ComboBox { DisplayMemberPath = "Name", Margin = new(0, 0, 0, 8) };
        panel.Children.Add(choice);
        var meter = new ProgressBar { Height = 12, Minimum = -100, Maximum = 0, Value = -100, Margin = new(0, 0, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetName(meter, "Microphone A-weighted level");
        panel.Children.Add(meter);
        var setup = TestText(panel);
        var buttons = new WrapPanel(); panel.Children.Add(buttons);
        var preview = TestButton("Check microphone", buttons); var start = TestButton("Start sweep", buttons);
        var cancelButton = TestButton("Cancel sweep", buttons); var saveProfile = TestButton("Save profile", buttons);
        preview.IsEnabled = start.IsEnabled = cancelButton.IsEnabled = saveProfile.IsEnabled = false;
        var status = TestText(panel);
        var output = new StackPanel(); panel.Children.Add(output);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        Queue<double> levels = new();
        NoiseCapture capture = null;
        CancellationTokenSource running = null;
        bool changing = false, closeRequested = false;
        NoiseResult result = null;
        var owner = Guid.Empty;
        async Task StopCapture()
        {
            timer.Stop(); levels.Clear();
            meter.Value = -100; setup.Text = "";
            var current = capture; capture = null;
            if (current != null) await current.DisposeAsync();
        }
        async Task EnsureCapture(NoiseCapture.Endpoint endpoint, CancellationToken token)
        {
            if (capture != null) return;
            capture = new(endpoint.Id);
            await capture.Ready.WaitAsync(token);
        }
        void Buttons()
        {
            bool idle = !changing && running == null && !closeRequested;
            preview.IsEnabled = start.IsEnabled = idle && choice.SelectedItem is NoiseCapture.Endpoint;
            cancelButton.IsEnabled = running != null;
            choice.IsEnabled = idle;
            saveProfile.IsEnabled = idle && result != null;
        }
        void FinishChange()
        {
            changing = false;
            if (closeRequested && running == null && capture == null) dialog.Close();
            else Buttons();
        }
        dialog.Closing += async (_, e) =>
        {
            if (running == null && capture == null && !changing) return;
            e.Cancel = true; closeRequested = true;
            if (running != null) { running.Cancel(); return; }
            if (changing) return;
            changing = true;
            // Return from Closing before re-entering Close, including a synchronous capture disposal.
            await Dispatcher.Yield(DispatcherPriority.Background);
            try { await StopCapture(); }
            catch (Exception ex) when (TestError(ex)) { status.Text = ex.Message; }
            finally { FinishChange(); }
        };
        dialog.Loaded += async (_, _) =>
        {
            changing = true; Buttons();
            try
            {
                var endpoints = await Task.Run(NoiseCapture.Endpoints);
                choice.ItemsSource = endpoints;
                if (endpoints.Length > 0) choice.SelectedIndex = 0;
                else status.Text = "No active microphones found.";
            }
            catch (Exception ex) when (TestError(ex)) { status.Text = "Microphones could not be listed: " + ex.Message; }
            finally { FinishChange(); }
        };
        choice.SelectionChanged += async (_, _) =>
        {
            if (changing || running != null) return;
            changing = true; Buttons();
            try { await StopCapture(); }
            catch (Exception ex) when (TestError(ex)) { status.Text = ex.Message; }
            finally { FinishChange(); }
        };
        timer.Tick += async (_, _) =>
        {
            try
            {
                if (capture == null) return;
                double db = capture.ReadLevel();
                levels.Enqueue(db); if (levels.Count > 14) levels.Dequeue();
                meter.Value = Math.Clamp(db, -100, 0);
                bool valid = db > NoiseAnalysis.Floor;
                setup.Text = !valid ? "No microphone signal" : $"{db:F1} dBFS-A · " + (levels.Count == 14 && levels.Min() > NoiseAnalysis.Floor
                    ? levels.Max() - levels.Min() <= 4 ? "quiet" : "sound is fluctuating" : "checking room noise");
            }
            catch (Exception ex) when (TestError(ex))
            {
                status.Text = "Microphone signal lost: " + ex.Message;
                changing = true; Buttons();
                try { await StopCapture(); }
                catch (Exception stopped) when (TestError(stopped)) { }
                finally { FinishChange(); }
            }
        };
        preview.Click += async (_, _) =>
        {
            if (choice.SelectedItem is not NoiseCapture.Endpoint endpoint) return;
            changing = true; Buttons();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await EnsureCapture(endpoint, timeout.Token);
                if (closeRequested) await StopCapture();
                else { status.Text = ""; timer.Start(); }
            }
            catch (Exception ex) when (TestError(ex) || ex is OperationCanceledException)
            {
                status.Text = "Microphone could not be opened: " + ex.Message;
                try { await StopCapture(); } catch (Exception stopped) when (TestError(stopped)) { }
            }
            finally { FinishChange(); }
        };
        cancelButton.Click += (_, _) => running?.Cancel();
        start.Click += async (_, _) =>
        {
            if (choice.SelectedItem is not NoiseCapture.Endpoint endpoint) return;
            using var cancel = new CancellationTokenSource(); running = cancel;
            owner = Guid.NewGuid(); result = null; output.Children.Clear(); Buttons();
            timer.Stop(); levels.Clear(); setup.Text = "";
            try
            {
                result = await SweepNoise(owner, cancel.Token, OpenSelected, StopCapture, status);
                if (result != null) AddNoiseResult(output, result);
            }
            finally { running = null; FinishChange(); }
            async Task<NoiseCapture> OpenSelected(CancellationToken token) { await EnsureCapture(endpoint, token); return capture; }
        };
        saveProfile.Click += async (_, _) =>
        {
            if (result == null) return;
            changing = true; Buttons();
            try { if (await SaveNoiseProfile(owner, result, status)) result = null; }
            finally { FinishChange(); }
        };
        dialog.ShowDialog();
    }

    private static async Task<NoiseResult> SweepNoise(Guid owner, CancellationToken cancel,
        Func<CancellationToken, Task<NoiseCapture>> open, Func<Task> close, TextBlock status)
    {
        bool requested = false, completed = false, restored = false;
        string problem = null;
        List<NoiseSample> samples = [];
        try
        {
            var capture = await open(cancel);
            requested = true;
            JsonElement begun;
            try { begun = await CoolerClient.NoiseLeaseAsync("begin", owner, cancel); }
            catch (InvalidOperationException ex) when (ex.InnerException == null && !cancel.IsCancellationRequested)
            { requested = false; throw; }
            NoiseRunning(begun);
            for (int target = 1000; target <= 4000; target += 250)
            {
                status.Text = $"Step {(target - 1000) / 250 + 1}/13: waiting for {target:N0} RPM";
                NoiseRunning(await CoolerClient.NoiseLeaseAsync("set_rpm", owner, cancel, target));
                int actual = await WaitNoiseSpeed(owner, target, cancel);
                await Task.Delay(1500, cancel);
                status.Text = $"Measuring at {actual:N0} RPM";
                var sample = await ReadNoiseWindow(capture, cancel);
                if (sample.Range > 6) sample = NoiseAnalysis.Choose(sample, await ReadNoiseWindow(capture, cancel));
                samples.Add(new(target, actual, sample.Db));
            }
            completed = true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (TestError(ex)) { problem = ex.Message; }
        finally
        {
            try { await close(); }
            catch (Exception ex) when (TestError(ex)) { problem ??= ex.Message; }
            if (requested)
            {
                try
                {
                    var ended = await CoolerClient.NoiseLeaseAsync("end", owner, CancellationToken.None);
                    string restore = HardwareClient.Text(ended, "restore_error");
                    restored = restore == null && HardwareClient.Text(ended, "outcome") == "ended";
                    problem = restore ?? problem ?? HardwareClient.Text(ended, "test_error");
                }
                catch (Exception ex) when (TestError(ex)) { problem = "Fan restoration could not be confirmed: " + ex.Message; }
            }
        }
        var result = completed && restored && problem == null ? NoiseAnalysis.Analyze(samples) : null;
        status.Text = problem ?? (result != null ? "Sweep complete; fan settings restored."
            : completed ? "No valid noise profile from this capture."
            : restored ? "Cancelled; fan settings restored." : "Sweep stopped.");
        return result;
    }

    private static async Task<bool> SaveNoiseProfile(Guid owner, NoiseResult result, TextBlock status)
    {
        try
        {
            await CoolerClient.NoiseLeaseAsync("save", owner, CancellationToken.None, points: result.Profile);
            status.Text = "Noise profile saved.";
            return true;
        }
        catch (Exception ex) when (TestError(ex)) { status.Text = ex.Message; return false; }
    }

    private static void NoiseRunning(JsonElement response)
    {
        if (HardwareClient.Text(response, "outcome") != "running")
            throw new InvalidOperationException(HardwareClient.Text(response, "restore_error")
                ?? HardwareClient.Text(response, "test_error") ?? "The noise sweep no longer owns the cooler.");
    }

    private static async Task<int> WaitNoiseSpeed(Guid owner, int target, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        int last = 0, hits = 0, stalls = 0;
        while (clock.ElapsedMilliseconds < 20000)
        {
            await Task.Delay((int)Math.Clamp(20000 - clock.ElapsedMilliseconds, 1, 500), cancel);
            var state = await CoolerClient.NoiseLeaseAsync("poll", owner, cancel);
            NoiseRunning(state);
            int rpm = (int)(HardwareClient.Number(state, "rpm") ?? 0);
            if (rpm <= 0) { hits = stalls = 0; continue; }
            hits = Math.Abs(rpm - target) <= Math.Max(120, target * .06) ? hits + 1 : 0;
            stalls = last > 0 && Math.Abs(rpm - last) < 30 ? stalls + 1 : 0;
            last = rpm;
            if (hits >= 2 || stalls >= 4) break;
        }
        if (last == 0) throw new InvalidOperationException("The cooler did not report a fan speed.");
        return last;
    }

    private static async Task<(double Db, double Range)> ReadNoiseWindow(NoiseCapture capture, CancellationToken cancel)
    {
        var frames = new double[30];
        for (int i = 0; i < frames.Length; i++)
        {
            await Task.Delay(100, cancel);
            frames[i] = capture.ReadLevel();
        }
        return NoiseAnalysis.Summarize(frames);
    }

    private static void AddNoiseResult(Panel output, NoiseResult result)
    {
        TestText(output, $"Rise: {result.Rise:F1} dB" + (result.Knee is int knee ? $" · Knee: {knee:N0} RPM" : "")
            + (result.Resonance is int peak ? $" · Resonance: {peak:N0} RPM (+{result.Prominence:F1} dB)" : ""));
        if (result.LowConfidence) TestText(output, "Low confidence: the noise rose less than 3 dB.");
        AddTestChart(output, "Relative noise above the quietest speed", result.Profile.Select(s => (s.Rpm, s.Db)).ToArray(), "dB");
        var table = new ListView { ItemsSource = result.Profile, MaxHeight = 250 };
        table.View = new GridView { Columns =
        {
            new GridViewColumn { Header = "RPM", DisplayMemberBinding = new Binding("Rpm") },
            new GridViewColumn { Header = "Relative dB", DisplayMemberBinding = new Binding("Db") },
        } };
        output.Children.Add(table);
    }

}
