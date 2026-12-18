namespace Hil.Core;

/// <summary>
/// Calibratable ACC/AEB controller parameters (the "working page" edited from the Measurement
/// workspace, like ControlDesk calibration). Defaults reproduce the original educational model exactly.
/// </summary>
public sealed record ModelParameters(
    double TimeGap = 1.5,          // s, ACC desired time gap
    double StandstillGap = 3,      // m, ACC desired gap at standstill
    double KpSpeed = 0.7,          // 1/s, speed-control gain
    double KpGap = 0.35,           // 1/s², gap-control gain
    double KdRelative = 0.65,      // 1/s, relative-speed damping
    double AccelMax = 2,           // m/s², comfort acceleration limit
    double DecelMax = -3,          // m/s², ACC deceleration limit
    double AebTtc = 1.5,           // s, AEB time-to-collision trigger
    double AebDecel = -6,          // m/s², AEB braking command
    double SensorRange = 200)      // m, radar detection range
{
    public static ModelParameters Reference { get; } = new();

    // ---- Calibration tables (ControlDesk Table Editor). Defaults are neutral (factor 1.0) so the
    // original model behaviour is reproduced exactly until a learner edits a table point.

    /// <summary>Curve axis: ego speed [km/h] for the ACC time-gap factor.</summary>
    public double[] TimeGapFactorAxis { get; init; } = [0, 30, 60, 90, 120, 150, 180];
    /// <summary>Curve values: factor applied to TimeGap at the axis speeds [-].</summary>
    public double[] TimeGapFactor { get; init; } = [1, 1, 1, 1, 1, 1, 1];
    /// <summary>Map X axis: ego speed [km/h] for the AEB TTC threshold factor.</summary>
    public double[] AebTtcFactorEgoAxis { get; init; } = [0, 30, 60, 90, 120, 150];
    /// <summary>Map Y axis: closing speed [m/s] for the AEB TTC threshold factor.</summary>
    public double[] AebTtcFactorClosingAxis { get; init; } = [0, 5, 10, 20, 40];
    /// <summary>Map values [ego index][closing index]: factor applied to AebTtc [-].</summary>
    public double[][] AebTtcFactor { get; init; } = [[1, 1, 1, 1, 1], [1, 1, 1, 1, 1], [1, 1, 1, 1, 1], [1, 1, 1, 1, 1], [1, 1, 1, 1, 1], [1, 1, 1, 1, 1]];

    public const double FactorMin = 0.2, FactorMax = 3;

    /// <summary>Time-gap factor at the given ego speed (linear interpolation, clamped at the axis ends).</summary>
    public double TimeGapFactorAt(double egoKph) => Interpolate(TimeGapFactorAxis, TimeGapFactor, egoKph);

    /// <summary>AEB TTC factor at the given operating point (bilinear interpolation, clamped).</summary>
    public double AebTtcFactorAt(double egoKph, double closingMps)
    {
        var x = AebTtcFactorEgoAxis;
        var (i, fx) = Locate(x, egoKph);
        var (j, fy) = Locate(AebTtcFactorClosingAxis, closingMps);
        double Row(int r) => Lerp(AebTtcFactor[r][j], AebTtcFactor[r][Math.Min(j + 1, AebTtcFactorClosingAxis.Length - 1)], fy);
        return Lerp(Row(i), Row(Math.Min(i + 1, x.Length - 1)), fx);
    }

    static double Lerp(double a, double b, double f) => f == 0 ? a : a + (b - a) * f;

    static (int Index, double Fraction) Locate(double[] axis, double x)
    {
        if (!(x > axis[0])) return (0, 0);
        int last = axis.Length - 1;
        if (x >= axis[last]) return (last, 0);
        int i = 0;
        while (x >= axis[i + 1]) i++;
        return (i, (x - axis[i]) / (axis[i + 1] - axis[i]));
    }

    static double Interpolate(double[] axis, double[] values, double x)
    {
        var (i, f) = Locate(axis, x);
        return Lerp(values[i], values[Math.Min(i + 1, values.Length - 1)], f);
    }

    public void Validate()
    {
        Check(nameof(TimeGap), TimeGap, 0.5, 5);
        Check(nameof(StandstillGap), StandstillGap, 0.5, 20);
        Check(nameof(KpSpeed), KpSpeed, 0, 5);
        Check(nameof(KpGap), KpGap, 0, 5);
        Check(nameof(KdRelative), KdRelative, 0, 5);
        Check(nameof(AccelMax), AccelMax, 0, 5);
        Check(nameof(DecelMax), DecelMax, -10, 0);
        Check(nameof(AebTtc), AebTtc, 0, 5);
        Check(nameof(AebDecel), AebDecel, -12, 0);
        Check(nameof(SensorRange), SensorRange, 10, 1000);
        CheckAxis(nameof(TimeGapFactorAxis), TimeGapFactorAxis, 0, 250, 7);
        CheckValues(nameof(TimeGapFactor), TimeGapFactor, TimeGapFactorAxis.Length);
        CheckAxis(nameof(AebTtcFactorEgoAxis), AebTtcFactorEgoAxis, 0, 250, 6);
        CheckAxis(nameof(AebTtcFactorClosingAxis), AebTtcFactorClosingAxis, 0, 100, 5);
        if (AebTtcFactor is null || AebTtcFactor.Length != AebTtcFactorEgoAxis.Length)
            throw new ArgumentException($"{nameof(AebTtcFactor)} needs one row per ego-speed axis point.");
        for (int i = 0; i < AebTtcFactor.Length; i++)
            CheckValues($"{nameof(AebTtcFactor)}[{i}]", AebTtcFactor[i], AebTtcFactorClosingAxis.Length);
    }

    // Table sizes are fixed by the model's variable description (like an A2L CURVE/MAP of fixed size).
    static void CheckAxis(string name, double[]? axis, double min, double max, int count)
    {
        if (axis is null || axis.Length != count)
            throw new ArgumentException($"{name} needs exactly {count} axis points.");
        for (int i = 0; i < axis.Length; i++)
        {
            Check($"{name}[{i}]", axis[i], min, max);
            if (i > 0 && axis[i] <= axis[i - 1])
                throw new ArgumentException($"{name} must be strictly increasing (point {i} = {axis[i]} after {axis[i - 1]}).");
        }
    }

    static void CheckValues(string name, double[]? values, int count)
    {
        if (values is null || values.Length != count)
            throw new ArgumentException($"{name} needs exactly {count} values, one per axis point.");
        for (int i = 0; i < values.Length; i++) Check($"{name}[{i}]", values[i], FactorMin, FactorMax);
    }

    static void Check(string name, double value, double min, double max)
    {
        if (!double.IsFinite(value) || value < min || value > max)
            throw new ArgumentOutOfRangeException(name, value, $"{name} must be within {min}..{max}.");
    }

    /// <summary>Value equality including table contents (arrays compare by element, not by reference).</summary>
    public bool Equals(ModelParameters? other) =>
        other is not null && TimeGap == other.TimeGap && StandstillGap == other.StandstillGap && KpSpeed == other.KpSpeed &&
        KpGap == other.KpGap && KdRelative == other.KdRelative && AccelMax == other.AccelMax && DecelMax == other.DecelMax &&
        AebTtc == other.AebTtc && AebDecel == other.AebDecel && SensorRange == other.SensorRange &&
        Same(TimeGapFactorAxis, other.TimeGapFactorAxis) && Same(TimeGapFactor, other.TimeGapFactor) &&
        Same(AebTtcFactorEgoAxis, other.AebTtcFactorEgoAxis) && Same(AebTtcFactorClosingAxis, other.AebTtcFactorClosingAxis) &&
        AebTtcFactor.Length == other.AebTtcFactor.Length && AebTtcFactor.Zip(other.AebTtcFactor).All(r => Same(r.First, r.Second));

    static bool Same(double[] a, double[] b) => a.AsSpan().SequenceEqual(b);

    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (var x in new[] { TimeGap, StandstillGap, KpSpeed, KpGap, KdRelative, AccelMax, DecelMax, AebTtc, AebDecel, SensorRange })
            h.Add(x);
        foreach (var x in TimeGapFactor) h.Add(x);
        foreach (var row in AebTtcFactor) foreach (var x in row) h.Add(x);
        return h.ToHashCode();
    }
}


