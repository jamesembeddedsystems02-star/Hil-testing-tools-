namespace Hil.Core;

public sealed record VirtualTaskDefinition(string Name, int PeriodMs, int OffsetMs, string MonitorVariable = "", int Priority = 0);
public sealed record VirtualTaskSummary(string Name, int PeriodMs, int OffsetMs, long Releases, long? FirstMs, long? LastMs,
    string MonitorVariable = "", int Priority = 0, long ValidSamples = 0, long InvalidSamples = 0,
    double? LastValue = null, double? Minimum = null, double? Maximum = null);

/// <summary>Executes independent read-only observer releases in virtual timestamp order,
/// with lower numeric priority first for coincident releases. Between 20 ms plant
/// steps, observers read the held state at the start of the interval.
/// This does not sub-step the plant or provide real-time deadlines.</summary>
public sealed class VirtualTaskSchedule
{
    readonly VirtualTaskDefinition[] tasks;
    readonly State[] states;
    long elapsedMs;
    public long ElapsedMs => elapsedMs;
    sealed class State
    {
        public long Next, Count, Valid, Invalid;
        public long? First, Last;
        public double? Value, Min, Max;
        public void Reset(int offset)
        {
            Next = offset; Count = Valid = Invalid = 0;
            First = Last = null; Value = Min = Max = null;
        }
    }

    public VirtualTaskSchedule(IReadOnlyList<VirtualTaskDefinition> definitions, VariableRegistry? variables = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        if (definitions.Count > 32) throw new ArgumentException("At most 32 virtual observer tasks.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in definitions)
        {
            if (task is null || string.IsNullOrWhiteSpace(task.Name) || task.Name != task.Name.Trim() ||
                task.Name.Length > 48 || (task.Name.Any(char.IsControl) || task.Name.Contains(',')) || !names.Add(task.Name))
                throw new ArgumentException("Virtual task names must be unique, trimmed, and 1–48 printable characters.");
            if (task.PeriodMs is < 1 or > 60000 || task.OffsetMs < 0 || task.OffsetMs >= task.PeriodMs)
                throw new ArgumentException($"{task.Name}: period 1–60000 ms, offset 0 ≤ offset < period.");
            if (task.Priority is < 0 or > 255) throw new ArgumentException($"{task.Name}: priority must be 0–255.");
            if (task.MonitorVariable is null || task.MonitorVariable.Length > 256 || task.MonitorVariable.Any(char.IsControl) ||
                task.MonitorVariable.Contains(',') || task.MonitorVariable != task.MonitorVariable.Trim())
                throw new ArgumentException($"{task.Name}: invalid monitor variable.");
            if (variables is not null && task.MonitorVariable.Length > 0 && !variables.Contains(task.MonitorVariable))
                throw new ArgumentException($"{task.Name}: unknown monitor variable '{task.MonitorVariable}'.");
        }
        tasks = definitions.ToArray();
        states = tasks.Select(_ => new State()).ToArray();
        Reset();
    }

    public void Reset()
    {
        elapsedMs = 0;
        for (int i = 0; i < tasks.Length; i++) states[i].Reset(tasks[i].OffsetMs);
    }

    internal void AdvancePlantStep(VariableRegistry variables)
    {
        long end = checked(elapsedMs + Simulation.StepMilliseconds);
        // The active set is bounded by 32 tasks. No allocation per release.
        while (true)
        {
            int best = -1;
            for (int i = 0; i < tasks.Length; i++)
                if (states[i].Next < end && (best < 0 || states[i].Next < states[best].Next ||
                    (states[i].Next == states[best].Next && tasks[i].Priority < tasks[best].Priority)))
                    best = i;
            if (best < 0) break;
            var state = states[best];
            var task = tasks[best];
            state.First ??= state.Next;
            state.Last = state.Next;
            state.Count++;
            state.Next = checked(state.Next + task.PeriodMs);
            if (task.MonitorVariable.Length == 0) continue;
            double value = variables.TryGet(task.MonitorVariable, out var signal) ? signal.ReadForEvidence() : double.NaN;
            if (!double.IsFinite(value))
            {
                state.Invalid++; state.Value = null;
                continue;
            }
            state.Valid++; state.Value = value;
            state.Min = state.Min is double lo ? Math.Min(lo, value) : value;
            state.Max = state.Max is double hi ? Math.Max(hi, value) : value;
        }
        elapsedMs = end;
    }

    public IReadOnlyList<VirtualTaskSummary> Snapshot() => tasks.Select((task,i) =>
    {
        var state = states[i];
        return new VirtualTaskSummary(task.Name, task.PeriodMs, task.OffsetMs, state.Count, state.First, state.Last,
            task.MonitorVariable, task.Priority, state.Valid, state.Invalid, state.Value, state.Min, state.Max);
    }).ToArray();

    /// <summary>Forecast only; actual executions are returned by Snapshot.</summary>
    public IReadOnlyList<VirtualTaskSummary> Summarize(long durationMs)
    {
        if (durationMs < 0) throw new ArgumentOutOfRangeException(nameof(durationMs));
        return tasks.Select(task =>
        {
            long n = durationMs <= task.OffsetMs ? 0 : 1 + (durationMs - 1 - task.OffsetMs) / task.PeriodMs;
            return new VirtualTaskSummary(task.Name, task.PeriodMs, task.OffsetMs, n,
                n == 0 ? null : task.OffsetMs, n == 0 ? null : task.OffsetMs + (n - 1) * task.PeriodMs,
                task.MonitorVariable, task.Priority);
        }).ToArray();
    }
}
