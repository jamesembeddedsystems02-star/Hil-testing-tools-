namespace Hil.Core;

/// <summary>Independent deterministic timing teaching model. All durations are
/// configured virtual CPU costs, not measured Windows execution times.</summary>
public sealed record TimingLabTask(string Name, int PeriodMs, int OffsetMs, int ExecutionUs);
public sealed record TimingLabResult(string Name, int PeriodMs, int ExecutionUs, int Jobs,
    int DeadlineMisses, long MaxStartDelayUs, long MaxResponseUs, long MaxPeriodDeviationUs);
public sealed record TimingLabRun(int HorizonMs, double OfferedUtilization,
    long LastCompletionUs, IReadOnlyList<TimingLabResult> Tasks);

public static class VirtualTimingLab
{
    sealed record Job(int Index, long Release);
    sealed class Stats
    {
        public int Count, Misses;
        public long Delay, Response, Deviation;
        public long? PreviousStart;
    }

    /// <summary>Non-preemptive, shortest-period-first single virtual CPU.
    /// Releases in [0,horizon); drains those jobs even after horizon.
    /// Equal periods use declaration order, then FIFO. Relative deadline = period.</summary>
    public static TimingLabRun Run(IReadOnlyList<TimingLabTask> tasks, int horizonMs)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (horizonMs is < 1 or > 10000 || tasks.Count is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(horizonMs), "Use 1–32 tasks and a 1–10000 ms horizon.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tasks)
            if (t is null || string.IsNullOrWhiteSpace(t.Name) || !names.Add(t.Name) ||
                t.PeriodMs is < 1 or > 60000 || t.OffsetMs < 0 || t.OffsetMs >= t.PeriodMs ||
                t.ExecutionUs is < 1 or > 1000000)
                throw new ArgumentException("Unique names, period 1–60000 ms, offset within period, execution 1–1000000 us required.", nameof(tasks));
        long horizon = horizonMs * 1000L;
        var future = new PriorityQueue<Job, (long Release, int Index)>();
        var ready = new PriorityQueue<Job, (int Period, int Index, long Release)>();
        var stats = tasks.Select(_ => new Stats()).ToArray();
        for (int i = 0; i < tasks.Count; i++)
        {
            long release = tasks[i].OffsetMs * 1000L;
            if (release < horizon) future.Enqueue(new(i, release), (release, i));
        }
        long now = 0;
        while (future.Count > 0 || ready.Count > 0)
        {
            if (ready.Count == 0 && future.TryPeek(out _, out var next)) now = Math.Max(now, next.Release);
            while (future.TryPeek(out var job, out var priority) && priority.Release <= now)
            {
                future.Dequeue();
                var t = tasks[job.Index];
                ready.Enqueue(job, (t.PeriodMs, job.Index, job.Release));
                long release = job.Release + t.PeriodMs * 1000L;
                if (release < horizon) future.Enqueue(new(job.Index, release), (release, job.Index));
            }
            if (!ready.TryDequeue(out var current, out _)) continue;
            var task = tasks[current.Index]; var s = stats[current.Index];
            long period = task.PeriodMs * 1000L;
            long start = now;
            now += task.ExecutionUs;
            s.Count++;
            s.Delay = Math.Max(s.Delay, start - current.Release);
            s.Response = Math.Max(s.Response, now - current.Release);
            if (now > current.Release + period) s.Misses++;
            if (s.PreviousStart is long previous)
                s.Deviation = Math.Max(s.Deviation, Math.Abs(start - previous - period));
            s.PreviousStart = start;
        }
        return new(horizonMs, tasks.Sum(t => t.ExecutionUs / (t.PeriodMs * 1000.0)), now,
            tasks.Select((t,i) => new TimingLabResult(t.Name, t.PeriodMs, t.ExecutionUs,
                stats[i].Count, stats[i].Misses, stats[i].Delay, stats[i].Response, stats[i].Deviation)).ToArray());
    }

    public static TimingLabTask[] Sample(bool overload = false) =>
    [
        new("I/O sampling", 1, 0, overload ? 1200 : 100),
        new("ECU observer", 10, 0, 200),
        new("Plant exchange", 20, 5, 300)
    ];
}
