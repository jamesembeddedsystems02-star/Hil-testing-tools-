using System.Globalization;
using System.Text;

namespace Hil.Core;

/// <summary>A finished recording: one master time channel plus value channels (all double).</summary>
public sealed record RecordingData(IReadOnlyList<(string Path, string Unit)> Channels, double[] Time, double[][] Values, DateTime StartUtc)
{
    public int SampleCount => Time.Length;

    public string ToCsv()
    {
        var b = new StringBuilder("time[s]");
        // Quote the whole header cell: a unit may contain a quote, comma or line break as well as the path.
        foreach (var c in Channels) b.Append(',').Append('"').Append($"{c.Path} [{c.Unit}]".Replace("\"", "\"\"")).Append('"');
        b.Append('\n');
        for (int i = 0; i < Time.Length; i++)
        {
            b.Append(Time[i].ToString("0.###", CultureInfo.InvariantCulture));
            foreach (var row in Values) b.Append(',').Append(row[i].ToString("G9", CultureInfo.InvariantCulture));
            b.Append('\n');
        }
        return b.ToString();
    }

    public byte[] ToMf4() => Mdf4Writer.Write(this);
}

/// <summary>Applies to the result of Variable Operator Value, not the raw signal direction.</summary>
public enum RecorderTriggerMode { Rising, Falling, Level }

/// <summary>A recorder start or stop condition. New triggers default to a false-to-true edge.</summary>
public sealed record RecorderTrigger(string Variable, string Operator, double Value)
{
    public RecorderTriggerMode Mode { get; init; } = RecorderTriggerMode.Rising;
}

/// <summary>
/// ControlDesk-style virtual recorder: evaluates start/stop/duration triggers every 20 ms model step,
/// stores ordinary samples at Downsample × 20 ms, and always retains trigger-boundary samples.
/// Exports CSV or ASAM MDF 4.10 (.mf4); this is not physical target-based acquisition.
/// </summary>
public sealed class Recorder
{
    public const int MaxValues = 5_000_000;
    readonly VariableRegistry variables;
    readonly Func<double> clock;
    readonly int maxValues;
    readonly List<double> time = new();
    List<double>[] columns = Array.Empty<List<double>>();
    Variable[] active = Array.Empty<Variable>();
    int counter;
    DateTime startUtc;

    public Recorder(VariableRegistry variables, Func<double> clock) : this(variables, clock, MaxValues) { }
    internal Recorder(VariableRegistry variables, Func<double> clock, int maxValues)
    {
        if (maxValues < 2 || maxValues > MaxValues) throw new ArgumentOutOfRangeException(nameof(maxValues));
        this.variables = variables; this.clock = clock; this.maxValues = maxValues;
    }

    public static readonly string[] DefaultChannels =
    {
        "Plant/EgoSpeed", "Environment/LeadSpeed", "Environment/Gap", "ACC/AccelRequest", "ACC/Mode",
        "Sensor/Radar/TTC", "ACC/RadarValidIn", "Simulation/Collision"
    };

    public List<string> Channels { get; } = new(DefaultChannels);
    public int Downsample { get; set; } = 1;
    public bool IsRecording { get; private set; }
    public int SampleCount => time.Count;
    public double Duration => time.Count == 0 ? 0 : time[^1] - time[0];
    public RecordingData? Last { get; private set; }
    /// <summary>Emitted once per completed capture, including stop-on-reset and capacity limits.</summary>
    public event Action<RecordingData>? Finished;
    public bool Truncated { get; private set; }
    public string? StopNotice => Truncated && !IsRecording ? "Stopped: size limit reached" : null;
    /// <summary>Optional start trigger. While armed, only the last PreTrigger seconds are kept.</summary>
    public RecorderTrigger? Trigger { get; set; }
    /// <summary>Optional condition that completes a recording after the start trigger has fired.</summary>
    public RecorderTrigger? StopTrigger { get; set; }
    /// <summary>Virtual time when the configured stop condition fired; null for manual/time-based stops.</summary>
    public double? StopTriggerTime { get; private set; }
    /// <summary>Seconds of data kept from before the trigger (0..60).</summary>
    public double PreTrigger { get; set; }
    /// <summary>Stop automatically this many seconds after the trigger (or start); 0 = stop manually.</summary>
    public double StopAfter { get; set; }
    /// <summary>Waiting for the trigger condition.</summary>
    public bool IsArmed { get; private set; }
    public double? TriggerTime { get; private set; }
    TriggerObserver? startObserver;
    TriggerObserver? stopObserver;

    sealed class TriggerObserver(RecorderTrigger condition, Variable variable)
    {
        bool? previous;
        public bool Sample()
        {
            double value = variable.ReadForEvidence();
            if (!double.IsFinite(value)) { previous = null; return false; }
            var current = SequenceRunner.Compare(value, condition.Operator, condition.Value);
            bool fired = condition.Mode switch
            {
                RecorderTriggerMode.Rising => previous == false && current,
                RecorderTriggerMode.Falling => previous == true && !current,
                RecorderTriggerMode.Level => current,
                _ => throw new InvalidOperationException("Unknown recorder trigger mode.")
            };
            previous = current;
            return fired;
        }
    }

