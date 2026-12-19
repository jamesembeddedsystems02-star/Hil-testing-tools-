using System.Text.Json;
using System.Text.Json.Serialization;
using Hil.Core.Bus;

namespace Hil.Core;

/// <summary>
/// Instrument on a measurement layout (ControlDesk-style). X/Y = position on the layout canvas (-1 = auto);
/// Layout = name of the layout (document tab) it belongs to; YMin/YMax = fixed plotter axis (null = automatic).
/// </summary>
public sealed record InstrumentSpec(string Type, IReadOnlyList<string> Variables, string Title = "", double X = -1, double Y = -1,
    string Layout = "Layout 1", double? YMin = null, double? YMax = null, IReadOnlyList<PlotTraceStyle?>? TraceStyles = null, int PlotRasterMs = 20, PlotTriggerSettings? PlotTrigger = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BusTarget = null);

public sealed record PlotTraceStyle(string Color = "Auto", string Pattern = "Solid");

/// <summary>
/// One project file (*.gshil) holding the whole experiment, like a dSPACE project/experiment:
/// configuration (signal chain), bus configuration, scenarios, test sequences, layout and calibration data set.
/// </summary>
public sealed class HilProject
{
    public const int FormatVersion = 1;
    public static readonly string[] InstrumentTypes = { "Time Plotter", "XY Plotter", "Index Plotter", "Multistate Display", "Display", "Gauge", "Slider", "Check Button", "Lamp", "Table Editor", "Bus Message Switch", "Bus Signal Override" };
    public static bool IsBusInstrument(string type) => type is "Bus Message Switch" or "Bus Signal Override";

