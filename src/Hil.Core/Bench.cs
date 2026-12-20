using Hil.Core.Bus;

namespace Hil.Core;

/// <summary>
/// The virtual platform running the real-time application (comparable to a VEOS/SCALEXIO simulation):
/// ACC/AEB model + plant, scenario player (ModelDesk), virtual CAN restbus (Bus Manager),
/// variable access port (XIL MAPort) and recorder (ControlDesk). One step = 20 ms virtual time.
/// Execution order per step: scenario → sensor truth → bus cycle → model step → recorder.
/// </summary>
public sealed class Bench
{
    public const string RadarValidityInput = "ACC/RadarValidIn";
    public VirtualTaskSchedule ObserverTasks { get; private set; } = new([]);
    // Null denotes a standalone test bench without an installed application. A
    // loaded desktop application restricts CAN writes to its connected input ports.
    HashSet<string>? applicationCanInputs;
    HashSet<string>? applicationCanOutputs;
    (string Path, double Value)[] simulatedInputs = [];
    bool simulatedRadarInput;
    bool simulatedRadarCommand = true;
    public IReadOnlyCollection<string> LoadedCanOutputs => applicationCanOutputs?.ToArray() ?? Array.Empty<string>();
    public bool HasLoadedApplication => applicationCanInputs != null;
    public IReadOnlyCollection<string> LoadedCanInputs =>
        applicationCanInputs?.ToArray() ?? Array.Empty<string>();

    /// <summary>Validate, snapshot and load the virtual signal-chain application.</summary>
    public BuildResult LoadApplication(SignalChainProject configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var result = configuration.Build(Variables);
        if (!result.Success) return result;
        // Snapshot the editor; later property changes must never silently alter
        // what the running model receives until the next explicit build/load.
        var compiled = SignalChainProject.FromJson(configuration.ToJson());
        var inputPorts = compiled.Ports.Where(p => p.Direction == "In")
            .ToDictionary(p => p.Name, StringComparer.Ordinal);
        var connectedInputs = compiled.Functions
            .Where(f => f.Direction == "In" && f.Type == "CAN" &&
                inputPorts.ContainsKey(f.ModelPort) && (!compiled.StrictCanOutputRoutes || !string.IsNullOrWhiteSpace(f.DevicePin)))
            .Select(f => inputPorts[f.ModelPort].Variable)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        IoRack.Compile(compiled, Variables);
        PowerSupply.Configure(compiled.PowerSupply);
        simulatedInputs = compiled.Functions.Where(f => f.SimulatedIo && f.Direction == "In")
            .Select(f => (inputPorts[f.ModelPort].Variable, f.InitialModelValue)).ToArray();
        simulatedRadarInput = simulatedInputs.Any(p => p.Path.Equals(RadarValidityInput, StringComparison.OrdinalIgnoreCase));
        applicationCanInputs = connectedInputs;
        applicationCanOutputs = compiled.StrictCanOutputRoutes ? compiled.Functions
            .Where(f => f.Direction == "Out" && f.Type == "CAN" && !string.IsNullOrWhiteSpace(f.DevicePin))
            .Select(f => compiled.Ports.FirstOrDefault(p => p.Name == f.ModelPort && p.Direction == "Out"))
            .OfType<ModelPort>().Select(p => p.Variable).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        LoadObserverTasks(new VirtualTaskSchedule(compiled.ObserverTasks, Variables));
        ApplicationName = compiled.ApplicationName;
        Reset();
        return result;
    }

    /// <summary>Project changes invalidate the old loaded application.</summary>
    public void UnloadApplication()
    {
        applicationCanInputs = null; applicationCanOutputs = null;
        simulatedInputs = []; simulatedRadarInput = false;
        IoRack.Unload();
        PowerSupply.Release(Variables); PowerSupply.Configure(new()); PowerSupply.Reset();
        // Unloaded applications must not continue executing their old observer tasks.
        LoadObserverTasks(new VirtualTaskSchedule([]));
    }
    public void LoadObserverTasks(VirtualTaskSchedule schedule)
    {
        ObserverTasks = schedule ?? throw new ArgumentNullException(nameof(schedule));
        ObserverTasks.Reset();
    }

