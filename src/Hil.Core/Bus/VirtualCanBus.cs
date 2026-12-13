using System.Globalization;
using System.Text;

namespace Hil.Core.Bus;

public enum MappingDirection { ModelToBus, BusToModel }

/// <summary>Connects a DBC signal to a model variable (Bus Manager "signal mapping").</summary>
public sealed record SignalMapping(string Signal, string Variable, MappingDirection Direction, double TimeoutSubstitute = 0);

public sealed record CanFrame(double Time, uint Id, string Name, byte[] Data, string Direction, string Decoded);

/// <summary>
/// Virtual CAN channel with restbus simulation. Every cyclic message is packed from mapped model variables
/// at its GenMsgCycleTime, written to the trace, and delivered to the receiving ECU (the ACC model):
/// BusToModel mappings write the decoded value into the model. If a received message is missing for more
/// than 3 cycle times the receiver substitutes TimeoutSubstitute (like a COM timeout in AUTOSAR).
/// Manipulation: per-signal override values and per-message transmission switches.
/// </summary>
public sealed class VirtualCanBus
{
    public const int TraceCapacity = 5000;
    readonly LinkedList<CanFrame> trace = new();
    readonly Dictionary<uint, double> nextDue = new();
    readonly Dictionary<uint, double> lastReceived = new();
    readonly Dictionary<uint, int> aliveCounters = new();

    public DbcDatabase Database { get; private set; }
    public List<SignalMapping> Mappings { get; } = new();
    /// <summary>Signal name → forced physical value (manipulation).</summary>
    public Dictionary<string, double> Overrides { get; } = new();
    /// <summary>Messages (by name) whose transmission is switched off by the user.</summary>
    public HashSet<string> DisabledMessages { get; } = new();
    public bool Enabled { get; set; } = true;
    public long FrameCount { get; private set; }
    public IReadOnlyCollection<CanFrame> Trace => trace;
    public event Action<CanFrame>? FrameTransmitted;

    public VirtualCanBus() : this(DbcDatabase.Parse(DbcDatabase.SampleDbc), DefaultMappings()) { }