    public int Version { get; set; } = FormatVersion;
    public string Name { get; set; } = "ACC virtual bench";
    public SignalChainProject Configuration { get; set; } = SignalChainProject.Default();
    // Inactive application configurations share project-level model, bus and calibration; only one is loaded at a time.
    public List<SignalChainProject> AdditionalApplications { get; set; } = new();
    [JsonIgnore]
    public IEnumerable<SignalChainProject> Applications => new[] { Configuration }.Concat(AdditionalApplications);
    public static HilProject Blank(string name) => new()
    {
        Name = SignalChainProject.RequireName(name), Configuration = SignalChainProject.Blank("Application_1"),
        BusMappings = [], RestbusEnabled = false, Sequences = [], Layout = [],
        Scenarios = [ScenarioLibrary.Default], ActiveScenario = ScenarioLibrary.Default.Name
    };
    public void AddApplication(SignalChainProject app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.ApplicationName = SignalChainProject.RequireName(app.ApplicationName);
        if (Applications.Any(a => a.ApplicationName.Equals(app.ApplicationName, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("An application with that name already exists.");
        AdditionalApplications.Add(app);
    }
    public void SelectApplication(SignalChainProject app)
    {
        if (ReferenceEquals(app, Configuration)) return;
        int i = AdditionalApplications.IndexOf(app);
        if (i < 0) throw new ArgumentException("Application is not in this project.");
        AdditionalApplications[i] = Configuration; Configuration = app;
    }
    public void RemoveInactiveApplication(SignalChainProject app)
    {
        if (!AdditionalApplications.Remove(app)) throw new ArgumentException("Select another application before removing the active one.");
    }
    public string DbcText { get; set; } = DbcDatabase.SampleDbc;
    public List<AliveCounterConfig>? BusAliveCounters { get; set; }
    /// <summary>Nodes of the matrix that are real ECUs under test (their frames are Rx); null = matrix default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? BusEcusUnderTest { get; set; }
    public List<SignalMapping> BusMappings { get; set; } = VirtualCanBus.DefaultMappings().ToList();
    public bool RestbusEnabled { get; set; } = true;
    /// <summary>Bus Navigator run-time manipulation (experiment state, not bus configuration); null = none.</summary>
    public BusNavigatorState? BusNavigator { get; set; }
    public List<ScenarioDefinition> Scenarios { get; set; } = ScenarioLibrary.BuiltIn().ToList();
    public string ActiveScenario { get; set; } = ScenarioLibrary.Default.Name;
    public List<TestSequence> Sequences { get; set; } = SequenceRunner.BuiltIn().ToList();
    public Dictionary<string, string> AutomationAliases { get; set; } = new(StringComparer.Ordinal);
    /// <summary>ControlDesk-style calculated variables of the experiment (optional in older project files).</summary>
    public List<CalculatedVariableDefinition> CalculatedVariables { get; set; } = new();
    public List<InstrumentSpec> Layout { get; set; } = DefaultLayout();
    public ModelParameters Calibration { get; set; } = ModelParameters.Reference;

    public static List<InstrumentSpec> DefaultLayout() => new List<InstrumentSpec>()
    {
        new("Time Plotter", new[] { "Plant/EgoSpeed", "Environment/LeadSpeed" }, "Speeds", 10, 10),
        new("Time Plotter", new[] { "Environment/Gap", "Sensor/Radar/ObjDistance" }, "Distance to lead / tracked object", 510, 10),
        new("Gauge", new[] { "Plant/EgoSpeed" }, "", 10, 260),
        new("Display", new[] { "ACC/AccelRequest" }, "", 230, 260),
        new("Display", new[] { "ACC/Mode" }, "", 230, 370),
        new("Lamp", new[] { "ACC/AebActive" }, "", 430, 260),
        new("Display", new[] { "Sensor/Radar/TTC" }, "", 430, 350),
        new("Slider", new[] { "Environment/LeadSpeed" }, "", 630, 260),
        new("Check Button", new[] { "Environment/RadarSensorOk" }, "", 630, 370),
    }.Concat(VehicleEcuSimulation.DashboardLayouts()).Concat(TableEditorLayout()).ToList();

    /// <summary>"Calibration tables" layout with one Table Editor per CURVE / MAP.</summary>
    public static IEnumerable<InstrumentSpec> TableEditorLayout() => Bench.CalibrationTables.Select((t, i) =>
        new InstrumentSpec("Table Editor", t.ValuePathsFlat.ToList(), t.Name, 10, 10 + i * 170, "Calibration tables"));

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Writes the project through a sibling temporary file before replacing the target.</summary>
    public void SaveAtomic(string path)
    {
        var destination = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Project path has no parent directory.", nameof(path));
        // Serialize before creating the temporary file or touching the previous project.
        var json = ToJson();
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".gshil-{Guid.NewGuid():N}.tmp");
        bool ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                using (var writer = new StreamWriter(stream, leaveOpen: true))
                    writer.Write(json);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(destination))
                File.Replace(temporary, destination, destinationBackupFileName: null);
            else
                File.Move(temporary, destination);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (IOException) { /* Preserve the original save error. */ }
                catch (UnauthorizedAccessException) { /* Preserve the original save error. */ }
            }
        }
    }

    public static HilProject FromJson(string json)
    {
        // Recognize native projects explicitly: unrelated JSON used to deserialize to a
        // fully populated default project because every property has an initializer.
        using var document = JsonImport.Parse(json, "Project file");
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(nameof(Version), out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var format))
            throw new InvalidDataException("Not a Global Scalar HIL project: missing integer Version.");
        if (format != FormatVersion)
            throw new InvalidDataException($"Project format {format} is not supported ({FormatVersion}).");
        foreach (var (name, kind) in new (string, JsonValueKind)[]
        {
            (nameof(Name), JsonValueKind.String), (nameof(Configuration), JsonValueKind.Object),
            (nameof(DbcText), JsonValueKind.String), (nameof(BusMappings), JsonValueKind.Array),
            (nameof(Scenarios), JsonValueKind.Array), (nameof(ActiveScenario), JsonValueKind.String),
            (nameof(Sequences), JsonValueKind.Array), (nameof(Layout), JsonValueKind.Array),
            (nameof(Calibration), JsonValueKind.Object)
        })
        {
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != kind)
                throw new InvalidDataException($"Not a Global Scalar HIL project: missing or invalid {name}.");
        }
        if (!root.TryGetProperty(nameof(RestbusEnabled), out var enabled)
            || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Not a Global Scalar HIL project: missing or invalid RestbusEnabled.");
        if (root.TryGetProperty(nameof(AutomationAliases), out var aliasElement))
        {
            if (aliasElement.ValueKind != JsonValueKind.Object ||
                aliasElement.EnumerateObject().Any(x => x.Value.ValueKind != JsonValueKind.String) ||
                aliasElement.EnumerateObject().GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new InvalidDataException("AutomationAliases needs unique alias names and string variable paths.");
        }
        var p = JsonImport.Deserialize<HilProject>(root, Json, "Project file") ?? throw new InvalidDataException("Empty project file.");
        p.ValidateReadableContent();
        if (AutomationVariableAliases.Validate(p.AutomationAliases) is { } aliasProblem)
            throw new InvalidDataException(aliasProblem);
        var bus = new VirtualCanBus(DbcDatabase.Parse(p.DbcText), p.BusMappings);
        bus.ConfigureAliveCounters(p.BusAliveCounters);
        bus.ConfigureEcusUnderTest(p.BusEcusUnderTest);
        return p;
    }

    /// <summary>Reject structurally unreadable data before applying anything to the live bench.
    /// A work-in-progress sequence (for example, an unclosed If) can still be saved and repaired.</summary>
    void ValidateReadableContent()
    {
        if (Name == null || DbcText == null || ActiveScenario == null || Configuration == null || Calibration == null)
            throw new InvalidDataException("A required project field is missing.");
        if (BusMappings == null || Scenarios == null || Sequences == null || Layout == null || CalculatedVariables == null)
            throw new InvalidDataException("A required project list is missing.");
        try { CalculatedVariableDefinition.ValidateList(CalculatedVariables); }
        catch (ArgumentException ex) { throw new InvalidDataException(ex.Message, ex); }
        if (AdditionalApplications is null || AdditionalApplications.Count > 64 || AdditionalApplications.Any(a => a is null) ||
            Applications.Select(a => a.ApplicationName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != AdditionalApplications.Count + 1)
            throw new InvalidDataException("Application list is missing, too large or has duplicate names.");
        foreach (var app in Applications)
        {
            if (app.ObserverTasks is null) throw new InvalidDataException("Configuration is missing its observer task list.");
            _ = new VirtualTaskSchedule(app.ObserverTasks);
            if (app.PowerSupply is null) throw new InvalidDataException("Configuration has missing power settings.");
            try { app.PowerSupply.Validate(); } catch (ArgumentException ex) { throw new InvalidDataException(ex.Message, ex); }
            if (app.Devices == null || app.Functions == null || app.Ports == null || app.InstalledBoards == null ||
                app.Devices.Any(d => d == null || d.Pins == null || d.Pins.Any(string.IsNullOrWhiteSpace)) ||
                app.Functions.Any(f => f == null) || app.Ports.Any(p => p == null))
                throw new InvalidDataException("Configuration contains a missing device, pin, function, board or model port.");
        }
        Calibration.Validate();
        for (int i = 0; i < Scenarios.Count; i++)
        {
            if (Scenarios[i] is not { } scenario)
                throw new InvalidDataException($"Scenario #{i + 1} is missing.");
            scenario.Validate();
        }
        if (Scenarios.GroupBy(s => s.Name).Any(g => g.Count() > 1))
            throw new InvalidDataException("Duplicate scenario names.");
        for (int i = 0; i < Sequences.Count; i++)
        {
            var sequence = Sequences[i];
            if (sequence == null || string.IsNullOrWhiteSpace(sequence.Name) || sequence.Blocks == null)
                throw new InvalidDataException($"Sequence #{i + 1} is missing its name or block list.");
            try { sequence.TriggeredCapture?.ValidateShape(); }
            catch (ArgumentException ex) { throw new InvalidDataException($"Sequence '{sequence.Name}': {ex.Message}", ex); }
            if (sequence.Blocks.Any(b => b == null))
                throw new InvalidDataException($"Sequence '{sequence.Name}' contains a missing block.");
        }
        for (int i = 0; i < Layout.Count; i++)
        {
            var instrument = Layout[i];
            if (instrument == null || !InstrumentTypes.Contains(instrument.Type) ||
                string.IsNullOrWhiteSpace(instrument.Layout) ||
                instrument.Variables == null ||
                (IsBusInstrument(instrument.Type) ? instrument.Variables.Count != 0 || string.IsNullOrWhiteSpace(instrument.BusTarget) : instrument.Variables.Count == 0 || instrument.BusTarget != null) ||
                instrument.Variables.Any(string.IsNullOrWhiteSpace) ||
                (instrument.Type == "XY Plotter" && instrument.Variables.Count != 2) ||
                (instrument.Type is ("Index Plotter" or "Multistate Display") && instrument.Variables.Count != 1))
                throw new InvalidDataException($"Measurement instrument #{i + 1} is missing its type, layout, or variables.");
            if (instrument.Type == "Time Plotter")
            {
                if (instrument.Variables.Count > 4 || !VirtualPlotBuffer.Rasters.Contains(instrument.PlotRasterMs))
                    throw new InvalidDataException($"Measurement plotter #{i + 1} has invalid signals or leading raster.");
                try { instrument.PlotTrigger?.Validate(); }
                catch (ArgumentException ex) { throw new InvalidDataException($"Measurement plotter #{i + 1}: {ex.Message}", ex); }
            }
            else if (instrument.PlotTrigger is not null)
                throw new InvalidDataException($"Measurement instrument #{i + 1}: display triggers require a Time Plotter.");
            if (instrument.Type == "Table Editor" &&
                (Bench.FindTable(instrument.Variables[0]) is not { } table ||
                 !instrument.Variables.SequenceEqual(table.ValuePathsFlat, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Measurement instrument #{i + 1}: a Table Editor must list every value point of one calibration table.");
        }
    }

    /// <summary>Snapshot the serialized state without mutating the live project or platform.</summary>
    public HilProject CaptureLiveState(Bench bench)
    {
        var snapshot = (HilProject)MemberwiseClone();
        snapshot.BusAliveCounters = bench.Bus.ConfiguredAliveCounters();
        snapshot.BusEcusUnderTest = bench.Bus.ConfiguredEcusUnderTest();
        snapshot.BusMappings = bench.Bus.ConfiguredMappings();
        snapshot.DbcText = bench.Bus.Database.SourceText;
        snapshot.RestbusEnabled = bench.Bus.Enabled;
        snapshot.BusNavigator = BusNavigatorState.Capture(bench.Bus);
        snapshot.Calibration = bench.Model.Parameters;
        snapshot.AutomationAliases = new(AutomationAliases, StringComparer.Ordinal);
        snapshot.CalculatedVariables = new(CalculatedVariables);
        return snapshot;
    }

    /// <summary>Applies configuration, bus setup, calibration and active scenario to a platform.</summary>
    public void ApplyTo(Bench bench, bool allowLegacyBusRepair = false)
    {
        ArgumentNullException.ThrowIfNull(bench);
        ValidateReadableContent();
        // Validate calculated variables, plot triggers and aliases on a scratch platform first, so an
        // invalid project never leaves the live bench half applied.
        var scratch = new Bench();
        try { scratch.ApplyCalculatedVariables(CalculatedVariables); }
        catch (ArgumentException ex) { throw new InvalidDataException(ex.Message, ex); }
        foreach (var instrument in Layout)
            if (instrument.PlotTrigger is { } trigger)
                try { trigger.Validate(scratch.Variables); }
                catch (ArgumentException ex) { throw new InvalidDataException(ex.Message, ex); }
        if (AutomationAliases is null) throw new InvalidDataException("Project is missing its Automation alias map.");
        if (AutomationVariableAliases.Validate(AutomationAliases, scratch.Variables) is { } aliasProblem)
            throw new InvalidDataException(aliasProblem);
        var database = DbcDatabase.Parse(DbcText);
        var active = new List<SignalMapping>();
        var pending = new List<PendingBusMapping>();
        for (int index = 0; index < BusMappings.Count; index++)
        {
            var mapping = BusMappings[index];
            if (allowLegacyBusRepair && mapping?.Signal is { Length: > 0 } skipped &&
                database.IsQuarantinedSignal(skipped))
            {
                pending.Add(new PendingBusMapping(index, mapping, [], Quarantined: true));
                continue;
            }
            if (allowLegacyBusRepair && mapping?.Signal is { Length: > 0 } legacy &&
                !legacy.Contains('/') && database.FindSignal(legacy) is null)
            {
                var candidates = database.AllSignals.Where(s => s.Name == legacy)
                    .Select(VirtualCanBus.SignalKey).Distinct(StringComparer.Ordinal).ToArray();
                if (candidates.Length > 1)
                {
                    // Check non-identity fields independently; candidate conflicts are validated after selection.
                    var replacement = mapping with { Signal = candidates[0] };
                    var repairErrors = new VirtualCanBus(database, [replacement]).ValidateMappings(scratch.Variables).ToArray();
                    if (repairErrors.Length > 0) throw new InvalidDataException(string.Join(" ", repairErrors));
                    pending.Add(new PendingBusMapping(index, mapping, candidates));
                    continue;
                }
            }
            active.Add(mapping!);
        }
        var candidateBus = new VirtualCanBus(database, active);
        candidateBus.ConfigureAliveCounters(BusAliveCounters);
        candidateBus.ConfigureEcusUnderTest(BusEcusUnderTest);
        var problems = candidateBus.ValidateMappings(scratch.Variables).ToArray();
        if (problems.Length > 0) throw new InvalidDataException(string.Join(" ", problems));
        if (BusNavigator?.Validate(database) is { } navigatorProblem) throw new InvalidDataException(navigatorProblem);
        // The previous project's application must not remain runnable after a
        // different signal chain and communication matrix are applied.
        bench.UnloadApplication();
        bench.Bus.Load(database, active, pending);
        bench.Bus.ConfigureAliveCounters(BusAliveCounters);
        bench.Bus.ConfigureEcusUnderTest(BusEcusUnderTest);
        bench.Bus.Enabled = RestbusEnabled;
        BusNavigator?.ApplyTo(bench.Bus);
        bench.Model.Parameters = Calibration;
        bench.ApplyCalculatedVariables(CalculatedVariables);
        bench.LoadObserverTasks(new VirtualTaskSchedule(Configuration.ObserverTasks));
        bench.ApplicationName = Configuration.ApplicationName;
        bench.LoadScenario(Scenarios.FirstOrDefault(s => s.Name == ActiveScenario) ?? Scenarios.FirstOrDefault() ?? ScenarioLibrary.Default);
    }
}