    readonly HashSet<SpeedSegment> releasedLeadConditions = new(ReferenceEqualityComparer.Instance);
    public Simulation Model { get; } = new();
    public VehicleEcuSimulation VehicleEcus { get; } = new();
    public VirtualIoRack IoRack { get; } = new();
    public VirtualPowerSupply PowerSupply { get; } = new();
    public VariableRegistry Variables { get; }
    public VirtualCanBus Bus { get; } = new();
    public Recorder Recorder { get; }
    public VirtualDiagnosticInspector Diagnostics { get; } = new();
    public PlatformEventJournal Events { get; } = new();
    public ScenarioDefinition Scenario { get; private set; } = ScenarioLibrary.Default;
    /// <summary>Environment truth: is the radar sensor healthy (online control / scenario faults come on top).</summary>
    public bool RadarSensorOk { get; set; } = true;
    /// <summary>True when the lead speed is set online instead of by the scenario maneuver.</summary>
    public bool ManualLeadControl { get; set; }
    public bool SensorValid { get; private set; } = true;
    public string ApplicationName { get; set; } = "ACC_VirtualBench";
    public event Action? Stepped;

    public Bench()
    {
        Variables = BuildVariables();
        Variables.Written += (variable, value) => Events.Append(
            (long)Math.Round(Model.Current.Time / Simulation.StepSeconds), Model.Current.Time,
            "VariableRegistry", variable.Kind == VariableKind.Parameter ? "CalibrationWrite" : "InputWrite",
            variable.Path, value);
        Bus.InputApplied += (kind, path, value) => Events.Append(
            (long)Math.Round(Model.Current.Time / Simulation.StepSeconds), Model.Current.Time, "VirtualCanBus", kind, path, value);
        Recorder = new Recorder(Variables, () => Model.Current.Time);
        Reset();
    }

    public double Time => Model.Current.Time;

    public IReadOnlyList<string> RadarReceiveMessages => Bus.Mappings
        .Where(m => m is not null && m.Direction == MappingDirection.BusToModel &&
            string.Equals(m.Variable, RadarValidityInput, StringComparison.OrdinalIgnoreCase) &&
            // An absent CAN input function is not connected to the application,
            // even if a communication matrix contains a bus-to-model mapping.
            (applicationCanInputs is null || applicationCanInputs.Contains(m.Variable)))
        .Select(m => Bus.ResolveSignal(m.Signal)?.Message)
        .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>Downloads a scenario (ModelDesk "download"): validates it, applies initial conditions and traffic.</summary>
    public void LoadScenario(ScenarioDefinition scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        scenario.Validate();
        Scenario = scenario.Clone();
        ManualLeadControl = false;
        Reset();
    }

    /// <summary>Restores the scenario's initial state. Calibrated parameters (working page) are kept.</summary>
    public void Reset()
    {
        // Finish measurement evidence before resetting model time, signal values,
        // or bus state. Discarding here silently lost active captures (#73).
        if (Recorder.IsRecording) Recorder.Stop();
        // A reset restarts the downloaded scenario, including its lead maneuver. An online
        // lead-speed write must not leave the maneuver switched off for every later run.
        ManualLeadControl = false;
        var calibration = Model.Parameters;
        Model.Traffic.Clear();
        Model.Traffic.AddRange(Scenario.Traffic);
        Model.Reset(Scenario.Initial, Scenario.Dynamics);
        Model.Parameters = calibration;
        VehicleEcus.Reset();
        VehicleEcus.Advance(Model.Current, Model.EgoTravel, 0);
        releasedLeadConditions.Clear();
        RadarSensorOk = Scenario.Initial.RadarValid;
        SensorValid = RadarSensorOk && !Scenario.FaultActive(ScenarioDefinition.RadarInvalid, 0);
        simulatedRadarCommand = true;
        ObserverTasks.Reset();
        Bus.Reset();
        Events.Reset();
        if (Scenario.Dynamics is { } dynamics) Variables.Write("Vehicle/Input/RoadFriction", dynamics.InitialRoadFriction);
        Diagnostics.Reset();
        foreach (var input in simulatedInputs)
        {
            Variables.Write(input.Path, input.Value);
            Events.Append(0, 0, "Configuration", "SimulatedInputInitialValue", input.Path, input.Value);
        }
        if (simulatedRadarInput) Model.RadarValid = simulatedRadarCommand && SensorValid;
        IoRack.Reset();
        PowerSupply.Reset();
        ApplyPowerSupply();
        if (PowerSupply.Active) VehicleEcus.Advance(Model.Current, Model.EgoTravel, 0);
    }

