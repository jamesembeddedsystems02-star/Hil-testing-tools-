using System.Globalization;

namespace Hil.Core;

/// <summary>Native Automation waveform, sampled on the virtual 20 ms model raster.</summary>
internal sealed class AutomationWaveform(long duration, string mode, (long Tick, double Value)[] points,
    double offset = 0, double amplitude = 0, long period = 0)
{
    public long Steps => duration;
    public string Mode => mode;
    public int PointCount => points.Length;
    long segment;
    public double Sample(long tick)
    {
        if (mode == "sine") return offset + amplitude * Math.Sin(2 * Math.PI * (tick % period) / period);
        while (segment + 1 < points.Length && tick >= points[segment + 1].Tick) segment++;
        var first = points[segment];
        if (mode == "step" || segment + 1 == points.Length) return first.Value;
        var second = points[segment + 1];
        return double.Lerp(first.Value, second.Value, (double)(tick - first.Tick) / (second.Tick - first.Tick));
    }

    public static AutomationWaveform Parse(string specification, double seconds, Variable? target)
    {
        static double Number(string s) => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)
            ? n : throw new ArgumentException("Use finite waveform numbers with a decimal point.");
        void CheckRange(double v)
        {
            if (!double.IsFinite(v) || (target != null && (v < target.Min || v > target.Max)))
                throw new ArgumentException(target is null ? "Waveform bounds must be finite."
                    : FormattableString.Invariant($"Waveform exceeds {target.Path} range {target.Min:G6}..{target.Max:G6} {target.Unit}."));
        }
        long duration = Bench.DurationSteps(seconds);
        if (duration < 1) throw new ArgumentException("Waveform duration must be at least 20 ms.");
        if (string.IsNullOrWhiteSpace(specification) || specification.Length > 24_000)
            throw new ArgumentException("Enter a waveform specification, up to 24,000 characters.");
        var split = specification.Split(':', 2, StringSplitOptions.TrimEntries);
        if (split.Length != 2) throw new ArgumentException("Start the waveform with step:, linear: or sine:.");
        var values = split[1].Split(';', StringSplitOptions.TrimEntries);
        var mode = split[0].ToLowerInvariant();
        if (mode == "sine")
        {
            if (values.Length != 3) throw new ArgumentException("Sine syntax: sine: offset; amplitude; period in seconds.");
            double offset = Number(values[0]), amplitude = Number(values[1]);
            long period = Bench.DurationSteps(Number(values[2]));
            if (amplitude < 0 || period < 4 || period > 180_000)
                throw new ArgumentException("Sine amplitude must be nonnegative and period must be 0.08–3600 seconds.");
            CheckRange(offset - amplitude);
            CheckRange(offset + amplitude);
            return new(duration, mode, [], offset, amplitude, period);
        }
        if (mode != "step" && mode != "linear") throw new ArgumentException("Waveform kind must be step, linear or sine.");
        if (values.Length is < 2 or > 512) throw new ArgumentException("Use 2–512 waveform points.");
        var points = new (long Tick, double Value)[values.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var point = values[i].Split('=', 2);
            if (point.Length != 2) throw new ArgumentException("Enter each table point as time=value.");
            long tick = Bench.DurationSteps(Number(point[0]));
            double v = Number(point[1]);
            if ((i == 0 && tick != 0) || (i > 0 && tick <= points[i - 1].Tick) || tick > duration)
                throw new ArgumentException("Table must start at zero with strictly increasing times within the duration.");
            CheckRange(v);
            points[i] = (tick, v);
        }
        if (points[^1].Tick != duration) throw new ArgumentException("The last table time must match the block duration.");
        return new(duration, mode, points);
    }
}
