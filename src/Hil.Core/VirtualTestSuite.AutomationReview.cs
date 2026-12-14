using System.Globalization;
using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddAutomationReviewTests(Action<string, string, Func<(bool, string)>> Test)
    {
        Test("AUT-LOAD-NAME", "Automation loads the exact selected scenario, never an ambiguous case-folded match", () =>
        {
            ScenarioDefinition[] library =
            [
                new() { Name = "Custom Follow", Initial = new(Gap: 55) },
                new() { Name = "custom follow", Initial = new(Gap: 19) },
            ];
            SequenceResult Run(string name, double gap, ScenarioDefinition[] scenarios) =>
                SequenceRunner.Run(new TestSequence { Blocks =
                {
                    new() { Kind = BlockKind.LoadScenario, Text = name },
                    new() { Kind = BlockKind.Check, Variable = "Environment/Gap", Value = gap },
                } }, scenarios);
            var exact = Run("custom follow", 19, library);
            var ambiguous = Run("CUSTOM FOLLOW", 19, library);
            var legacy = Run("CUSTOM FOLLOW", 55, [library[0]]);
            return (exact.Verdict == Verdict.Passed && exact.Phases.Last().Scenario == "custom follow"
                && ambiguous.Verdict == Verdict.Error && ambiguous.Blocks.Count == 1
                && ambiguous.Blocks[0].Evidence.Contains("Ambiguous", StringComparison.Ordinal)
                && legacy.Verdict == Verdict.Passed,
                $"exact={exact.Verdict}; ambiguous={ambiguous.Verdict}; unique legacy case-fold={legacy.Verdict}");
        });
        Test("AUT-019", "Offline Automation samples step, linear and sine waveforms at the 20 ms raster", () =>
        {
            (string Text, double[] Samples, double End)[] cases =
            [
                ("step: 0=40; 0.04=60; 0.08=50", [40, 40, 60, 60], 50),
                ("linear: 0=40; 0.08=80", [40, 50, 60, 70], 80),
                ("sine: 50; 10; 0.08", [50, 60, 50, 40], 50)
            ];
            var aliases = new Dictionary<string, string> { ["Demand"] = "ACC/SetSpeed" };
            var observations = new List<string>();
            foreach (var c in cases)
            {
                var recipe = new TestSequence
                {
                    Name = "Waveform raster",
                    TriggeredCapture = new(["$Demand"], new("Plant/EgoSpeed", ">=", 0) { Mode = RecorderTriggerMode.Level }),
                    Blocks =
                    {
                        new() { Kind = BlockKind.Waveform, Variable = "$Demand", Text = c.Text, Time = 0.08 },
                        new() { Kind = BlockKind.Check, Variable = "$Demand", Value = c.End }
                    }
                };
                var r = SequenceRunner.Run(SequenceRunner.FromJson(SequenceRunner.ToJson([recipe])).Single(), variableAliases: aliases);
                var samples = r.TriggeredCaptures.Single().Data!.Values[0].Skip(1).ToArray();
                observations.Add(string.Join("/", samples.Select(v => v.ToString("G6", CultureInfo.InvariantCulture))));
                if (r.Verdict != Verdict.Passed || Math.Abs(r.VirtualDuration - 0.08) > 1e-9
                    || samples.Length != c.Samples.Length || samples.Zip(c.Samples).Any(p => Math.Abs(p.First - p.Second) > 1e-9)
                    || !SequenceRunner.HtmlReport([r]).Contains("endpoint"))
                    return (false, r.Summary + " " + string.Join("; ", observations));
            }
            return (true, string.Join("; ", observations));
        });

        Test("AUT-020", "Malformed waveform and invalid target fail before any block executes", () =>
        {
            var cases = new[] { ("step: 0=40; .03=60; .08=50", "ACC/SetSpeed"),
                ("linear: 0=40; 0=70; .08=80", "ACC/SetSpeed"), ("sine: 210; 10; .08", "ACC/SetSpeed"),
                ("sine: 40; 10; .04", "ACC/SetSpeed"), ("step: 0=40; .06=60", "ACC/SetSpeed"),
                ("linear: 0=40; .08=50", "Plant/EgoSpeed") };
            var results = cases.Select(c => SequenceRunner.Run(new TestSequence { Blocks =
            {
                new() { Kind = BlockKind.Wait, Time = 1 },
                new() { Kind = BlockKind.Waveform, Text = c.Item1, Variable = c.Item2, Time = 0.08 }
            }})).ToArray();
            return (results.All(r => r.Verdict == Verdict.Error && r.VirtualDuration == 0 && r.Blocks.Single().Index == 1),
                string.Join("; ", results.Select(r => r.Blocks.Last().Evidence)));
        });

        Test("AUT-017", "Triggered capture preserves default phase evidence and supports aliases", () =>
        {
            var alias = new Dictionary<string, string> { ["Demand"] = "ACC/SetSpeed" };
            var recipe = new TestSequence { Name = "Trigger record", Blocks =
            {
                new() { Kind = BlockKind.Write, Variable = "$Demand", Value = 50 },
                new() { Kind = BlockKind.Wait, Time = 0.04 },
                new() { Kind = BlockKind.Write, Variable = "$Demand", Value = 75 },
                new() { Kind = BlockKind.Wait, Time = 0.04 },
                new() { Kind = BlockKind.Write, Variable = "$Demand", Value = 50 },
                new() { Kind = BlockKind.Wait, Time = 0.04 },
                new() { Kind = BlockKind.Check, Variable = "$Demand", Value = 50 }
            }};
            var baseline = SequenceRunner.Run(recipe, variableAliases: alias);
            recipe.TriggeredCapture = new(new[] { "$Demand" }, new("$Demand", ">", 65),
                new RecorderTrigger("$Demand", ">", 65) { Mode = RecorderTriggerMode.Falling }, PreTrigger: 0.02);
            var reopened = SequenceRunner.FromJson(SequenceRunner.ToJson(new[] { recipe })).Single();
            var r = SequenceRunner.Run(reopened, variableAliases: alias);
            var t = r.TriggeredCaptures.Single();
            var report = SequenceRunner.HtmlReport(new[] { r });
            bool ok = baseline.Verdict == Verdict.Passed && r.Verdict == Verdict.Passed
                && baseline.Capture.Time.SequenceEqual(r.Capture.Time)
                && baseline.Capture.Values.Zip(r.Capture.Values).All(x => x.First.SequenceEqual(x.Second))
                && t.Data is { SampleCount: 4 } && t.Data.Channels.Single().Path == "ACC/SetSpeed"
                && Math.Abs(t.StartTime.GetValueOrDefault(-1) - 0.06) < 1e-9
                && Math.Abs(t.StopTime.GetValueOrDefault(-1) - 0.10) < 1e-9
                && report.Contains("Stop condition observed") && report.Contains("Triggered capture (separate from default evidence)")
                && baseline.Evidence!.SequenceSha256 != r.Evidence!.SequenceSha256;
            return (ok, $"{r.Verdict}; {t.Status}; start {t.StartTime:F2}, stop {t.StopTime:F2}, samples {t.Data?.SampleCount}");
        });

        Test("AUT-018", "Triggered capture never publishes untriggered pre-buffer and rejects bad paths", () =>
        {
            var recipe = new TestSequence { Blocks = { new() { Kind = BlockKind.Wait, Time = 0.1 } } };
            recipe.TriggeredCapture = new(new[] { "ACC/SetSpeed" }, new("ACC/SetSpeed", ">", 500), PreTrigger: 0.1);
            var notObserved = SequenceRunner.Run(recipe).TriggeredCaptures.Single();
            recipe.TriggeredCapture = recipe.TriggeredCapture with { Channels = new[] { "$Missing" } };
            var bad = SequenceRunner.Run(recipe);
            return (notObserved.Data is null && notObserved.StartTime is null && bad.Verdict == Verdict.Error
                && bad.Blocks.Single().Evidence.Contains("$Missing"), $"{notObserved.Status}; {bad.Verdict}: {bad.Blocks.Single().Evidence}");
        });

        Test("AUT-015", "Project aliases remap an unchanged native recipe and preserve run identity", () =>
        {
            var project = new HilProject { AutomationAliases = new() { ["VehicleSpeed"] = "Plant/EgoSpeed", ["DriverSpeed"] = "ACC/SetSpeed" } };
            var bench = new Bench();
            project.ApplyTo(bench);
            var recipe = new TestSequence { Name = "Alias reuse", Blocks =
            {
                new() { Kind = BlockKind.Ramp, Variable = "$DriverSpeed", Value = 60, Time = 0 },
                new() { Kind = BlockKind.If, Variable = "$DriverSpeed", Value = 60 },
                new() { Kind = BlockKind.Log, Variable = "$VehicleSpeed" },
                new() { Kind = BlockKind.Check, Variable = "$VehicleSpeed", Operator = ">", Value = 40 },
                new() { Kind = BlockKind.EndIf },
            } };
            SequenceResult Run(HilProject p) => SequenceRunner.Run(recipe, variableAliases: p.AutomationAliases);
            var first = Run(project);
            var saved = HilProject.FromJson(project.ToJson());
            var savedRun = Run(saved);
            saved.AutomationAliases["VehicleSpeed"] = "Environment/LeadSpeed";
            var remapped = Run(saved);
            var html = SequenceRunner.HtmlReport(new[] { first, remapped });
            bool reuse = first.Verdict == Verdict.Passed && savedRun.Verdict == Verdict.Passed &&
                remapped.Verdict == Verdict.Passed && first.Blocks[2].Evidence != remapped.Blocks[2].Evidence &&
                first.Evidence!.SequenceSha256 == remapped.Evidence!.SequenceSha256 &&
                first.Evidence.SetupSha256 == savedRun.Evidence!.SetupSha256 &&
                first.Evidence.SetupSha256 != remapped.Evidence.SetupSha256 &&
                html.Contains("Plant/EgoSpeed") && html.Contains("Environment/LeadSpeed");
            return (reuse, $"original={first.Blocks[2].Evidence}; remapped={remapped.Blocks[2].Evidence}; reused and recorded={reuse}");
        });
        Test("AUT-016", "Invalid and unmapped Automation aliases cannot execute", () =>
        {
            var read = new TestSequence { Blocks = { new() { Kind = BlockKind.Check, Variable = "$VehicleSpeed", Operator = ">", Value = 1 } } };
            var missing = SequenceRunner.Run(read);
            var bad = SequenceRunner.Run(read, variableAliases: new Dictionary<string, string> { ["VehicleSpeed"] = "$Other" });
            var wrongPath = SequenceRunner.Run(read, variableAliases: new Dictionary<string, string> { ["VehicleSpeed"] = "Plant/DoesNotExist" });
            var writeReadOnly = SequenceRunner.Run(new TestSequence { Blocks = { new() { Kind = BlockKind.Write, Variable = "$VehicleSpeed", Value = 60 } } },
                variableAliases: new Dictionary<string, string> { ["VehicleSpeed"] = "Plant/EgoSpeed" });
            bool blocked = new[] { missing, bad, wrongPath, writeReadOnly }.All(r => r.Verdict == Verdict.Error && r.VirtualDuration == 0);
            return (blocked, $"{missing.Blocks[0].Evidence} / {bad.Blocks[0].Evidence} / {writeReadOnly.Blocks[0].Evidence}");
        });
        Test("AUT-010", "Each scenario phase preserves separately timed evidence", () =>
        {
            var scenarios = new List<ScenarioDefinition>
            {
                new() { Name = "A <first>", Initial = new VirtualBenchConfig(Gap: 18) },
                new() { Name = "B", Initial = new VirtualBenchConfig(Gap: 42) },
            };
            var sequence = new TestSequence { Name = "Reset across phases", Blocks =
            {
                new() { Kind = BlockKind.Wait, Time = 0.2 },
                new() { Kind = BlockKind.LoadScenario, Text = "B" },
                new() { Kind = BlockKind.Check, Variable = "Environment/Gap", Value = 42 },
                new() { Kind = BlockKind.Wait, Time = 0.3 },
            } };
            var r = SequenceRunner.Run(sequence, scenarios, initialScenario: scenarios[0]);
            var html = SequenceRunner.HtmlReport(new[] { r });
            bool ok = r.Verdict == Verdict.Passed && r.Phases.Count == 2 &&
                r.Phases[0].Capture.SampleCount == 3 && r.Phases[1].Capture.SampleCount == 4 &&
                Math.Abs(r.Phases[1].StartInRun - 0.2) < 1e-9 && Math.Abs(r.VirtualDuration - 0.5) < 1e-9 &&
                r.Blocks.Select(b => b.Phase).SequenceEqual(new[] { 1, 2, 2, 2 }) &&
                html.Contains("Phase 1: A &lt;first&gt;") && html.Contains("Phase 2: B") &&
                r.Evidence is { } evidence && html.Contains(evidence.RunId.ToString());
            return (ok, $"phase count={r.Phases.Count}; total={F(r.VirtualDuration)}; verdict={r.Verdict}");
        });
        Test("AUT-011", "Run provenance detects applied edits, bus changes and scenario edits but ignores live time", () =>
        {
            var bench = new Bench();
            var scenarios = ScenarioLibrary.BuiltIn().ToList();
            var sequence = new TestSequence { Blocks = { new() { Kind = BlockKind.Check, Variable = "Simulation/Time" } } };
            var r = SequenceRunner.Run(sequence, scenarios, bench.Model.Parameters, bench.Bus, bench.Scenario);
            var evidence = r.Evidence!;
            string Setup() => AutomationRunEvidence.SetupFingerprint(scenarios, bench.Model.Parameters, bench.Bus, bench.Scenario);
            bool before = evidence.Matches(sequence, Setup());
            bench.Step();
            bool timeOnly = evidence.Matches(sequence, Setup());
            sequence.Blocks[0].Value = 2;
            bool recipe = !evidence.Matches(sequence, Setup());
            sequence.Blocks[0].Value = 0;
            bench.Bus.Overrides["RDR_ObjValid"] = 0;
            bool baselineStable = evidence.Matches(sequence, Setup());
            bench.Bus.Overrides.Clear();
            bench.Bus.Enabled = false;
            bool bus = !evidence.Matches(sequence, Setup());
            bench.Bus.Enabled = true;
            scenarios[0].Description += " changed";
            bool scenario = !evidence.Matches(sequence, Setup());
            return (before && timeOnly && recipe && baselineStable && bus && scenario,
                $"initial={before}; live step={timeOnly}; recipe drift={recipe}; ignores transient override={baselineStable}; bus setup drift={bus}; scenario drift={scenario}");
        });
        Test("AUT-012", "Invalid loop values and comparison tolerances fail preflight and import", () =>
        {
            bool Invalid(TestSequence sequence)
            {
                var r = SequenceRunner.Run(sequence);
                if (r.Verdict != Verdict.Error || r.VirtualDuration != 0 || r.Blocks.Count != 1) return false;
                try { SequenceRunner.FromJson(SequenceRunner.ToJson(new[] { sequence })); }
                catch (InvalidDataException) { return true; }
                return false;
            }
            bool fractional = Invalid(new TestSequence { Blocks = {
                new() { Kind = BlockKind.Wait, Time = 1 }, new() { Kind = BlockKind.Loop, Value = 2.5 }, new() { Kind = BlockKind.EndLoop },
            } });
            bool negative = Invalid(new TestSequence { Blocks = {
                new() { Kind = BlockKind.Check, Variable = "Simulation/Time", Tolerance = -0.01 },
            } });
            return (fractional && negative, $"fractional loop rejected={fractional}; negative tolerance rejected={negative}");
        });
        Test("AUT-013", "Scenario reloads cannot bypass the total virtual time or phase limits", () =>
        {
            var s = new TestSequence { Blocks =
            {
                new() { Kind = BlockKind.Wait, Time = 0.02 },
                new() { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" },
                new() { Kind = BlockKind.Wait, Time = SequenceRunner.MaxVirtualSeconds },
            } };
            var run = SequenceRunner.Run(s);
            var loop = new TestSequence { Blocks =
            {
                new() { Kind = BlockKind.Loop, Value = SequenceRunner.MaxPhases },
                new() { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" },
                new() { Kind = BlockKind.EndLoop },
            } };
            var repeated = SequenceRunner.Run(loop);
            return (run.Verdict == Verdict.Error && run.VirtualDuration == 0.02 && run.Blocks[^1].Evidence.Contains("cumulative") &&
                repeated.Verdict == Verdict.Error && repeated.Phases.Count == SequenceRunner.MaxPhases &&
                repeated.Blocks[^1].Evidence.Contains("phase limit"),
                $"virtual bound={run.Blocks[^1].Evidence}; phase bound={repeated.Phases.Count}");
        });
        Test("AUT-014", "Bus manipulations are isolated by default, explicitly included, and accurately reported", () =>
        {
            var live = new Bench();
            const string signal = "RDR_Object/RDR_ObjValid";
            const string suppressed = "ACC_Status";
            var recipe = SequenceRunner.BuiltIn().Single(s => s.Name == "TC_ACC_Following");
            var before = SequenceRunner.Run(recipe, projectBus: live.Bus);
            live.Bus.Overrides[signal] = 0;
            live.Bus.DisabledMessages.Add(suppressed);
            var baseline = SequenceRunner.Run(recipe, projectBus: live.Bus);
            var manipulated = SequenceRunner.Run(recipe, projectBus: live.Bus, includeLiveBusManipulations: true);

            string Setup(bool optedIn) => AutomationRunEvidence.SetupFingerprint(ScenarioLibrary.BuiltIn(),
                live.Model.Parameters, live.Bus, live.Scenario, optedIn);
            bool fingerprint = before.Evidence!.SetupSha256 == baseline.Evidence!.SetupSha256 &&
                manipulated.Evidence!.Matches(recipe, Setup(true)) && !manipulated.Evidence.Matches(recipe, Setup(false));

            live.Bus.Overrides[signal] = 1;
            bool staleManipulated = !manipulated.Evidence!.Matches(recipe, Setup(true));
            var report = SequenceRunner.HtmlReport(new[] { baseline, manipulated });
            bool reported = report.Contains("ignored (baseline)", StringComparison.Ordinal) &&
                report.Contains("included by opt-in", StringComparison.Ordinal) &&
                report.Contains(signal + "=0", StringComparison.Ordinal) &&
                report.Contains("disabled messages at start: " + suppressed, StringComparison.Ordinal) &&
                !report.Contains(signal + "=1", StringComparison.Ordinal);

            live.Bus.Enabled = false;
            var restbusOff = SequenceRunner.Run(recipe, projectBus: live.Bus, includeLiveBusManipulations: true);
            bool off = restbusOff.Evidence is { BusManipulation.Applied: false } &&
                restbusOff.Evidence.BusManipulation.Describe().Contains("ignored (restbus off)", StringComparison.Ordinal);
            return (before.Verdict == Verdict.Passed && baseline.Verdict == Verdict.Passed &&
                manipulated.Verdict == Verdict.Failed && fingerprint && staleManipulated && reported && off &&
                live.Bus.Overrides[signal] == 1 && live.Bus.DisabledMessages.Contains(suppressed),
                $"baseline={baseline.Verdict}; opt-in={manipulated.Verdict}; fingerprint={fingerprint}; after edit stale={staleManipulated}; disclosure={reported}; restbus off={off}");
        });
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
            } }, projectBus: live.Bus, includeLiveBusManipulations: true);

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
