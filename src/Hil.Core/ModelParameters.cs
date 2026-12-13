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
    }

    static void Check(string name, double value, double min, double max)
    {
        if (!double.IsFinite(value) || value < min || value > max)
            throw new ArgumentOutOfRangeException(name, value, $"{name} must be within {min}..{max}.");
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
