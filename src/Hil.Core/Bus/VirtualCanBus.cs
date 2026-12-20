using System.Globalization;
using System.Text;

namespace Hil.Core.Bus;

public enum MappingDirection { ModelToBus, BusToModel }

/// <summary>Connects a DBC signal to a model variable (Bus Manager "signal mapping").</summary>
public sealed record SignalMapping(string Signal, string Variable, MappingDirection Direction, double TimeoutSubstitute = 0);

public sealed record AliveCounterConfig(string Signal, int Width);

public sealed record CanFrame(double Time, uint Id, string Name, byte[] Data, string Direction, string Decoded)
{
    public bool Extended => (Id & 0x80000000u) != 0;
    public uint CanId => Id & 0x1FFFFFFFu;
    public string DisplayId => CanId.ToString("X", CultureInfo.InvariantCulture) + (Extended ? "x" : "");
}

/// <summary>A legacy row retained unbound pending an explicit choice.</summary>
public sealed record PendingBusMapping(int Index, SignalMapping Mapping, IReadOnlyList<string> Candidates, bool Quarantined = false);

/// <summary>
/// Virtual CAN channel with restbus simulation. Every cyclic message is packed from mapped model variables
/// at its GenMsgCycleTime, written to the trace, and delivered to the receiving ECU (the ACC model):
/// BusToModel mappings write the decoded value into the model. If a received message is missing for more
/// than 3 cycle times the receiver substitutes TimeoutSubstitute (like a COM timeout in AUTOSAR).
/// For a multiplexed message, only the last received branch is supervised, plus always-active signals.
/// Manipulation: per-signal override values and per-message transmission switches.
/// </summary>
public sealed class VirtualCanBus
{
    public const int TraceCapacity = 5000;
    readonly LinkedList<CanFrame> trace = new();
    readonly Dictionary<string, CanFrame> latest = new(StringComparer.Ordinal);
    readonly Dictionary<uint, long> nextDueMs = new();
    readonly Dictionary<uint, byte[]> lastChangePayload = new();
    readonly Dictionary<uint, double> lastTxMs = new();
    readonly HashSet<string> oneShotMessages = new(StringComparer.Ordinal);
    public int PendingOneShotCount => oneShotMessages.Count;
    /// <summary>Queue one virtual frame at the next processing boundary; no physical transmission.</summary>
    public void QueueSendOnce(string messageName)
    {
        if (!Enabled || ReplayArmed) throw new InvalidOperationException("Enable restbus and stop replay before sending.");
        if (Database.FindMessage(messageName) is null) throw new ArgumentException("Select a message from the current matrix.");
        if (DisabledMessages.Contains(messageName)) throw new InvalidOperationException("Enable the selected message before sending.");
        oneShotMessages.Add(messageName);
    }
    readonly Dictionary<uint, double> lastReceived = new();
    readonly Dictionary<string, ulong> lastMultiplexValues = new(StringComparer.Ordinal);
    readonly Dictionary<uint, int> aliveCounters = new();
    readonly HashSet<(string Signal, string Path)> activeTimeouts = new();
    bool useSampleAliveCounter;
    Dictionary<string, AliveCounterConfig>? counters;
    public List<AliveCounterConfig>? ConfiguredAliveCounters() => counters?.Values.ToList();

    // ---- ECU roles: which nodes of the matrix are real ECUs under test, and which are simulated (restbus).
    // The simulator transmits the frames of simulated ECUs (Tx) and receives those of the ECU under test (Rx).
    HashSet<string>? ecusUnderTest; // null = default for the loaded matrix
    static readonly string[] SampleEcusUnderTest = ["ACC"];
    IReadOnlyCollection<string> DefaultEcusUnderTest => useSampleAliveCounter ? SampleEcusUnderTest : [];
    /// <summary>Nodes whose frames the simulator receives. The training matrix defaults to ACC; imported matrices to none.</summary>
    public IReadOnlyCollection<string> EcusUnderTest => ecusUnderTest ?? DefaultEcusUnderTest;
    public bool IsUnderTest(string node) => EcusUnderTest.Contains(node);
    /// <summary>Explicit role selection for the project file; null while the matrix default applies.</summary>
    public List<string>? ConfiguredEcusUnderTest() => ecusUnderTest?.Order(StringComparer.Ordinal).ToList();

    public void ConfigureEcusUnderTest(IEnumerable<string>? nodes)
    {
        if (nodes is null) { ecusUnderTest = null; return; }
        var next = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
            if (node is null || !Database.Nodes.Contains(node) || !next.Add(node))
                throw new InvalidDataException($"ECU under test '{node}' must be a unique node of the communication matrix.");
        ecusUnderTest = next.SetEquals(DefaultEcusUnderTest) ? null : next;
    }

