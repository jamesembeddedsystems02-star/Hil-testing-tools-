using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hil.Desktop;

// GUI smoke test for the WPF workbench.
// 1. Opens MainWindow exactly as the application does.
// 2. Runs the live simulation for a few seconds of wall-clock time.
// 3. Visits every workspace tab, runs its optional self-check hook and saves a PNG screenshot.
// 4. Fails (exit code 1) on any unhandled exception or WPF data-binding error.
// Set HIL_PRINT_SCREENSHOTS=true to also print JPEG screenshots as base64 lines (@@SHOT) to the log.
internal static class Program
{
    static int bindingErrors;
    static readonly List<string> failures = new();

    [STAThread]
    static int Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : "screenshots";
        Directory.CreateDirectory(outDir);
        // An unexpected native modal dialog or dispatcher deadlock must fail, not occupy a runner for hours.
        using var watchdog = new System.Threading.Timer(_ =>
        {
            Console.Error.WriteLine("FAIL UI suite exceeded its six-minute process deadline; last completed stage is in ui-smoke.log.");
            Environment.Exit(124);
        }, null, TimeSpan.FromMinutes(6), Timeout.InfiniteTimeSpan);
        // Isolate layout preferences from the runner account and exercise persistence.
        string preferencesPath = Path.GetFullPath(Path.Combine(outDir, "tool-panes-test-layout.json"));
        File.WriteAllText(preferencesPath, """
            {"MeasurementView/Project Manager": null, "MeasurementView/Instrument Selector": {"FloatWidth": -1, "FloatHeight": 99999}}
            """);
        Environment.SetEnvironmentVariable("GLOBALSCALAR_UI_LAYOUT_PATH", preferencesPath);
        // The real desktop recorder writes MF4 to user storage. Isolate test files
        // and verify they survive resetting the virtual application.
        string recordingArchive = Path.GetFullPath(Path.Combine(outDir, "recording-archive"));
        Directory.CreateDirectory(recordingArchive);
        foreach (var file in Directory.GetFiles(recordingArchive, "*.mf4")) File.Delete(file);
        Environment.SetEnvironmentVariable("GLOBALSCALAR_RECORDINGS_DIRECTORY", recordingArchive);
        bool print = string.Equals(Environment.GetEnvironmentVariable("HIL_PRINT_SCREENSHOTS"), "true", StringComparison.OrdinalIgnoreCase);

        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorListener());
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

        // Use the real App so its resources (styles) load exactly as in the shipped application.
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, e) => { if (!e.Handled) { failures.Add("Unhandled UI exception: " + e.Exception); e.Handled = true; } };
        try
        {
            var window = new MainWindow
            {
                Width = 1600, Height = 1000, Left = 0, Top = 0,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
            };
            window.Show();
            Pump(800);
            Console.WriteLine($"Window actual size: {window.ActualWidth}x{window.ActualHeight}");
            var tabs = (TabControl)window.FindName("Workspaces");
            var vm = (WorkbenchViewModel)window.DataContext;

            // An imported project is not a built virtual target application.
            // Start must be rejected until ConfigurationDesk Build & Load succeeds.
            if (vm.IsApplicationCurrent || vm.ApplicationState != "Not built")
                failures.Add("Fresh workbench incorrectly reports a compiled/loaded application.");
            vm.Start.Execute(null);
            if (vm.IsRunning ||
                !vm.Messages.Any(m => m.Contains("Build and load the application first", StringComparison.Ordinal)))
                failures.Add("Platform started without ConfigurationDesk build/load.");
            var built = vm.BuildAndLoadApplication(vm.Project.Configuration);
            if (!built.Success || !vm.IsApplicationCurrent || vm.ApplicationState != "Loaded" ||
                !vm.Bench.LoadedCanInputs.Contains(Hil.Core.Bench.RadarValidityInput))
                failures.Add("ConfigurationDesk build/load did not install the expected virtual CAN model input.");
            else Console.WriteLine("[Configuration build/load] Unbuilt start blocked; valid CAN input application loaded.");

            // Exercise the actual paced UI path on Windows, not the unpaced self-check.
            if (vm.IsApplicationCurrent)
            {
                var previousScenario = vm.Bench.Scenario.Clone();
                var sequence = new Hil.Core.TestSequence { Name = "Review pacing 60 seconds", Blocks =
                {
                    new Hil.Core.TestBlock { Kind = Hil.Core.BlockKind.LoadScenario, Text = "Manual follow (default)" },
                    new Hil.Core.TestBlock { Kind = Hil.Core.BlockKind.Wait, Time = 60 },
                    new Hil.Core.TestBlock { Kind = Hil.Core.BlockKind.Check, Variable = "Simulation/Time", Operator = "==", Value = 60 }
                }};
                Task<Hil.Core.SequenceResult>? task = null;
                Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
                {
                    // Reproduce the host context that previously dispatched WPF continuations to a pool thread.
                    var saved = SynchronizationContext.Current;
                    try { SynchronizationContext.SetSynchronizationContext(null); task = vm.RunLiveAutomationAsync(sequence, false); }
                    finally { SynchronizationContext.SetSynchronizationContext(saved); }
                }));
                var pacingTestClock = Stopwatch.StartNew();
                while ((task is null || !task.IsCompleted) && pacingTestClock.Elapsed.TotalSeconds < 90) Pump(10);
                if (task is null || !task.IsCompleted)
                {
                    vm.AbortLiveAutomation();
                    Pump(500);
                    throw new InvalidOperationException("60-second paced online run did not finish within 90 seconds.");
                }
                var pacedRun = task.GetAwaiter().GetResult();
                var timing = pacedRun.Pacing;
                if (pacedRun.Verdict != Hil.Core.Verdict.Passed || timing is null || timing.Steps != 3000 ||
                    Math.Abs(pacedRun.VirtualDuration - 60) > 1e-8 || timing.WallSeconds < 59.9 ||
                    timing.MaximumLagMilliseconds < 0 || timing.OverrunSteps < 0 || timing.OverrunSteps > timing.Steps ||
                    (timing.WallSeconds > 60.1 && timing.FinalLagMilliseconds <= 100) || vm.IsRunning ||
                    !vm.OnlinePacingStatus.Contains("overruns"))
                    failures.Add("Paced online timing, evidence or platform ownership failed.");
                else Console.WriteLine("[ONLINE-PACE-60] " + timing.Describe());
                string report = Hil.Core.SequenceRunner.HtmlReport([pacedRun], "Windows 60-second online pacing validation");
                if (!report.Contains("Timing evidence:") || !report.Contains("maximum step lag")) failures.Add("Paced online report is missing timing evidence.");
                File.WriteAllText(Path.Combine(outDir, "online-pacing-60s.html"), report);
                vm.LoadScenario(previousScenario);
            }

            // A property edit after build must make the installed application
            // stale, and it cannot be started again until another build/load.
            string oldApp = vm.Project.Configuration.ApplicationName;
            vm.Project.Configuration.ApplicationName = oldApp + "_edited";
            vm.Start.Execute(null);
            bool staleRejected = !vm.IsRunning && vm.ApplicationState == "Out of date";
            vm.Project.Configuration.ApplicationName = oldApp;
            if (!staleRejected || !vm.IsApplicationCurrent)
                failures.Add("Editing a built application did not block stale platform start.");
            else Console.WriteLine("[Configuration build/load] Changed configuration invalidated start until restored.");

            // Failed build must not silently leave a run-ready application.
            string oldResource = vm.Project.Configuration.Functions[2].Resource;
            vm.Project.Configuration.Functions[2].Resource = "DO 1";
            var rejectedBuild = vm.BuildAndLoadApplication(vm.Project.Configuration);
            bool blockedBuild = !rejectedBuild.Success && !vm.IsApplicationCurrent;
            vm.Project.Configuration.Functions[2].Resource = oldResource;
            var rebuilt = vm.BuildAndLoadApplication(vm.Project.Configuration);
            if (!blockedBuild || !rebuilt.Success || !vm.IsApplicationCurrent)
                failures.Add("Invalid resource collision was not blocked or could not be recovered by rebuilding.");
            else Console.WriteLine("[Configuration build/load] Invalid resource blocked; repaired application rebuilt.");

            // An editor change during a running virtual HIL session must stop the
            // old application rather than silently hot-patch the model routes.
            vm.Start.Execute(null);
            string oldPort = vm.Project.Configuration.Functions[0].ModelPort;
            vm.Project.Configuration.Functions[0].ModelPort = "";
            Pump(300);
            bool stoppedOnEdit = !vm.IsRunning && vm.ApplicationState == "Out of date" &&
                vm.Messages.Any(m => m.Contains("Loaded application is out of date", StringComparison.Ordinal));
            vm.Project.Configuration.Functions[0].ModelPort = oldPort;
            var reloaded = vm.BuildAndLoadApplication(vm.Project.Configuration);
            if (!stoppedOnEdit || !reloaded.Success || !vm.IsApplicationCurrent)
                failures.Add("Running application did not stop on edited CAN function or recover after rebuild.");
            else Console.WriteLine("[Configuration build/load] Running platform stopped on changed routing; rebuild restored application.");

            var recoveryBanner = (FrameworkElement)window.FindName("UiRecoveryBanner");
            vm.StartRecording.Execute(null);
            vm.Start.Execute(null);
            _ = app.Dispatcher.BeginInvoke(new Action(() => throw new FormatException("uncaught dispatcher recovery fixture")));
            Pump(300);
            if (!vm.RequiresUiRecovery || vm.IsRunning || vm.Bench.Recorder.IsRecording ||
                vm.Bench.Recorder.Last == null || recoveryBanner.Visibility != Visibility.Visible ||
                !vm.Messages.Any(m => m.Contains("System.FormatException: uncaught dispatcher recovery fixture", StringComparison.Ordinal)))
                failures.Add("Dispatcher recovery did not stop/finalize the platform and show the recovery banner.");
            vm.Start.Execute(null);
            if (vm.IsRunning || App.CanOfferRecovery(new OutOfMemoryException()) ||
                App.CanOfferRecovery(new InvalidOperationException("unknown")) ||
                App.CanOfferRecovery(new ArgumentException("wrapper", new AccessViolationException())))
                failures.Add("Dispatcher recovery accepted an unknown/fatal error or allowed restart without recovery.");
            vm.Reset.Execute(null);
            Pump(100);
            if (vm.RequiresUiRecovery || recoveryBanner.Visibility != Visibility.Collapsed ||
                vm.ProjectPath != null)
                failures.Add("Explicit reset did not exit recovery or recovery saved without user permission.");
            else Console.WriteLine("[Dispatcher recovery] Uncaught exception stopped and finalized the platform; original error visible, reset required.");

            var archived = Directory.GetFiles(recordingArchive, "*.mf4");
            if (archived.Length < 1 || archived.Any(path => new FileInfo(path).Length < 128) ||
                !vm.Messages.Any(m => m.Contains("Measurement archived automatically", StringComparison.Ordinal)))
                failures.Add("Completed measurement was not archived to a usable MF4 file before virtual reset.");
            else Console.WriteLine($"[Recording archive] {archived.Length} completed MF4 measurement(s) persisted across reset.");

            var runningProject = vm.Project;
            var brokenProject = new Hil.Core.HilProject { Name = "Broken imported project", Sequences = [null!] };
            bool rejectedMalformedProject = false;
            try { vm.ApplyProject(brokenProject, null); }
            catch (InvalidDataException) { rejectedMalformedProject = true; }
            if (!rejectedMalformedProject || !ReferenceEquals(vm.Project, runningProject))
                failures.Add("Malformed project replaced the current workbench.");
            else Console.WriteLine("[Project import] Rejected malformed sequence without replacing open project.");

            // Message Viewer has a real filter and clear action, not a decorative textbox.
            var searchMessages = (TextBox)window.FindName("MessageSearch");
            var messageList = (ListBox)window.FindName("MessageList");
            vm.Log("FilterProbe_Nominal_321");
            vm.Log("SeparateProbe_654");
            searchMessages.Text = "FilterProbe_Nominal_321";
            Pump(160);
            if (messageList.Items.Count != 1 || messageList.Items[0]?.ToString()?.Contains("FilterProbe_Nominal_321") != true)
                failures.Add("Message Viewer search did not filter to the expected message.");
            searchMessages.Clear();
            Pump(160);
            if (messageList.Items.Count < 2)
                failures.Add("Message Viewer did not restore all messages after clearing the filter.");

            // Visit every workspace once so lazily created content is loaded before the run.
            for (int i = 0; i < tabs.Items.Count; i++) { tabs.SelectedIndex = i; Pump(150); }
            tabs.SelectedIndex = 0; Pump(150);

            // A bad view update during the DispatcherTimer callback must stop the
            // platform, finish recording, and leave WPF available for subsequent work.
            void ThrowFromTick() => throw new NotSupportedException("UI smoke timer boundary probe");
            vm.Ticked += ThrowFromTick;
            vm.StartRecording.Execute(null);
            vm.Start.Execute(null);
            Pump(350);
            vm.Ticked -= ThrowFromTick;
            if (vm.IsRunning || vm.Bench.Recorder.IsRecording || vm.Bench.Recorder.Last is null ||
                !vm.Messages.Any(m => m.Contains("UI smoke timer boundary probe", StringComparison.Ordinal)))
                failures.Add("Live view exception was not handled at the virtual clock boundary.");
            else Console.WriteLine("[Platform] View callback error stopped platform and finalized recording.");
            vm.Reset.Execute(null);

            // Follow an official ConfigurationDesk Getting Started chapter through the
            // actual ribbon, select the hardware topology, and verify the action executed.
            tabs.SelectedIndex = 1;
            Pump(200);
            var configuration = (ConfigurationView)((TabItem)tabs.Items[1]).Content;
            var configurationRibbon = FindVisual<TabControl>(configuration,
                t => t.Items.OfType<TabItem>().Any(i => Equals(i.Header, "Getting Started")));
            if (configurationRibbon == null)
                failures.Add("Configuration workspace lacks its five-step Getting Started ribbon.");
            else
            {
                configurationRibbon.SelectedItem = configurationRibbon.Items.OfType<TabItem>()
                    .First(i => Equals(i.Header, "Getting Started"));
                Pump(150);
                var topologyButton = FindVisual<Button>(configuration,
                    b => Equals(b.ToolTip, "Step 2: inspect the virtual hardware topology"));
                if (topologyButton == null)
                    failures.Add("Getting Started has no hardware topology navigation.");
                else
                {
                    topologyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, topologyButton));
                    Pump(120);
                    if (!vm.Messages.Any(m => m.Contains("Getting Started 2/5", StringComparison.Ordinal)))
                        failures.Add("Getting Started hardware topology action was not executed.");
                    else Console.WriteLine("[Guided training] Hardware topology navigation passed.");
                }
            }
            tabs.SelectedIndex = 0;
            Pump(150);

            vm.Start.Execute(null);
            Pump(4000);
            vm.Stop.Execute(null);
            Pump(300);
            Console.WriteLine($"Virtual time after run: {vm.VirtualTime:F2} s; mode={vm.Mode}");
            if (vm.VirtualTime <= 0) failures.Add("Simulation did not advance while running.");

            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                Pump(700);
                var tab = (TabItem)tabs.Items[i];
                string header = tab.Header?.ToString() ?? $"tab{i}";
                if (tab.Content is ISelfCheck check)
                {
                    try
                    {
                        foreach (var line in check.RunSelfCheck()) Console.WriteLine($"[{header}] {line}");
                        Pump(500);
                    }
                    catch (Exception ex) { failures.Add($"[{header}] self-check failed: {ex}"); }
                }
                Save(window, Path.Combine(outDir, $"{i:00}-{Sanitize(header)}.png"), print);
            }
            // Common View tab: learners can hide and reopen a tool pane without losing its state.
            tabs.SelectedIndex = 2;
            Pump(250);
            var measurementRibbon = FindVisual<TabControl>((MeasurementView)((TabItem)tabs.Items[2]).Content,
                t => t.Items.OfType<TabItem>().Any(i => Equals(i.Header, "View")));
            if (measurementRibbon == null) failures.Add("Measurement is missing the View ribbon tab.");
            else
            {
                var viewTab = measurementRibbon.Items.OfType<TabItem>()
                    .First(i => Equals(i.Header, "View"));
                measurementRibbon.SelectedItem = viewTab;
                Pump(200);
                var measurementRoot = (MeasurementView)((TabItem)tabs.Items[2]).Content;
                var managedPane = FindVisual<Border>(measurementRoot,
                    b => b.Tag is string tag && tag.StartsWith("ToolPane:", StringComparison.Ordinal));
                var hidePane = FindVisual<Button>(measurementRoot, b => b.Name == "PaneHideButton");
                var restorePanes = FindVisual<Button>(measurementRoot, b => b.Name == "PaneShowAllButton");
                if (managedPane == null || hidePane == null || restorePanes == null)
                    failures.Add("View ribbon lacks functional tool pane controls.");
                else
                {
                    hidePane.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, hidePane));
                    Pump(150);
                    if (managedPane.Visibility != Visibility.Collapsed)
                        failures.Add("Hide pane command did not collapse the targeted panel.");
                    restorePanes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, restorePanes));
                    Pump(150);
                    if (managedPane.Visibility != Visibility.Visible)
                        failures.Add("Show all panes did not restore the panel.");
                    else Console.WriteLine("[View] Hide and restore tool pane passed.");
                }
            }
            // Real tool-pane docking: float a Measurement pane without recreating the control,
            // close its owned window, and verify the same pane returns to the layout.
            tabs.SelectedIndex = 2;
            Pump(300);
            var measurement = (MeasurementView)((TabItem)tabs.Items[2]).Content;
            var floatPane = FindVisual<Button>(measurement, b => b.Name == "PaneFloatButton");
            if (floatPane == null) failures.Add("Measurement has no floatable tool pane.");
            else
            {
                floatPane.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, floatPane));
                Pump(350);
                var paneWindow = Application.Current.Windows.OfType<Window>()
                    .FirstOrDefault(w => Equals(w.Tag, "GlobalScalarFloatingPane"));
                if (paneWindow == null) failures.Add("Floating pane window was not opened.");
                else
                {
                    if (!Equals(floatPane.Content, "Show")) failures.Add("Floating pane did not update its state.");
                    Save(paneWindow, Path.Combine(outDir, "floating-Measurement-pane.png"), print);
                    paneWindow.Width = 860;
                    paneWindow.Height = 620;
                    Pump(200);
                    // Inspect the floating window's real drag handle and dock control,
                    // then activate the accessible dock action (same Close/Restore path
                    // as dropping onto the original pane).
                    var dragHandle = FindVisual<DockPanel>(paneWindow,
                        p => p.Name == "FloatingPaneDragHandle");
                    var dockNow = FindVisual<Button>(paneWindow,
                        b => b.Name == "FloatingDockButton");
                    var dockTarget = FindVisual<Button>(measurement,
                        b => Equals(b.Content, "Pane is floating — click to dock it here"));
                    if (dragHandle == null || dockNow == null || dockTarget == null ||
                        !dockTarget.AllowDrop)
                        failures.Add("Floating pane lacks the draggable docking bar or drop target.");
                    if (dockNow != null)
                        dockNow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, dockNow));
                    else paneWindow.Close();
                    Pump(350);
                    if (!Equals(floatPane.Content, "Float") || paneWindow.IsVisible)
                        failures.Add("Floating pane failed to dock through the Dock now control.");
                    else Console.WriteLine("[Pane] Measurement drag handle, dock target, and Dock now passed.");
                }
            }
            // Separate tool window: undock Measurement, screenshot it, close it and confirm it docks back.
            var tool = window.Undock(2) ?? throw new InvalidOperationException("Undock returned no window.");
            tool.Width = 1500; tool.Height = 940;
            Pump(1200);
            Save(tool, Path.Combine(outDir, $"{tabs.Items.Count:00}-Measurement-own-window.png"), print);
            tool.Close();
            Pump(400);
            if (((TabItem)tabs.Items[2]).Content is not MeasurementView) failures.Add("Measurement did not dock back after closing its window.");
            else Console.WriteLine("[Window] Measurement undocked into its own window and docked back.");

            try
            {
                measurement.VerifyRecordingProvenance();
                Console.WriteLine("[Measurement] Recording provenance guard passed.");
            }
            catch (Exception ex) { failures.Add("Recording provenance: " + ex.Message); }
            vm.SaveProjectTo(Path.Combine(outDir, "ui-smoke-project.gshil"));
            Console.WriteLine("[BLANK-UI] Starting blank project wizard and topology.");
            CheckBlankProjectWorkflow(window, tabs, outDir);
            Console.WriteLine("[BLANK-UI] Returned from blank project workflow.");

            // Persist a hidden pane, close the entire workbench and reopen it as a fresh
            // MainWindow instance. This detects layout preferences that exist only in memory.
            var rememberedPane = FindVisual<Border>(measurement,
                b => b.Tag is string tag && tag.StartsWith("ToolPane:", StringComparison.Ordinal));
            var rememberedHide = FindVisual<Button>(measurement, b => b.Name == "PaneHideButton");
            if (rememberedPane == null || rememberedHide == null)
                failures.Add("Pane visibility persistence setup is missing the pane controls.");
            else
            {
                rememberedHide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, rememberedHide));
                Pump(120);
                if (rememberedPane.Visibility != Visibility.Collapsed || !File.Exists(preferencesPath))
                    failures.Add("Pane did not save hidden state to user preferences.");
            }
            Console.WriteLine("[Close] Saving restored project before closing the first workbench.");
            vm.SaveProjectTo(Path.Combine(outDir, "ui-smoke-project.gshil"));
            if (vm.HasUnsavedProjectChanges) throw new InvalidOperationException("Project remained dirty immediately after save.");
            window.Close();

            var reopenedWindow = new MainWindow
            {
                Width = 1600, Height = 1000, Left = 0, Top = 0,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
            };
            reopenedWindow.Show();
            Pump(300);
            var reopenedTabs = (TabControl)reopenedWindow.FindName("Workspaces");
            reopenedTabs.SelectedIndex = 2;
            Pump(300);
            var reopenedMeasurement = (MeasurementView)((TabItem)reopenedTabs.Items[2]).Content;
            var hiddenAfterRestart = FindVisual<Border>(reopenedMeasurement,
                b => b.Tag is string tag && tag.StartsWith("ToolPane:", StringComparison.Ordinal));
            if (hiddenAfterRestart?.Visibility != Visibility.Collapsed)
                failures.Add("Hidden pane state was not restored in a new workbench.");

            var reopenedRibbon = FindVisual<TabControl>(reopenedMeasurement,
                t => t.Items.OfType<TabItem>().Any(i => Equals(i.Header, "View")));
            if (reopenedRibbon != null)
            {
                reopenedRibbon.SelectedItem = reopenedRibbon.Items.OfType<TabItem>()
                    .First(i => Equals(i.Header, "View"));
                Pump(140);
            }
            var showAfterRestart = FindVisual<Button>(reopenedMeasurement,
                b => b.Name == "PaneShowAllButton");
            if (showAfterRestart == null) failures.Add("Cannot restore panes after reopening the workbench.");
            else
            {
                showAfterRestart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, showAfterRestart));
                Pump(160);
                if (hiddenAfterRestart?.Visibility != Visibility.Visible)
                    failures.Add("Show all panes failed after reopening the workbench.");
            }
            var floatAfterRestart = FindVisual<Button>(reopenedMeasurement,
                b => b.Name == "PaneFloatButton");
            if (floatAfterRestart == null) failures.Add("Floating pane control missing after restart.");
            else
            {
                floatAfterRestart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, floatAfterRestart));
                Pump(350);
                var rememberedFloating = Application.Current.Windows.OfType<Window>()
                    .FirstOrDefault(w => Equals(w.Tag, "GlobalScalarFloatingPane"));
                if (rememberedFloating == null)
                    failures.Add("Floating pane failed to reopen after restarting the workbench.");
                else
                {
                    if (Math.Abs(rememberedFloating.Width - 860) > 3 ||
                        Math.Abs(rememberedFloating.Height - 620) > 3)
                        failures.Add("Floating pane bounds did not persist between workbench instances.");
                    rememberedFloating.Close();
                    Pump(100);
                }
            }
            CheckLegacyMappingRepair(reopenedWindow, reopenedTabs, outDir);
            var reopenedVm = (WorkbenchViewModel)reopenedWindow.DataContext;
            reopenedVm.SaveProjectTo(Path.Combine(outDir, "ui-smoke-reopened.gshil"));
            if (reopenedVm.HasUnsavedProjectChanges) throw new InvalidOperationException("Reopened workbench remained dirty immediately after save.");
            reopenedWindow.Close();
            Console.WriteLine("[Layout] Pane visibility and floating dimensions tested across a fresh workbench.");
        }
        catch (Exception ex) { failures.Add("Smoke test crashed: " + ex); }
        finally { app.Shutdown(); }

        if (bindingErrors > 0) failures.Add($"{bindingErrors} WPF binding error(s) reported.");
        foreach (var f in failures) Console.WriteLine("FAIL " + f);
        Console.WriteLine(failures.Count == 0 ? "UI SMOKE PASS" : $"UI SMOKE FAIL ({failures.Count})");
        return failures.Count == 0 ? 0 : 1;
    }

    static void Pump(int milliseconds)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        } while (DateTime.UtcNow < end);
    }

    static void Save(Window window, string path, bool print)
    {
        var root = (FrameworkElement)window.Content;
        int width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
            dc.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) png.Save(file);
        Console.WriteLine($"Saved {path} ({width}x{height})");
        if (!print) return;
        var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
        jpeg.Frames.Add(BitmapFrame.Create(bitmap));
        using var memory = new MemoryStream();
        jpeg.Save(memory);
        string data = Convert.ToBase64String(memory.ToArray());
        string name = Path.GetFileNameWithoutExtension(path);
        const int chunk = 6000;
        int count = (data.Length + chunk - 1) / chunk;
        for (int i = 0; i < count; i++)
            Console.WriteLine($"@@SHOT {name} {i + 1}/{count} {data.Substring(i * chunk, Math.Min(chunk, data.Length - i * chunk))}");
    }

    static void CheckBlankProjectWorkflow(MainWindow window, TabControl workspaces, string directory)
    {
        var vm = (WorkbenchViewModel)window.DataContext;
        var previousPath = vm.ProjectPath!;
        string previous = File.ReadAllText(previousPath);
        T Find<T>(DependencyObject root, Func<T,bool> match) where T:DependencyObject =>
            FindVisual<T>(root,match) ?? throw new InvalidOperationException("Required visible control not found: " + typeof(T).Name);
        void Click(DependencyObject root, string label)
        {
            var button = Find<Button>(root, b => Equals(b.Content,label) ||
                b.Content is StackPanel p && p.Children.OfType<TextBlock>().Any(t => t.Text==label));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button)); Pump(100);
        }
        void Ribbon(DependencyObject root, string name)
        {
            var ribbon = Find<TabControl>(root, t => t.Items.OfType<TabItem>().Any(x => Equals(x.Header,name)));
            ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().First(x => Equals(x.Header,name)); Pump(100);
        }
        void Dialog(string title, string apply, Action open, Action<Window> edit)
        {
            Console.WriteLine("[BLANK-UI] Opening " + title);
            Exception? failure = null; bool seen = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_,_) =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title==title);
                if (dialog is null) return;
                if (seen) { failure = new InvalidOperationException("Dialog did not accept valid inputs: " + title); timer.Stop(); dialog.Close(); return; }
                seen = true;
                try
                {
                    edit(dialog);
                    var b = Find<Button>(dialog,x => Equals(x.Content,apply));
                    b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
                }
                catch(Exception ex) { failure=ex; timer.Stop(); dialog.Close(); }
            };
            // Bound the modal interaction even if a new title or validation dialog appears.
            var watchdog = new DispatcherTimer { Interval=TimeSpan.FromSeconds(8) };
            watchdog.Tick += (_,_) => {
                watchdog.Stop(); timer.Stop();
                failure = new InvalidOperationException("Modal UI timed out: " + title);
                foreach (var w in Application.Current.Windows.OfType<Window>().Where(w=>w!=window && w.IsVisible).ToArray()) w.Close();
            };
            timer.Start(); watchdog.Start();
            try { open(); } finally { timer.Stop(); watchdog.Stop(); }
            if (failure is not null) throw failure;
            if (!seen) throw new InvalidOperationException("Expected modal UI did not open: " + title);
            Console.WriteLine("[BLANK-UI] Accepted " + title);
            Pump(150);
        }
        try
        {
            Dialog("Create HIL project","Create project",()=>vm.NewProject.Execute(null),d =>
            {
                Find<TextBox>(d,t=>t.Text=="New HIL project").Text="Blank GUI voltage lab";
                Find<ComboBox>(d,t=>t.Items.Contains("Blank virtual rack")).SelectedItem="Blank virtual rack";
            });
            if(vm.Project.Name!="Blank GUI voltage lab" || vm.Project.Configuration.Functions.Count!=0 || vm.Project.Sequences.Count!=0)
                throw new InvalidOperationException("New project UI did not create the blank template.");
            var cfgTab = workspaces.Items.OfType<TabItem>().Single(t=>t.Content is ConfigurationView);
            workspaces.SelectedItem=cfgTab; Pump(200); var cfg=(ConfigurationView)cfgTab.Content;
            Ribbon(cfg,"Project Manager");
            Dialog("Virtual hardware topology","Apply",()=>Click(cfg,"Virtual boards"),d=>Find<CheckBox>(d,t=>Equals(t.Content,"Analog input")).IsChecked=true);
            Dialog("External device / connector pins","Apply",()=>Click(cfg,"Add device"),d=>
            {
                Find<TextBox>(d,t=>t.Text=="ECU").Text="Battery ECU";
                Find<TextBox>(d,t=>t.Text=="Signal, Ground").Text="Supply, Ground";
            });
            Dialog("Model port","Apply",()=>Click(cfg,"Add port"),d=>
            {
                Find<TextBox>(d,t=>t.Text=="Port_1").Text="SupplyIn";
                Find<ComboBox>(d,t=>t.Items.Contains("In") && t.Items.Contains("Out")).SelectedItem="In";
                Find<ComboBox>(d,t=>t.IsEditable).Text="Vehicle/Input/SupplyVoltage";
            });
            Ribbon(cfg,"Signal Chain"); Click(cfg,"Add function block");
            Find<DataGrid>(cfg,t=>t.Name=="FunctionBlocksEditor").SelectedIndex=0; Pump(100);
            Find<TextBox>(cfg,t=>t.Name=="FunctionNameEditor").Text="KL30 analog source";
            Find<ComboBox>(cfg,t=>t.Name=="FunctionTypeEditor").SelectedItem="Voltage In";
            Find<ComboBox>(cfg,t=>t.Name=="FunctionDirectionEditor").SelectedItem="In";
            Find<ComboBox>(cfg,t=>t.Name=="FunctionResourceEditor").SelectedItem="AI 1";
            Click(cfg,"Apply properties");
            void Connect(string menuText,string title,Action<Window> edit)
            {
                var card=Find<Border>(cfg,t=>t.Tag is Hil.Core.FunctionBlock && t.AllowDrop && t.ContextMenu!=null);
                var entry=card.ContextMenu.Items.OfType<MenuItem>().Single(t=>Equals(t.Header,menuText));
                Dialog(title,"Apply",()=>entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,entry)),edit);
            }
            Connect("Connect external pin…","Connect external pin",d=>Find<ComboBox>(d,t=>t.Items.Contains("Battery ECU/Supply")).SelectedItem="Battery ECU/Supply");
            Connect("Connect model port…","Connect model port",d=>Find<ComboBox>(d,t=>t.Items.Count>0).SelectedIndex=0);
            Ribbon(cfg,"Home"); Click(cfg,"Build real-time application");
            if(!vm.IsApplicationCurrent || vm.Bench.IoRack.ConnectedChannelCount!=1)
                throw new InvalidOperationException("UI-built virtual rack did not compile and load.");
            Save(window,Path.Combine(directory,"blank-project-configuration.png"),false);
            var measureTab=workspaces.Items.OfType<TabItem>().Single(t=>t.Content is MeasurementView);
            workspaces.SelectedItem=measureTab; Pump(200); var measure=(MeasurementView)measureTab.Content;
            Ribbon(measure,"Home"); Click(measure,"Go online / start"); Pump(400); Click(measure,"Stop");
            if(vm.VirtualTime<=0 || vm.IsRunning) throw new InvalidOperationException("Blank-project UI did not execute the closed-loop model.");
            var autoTab=workspaces.Items.OfType<TabItem>().Single(t=>t.Content is AutomationView);
            workspaces.SelectedItem=autoTab; Pump(200); var automation=(AutomationView)autoTab.Content;
            Ribbon(automation,"Project"); Click(automation,"New sequence");
            Click(automation,"+ Write");
            Find<ComboBox>(automation,t=>t.Name=="AutomationVariableEditor").Text="Vehicle/Input/SupplyVoltage";
            Find<TextBox>(automation,t=>t.Name=="AutomationValueEditor").Text="7"; Click(automation,"Apply block properties");
            Click(automation,"+ Wait"); Find<TextBox>(automation,t=>t.Name=="AutomationTimeEditor").Text="0.1"; Click(automation,"Apply block properties");
            Click(automation,"+ Check");
            Find<ComboBox>(automation,t=>t.Name=="AutomationVariableEditor").Text="Diagnostics/Supply/UnderVoltageStatus";
            Find<ComboBox>(automation,t=>t.Name=="AutomationOperatorEditor").SelectedItem="==";
            Find<TextBox>(automation,t=>t.Name=="AutomationValueEditor").Text="9"; Click(automation,"Apply block properties");
            if(vm.Project.Sequences.Single().Blocks.Count!=4) throw new InvalidOperationException("UI sequence was not assembled.");
            Ribbon(automation,"Home");
            Console.WriteLine("[BLANK-UI] Executing online voltage sequence.");
            var last=vm.Bench.Recorder.Last; Click(automation,"Run on platform");
            var clock=Stopwatch.StartNew(); while(vm.LiveAutomationActive && clock.Elapsed.TotalSeconds<15) Pump(100);
            Pump(300);
            if(vm.LiveAutomationActive || vm.Bench.Variables.Read("Diagnostics/Supply/UnderVoltageStatus")!=9 ||
                vm.Bench.Recorder.Last is not { SampleCount: > 0 } recording || ReferenceEquals(recording,last))
                throw new InvalidOperationException("UI online voltage test failed to execute/capture.");
            string report=Path.Combine(directory,"blank-project-online-report.html");
            automation.WriteOnlineReport(report);
            if(!File.ReadAllText(report).Contains(">Passed</span>")) throw new InvalidOperationException("Online report did not contain a passing verdict.");
            File.WriteAllText(Path.Combine(directory,"blank-project-measurement.csv"),recording.ToCsv());
            File.WriteAllBytes(Path.Combine(directory,"blank-project-measurement.mf4"),recording.ToMf4());
            Save(window,Path.Combine(directory,"blank-project-automation.png"),false);
            string save=Path.Combine(directory,"blank-project-voltage.gshil"); vm.SaveProjectTo(save);
            var reopened=Hil.Core.HilProject.FromJson(File.ReadAllText(save));
            if(reopened.Configuration.Functions.Single().DevicePin!="Battery ECU/Supply" || reopened.Configuration.Functions.Single().ModelPort!="SupplyIn" || reopened.Sequences.Single().Blocks.Count!=4)
                throw new InvalidOperationException("UI-created topology and test did not survive native save/reopen.");
            Console.WriteLine("[BLANK-UI-001] Wizard, board, device, model port, function, context-menu wiring, build, live run, online DTC test, captured measurement and report, and project round trip passed. Harness supplies output paths.");
        }
        catch(Exception ex) { Console.Error.WriteLine("FAIL Blank project UI workflow: " + ex); failures.Add("Blank project UI workflow: "+ex); }
        finally
        {
            if(vm.LiveAutomationActive) { vm.AbortLiveAutomation(); Pump(500); }
            vm.Stop.Execute(null);
            vm.ApplyProject(Hil.Core.HilProject.FromJson(previous),previousPath);
            workspaces.SelectedIndex=2; Pump(150);
        }
    }

    static void CheckLegacyMappingRepair(MainWindow window, TabControl workspaces, string directory)
    {
        var model = (WorkbenchViewModel)window.DataContext;
        var project = new Hil.Core.HilProject
        {
            DbcText = """
                BO_ 120 Radar: 8 RadarEcu
                 SG_ CRC : 0|8@1+ (1,0) [0|255] "" ACC
                BO_ 121 Speed: 8 SpeedEcu
                 SG_ CRC : 0|8@1+ (1,0) [0|255] "" ACC
                """,
            BusMappings = [new("CRC", "Plant/EgoSpeed", Hil.Core.Bus.MappingDirection.ModelToBus)]
        };
        try
        {
            model.ApplyProject(Hil.Core.HilProject.FromJson(project.ToJson()), null);
            model.Start.Execute(null);
            if (model.IsRunning || model.Bench.Bus.PendingMappings.Count != 1)
                throw new InvalidOperationException("Legacy project did not stay in non-running repair mode.");
            var tab = workspaces.Items.OfType<TabItem>().Single(t => t.Content is BusManagerView);
            workspaces.SelectedItem = tab;
            Pump(180);
            var bus = (BusManagerView)tab.Content;
            var grid = FindVisual<DataGrid>(bus, g => g.Columns.Count > 1 && Equals(g.Columns[0].Header, "Signal")
                && Equals(g.Columns[1].Header, "Legacy signal / permitted choices"))
                ?? throw new InvalidOperationException("Legacy mapping grid did not open.");
            if (grid.Items.Count != 1) throw new InvalidOperationException("Legacy row was omitted in the repair UI.");
            var row = grid.Items[0];
            grid.ScrollIntoView(row, grid.Columns[0]);
            grid.SelectedIndex = 0;
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[0]);
            grid.Focus();
            Pump(100);
            if (!grid.BeginEdit()) throw new InvalidOperationException("Legacy signal dropdown could not be edited.");
            Pump(100);
            var list = FindVisual<ComboBox>(grid, c => c.Items.Contains("Radar/CRC") && c.Items.Contains("Speed/CRC"))
                ?? throw new InvalidOperationException("Legacy signal candidates were not offered.");
            list.SelectedItem = "Radar/CRC";
            grid.CommitEdit(DataGridEditingUnit.Cell, true);
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            var ribbon = FindVisual<TabControl>(bus, t => t.Items.OfType<TabItem>().Any(x => Equals(x.Header, "Mapping")))
                ?? throw new InvalidOperationException("Mapping ribbon not found.");
            ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(x => Equals(x.Header, "Mapping"));
            Pump(120);
            var apply = FindVisual<Button>(bus, b => Equals(b.ToolTip, "Apply mapping"))
                ?? throw new InvalidOperationException("Apply mapping button not found.");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, apply));
            if (model.Bench.Bus.PendingMappings.Count != 0 || !model.HasUnsavedProjectChanges)
                throw new InvalidOperationException("Explicit mapping repair was not applied.");
            string path = Path.Combine(directory, "ui-smoke-repaired.gshil");
            model.SaveProjectTo(path);
            if (Hil.Core.HilProject.FromJson(File.ReadAllText(path)).BusMappings.Single().Signal != "Radar/CRC")
                throw new InvalidOperationException("Qualified repair was not saved.");
            Console.WriteLine("[Project repair] Opened legacy project, selected a qualified signal, applied and saved.");
        }
        catch (Exception ex) { failures.Add("Legacy mapping repair: " + ex.Message); }
        finally { model.ApplyProject(new Hil.Core.HilProject(), null); }
    }

    static T? FindVisual<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        if (root is T item && predicate(item)) return item;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindVisual(VisualTreeHelper.GetChild(root, i), predicate);
            if (found != null) return found;
        }
        return null;
    }

    static string Sanitize(string text) => new(text.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());

    sealed class BindingErrorListener : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            bindingErrors++;
            Console.WriteLine("BINDING " + message);
        }
    }
}
