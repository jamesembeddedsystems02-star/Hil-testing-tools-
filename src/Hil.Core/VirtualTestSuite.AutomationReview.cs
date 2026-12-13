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
