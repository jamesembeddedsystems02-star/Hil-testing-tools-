namespace Hil.Core;

public sealed record VirtualBenchConfig(double EgoSpeed=22.22, double LeadSpeed=13.89,
    double Gap=40, double SetSpeed=22.22, bool RadarValid=true)
{
    public void Validate()
    {
        foreach (var (name,value,max) in new[] { (nameof(EgoSpeed),EgoSpeed,60d),
            (nameof(LeadSpeed),LeadSpeed,60d), (nameof(Gap),Gap,10000d),
            (nameof(SetSpeed),SetSpeed,60d) })
            if (!double.IsFinite(value) || value<0 || value>max)
                throw new ArgumentOutOfRangeException(name);
    }
}
