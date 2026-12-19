namespace Hil.Core;

public sealed record Sample(double Time, double EgoSpeed, double LeadSpeed, double Gap, double Accel, bool RadarValid, string Mode)
{
    /// <summary>Latched once the ego touches the lead vehicle or an in-path traffic object.</summary>
    public bool Collision { get; init; }
    /// <summary>ACC/AEB command before actuator lag, grip and driver braking.</summary>
    public double AccelRequest { get; init; }
    /// <summary>Distance (m) to the object the controller is tracking.</summary>
    public double TargetDistance { get; init; }
    /// <summary>Longitudinal speed (m/s) of the tracked object.</summary>
    public double TargetSpeed { get; init; }
    public string Target { get; init; } = "Lead vehicle";
}

// Demonstration model only. SI units; fixed virtual time step, no physical I/O.
public sealed class Simulation
{
    public const int StepMilliseconds = 20;
    public const double StepSeconds = StepMilliseconds / 1000d;
    /// <summary>Upper limit of the ego speed state (216 km/h), the same limit as the scenario initial conditions.</summary>
    public const double MaxEgoSpeed = 60;
    public const string ModeReady = "Ready", ModeAcc = "ACC", ModeAeb = "AEB demo", ModeRadarLost = "Radar unavailable", ModeCollision = "Collision";

    ModelParameters parameters = ModelParameters.Reference;
    long stepCount;
    VehicleDynamicsSettings? dynamics;
    double actuatorAcceleration;
    public bool UsesVehicleDynamics => dynamics is not null;

    public double SetSpeed { get; set; } = 22.22;
    public double LeadSpeed { get; set; } = 13.89;
    /// <summary>Radar validity as seen by the ACC/AEB controller (written directly or via the virtual CAN bus).</summary>
    public bool RadarValid { get; set; } = true;
    public double EgoTravel { get; private set; }
    /// <summary>Closing speed (m/s) at the moment of first contact; zero when no collision occurred.</summary>
    public double ImpactSpeed { get; private set; }
    public string CollisionWith { get; private set; } = "";
    public bool Collided => Current.Collision;
    /// <summary>Scenario traffic participants that the radar can detect (empty in the original model).</summary>
    public List<TrafficObject> Traffic { get; } = new();
    public ModelParameters Parameters { get => parameters; set { ArgumentNullException.ThrowIfNull(value); value.Validate(); parameters = value; } }
    public Sample Current { get; private set; } = Initial(new VirtualBenchConfig());

    public void Reset() => Reset(new VirtualBenchConfig());
    public void Reset(VirtualBenchConfig config, VehicleDynamicsSettings? settings = null)
    {
        config.Validate(); settings?.Validate();
        dynamics = settings; actuatorAcceleration = 0;
        EgoTravel = 0; stepCount = 0; ImpactSpeed = 0; CollisionWith = "";
        SetSpeed = config.SetSpeed; LeadSpeed = config.LeadSpeed; RadarValid = config.RadarValid;
        Current = Initial(config);
        var initialTarget = FindTarget(0, config.Gap);
        Current = Current with { TargetDistance = initialTarget.Distance, TargetSpeed = initialTarget.Speed, Target = initialTarget.Name };
        if (Current.Collision)
        {
            CollisionWith = "Lead vehicle";
            ImpactSpeed = Math.Max(0, config.EgoSpeed - config.LeadSpeed);
        }
        else
        {
            foreach (var obj in Traffic)
            {
                var atStart = obj.StateAt(0, 0);
                if (!TrafficContact(obj, atStart, atStart)) continue;
                CollisionWith = obj.Name;
                ImpactSpeed = Math.Abs(config.EgoSpeed - obj.Speed);
                Current = Current with { Collision = true, Mode = ModeCollision, TargetDistance = 0, TargetSpeed = obj.Speed, Target = obj.Name };
                break;
            }
        }
    }

    static Sample Initial(VirtualBenchConfig c) =>
        new(0, c.EgoSpeed, c.LeadSpeed, c.Gap, 0, c.RadarValid, c.Gap == 0 ? ModeCollision : ModeReady)
        { Collision = c.Gap == 0, TargetDistance = c.Gap, TargetSpeed = c.LeadSpeed };