    public void SetEcuRole(string node, bool underTest)
    {
        if (node is null || !Database.Nodes.Contains(node))
            throw new InvalidDataException($"ECU '{node}' is not a node of the communication matrix.");
        var next = EcusUnderTest.ToList();
        next.Remove(node);
        if (underTest) next.Add(node);
        ConfigureEcusUnderTest(next);
    }

    /// <summary>Compare configuration only, not runtime trace, overrides or switch states.</summary>
    internal bool ConfigurationEquals(VirtualCanBus other)
    {
        // SourceText is immutable: normal ticks share the same string reference.
        if (Database.SourceText != other.Database.SourceText || Mappings.Count != other.Mappings.Count ||
            pendingMappings.Count != other.pendingMappings.Count || (counters is null) != (other.counters is null))
            return false;
        if ((ecusUnderTest is null) != (other.ecusUnderTest is null) ||
            (ecusUnderTest is not null && !ecusUnderTest.SetEquals(other.ecusUnderTest!))) return false;
        for (int i = 0; i < Mappings.Count; i++) if (Mappings[i] != other.Mappings[i]) return false;
        for (int i = 0; i < pendingMappings.Count; i++)
        {
            var a = pendingMappings[i]; var b = other.pendingMappings[i];
            if (a.Index != b.Index || a.Mapping != b.Mapping || a.Quarantined != b.Quarantined ||
                a.Candidates.Count != b.Candidates.Count) return false;
            for (int j = 0; j < a.Candidates.Count; j++) if (a.Candidates[j] != b.Candidates[j]) return false;
        }
        if (counters is not null)
        {
            if (counters.Count != other.counters!.Count) return false;
            foreach (var pair in counters)
                if (!other.counters.TryGetValue(pair.Key, out var value) || pair.Value != value) return false;
        }
        return true;
    }

    public static bool IsAliveCounterCandidate(DbcMessage message, DbcSignal signal) =>
        message.HasCyclicSchedule && !signal.IsMultiplexer && signal.MultiplexValue is null &&
        !signal.Signed && signal.ValueType == DbcValueType.Integer && signal.Factor == 1 && signal.Offset == 0 &&
        signal.Length is >= 1 and <= 16;

    public void ConfigureAliveCounters(IEnumerable<AliveCounterConfig>? settings)
    {
        var next = settings is null ? null : new Dictionary<string, AliveCounterConfig>(StringComparer.Ordinal);
        if (settings is not null)
            foreach (var config in settings)
            {
                var signal = config is null ? null : ResolveSignal(config.Signal);
                if (signal is null || config!.Signal != SignalKey(signal) ||
                    Database.FindMessage(signal.Message) is not { } message || !IsAliveCounterCandidate(message, signal) ||
                    config.Width != signal.Length || ((signal.Min != 0 || signal.Max != 0) &&
                    (signal.Min > 0 || signal.Max < (1 << config.Width) - 1)))
                    throw new InvalidDataException("Alive counter needs a qualified cyclic, unconditional, unsigned, unscaled DBC signal with matching width (1–16) and full raw range.");
                if (!next!.TryAdd(signal.Message, config))
                    throw new InvalidDataException($"Only one alive counter may be configured for {signal.Message}.");
                if (Mappings.Any(m => m?.Direction == MappingDirection.ModelToBus && ResolveSignal(m.Signal) == signal))
                    throw new InvalidDataException($"Remove the ModelToBus mapping on {config.Signal} before configuring its counter.");
            }
        foreach (var message in Database.Messages)
            if (counters?.GetValueOrDefault(message.Name) != next?.GetValueOrDefault(message.Name) ||
                (counters is null) != (next is null))
                aliveCounters.Remove(message.Id);
        counters = next;
    }

