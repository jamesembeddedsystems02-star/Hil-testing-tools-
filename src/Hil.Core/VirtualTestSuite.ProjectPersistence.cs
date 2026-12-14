namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddProjectPersistenceTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("MOT-WORLD-001", "Road-fixed props and pedestrian trajectory are independent of ego travel", () =>
        {
            var pedestrian = MotionCoordinates.CreateActor("Walker", "Pedestrian", -5.5, -62.36, 1.4, 0, 0, 8);
            var atStart = pedestrian.StateAt(0, 0);
            var atFour = pedestrian.StateAt(4, 40);
            double propScreenZ = MotionCoordinates.RoadToEgoZ(-30, 40) - MotionCoordinates.RoadToEgoZ(-42, 40);
            bool world = Math.Abs(propScreenZ - 12) < 1e-8 && Math.Abs(atFour.Distance + 40 - atStart.Distance) < 1e-8;
            bool walk = Math.Abs(atFour.Lateral - atStart.Lateral - 5.6) < 1e-8;
            var car = MotionCoordinates.CreateActor("Moving", "Car", 3.6, -24.4, 0, -8, 0, 0);
            bool carMotion = Math.Abs(car.StateAt(3, 18).Distance - 26) < 1e-8;
            return (world && walk && carMotion, $"road anchor={world}; walk={walk}; separate car velocity={carMotion}");
        });
        test("DBC-FLOW-001", "Replace DBC only carries unchanged mappings", () =>
        {
            const string dbc = """
                BO_ 42 Example: 2 Node
                 SG_ Speed : 0|8@1+ (1,0) [0|100] "km/h" ECU
                BA_ "GenMsgCycleTime" BO_ 42 20;
                """;
            var orig = Bus.DbcDatabase.Parse(dbc);
            var signal = orig.FindSignal("Example/Speed")!;
            bool Check(string text) => Bus.DbcCompatibility.CanCarryMapping(orig, signal, Bus.DbcDatabase.Parse(text));
            bool same = Check(dbc);
            bool changedScaling = !Check(dbc.Replace("(1,0)", "(0.5,0)", StringComparison.Ordinal));
            bool changedUnit = !Check(dbc.Replace("km/h", "m/s", StringComparison.Ordinal));
            bool changedId = !Check(dbc.Replace(" 42 ", " 43 ", StringComparison.Ordinal));
            return (same && changedScaling && changedUnit && changedId, $"same={same}; scaling={changedScaling}; unit={changedUnit}; ID={changedId}");
        });
        test("FLOW-001", "Saved native project drives DBC, scenario, recording and automation evidence", () =>
        {
            const string dbc = """
                VERSION ""
                BU_: Radar ACC
                BO_ 123 FrontObject: 1 Radar
                 SG_ Status : 0|1@1+ (1,0) [0|1] "" ACC
                BA_ "GenMsgCycleTime" BO_ 123 20;
                """;
            var scenario = new ScenarioDefinition
            {
                Name = "Custom bus workflow",
                Initial = new(Gap: 63),
                Faults = { new(ScenarioDefinition.RadarMessageLoss, 0.20, 0.50) }
            };
            var sequence = new TestSequence
            {
                Name = "Custom database verdict",
                Blocks =
                {
                    new() { Kind = BlockKind.Check, Variable = "Environment/Gap", Operator = "==", Value = 63 },
                    new() { Kind = BlockKind.Wait, Time = 0.40 },
                    new() { Kind = BlockKind.Check, Variable = Bench.RadarValidityInput, Operator = "==", Value = 0 },
                    new() { Kind = BlockKind.Wait, Time = 0.24 },
                    new() { Kind = BlockKind.Check, Variable = Bench.RadarValidityInput, Operator = "==", Value = 1 }
                }
            };
            var project = new HilProject
            {
                DbcText = dbc, ActiveScenario = scenario.Name, Scenarios = new() { scenario }, Sequences = new() { sequence },
                BusMappings = new()
                {
                    new("FrontObject/Status", "Sensor/Radar/ObjValid", Bus.MappingDirection.ModelToBus),
                    new("FrontObject/Status", Bench.RadarValidityInput, Bus.MappingDirection.BusToModel)
                }
            };
            var directory = Path.Combine(Path.GetTempPath(), $"gshil-flow-{Guid.NewGuid():N}");
            try
            {
                string path = Path.Combine(directory, "workflow.gshil");
                project.SaveAtomic(path);
                var reopened = HilProject.FromJson(File.ReadAllText(path));
                var bench = new Bench();
                reopened.ApplyTo(bench);
                bool built = reopened.Configuration.Build(bench.Variables).Success;
                var result = SequenceRunner.Run(reopened.Sequences.Single(), reopened.Scenarios,
                    bench.Model.Parameters, bench.Bus, initialScenario: bench.Scenario);
                bool report = SequenceRunner.HtmlReport(new[] { result }).Contains(sequence.Name, StringComparison.Ordinal);
                bool recording = result.Capture.SampleCount > 1
                    && result.Capture.ToMf4().AsSpan(0, 3).SequenceEqual("MDF"u8)
                    && result.Capture.ToCsv().StartsWith("time[s]", StringComparison.Ordinal);
                bool isolated = bench.Time == 0 && bench.Bus.FrameCount == 0;
                bench.Run(0.64);
                bool trace = bench.Bus.ExportAsc(DateTime.UnixEpoch).Contains("7B", StringComparison.Ordinal);
                return (built && result.Verdict == Verdict.Passed && report && recording && isolated && trace,
                    $"configuration={built}; sequence={result.Verdict}; recording={recording}; report={report}; bus trace={trace}; live state preserved={isolated}");
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        });
        test("PRJ-008", "Open, preserve, repair and reopen an ambiguous legacy bus project", () =>
        {
            const string dbc = """
                BO_ 120 Radar: 8 RadarEcu
                 SG_ CRC : 0|8@1+ (1,0) [0|255] "" ACC
                BO_ 121 Speed: 8 SpeedEcu
                 SG_ CRC : 0|8@1+ (1,0) [0|255] "" ACC
                 SG_ Valid : 8|8@1+ (1,0) [0|255] "" ACC
                """;
            var project = new HilProject
            {
                DbcText = dbc,
                RestbusEnabled = false,
                BusMappings = [
                    new("CRC", "Plant/EgoSpeed", Hil.Core.Bus.MappingDirection.ModelToBus),
                    new("Speed/Valid", "Environment/LeadSpeed", Hil.Core.Bus.MappingDirection.ModelToBus)]
            };
            var reopened = HilProject.FromJson(project.ToJson());
            var bench = new Bench();
            bool strictRejects = Throws<InvalidDataException>(() => reopened.ApplyTo(bench));
            reopened.ApplyTo(bench, allowLegacyBusRepair: true);
            bool pending = bench.Bus.Mappings.Count == 1 && bench.Bus.PendingMappings.Single().Index == 0
                && bench.Bus.PendingMappings.Single().Candidates.SequenceEqual(["Radar/CRC", "Speed/CRC"]);
            bool preservesOriginal = HilProject.FromJson(reopened.CaptureLiveState(bench).ToJson())
                .BusMappings.SequenceEqual(project.BusMappings);
            var sequence = new TestSequence { Name = "Must not pass" };
            var setup = SequenceRunner.Run(sequence, reopened.Scenarios, bench.Model.Parameters, bench.Bus, bench.Scenario);
            string CurrentSetup() => AutomationRunEvidence.SetupFingerprint(reopened.Scenarios,
                bench.Model.Parameters, bench.Bus, bench.Scenario);
            bool setupEvidenceMatches = setup.Evidence?.Matches(sequence, CurrentSetup()) == true;
            bool blocked = Throws<InvalidOperationException>(() => bench.Step()) && bench.Time == 0
                && setup.Verdict == Verdict.Error && setup.Blocks.Any(b => b.Evidence.Contains("repair", StringComparison.OrdinalIgnoreCase));
            bool cannotDrop = Throws<InvalidOperationException>(() =>
                bench.Bus.ApplyRepairedMappings(bench.Bus.Mappings, bench.Variables));
            var repaired = reopened.BusMappings.ToList();
            repaired[0] = repaired[0] with { Signal = "Radar/CRC" };
            bench.Bus.ApplyRepairedMappings(repaired, bench.Variables);
            bool repairedInvalidatesOldResult = setup.Evidence?.Matches(sequence, CurrentSetup()) == false;
            var next = HilProject.FromJson(reopened.CaptureLiveState(bench).ToJson());
            next.ApplyTo(bench);
            bool resolved = bench.Bus.PendingMappings.Count == 0 && bench.Bus.Mappings.SequenceEqual(repaired);
            bench.Step();
            return (strictRejects && pending && preservesOriginal && blocked && cannotDrop && resolved && bench.Time > 0
                && setupEvidenceMatches && repairedInvalidatesOldResult,
                $"pending={pending}; save preserves={preservesOriginal}; blocked={blocked}; no dropped mappings={cannotDrop}; reopens repaired={resolved}");
        });
        test("PRJ-009", "Repair-mode open still rejects invalid native mappings", () =>
        {
            var project = new HilProject();
            project.BusMappings = [new("DoesNotExist", "Plant/EgoSpeed", Hil.Core.Bus.MappingDirection.ModelToBus)];
            return (Throws<InvalidDataException>(() => project.ApplyTo(new Bench(), allowLegacyBusRepair: true)),
                "A missing DBC signal is not mistaken for an ambiguous legacy row.");
        });
        test("PRJ-005", "Only native project JSON opens as a HIL project", () =>
        {
            const string scenarioJson = """{"Name":"Scenario only","LeadProfile":[]}""";
            bool unrelated = Throws<InvalidDataException>(() => HilProject.FromJson(scenarioJson));
            bool tooLittle = Throws<InvalidDataException>(() => HilProject.FromJson("""{"Version":1}"""));
            bool wrongVersion = Throws<InvalidDataException>(() => HilProject.FromJson(new HilProject { Version = 2 }.ToJson()));
            var native = new HilProject { Name = "Native project" };
            bool roundTrip = HilProject.FromJson(native.ToJson()).Name == native.Name;
            return (unrelated && tooLittle && wrongVersion && roundTrip,
                "Scenario, incomplete, and unsupported files rejected; native JSON retained.");
        });
        test("PRJ-010", "Reject malformed project members before replacing the active bench", () =>
        {
            var bench = new Bench();
            bench.Run(0.2);
            string dbc = bench.Bus.Database.SourceText;
            string scenario = bench.Scenario.Name;
            double time = bench.Time;
            var project = new HilProject { DbcText = dbc + "\n" };
            project.Sequences = [null!];
            bool missingSequence = Throws<InvalidDataException>(() => HilProject.FromJson(project.ToJson()))
                && Throws<InvalidDataException>(() => project.ApplyTo(bench, allowLegacyBusRepair: true));
            project.Sequences = [new() { Blocks = [null!] }];
            bool missingBlock = Throws<InvalidDataException>(() => HilProject.FromJson(project.ToJson()));
            project.Sequences = [new() { Blocks = [new() { Kind = BlockKind.If }] }];
            bool draftSurvives = HilProject.FromJson(project.ToJson()).Sequences.Single().Blocks.Single().Kind == BlockKind.If;
            project.Layout = [null!];
            bool missingInstrument = Throws<InvalidDataException>(() => HilProject.FromJson(project.ToJson()));
            project.Layout = HilProject.DefaultLayout();
            project.Scenarios = [new() { Traffic = null! }];
            bool invalidScenario = Throws<ArgumentException>(() => project.ApplyTo(bench));
            bool unchanged = bench.Bus.Database.SourceText == dbc && bench.Time == time && bench.Scenario.Name == scenario;
            return (missingSequence && missingBlock && missingInstrument && draftSurvives && invalidScenario && unchanged,
                $"missing sequence={missingSequence}; missing block={missingBlock}; missing instrument={missingInstrument}; draft={draftSurvives}; bench unchanged={unchanged}");
        });
        test("PRJ-006", "Snapshot detects live bus edits without mutating project", () =>
        {
            var project = new HilProject();
            var bench = new Bench();
            project.ApplyTo(bench);
            var baseline = project.CaptureLiveState(bench).ToJson();
            bench.Bus.Enabled = false;
            var changed = project.CaptureLiveState(bench);
            bench.Bus.Enabled = true;
            var restored = project.CaptureLiveState(bench).ToJson();
            return (!changed.RestbusEnabled && project.RestbusEnabled && baseline != changed.ToJson()
                && baseline == restored, "Live edit changes snapshot; restoring edit clears difference.");
        });
        test("PRJ-003", "Project save creates, replaces and reopens a project", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), $"gshil-test-{Guid.NewGuid():N}");
            try
            {
                var path = Path.Combine(directory, "project.gshil");
                var project = new HilProject { Name = "Initial project" };
                project.SaveAtomic(path);
                var initial = HilProject.FromJson(File.ReadAllText(path));

                project.Name = "Updated project";
                project.RestbusEnabled = false;
                project.SaveAtomic(path);
                var reopened = HilProject.FromJson(File.ReadAllText(path));
                var untouched = reopened.DbcText == initial.DbcText && reopened.Sequences.Count == initial.Sequences.Count;

                bool noTemporaryFiles = !Directory.EnumerateFiles(directory, "*.tmp").Any();
                bool passed = initial.Name == "Initial project" && reopened.Name == "Updated project"
                    && !reopened.RestbusEnabled && untouched && noTemporaryFiles;
                return (passed, "First write and replacement reopen, with no temporary file remaining.");
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        });
        test("PRJ-004", "Failed project publish cleans up its temporary file", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), $"gshil-test-{Guid.NewGuid():N}");
            try
            {
                var blockedPath = Path.Combine(directory, "project.gshil");
                Directory.CreateDirectory(blockedPath);
                var sentinel = Path.Combine(blockedPath, "unchanged");
                File.WriteAllText(sentinel, "preserve me");
                bool rejected = false;
                try { new HilProject().SaveAtomic(blockedPath); }
                catch (IOException) { rejected = true; }
                catch (UnauthorizedAccessException) { rejected = true; }

                bool noTemporaryFiles = !Directory.EnumerateFiles(directory, "*.tmp").Any();
                bool preserved = File.ReadAllText(sentinel) == "preserve me";
                return (rejected && preserved && noTemporaryFiles, "Blocked publish preserves destination and removes its temporary file.");
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        });
    }
}