    /// <summary>The object the radar tracks: nearest in-path object ahead within sensor range.</summary>
    public (double Distance, double Speed, string Name, bool Found) FindTarget(double time, double gap)
    {
        double distance = gap, speed = LeadSpeed; string name = "Lead vehicle";
        foreach (var obj in Traffic)
        {
            var (d, lateral) = obj.StateAt(time, EgoTravel);
            if (obj.InPath(lateral) && d >= 0 && d < distance) { distance = Math.Max(0, d); speed = obj.Speed; name = obj.Name; }
        }
        return (distance, speed, name, distance <= parameters.SensorRange);
    }

    public Sample Step(double? roadFriction = null, double driverBrakePercent = 0)
    {
        double friction = roadFriction ?? dynamics?.InitialRoadFriction ?? 0.9;
        if (!double.IsFinite(friction) || friction < 0.05 || friction > 1 ||
            !double.IsFinite(driverBrakePercent) || driverBrakePercent < 0 || driverBrakePercent > 100)
            throw new ArgumentOutOfRangeException(nameof(roadFriction), "Grip must be 0.05–1 and brake pedal 0–100%.");
        var s = Current;
        var p = parameters;
        double t = s.Time;
        if (s.Collision) return StepAfterCollision(s);

        var target = FindTarget(t, s.Gap);
        double relative = s.EgoSpeed - target.Speed;
        double a; string mode;
        if (!RadarValid) { a = 0; mode = ModeRadarLost; }
        else
        {
            double speedTerm = p.KpSpeed * (SetSpeed - s.EgoSpeed);
            double timeGap = p.TimeGap * p.TimeGapFactorAt(s.EgoSpeed * 3.6);
            double gapTerm = target.Found ? p.KpGap * (target.Distance - (p.StandstillGap + timeGap * s.EgoSpeed)) - p.KdRelative * relative : double.PositiveInfinity;
            a = Math.Clamp(Math.Min(speedTerm, gapTerm), p.DecelMax, p.AccelMax);
            mode = ModeAcc;
            if (target.Found && relative > 0 && target.Distance / relative < p.AebTtc * p.AebTtcFactorAt(s.EgoSpeed * 3.6, relative)) { a = p.AebDecel; mode = ModeAeb; }
        }

        double request = a;
        if (dynamics is not null)
        {
            // A simplified net-acceleration actuator, limited by available longitudinal tyre grip.
            // The brake pedal takes priority over positive ACC demand; no driver accelerator override.
            double grip = friction * VehicleDynamicsSettings.Gravity;
            double brakeDemand = -VehicleDynamicsSettings.Gravity * driverBrakePercent / 100;
            double demand = driverBrakePercent > 0 ? Math.Min(request, brakeDemand) : request;
            double bounded = Math.Clamp(demand, -grip, grip);
            double alpha = 1 - Math.Exp(-StepSeconds / dynamics.ActuatorTimeConstant);
            actuatorAcceleration = Math.Clamp(actuatorAcceleration + alpha * (bounded - actuatorAcceleration), -grip, grip);
            a = actuatorAcceleration;
        }

        double v = Math.Max(0, s.EgoSpeed + a * StepSeconds);
        // The model is specified for 0–216 km/h (initial conditions, set speed, Plant/EgoSpeed range).
        // A slow actuator can carry the ego past the set speed; hold it at the model limit.
        if (v > MaxEgoSpeed)
        {
            v = MaxEgoSpeed;
            a = Math.Max(0, (v - s.EgoSpeed) / StepSeconds);
        }
        double meanSpeed = (s.EgoSpeed + v) * 0.5;
        // Integrate to the exact stop inside a step; no reverse movement or phantom deceleration while held.
        if (a < 0 && v == 0)
        {
            meanSpeed = s.EgoSpeed * Math.Min(StepSeconds, -s.EgoSpeed / a) / (2 * StepSeconds);
            a = -s.EgoSpeed / StepSeconds;
        }
        double previousTravel = EgoTravel;
        EgoTravel += meanSpeed * StepSeconds;
        double rawGap = s.Gap + (LeadSpeed - meanSpeed) * StepSeconds;
        double gap = Math.Max(0, rawGap);
        double time = ++stepCount * StepSeconds;

        // Contact detection: primary lead, or overlapping traffic at the ego front-bumper reference.
        // Swept rectangular overlap includes the full nominal ego length and participant length.
        bool collision = false;
        if (rawGap <= 0 && s.Gap > 0) { collision = true; CollisionWith = "Lead vehicle"; ImpactSpeed = Math.Max(0, meanSpeed - LeadSpeed); }
        foreach (var obj in Traffic)
        {
            if (collision) break;
            var before = obj.StateAt(t, previousTravel);
            var after = obj.StateAt(time, EgoTravel);
            if (TrafficContact(obj, before, after))
            { collision = true; CollisionWith = obj.Name; ImpactSpeed = Math.Abs(meanSpeed - obj.Speed); }
        }
        if (collision) { mode = ModeCollision; a = 0; }
        var next = FindTarget(time, gap);
        return Current = new(time, v, LeadSpeed, gap, a, RadarValid, mode)
        { Collision = collision, AccelRequest = request, TargetDistance = next.Distance, TargetSpeed = next.Speed, Target = next.Name };
    }

