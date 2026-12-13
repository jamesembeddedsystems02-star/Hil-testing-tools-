using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hil.Core;

/// <summary>One immutable event on the virtual simulation clock. Not a wall-clock log.</summary>
public sealed record PlatformEvent(long Sequence, long StepIndex, double VirtualTime,
    string Source, string Kind, string Path, double? Value = null);

/// <summary>Bounded, deterministic, single-thread-owned event history for cross-tool correlation.</summary>
public sealed class PlatformEventJournal
{
    readonly Queue<PlatformEvent> entries = new();
    long sequence;
    long lastStepIndex;
    double lastTime;
    public int Capacity { get; }
    public long DroppedCount => sequence - entries.Count;
    public IReadOnlyList<PlatformEvent> Entries => entries.ToArray();

    public PlatformEventJournal(int capacity = 10_000)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public void Reset() { entries.Clear(); sequence = 0; lastStepIndex = 0; lastTime = 0; }

    public PlatformEvent Append(long step, double time, string source, string kind, string path, double? value = null)
    {
        if (step < 0 || !double.IsFinite(time) || time < 0 || (value.HasValue && !double.IsFinite(value.Value)))
            throw new ArgumentOutOfRangeException(nameof(time), "Virtual event indices and values must be finite and nonnegative where applicable.");
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(path);
        // O(1) ordering validation regardless of journal capacity or run duration.
        if (sequence > 0 && (time < lastTime || step < lastStepIndex))
            throw new InvalidOperationException("Virtual event time or step cannot move backwards; reset the journal first.");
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
