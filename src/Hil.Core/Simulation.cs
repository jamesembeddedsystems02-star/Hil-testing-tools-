namespace Hil.Core;
public sealed record Sample(double Time, double EgoSpeed, double LeadSpeed, double Gap, double Accel, bool RadarValid, string Mode);
// Demonstration model only. SI units; fixed virtual time step, no physical I/O.
public sealed class Simulation
{
    public const double StepSeconds = 0.02;
    public double SetSpeed { get; set; } = 22.22;
    public double LeadSpeed { get; set; } = 13.89;
    public bool RadarValid { get; set; } = true;
    public double EgoTravel { get; private set; }
    public Sample Current { get; private set; } = new(0,22.22,13.89,40,0,true,"Ready");
    public void Reset() => Reset(new VirtualBenchConfig());
    public void Reset(VirtualBenchConfig config)
    {
        config.Validate(); EgoTravel=0; SetSpeed=config.SetSpeed; LeadSpeed=config.LeadSpeed;
        RadarValid=config.RadarValid;
        Current=new(0,config.EgoSpeed,config.LeadSpeed,config.Gap,0,RadarValid,"Ready");
    }
    public Sample Step()
    {
        var s=Current;
        var relative=s.EgoSpeed-LeadSpeed;
        var desiredGap=3+1.5*s.EgoSpeed;
        var a=RadarValid ? Math.Clamp(Math.Min(0.7*(SetSpeed-s.EgoSpeed),0.35*(s.Gap-desiredGap)-0.65*relative),-3,2) : 0;
        var mode=RadarValid ? "ACC" : "Radar unavailable";
        if(RadarValid && relative>0 && s.Gap/relative<1.5) { a=-6; mode="AEB demo"; }
        var v=Math.Max(0,s.EgoSpeed+a*StepSeconds);
        EgoTravel+=(s.EgoSpeed+v)*0.5*StepSeconds;
        var gap=Math.Max(0,s.Gap+(LeadSpeed-(s.EgoSpeed+v)/2)*StepSeconds);
        return Current=new(s.Time+StepSeconds,v,LeadSpeed,gap,a,RadarValid,mode);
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