    void ApplyPowerSupply() => PowerSupply.Apply(Variables, (kind, path, value) =>
        Events.Append((long)Math.Round(Time / Simulation.StepSeconds), Time, "VirtualPowerSupply", kind, path, value));

    public Sample Step()
    {
        if (Bus.RepairMessage is { } repair) throw new InvalidOperationException(repair);
        double t = Model.Current.Time;
        if (!ManualLeadControl && Scenario.ActiveSegment(t,
            segment => releasedLeadConditions.Contains(segment) || Model.Current.Gap <= segment.StartWhenGapAtMost!.Value) is { } segment)
        {
            if (segment.StartWhenGapAtMost is not null && releasedLeadConditions.Add(segment))
                Events.Append((long)Math.Round(t / Simulation.StepSeconds), t, "Scenario", "LeadGapConditionTriggered",
                    "Environment/Gap", Model.Current.Gap);
            double target = segment.TargetKph / 3.6;
            double delta = target - Model.LeadSpeed;
            double maxDelta = segment.Accel <= 0 ? double.PositiveInfinity : segment.Accel * Simulation.StepSeconds;
            Model.LeadSpeed = Math.Max(0, Model.LeadSpeed + Math.Clamp(delta, -maxDelta, maxDelta));
        }
        SensorValid = RadarSensorOk && !Scenario.FaultActive(ScenarioDefinition.RadarInvalid, t);
        var radarMessages = Bus.Enabled ? RadarReceiveMessages : Array.Empty<string>();
        if (Bus.Enabled)
        {
            HashSet<string>? suppressed = Scenario.FaultActive(ScenarioDefinition.RadarMessageLoss, t)
                ? new HashSet<string>(radarMessages, StringComparer.Ordinal) : null;
            Bus.Process(t, Variables, suppressed, Simulation.StepSeconds, applicationCanInputs, applicationCanOutputs);
            if (Bus.MappingFault is { } fault)
                Events.Append((long)Math.Round(t / Simulation.StepSeconds), t, "VirtualCanBus", "MappingFault", fault, null);
        }
        if (simulatedRadarInput)
        {
            bool effective = simulatedRadarCommand && SensorValid;
            if (effective != Model.RadarValid)
                Events.Append((long)Math.Round(t / Simulation.StepSeconds), t, "Configuration", "SimulatedRadarEffectiveChanged", RadarValidityInput, effective ? 1 : 0);
            Model.RadarValid = effective;
        }
        else if (radarMessages.Count == 0) Model.RadarValid = SensorValid;
        IoRack.ApplyInputs();
        ApplyPowerSupply(); // selected supply takes precedence over direct/routed supply and ignition inputs
        // Sample-and-hold observer releases for [t, t + 20 ms) read the start-of-step state.
        ObserverTasks.AdvancePlantStep(Variables);
        var sample = Model.Step(Variables.Read("Vehicle/Input/RoadFriction"), Variables.Read("Vehicle/Input/Brake"));
        VehicleEcus.Advance(sample, Model.EgoTravel, Simulation.StepSeconds);
        IoRack.SampleOutputs();
        Diagnostics.Observe(sample, Variables.Read("Vehicle/Input/SupplyVoltage"));
        Events.ObserveModelStep((long)Math.Round(Model.Current.Time / Simulation.StepSeconds), Model.Current.Time);
        Recorder.Capture();
        Stepped?.Invoke();
        return sample;
    }

