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

/// <summary>
/// ControlDesk-style recorder: captures selected variables every Downsample model steps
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

    public void Start()
    {
        if (Downsample < 1 || Downsample > 1000) throw new ArgumentOutOfRangeException(nameof(Downsample));
        if (Channels.Count == 0) throw new InvalidOperationException("Select at least one variable to record.");
        active = Channels.Distinct(StringComparer.OrdinalIgnoreCase).Select(p => variables[p]).ToArray();
        columns = active.Select(_ => new List<double>()).ToArray();
        time.Clear(); counter = 0; Truncated = false;
        startUtc = DateTime.UtcNow;
        IsRecording = true;
        Capture(force: true);
    }

    public RecordingData Stop()
    {
        if (!IsRecording) throw new InvalidOperationException("Recorder is not running.");
        IsRecording = false;
        Last = new RecordingData(active.Select(v => (v.Path, v.Unit)).ToList(), time.ToArray(), columns.Select(c => c.ToArray()).ToArray(), startUtc);
        return Last;
    }

    /// <summary>Drops a running recording (used on platform reset).</summary>
    public void Discard() { IsRecording = false; time.Clear(); foreach (var c in columns) c.Clear(); }

    internal void Capture(bool force = false)
    {
        if (!IsRecording) return;
        if (!force && ++counter % Downsample != 0) return;
        if ((long)time.Count * (active.Length + 1) >= MaxValues) { Truncated = true; return; }
        time.Add(clock());
        for (int i = 0; i < active.Length; i++) columns[i].Add(active[i].Read());
    }
}