    // Intersect the two swept overlap intervals on the same 20 ms tick; merely
    // being in the lane at a different instant does not establish contact.
    static bool TrafficContact(TrafficObject obj, (double Distance, double Lateral) before,
        (double Distance, double Lateral) after)
    {
        double enter = 0, exit = 1;
        bool Clip(double start, double end, double min, double max)
        {
            double delta = end - start;
            if (delta == 0) return start >= min && start <= max;
            double a = (min - start) / delta, b = (max - start) / delta;
            enter = Math.Max(enter, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            return enter <= exit;
        }
        double width = TrafficObject.EgoHalfWidth + obj.HalfWidth;
        return Clip(before.Distance, after.Distance, -TrafficObject.EgoLength - obj.Length, 0) &&
            Clip(before.Lateral, after.Lateral, -width, width);
    }

    // Simplified post-impact behaviour: the ego is held against the struck object (no rebound or damage model).
    Sample StepAfterCollision(Sample s)
    {
        double objectSpeed = CollisionWith == "Lead vehicle" ? LeadSpeed : Traffic.FirstOrDefault(o => o.Name == CollisionWith)?.Speed ?? 0;
        double v = Math.Min(s.EgoSpeed, objectSpeed);
        double meanSpeed = (s.EgoSpeed + v) * 0.5;
        EgoTravel += meanSpeed * StepSeconds;
        double gap = Math.Max(0, s.Gap + (LeadSpeed - meanSpeed) * StepSeconds);
        double time = ++stepCount * StepSeconds;
        return Current = s with { Time = time, EgoSpeed = v, LeadSpeed = LeadSpeed, Gap = gap, Accel = 0, AccelRequest = 0, RadarValid = RadarValid };
    }
}

// Deterministic visualization kinematics, independent of ADAS physics.
// Velocities are in the ego-relative display axes, not world-space traffic dynamics.
public static class SceneMotion
{
    public static (double X, double Z) Position(double x,double z,double signal,double gain,
        double time,double start,double duration,double vx,double vz)
    {
        if (!double.IsFinite(x)||!double.IsFinite(z)||!double.IsFinite(signal)||!double.IsFinite(gain)
            ||!double.IsFinite(time)||!double.IsFinite(start)||!double.IsFinite(duration)
            ||!double.IsFinite(vx)||!double.IsFinite(vz)||start<0||duration<0)
            throw new ArgumentOutOfRangeException(nameof(time),"Scene motion requires finite values and nonnegative start/duration.");
        double elapsed=Math.Clamp(time-start,0,duration);
        return (x+vx*elapsed,z+gain*signal+vz*elapsed);
    }
}
