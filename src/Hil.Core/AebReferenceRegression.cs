namespace Hil.Core;

/// <summary>Independent educational scenario bundle derived from the user's AEB workflow reference.
/// Expectations are evaluated by SequenceRunner against virtual signals, not reference lookup tables.</summary>
public static class AebReferenceRegression
{
    public const double ReactionLimitSeconds = 0.22;
    public const double ReactionTtcSeconds = 1.5;
    public static (TestSequence Sequence, IReadOnlyList<ScenarioDefinition> Scenarios) Create(
        IEnumerable<string>? existingScenarioNames = null)
    {
        var names = new HashSet<string>(existingScenarioNames ?? Array.Empty<string>(), StringComparer.Ordinal);
        string Unique(string root)
        {
            string name = root;
            for (int i = 2; !names.Add(name); i++) name = $"{root} ({i})";
            return name;
        }
        var scenarios = new List<ScenarioDefinition>();
        var sequence = new TestSequence
        {
            Name = "TC_AEB_ReferenceRegression",
            Description = "Educational stationary-target sweep at 20/40/50 km/h plus 500 ms radar CAN loss. " +
                "Reaction is first AEB active after measured TTC < 1.5 s, limit 0.22 s. " +
                "An unobserved trigger is not a pass. CAN timeout uses virtual validity/mode, not a UDS DTC test."
        };
        var blocks = sequence.Blocks;
        TestBlock Check(string variable, string op, double value) =>
            new() { Kind = BlockKind.Check, Variable = variable, Operator = op, Value = value };
        TestBlock Wait(double seconds) => new() { Kind = BlockKind.Wait, Time = seconds };
        void Load(ScenarioDefinition scenario)
        {
            scenario.Validate();
            scenarios.Add(scenario);
            blocks.Add(new() { Kind = BlockKind.LoadScenario, Text = scenario.Name });
        }
        foreach (int speed in new[] { 20, 40, 50 })
        {
            double distance = speed * 1.5;
            Load(new ScenarioDefinition
            {
                Name = Unique($"AEB reference {speed} km/h"),
                Description = $"Stationary target at {distance} m; ego and set speed {speed} km/h.",
                Initial = new(speed / 3.6, 0, distance, speed / 3.6),
                Duration = 15
            });
            blocks.Add(new() { Kind = BlockKind.Comment, Text = $"Stationary-target phase: {speed} km/h, gap {distance} m." });
            blocks.Add(Check("Plant/EgoSpeed", "==", speed));
            blocks.Add(Check("Environment/Gap", "==", distance));
            blocks.Add(Wait(15));
            // A tiny positive lower bound rejects contact without treating zero gap as acceptable.
            blocks.Add(new() { Kind = BlockKind.EvaluateBand, Variable = "Environment/Gap", Value = 0.000001, Value2 = 10000, Time = 0, Time2 = 15 });
            blocks.Add(Check("Simulation/Collision", "==", 0));
            blocks.Add(new()
            {
                Kind = BlockKind.EvaluateEventWithin, Variable = "Sensor/Radar/TTC", Operator = "<",
                Value = ReactionTtcSeconds, Variable2 = "ACC/AebActive", Operator2 = "==", Value2 = 1,
                Limit = ReactionLimitSeconds, Time = 0, Time2 = 15
            });
            blocks.Add(new() { Kind = BlockKind.Log, Variable = "Environment/Gap" });
        }
        Load(new ScenarioDefinition
        {
            Name = Unique("AEB reference radar CAN loss 500 ms"),
            Description = "Radar message suppression from 5.0 to 5.5 virtual seconds.",
            Duration = 6,
            Faults = { new(ScenarioDefinition.RadarMessageLoss, 5, 5.5) }
        });
        blocks.Add(Wait(4.9));
        blocks.Add(Check("ACC/RadarValidIn", "==", 1));
        blocks.Add(Wait(0.2));
        blocks.Add(Check("ACC/RadarValidIn", "==", 0));
        blocks.Add(Check("ACC/Mode", "==", 3));
        blocks.Add(Wait(0.5));
        blocks.Add(Check("ACC/RadarValidIn", "==", 1));
        blocks.Add(Check("ACC/Mode", "!=", 3));
        blocks.Add(new() { Kind = BlockKind.Comment, Text = "UDS/DTC verdict not covered: this checks the virtual CAN timeout and recovery only." });
        return (sequence, scenarios);
    }
}
