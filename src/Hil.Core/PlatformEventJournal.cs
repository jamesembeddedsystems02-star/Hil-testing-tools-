using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hil.Core;

/// <summary>One immutable event on the virtual simulation clock. Not a wall-clock log.</summary>
public sealed record PlatformEvent(long Sequence, long StepIndex, double VirtualTime,
    string Source, string Kind, string Path, double? Value = null);

/// <summary>Latest completed model step; kept separately from event evidence.</summary>
public sealed record PlatformStepStatus(long StepIndex, double VirtualTime);

/// <summary>Bounded, deterministic, single-thread-owned event history for cross-tool correlation.</summary>
public sealed class PlatformEventJournal
{
    readonly Queue<PlatformEvent> entries = new();
    long sequence;
    long lastStepIndex;
    double lastTime;
    public int Capacity { get; }
    public PlatformStepStatus? LastModelStep { get; private set; }
    public long DroppedCount => sequence - entries.Count;
    public IReadOnlyList<PlatformEvent> Entries => entries.ToArray();

    public PlatformEventJournal(int capacity = 10_000)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public void Reset() { entries.Clear(); sequence = 0; lastStepIndex = 0; lastTime = 0; LastModelStep = null; }

    internal void ObserveModelStep(long step, double time)
    {
        ValidateClock(step, time);
        LastModelStep = new(step, time);
        lastTime = time;
        lastStepIndex = step;
    }

    void ValidateClock(long step, double time)
    {
        if (step < 0 || !double.IsFinite(time) || time < 0)
            throw new ArgumentOutOfRangeException(nameof(time), "Virtual event indices and times must be finite and nonnegative.");
        if (time < lastTime || step < lastStepIndex)
            throw new InvalidOperationException("Virtual event time or step cannot move backwards; reset the journal first.");
    }

    public PlatformEvent Append(long step, double time, string source, string kind, string path, double? value = null)
    {
        if (value.HasValue && !double.IsFinite(value.Value))
            throw new ArgumentOutOfRangeException(nameof(time), "Virtual event indices and values must be finite and nonnegative where applicable.");
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(path);
        // O(1) ordering validation regardless of journal capacity or run duration.
        ValidateClock(step, time);
        var item = new PlatformEvent(++sequence, step, time, source, kind, path, value);
        if (entries.Count == Capacity) entries.Dequeue();
        entries.Enqueue(item);
        lastTime = time;
        lastStepIndex = step;
        return item;
    }

    public string ToJson() => JsonSerializer.Serialize(entries.ToArray());

    public string ToCsv()
    {
        static string Q(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("sequence,step,virtual_time_s,source,kind,path,value\n");
        foreach (var e in entries)
        {
            sb.Append(e.Sequence).Append(',').Append(e.StepIndex).Append(',')
              .Append(e.VirtualTime.ToString("R", CultureInfo.InvariantCulture)).Append(',')
              .Append(Q(e.Source)).Append(',').Append(Q(e.Kind)).Append(',').Append(Q(e.Path)).Append(',')
              .Append(e.Value?.ToString("R", CultureInfo.InvariantCulture) ?? "").Append('\n');
        }
        return sb.ToString();
    }
}