    public VirtualCanBus(DbcDatabase database, IEnumerable<SignalMapping> mappings)
    {
        Database = database;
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

    public void Load(DbcDatabase database, IEnumerable<SignalMapping> mappings)
    {
        Database = database;
        Mappings.Clear();
        Mappings.AddRange(mappings);
        Overrides.Clear();
        DisabledMessages.Clear();
        Reset();
    }

    public void Reset()
    {
        trace.Clear(); nextDue.Clear(); lastReceived.Clear(); aliveCounters.Clear(); FrameCount = 0;
    }

    public void ClearTrace() => trace.Clear();

    /// <summary>Mapping problems: unknown signals or variables, or writes to read-only variables.</summary>
    public IEnumerable<string> ValidateMappings(VariableRegistry variables)
    {
        foreach (var m in Mappings)
        {
            if (Database.FindSignal(m.Signal) is null) yield return $"Signal '{m.Signal}' is not in the communication matrix.";
            if (!variables.TryGet(m.Variable, out var v)) yield return $"Variable '{m.Variable}' does not exist.";
            else if (m.Direction == MappingDirection.BusToModel && !v.Writable) yield return $"Variable '{m.Variable}' is read-only and cannot receive bus data.";
        }
    }

    /// <summary>Runs one bus cycle at virtual time t. suppressed: messages lost due to scenario faults.</summary>
    public void Process(double t, VariableRegistry variables, ISet<string>? suppressed = null)
    {
        if (!Enabled) return;
        foreach (var msg in Database.Messages)
        {
            if (msg.CycleTimeMs <= 0) continue;
            double cycle = msg.CycleTimeMs / 1000.0;
            if (!nextDue.TryGetValue(msg.Id, out var due)) due = 0;
            if (t + 1e-9 < due) continue;
            nextDue[msg.Id] = due + cycle * Math.Max(1, Math.Floor((t - due) / cycle + 1e-9) + 1);
            if (DisabledMessages.Contains(msg.Name) || (suppressed?.Contains(msg.Name) ?? false)) continue;

            var data = new byte[msg.Dlc];
            foreach (var signal in msg.Signals)
            {
                double value = 0;
                if (Overrides.TryGetValue(signal.Name, out var forced)) value = forced;
                else if (signal.Name.EndsWith("AliveCounter", StringComparison.Ordinal))
                {
                    aliveCounters.TryGetValue(msg.Id, out int counter);
                    value = counter;
                    aliveCounters[msg.Id] = (counter + 1) % (1 << Math.Min(signal.Length, 16));
                }
                else
                {
                    var map = Mappings.FirstOrDefault(m => m.Signal == signal.Name && m.Direction == MappingDirection.ModelToBus);
                    if (map != null && variables.TryGet(map.Variable, out var v)) value = v.Read();
                }
                CanCodec.Encode(data, signal, value);
            }
            var frame = new CanFrame(t, msg.Id, msg.Name, data, "Tx", Describe(msg, data));
            Add(frame);
            lastReceived[msg.Id] = t;

            foreach (var signal in msg.Signals)
                foreach (var map in Mappings.Where(m => m.Signal == signal.Name && m.Direction == MappingDirection.BusToModel))
                    if (variables.TryGet(map.Variable, out var target) && target.Writable)
                        target.Write(Math.Clamp(CanCodec.Decode(data, signal), target.Min, target.Max));
        }

        // Receive timeout supervision for messages that feed the model.
        foreach (var map in Mappings.Where(m => m.Direction == MappingDirection.BusToModel))
        {
            var signal = Database.FindSignal(map.Signal);
            var msg = signal is null ? null : Database.FindMessage(signal.Message);
            if (msg is null || msg.CycleTimeMs <= 0) continue;
            double timeout = 3 * msg.CycleTimeMs / 1000.0;
            bool missing = !lastReceived.TryGetValue(msg.Id, out var last) ? t >= timeout - 1e-9 : t - last > timeout + 1e-9;
            if (missing && variables.TryGet(map.Variable, out var target) && target.Writable) target.Write(map.TimeoutSubstitute);
        }
    }

    public bool IsTimedOut(string messageName, double t)
    {
        var msg = Database.FindMessage(messageName);
        if (msg is null || msg.CycleTimeMs <= 0) return false;
        double timeout = 3 * msg.CycleTimeMs / 1000.0;
        return !lastReceived.TryGetValue(msg.Id, out var last) ? t >= timeout : t - last > timeout + 1e-9;
    }

    void Add(CanFrame frame)
    {
        FrameCount++;
        trace.AddLast(frame);
        while (trace.Count > TraceCapacity) trace.RemoveFirst();
        FrameTransmitted?.Invoke(frame);
    }

    public static string Describe(DbcMessage msg, byte[] data) =>
        string.Join("  ", msg.Signals.Select(s => $"{s.Name}={CanCodec.Decode(data, s).ToString("0.###", CultureInfo.InvariantCulture)}{(s.Unit.Length > 0 ? " " + s.Unit : "")}"));

    /// <summary>Exports the trace in Vector ASC text format (absolute timestamps, hex IDs).</summary>
    public string ExportAsc(DateTime start)
    {
        var b = new StringBuilder();
        string stamp = start.ToString("ddd MMM dd hh:mm:ss.fff tt yyyy", CultureInfo.InvariantCulture).ToLowerInvariant();
        b.Append("date ").Append(stamp).Append('\n');
        b.Append("base hex  timestamps absolute\n");
        b.Append("internal events logged\n");
        b.Append("// version 13.0.0\n");
        b.Append("Begin Triggerblock ").Append(stamp).Append('\n');
        b.Append("   0.000000 Start of measurement\n");
        foreach (var f in trace)
        {
            b.Append(f.Time.ToString("0.000000", CultureInfo.InvariantCulture).PadLeft(11));
            b.Append(" 1  ").Append(f.Id.ToString("X", CultureInfo.InvariantCulture).PadRight(16));
            b.Append(f.Direction == "Tx" ? "Tx" : "Rx").Append("   d ").Append(f.Data.Length);
            foreach (var x in f.Data) b.Append(' ').Append(x.ToString("X2", CultureInfo.InvariantCulture));
            b.Append('\n');
        }
        b.Append("End TriggerBlock\n");
        return b.ToString();
    }
}
