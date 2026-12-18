using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Hil.Core;
namespace Hil.Desktop;

/// <summary>
/// Shared state of the integrated workbench: one virtual platform (Bench) running the loaded application,
/// the open project, the message viewer and the commands used by all workspaces.
/// Wall time determines how many fixed virtual steps are due; bounded catch-up keeps the UI responsive.
/// </summary>
public sealed class WorkbenchViewModel : INotifyPropertyChanged, IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly Stopwatch runClock = new();
    long stepsSinceStart;
    long skippedSinceReport;
    readonly Stopwatch skipReportClock = new();
    CancellationTokenSource? liveAutomationCancellation;
    public bool LiveAutomationActive => liveAutomationCancellation is not null;
    const int MaxCatchUpSteps = 25;
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised after every UI tick while the platform runs (and after resets).</summary>
    public event Action? Ticked;
    /// <summary>Raised when the platform is reset or a scenario/project is downloaded.</summary>
    public event Action? PlatformReset;
    /// <summary>Raised after a project was created or opened.</summary>
    public event Action? ProjectLoaded;
    /// <summary>Raised after the set of calculated variables changed (variable lists must be rebuilt).</summary>
    public event Action? VariablesChanged;
    public event Action<string>? ScenarioAdded;

    public Bench Bench { get; } = new();
    public HilProject Project { get; private set; } = new();
    public string? ProjectPath { get; private set; }
    string savedProjectState;
    ApplicationConfigurationSnapshot? loadedBuildSnapshot;
    public string? LoadedApplicationBuildSha256 { get; private set; }
    int recordingArchiveFailures;
    readonly ConditionalWeakTable<RecordingData, string> archivedMeasurements = new();
    public bool RequiresUiRecovery { get; private set; }

    internal void ContainUiFailure(Exception error)
    {
        timer.Stop();
        runClock.Stop();
        liveAutomationCancellation?.Cancel();
        RequiresUiRecovery = true;
        Log("Unhandled UI error; platform stopped. " + error);
        if (Bench.Recorder.IsRecording) Bench.Recorder.Stop();
        Notify(nameof(RunState));
        Notify(nameof(IsRunning));
        Notify(nameof(RecorderState));
        Notify(nameof(RequiresUiRecovery));
    }

    void CompleteUiRecovery()
    {
        if (!RequiresUiRecovery) return;
        RequiresUiRecovery = false;
        Notify(nameof(RequiresUiRecovery));
    }
    public bool HasUnsavedProjectChanges => Project.CaptureLiveState(Bench).ToJson() != savedProjectState;
    public ObservableCollection<string> Messages { get; } = new();
    public ObservableCollection<TestResult> Results { get; } = new();

    Simulation Sim => Bench.Model;
    public double EgoKph => Sim.Current.EgoSpeed * 3.6;
    public double Gap => Sim.Current.Gap;
    public double Accel => Sim.Current.Accel;
    public double EgoTravel => Sim.EgoTravel;
    public double VirtualTime => Sim.Current.Time;
    public string Mode => Sim.Current.Mode;
    public bool Collision => Sim.Collided;
    public bool IsRunning => timer.IsEnabled || LiveAutomationActive;
    public string RunState => LiveAutomationActive ? "AUTOMATION" : timer.IsEnabled ? "RUNNING" : "STOPPED";
    public string OnlinePacingStatus { get; private set; } = "Online pacing idle";
    void SetOnlinePacingStatus(string value) { OnlinePacingStatus = value; Notify(nameof(OnlinePacingStatus)); }
    public string ScenarioName => Bench.Scenario.Name;
    public string ApplicationName => Bench.ApplicationName;
    // The application includes the immutable I/O configuration and bus mapping
    // that was present at the last successful ConfigurationDesk-style build/load.
    public string ApplicationState => !Bench.HasLoadedApplication || loadedBuildSnapshot is null
        ? "Not built"
        : IsApplicationCurrent ? (IsRunning ? "Running" : "Loaded") : "Out of date";
    public bool IsApplicationCurrent =>
        Bench.HasLoadedApplication && loadedBuildSnapshot is not null &&
        loadedBuildSnapshot.Matches(Project.Configuration, Bench.Bus);

    /// <summary>Build and load the selected signal chain into the virtual runtime.</summary>
    public BuildResult BuildAndLoadApplication(SignalChainProject chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        RequireNoLiveAutomation();
        timer.Stop();
        runClock.Stop();
        var result = Bench.LoadApplication(chain);
        if (result.Success)
        {
            loadedBuildSnapshot = new ApplicationConfigurationSnapshot(chain, Bench.Bus);
            LoadedApplicationBuildSha256 = SequenceRunner.ApplicationBuildFingerprint(chain, Bench.Bus);
            Log($"Build succeeded: {result.ApplicationFile} loaded on virtual platform; {Bench.LoadedCanInputs.Count} connected CAN input path(s).");
            PlatformReset?.Invoke();
            Ticked?.Invoke();
        }
        else
        {
            loadedBuildSnapshot = null;
            LoadedApplicationBuildSha256 = null;
            Log("Build failed; platform start requires a successful build and load.");
        }
        RefreshAll();
        return result;
    }
    public string ProjectTitle => Project.Name + (ProjectPath is null ? " (unsaved)" : $" — {Path.GetFileName(ProjectPath)}");
    public string RecorderState => Bench.Recorder.IsRecording ? $"● REC {Bench.Recorder.Duration:F1} s" : Bench.Recorder.StopNotice ?? "Recorder idle";
    public string BusState => Bench.Bus.Enabled ? $"Restbus on · {Bench.Bus.FrameCount} frames" : "Restbus off";
    public string LeadControl => Bench.ManualLeadControl || Bench.Scenario.LeadProfile.Count == 0 ? "Lead: manual" : "Lead: maneuver";
    public double LeadKph
    {
        get => Sim.LeadSpeed * 3.6;
        set { Bench.ManualLeadControl = true; Sim.LeadSpeed = Math.Clamp(value, 0, 216) / 3.6; Notify(); Notify(nameof(LeadControl)); }
    }
    /// <summary>Environment truth: radar sensor healthy (scenario faults and the CAN bus come on top).</summary>
    public bool RadarValid { get => Bench.RadarSensorOk; set { Bench.RadarSensorOk = value; Notify(); } }
    public string TestResult { get; private set; } = "Not run";

    public ICommand Start { get; }
    public ICommand Stop { get; }
    public ICommand Reset { get; }
    public ICommand Test { get; }
    public ICommand Export { get; }
    public ICommand NewProject { get; }
    public ICommand OpenProject { get; }
    public ICommand SaveProject { get; }
    public ICommand SaveProjectAs { get; }
    public ICommand StartRecording { get; }
    public ICommand StopRecording { get; }

    public WorkbenchViewModel()
    {
        Ui.ErrorSink = Log;
        // Measurements must survive a reset, project change and ordinary app exit.
        // Register before any project commands can start the virtual recorder.
        Bench.Recorder.Finished += ArchiveFinishedRecording;
        Project.ApplyTo(Bench);
        savedProjectState = Project.CaptureLiveState(Bench).ToJson();
        Start = new ActionCommand(() =>
        {
            RequireNoLiveAutomation();
            if (!timer.IsEnabled)
            {
                if (RequiresUiRecovery) throw new InvalidOperationException("Reset the virtual platform or reopen a known-good project before starting.");
                if (!IsApplicationCurrent)
                {
                    // Missing/stale application is an expected operator mistake,
                    // not a runtime exception. Log reliably for the Message Viewer.
                    Log("Start blocked: Build and load the application first in ConfigurationDesk. Edited signal chains or bus mappings require another build.");
                    RefreshAll();
                    return;
                }
                if (Bench.Bus.RepairMessage is { } repair) throw new InvalidOperationException(repair);
                if (Bench.Bus.Enabled)
                {
                    var mappingProblems = Bench.Bus.ValidateMappings(Bench.Variables).ToArray();
                    if (mappingProblems.Length > 0)
                        throw new InvalidOperationException("Cannot start: " + string.Join(" ", mappingProblems));
                }
                stepsSinceStart = 0;
                skippedSinceReport = 0;
                skipReportClock.Reset();
                runClock.Restart();
                timer.Start();
                Log($"Platform running: {Bench.ApplicationName}, scenario '{Bench.Scenario.Name}'.");
            }
            RefreshAll();
        });
        Stop = new ActionCommand(() =>
        {
            if (LiveAutomationActive) { AbortLiveAutomation(); return; }
            if (timer.IsEnabled) { timer.Stop(); Log($"Platform stopped at t = {VirtualTime:F2} s."); }
            RefreshAll();
        });
        Reset = new ActionCommand(ResetPlatform);
        Test = new ActionCommand(RunRegression);
        Export = new ActionCommand(ExportRegression);
        NewProject = new ActionCommand(NewProjectDialog);
        OpenProject = new ActionCommand(OpenProjectDialog);
        SaveProject = new ActionCommand(() => { if (ProjectPath is null) SaveProjectDialog(); else SaveProjectTo(ProjectPath); });
        SaveProjectAs = new ActionCommand(() => SaveProjectDialog());
        StartRecording = new ActionCommand(() => { Bench.Recorder.Start(); Log($"Recorder started: {Bench.Recorder.Channels.Count} variables, raster {Bench.Recorder.Downsample * 20} ms."); RefreshAll(); });
        StopRecording = new ActionCommand(() =>
        {
            if (!Bench.Recorder.IsRecording) { Log("Recorder is not running."); return; }
            var r = Bench.Recorder.Stop();
            Log($"Recorder stopped: {r.SampleCount} samples, {r.Channels.Count} variables{(Bench.Recorder.Truncated ? " (truncated at size limit)" : "")}.");
            RefreshAll();
        });
        timer.Tick += (_, _) =>
        {
            long due = (long)(runClock.Elapsed.TotalSeconds / Simulation.StepSeconds);
            // After a stall (blocked UI thread, suspended PC) only one bounded catch-up burst runs.
            // The rest of the backlog is dropped and reported, like a task overrun, instead of
            // replaying the model at several times real time until the backlog is gone.
            long backlog = due - stepsSinceStart;
            if (backlog > MaxCatchUpSteps)
            {
                long skipped = backlog - MaxCatchUpSteps;
                stepsSinceStart += skipped;
                skippedSinceReport += skipped;
                if (!skipReportClock.IsRunning || skipReportClock.Elapsed.TotalSeconds >= 5)
                {
                    Log($"Platform fell behind wall-clock time: {skippedSinceReport} step(s) ({skippedSinceReport * Simulation.StepSeconds:F2} s) not replayed. Virtual time continues without a gap; this is not hard real time.");
                    skippedSinceReport = 0;
                    skipReportClock.Restart();
                }
            }
            int count = (int)Math.Clamp(due - stepsSinceStart, 0, MaxCatchUpSteps);
            try
            {
                if (!IsApplicationCurrent)
                    throw new InvalidOperationException("Loaded application is out of date: stop and rebuild after ConfigurationDesk or Bus Manager changes.");
                for (int i = 0; i < count; i++)
                {
                    bool journalWasComplete = Bench.Events.DroppedCount == 0;
                    Bench.Step();
                    stepsSinceStart++;
                    if (Bench.Bus.MappingFault is { } fault)
                        throw new InvalidOperationException(fault);
                    if (journalWasComplete && Bench.Events.DroppedCount > 0)
                        Log("Virtual event journal reached its retention limit; older events are being dropped.");
                }
                RefreshAll();
                Ticked?.Invoke();
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or AccessViolationException))
            {
                // This boundary owns the virtual clock: on a failed model or view update,
                // stop immediately rather than keep running against a partially updated UI.
                timer.Stop();
                runClock.Stop();
                Trace.TraceError("Virtual platform tick failed: {0}", ex);
                try
                {
                    if (Bench.Recorder.IsRecording) Bench.Recorder.Stop();
                    Log($"Platform stopped at t = {VirtualTime:F2} s: {ex.Message}");
                    Notify(nameof(RunState));
                    Notify(nameof(IsRunning));
                    Notify(nameof(RecorderState));
                }
                catch (Exception reportingError) when (reportingError is not (OutOfMemoryException or AccessViolationException))
                {
                    Trace.TraceError("Virtual platform stop notification failed: {0}", reportingError);
                }
            }
        };
        Log("Workbench started. Virtual platform only — no physical I/O.");
        Log($"Application {Bench.ApplicationName} is not built yet. Open ConfigurationDesk-style workspace and Build & Load before running.");
    }

    public void Log(string text)
    {
        Messages.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (Messages.Count > 500) Messages.RemoveAt(Messages.Count - 1);
    }

    public static string MeasurementArchiveDirectory()
    {
        string? configured = Environment.GetEnvironmentVariable("GLOBALSCALAR_RECORDINGS_DIRECTORY");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlobalScalarHIL", "Recordings")
            : Path.GetFullPath(configured);
    }

    public string? ArchivedMeasurementPath(RecordingData data) =>
        archivedMeasurements.TryGetValue(data, out var path) && File.Exists(path) ? path : null;

    void ArchiveFinishedRecording(RecordingData data)
    {
        if (Bench.Recorder.StopNotice is { } notice) Log(notice + $" ({data.SampleCount} samples preserved).");
        if (data.SampleCount == 0)
        {
            Log("Recorder finished without samples; no measurement file created.");
            return;
        }
        string? temporary = null;
        try
        {
            string directory = MeasurementArchiveDirectory();
            Directory.CreateDirectory(directory);
            string fileName = $"measurement-{data.StartUtc:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.mf4";
            string target = Path.Combine(directory, fileName);
            temporary = target + ".tmp";
            // Never claim evidence exists until a complete MF4 file is published.
            File.WriteAllBytes(temporary, data.ToMf4());
            File.Move(temporary, target);
            archivedMeasurements.Add(data, target);
            Log($"Measurement archived automatically ({data.SampleCount} samples): {target}");
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or AccessViolationException))
        {
            recordingArchiveFailures++;
            Log($"WARNING: Measurement archive failed; samples remain in the Measurement Data Pool until the workbench closes. Export manually before exiting. {ex.Message}");
        }
        finally
        {
            if (temporary != null)
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    void ResetPlatform()
    {
        RequireNoLiveAutomation();
        timer.Stop();
        Bench.Reset();
        Log($"Platform reset to the initial state of '{Bench.Scenario.Name}'.");
        RefreshAll();
        PlatformReset?.Invoke();
        Ticked?.Invoke();
        CompleteUiRecovery();
    }

    public void RegisterScenario(ScenarioDefinition scenario)
    {
        scenario.Validate();
        if (Project.Scenarios.Any(s => s.Name == scenario.Name))
            throw new InvalidOperationException($"Scenario '{scenario.Name}' already exists.");
        Project.Scenarios.Add(scenario.Clone());
        ScenarioAdded?.Invoke(scenario.Name);
    }

    /// <summary>ModelDesk-style download: stops the platform, loads the scenario and resets.</summary>
    public void LoadScenario(ScenarioDefinition scenario)
    {
        RequireNoLiveAutomation();
        timer.Stop();
        Bench.LoadScenario(scenario);
        Project.ActiveScenario = scenario.Name;
        Log($"Scenario '{scenario.Name}' downloaded to the platform.");
        RefreshAll();
        PlatformReset?.Invoke();
        Ticked?.Invoke();
    }

    /// <summary>Applies the edited calibration to the platform and stores it in the project data set.</summary>
    public void Calibrate(ModelParameters parameters)
    {
        Bench.Model.Parameters = parameters;
        Project.Calibration = parameters;
    }

    /// <summary>Replaces the experiment's calculated variables (validated atomically on the live bench).</summary>
    public void ApplyCalculatedVariables(IReadOnlyList<CalculatedVariableDefinition> definitions)
    {
        RequireNoLiveAutomation();
        if (Bench.Recorder.IsRecording) throw new InvalidOperationException("Stop recording before changing calculated definitions.");
        var removed = Bench.CalculatedVariables.SelectMany(d => new[] { d.Path, d.ValidityPath })
            .Except(definitions.SelectMany(d => new[] { d.Path, d.ValidityPath }), StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var path in removed)
            if (CalculatedVariableUsers(path).FirstOrDefault() is { } user)
                throw new InvalidOperationException($"{path} is still used by {user}. Remove that use first.");
        Bench.ApplyCalculatedVariables(definitions);
        Project.CalculatedVariables = definitions.ToList();
        VariablesChanged?.Invoke();
        Log($"Calculated variables updated: {(definitions.Count == 0 ? "none" : string.Join(", ", definitions.Select(d => d.Name)))}.");
    }

    /// <summary>Where a variable path is used in the experiment (layouts, recorder, triggers, aliases, sequences, calculated variables).</summary>
    public IEnumerable<string> CalculatedVariableUsers(string path)
    {
        bool Is(string? p) => string.Equals(p, path, StringComparison.OrdinalIgnoreCase);
        string reference = "[" + path + "]";
        foreach (var i in Project.Layout)
            if (i.Variables.Any(Is) || Is(i.PlotTrigger?.Variable)) yield return $"instrument '{(string.IsNullOrWhiteSpace(i.Title) ? i.Type : i.Title)}' on layout '{i.Layout}'";
        var rec = Bench.Recorder;
        if (rec.Channels.Any(Is)) yield return "the Recorder channel list";
        if (Is(rec.Trigger?.Variable) || Is(rec.StopTrigger?.Variable)) yield return "a Recorder trigger";
        foreach (var application in Project.Applications)
        {
            foreach (var task in application.ObserverTasks)
                if (Is(task.MonitorVariable)) yield return $"observer task '{task.Name}' in application '{application.ApplicationName}'";
            foreach (var port in application.Ports)
                if (Is(port.Variable)) yield return $"model port '{port.Name}' in application '{application.ApplicationName}'";
        }
        int row = 0;
        foreach (var mapping in Bench.Bus.ConfiguredMappings())
        {
            row++;
            if (Is(mapping.Variable)) yield return $"bus mapping #{row} ('{mapping.Signal}')";
        }
        foreach (var (alias, target) in Project.AutomationAliases) if (Is(target)) yield return $"Automation alias ${alias}";
        foreach (var s in Project.Sequences)
            if (s.Blocks.Any(b => Is(b?.Variable)) || (s.TriggeredCapture is { } c && (c.Channels.Any(Is) || Is(c.Start?.Variable) || Is(c.Stop?.Variable))))
                yield return $"sequence '{s.Name}'";
        foreach (var d in Bench.CalculatedVariables)
            if (!Is(d.Path) && d.Expression.Contains(reference, StringComparison.OrdinalIgnoreCase)) yield return $"calculated variable '{d.Name}'";
    }

    public void ApplyProject(HilProject project, string? path)
    {
        RequireNoLiveAutomation();
        timer.Stop();
        // Capture the outgoing project's completed measurement in its original
        // data-pool session before ProjectLoaded switches the active project filter.
        if (Bench.Recorder.IsRecording) Bench.Recorder.Stop();
        Ticked?.Invoke();
        project.ApplyTo(Bench, allowLegacyBusRepair: true);
        Project = project;
        loadedBuildSnapshot = null;
            LoadedApplicationBuildSha256 = null;
        ProjectPath = path;
        savedProjectState = Project.CaptureLiveState(Bench).ToJson();
        Results.Clear();
        TestResult = "Not run";
        Notify(nameof(TestResult));
        Log(path is null ? $"New project '{project.Name}' created." : $"Project opened: {path}");
        foreach (var warning in Bench.Bus.Database.Warnings) Log("DBC: " + warning);
        if (Bench.Bus.RepairMessage is { } repair)
        {
            Log(repair);
            foreach (var pending in Bench.Bus.PendingMappings)
                Log($"Mapping #{pending.Index + 1}: '{pending.Mapping.Signal}' → '{pending.Mapping.Variable}'. " +
                    (pending.Quarantined ? "Quarantined; explicitly remove this row in Signal mapping." :
                        $"Choose {string.Join(" or ", pending.Candidates)}."));
        }
        RefreshAll();
        ProjectLoaded?.Invoke();
        PlatformReset?.Invoke();
        Ticked?.Invoke();
        CompleteUiRecovery();
    }

    /// <summary>Copies live bus settings back into the project and writes it.</summary>
    public void SaveProjectTo(string path)
    {
        var snapshot = Project.CaptureLiveState(Bench);
        snapshot.SaveAtomic(path);
        Project.BusMappings = snapshot.BusMappings;
        Project.BusAliveCounters = snapshot.BusAliveCounters;
        Project.DbcText = snapshot.DbcText;
        Project.RestbusEnabled = snapshot.RestbusEnabled;
        Project.Calibration = snapshot.Calibration;
        savedProjectState = snapshot.ToJson();
        ProjectPath = path;
        Log($"Project saved: {path}");
        Notify(nameof(ProjectTitle));
    }

    void NewProjectDialog()
    {
        RequireNoLiveAutomation();
        var name = new System.Windows.Controls.TextBox { Text = "New HIL project", MinWidth = 240 };
        var template = new System.Windows.Controls.ComboBox { ItemsSource = new[] { "Blank virtual rack", "ACC training template" }, SelectedIndex = 0 };
        var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(Ui.Form(("Project name", name), ("Template", template)));
        var dialog = new Window { Title = "Create HIL project", Width = 450, SizeToContent = SizeToContent.Height, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Application.Current.MainWindow };
        HilProject? candidate = null;
        panel.Children.Add(Ui.Small("Create project", () => { string n = SignalChainProject.RequireName(name.Text); candidate = template.SelectedIndex == 0 ? HilProject.Blank(n) : new HilProject { Name = n }; dialog.DialogResult = true; }));
        if (dialog.ShowDialog() == true && candidate is not null && ConfirmProjectChange()) ApplyProject(candidate, null);
    }

    public void SelectApplication(SignalChainProject app)
    {
        RequireNoLiveAutomation();
        if (ReferenceEquals(app, Project.Configuration)) return;
        timer.Stop(); runClock.Stop();
        if (Bench.Recorder.IsRecording) Bench.Recorder.Stop();
        Project.SelectApplication(app);
        Bench.UnloadApplication(); loadedBuildSnapshot = null; LoadedApplicationBuildSha256 = null;
        Bench.ApplicationName = app.ApplicationName;
        Bench.LoadObserverTasks(new VirtualTaskSchedule(app.ObserverTasks)); Bench.Reset();
        Log($"Selected application {app.ApplicationName}; build and load required.");
        RefreshAll(); PlatformReset?.Invoke(); Ticked?.Invoke();
    }

    void OpenProjectDialog()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Global Scalar project (*.gshil)|*.gshil|JSON (*.json)|*.json" };
        if (d.ShowDialog() != true) return;
        if (new FileInfo(d.FileName).Length > 20_000_000) throw new InvalidDataException("Project file too large.");
        var project = HilProject.FromJson(File.ReadAllText(d.FileName));
        // Check the incoming project before prompting or changing the live bench.
        project.ApplyTo(new Bench(), allowLegacyBusRepair: true);
        if (ConfirmProjectChange()) ApplyProject(project, d.FileName);
    }

    bool SaveProjectDialog()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Global Scalar project (*.gshil)|*.gshil", FileName = "acc-virtual-bench.gshil" };
        if (d.ShowDialog() != true) return false;
        SaveProjectTo(d.FileName);
        return true;
    }

    internal bool ConfirmProjectChange(bool closing = false)
    {
        if (LiveAutomationActive) { Log("Abort the running Automation sequence before switching or closing the project."); return false; }
        if (closing)
        {
            if (Bench.Recorder.IsRecording)
            {
                Bench.Recorder.Stop();
                RefreshAll();
                Ticked?.Invoke();
            }
            if (recordingArchiveFailures > 0)
            {
                var confirm = MessageBox.Show(
                    $"{recordingArchiveFailures} recording(s) could not be archived automatically. Export them from Measurement Data Pool before closing.\n\nClose and risk losing unexported data?",
                    "Unarchived measurement evidence", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return false;
            }
        }
        if (!HasUnsavedProjectChanges) return true;
        var choice = MessageBox.Show(
            $"Save changes to '{Project.Name}' before {(closing ? "closing the workbench" : "switching projects")}?\n\nYes: Save. No: Discard changes. Cancel: Keep this project.",
            "Unsaved project changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (choice == MessageBoxResult.No) return true;
        if (choice != MessageBoxResult.Yes) return false;
        if (ProjectPath is null) return SaveProjectDialog();
        SaveProjectTo(ProjectPath);
        return true;
    }

    public void RunRegression()
    {
        RequireNoLiveAutomation();
        Results.Clear();
        foreach (var result in VirtualTestSuite.Run()) Results.Add(result);
        TestResult = $"{Results.Count(r => r.Passed)}/{Results.Count} passed (virtual model only)";
        Notify(nameof(TestResult));
        Log("Regression suite: " + TestResult);
    }

    void ExportRegression()
    {
        if (Results.Count == 0) { Log("Run the regression suite before exporting."); return; }
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV report (*.csv)|*.csv", FileName = "virtual-results.csv" };
        if (dialog.ShowDialog() != true) return;
        File.WriteAllText(dialog.FileName, VirtualTestSuite.ToCsv(Results));
        Log($"Regression results exported: {dialog.FileName}");
    }

    public void RequireNoLiveAutomation()
    {
        if (LiveAutomationActive)
            throw new InvalidOperationException("A sequence owns the platform clock. Abort it before changing the application or scenario.");
    }

    public void AbortLiveAutomation()
    {
        if (liveAutomationCancellation is null) return;
        liveAutomationCancellation.Cancel();
        Log("Automation abort requested.");
    }

    /// <summary>Serial UI-thread ownership of the existing virtual bench.
    /// The ordinary platform timer is stopped; cooperative pacing is not real-time scheduling.</summary>
    public Task<SequenceResult> RunLiveAutomationAsync(TestSequence sequence, bool recordMeasurement, bool paced = true)
    {
        // WPF owns the shared bench, recorder, observable collections and all subscribers.
        // Routed events raised by an STA test or other host can enter with no current
        // SynchronizationContext. Install the owning dispatcher context for the async
        // call, then restore the caller's context. All awaited continuations in the
        // core runner consequently return to the owning dispatcher, including cleanup.
        var dispatcher = timer.Dispatcher;
        if (!dispatcher.CheckAccess())
            return dispatcher.InvokeAsync(() => RunLiveAutomationAsync(sequence, recordMeasurement, paced)).Task.Unwrap();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            return RunLiveAutomationCoreAsync(sequence, recordMeasurement, paced);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    async Task<SequenceResult> RunLiveAutomationCoreAsync(TestSequence sequence, bool recordMeasurement, bool paced)
    {
        timer.Dispatcher.VerifyAccess();
        RequireNoLiveAutomation();
        if (RequiresUiRecovery || !IsApplicationCurrent)
            throw new InvalidOperationException("Build and load a healthy, current application first.");
        if (Bench.Recorder.IsRecording)
            throw new InvalidOperationException("Stop the existing recording first; the explicit scenario download resets it.");
        if (sequence.Blocks.FirstOrDefault()?.Kind != BlockKind.LoadScenario)
            throw new InvalidOperationException("Run on platform requires an explicit first Load scenario block.");
        timer.Stop();
        runClock.Stop();
        using var cancellation = new CancellationTokenSource();
        liveAutomationCancellation = cancellation;
        long steps = 0;
        var pacingClock = new Stopwatch();
        double maxLagMs = 0;
        long overruns = 0;
        OnlinePacingEvidence? completedPacing = null;
        bool startedMeasurement = false;
        SetOnlinePacingStatus(paced ? "Online pacing: starting" : "Online execution: unpaced");
        Log($"Automation owns the shared virtual platform: {sequence.Name}.");
        RefreshAll();
        try
        {
            async Task Update(bool scenarioLoaded)
            {
                timer.Dispatcher.VerifyAccess();
                if (scenarioLoaded)
                {
                    PlatformReset?.Invoke();
                    if (recordMeasurement && !Bench.Recorder.IsRecording)
                    {
                        Bench.Recorder.Start();
                        startedMeasurement = true;
                    }
                }
                if (!scenarioLoaded) steps++;
                if (scenarioLoaded || steps % 5 == 0)
                {
                    RefreshAll();
                    Ticked?.Invoke();
                }
                if (paced)
                {
                    if (!pacingClock.IsRunning) pacingClock.Start();
                    double deadlineMs = steps * Simulation.StepMilliseconds;
                    double remainingMs = deadlineMs - pacingClock.Elapsed.TotalMilliseconds;
                    if (remainingMs > 0)
                        await Task.Delay(TimeSpan.FromMilliseconds(remainingMs), cancellation.Token);
                    else if (scenarioLoaded || steps % 5 == 0)
                        await Task.Delay(1, cancellation.Token); // keep abort/UI responsive when behind
                    double lag = Math.Max(0, pacingClock.Elapsed.TotalMilliseconds - deadlineMs);
                    if (!scenarioLoaded)
                    {
                        maxLagMs = Math.Max(maxLagMs, lag);
                        if (lag > Simulation.StepMilliseconds) overruns++;
                    }
                    if (scenarioLoaded || steps % 5 == 0)
                        SetOnlinePacingStatus($"Online lag {lag:F1} ms · overruns {overruns}/{steps}");
                }
                timer.Dispatcher.VerifyAccess();
                if (!IsApplicationCurrent)
                    throw new InvalidOperationException("Application configuration changed during the live run; evidence cannot continue.");
                cancellation.Token.ThrowIfCancellationRequested();
            }
            var result = await SequenceRunner.RunOnPlatformAsync(sequence, Bench, Project.Configuration, Project.Scenarios,
                Project.AutomationAliases, Update, cancellation.Token);
            foreach (var warning in result.ResidualElectricalFaults) Log(warning);
            if (paced && pacingClock.IsRunning)
            {
                pacingClock.Stop();
                completedPacing = new(steps, steps * Simulation.StepSeconds, pacingClock.Elapsed.TotalSeconds, maxLagMs, overruns);
                return result with { Pacing = completedPacing };
            }
            return result;
        }
        finally
        {
            try
            {
                if (startedMeasurement && Bench.Recorder.IsRecording) Bench.Recorder.Stop();
            }
            finally
            {
                timer.Dispatcher.VerifyAccess();
                liveAutomationCancellation = null;
                if (completedPacing is { } timing)
                {
                    Log(timing.Describe());
                    SetOnlinePacingStatus($"Last online lag {timing.FinalLagMilliseconds:F1} ms · overruns {timing.OverrunSteps}/{timing.Steps}");
                }
                else SetOnlinePacingStatus("Online pacing idle");
                Log($"Automation released platform clock at t={VirtualTime:F2} s.");
                RefreshAll();
                Ticked?.Invoke();
            }
        }
    }

    void Notify([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new(name));

    public void RefreshAll()
    {
        foreach (var n in new[] { nameof(EgoKph), nameof(Gap), nameof(Accel), nameof(Mode), nameof(VirtualTime), nameof(EgoTravel), nameof(RunState),
            nameof(IsRunning), nameof(ScenarioName), nameof(ApplicationName), nameof(ApplicationState), nameof(RecorderState), nameof(BusState), nameof(LeadKph), nameof(RadarValid),
            nameof(Collision), nameof(LeadControl), nameof(ProjectTitle) })
            Notify(n);
    }

    public void Dispose()
    {
        liveAutomationCancellation?.Cancel();
        timer.Stop();
        if (Bench.Recorder.IsRecording) Bench.Recorder.Stop();
        Bench.Recorder.Finished -= ArchiveFinishedRecording;
    }

    sealed class ActionCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? p) => true;
        public void Execute(object? p) => Ui.Safe(action);
    }
}