    /// <summary>Runs the platform for the given virtual duration (offline, as fast as possible).</summary>
    public void Run(double seconds)
    {
        long steps = DurationSteps(seconds);
        for (long i = 0; i < steps; i++) Step();
    }

    // The fixed-step model cannot represent fractions of a raster. Reject them instead
    // of silently rounding, including waits that would otherwise perform no simulation.
    internal static long DurationSteps(double seconds)
    {
        double steps = seconds / Simulation.StepSeconds;
        double rounded = Math.Round(steps);
        if (!double.IsFinite(steps) || seconds < 0 || rounded >= long.MaxValue || Math.Abs(steps - rounded) > 1e-8)
            throw new ArgumentOutOfRangeException(nameof(seconds), "Duration must be a nonnegative multiple of the 20 ms simulation step.");
        return (long)rounded;
    }

    double TimeToCollision()
    {
        var s = Model.Current;
        double closing = s.EgoSpeed - s.TargetSpeed;
        return closing > 1e-6 && s.TargetDistance <= Model.Parameters.SensorRange ? Math.Min(99, s.TargetDistance / closing) : 99;
    }

    VariableRegistry BuildVariables()
    {
        var r = new VariableRegistry();
        void P(string name, string unit, double min, double max, string description, Func<ModelParameters, double> get, Func<ModelParameters, double, ModelParameters> set) =>
            r.Add(new Variable("Parameters/" + name, unit, VariableKind.Parameter, min, max, description,
                () => get(Model.Parameters), v => Model.Parameters = set(Model.Parameters, v)));

        r.Add(new Variable("Simulation/Time", "s", VariableKind.Measurement, 0, 1e9, "Virtual time since reset", () => Model.Current.Time));
        r.Add(new Variable("Simulation/Collision", "-", VariableKind.Measurement, 0, 1, "1 after contact with lead or traffic object", () => Model.Current.Collision ? 1 : 0));
        r.Add(new Variable("Simulation/ImpactSpeed", "km/h", VariableKind.Measurement, 0, 400, "Closing speed at first contact", () => Model.ImpactSpeed * 3.6));
        r.Add(new Variable("Plant/EgoSpeed", "km/h", VariableKind.Measurement, 0, 216, "Ego vehicle speed", () => Model.Current.EgoSpeed * 3.6));
        r.Add(new Variable("Plant/EgoAccel", "m/s²", VariableKind.Measurement, -12, 5, "Applied ego acceleration", () => Model.Current.Accel));
        r.Add(new Variable("Plant/EgoTravel", "m", VariableKind.Measurement, 0, 1e9, "Distance travelled since reset", () => Model.EgoTravel));
        r.Add(new Variable("Environment/LeadSpeed", "km/h", VariableKind.Input, 0, 216, "Lead vehicle speed (writing switches to manual lead control)",
            () => Model.LeadSpeed * 3.6, v => { ManualLeadControl = true; Model.LeadSpeed = v / 3.6; }));
        r.Add(new Variable("Environment/Gap", "m", VariableKind.Measurement, 0, 10000, "Bumper-to-bumper distance to the lead vehicle", () => Model.Current.Gap));
        r.Add(new Variable("Environment/RadarSensorOk", "-", VariableKind.Input, 0, 1, "Radar sensor health (0 = failed)",
            () => RadarSensorOk ? 1 : 0, v => RadarSensorOk = v >= 0.5));
        r.Add(new Variable("Sensor/Radar/ObjDistance", "m", VariableKind.Measurement, 0, 655, "Distance to tracked object",
            () => Math.Min(655, Model.Current.TargetDistance)));
        r.Add(new Variable("Sensor/Radar/ObjRelSpeed", "m/s", VariableKind.Measurement, -327, 327, "Closing speed to tracked object (positive = approaching)",
            () => Model.Current.EgoSpeed - Model.Current.TargetSpeed));
        r.Add(new Variable("Sensor/Radar/ObjValid", "-", VariableKind.Measurement, 0, 1, "Radar reports valid data", () => SensorValid ? 1 : 0));
        r.Add(new Variable("Sensor/Radar/TargetDetected", "-", VariableKind.Measurement, 0, 1, "Healthy radar has a geometrically in-range forward target (not a perception model)",
            () => SensorValid && Model.Current.TargetDistance <= Model.Parameters.SensorRange ? 1 : 0));
        r.Add(new Variable("Sensor/Radar/TTC", "s", VariableKind.Measurement, 0, 99, "Time to collision with tracked object (99 = not closing or out of range)", TimeToCollision));
        r.Add(new Variable(RadarValidityInput, "-", VariableKind.Input, 0, 1, "Radar validity received through the mapped CAN signal",
            () => Model.RadarValid ? 1 : 0, v =>
            {
                if (simulatedRadarInput)
                {
                    simulatedRadarCommand = v >= 0.5;
                    Model.RadarValid = simulatedRadarCommand && SensorValid;
                }
                else Model.RadarValid = v >= 0.5;
            }));
        r.Add(new Variable("ACC/SetSpeed", "km/h", VariableKind.Input, 0, 216, "Driver set speed", () => Model.SetSpeed * 3.6, v => Model.SetSpeed = v / 3.6));
        r.Add(new Variable("ACC/Mode", "-", VariableKind.Measurement, 0, 4, "0 Ready, 1 ACC, 2 AEB, 3 Radar unavailable, 4 Collision",
            () => VariableRegistry.ModeCode(Model.Current.Mode)));
        r.Add(new Variable("ACC/AccelRequest", "m/s²", VariableKind.Measurement, -12, 5, "Controller acceleration request before grip and actuator limits", () => Model.Current.AccelRequest));
        r.Add(new Variable("ACC/AebActive", "-", VariableKind.Measurement, 0, 1, "AEB braking active", () => Model.Current.Mode == Simulation.ModeAeb ? 1 : 0));
        P("TimeGap", "s", 0.5, 5, "ACC desired time gap", p => p.TimeGap, (p, v) => p with { TimeGap = v });
        P("StandstillGap", "m", 0.5, 20, "ACC gap at standstill", p => p.StandstillGap, (p, v) => p with { StandstillGap = v });
        P("KpSpeed", "1/s", 0, 5, "Speed control gain", p => p.KpSpeed, (p, v) => p with { KpSpeed = v });
        P("KpGap", "1/s²", 0, 5, "Gap control gain", p => p.KpGap, (p, v) => p with { KpGap = v });
        P("KdRelative", "1/s", 0, 5, "Relative speed damping", p => p.KdRelative, (p, v) => p with { KdRelative = v });
        P("AccelMax", "m/s²", 0, 5, "ACC acceleration limit", p => p.AccelMax, (p, v) => p with { AccelMax = v });
        P("DecelMax", "m/s²", -10, 0, "ACC deceleration limit", p => p.DecelMax, (p, v) => p with { DecelMax = v });
        P("AebTtc", "s", 0, 5, "AEB TTC trigger threshold", p => p.AebTtc, (p, v) => p with { AebTtc = v });
        P("AebDecel", "m/s²", -12, 0, "AEB deceleration command", p => p.AebDecel, (p, v) => p with { AebDecel = v });
        P("SensorRange", "m", 10, 1000, "Radar detection range", p => p.SensorRange, (p, v) => p with { SensorRange = v });
        RegisterCalibrationTables(r);
        VehicleEcus.Register(r);
        r.Add(new Variable("Diagnostics/Radar/Status", "-", VariableKind.Measurement, 0, 9, "Synthetic radar DTC status mask", () => Diagnostics.RadarStatus));
        r.Add(new Variable("Diagnostics/Supply/UnderVoltageStatus", "-", VariableKind.Measurement, 0, 9, "Synthetic undervoltage DTC status mask", () => Diagnostics.UnderVoltageStatus));
        r.Add(new Variable("Diagnostics/Supply/OverVoltageStatus", "-", VariableKind.Measurement, 0, 9, "Synthetic overvoltage DTC status mask", () => Diagnostics.OverVoltageStatus));
        IoRack.Register(r);
        PowerSupply.Register(r);
        return r;
    }

