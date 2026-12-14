namespace Hil.Core;

public sealed record ScenarioSweepResult(int Run, double RampRate, double MinimumGap, double FinalLeadKph, bool Collision);

/// <summary>Runs a bounded sweep of the first chronological lead segment's ramp rate in fresh virtual benches.</summary>
public static class ScenarioSweep
{
    public static IReadOnlyList<ScenarioSweepResult> Run(ScenarioDefinition scenario, double low, double high, int count)
    {
        scenario.Validate();
        if (!double.IsFinite(low) || !double.IsFinite(high) || low <= 0 || high > 15 || low >= high || count is < 2 or > 25)
            throw new ArgumentException("Enter an ascending ramp range above 0 and up to 15 m/s², with 2–25 runs. Zero means an instant speed step, not a ramp.");
        if (scenario.Duration > 120)
            throw new ArgumentException("Virtual sweeps support scenario durations up to 120 s.");
        int steps = (int)Math.Floor(scenario.Duration / Simulation.StepSeconds + 1e-9);
        double start = scenario.LeadProfile.Select(s => s.Start).DefaultIfEmpty(double.PositiveInfinity).Min();
        int index = scenario.LeadProfile.FindIndex(s => s.Start == start);
        if (index < 0 || steps == 0 || start > (steps - 1) * Simulation.StepSeconds + 1e-9
            || scenario.LeadProfile.Count(s => s.Start == scenario.LeadProfile[index].Start) != 1)
            throw new ArgumentException("The scenario must have an unambiguous first lead segment before the final simulation tick.");
        var rates = new double[count];
        double previous = double.NegativeInfinity;
        for (int i = 0; i < count; ++i)
        {
            double rate = i == count - 1 ? high : i == 0 ? low : low + (high - low) * (i / (count - 1d));
            if (rate <= previous) throw new ArgumentException("Range is too narrow for the requested number of distinct values.");
            rates[i] = previous = rate;
        }
        var results = new List<ScenarioSweepResult>(count);
        for (int i = 0; i < count; ++i)
        {
            double rate = rates[i];
            var variant = scenario.Clone();
            variant.LeadProfile[index] = variant.LeadProfile[index] with { Accel = rate };
            variant.Validate();
            var bench = new Bench();
            bench.LoadScenario(variant);
            double minGap = scenario.Initial.Gap, finalLeadKph = scenario.Initial.LeadSpeed * 3.6;
            bool collision = false;
            for (int j = 0; j < steps; ++j)
            {
                var sample = bench.Step();
                minGap = Math.Min(minGap, sample.Gap);
                finalLeadKph = sample.LeadSpeed * 3.6;
                collision |= sample.Collision;
            }
            results.Add(new(i + 1, rate, minGap, finalLeadKph, collision));
        }
        return results;
    }
}
