namespace Hil.Core;

public sealed record PlotTriggerSettings(string Variable, string Operator, double Level,
    RecorderTriggerMode Mode = RecorderTriggerMode.Rising, double PreTrigger = 1, bool Repeat = false)
{
    public void Validate(VariableRegistry? variables = null)
    {
        if (string.IsNullOrWhiteSpace(Variable) || !SequenceRunner.Operators.Contains(Operator) ||
            !double.IsFinite(Level) || !Enum.IsDefined(Mode) || !double.IsFinite(PreTrigger) ||
            PreTrigger < 0 || PreTrigger > 9.98)
            throw new ArgumentException("Plot trigger requires a variable, valid condition, finite level and pre-trigger 0–9.98 s.");
        if (variables is not null && !variables.Contains(Variable))
            throw new ArgumentException($"Unknown plot trigger variable '{Variable}'.");
    }
}

/// <summary>Independent, bounded display acquisition. Never starts or changes a Recorder.
/// Trigger evaluation is at every 20 ms plant sample; display storage uses a selectable
/// leading raster and always retains the trigger and end boundary samples.</summary>
public sealed class VirtualPlotBuffer
{
    public const double Window = 10;
    public static readonly int[] Rasters = [20, 100, 500];
    public sealed record Point(double T, double[] V);
    readonly Variable[] signals;
    readonly Variable? triggerVariable;
    readonly PlotTriggerSettings? trigger;
    readonly int raster;
    readonly List<Point> recent = [];
    readonly List<Point> sweep = [];
    double? lastTime;
    bool? previous;
    bool acquiring;
    public double? TriggerTime { get; private set; }
    public bool Frozen => TriggerTime.HasValue && !acquiring;
    public string Status => trigger is null ? "Scrolling" : acquiring ? "Triggered — acquiring"
        : Frozen ? (trigger.Repeat ? "Hold — rearmed" : "Single-shot hold") : "Armed";
    public IReadOnlyList<Point> Points => TriggerTime.HasValue ? sweep : recent;
    public double? SweepStart => TriggerTime is double t ? Math.Max(0, t - trigger!.PreTrigger) : null;
    public double? SweepEnd => SweepStart is double t ? t + Window : null;

    public VirtualPlotBuffer(VariableRegistry variables, IEnumerable<string> paths, int rasterMs = 20, PlotTriggerSettings? trigger = null)
    {
        if (!Rasters.Contains(rasterMs)) throw new ArgumentException("Leading raster must be 20, 100 or 500 ms.");
        signals = paths.Select(p => variables[p]).ToArray();
        if (signals.Length is < 1 or > 4) throw new ArgumentException("Time plotter requires 1–4 signals.");
        trigger?.Validate(variables);
        this.trigger = trigger;
        triggerVariable = trigger is null ? null : variables[trigger.Variable];
        raster = rasterMs;
    }

    public void Reset()
    {
        recent.Clear(); sweep.Clear(); lastTime = null; previous = null; acquiring = false; TriggerTime = null;
    }

    public void Sample(double time)
    {
        if (!double.IsFinite(time) || time < 0) throw new ArgumentOutOfRangeException(nameof(time));
        if (lastTime is double last)
        {
            if (time < last - 1e-9) Reset();
            else if (Math.Abs(time - last) < 1e-9) return;
        }
        bool first = lastTime is null;
        lastTime = time;
        bool fired = false;
        if (trigger is not null)
        {
            double value = triggerVariable!.ReadForEvidence();
            if (!double.IsFinite(value)) previous = null;
            else
            {
                bool condition = SequenceRunner.Compare(value, trigger.Operator, trigger.Level);
                fired = trigger.Mode switch
                {
                    RecorderTriggerMode.Rising => previous == false && condition,
                    RecorderTriggerMode.Falling => previous == true && !condition,
                    RecorderTriggerMode.Level => condition,
                    _ => false
                };
                previous = condition;
            }
        }
        bool begin = fired && !acquiring && (!TriggerTime.HasValue || trigger!.Repeat);
        bool end = acquiring && time >= SweepEnd!.Value - 1e-9;
        bool store = first || (long)Math.Round(time * 1000) % raster == 0 || begin || end;
        if (store)
        {
            var point = new Point(time, signals.Select(v => v.ReadForEvidence()).ToArray());
            recent.Add(point);
            if (begin)
            {
                TriggerTime = time;
                sweep.Clear();
                sweep.AddRange(recent.Where(p => p.T >= SweepStart!.Value - 1e-9));
                acquiring = true;
            }
            else if (acquiring) sweep.Add(point);
        }
        while (recent.Count > 0 && recent[0].T < time - Window - 1e-9) recent.RemoveAt(0);
        if (end) acquiring = false;
    }
}
