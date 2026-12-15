namespace Hil.Core.Bus;

/// <summary>One forced signal value set from the Bus Navigator.</summary>
public sealed record BusSignalOverride(string Signal, double Value);

/// <summary>
/// Run-time bus manipulation (ControlDesk Bus Navigator, #78): signal overrides and switched-off
/// messages. It is saved with the experiment, separately from the bus configuration (DBC, mappings,
/// counters) that Bus Manager owns, and is reapplied when the project is opened.
/// </summary>
public sealed class BusNavigatorState
{
    public const int MaxEntries = 4096;
    public List<BusSignalOverride> Overrides { get; set; } = new();
    public List<string> DisabledMessages { get; set; } = new();

    public bool IsEmpty => Overrides.Count == 0 && DisabledMessages.Count == 0;

    /// <summary>Current manipulation of a bus, in a stable order; null when nothing is manipulated.</summary>
    public static BusNavigatorState? Capture(VirtualCanBus bus)
    {
        var state = new BusNavigatorState
        {
            Overrides = bus.Overrides.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => new BusSignalOverride(o.Key, o.Value)).ToList(),
            DisabledMessages = bus.DisabledMessages.OrderBy(m => m, StringComparer.Ordinal).ToList()
        };
        return state.IsEmpty ? null : state;
    }

    /// <summary>Checks that every entry names a signal or message of <paramref name="database"/>.</summary>
    public string? Validate(DbcDatabase database)
    {
        if (Overrides is null || DisabledMessages is null) return "Bus Navigator state is missing its override or message list.";
        if (Overrides.Count + DisabledMessages.Count > MaxEntries) return $"Bus Navigator state holds more than {MaxEntries} entries.";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in Overrides)
        {
            if (o is null || string.IsNullOrWhiteSpace(o.Signal)) return "Bus Navigator override without a signal.";
            if (!double.IsFinite(o.Value)) return $"Bus Navigator override {o.Signal} must be a finite value.";
            if (database.FindSignal(o.Signal) is null) return $"Bus Navigator override {o.Signal} is not a signal of the communication matrix.";
            if (!seen.Add(o.Signal)) return $"Bus Navigator override {o.Signal} is listed twice.";
        }
        seen.Clear();
        foreach (var m in DisabledMessages)
        {
            if (string.IsNullOrWhiteSpace(m) || database.FindMessage(m) is null) return $"Bus Navigator switches off unknown message '{m}'.";
            if (!seen.Add(m)) return $"Bus Navigator message {m} is listed twice.";
        }
        return null;
    }

    /// <summary>Replaces the bus's run-time manipulation with this state.</summary>
    public void ApplyTo(VirtualCanBus bus)
    {
        if (Validate(bus.Database) is { } problem) throw new InvalidDataException(problem);
        bus.Overrides.Clear();
        bus.DisabledMessages.Clear();
        foreach (var o in Overrides) bus.Overrides[o.Signal] = o.Value;
        foreach (var m in DisabledMessages) bus.DisabledMessages.Add(m);
    }

    public static void Clear(VirtualCanBus bus)
    {
        bus.Overrides.Clear();
        bus.DisabledMessages.Clear();
    }
}
