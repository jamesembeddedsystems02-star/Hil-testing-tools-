using System.Globalization;

namespace Hil.Core;

/// <summary>Controlled virtual trigger fixture; discontinuous target-speed step is a test stimulus,
/// not a physically representative braking maneuver or an OEM safety requirement.</summary>
public static class AebTriggerRegression
{
    public static (TestSequence Sequence, ScenarioDefinition Scenario) Create(int speedKph, bool applyStimulus = true)
    {
        if (speedKph is not (20 or 40 or 50)) throw new ArgumentOutOfRangeException(nameof(speedKph));
        double speed = speedKph / 3.6;
        var scenario = new ScenarioDefinition
        {
            Name = $"AEB controlled TTC stimulus {speedKph} km/h",
            Description = "Synthetic target-speed step at 0.10 s; equal initial speeds prevent an initial closing event. No controller calibration changes.",
            Initial = new(speed, speed, 1.35 * speed, speed),
            Duration = 15
        };
        if (applyStimulus) scenario.LeadProfile.Add(new(0.10, 0, 0));
        scenario.Validate();
        TestBlock Check(string variable, string op, double value) =>
            new() { Kind = BlockKind.Check, Variable = variable, Operator = op, Value = value };
        TestBlock Wait(double seconds) => new() { Kind = BlockKind.Wait, Time = seconds };
        var sequence = new TestSequence
        {
            Name = $"AEB controlled reaction {speedKph} km/h",
            Blocks =
            {
                new() { Kind = BlockKind.LoadScenario, Text = scenario.Name },
                Check("Plant/EgoSpeed", "==", speedKph),
                Check("Environment/Gap", "==", scenario.Initial.Gap),
                Wait(.08),
                Check("Sensor/Radar/TTC", ">=", AebReferenceRegression.ReactionTtcSeconds),
                Check("ACC/AebActive", "==", 0),
                Wait(.04),
                Check("Environment/LeadSpeed", "==", 0),
                Check("Sensor/Radar/TTC", "<", AebReferenceRegression.ReactionTtcSeconds),
                Wait(14.88),
                new() { Kind = BlockKind.EvaluateEventWithin, Variable = "Sensor/Radar/TTC", Operator = "<",
                    Value = AebReferenceRegression.ReactionTtcSeconds, Variable2 = "ACC/AebActive", Operator2 = "==", Value2 = 1,
                    Limit = AebReferenceRegression.ReactionLimitSeconds, Time = .10, Time2 = 2 },
                new() { Kind = BlockKind.EvaluateBand, Variable = "Environment/Gap", Value = .000001, Value2 = 10000, Time = 0, Time2 = 15 },
                Check("Simulation/Collision", "==", 0)
            }
        };
        return (sequence, scenario);
    }

    public static SequenceResult Execute(int speedKph, bool applyStimulus = true, ModelParameters? calibration = null)
    {
        var (sequence, scenario) = Create(speedKph, applyStimulus);
        return SequenceRunner.Run(sequence, [scenario], calibration);
    }

    public static bool Complete(SequenceResult run) =>
        run.Verdict == Verdict.Passed && run.Blocks.Count == 13 &&
        run.Blocks.Count(b => b.Verdict == Verdict.Passed) == 9 &&
        run.Blocks.SingleOrDefault(b => b.Index == 10)?.Plot is { } plot &&
        plot.Markers.Count(m => m.Label == "trigger") == 1 &&
        plot.Markers.Count(m => m.Label == "event") == 1;

    public static string Evidence(SequenceResult run) =>
        string.Join(" | ", run.Blocks.Where(b => b.Verdict != Verdict.Info)
            .Select(b => FormattableString.Invariant($"Block {b.Index + 1}, t={b.Time:F2}s: {b.Verdict}: {b.Evidence}")));
}