/// <summary>
/// A traffic participant defined in the scenario (ModelDesk "fellow"). Unlike Motion decorations,
/// these objects are part of the simulation: the radar detects them and the ego can collide with them.
/// Distance is measured from the ego front bumper to the object's near edge at t = 0 (positive ahead).
/// Lateral is relative to the ego lane centre (negative = left lane). Longitudinal speed applies from
/// t = 0; lateral motion runs from Start for Duration seconds and then holds.
/// </summary>
public sealed record TrafficObject(string Name, string Kind, double Distance, double Lateral, double Speed,
    double LateralSpeed = 0, double Start = 0, double Duration = 0)
{
    public const double EgoHalfWidth = 0.95;
    public const double EgoLength = 4.4; // nominal rectangular passenger car footprint
    public double Length => Kind == "Pedestrian" ? 0.5 : 4.4;
    public double HalfWidth => Kind == "Pedestrian" ? 0.3 : 0.95;

    /// <summary>Distance ahead of the ego front bumper and lateral offset at the given virtual time.</summary>
    public (double Distance, double Lateral) StateAt(double time, double egoTravel)
    {
        double elapsed = Math.Clamp(time - Start, 0, Duration);
        return (Distance + Speed * time - egoTravel, Lateral + LateralSpeed * elapsed);
    }

    public bool InPath(double lateral) => Math.Abs(lateral) <= EgoHalfWidth + HalfWidth;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80) throw new ArgumentException("Traffic object needs a name (max 80 characters).");
        if (Kind is not ("Car" or "Pedestrian")) throw new ArgumentException($"Unknown traffic object kind '{Kind}'.");
        foreach (var (n, v, lo, hi) in new[] { (nameof(Distance), Distance, -50d, 10000d), (nameof(Lateral), Lateral, -20d, 20d),
            (nameof(Speed), Speed, 0d, 70d), (nameof(LateralSpeed), LateralSpeed, -10d, 10d), (nameof(Start), Start, 0d, 3600d), (nameof(Duration), Duration, 0d, 3600d) })
            if (!double.IsFinite(v) || v < lo || v > hi) throw new ArgumentOutOfRangeException(n, v, $"{n} must be within {lo}..{hi}.");
    }
}
