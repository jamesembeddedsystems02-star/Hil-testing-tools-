using System.Collections.ObjectModel;
using System.ComponentModel;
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
/// The platform runs in soft real time: every 100 ms UI tick executes five 20 ms model steps.
/// </summary>
public sealed class WorkbenchViewModel : INotifyPropertyChanged, IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised after every UI tick while the platform runs (and after resets).</summary>
    public event Action? Ticked;
    /// <summary>Raised when the platform is reset or a scenario/project is downloaded.</summary>
    public event Action? PlatformReset;
    /// <summary>Raised after a project was created or opened.</summary>
    public event Action? ProjectLoaded;

    public Bench Bench { get; } = new();
    public HilProject Project { get; private set; } = new();
    public string? ProjectPath { get; private set; }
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
    public bool IsRunning => timer.IsEnabled;
    public string RunState => timer.IsEnabled ? "RUNNING" : "STOPPED";
    public string ScenarioName => Bench.Scenario.Name;
    public string ApplicationName => Bench.ApplicationName;
    public string ProjectTitle => Project.Name + (ProjectPath is null ? " (unsaved)" : $" — {Path.GetFileName(ProjectPath)}");
    public string RecorderState => Bench.Recorder.IsRecording ? $"● REC {Bench.Recorder.Duration:F1} s" : "Recorder idle";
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
        Project.ApplyTo(Bench);
        Start = new ActionCommand(() => { if (!timer.IsEnabled) { timer.Start(); Log($"Platform running: {Bench.ApplicationName}, scenario '{Bench.Scenario.Name}'."); } RefreshAll(); });
        Stop = new ActionCommand(() => { if (timer.IsEnabled) { timer.Stop(); Log($"Platform stopped at t = {VirtualTime:F2} s."); } RefreshAll(); });
        Reset = new ActionCommand(ResetPlatform);
        Test = new ActionCommand(RunRegression);
        Export = new ActionCommand(ExportRegression);
        NewProject = new ActionCommand(() => ApplyProject(new HilProject(), null));
        OpenProject = new ActionCommand(OpenProjectDialog);
        SaveProject = new ActionCommand(() => { if (ProjectPath is null) SaveProjectDialog(); else SaveProjectTo(ProjectPath); });
        SaveProjectAs = new ActionCommand(SaveProjectDialog);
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
            for (int i = 0; i < 5; i++) Bench.Step();
            RefreshAll();
            Ticked?.Invoke();
        };
        Log("Workbench started. Virtual platform only — no physical I/O.");
        Log($"Application {Bench.ApplicationName} loaded; scenario '{Bench.Scenario.Name}'.");
    }

    public void Log(string text)
    {
        Messages.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (Messages.Count > 500) Messages.RemoveAt(Messages.Count - 1);
    }

    void ResetPlatform()
    {
        timer.Stop();
        Bench.Reset();
        Log($"Platform reset to the initial state of '{Bench.Scenario.Name}'.");
        RefreshAll();
        PlatformReset?.Invoke();
        Ticked?.Invoke();
    }

    /// <summary>ModelDesk-style download: stops the platform, loads the scenario and resets.</summary>
    public void LoadScenario(ScenarioDefinition scenario)
    {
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

    public void ApplyProject(HilProject project, string? path)
    {
        timer.Stop();
        project.ApplyTo(Bench);
        Project = project;
        ProjectPath = path;
        Log(path is null ? $"New project '{project.Name}' created." : $"Project opened: {path}");
        RefreshAll();
        ProjectLoaded?.Invoke();
        PlatformReset?.Invoke();
        Ticked?.Invoke();
    }

    /// <summary>Copies live bus settings back into the project and writes it.</summary>
    public void SaveProjectTo(string path)
    {
        Project.BusMappings = Bench.Bus.Mappings.ToList();
        Project.DbcText = Bench.Bus.Database.SourceText;
        Project.RestbusEnabled = Bench.Bus.Enabled;
        Project.Calibration = Bench.Model.Parameters;
        Ui.EnsureDirectory(path);
        File.WriteAllText(path, Project.ToJson());
        ProjectPath = path;
        Log($"Project saved: {path}");
        Notify(nameof(ProjectTitle));
    }

    void OpenProjectDialog()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Global Scalar project (*.gshil)|*.gshil|JSON (*.json)|*.json" };
        if (d.ShowDialog() != true) return;
        if (new FileInfo(d.FileName).Length > 20_000_000) throw new InvalidDataException("Project file too large.");
        ApplyProject(HilProject.FromJson(File.ReadAllText(d.FileName)), d.FileName);
    }

    void SaveProjectDialog()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Global Scalar project (*.gshil)|*.gshil", FileName = "acc-virtual-bench.gshil" };
        if (d.ShowDialog() == true) SaveProjectTo(d.FileName);
    }

    public void RunRegression()
    {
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

    void Notify([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new(name));

    public void RefreshAll()
    {
        foreach (var n in new[] { nameof(EgoKph), nameof(Gap), nameof(Accel), nameof(Mode), nameof(VirtualTime), nameof(EgoTravel), nameof(RunState),
            nameof(IsRunning), nameof(ScenarioName), nameof(ApplicationName), nameof(RecorderState), nameof(BusState), nameof(LeadKph), nameof(RadarValid),
            nameof(Collision), nameof(LeadControl), nameof(ProjectTitle) })
            Notify(n);
    }

    public void Dispose() => timer.Stop();

    sealed class ActionCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? p) => true;
        public void Execute(object? p) => Ui.Safe(action);
    }
}
