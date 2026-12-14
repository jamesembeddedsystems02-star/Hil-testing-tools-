using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddAliveCounterTests(Action<string, string, Func<(bool, string)>> test)
    {
        const string dbc = """
            BO_ 300 Alpha: 1 Sim
             SG_ Counter : 0|2@1+ (1,0) [0|3] "" Tester
            BO_ 301 Beta: 1 Sim
             SG_ Counter : 7|2@0+ (1,0) [0|3] "" Tester
            BA_DEF_ BO_ "GenMsgCycleTime" INT 0 10000;
            BA_ "GenMsgCycleTime" BO_ 300 10;
            BA_ "GenMsgCycleTime" BO_ 301 20;
            """;
        AliveCounterConfig[] configs = [new("Alpha/Counter", 2), new("Beta/Counter", 2)];
        test("ALIVE-001", "Imported transmit counters wrap and advance per emitted frame", () =>
        {
            var bench = new Bench();
            var bus = new VirtualCanBus(DbcDatabase.Parse(dbc), []);
            bus.ConfigureAliveCounters(configs);
            bus.Process(0, bench.Variables, windowSeconds: 0.05);
            var a = bus.Trace.Where(f => f.Name == "Alpha").Select(f => f.Data[0]).ToArray();
            var b = bus.Trace.Where(f => f.Name == "Beta").Select(f => f.Data[0]).ToArray();
            bus.DisabledMessages.Add("Alpha");
            bus.Process(0.05, bench.Variables, windowSeconds: 0.05);
            bus.DisabledMessages.Clear();
            bus.Process(0.10, bench.Variables);
            var resumed = bus.LatestFrame("Alpha")!.Data[0];
            bus.Reset();
            bus.Process(0, bench.Variables);
            return (a.SequenceEqual(new byte[] { 0, 1, 2, 3, 0 }) && b.SequenceEqual(new byte[] { 0, 64, 128 }) &&
                resumed == 1 && bus.LatestFrame("Alpha")!.Data[0] == 0, "Intel and Motorola wire bytes; skip disabled slots; reset to zero");
        });
        test("ALIVE-002", "Alive counter configuration survives project serialization", () =>
        {
            var bench = new Bench();
            var project = new HilProject { DbcText = dbc, BusMappings = [] };
            project.ApplyTo(bench);
            bench.Bus.ConfigureAliveCounters(configs);
            var restored = new Bench();
            HilProject.FromJson(project.CaptureLiveState(bench).ToJson()).ApplyTo(restored);
            var persisted = restored.Bus.ConfiguredAliveCounters();
            return (persisted?.SequenceEqual(configs) == true, "Project snapshot roundtrip preserves qualified signal and width");
        });
        test("ALIVE-004", "Offline Automation uses and fingerprints project transmit counters", () =>
        {
            var bench = new Bench();
            bench.Bus.Load(DbcDatabase.Parse(dbc), [new("Alpha/Counter", "ACC/SetSpeed", MappingDirection.BusToModel)]);
            var scenario = ScenarioLibrary.Default;
            var sequence = new TestSequence { Name = "Counter check", Blocks =
            {
                new() { Kind = BlockKind.Wait, Time = 0.02 },
                new() { Kind = BlockKind.Check, Variable = "ACC/SetSpeed", Operator = "==", Value = 1 },
            } };
            var before = SequenceRunner.Run(sequence, projectBus: bench.Bus, initialScenario: scenario);
            bench.Bus.ConfigureAliveCounters(configs);
            var after = SequenceRunner.Run(sequence, projectBus: bench.Bus, initialScenario: scenario);
            var expected = AutomationRunEvidence.SetupFingerprint(ScenarioLibrary.BuiltIn(), bench.Model.Parameters, bench.Bus, scenario);
            return (before.Verdict == Verdict.Failed && after.Verdict == Verdict.Passed &&
                after.Evidence?.SetupSha256 == expected && before.Evidence?.SetupSha256 != expected && bench.Bus.FrameCount == 0,
                $"without={before.Verdict}; with={after.Verdict}; offline run did not advance live bus");
        });
        test("ALIVE-003", "Invalid counter change is atomic", () =>
        {
            var bus = new VirtualCanBus(DbcDatabase.Parse(dbc), []);
            bus.ConfigureAliveCounters(configs);
            foreach (var rejected in new AliveCounterConfig[][] {
                [new("Counter", 2)], [new("Alpha/Counter", 3)], [configs[0], configs[0]], [new("Unknown/Counter", 2)] })
            {
                try { bus.ConfigureAliveCounters(rejected); return (false, "Invalid config accepted"); }
                catch (InvalidDataException) { }
            }
            var wired = new VirtualCanBus(DbcDatabase.Parse(dbc), [new("Alpha/Counter", "Plant/EgoSpeed", MappingDirection.ModelToBus)]);
            try { wired.ConfigureAliveCounters(configs); return (false, "Competing model source accepted"); }
            catch (InvalidDataException) { }
            return (bus.ConfiguredAliveCounters()?.SequenceEqual(configs) == true, "Invalid key, width, duplicates and competing mappings rejected");
        });
    }
}