    // ---- Calibration tables (CURVE / MAP) exposed point by point as parameters -------------------

    /// <summary>Calibration tables of the model, edited with the Table Editor instrument.</summary>
    public static IReadOnlyList<CalibrationTableInfo> CalibrationTables { get; } = BuildTableInfo();

    static IReadOnlyList<CalibrationTableInfo> BuildTableInfo()
    {
        var p = ModelParameters.Reference;
        var gapX = Enumerable.Range(0, p.TimeGapFactorAxis.Length).Select(i => $"Parameters/TimeGapFactor/X{i}").ToArray();
        var gapV = Enumerable.Range(0, p.TimeGapFactor.Length).Select(i => $"Parameters/TimeGapFactor/V{i}").ToArray();
        var aebX = Enumerable.Range(0, p.AebTtcFactorEgoAxis.Length).Select(i => $"Parameters/AebTtcFactor/X{i}").ToArray();
        var aebY = Enumerable.Range(0, p.AebTtcFactorClosingAxis.Length).Select(j => $"Parameters/AebTtcFactor/Y{j}").ToArray();
        var aebV = Enumerable.Range(0, aebX.Length)
            .Select(i => (IReadOnlyList<string>)Enumerable.Range(0, aebY.Length).Select(j => $"Parameters/AebTtcFactor/V{i}_{j}").ToArray()).ToArray();
        return
        [
            new("TimeGapFactor", "ACC time-gap factor over ego speed (CURVE). Desired gap = StandstillGap + TimeGap × factor × speed.",
                "-", "Ego speed", "km/h", gapX, "Plant/EgoSpeed", null, null, [], null, gapV.Select(v => (IReadOnlyList<string>)[v]).ToArray()),
            new("AebTtcFactor", "AEB TTC threshold factor over ego speed and closing speed (MAP). Threshold = AebTtc × factor.",
                "-", "Ego speed", "km/h", aebX, "Plant/EgoSpeed", "Closing speed", "m/s", aebY, "Sensor/Radar/ObjRelSpeed", aebV)
        ];
    }

