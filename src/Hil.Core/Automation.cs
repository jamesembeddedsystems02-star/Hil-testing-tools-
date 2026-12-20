using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hil.Core;

/// <summary>Sequence blocks, modelled on the AutomationDesk main/XIL libraries.</summary>
public enum BlockKind
{
    Comment,        // documentation only
    LoadScenario,   // ModelDesk-style download of a scenario (Text = scenario name); resets the platform
    Write,          // MAPort write: Variable := Value
    Wait,           // advance virtual time by Time seconds
    WaitUntil,      // advance until Variable Operator Value holds; fails after Time seconds (timeout)
    Check,          // evaluate Variable Operator Value now
    CheckWhile,     // Variable Operator Value must hold at every step for Time seconds
    Log,            // record the current value of Variable in the result
    If,             // control flow: run the following blocks only if Variable Operator Value holds
    Else,           // control flow: alternative branch of the preceding If
    EndIf,          // control flow: end of an If
    Loop,           // control flow: repeat the enclosed blocks Value times
    EndLoop,        // control flow: end of a Loop
    Waveform = 14,  // native table or sine stimulus (Text = waveform specification)
    Ramp = 13,      // XIL stimulus: change Variable linearly from its current value to Value over Time seconds
    SetPinFault = 15, // virtual electrical error selection
    Step = 16,                // Framework Builder test step (Text = step name); a step named Cleanup always runs
    EvaluateBand = 17,        // Evaluation library: Variable within [Value, Value2] between Time and Time2 (phase-local s)
    EvaluateReference = 18,   // Variable follows a reference (Text) within ±Tolerance abs or ±Value2 % rel over [Time, Time2]
    EvaluateRiseTime = 19,    // 10–90 % rise time towards Value after Time must be ≤ Limit
    EvaluateSettling = 20,    // Variable enters and stays within Value ± Tolerance within Limit seconds after Time
    EvaluateEventWithin = 21  // after Variable Operator Value first holds, Variable2 Operator2 Value2 must hold within Limit seconds
}

public sealed class TestBlock
{
    public BlockKind Kind { get; set; }
    public string Variable { get; set; } = "";
    public string Operator { get; set; } = "==";
    public double Value { get; set; }
    public double Time { get; set; }
    public double Tolerance { get; set; }
    public string Text { get; set; } = "";
    // Evaluation-library fields; omitted from JSON when unused so earlier sequence files and fingerprints are unchanged.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Value2 { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Time2 { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Limit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? Variable2 { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? Operator2 { get; set; }

    public TestBlock Clone() => (TestBlock)MemberwiseClone();
    public bool IsEvaluation => Kind is BlockKind.EvaluateBand or BlockKind.EvaluateReference or BlockKind.EvaluateRiseTime
        or BlockKind.EvaluateSettling or BlockKind.EvaluateEventWithin;

    public string Describe()
    {
        string v = Value.ToString("G6", CultureInfo.InvariantCulture), t = Time.ToString("G6", CultureInfo.InvariantCulture);
        string tol = Tolerance > 0 ? $" ± {Tolerance.ToString("G4", CultureInfo.InvariantCulture)}" : "";
        static string N(double x) => x.ToString("G6", CultureInfo.InvariantCulture);
        string Window() => Time2 > 0 ? $"[{N(Time)}, {N(Time2)}] s" : $"[{N(Time)} s, now]";
        return Kind switch
        {
            BlockKind.Comment => "// " + Text,
            BlockKind.LoadScenario => $"Load scenario '{Text}'",
            BlockKind.Write => $"Write {Variable} := {v}",
            BlockKind.Wait => $"Wait {t} s",
            BlockKind.WaitUntil => $"Wait until {Variable} {Operator} {v}{tol} (timeout {t} s)",
            BlockKind.Check => $"Check {Variable} {Operator} {v}{tol}",
            BlockKind.CheckWhile => $"Check {Variable} {Operator} {v}{tol} for {t} s",
            BlockKind.Log => $"Log {Variable}",
            BlockKind.If => $"If {Variable} {Operator} {v}{tol}",
            BlockKind.Else => "Else",
            BlockKind.EndIf => "End if",
            BlockKind.Loop => $"Loop {Math.Max(0, (int)Math.Round(Value))} times",
            BlockKind.EndLoop => "End loop",
            BlockKind.Waveform => $"Waveform {Variable} over {t} s: {Text}",
            BlockKind.Ramp => $"Ramp {Variable} → {v} over {t} s",
            BlockKind.SetPinFault => $"Electrical fault {Variable}: {(Value >= 0 && Value <= 3 && Value == Math.Truncate(Value) ? ((VirtualPinFault)(int)Value).ToString() : v)}",
            BlockKind.Step => $"Step: {Text}",
            BlockKind.EvaluateBand => $"Evaluate {Variable} within {v} … {N(Value2)} in {Window()}",
            BlockKind.EvaluateReference => $"Evaluate {Variable} vs reference ({Text}) ± {N(Tolerance)} abs / {N(Value2)} % in {Window()}",
            BlockKind.EvaluateRiseTime => $"Evaluate rise time of {Variable} → {v} after {t} s ≤ {N(Limit)} s",
            BlockKind.EvaluateSettling => $"Evaluate settling of {Variable} into {v} ± {N(Tolerance)} after {t} s ≤ {N(Limit)} s",
            BlockKind.EvaluateEventWithin => $"Evaluate {Variable2} {Operator2} {N(Value2)} within {N(Limit)} s after {Variable} {Operator} {v}{tol} in {Window()}",
            _ => Kind.ToString()
        };
    }
}

public sealed class TestSequence
{
    public string Name { get; set; } = "New sequence";
    public string Description { get; set; } = "";
    public List<TestBlock> Blocks { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AutomationCapture? TriggeredCapture { get; set; }
    public TestSequence Clone() => new() { Name = Name, Description = Description, Blocks = Blocks.Select(b => b.Clone()).ToList(),
        TriggeredCapture = TriggeredCapture is { } c ? c with { Channels = c.Channels.ToArray() } : null };
}

public enum Verdict { Passed, Failed, Error, Info, Aborted }

public sealed record BlockResult(int Index, string Block, Verdict Verdict, double Time, string Evidence)
{
    /// <summary>1-based block number as shown in the sequence builder.</summary>
    public int Number => Index + 1;
    public int Phase { get; init; }
    /// <summary>Framework Builder step the block belongs to, if the sequence uses steps.</summary>
    public string? Step { get; init; }
    /// <summary>Evaluation-library plot (signal with band, reference or markers) for the report.</summary>
    [JsonIgnore] public EvaluationPlot? Plot { get; init; }
}

public sealed record OnlinePacingEvidence(long Steps, double ScheduledSeconds, double WallSeconds,
    double MaximumLagMilliseconds, long OverrunSteps)
{
    public double FinalLagMilliseconds => Math.Max(0, (WallSeconds - ScheduledSeconds) * 1000);
    public string Describe() => FormattableString.Invariant($"Best-effort virtual pacing: {ScheduledSeconds:F3} s scheduled, {WallSeconds:F3} s wall; maximum step lag {MaximumLagMilliseconds:F1} ms; final lag {FinalLagMilliseconds:F1} ms; {OverrunSteps}/{Steps} steps more than one raster late. No hard real-time guarantee.");
}

public sealed record SequenceResult(string Name, Verdict Verdict, IReadOnlyList<BlockResult> Blocks, double VirtualDuration,
    TimeSpan WallTime, RecordingData Capture)
{
    public AutomationRunEvidence? Evidence { get; init; }
    public OnlinePacingEvidence? Pacing { get; init; }
    public string ExecutionMode { get; init; } = "Offline (fast)";
    public double InitialPlatformTime { get; init; }
    public string ApplicationName { get; init; } = "Standalone offline (no loaded application)";
    public string? ApplicationBuildSha256 { get; init; }
    public IReadOnlyList<AutomationPhase> Phases { get; init; } = Array.Empty<AutomationPhase>();
    public IReadOnlyList<AutomationCaptureResult> TriggeredCaptures { get; init; } = Array.Empty<AutomationCaptureResult>();
    /// <summary>Per-step verdicts when the sequence is a Framework Builder template.</summary>
    public IReadOnlyList<StepResult> Steps { get; init; } = Array.Empty<StepResult>();
    public IReadOnlyList<string> ResidualElectricalFaults { get; init; } = Array.Empty<string>();
    public string Summary => $"{Name}: {Verdict} ({Blocks.Count(b => b.Verdict == Verdict.Passed)} passed, " +
        $"{Blocks.Count(b => b.Verdict == Verdict.Failed)} failed, {Blocks.Count(b => b.Verdict == Verdict.Error)} errors)";
}

/// <summary>
/// Executes sequences on a fresh offline platform (like running AutomationDesk against VEOS):
/// deterministic, faster than real time and independent of the live workbench.
/// </summary>
public static class SequenceRunner
{
    public const double MaxVirtualSeconds = 3600;
    public const int MaxLoopCount = 1000, MaxExecutedBlocks = 100_000, MaxPhases = 256;
    public static readonly string[] Operators = { "==", "!=", "<", "<=", ">", ">=" };
    public static readonly string[] CaptureChannels = { "Plant/EgoSpeed", "Environment/LeadSpeed", "Environment/Gap", "ACC/AccelRequest", "ACC/Mode" };

