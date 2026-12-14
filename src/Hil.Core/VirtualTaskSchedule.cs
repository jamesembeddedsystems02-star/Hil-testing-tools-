namespace Hil.Core;

public sealed record VirtualTaskDefinition(string Name, int PeriodMs, int OffsetMs);
public sealed record VirtualTaskSummary(string Name, int PeriodMs, int OffsetMs, long Releases, long? FirstMs, long? LastMs);

/// <summary>Observer releases are logical timestamps, not sub-step plant execution or wall-clock deadlines.</summary>
public sealed class VirtualTaskSchedule
{
    readonly VirtualTaskDefinition[] tasks;
    long elapsedMs;
    public long ElapsedMs => elapsedMs;

    public VirtualTaskSchedule(IReadOnlyList<VirtualTaskDefinition> definitions)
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
        }
        tasks = definitions.ToArray();
    }

    public void Reset() => elapsedMs = 0;
    internal void AdvancePlantStep() => elapsedMs = checked(elapsedMs + Simulation.StepMilliseconds);
    public IReadOnlyList<VirtualTaskSummary> Snapshot() => Summarize(elapsedMs);
    public IReadOnlyList<VirtualTaskSummary> Summarize(long durationMs)
    {
        if (durationMs < 0) throw new ArgumentOutOfRangeException(nameof(durationMs));
        // Half-open interval [0, duration). Offset zero releases at time zero once time advances.
        return tasks.Select(task =>
        {
            long n = durationMs <= task.OffsetMs ? 0 : 1 + (durationMs - 1 - task.OffsetMs) / task.PeriodMs;
            return new VirtualTaskSummary(task.Name, task.PeriodMs, task.OffsetMs, n,
                n == 0 ? null : task.OffsetMs, n == 0 ? null : task.OffsetMs + (n - 1) * task.PeriodMs);
        }).ToArray();
    }
}
