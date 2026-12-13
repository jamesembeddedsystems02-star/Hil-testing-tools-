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
        foreach (var c in Channels) b.Append(',').Append('"').Append(c.Path.Replace("\"", "\"\"")).Append(" [").Append(c.Unit).Append("]\"");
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

/// <summary>Start trigger: recording begins when Variable Operator Value holds.</summary>
public sealed record RecorderTrigger(string Variable, string Operator, double Value);

/// <summary>
/// ControlDesk-style recorder (optional start/stop triggers with pre-trigger time and automatic stop): captures selected variables every Downsample model steps
/// (raster = Downsample × 20 ms) until stopped, then exports CSV or ASAM MDF 4.10 (.mf4).
/// </summary>
public sealed class Recorder
{
    public const int MaxValues = 5_000_000;
    readonly VariableRegistry variables;
    readonly Func<double> clock;
    readonly List<double> time = new();
    List<double>[] columns = Array.Empty<List<double>>();
    Variable[] active = Array.Empty<Variable>();
    int counter;
    DateTime startUtc;

    public Recorder(VariableRegistry variables, Func<double> clock) { this.variables = variables; this.clock = clock; }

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
    public bool Truncated { get; private set; }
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
    Variable? triggerVariable;
    Variable? stopTriggerVariable;

    public void Start()
    {
        if (Downsample < 1 || Downsample > 1000) throw new ArgumentOutOfRangeException(nameof(Downsample));
        if (Channels.Count == 0) throw new InvalidOperationException("Select at least one variable to record.");
        if (!double.IsFinite(PreTrigger) || PreTrigger < 0 || PreTrigger > 60) throw new ArgumentOutOfRangeException(nameof(PreTrigger), "Pre-trigger must be 0..60 s.");
        if (!double.IsFinite(StopAfter) || StopAfter < 0 || StopAfter > 3600) throw new ArgumentOutOfRangeException(nameof(StopAfter), "Duration must be 0..3600 s.");
        triggerVariable = null;
        stopTriggerVariable = null;
        if (Trigger != null)
        {
            triggerVariable = variables[Trigger.Variable];
            if (!SequenceRunner.Operators.Contains(Trigger.Operator)) throw new ArgumentException($"Unknown trigger operator '{Trigger.Operator}'.");
            if (!double.IsFinite(Trigger.Value)) throw new ArgumentOutOfRangeException(nameof(Trigger), "Trigger threshold must be finite.");
        }
        if (StopTrigger != null)
        {
            stopTriggerVariable = variables[StopTrigger.Variable];
            if (!SequenceRunner.Operators.Contains(StopTrigger.Operator)) throw new ArgumentException($"Unknown stop trigger operator '{StopTrigger.Operator}'.");
            if (!double.IsFinite(StopTrigger.Value)) throw new ArgumentOutOfRangeException(nameof(StopTrigger), "Stop trigger threshold must be finite.");
        }
        active = Channels.Distinct(StringComparer.OrdinalIgnoreCase).Select(p => variables[p]).ToArray();
        columns = active.Select(_ => new List<double>()).ToArray();
        time.Clear(); counter = 0; Truncated = false;
        startUtc = DateTime.UtcNow;
        IsRecording = true;
        IsArmed = Trigger != null;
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
        return Last;
    }

    /// <summary>Drops a running recording (used on platform reset).</summary>
    public void Discard() { IsRecording = false; IsArmed = false; time.Clear(); foreach (var c in columns) c.Clear(); }

    internal void Capture(bool force = false)
    {
        if (!IsRecording) return;
        if (!force && ++counter % Downsample != 0) return;
        if ((long)time.Count * (active.Length + 1) >= MaxValues) { Truncated = true; return; }
        double t = clock();
        time.Add(t);
        for (int i = 0; i < active.Length; i++) columns[i].Add(active[i].Read());
        if (IsArmed)
        {
            // Trim on the trigger sample too, otherwise the pretrigger window
            // retains an extra raster interval from the previously armed sample.
            int drop = 0;
            while (drop < time.Count && time[drop] < t - PreTrigger - 1e-9) drop++;
            if (drop > 0) { time.RemoveRange(0, drop); foreach (var c in columns) c.RemoveRange(0, drop); }
            if (SequenceRunner.Compare(triggerVariable!.Read(), Trigger!.Operator, Trigger.Value))
            {
                IsArmed = false;
                TriggerTime = t;
            }
        }
        if (!IsArmed && StopTrigger is not null && stopTriggerVariable is not null &&
            SequenceRunner.Compare(stopTriggerVariable.Read(), StopTrigger.Operator, StopTrigger.Value))
        {
            StopTriggerTime = t;
            Stop();
            return;
        }
        if (!IsArmed && StopAfter > 0 && TriggerTime is { } t0 && t - t0 >= StopAfter - 1e-9) Stop();
    }
}