    public static string ApplicationBuildFingerprint(SignalChainProject application, Bus.VirtualCanBus bus) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Concat(application.ToJson(), "\n", bus.Database.SourceText, "\n",
                JsonSerializer.Serialize(bus.ConfiguredMappings()), "\n", JsonSerializer.Serialize(bus.ConfiguredAliveCounters()),
                bus.ConfiguredEcusUnderTest() is { } roles ? "\n" + JsonSerializer.Serialize(roles) : ""))));

    public static bool Compare(double actual, string op, double expected, double tolerance = 0) => op switch
    {
        "==" => Math.Abs(actual - expected) <= tolerance + 1e-9,
        "!=" => Math.Abs(actual - expected) > tolerance + 1e-9,
        "<" => actual < expected + tolerance,
        "<=" => actual <= expected + tolerance + 1e-9,
        ">" => actual > expected - tolerance,
        ">=" => actual >= expected - tolerance - 1e-9,
        _ => throw new ArgumentException($"Unknown operator '{op}'.")
    };

    public static SequenceResult Run(TestSequence sequence, IEnumerable<ScenarioDefinition>? scenarios = null, ModelParameters? calibration = null, Bus.VirtualCanBus? projectBus = null,
        ScenarioDefinition? initialScenario = null, bool includeLiveBusManipulations = false,
        IReadOnlyDictionary<string, string>? variableAliases = null, SignalChainProject? application = null,
        IReadOnlyList<CalculatedVariableDefinition>? calculatedVariables = null, CancellationToken cancellationToken = default,
        Action<double>? progress = null) =>
        RunAsync(sequence, scenarios, calibration, projectBus, initialScenario, includeLiveBusManipulations,
            variableAliases, application, null, null, cancellationToken, calculatedVariables, progress).GetAwaiter().GetResult();

    /// <summary>Run on the caller-owned loaded bench. Caller must exclusively own the virtual
    /// clock and keep configuration stable. The callback observes completed steps and explicit
    /// scenario downloads; it can yield to a UI. The Measurement recorder is not commandeered.</summary>
    public static Task<SequenceResult> RunOnPlatformAsync(TestSequence sequence, Bench bench,
        SignalChainProject application, IEnumerable<ScenarioDefinition> scenarios,
        IReadOnlyDictionary<string, string>? variableAliases = null,
        Func<bool, Task>? update = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bench);
        ArgumentNullException.ThrowIfNull(application);
        return RunAsync(sequence.Clone(), scenarios.Select(s => s.Clone()).ToArray(),
            bench.Model.Parameters, bench.Bus, bench.Scenario, true, variableAliases,
            application, bench, update, cancellationToken);
    }

    static async Task<SequenceResult> RunAsync(TestSequence sequence, IEnumerable<ScenarioDefinition>? scenarios,
        ModelParameters? calibration, Bus.VirtualCanBus? projectBus, ScenarioDefinition? initialScenario,
        bool includeLiveBusManipulations, IReadOnlyDictionary<string, string>? variableAliases,
        SignalChainProject? application, Bench? sharedBench, Func<bool, Task>? update, CancellationToken cancellationToken,
        IReadOnlyList<CalculatedVariableDefinition>? calculatedVariables = null, Action<double>? progress = null)
    {
        bool live = sharedBench is not null;
        var library = (scenarios ?? ScenarioLibrary.BuiltIn()).ToList();
        var aliasSnapshot = AutomationVariableAliases.Snapshot(variableAliases);
        var aliases = aliasSnapshot.ToDictionary(StringComparer.Ordinal);
        var bench = sharedBench ?? new Bench();
        double initialPlatformTime = bench.Time;
        string executionMode = live ? "Run on platform (shared virtual bench)" : "Offline (fast)";
        if (!live && calibration != null) bench.Model.Parameters = calibration;
        var manipulation = AutomationBusManipulation.Capture(projectBus ?? bench.Bus, includeLiveBusManipulations);
        if (!live && projectBus is not null)
        {
            // Always use the project's communication setup. Only apply transient operator inputs by opt-in.
            bench.Bus.Load(projectBus.Database, projectBus.Mappings, projectBus.PendingMappings);
            bench.Bus.Enabled = projectBus.Enabled;
            bench.Bus.ConfigureEcusUnderTest(projectBus.ConfiguredEcusUnderTest());
            if (manipulation.Applied)
            {
                foreach (var (signal, value) in manipulation.Overrides) bench.Bus.Overrides[signal] = value;
                bench.Bus.DisabledMessages.UnionWith(manipulation.DisabledMessages);
            }
        }
        var evidence = new AutomationRunEvidence(Guid.NewGuid(), DateTime.UtcNow, AutomationRunEvidence.SequenceFingerprint(sequence),
            AutomationRunEvidence.SetupFingerprint(library, bench.Model.Parameters, projectBus ?? bench.Bus, initialScenario ?? bench.Scenario, includeLiveBusManipulations, aliases, live ? bench.CalculatedVariables : calculatedVariables),
            (initialScenario ?? bench.Scenario).Name) { BusManipulation = manipulation, VariableAliases = aliasSnapshot,
                EcusUnderTest = bench.Bus.EcusUnderTest.Order(StringComparer.Ordinal).ToArray() };
        string applicationName = application?.ApplicationName ?? "Standalone offline (no loaded application)";
        string? applicationSha = application is null ? null : ApplicationBuildFingerprint(application, projectBus ?? bench.Bus);
        var results = new List<BlockResult>();
        var touchedPins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool touchedPower = false;
        var phases = new List<AutomationPhase>();
        var triggered = new List<AutomationCaptureResult>();
        Recorder? triggerRecorder = null;
        var triggerSettings = sequence.TriggeredCapture;
        double phaseStart = 0;
        var captureRecorder = new Recorder(bench.Variables, () => bench.Time);
        captureRecorder.Channels.Clear();
        captureRecorder.Channels.AddRange(CaptureChannels);
        captureRecorder.Downsample = live ? 1 : 5;
        bool phaseStarted = false;
        void FinishPhase()
        {
            if (triggerRecorder is { } rec && triggerSettings is not null)
            {
                var status = rec.TriggerTime is null ? "Start condition not observed"
                    : rec.Truncated ? "Truncated"
                    : rec.StopTriggerTime is not null ? "Stop condition observed"
                    : rec.IsRecording ? "Phase ended before configured stop" : "Duration elapsed";
                if (rec.IsRecording && triggerSettings.Stop is null && triggerSettings.StopAfter == 0 && rec.TriggerTime is not null)
                    status = "Completed at phase end";
                if (rec.TriggerTime is null) rec.Discard();
                else if (rec.IsRecording) rec.Stop();
                triggered.Add(new(phases.Count + 1, triggerSettings, status, rec.TriggerTime, rec.StopTriggerTime, rec.Last));
            }
            if (!phaseStarted) return;
            var data = captureRecorder.IsRecording ? captureRecorder.Stop() : captureRecorder.Last!;
            phases.Add(new(phases.Count + 1, bench.Scenario.Name, phaseStart, bench.Time, data));
            phaseStart += bench.Time;
            phaseStarted = false;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            calibration?.Validate();
            if (live && (!bench.HasLoadedApplication || sequence.Blocks.FirstOrDefault()?.Kind != BlockKind.LoadScenario))
                throw new InvalidOperationException("Live execution requires a loaded application and an explicit first Load scenario block.");
            if (!live && projectBus is not null) bench.Bus.ConfigureAliveCounters(projectBus.ConfiguredAliveCounters());
            // Calculated variables must exist before compiling model ports and observer monitors.
            if (!live && calculatedVariables is { Count: > 0 }) bench.ApplyCalculatedVariables(calculatedVariables);
            if (!live && application is not null && !bench.LoadApplication(application).Success)
                throw new InvalidOperationException("Build and load a valid application before executing Automation.");

            if (AutomationVariableAliases.Validate(aliases, bench.Variables) is { } aliasProblem)
                throw new InvalidOperationException(aliasProblem);
            if (bench.Bus.RepairMessage is { } repair) throw new InvalidOperationException(repair);
            if (!live && initialScenario is not null) bench.LoadScenario(initialScenario);
            if (!live && triggerSettings is not null)
            {
                triggerRecorder = triggerSettings.MakeRecorder(bench.Variables, () => bench.Time, aliases);
                triggerSettings = triggerSettings with { Channels = triggerSettings.Channels.ToArray() };
                triggerRecorder.Start();
            }
            var mappingProblems = bench.Bus.ValidateMappings(bench.Variables).ToArray();
            if (mappingProblems.Length > 0)
                throw new InvalidOperationException("Bus mapping: " + string.Join(" ", mappingProblems));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            results.Add(new(-1, "Platform setup", Verdict.Error, bench.Time, ex.Message));
            return new(sequence.Name, Verdict.Error, results, bench.Time, watch.Elapsed,
                new RecordingData(Array.Empty<(string, string)>(), Array.Empty<double>(), Array.Empty<double[]>(), DateTime.UtcNow)) { Evidence = evidence, ApplicationName = applicationName, ApplicationBuildSha256 = applicationSha, ExecutionMode = executionMode, InitialPlatformTime = initialPlatformTime };
        }

        EvaluationTrace? trace = null;
        int progressSteps = 0;
        async Task StepAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            bench.Step();
            if (bench.Bus.MappingFault is { } fault) throw new InvalidOperationException("Bus mapping: " + fault);
            captureRecorder.Capture();
            triggerRecorder?.Capture();
            trace?.Sample();
            if (++progressSteps % 50 == 0) progress?.Invoke(phaseStart + bench.Time);
            if (update is not null) await update(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        if (!live) { captureRecorder.Start(); phaseStarted = true; }
        var (match, structureError) = Structure(sequence.Blocks);
        if (structureError is null)
        {
            for (int i = 0; i < sequence.Blocks.Count; i++)
            {
                if (ValidateBlock(sequence.Blocks[i], bench.Variables, library, aliases) is not { } problem) continue;
                structureError = (i, problem);
                break;
            }
        }
        if (structureError != null) results.Add(new(structureError.Value.Index, sequence.Blocks[structureError.Value.Index]?.Describe() ?? "Invalid block", Verdict.Error, 0, structureError.Value.Message) { Phase = 1 });
        else
        {
            // Evaluation library: record every variable an evaluation block reads, at full model rate, per phase.
            var evaluated = sequence.Blocks.Where(b => b.IsEvaluation)
                .SelectMany(b => AutomationEvaluation.ExtraReferences(b).Prepend(b.Variable))
                .Select(v => AutomationVariableAliases.Resolve(v, aliases)!).Distinct(StringComparer.Ordinal).ToArray();
            if (evaluated.Length > 0)
            {
                trace = new EvaluationTrace(bench.Variables, evaluated, () => bench.Time);
                trace.Restart();
            }
        }
        var loops = new Stack<(int Start, int Remaining, int Iteration, int Phase, double Origin)>();
        int pc = 0, executed = 0;
        string? step = null;
        bool inCleanup = false;
        // Framework Builder semantics: after an error, continue with the following top-level Cleanup step, once.
        bool JumpToCleanup()
        {
            if (inCleanup) return false;
            for (int i = pc + 1; i < sequence.Blocks.Count; i++)
                if (sequence.Blocks[i].Kind == BlockKind.Step && AutomationEvaluation.IsCleanup(sequence.Blocks[i].Text))
                {
                    pc = i; loops.Clear(); inCleanup = true; executed = 0;
                    return true;
                }
            return false;
        }
        var qualityEvidence = new List<string>();
        int omittedQualityEvents = 0;
        void OnOutputQuality(string kind, string path, double value)
        {
            if (kind is not ("CanTxQualitySuppressed" or "CanTxQualitySuppressionEnded")) return;
            if (qualityEvidence.Count < 1000)
                qualityEvidence.Add(FormattableString.Invariant($"{kind}: {path} at {bench.Time:F3} s"));
            else omittedQualityEvents++;
        }
        bench.Bus.InputApplied += OnOutputQuality;
        try
        {
        while (structureError is null && pc < sequence.Blocks.Count)
        {
            var block = sequence.Blocks[pc];
            if (++executed > MaxExecutedBlocks)
            {
                results.Add(new(pc, block.Describe(), Verdict.Error, bench.Time, "Too many executed blocks (endless loop?).") { Phase = phases.Count + 1, Step = step });
                if (JumpToCleanup()) continue;
                break;
            }
            string iteration = loops.Count > 0 ? $" [iteration {loops.Peek().Iteration}]" : "";
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (live && executed % 100 == 0 && update is not null) await update(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (UsesTime(block.Kind) && phaseStart + bench.Time + block.Time > MaxVirtualSeconds + 1e-8)
                    throw new InvalidOperationException("Sequence exceeds the 3600 s cumulative virtual time limit.");
                switch (block.Kind)
                {
                    case BlockKind.Step:
                    {
                        step = block.Text.Trim();
                        if (AutomationEvaluation.IsCleanup(step)) inCleanup = true;
                        results.Add(new(pc, block.Describe(), Verdict.Info, bench.Time,
                            results.Any(r => r.Verdict == Verdict.Error) ? "Step started after an error (cleanup)" : "Step started") { Phase = phases.Count + 1, Step = step });
                        pc++;
                        continue;
                    }
                    case BlockKind.If:
                    {
                        double actual = bench.Variables[AutomationVariableAliases.Resolve(block.Variable, aliases)!].ReadChecked();
                        bool condition = Compare(actual, block.Operator, block.Value, block.Tolerance);
                        results.Add(new(pc, block.Describe(), Verdict.Info, bench.Time, $"{block.Variable} = {Num(actual)} → {(condition ? "then" : "else")}{iteration}") { Phase = phases.Count + 1, Step = step });
                        pc = condition ? pc + 1 : match[pc] + 1;   // match[If] = Else or EndIf
                        continue;
                    }
                    case BlockKind.Else:
                        pc = match[pc] + 1;                        // end of the then-branch: skip to after EndIf
                        continue;
                    case BlockKind.EndIf:
                        pc++;
                        continue;
                    case BlockKind.Loop:
                    {
                        int count = (int)block.Value;
                        results.Add(new(pc, block.Describe(), Verdict.Info, bench.Time, count == 0 ? "skipped" : $"{count} iteration(s)") { Phase = phases.Count + 1, Step = step });
                        if (count == 0) { pc = match[pc] + 1; continue; }
                        loops.Push((pc, count, 1, phases.Count, trace?.Now ?? 0));
                        pc++;
                        continue;
                    }
                    case BlockKind.EndLoop:
                    {
                        var (start, remaining, it, _, _) = loops.Pop();
                        if (remaining > 1) { loops.Push((start, remaining - 1, it + 1, phases.Count, trace?.Now ?? 0)); pc = start + 1; }
                        else pc++;
                        continue;
                    }
                }
                if (block.Kind == BlockKind.LoadScenario)
                {
                    if (phases.Count + 1 >= MaxPhases)
                        throw new InvalidOperationException($"Sequence exceeds the {MaxPhases} phase limit.");
                    var next = ResolveScenario(library, block.Text, out var problem)
                        ?? throw new InvalidOperationException(problem);
                    next.Validate();
                    if (phaseStarted) FinishPhase();
                    bench.LoadScenario(next);
                    captureRecorder.Start();
                    trace?.Restart();
                    phaseStarted = true;
                    if (triggerSettings is not null)
                    {
                        triggerRecorder = triggerSettings.MakeRecorder(bench.Variables, () => bench.Time, aliases);
                        triggerRecorder.Start();
                    }
                    results.Add(new(pc, block.Describe(), Verdict.Info, bench.Time, next.Description + iteration) { Phase = phases.Count + 1, Step = step });
                    if (update is not null) await update(true);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                else
                {
                    qualityEvidence.Clear(); omittedQualityEvents = 0;
                    // The innermost iteration provides the window origin. A scenario download starts a fresh phase.
                    double? iterationStart = loops.Count == 0 ? null :
                        (loops.Peek().Phase == phases.Count ? loops.Peek().Origin : 0);
                    if (live && block.Kind is (BlockKind.Write or BlockKind.Ramp or BlockKind.Waveform)
                        && AutomationVariableAliases.Resolve(block.Variable, aliases)?.StartsWith("Power/", StringComparison.OrdinalIgnoreCase) == true)
                        touchedPower = true; // register before execution: a ramp can be interrupted after its first write
                    var r = await ExecuteAsync(bench, block, pc, aliases, StepAsync, trace, iterationStart);
                    if (block.Kind is BlockKind.Write or BlockKind.SetPinFault or BlockKind.Ramp or BlockKind.Waveform)
                    {
                        trace?.RefreshInitialSample();
                        captureRecorder.RefreshInitialSample();
                    }
                    if (qualityEvidence.Count > 0)
                        r = r with { Evidence = r.Evidence + " | " + string.Join(" | ", qualityEvidence) +
                            (omittedQualityEvents > 0 ? $" | {omittedQualityEvents} additional quality events omitted from block evidence." : "") };
                    qualityEvidence.Clear(); omittedQualityEvents = 0;
                    if (live && block.Kind == BlockKind.SetPinFault)
                        touchedPins.Add(AutomationVariableAliases.Resolve(block.Variable, aliases)!);
                    results.Add(r with { Evidence = r.Evidence + iteration, Phase = phases.Count + 1, Step = step });
                    if (r.Verdict == Verdict.Error)
                    {
                        if (JumpToCleanup()) continue;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                results.Add(new(pc, block.Describe(), Verdict.Aborted, bench.Time, "Operator aborted at virtual time " +
                    bench.Time.ToString("F2", CultureInfo.InvariantCulture) + " s.") { Phase = phases.Count + 1, Step = step });
                break;
            }
            catch (Exception ex)
            {
                results.Add(new(pc, block.Describe(), Verdict.Error, bench.Time, ex.Message) { Phase = phases.Count + 1, Step = step });
                if (JumpToCleanup()) continue;
                break;
            }
            pc++;
        }
        }
        finally { bench.Bus.InputApplied -= OnOutputQuality; }
        if (cancellationToken.IsCancellationRequested && !results.Any(r => r.Verdict == Verdict.Aborted))
            results.Add(new(-1, "Sequence cancellation", Verdict.Aborted, bench.Time, "Operator aborted.") { Phase = phases.Count });
        // Warn explicitly about residual virtual electrical faults; never step on abort.
        var residualFaults = new List<string>();
        if (live && results.Any(r => r.Verdict is Verdict.Error or Verdict.Aborted or Verdict.Failed))
        {
            foreach (string pin in touchedPins.OrderBy(p => p, StringComparer.Ordinal))
                if (bench.Variables.TryGet(pin, out var variable) && variable.Read() != 0)
                    residualFaults.Add($"Electrical fault still active: {pin} = {(VirtualPinFault)(int)variable.Read()}. Clear or reset before the next run.");
            if (touchedPower)
            {
                var defaults = application!.PowerSupply;
                double Read(string leaf) => bench.Variables.Read("Power/" + leaf);
                double enable = Read("Enable"), active = Read("Active"), crank = Read("Crank"),
                    ignition = Read("Ignition"), ground = Read("GroundConnected"),
                    nominal = Read("NominalVoltage"), crankVoltage = Read("CrankVoltage");
                if (enable != (defaults.Enabled ? 1 : 0) || active != enable || crank != 0
                    || ignition != (defaults.Ignition ? 1 : 0) || ground != (defaults.GroundConnected ? 1 : 0)
                    || nominal != defaults.NominalVoltage || crankVoltage != defaults.CrankVoltage)
                    residualFaults.Add(FormattableString.Invariant($"Virtual power commands remain changed or pending: Enable={enable}, Active={active}, Crank={crank}, Ignition={ignition}, GroundConnected={ground}, NominalVoltage={nominal} V, CrankVoltage={crankVoltage} V, applied KL30={Read("KL30")} V, KL15={Read("KL15")} V. Restore commands or reset before the next run."));
            }
            if (residualFaults.Count > 0)
            {
                int row = results.FindLastIndex(r => r.Verdict is Verdict.Error or Verdict.Aborted or Verdict.Failed);
                results[row] = results[row] with { Evidence = results[row].Evidence + " | " + string.Join(" | ", residualFaults) };
            }
        }
        if (phaseStarted) FinishPhase();
        var capture = phases.Count > 0 ? phases[^1].Capture :
            new RecordingData(Array.Empty<(string, string)>(), Array.Empty<double>(), Array.Empty<double[]>(), DateTime.UtcNow);

        var verdict = results.Any(r => r.Verdict == Verdict.Aborted) ? Verdict.Aborted
            : results.Any(r => r.Verdict == Verdict.Error) ? Verdict.Error
            : results.Any(r => r.Verdict == Verdict.Failed) ? Verdict.Failed
            : results.Any(r => r.Verdict == Verdict.Passed) ? Verdict.Passed : Verdict.Info;
        return new(sequence.Name, verdict, results.AsReadOnly(), phaseStart, watch.Elapsed, capture)
        { Evidence = evidence, ApplicationName = applicationName, ApplicationBuildSha256 = applicationSha, ExecutionMode = executionMode, InitialPlatformTime = initialPlatformTime, Phases = phases.AsReadOnly(), TriggeredCaptures = triggered.AsReadOnly(),
          Steps = AutomationEvaluation.StepVerdicts(sequence.Blocks, results), ResidualElectricalFaults = residualFaults.AsReadOnly() };
    }

    static bool UsesTime(BlockKind kind) => kind is BlockKind.Wait or BlockKind.WaitUntil or BlockKind.CheckWhile or BlockKind.Ramp or BlockKind.Waveform;

    static ScenarioDefinition? ResolveScenario(IReadOnlyList<ScenarioDefinition> library, string name, out string? problem)
    {
        // Respect the exact name selected in the editor. Older manually authored recipe
        // JSON can still use different casing, but only when that identifies one scenario.
        var exact = library.Where(s => string.Equals(s.Name, name, StringComparison.Ordinal)).Take(2).ToArray();
        var matches = exact.Length != 0 ? exact :
            library.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        problem = matches.Length switch
        {
            0 => $"Unknown scenario '{name}'.",
            > 1 => $"Ambiguous scenario '{name}'. Select its exact, unique name.",
            _ => null
        };
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>Shared, non-executing validation for imported and manually authored blocks.</summary>
    public static string? ValidateBlock(TestBlock block, VariableRegistry? registry = null, IReadOnlyList<ScenarioDefinition>? library = null, IReadOnlyDictionary<string, string>? aliases = null)
    {
        if (!Enum.IsDefined(block.Kind)) return $"Unknown block kind '{block.Kind}'.";
        if (block.Kind == BlockKind.Loop && (!double.IsFinite(block.Value) || block.Value < 0 ||
                block.Value > MaxLoopCount || block.Value != Math.Truncate(block.Value)))
            return $"Loop count must be a whole number 0..{MaxLoopCount}.";
        if (UsesTime(block.Kind))
        {
            if (!double.IsFinite(block.Time) || block.Time < 0 || block.Time > MaxVirtualSeconds)
                return $"Time must be within 0..{MaxVirtualSeconds} s.";
            try { _ = Bench.DurationSteps(block.Time); }
            catch (ArgumentOutOfRangeException e) { return e.Message; }
        }
        if (block.Kind == BlockKind.Step)
        {
            string name = block.Text?.Trim() ?? "";
            if (name.Length is 0 or > 64 || name.Any(char.IsControl)) return "Step name must be 1–64 printable characters.";
        }
        if (block.IsEvaluation && AutomationEvaluation.ValidateShape(block) is { } evaluationProblem) return evaluationProblem;
        if (block.Kind is BlockKind.Check or BlockKind.WaitUntil or BlockKind.CheckWhile or BlockKind.If or BlockKind.EvaluateEventWithin)
        {
            if (!Operators.Contains(block.Operator)) return $"Unknown operator '{block.Operator}'.";
            if (!double.IsFinite(block.Value) || !double.IsFinite(block.Tolerance) || block.Tolerance < 0)
                return "Comparison needs a finite target and a finite, nonnegative tolerance.";
        }
        if (block.Kind == BlockKind.LoadScenario)
        {
            if (string.IsNullOrWhiteSpace(block.Text)) return "Select a scenario.";
            if (library != null && ResolveScenario(library, block.Text, out var problem) == null) return problem;
        }
        if (block.IsEvaluation && registry != null)
        {
            foreach (var reference in AutomationEvaluation.ExtraReferences(block))
            {
                string? path = AutomationVariableAliases.Resolve(reference, aliases);
                if (path is null) return $"Unmapped Automation alias '{reference}'.";
                if (!registry.TryGet(path, out _)) return $"Unknown variable '{path}' (reference '{reference}').";
            }
        }
        if (block.Kind is BlockKind.Write or BlockKind.Ramp or BlockKind.Waveform or BlockKind.Check or BlockKind.WaitUntil or BlockKind.CheckWhile or BlockKind.If or BlockKind.Log or BlockKind.SetPinFault
            || block.IsEvaluation)
        {
            if (string.IsNullOrWhiteSpace(block.Variable)) return "Select a variable.";
            if (block.Variable.StartsWith('$') && !AutomationVariableAliases.ValidName(block.Variable[1..]))
                return $"Invalid Automation alias reference '{block.Variable}'.";
            Variable? variable = null;
            if (registry != null)
            {
                string? path = AutomationVariableAliases.Resolve(block.Variable, aliases);
                if (path is null) return $"Unmapped Automation alias '{block.Variable}'.";
                if (!registry.TryGet(path, out variable!)) return $"Unknown variable '{path}' (reference '{block.Variable}').";
            }
            if (block.Kind == BlockKind.SetPinFault)
            {
                if (!double.IsFinite(block.Value) || block.Value != Math.Truncate(block.Value) || block.Value < 0 || block.Value > 3)
                    return "Electrical fault must be 0 (clear), 1 (open), 2 (ground), or 3 (supply).";
                string candidate = variable?.Path ?? block.Variable;
                if ((!candidate.StartsWith('$') || registry is not null) && (!candidate.StartsWith("IO/", StringComparison.OrdinalIgnoreCase) || !candidate.EndsWith("/Fault", StringComparison.OrdinalIgnoreCase)))
                    return "Select a virtual rack IO/.../Fault variable or an alias to it.";
                if (registry is not null && (variable is not { Writable: true } || !registry.Contains(candidate[..^6] + "/Connected")))
                    return "Select an existing virtual rack fault channel.";
            }
            if (block.Kind == BlockKind.Waveform)
            {
                if (variable is { Writable: false }) return $"'{block.Variable}' is read-only.";
                if (string.IsNullOrWhiteSpace(block.Text)) return "Enter a waveform specification.";
                try { _ = AutomationWaveform.Parse(block.Text, block.Time, variable); }
                catch (ArgumentException ex) { return ex.Message; }
            }
            if (block.Kind is BlockKind.Write or BlockKind.Ramp)
            {
                if (variable is { Writable: false }) return $"'{block.Variable}' is read-only.";
                if (!double.IsFinite(block.Value)) return "Stimulus must be finite.";
                if (variable != null && (block.Value < variable.Min || block.Value > variable.Max))
                    return $"'{block.Variable}' accepts {Num(variable.Min)}..{Num(variable.Max)} {variable.Unit}.";
            }
        }
        return null;
    }

    static string Num(double x) => x.ToString("G6", CultureInfo.InvariantCulture);

    /// <summary>
    /// Checks If/Else/EndIf and Loop/EndLoop nesting. match maps If→Else or EndIf, Else→EndIf, Loop→EndLoop.
    /// </summary>
    public static (Dictionary<int, int> Match, (int Index, string Message)? Error) Structure(IReadOnlyList<TestBlock> blocks)
    {
        var match = new Dictionary<int, int>();
        var open = new Stack<(int Index, BlockKind Kind, bool HasElse)>();
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] == null) return (match, (i, "Missing block."));
            switch (blocks[i].Kind)
            {
                case BlockKind.Step when open.Count > 0:
                    return (match, (i, "A test step must be at the top level, not inside If or Loop."));
                case BlockKind.If:
                case BlockKind.Loop:
                    open.Push((i, blocks[i].Kind, false));
                    break;
                case BlockKind.Else:
                    if (open.Count == 0 || open.Peek().Kind != BlockKind.If || open.Peek().HasElse) return (match, (i, "Else without a matching If."));
                    var top = open.Pop();
                    match[top.Index] = i;
                    open.Push((i, BlockKind.If, true));
                    break;
                case BlockKind.EndIf:
                    if (open.Count == 0 || open.Peek().Kind != BlockKind.If) return (match, (i, "End if without a matching If."));
                    match[open.Pop().Index] = i;
                    break;
                case BlockKind.EndLoop:
                    if (open.Count == 0 || open.Peek().Kind != BlockKind.Loop) return (match, (i, "End loop without a matching Loop."));
                    match[open.Pop().Index] = i;
                    break;
            }
        }
        if (open.Count > 0) return (match, (open.Peek().Index, open.Peek().Kind == BlockKind.Loop ? "Loop is not closed by End loop." : "If is not closed by End if."));
        return (match, null);
    }

    /// <summary>Nesting depth of each block, for indentation in the sequence builder.</summary>
    public static int[] Depths(IReadOnlyList<TestBlock> blocks)
    {
        var depth = new int[blocks.Count];
        int d = 0, step = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            var k = blocks[i].Kind;
            if (k is BlockKind.EndIf or BlockKind.EndLoop or BlockKind.Else) d = Math.Max(0, d - 1);
            if (k == BlockKind.Step) { depth[i] = 0; step = 1; d = 0; continue; }   // blocks of a step are indented under it
            depth[i] = d + step;
            if (k is BlockKind.If or BlockKind.Loop or BlockKind.Else) d++;
        }
        return depth;
    }

    static async Task<BlockResult> ExecuteAsync(Bench bench, TestBlock b, int index, IReadOnlyDictionary<string, string> aliases, Func<Task> step,
        EvaluationTrace? trace = null, double? iterationStart = null)
    {
        if (b.IsEvaluation)
            return AutomationEvaluation.Evaluate(b, index, trace ?? throw new InvalidOperationException("No evaluation recording."), aliases, bench.Variables, bench.Time, iterationStart);
        string? resolved = null;
        string Path() => resolved ??= AutomationVariableAliases.Resolve(b.Variable, aliases)!;
        string d = b.Describe();
        string Value(double x) => x.ToString("G6", CultureInfo.InvariantCulture);
        switch (b.Kind)
        {
            case BlockKind.Comment:
                return new(index, d, Verdict.Info, bench.Time, "");
            case BlockKind.Write:
                bench.Variables.Write(Path(), b.Value);
                return new(index, d, Verdict.Info, bench.Time, $"{b.Variable} = {Value(bench.Variables.Read(Path()))}");
            case BlockKind.SetPinFault:
            {
                string path = Path();
                if (!bench.HasLoadedApplication || bench.Variables.Read(path[..^6] + "/Connected") != 1)
                    throw new InvalidOperationException($"Electrical fault channel '{path}' is not connected in the loaded application.");
                var before = (VirtualPinFault)(int)bench.Variables.Read(path);
                var fault = (VirtualPinFault)(int)b.Value;
                bench.Variables.Write(path, b.Value);
                return new(index, d, Verdict.Info, bench.Time, $"{path}: {before} → {fault}; applied to the virtual pin on the next platform step.");
            }
            case BlockKind.Wait:
                CheckTime(bench, b.Time);
                for (long i = 0, steps = Bench.DurationSteps(b.Time); i < steps; i++) await step();
                return new(index, d, Verdict.Info, bench.Time, "");
            case BlockKind.WaitUntil:
            {
                CheckTime(bench, b.Time);
                var v = bench.Variables[Path()];
                double end = bench.Time + b.Time;
                while (!Compare(v.ReadChecked(), b.Operator, b.Value, b.Tolerance))
                {
                    if (bench.Time >= end - 1e-9)
                        return new(index, d, Verdict.Failed, bench.Time, $"Timeout: {b.Variable} = {Value(v.Read())}");
                    await step();
                }
                return new(index, d, Verdict.Passed, bench.Time, FormattableString.Invariant($"Reached at t = {bench.Time:F2} s ({b.Variable} = {Value(v.Read())})"));
            }
            case BlockKind.Check:
            {
                double actual = bench.Variables[Path()].ReadChecked();
                bool ok = Compare(actual, b.Operator, b.Value, b.Tolerance);
                return new(index, d, ok ? Verdict.Passed : Verdict.Failed, bench.Time, $"{b.Variable} = {Value(actual)}");
            }
            case BlockKind.CheckWhile:
            {
                CheckTime(bench, b.Time);
                var v = bench.Variables[Path()];
                double end = bench.Time + b.Time, min = double.MaxValue, max = double.MinValue;
                while (true)
                {
                    double actual = v.ReadChecked();
                    min = Math.Min(min, actual); max = Math.Max(max, actual);
                    if (!Compare(actual, b.Operator, b.Value, b.Tolerance))
                        return new(index, d, Verdict.Failed, bench.Time, FormattableString.Invariant($"Violated at t = {bench.Time:F2} s: {b.Variable} = {Value(actual)}"));
                    if (bench.Time >= end - 1e-9) break;
                    await step();
                }
                return new(index, d, Verdict.Passed, bench.Time, $"Held for {Value(b.Time)} s (min {Value(min)}, max {Value(max)})");
            }
            case BlockKind.Log:
                return new(index, d, Verdict.Info, bench.Time, $"{b.Variable} = {Value(bench.Variables[Path()].ReadChecked())}");
            case BlockKind.Waveform:
            {
                CheckTime(bench, b.Time);
                var variable = bench.Variables[Path()];
                var waveform = AutomationWaveform.Parse(b.Text, b.Time, variable);
                // Commands apply before each integration interval. The endpoint applies after the last interval,
                // so the next block reads it immediately without advancing virtual time.
                for (long i = 0; i <= waveform.Steps; i++)
                {
                    bench.Variables.Write(Path(), waveform.Sample(i));
                    if (i < waveform.Steps) await step();
                }
                return new(index, d, Verdict.Info, bench.Time, FormattableString.Invariant(
                    $"{waveform.Mode}; {waveform.Steps} × 20 ms; endpoint {variable.Read():G6} {variable.Unit}; target {variable.Path}"));
            }
            case BlockKind.Ramp:
            {
                CheckTime(bench, b.Time);
                var v = bench.Variables[Path()];
                if (!v.Writable) throw new InvalidOperationException($"{b.Variable} is read-only.");
                if (!double.IsFinite(b.Value) || b.Value < v.Min || b.Value > v.Max) throw new ArgumentOutOfRangeException(b.Variable, $"{b.Variable} accepts {Value(v.Min)}..{Value(v.Max)} {v.Unit}.");
                double from = v.Read();
                long steps = Bench.DurationSteps(b.Time);
                if (steps == 0)
                    bench.Variables.Write(Path(), b.Value); // Immediate stimulus; no clock advance.
                for (long i = 1; i <= steps; i++)
                {
                    bench.Variables.Write(Path(), i == steps ? b.Value : from + (b.Value - from) * i / steps);
                    await step();
                }
                return new(index, d, Verdict.Info, bench.Time, $"{b.Variable}: {Value(from)} → {Value(v.Read())} {v.Unit}");
            }
            default:
                throw new NotSupportedException($"Block {b.Kind} is not supported.");
        }
    }

    static void CheckTime(Bench bench, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > MaxVirtualSeconds)
            throw new ArgumentOutOfRangeException(nameof(seconds), $"Time must be within 0..{MaxVirtualSeconds} s.");
        _ = Bench.DurationSteps(seconds);
        if (bench.Time + seconds > MaxVirtualSeconds + 1e-9) throw new InvalidOperationException("Sequence exceeds the 3600 s virtual time limit.");
    }

    // ---------- Built-in test library ----------
    static TestBlock Load(string scenario) => new() { Kind = BlockKind.LoadScenario, Text = scenario };
    static TestBlock Comment(string text) => new() { Kind = BlockKind.Comment, Text = text };
    static TestBlock Wait(double s) => new() { Kind = BlockKind.Wait, Time = s };
    static TestBlock Check(string v, string op, double x, double tol = 0) => new() { Kind = BlockKind.Check, Variable = v, Operator = op, Value = x, Tolerance = tol };
    static TestBlock Until(string v, string op, double x, double timeout) => new() { Kind = BlockKind.WaitUntil, Variable = v, Operator = op, Value = x, Time = timeout };
    static TestBlock While(string v, string op, double x, double s) => new() { Kind = BlockKind.CheckWhile, Variable = v, Operator = op, Value = x, Time = s };
    static TestBlock Write(string v, double x) => new() { Kind = BlockKind.Write, Variable = v, Value = x };
    static TestBlock Log(string v) => new() { Kind = BlockKind.Log, Variable = v };

    public static IReadOnlyList<TestSequence> BuiltIn() => new[]
    {
        new TestSequence { Name = "TC_ACC_Following", Description = "ACC settles behind a slower lead vehicle without contact.", Blocks =
        {
            Load("Manual follow (default)"), Comment("Lead at 50 km/h, ego set speed 80 km/h"),
            While("Simulation/Collision", "==", 0, 25), Check("Plant/EgoSpeed", "==", 50, 1.5),
            Check("Environment/Gap", ">=", 20), Check("ACC/Mode", "==", 1), Log("Environment/Gap")
        }},
        new TestSequence { Name = "TC_ACC_LeadBraking", Description = "Lead brakes to 30 km/h at 4 m/s² and recovers; no contact, gap stays above 5 m.", Blocks =
        {
            Load("Lead vehicle brakes"), While("Environment/Gap", ">", 5, 30), Check("Simulation/Collision", "==", 0), Log("Plant/EgoSpeed")
        }},
        new TestSequence { Name = "TC_AEB_StoppedVehicle_50kph", Description = "AEB/ACC stop before a stationary vehicle from 50 km/h.", Blocks =
        {
            Load("Stopped vehicle 50 km/h"), Until("Plant/EgoSpeed", "<=", 0.1, 15),
            Check("Simulation/Collision", "==", 0), Check("Environment/Gap", ">", 0), Log("Environment/Gap")
        }},
        new TestSequence { Name = "TC_AEB_Limit_100kph", Description = "Documents the AEB design limit: a collision is expected from 100 km/h (closing speed above ~65 km/h).", Blocks =
        {
            Load("Stopped vehicle 100 km/h"), Until("Simulation/Collision", "==", 1, 15), Check("Simulation/ImpactSpeed", ">", 0), Log("Simulation/ImpactSpeed")
        }},
        new TestSequence { Name = "TC_FI_RadarDropout", Description = "Radar invalid 5–8 s: controller degrades to zero request and recovers afterwards.", Blocks =
        {
            Load("Radar dropout"), Wait(6), Check("ACC/Mode", "==", 3), Check("ACC/AccelRequest", "==", 0),
            Until("ACC/Mode", "!=", 3, 3), Check("ACC/RadarValidIn", "==", 1)
        }},
        new TestSequence { Name = "TC_BUS_RadarTimeout", Description = "RDR_Object not sent 5–8 s: COM timeout (60 ms) substitutes invalid; recovers when frames return.", Blocks =
        {
            Load("Radar CAN message loss"), Wait(5.1), Check("ACC/RadarValidIn", "==", 0), Check("ACC/Mode", "==", 3),
            Wait(3), Check("ACC/RadarValidIn", "==", 1)
        }},
        new TestSequence { Name = "TC_AEB_Pedestrian", Description = "AEB brakes for a crossing pedestrian; no contact.", Blocks =
        {
            Load("Pedestrian crossing"), Until("ACC/AebActive", "==", 1, 8), While("Simulation/Collision", "==", 0, 7), Log("Plant/EgoSpeed")
        }},
        new TestSequence { Name = "TC_ACC_CutIn", Description = "A slower car cuts in 25 m ahead; ACC/AEB adapt without contact.", Blocks =
        {
            Load("Cut-in"), While("Simulation/Collision", "==", 0, 20), Check("Plant/EgoSpeed", "<=", 81), Log("Environment/Gap")
        }},
        new TestSequence { Name = "TC_ACC_LeadSpeedSweep", Description = "Stimulus loop: the lead speed ramps 30 ↔ 70 km/h three times; ACC must never touch the lead.", Blocks =
        {
            Load("Manual follow (default)"),
            new() { Kind = BlockKind.Loop, Value = 3 },
                new() { Kind = BlockKind.Ramp, Variable = "Environment/LeadSpeed", Value = 30, Time = 4 },
                While("Simulation/Collision", "==", 0, 8),
                new() { Kind = BlockKind.Ramp, Variable = "Environment/LeadSpeed", Value = 70, Time = 4 },
                While("Simulation/Collision", "==", 0, 8),
            new() { Kind = BlockKind.EndLoop },
            new() { Kind = BlockKind.If, Variable = "Plant/EgoSpeed", Operator = ">", Value = 60 },
                Check("Environment/Gap", ">=", 15),
            new() { Kind = BlockKind.Else },
                Log("Environment/Gap"),
            new() { Kind = BlockKind.EndIf },
            Check("Simulation/Collision", "==", 0)
        }},
        new TestSequence { Name = "TC_CAL_TimeGap", Description = "Calibration: a larger time gap gives a larger steady-state gap.", Blocks =
        {
            Load("Manual follow (default)"), Write("Parameters/TimeGap", 2.5), Wait(40),
            Check("Environment/Gap", ">=", 36, 0.5), Check("Simulation/Collision", "==", 0)
        }},
    };

    // ---------- Persistence and reporting ----------
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string ToJson(IEnumerable<TestSequence> sequences) => JsonSerializer.Serialize(sequences.ToList(), Json);
    public static List<TestSequence> FromJson(string json)
    {
        var list = JsonImport.Deserialize<List<TestSequence>>(json, Json, "Sequence file") ?? throw new InvalidDataException("Empty sequence file.");
        foreach (var s in list)
        {
            if (s == null || string.IsNullOrWhiteSpace(s.Name)) throw new InvalidDataException("Sequence without name.");
            s.TriggeredCapture?.ValidateShape();
            if (s.Blocks == null) throw new InvalidDataException($"{s.Name}: missing block list.");
            for (int i = 0; i < s.Blocks.Count; i++)
            {
                var problem = s.Blocks[i] is { } block ? ValidateBlock(block) : "Missing block.";
                if (problem != null) throw new InvalidDataException($"{s.Name}, block {i + 1}: {problem}");
            }
            if (Structure(s.Blocks).Error is { } e) throw new InvalidDataException($"{s.Name}, block {e.Index + 1}: {e.Message}");
        }
        return list;
    }

    /// <summary>Self-contained HTML report with verdict summary, block table and signal plots per sequence.</summary>
    public static string HtmlReport(IEnumerable<SequenceResult> results, string title = "Test report", ReportOptions? options = null)
    {
        var o = options ?? ReportOptions.Default;
        var list = results.ToList();
        var b = new StringBuilder();
        string E(string s) => WebUtility.HtmlEncode(s);
        string Color(Verdict v) => v switch { Verdict.Passed => "#1e7d32", Verdict.Failed => "#c62828", Verdict.Error => "#8e24aa", _ => "#546e7a" };
        b.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title><style>")
         .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#1f2933}table{border-collapse:collapse;width:100%;margin:8px 0 20px}")
         .Append("td,th{border:1px solid #cfd8dc;padding:4px 8px;text-align:left;font-size:13px}th{background:#eceff1}")
         .Append(".v{color:#fff;padding:1px 8px;border-radius:3px;font-weight:600}h2{border-bottom:2px solid #1565c0;padding-bottom:4px}")
         .Append("</style></head><body>");
        b.Append("<h1>").Append(E(title)).Append("</h1><p>Generated ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
         .Append(" · Global Scalar HIL Testing Setup · virtual model only, not production ECU validation. Report contents: ").Append(E(o.Describe())).Append(".</p>");
        b.Append("<table><tr><th>Sequence</th><th>Verdict</th><th>Virtual time</th><th>Blocks</th></tr>");
        foreach (var r in list)
            b.Append("<tr><td>").Append(E(r.Name)).Append("</td><td><span class=v style=\"background:").Append(Color(r.Verdict)).Append("\">")
             .Append(r.Verdict).Append("</span></td><td>").Append(r.VirtualDuration.ToString("F2", CultureInfo.InvariantCulture)).Append(" s</td><td>")
             .Append(r.Blocks.Count).Append("</td></tr>");
        b.Append("</table>");
        foreach (var r in list)
        {
            b.Append("<h2>").Append(E(r.Name)).Append(" — <span class=v style=\"background:").Append(Color(r.Verdict)).Append("\">").Append(r.Verdict).Append("</span></h2>");
            b.Append("<p>Execution mode: ").Append(E(r.ExecutionMode)).Append(" · Initial platform time: ").Append(r.InitialPlatformTime.ToString("F2", CultureInfo.InvariantCulture)).Append(" s");
            if (o.IncludeSetupFingerprint)
                b.Append("<br>Execution application: ").Append(E(r.ApplicationName)).Append("<br>Application build SHA-256: <code>")
                 .Append(E(r.ApplicationBuildSha256 ?? "not applicable (standalone offline)")).Append("</code>");
            b.Append("</p>");
            if (r.Pacing is { } pacing)
                b.Append("<p>Timing evidence: ").Append(E(pacing.Describe())).Append("</p>");
            if (o.IncludeSetupFingerprint && r.Evidence is { } e)
                b.Append("<p>Run ID: ").Append(e.RunId).Append(" · UTC start: ").Append(e.StartedUtc.ToString("O", CultureInfo.InvariantCulture))
                 .Append(" · Initial scenario: ").Append(E(e.InitialScenario)).Append("<br>Sequence SHA-256: <code>").Append(e.SequenceSha256)
                 .Append("</code><br>Setup SHA-256: <code>").Append(e.SetupSha256)
                 .Append("</code><br>").Append(E(e.BusManipulation.Describe()))
                 .Append("<br>Virtual ECUs under test (Rx): ").Append(E(e.EcusUnderTest.Count == 0 ? "none" : string.Join(", ", e.EcusUnderTest)))
                 .Append("<br>Automation aliases: ")
                 .Append(E(e.VariableAliases.Count == 0 ? "none" :
                     string.Join(", ", e.VariableAliases.Select(x => "$" + x.Key + " → " + x.Value)))).Append("</p>");
            if (o.IncludeStepSummary && r.Steps.Count > 0)
                b.Append("<h3>Test steps</h3>").Append(AutomationReport.StepTableHtml(r));
            bool steps = r.Steps.Count > 0;
            if (o.IncludeEvidenceTable)
            {
                b.Append("<table><tr><th>#</th><th>Phase</th>").Append(steps ? "<th>Step</th>" : "").Append("<th>Block</th><th>Verdict</th><th>Phase t [s]</th><th>Evidence</th></tr>");
                foreach (var x in r.Blocks)
                {
                    b.Append("<tr><td>").Append(x.Index + 1).Append("</td><td>").Append(x.Phase == 0 ? "–" : x.Phase.ToString(CultureInfo.InvariantCulture)).Append("</td><td>");
                    if (steps) b.Append(E(x.Step ?? "–")).Append("</td><td>");
                    b.Append(E(x.Block)).Append("</td><td style=\"color:").Append(Color(x.Verdict))
                     .Append(";font-weight:600\">").Append(x.Verdict).Append("</td><td>").Append(x.Time.ToString("F2", CultureInfo.InvariantCulture))
                     .Append("</td><td>").Append(E(x.Evidence)).Append("</td></tr>");
                }
                b.Append("</table>");
            }
            if (o.IncludeEvaluationPlots && r.Blocks.Any(x => x.Plot is not null))
                b.Append("<h3>Evaluation plots</h3>").Append(AutomationReport.EvaluationPlotsHtml(r));
            if (r.Phases.Count == 0 && o.IncludeSignalPlots) b.Append(Plot(r.Capture));
            foreach (var phase in r.Phases)
            {
                b.Append("<h3>Phase ").Append(phase.Number).Append(": ").Append(E(phase.Scenario)).Append("</h3><p>Run offset ")
                 .Append(phase.StartInRun.ToString("F2", CultureInfo.InvariantCulture)).Append(" s · Duration ")
                 .Append(phase.Duration.ToString("F2", CultureInfo.InvariantCulture)).Append(" s · ")
                 .Append(phase.Capture.SampleCount).Append(" samples; plotted against phase-local time.</p>");
                if (o.IncludeSignalPlots) b.Append(Plot(phase.Capture));
                foreach (var capture in r.TriggeredCaptures.Where(c => c.Phase == phase.Number))
                {
                    string Condition(RecorderTrigger t) => $"{t.Mode}: {t.Variable} {t.Operator} {Num(t.Value)}";
                    b.Append("<h4>Triggered capture (separate from default evidence)</h4><p>").Append(E(capture.Status))
                     .Append(" · Start: ").Append(E(Condition(capture.Settings.Start)))
                     .Append(" · Stop: ").Append(E(capture.Settings.Stop is { } stop ? Condition(stop) : "Not configured"))
                     .Append(" · Raster: ").Append(Num(capture.Settings.Downsample * Simulation.StepSeconds))
                     .Append(" s · Pre-trigger: ").Append(Num(capture.Settings.PreTrigger))
                     .Append(" s · Duration limit: ").Append(Num(capture.Settings.StopAfter))
                     .Append(" s (0 = off) · Start t: ").Append(capture.StartTime is { } start ? Num(start) : "–")
                     .Append(" · Stop condition t: ").Append(capture.StopTime is { } end ? Num(end) : "–")
                     .Append(" · Samples: ").Append(capture.Data?.SampleCount ?? 0)
                     .Append(" · Channels: ").Append(E(string.Join(", ", capture.Settings.Channels))).Append("</p>");
                    if (o.IncludeSignalPlots && capture.Data is { } data) b.Append(Plot(data));
                }
            }
        }
        b.Append("</body></html>");
        return b.ToString();
    }

    /// <summary>PDF report with the same contents and options as <see cref="HtmlReport"/>.</summary>
    public static byte[] PdfReport(IEnumerable<SequenceResult> results, string title = "Test report", ReportOptions? options = null) =>
        AutomationReport.Pdf(results, title, options);

    static string Plot(RecordingData data)
    {
        if (data.SampleCount < 2) return "";
        var b = new StringBuilder("<div style=\"display:flex;flex-wrap:wrap;gap:12px\">");
        string[] colors = { "#1565c0", "#ef6c00", "#2e7d32", "#6a1b9a", "#455a64" };
        for (int c = 0; c < data.Channels.Count; c++)
        {
            var values = data.Values[c];
            double min = values.Min(), max = values.Max();
            if (max - min < 1e-9) { max += 1; min -= 1; }
            double t0 = data.Time[0], t1 = data.Time[^1];
            var points = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                double x = 40 + 330 * (data.Time[i] - t0) / Math.Max(1e-9, t1 - t0);
                double y = 10 + 110 * (1 - (values[i] - min) / (max - min));
                points.Append(x.ToString("F1", CultureInfo.InvariantCulture)).Append(',').Append(y.ToString("F1", CultureInfo.InvariantCulture)).Append(' ');
            }
            b.Append("<svg width=\"380\" height=\"150\" style=\"border:1px solid #cfd8dc\"><text x=\"4\" y=\"140\" font-size=\"11\">")
             .Append(WebUtility.HtmlEncode(FormattableString.Invariant($"{data.Channels[c].Path} [{data.Channels[c].Unit}]  {min:G4} … {max:G4}")))
             .Append("</text><polyline fill=\"none\" stroke=\"").Append(colors[c % colors.Length]).Append("\" stroke-width=\"1.5\" points=\"")
             .Append(points).Append("\"/></svg>");
        }
        return b.Append("</div>").ToString();
    }
}