    TriggerObserver? CreateObserver(RecorderTrigger? condition, string argument)
    {
        if (condition is null) return null;
        var variable = variables[condition.Variable];
        if (!SequenceRunner.Operators.Contains(condition.Operator))
            throw new ArgumentException($"Unknown trigger operator '{condition.Operator}'.", argument);
        if (!double.IsFinite(condition.Value))
            throw new ArgumentOutOfRangeException(argument, "Trigger threshold must be finite.");
        if (!Enum.IsDefined(condition.Mode))
            throw new ArgumentOutOfRangeException(argument, "Unknown recorder trigger mode.");
        return new TriggerObserver(condition, variable);
    }

    public void Start()
    {
        if (Downsample < 1 || Downsample > 1000) throw new ArgumentOutOfRangeException(nameof(Downsample));
        if (Channels.Count == 0) throw new InvalidOperationException("Select at least one variable to record.");
        if (!double.IsFinite(PreTrigger) || PreTrigger < 0 || PreTrigger > 60) throw new ArgumentOutOfRangeException(nameof(PreTrigger), "Pre-trigger must be 0..60 s.");
        if (!double.IsFinite(StopAfter) || StopAfter < 0 || StopAfter > 3600) throw new ArgumentOutOfRangeException(nameof(StopAfter), "Duration must be 0..3600 s.");
        if (IsRecording) throw new InvalidOperationException("Recorder is already running.");
        var pendingStart = CreateObserver(Trigger, nameof(Trigger));
        var pendingStop = CreateObserver(StopTrigger, nameof(StopTrigger));
        // Include a quality channel automatically for each selected calculated variable.
        // The original numeric sample retains its legacy zero fallback; validity distinguishes it from a real zero.
        var requested = Channels.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var quality = requested.Where(p => p.StartsWith(CalculatedVariableDefinition.Prefix, StringComparison.OrdinalIgnoreCase))
            .Select(p => CalculatedVariableDefinition.ValidityPrefix + p[CalculatedVariableDefinition.Prefix.Length..]);
        active = requested.Concat(quality).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => variables[p]).ToArray();
        if (active.Length + 1 > maxValues) throw new InvalidOperationException("Selected channels exceed the recording capacity.");
        startObserver = pendingStart;
        stopObserver = pendingStop;
        columns = active.Select(_ => new List<double>()).ToArray();
        time.Clear(); counter = 0; Truncated = false;
        startUtc = DateTime.UtcNow;
        IsRecording = true;
        IsArmed = startObserver is not null;
        TriggerTime = IsArmed ? null : clock();
        StopTriggerTime = null;
        Capture(force: true);
    }

    public RecordingData Stop()
    {
        if (!IsRecording) throw new InvalidOperationException("Recorder is not running.");
        IsRecording = false;
        IsArmed = false;
        Last = new RecordingData(active.Select(v => (v.Path, v.Unit)).ToList(), time.ToArray(), columns.Select(c => c.ToArray()).ToArray(), startUtc);
        Finished?.Invoke(Last);
        return Last;
    }

    /// <summary>Drops a running recording (used on platform reset).</summary>
    public void Discard() { IsRecording = false; IsArmed = false; time.Clear(); foreach (var c in columns) c.Clear(); }

    // Used only by the untriggered Automation phase capture; do not rearm or resample triggers.
    internal void RefreshInitialSample()
    {
        if (!IsRecording || Trigger is not null || StopTrigger is not null || time.Count != 1
            || Math.Abs(clock() - time[0]) > 1e-9) return;
        for (int i = 0; i < active.Length; i++) columns[i][0] = active[i].Read();
    }

    internal void Capture(bool force = false)
    {
        if (!IsRecording) return;
        if (!force) ++counter;

        // Sample triggers on EVERY virtual plant step, independently of the output
        // recording raster. A short fault must not disappear when Downsample > 1.
        double t = clock();
        bool stopFired = stopObserver?.Sample() == true;
        bool startFired = IsArmed && startObserver!.Sample();
        if (startFired)
        {
            IsArmed = false;
            TriggerTime = t;
        }

        bool durationFired = !IsArmed && StopAfter > 0 &&
            TriggerTime is { } triggerTime && t - triggerTime >= StopAfter - 1e-9;
        bool stopping = !IsArmed && (stopFired || durationFired);

        // Keep ordinary acquisition at the configured raster, but retain the
        // precise trigger and stop samples even when they fall between rasters.
        bool store = force || counter % Downsample == 0 || startFired || stopping;
        if (store)
        {
            if (((long)time.Count + 1) * (active.Length + 1) > maxValues)
            {
                Truncated = true;
                Stop(); // Do not display a still-running REC state after storage is full.
                return;
            }
            time.Add(t);
            for (int i = 0; i < active.Length; i++) columns[i].Add(active[i].Read());
        }

        if (IsArmed || startFired)
        {
            // Trim on each step, including the trigger step, so the pre-trigger
            // window never retains an extra coarse-raster interval.
            int drop = 0;
            while (drop < time.Count && time[drop] < t - PreTrigger - 1e-9) ++drop;
            if (drop > 0)
            {
                time.RemoveRange(0, drop);
                foreach (var column in columns) column.RemoveRange(0, drop);
            }
        }

        if (!IsArmed && stopFired)
        {
            StopTriggerTime = t;
            Stop();
            return;
        }
        if (durationFired) Stop();
    }

}