    /// <summary>The table that owns the given axis or value path, or null.</summary>
    public static CalibrationTableInfo? FindTable(string path) =>
        CalibrationTables.FirstOrDefault(t => t.AllPaths.Contains(path, StringComparer.OrdinalIgnoreCase));

    void RegisterCalibrationTables(VariableRegistry r)
    {
        static double[] With(double[] source, int index, double value) { var copy = (double[])source.Clone(); copy[index] = value; return copy; }
        void T(string path, string unit, double min, double max, string description, Func<ModelParameters, double> get, Func<ModelParameters, double, ModelParameters> set) =>
            r.Add(new Variable(path, unit, VariableKind.Parameter, min, max, description,
                () => get(Model.Parameters), v => Model.Parameters = set(Model.Parameters, v)));
        var reference = ModelParameters.Reference;
        for (int i = 0; i < reference.TimeGapFactorAxis.Length; i++)
        {
            int k = i;
            T($"Parameters/TimeGapFactor/X{k}", "km/h", 0, 250, $"Time-gap factor curve: ego speed axis point {k}",
                p => p.TimeGapFactorAxis[k], (p, v) => p with { TimeGapFactorAxis = With(p.TimeGapFactorAxis, k, v) });
            T($"Parameters/TimeGapFactor/V{k}", "-", ModelParameters.FactorMin, ModelParameters.FactorMax, $"Time-gap factor at axis point {k}",
                p => p.TimeGapFactor[k], (p, v) => p with { TimeGapFactor = With(p.TimeGapFactor, k, v) });
        }
        for (int i = 0; i < reference.AebTtcFactorEgoAxis.Length; i++)
        {
            int k = i;
            T($"Parameters/AebTtcFactor/X{k}", "km/h", 0, 250, $"AEB TTC factor map: ego speed axis point {k}",
                p => p.AebTtcFactorEgoAxis[k], (p, v) => p with { AebTtcFactorEgoAxis = With(p.AebTtcFactorEgoAxis, k, v) });
        }
        for (int j = 0; j < reference.AebTtcFactorClosingAxis.Length; j++)
        {
            int k = j;
            T($"Parameters/AebTtcFactor/Y{k}", "m/s", 0, 100, $"AEB TTC factor map: closing speed axis point {k}",
                p => p.AebTtcFactorClosingAxis[k], (p, v) => p with { AebTtcFactorClosingAxis = With(p.AebTtcFactorClosingAxis, k, v) });
        }
        for (int i = 0; i < reference.AebTtcFactorEgoAxis.Length; i++)
            for (int j = 0; j < reference.AebTtcFactorClosingAxis.Length; j++)
            {
                int a = i, b = j;
                T($"Parameters/AebTtcFactor/V{a}_{b}", "-", ModelParameters.FactorMin, ModelParameters.FactorMax,
                    $"AEB TTC factor at ego point {a}, closing point {b}",
                    p => p.AebTtcFactor[a][b],
                    (p, v) =>
                    {
                        var rows = p.AebTtcFactor.Select(row => (double[])row.Clone()).ToArray();
                        rows[a][b] = v;
                        return p with { AebTtcFactor = rows };
                    });
            }
    }