    static readonly string NormalizedSampleDbc = NormalizeLineEnds(DbcDatabase.SampleDbc);
    static string NormalizeLineEnds(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n');

    public DbcDatabase Database { get; private set; }
    public List<SignalMapping> Mappings { get; } = new();
    readonly List<PendingBusMapping> pendingMappings = new();
    public IReadOnlyList<PendingBusMapping> PendingMappings => pendingMappings.AsReadOnly();

    /// <summary>Serialize all rows, including the original unresolved rows at their original positions.</summary>
    public List<SignalMapping> ConfiguredMappings()
    {
        var configured = Mappings.ToList();
        foreach (var pending in pendingMappings)
            configured.Insert(Math.Min(pending.Index, configured.Count), pending.Mapping);
        return configured;
    }

    public void ApplyRepairedMappings(IEnumerable<SignalMapping> mappings, VariableRegistry variables, IReadOnlySet<int>? removedQuarantined = null)
    {
        var repaired = mappings.ToList();
        // Every unresolved row must be explicitly resolved, including rows with identical old values.
        foreach (var skipped in pendingMappings.Where(p => p.Quarantined))
            if (removedQuarantined?.Contains(skipped.Index) != true)
                throw new InvalidOperationException($"Explicitly remove quarantined mapping '{skipped.Mapping.Signal}' before applying.");
        foreach (var group in pendingMappings.Where(p => !p.Quarantined).GroupBy(p => p.Mapping))
        {
            var original = group.Key;
            var candidates = group.First().Candidates;
            bool Matches(SignalMapping m) => m.Direction == original.Direction && m.Variable == original.Variable
                && m.TimeoutSubstitute.Equals(original.TimeoutSubstitute) && candidates.Contains(m.Signal, StringComparer.Ordinal);
            if (repaired.Count(Matches) < Mappings.Count(Matches) + group.Count())
                throw new InvalidOperationException($"Resolve each '{original.Signal}' row to a listed Message/Signal before applying.");
        }
        var candidate = new VirtualCanBus(Database, repaired);
        candidate.ConfigureAliveCounters(ConfiguredAliveCounters());
        var errors = candidate.ValidateMappings(variables).ToArray();
        if (errors.Length > 0) throw new InvalidOperationException(string.Join(" ", errors));
        Mappings.Clear();
        Mappings.AddRange(repaired);
        pendingMappings.Clear();
    }

    public string? RepairMessage => pendingMappings.Count == 0 ? null
        : $"Bus mapping repair required: {pendingMappings.Count} unresolved row(s). Open Bus Manager → Signal mapping.";
    /// <summary>Qualified DBC signal key, or unambiguous legacy name, to forced physical value.</summary>
    public Dictionary<string, double> Overrides { get; } = new();
    /// <summary>Messages (by name) whose transmission is switched off by the user.</summary>
    public HashSet<string> DisabledMessages { get; } = new();
    public bool Enabled { get; set; } = true;
    public long FrameCount { get; private set; }
    /// <summary>Number of frames evicted from the bounded monitor since trace clear/reset.</summary>
    public long TraceDroppedCount { get; private set; }
    /// <summary>Wall-clock time the monitor first observed a virtual frame.</summary>
    public DateTime? TraceStartUtc { get; private set; }
    public bool TraceIsPartial => TraceDroppedCount > 0;
    public long TraceVersion { get; private set; }
    // Configuration faults are fatal. Invalid runtime data suppresses only affected frames.
    public string? MappingFault { get; private set; }
    readonly Dictionary<string, HashSet<string>> suppressedOutputs = new(StringComparer.Ordinal);
    public bool HasOutputSuppression(string message) => suppressedOutputs.ContainsKey(message);
    public int SuppressedOutputSignalCount => suppressedOutputs.Values.Sum(signals => signals.Count);

    void UpdateOutputSuppression(string message, HashSet<string>? invalid)
    {
        if (suppressedOutputs.TryGetValue(message, out var previous))
            foreach (string key in previous.Order(StringComparer.Ordinal))
                if (invalid?.Contains(key) != true) InputApplied?.Invoke("CanTxQualitySuppressionEnded", key, 0);
        if (invalid is null || invalid.Count == 0) { suppressedOutputs.Remove(message); return; }
        foreach (string key in invalid.Order(StringComparer.Ordinal))
            if (previous?.Contains(key) != true) InputApplied?.Invoke("CanTxQualitySuppressed", key, 1);
        suppressedOutputs[message] = invalid;
    }
    public IReadOnlyCollection<CanFrame> Trace => trace;
    public event Action<CanFrame>? FrameTransmitted;
    /// <summary>A changed decoded input, timeout entry, or resumed reception at the model update boundary.</summary>
    public event Action<string, string, double>? InputApplied;

    public VirtualCanBus() : this(DbcDatabase.Parse(DbcDatabase.SampleDbc), DefaultMappings()) { }

    public VirtualCanBus(DbcDatabase database, IEnumerable<SignalMapping> mappings)
    {
        Database = database;
        useSampleAliveCounter = NormalizeLineEnds(database.SourceText) == NormalizedSampleDbc;
        Mappings.AddRange(mappings);
    }

    public static IEnumerable<SignalMapping> DefaultMappings() => new SignalMapping[]
    {
        new("RDR_ObjDistance", "Sensor/Radar/ObjDistance", MappingDirection.ModelToBus),
        new("RDR_ObjRelSpeed", "Sensor/Radar/ObjRelSpeed", MappingDirection.ModelToBus),
        new("RDR_ObjValid", "Sensor/Radar/ObjValid", MappingDirection.ModelToBus),
        new("RDR_ObjValid", "ACC/RadarValidIn", MappingDirection.BusToModel, 0),
        new("ESP_VehSpeed", "Plant/EgoSpeed", MappingDirection.ModelToBus),
        new("ACC_Mode", "ACC/Mode", MappingDirection.ModelToBus),
        new("ACC_AccelRequest", "ACC/AccelRequest", MappingDirection.ModelToBus),
        new("ACC_SetSpeed", "ACC/SetSpeed", MappingDirection.ModelToBus),
        new("ACC_AebActive", "ACC/AebActive", MappingDirection.ModelToBus),
    };

    public void Load(DbcDatabase database, IEnumerable<SignalMapping> mappings, IEnumerable<PendingBusMapping>? pending = null)
    {
        Database = database;
        useSampleAliveCounter = NormalizeLineEnds(database.SourceText) == NormalizedSampleDbc;
        pendingMappings.Clear();
        if (pending is not null) pendingMappings.AddRange(pending);
        Mappings.Clear();
        Mappings.AddRange(mappings);
        counters = null;
        ecusUnderTest = null;
        Overrides.Clear();
        DisabledMessages.Clear();
        Reset();
    }

    public void Reset()
    {
        StopReplay();
        ClearTrace(); nextDueMs.Clear(); lastReceived.Clear(); aliveCounters.Clear(); FrameCount = 0;
        activeTimeouts.Clear();
        lastMultiplexValues.Clear(); lastChangePayload.Clear(); lastTxMs.Clear(); oneShotMessages.Clear();
        MappingFault = null;
        suppressedOutputs.Clear();
    }

    public void ClearTrace()
    {
        trace.Clear();
        latest.Clear();
        TraceDroppedCount = 0;
        TraceStartUtc = null;
        TraceVersion++;
    }

    public static string SignalKey(DbcSignal signal) => $"{signal.Message}/{signal.Name}";
    public DbcSignal? ResolveSignal(string? key) => string.IsNullOrWhiteSpace(key) ? null : Database.FindSignal(key);

    public bool TryGetOverride(DbcSignal signal, out double value) =>
        Overrides.TryGetValue(SignalKey(signal), out value) ||
        (Overrides.TryGetValue(signal.Name, out value) && ResolveSignal(signal.Name) == signal);

    public CanFrame? LatestFrame(string messageName) => latest.GetValueOrDefault(messageName);

    /// <summary>At most count entries, newest first; never scans the complete buffer.</summary>
    public IEnumerable<CanFrame> LatestFrames(int count)
    {
        for (var n = trace.Last; n != null && count-- > 0; n = n.Previous)
            yield return n.Value;
    }

    static bool CanWrite(Variable target, double value) =>
        target.Writable && double.IsFinite(value) && value >= target.Min && value <= target.Max;

    /// <summary>Checks completeness, unique destinations and writable receive targets.</summary>
    public IEnumerable<string> ValidateMappings(VariableRegistry variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (RepairMessage is { } repair) yield return repair;
        var transmitRows = new Dictionary<string, int>(StringComparer.Ordinal);
        var receiveRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int row = 0;
        foreach (var mapping in Mappings)
        {
            row++;
            if (mapping is null)
            {
                yield return $"Mapping #{row} is empty.";
                continue;
            }
            if (!Enum.IsDefined(mapping.Direction))
            {
                yield return $"Mapping #{row} has unknown direction {(int)mapping.Direction}.";
                continue;
            }
            if (ResolveSignal(mapping.Signal) is not { } signal)
            {
                yield return string.IsNullOrWhiteSpace(mapping.Signal)
                    ? $"Mapping #{row} has no signal."
                    : Database.IsQuarantinedSignal(mapping.Signal)
                        ? $"Mapping #{row}: signal '{mapping.Signal}' may refer to a quarantined DBC message. Explicit repair is required."
                        : $"Mapping #{row}: signal '{mapping.Signal}' is missing or ambiguous; use Message/Signal.";
                continue;
            }
            if (string.IsNullOrWhiteSpace(mapping.Variable) || !variables.TryGet(mapping.Variable, out var variable))
            {
                yield return string.IsNullOrWhiteSpace(mapping.Variable)
                    ? $"Mapping #{row} has no variable."
                    : $"Mapping #{row}: variable '{mapping.Variable}' does not exist.";
                continue;
            }
            if (mapping.Direction == MappingDirection.ModelToBus)
            {
                // Normalize a unique legacy name to its canonical message/signal key.
                var key = SignalKey(signal);
                if (counters?.GetValueOrDefault(signal.Message)?.Signal == key)
                    yield return $"Mapping #{row} conflicts with generated alive counter {key}.";
                if (!transmitRows.TryAdd(key, row))
                    yield return $"Mappings #{transmitRows[key]} and #{row} both supply CAN signal '{key}'. Keep one ModelToBus source.";
                continue;
            }
            if (!receiveRows.TryAdd(variable.Path, row))
                yield return $"Mappings #{receiveRows[variable.Path]} and #{row} both write variable '{variable.Path}'. Keep one BusToModel source.";
            if (!variable.Writable)
                yield return $"Mapping #{row}: variable '{variable.Path}' is read-only and cannot receive bus data.";
            else if (!CanWrite(variable, mapping.TimeoutSubstitute))
                yield return $"Mapping #{row}: timeout substitute for '{variable.Path}' must be finite and in [{variable.Min.ToString(CultureInfo.InvariantCulture)}, {variable.Max.ToString(CultureInfo.InvariantCulture)}].";
        }
    }

    VirtualBusCapture.Entry[]? replay;
    double replayOrigin;
    int replayCursor;

    public bool ReplayArmed => replay is not null;
    public bool ReplayComplete => replay is not null && replayCursor == replay.Length;
    /// <summary>What the armed replay holds (format, frame count, ignored events); null when no replay is armed.</summary>
    public string? ReplaySummary { get; private set; }
    /// <summary>Arms a native virtual capture or a Vector ASC log for replay through the loaded matrix.</summary>
    public void ArmReplay(string capture, double time)
    {
        if (!Enabled || !double.IsFinite(time) || time < 0)
            throw new InvalidOperationException("Replay requires an enabled virtual bus and a valid virtual clock.");
        var imported = VirtualBusCapture.Import(capture);
        var frames = imported.Frames;
        ReplaySummary = imported.Summary;
        replayOrigin = time;
        lastReceived.Clear();
        lastMultiplexValues.Clear();
        activeTimeouts.Clear();
        oneShotMessages.Clear(); lastChangePayload.Clear(); lastTxMs.Clear();
        replay = frames;
        replayCursor = 0;
    }
    public void StopReplay() { replay = null; replayCursor = 0; ReplaySummary = null; }

    /// <summary>
    /// Generates all frames due in [t,t+windowSeconds) with distinct bus timestamps.
    /// The model is fixed-step: each window holds the current model outputs, and receives
    /// the latest bus input before its next integration step. A zero window processes t only.
    /// </summary>
    public void Process(double t, VariableRegistry variables, ISet<string>? suppressed = null, double windowSeconds = 0,
        IReadOnlySet<string>? loadedCanInputs = null, IReadOnlySet<string>? loadedCanOutputs = null)
    {
        MappingFault = null;
        if (!Enabled) return;
        // The mapping list is editable by API clients: fail before changing trace, schedule,
        // or model inputs even if the caller bypassed the project or desktop preflight.
        MappingFault = ValidateMappings(variables).FirstOrDefault();
        if (MappingFault is not null) return;
        const double epsilonMs = 1e-6;
        double startMs = t * 1000.0;
        double endMs = (t + windowSeconds) * 1000.0;
        var resolved = Mappings.Select(m => (Map: m, Signal: ResolveSignal(m.Signal)))
            // A loaded ConfigurationDesk-style application determines which CAN
            // input model ports are connected. Standalone core-test benches pass
            // null and retain direct mapping behavior for protocol unit tests.
            .Where(x => x.Signal is not null &&
                (x.Map.Direction != MappingDirection.BusToModel ||
                 loadedCanInputs is null || loadedCanInputs.Contains(x.Map.Variable)) &&
                (x.Map.Direction != MappingDirection.ModelToBus || loadedCanOutputs is null || loadedCanOutputs.Contains(x.Map.Variable)))
            .ToLookup(x => SignalKey(x.Signal!));
        if (replay is { } playback)
        {
            // This mode replaces virtual restbus traffic until explicitly stopped.
            // No hardware adapter is involved; unmatched frames remain trace-only.
            while (replayCursor < playback.Length)
            {
                var entry = playback[replayCursor];
                double due = replayOrigin + entry.Seconds;
                if (windowSeconds > 0 ? due >= t + windowSeconds - 1e-9 : due > t + 1e-9) break;
                replayCursor++;
                if (due < t - 1e-9) continue; // never burst missed frames after a pause
                var message = Database.Messages.FirstOrDefault(m => m.Id == entry.EncodedId && m.Dlc == entry.Data.Length);
                var bytes = entry.Data.ToArray();
                if (message is null)
                    Add(new CanFrame(due, entry.EncodedId, "Unmapped replay", bytes, "Rx", ""));
                else
                {
                    ulong? selector = message.ReadMultiplexValue(bytes);
                    Deliver(message, due, bytes, selector, message.ActiveSignals(selector), "Rx");
                }
            }
        }
        else
        {
            var schedule = new List<(double Due, int Index, DbcMessage Message, bool Manual, bool Change)>();
            for (int index = 0; index < Database.Messages.Count; index++)
            {
                var msg = Database.Messages[index];
                bool emit = !DisabledMessages.Contains(msg.Name) && !(suppressed?.Contains(msg.Name) ?? false);
                // A one-shot is consumed on the next processing boundary, even if the
                // message becomes disabled or a scenario suppresses it before dispatch.
                bool manual = oneShotMessages.Remove(msg.Name) && emit;
                if (manual) schedule.Add((startMs, index, msg, true, false));
                // Change detection runs once per processing boundary. For cyclic-and-on-change
                // send types it is added after the cycle, so a cyclic frame due at the same instant
                // goes first and the change check then compares against that frame (no duplicate).
                // A change frame never shifts the cyclic schedule.
                bool changeDue = msg.HasChangeSchedule && emit && !manual && startMs + epsilonMs >= msg.StartDelayMs &&
                    (!lastTxMs.TryGetValue(msg.Id, out double last) || startMs - last + epsilonMs >= msg.MinimumSendIntervalMs);
                if (!msg.HasCyclicSchedule)
                {
                    if (changeDue) schedule.Add((startMs, index, msg, false, true));
                    continue;
                }
                int cycle = msg.CycleTimeMs;
                long delay = msg.StartDelayMs;
                // Skip periods during a pause or clock jump. Disabled messages also advance
                // their schedules rather than emit a backlog when subsequently re-enabled.
                long first = delay + Math.Max(0, (long)Math.Ceiling((startMs - delay - epsilonMs) / cycle)) * cycle;
                long due = Math.Max(nextDueMs.GetValueOrDefault(msg.Id), first);
                while (windowSeconds > 0 ? due < endMs - epsilonMs : due <= startMs + epsilonMs)
                {
                    if (emit && !(manual && Math.Abs(due - startMs) <= epsilonMs)) schedule.Add((due, index, msg, false, false));
                    due += cycle;
                }
                nextDueMs[msg.Id] = due;
                if (changeDue) schedule.Add((startMs, index, msg, false, true));
            }

            foreach (var entry in schedule.OrderBy(x => x.Due).ThenBy(x => x.Index))
            {
                var msg = entry.Message;
                double sentAt = entry.Due / 1000.0;
                var data = new byte[msg.Dlc];
                // Alive counters advance only when the frame is really sent, and are ignored
                // when deciding whether an on-change frame's content changed.
                int? counterNext = null;
                DbcSignal? counterSignal = null;
                HashSet<string>? invalidSources = null;
                void EncodeSignal(DbcSignal signal)
                {
                    double value = 0;
                    if (counters?.GetValueOrDefault(msg.Name) is { } config && config.Signal == SignalKey(signal))
                    {
                        int next = aliveCounters.GetValueOrDefault(msg.Id);
                        CanCodec.InsertRaw(data, signal, (ulong)next);
                        counterNext = (next + 1) % (1 << config.Width); counterSignal = signal;
                        return;
                    }
                    if (TryGetOverride(signal, out var forced)) value = forced;
                    else if (UseBuiltInAliveCounter(signal))
                    {
                        aliveCounters.TryGetValue(msg.Id, out int counter);
                        value = counter;
                        counterNext = (counter + 1) % (1 << Math.Min(signal.Length, 16)); counterSignal = signal;
                    }
                    else
                    {
                        var (map, _) = resolved[SignalKey(signal)].FirstOrDefault(x => x.Map.Direction == MappingDirection.ModelToBus);
                        if (map != null && variables.TryGet(map.Variable, out var v))
                        {
                            value = v.ReadForEvidence();
                            if (!double.IsFinite(value))
                            {
                                (invalidSources ??= new(StringComparer.Ordinal)).Add(SignalKey(signal));
                                return;
                            }
                        }
                        else if (signal.StartRawBits is ulong start)
                        {
                            CanCodec.InsertRaw(data, signal, start);
                            return;
                        }
                    }
                    CanCodec.Encode(data, signal, value);
                }
                // Encode first even when the selector was declared after its branches. Read
                // the actual raw bits, rather than comparing the selector's physical value.
                if (msg.Multiplexer is { } selector) EncodeSignal(selector);
                if (invalidSources is not null) { UpdateOutputSuppression(msg.Name, invalidSources); lastChangePayload.Remove(msg.Id); continue; }
                ulong? selectorValue = msg.ReadMultiplexValue(data);
                var activeSignals = msg.ActiveSignals(selectorValue).ToArray();
                foreach (var signal in activeSignals)
                    if (!signal.IsMultiplexer) EncodeSignal(signal);
                UpdateOutputSuppression(msg.Name, invalidSources);
                if (invalidSources is not null) { lastChangePayload.Remove(msg.Id); continue; }
                // Compare encoded payload rather than unquantized floating-point inputs,
                // with any alive-counter bits masked so a counter alone is not a change.
                if (entry.Change && lastChangePayload.TryGetValue(msg.Id, out var prior) && SameContent(prior, data, counterSignal)) continue;
                if (counterNext is int advanced) aliveCounters[msg.Id] = advanced;
                if (msg.HasChangeSchedule) lastChangePayload[msg.Id] = data.ToArray();
                lastTxMs[msg.Id] = entry.Due;
                Deliver(msg, sentAt, data, selectorValue, activeSignals, IsUnderTest(msg.Sender) ? "Rx" : "Tx");
            }
        }

        static bool SameContent(byte[] prior, byte[] data, DbcSignal? counter)
        {
            if (counter is null) return prior.AsSpan().SequenceEqual(data);
            var a = prior.ToArray(); var b = data.ToArray();
            CanCodec.InsertRaw(a, counter, 0); CanCodec.InsertRaw(b, counter, 0);
            return a.AsSpan().SequenceEqual(b);
        }

        void Deliver(DbcMessage msg, double sentAt, byte[] data, ulong? selectorValue, IEnumerable<DbcSignal> activeSignals, string direction)
        {
            var frame = new CanFrame(sentAt, msg.Id, msg.Name, data, direction, Describe(msg, data));
            Add(frame);
            lastReceived[msg.Id] = sentAt;
            if (selectorValue is ulong raw)
            {
                if (lastMultiplexValues.TryGetValue(msg.Name, out ulong previousRaw) && previousRaw != raw)
                {
                    // A branch switch deactivates the prior branch. Keep its model values,
                    // but clear its timeout state rather than carrying an unrelated recovery.
                    foreach (var inactive in msg.Signals.Where(s => s.MultiplexValue == previousRaw))
                        foreach (var (map, _) in resolved[SignalKey(inactive)].Where(x => x.Map.Direction == MappingDirection.BusToModel))
                            if (variables.TryGet(map.Variable, out var target))
                                activeTimeouts.Remove((SignalKey(inactive), target.Path));
                }
                lastMultiplexValues[msg.Name] = raw;
            }
            foreach (var signal in activeSignals)
                foreach (var (map, _) in resolved[SignalKey(signal)].Where(x => x.Map.Direction == MappingDirection.BusToModel))
                    if (variables.TryGet(map.Variable, out var target) && target.Writable)
                    {
                        double physical = CanCodec.Decode(data, signal);
                        if (!double.IsFinite(physical)) continue;
                        double previous = target.Read();
                        target.Write(Math.Clamp(physical, target.Min, target.Max));
                        double applied = target.Read();
                        bool recovered = activeTimeouts.Remove((SignalKey(signal), target.Path));
                        if (recovered || applied != previous)
                            InputApplied?.Invoke(recovered ? "CanRxRecovered" : "CanRxApplied", target.Path, applied);
                    }
        }

        // Supervise receiving at the integration boundary (exclusive of the next frame).
        double observed = windowSeconds > 0 ? t + windowSeconds - 1e-9 : t;
        foreach (var entry in resolved.SelectMany(g => g).Where(x => x.Map.Direction == MappingDirection.BusToModel))
        {
            var (map, signal) = entry;
            if (signal!.MultiplexValue is ulong branch &&
                (!lastMultiplexValues.TryGetValue(signal.Message, out ulong lastSelector) || branch != lastSelector))
                continue;
            // A never-received frame must first time out at the *start* of the
            // model step that reaches its deadline. Looking ahead to the end of
            // this window made the journal report the initial fault one step early.
            // Already-received frames retain their existing exclusive-window
            // supervision so recovery and recurrent loss timing are unchanged.
            var busMessage = Database.FindMessage(signal.Message);
            double timeoutCheckTime = busMessage is not null && lastReceived.ContainsKey(busMessage.Id)
                ? observed : t;
            if (!IsTimedOut(signal.Message, timeoutCheckTime) || !variables.TryGet(map.Variable, out var target)) continue;
            if (CanWrite(target, map.TimeoutSubstitute))
            {
                double previous = target.Read();
                target.Write(map.TimeoutSubstitute);
                double applied = target.Read();
                if (activeTimeouts.Add((SignalKey(signal), target.Path)) || applied != previous)
                    InputApplied?.Invoke("CanRxTimeout", target.Path, applied);
            }
            else MappingFault ??= $"Invalid timeout substitute for '{map.Variable}'; no value written.";
        }
    }

    // The canned demonstration has a counter on one known signal only.
    // Arbitrary imported matrices do not get a counter merely because of their names.
    bool UseBuiltInAliveCounter(DbcSignal signal) =>
        counters is null && useSampleAliveCounter && SignalKey(signal) == "RDR_Object/RDR_AliveCounter";

    public bool IsTimedOut(string messageName, double t)
    {
        var msg = Database.FindMessage(messageName);
        if (msg is not { HasCyclicSchedule: true }) return false;
        double timeout = 3.0 * msg.CycleTimeMs / 1000.0;
        return !lastReceived.TryGetValue(msg.Id, out var last)
            ? t >= (ReplayArmed ? replayOrigin : 0) + msg.StartDelayMs / 1000.0 + timeout - 1e-9 : t - last > timeout + 1e-9;
    }

    void Add(CanFrame frame)
    {
        TraceStartUtc ??= DateTime.UtcNow;
        FrameCount++;
        TraceVersion++;
        trace.AddLast(frame);
        latest[frame.Name] = frame;
        if (trace.Count > TraceCapacity)
        {
            var removed = trace.First!.Value;
            trace.RemoveFirst();
            TraceDroppedCount++;
            if (ReferenceEquals(latest.GetValueOrDefault(removed.Name), removed)) latest.Remove(removed.Name);
        }
        FrameTransmitted?.Invoke(frame);
    }

    public static string Describe(DbcMessage msg, byte[] data) =>
        string.Join("  ", msg.ActiveSignals(msg.ReadMultiplexValue(data)).Select(s => $"{s.Name}={CanCodec.Decode(data, s).ToString("0.###", CultureInfo.InvariantCulture)}{(s.Unit.Length > 0 ? " " + s.Unit : "")}"));

    /// <summary>Exports the trace in Vector ASC text format (absolute timestamps, hex IDs).</summary>
    public string ExportAsc(DateTime start)
    {
        var b = new StringBuilder();
        string stamp = start.ToString("ddd MMM dd HH:mm:ss.fff yyyy", CultureInfo.InvariantCulture);
        b.Append("date ").Append(stamp).Append('\n');
        b.Append("base hex  timestamps absolute\n");
        b.Append("internal events logged\n");
        b.Append("// version 13.0.0\n");
        if (TraceIsPartial && trace.Count > 0)
        {
            b.Append("// PARTIAL VIRTUAL CAN TRACE: older frames evicted from bounded 5000-frame monitor; ")
                .Append(TraceDroppedCount.ToString(CultureInfo.InvariantCulture))
                .Append(" frames missing.\n");
            b.Append("// Retained virtual interval [s]: ")
                .Append(trace.First!.Value.Time.ToString("0.000000", CultureInfo.InvariantCulture))
                .Append(" .. ")
                .Append(trace.Last!.Value.Time.ToString("0.000000", CultureInfo.InvariantCulture))
                .Append("; monitor frames since clear: ")
                .Append((TraceDroppedCount + trace.Count).ToString(CultureInfo.InvariantCulture))
                .Append(". This is NOT a complete recording.\n");
        }
        b.Append("Begin Triggerblock ").Append(stamp).Append('\n');
        b.Append("   0.000000 Start of measurement\n");
        foreach (var f in trace)
        {
            b.Append(f.Time.ToString("0.000000", CultureInfo.InvariantCulture).PadLeft(11));
            string direction = f.Direction == "Tx" ? "Tx" : "Rx";
            if (f.Data.Length > 8)
            {
                // DBC describes the payload length only; virtual frames do not model BRS or ESI.
                int dlc = f.Data.Length switch
                {
                    12 => 9, 16 => 10, 20 => 11, 24 => 12, 32 => 13, 48 => 14, 64 => 15,
                    _ => throw new InvalidDataException($"Invalid CAN FD payload length: {f.Data.Length}.")
                };
                b.Append(" CANFD 1 ").Append(direction).Append(' ').Append(f.DisplayId)
                    .Append(" 0 0 ").Append(dlc.ToString("x", CultureInfo.InvariantCulture)).Append(' ')
                    .Append(f.Data.Length.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                b.Append(" 1  ").Append(f.DisplayId.PadRight(16));
                b.Append(direction).Append("   d ").Append(f.Data.Length.ToString(CultureInfo.InvariantCulture));
            }
            foreach (var x in f.Data) b.Append(' ').Append(x.ToString("X2", CultureInfo.InvariantCulture));
            if (f.Data.Length > 8) b.Append(" 0 0 1000 0 0 0 0 0");
            b.Append('\n');
        }
        b.Append("End TriggerBlock\n");
        return b.ToString();
    }
}
