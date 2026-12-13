using System.Globalization;
using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddAutomationReviewTests(Action<string, string, Func<(bool, string)>> Test)
    {
        Test("AUT-005", "Offline automation uses active bus configuration without mutating it", () =>
        {
            var live = new Bench();
            var dbc = DbcDatabase.Parse("""
                BO_ 777 CustomCruise: 8 TestNode
                 SG_ DesiredSpeed : 0|8@1+ (1,0) [0|216] "" Controller
                BA_ "GenMsgCycleTime" BO_ 777 20;
                """);
            live.Bus.Load(dbc, new[] { new SignalMapping("DesiredSpeed", "ACC/SetSpeed", MappingDirection.BusToModel, 40) });
            live.Bus.Overrides["DesiredSpeed"] = 65;
            live.Step();
            var time = live.Time;
            var frameCount = live.Bus.FrameCount;

            SequenceResult Run(double expected) => SequenceRunner.Run(new TestSequence { Name = "Project bus", Blocks =
            {
                new() { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" },
                new() { Kind = BlockKind.Wait, Time = 0.12 },
                new() { Kind = BlockKind.Check, Variable = "ACC/SetSpeed", Operator = "==", Value = expected, Tolerance = 0.1 },
            } }, projectBus: live.Bus);

            var mapped = Run(65);
            bool unchanged = live.Time == time && live.Bus.FrameCount == frameCount && live.Bus.Overrides["DesiredSpeed"] == 65;
            live.Bus.DisabledMessages.Add("CustomCruise");
            var suppressed = Run(40);
            live.Bus.Enabled = false;
            var off = Run(80);
            return (mapped.Verdict == Verdict.Passed && suppressed.Verdict == Verdict.Passed &&
                off.Verdict == Verdict.Passed && unchanged,
                $"mapped={mapped.Verdict}; suppressed={suppressed.Verdict}; offline={off.Verdict}; live unchanged={unchanged}");
        });
        Test("AUT-008", "Without an explicit load block, offline automation starts from the active scenario", () =>
        {
            var live = new Bench();
            var scenario = new ScenarioDefinition { Name = "User scenario", Initial = new VirtualBenchConfig(Gap: 17) };
            live.LoadScenario(scenario);
            live.Run(0.2);
            var liveClock = live.Time;
            var blocks = new[] { new TestBlock { Kind = BlockKind.Check, Variable = "Environment/Gap", Value = 17 } };
            var sequence = new TestSequence { Name = "Current scenario", Blocks = blocks.ToList() };
            var active = SequenceRunner.Run(sequence, initialScenario: live.Scenario);
            var defaultRun = SequenceRunner.Run(sequence);
            var loadOverride = SequenceRunner.Run(new TestSequence { Blocks =
            {
                new() { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" },
                new() { Kind = BlockKind.Check, Variable = "Environment/Gap", Value = 40 },
            } }, initialScenario: live.Scenario);
            return (active.Verdict == Verdict.Passed && defaultRun.Verdict == Verdict.Failed &&
                loadOverride.Verdict == Verdict.Passed && active.VirtualDuration == 0 && live.Time == liveClock,
                $"active={active.Verdict}; default={defaultRun.Verdict}; override={loadOverride.Verdict}; live time={F(live.Time)}");
        });
        Test("AUT-009", "Invalid project bus mapping reports a setup error before any checks run", () =>
        {
            var live = new Bench();
            live.Bus.Mappings.Add(new SignalMapping("RDR_ObjValid", "ACC/RadarValidIn", MappingDirection.BusToModel, 5));
            var run = SequenceRunner.Run(new TestSequence { Name = "Invalid mapping", Blocks =
            {
                new() { Kind = BlockKind.Check, Variable = "Simulation/Collision", Value = 0 },
                new() { Kind = BlockKind.Wait, Time = 0.1 },
            } }, projectBus: live.Bus);
            var report = SequenceRunner.HtmlReport(new[] { run });
            return (run.Verdict == Verdict.Error && run.Blocks.Count == 1 &&
                run.Blocks[0].Block == "Platform setup" && run.Blocks[0].Evidence.Contains("ACC/RadarValidIn", StringComparison.Ordinal)
                && run.VirtualDuration == 0 && run.Capture.SampleCount == 0 && report.Contains("Bus mapping:", StringComparison.Ordinal),
                $"verdict={run.Verdict}; evidence={run.Blocks[0].Evidence}");
        });
        Test("SIM-REVIEW-012", "Zero initial lead gap is already contact, including without closing speed", () =>
        {
            var model = new Simulation();
            model.Reset(new VirtualBenchConfig(20, 0, 0, 20));
            bool movingContact = model.Current.Collision && model.Current.Mode == Simulation.ModeCollision &&
                model.Current.Time == 0 && model.ImpactSpeed == 20 && model.CollisionWith == "Lead vehicle";
            bool staysContact = model.Step().Collision && model.Current.Gap == 0;
            model.Reset(new VirtualBenchConfig(0, 0, 0, 0));
            bool stationaryContact = model.Current.Collision && model.ImpactSpeed == 0;
            model.Reset();
            return (movingContact && staysContact && stationaryContact && !model.Current.Collision && model.CollisionWith == "",
                $"moving={movingContact}; latched={staysContact}; stationary={stationaryContact}; reset={model.Current.Collision}");
        });
        Test("AUT-006", "Fixed-raster durations reject fractional steps; zero ramp is immediate", () =>
        {
            var bad = SequenceRunner.Run(new TestSequence { Blocks = { new() { Kind = BlockKind.Wait, Time = 0.005 } } });
            var sequence = new TestSequence { Blocks =
            {
                new() { Kind = BlockKind.Ramp, Variable = "ACC/SetSpeed", Value = 61, Time = 0 },
                new() { Kind = BlockKind.Check, Variable = "Simulation/Time", Value = 0 },
                new() { Kind = BlockKind.Check, Variable = "ACC/SetSpeed", Value = 61 },
                new() { Kind = BlockKind.Wait, Time = 0.02 },
            } };
            var good = SequenceRunner.Run(sequence);
            return (bad.Verdict == Verdict.Error && bad.VirtualDuration == 0 && good.Verdict == Verdict.Passed &&
                good.VirtualDuration == 0.02, $"fractional wait={bad.Verdict}; ramp={good.Verdict}; total={F(good.VirtualDuration)} s");
        });
        Test("AUT-007", "Embedded HTML evidence uses invariant decimal notation", () =>
        {
            var oldCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                var seq = new TestSequence { Blocks =
                {
                    new() { Kind = BlockKind.WaitUntil, Variable = "Simulation/Time", Operator = ">=", Value = 0.12, Time = 0.2 },
                    new() { Kind = BlockKind.CheckWhile, Variable = "Simulation/Time", Operator = ">", Value = 0, Time = 0.12 },
                } };
                var result = SequenceRunner.Run(seq);
                var html = SequenceRunner.HtmlReport(new[] { result });
                bool time = html.Contains("Reached at t = 0.12 s", StringComparison.Ordinal)
                    && html.Contains("Held for 0.12 s", StringComparison.Ordinal);
                return (result.Verdict == Verdict.Passed && time && html.Contains("<svg", StringComparison.Ordinal),
                    $"verdict={result.Verdict}; invariant timestamps={time}");
            }
            finally { CultureInfo.CurrentCulture = oldCulture; }
        });
    }
}
