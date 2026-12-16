using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hil.Core;
using Hil.Desktop;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Output JSON path is required.");
        string dir = Path.Combine(Path.GetTempPath(), "hil-pacing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("GLOBALSCALAR_UI_LAYOUT_PATH", Path.Combine(dir, "layout.json"));
        Environment.SetEnvironmentVariable("GLOBALSCALAR_RECORDINGS_DIRECTORY", Path.Combine(dir, "recordings"));
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow { Width = 1600, Height = 1000, ShowActivated = false };
        window.Show();
        var vm = (WorkbenchViewModel)window.DataContext;
        ((TabControl)window.FindName("Workspaces")).SelectedIndex = 2;
        if (!vm.BuildAndLoadApplication(vm.Project.Configuration).Success) throw new InvalidOperationException("Application did not build.");
        var sequence = new TestSequence { Name = "Same-runner pacing review", Blocks =
        {
            new TestBlock { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" },
            new TestBlock { Kind = BlockKind.Wait, Time = 60 },
            new TestBlock { Kind = BlockKind.Check, Variable = "Simulation/Time", Operator = "==", Value = 60 }
        }};
        SequenceResult? result = null;
        Exception? failure = null;
        double wallSeconds = 0;
        var frame = new DispatcherFrame();
        var watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(180) };
        watchdog.Tick += (_, _) => { watchdog.Stop(); vm.AbortLiveAutomation(); };
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                watchdog.Start();
                var clock = Stopwatch.StartNew();
                result = await vm.RunLiveAutomationAsync(sequence, false, true);
                wallSeconds = clock.Elapsed.TotalSeconds;
            }
            catch (Exception e) { failure = e; }
            finally { watchdog.Stop(); frame.Continue = false; }
        }));
        Dispatcher.PushFrame(frame);
        bool stopped = !vm.IsRunning;
        window.Close();
        app.Shutdown();
        if (failure is not null) throw new InvalidOperationException("Online execution failed.", failure);
        if (result is null || result.Verdict != Verdict.Passed || Math.Abs(result.VirtualDuration - 60) > 1e-8 || !stopped)
            throw new InvalidOperationException("Online execution did not finish with the expected verdict and stopped platform.");
        object? pacing = result.GetType().GetProperty("Pacing")?.GetValue(result);
        var json = JsonSerializer.Serialize(new { result.VirtualDuration, WallSeconds = wallSeconds, Verdict = result.Verdict.ToString(), PlatformStopped = stopped, PacingEvidence = pacing },
            new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        File.WriteAllText(args[0], json);
        return 0;
    }
}