    // ---- Calculated variables (ControlDesk) --------------------------------------------------------

    List<CalculatedVariableDefinition> calculated = [];
    /// <summary>Currently registered calculated variables, in evaluation order.</summary>
    public IReadOnlyList<CalculatedVariableDefinition> CalculatedVariables => calculated;

    /// <summary>
    /// Validates and registers calculated variables as <c>Calculated/Name</c>, replacing the previous set.
    /// A definition may use model variables and calculated variables defined before it (no cycles).
    /// Nothing changes if any definition is invalid.
    /// </summary>
    public void ApplyCalculatedVariables(IReadOnlyList<CalculatedVariableDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        CalculatedVariableDefinition.ValidateList(definitions);
        var created = new Dictionary<string, Variable>(StringComparer.OrdinalIgnoreCase);
        var list = new List<Variable>();
        foreach (var d in definitions)
        {
            Variable? Resolve(string path)
            {
                if (CalculatedVariableDefinition.IsManagedPath(path))
                    return created.TryGetValue(path, out var earlier) ? earlier
                        : throw new ArgumentException($"Calculated variable '{d.Name}' uses [{path}], which is not defined before it.");
                return Variables.TryGet(path, out var v) ? v : null;
            }
            Func<double> raw;
            try { raw = CalculatedExpression.CompileEvidence(d.Expression, Resolve); }
            catch (ArgumentException ex) { throw new ArgumentException($"Calculated variable '{d.Name}': {ex.Message}", ex); }
            var variable = new Variable(d.Path, d.Unit, VariableKind.Measurement, d.Min, d.Max,
                (string.IsNullOrWhiteSpace(d.Description) ? "Calculated: " + d.Expression : d.Description + " (= " + d.Expression + ")") +
                $"; check {d.ValidityPath} (0 = invalid fallback).",
                () => { double v = raw(); return double.IsFinite(v) ? v : 0; }, evidenceRead: raw);
            var validity = new Variable(d.ValidityPath, "-", VariableKind.Measurement, 0, 1,
                $"Validity of {d.Path}: 1 finite, 0 invalid (numeric display uses fallback zero).", () => double.IsFinite(raw()) ? 1 : 0);
            created.Add(variable.Path, variable); created.Add(validity.Path, validity);
            list.Add(variable); list.Add(validity);
        }
        foreach (var old in Variables.All.Where(v => CalculatedVariableDefinition.IsManagedPath(v.Path)).ToList())
            Variables.Remove(old.Path);
        foreach (var v in list) Variables.Add(v);
        calculated = definitions.ToList();
        IoRack.RefreshModelBindings(Variables);
    }
}
