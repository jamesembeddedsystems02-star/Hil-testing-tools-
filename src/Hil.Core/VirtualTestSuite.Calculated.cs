namespace Hil.Core;

// #79: ControlDesk Advanced — calculated variables and Table Editor (CURVE / MAP calibration).
public static partial class VirtualTestSuite
{
    static void AddCalculatedVariableTests(Action<string, string, Func<(bool, string)>> Test)
    {
        static CalculatedVariableDefinition RelSpeed() =>
            new("RelSpeed", "[Plant/EgoSpeed] - [Environment/LeadSpeed]", "km/h", -216, 216, "Ego minus lead speed");

        Test("TC-VAR-05", "Calculated variable: plot/record/trigger/Automation and project reopen", () =>
        {
            var project = new HilProject { CalculatedVariables = [RelSpeed(),
                new("RelSpeedAbs", "abs([Calculated/RelSpeed])", "km/h", 0, 216)] };
            var bench = new Bench();
            HilProject.FromJson(project.ToJson()).ApplyTo(bench);
            bench.Run(2);
            double expected = bench.Variables.Read("Plant/EgoSpeed") - bench.Variables.Read("Environment/LeadSpeed");
            bool value = Math.Abs(bench.Variables.Read("Calculated/RelSpeed") - expected) < 1e-12 &&
                bench.Variables.Read("Calculated/RelSpeedAbs") == Math.Abs(expected) &&
                bench.Variables["Calculated/RelSpeed"].Kind == VariableKind.Measurement && !bench.Variables["Calculated/RelSpeed"].Writable;

            // Recorder with a trigger on the calculated variable, exported to MF4.
            bench.Recorder.Channels.Clear();
            bench.Recorder.Channels.AddRange(["Calculated/RelSpeed", "Plant/EgoSpeed"]);
            bench.Recorder.Trigger = new("Calculated/RelSpeed", "<", -10) { Mode = RecorderTriggerMode.Rising };
            bench.Recorder.StopAfter = 0.5;
            bench.Recorder.Start();
            bench.Run(0.2);
            bench.Variables.Write("Environment/LeadSpeed", bench.Variables.Read("Plant/EgoSpeed") + 30);
            bench.Run(1);
            var data = bench.Recorder.Last;
            bool recorded = data is not null && bench.Recorder.TriggerTime is not null && data.Channels[0].Path == "Calculated/RelSpeed" &&
                data.Values[0][^1] < -10 && data.ToMf4().Length > 0;

            // Automation offline uses the experiment's calculated variables.
            var sequence = new TestSequence { Name = "calc", Blocks = {
                new TestBlock { Kind = BlockKind.Wait, Time = 0.2 },
                new TestBlock { Kind = BlockKind.Check, Variable = "Calculated/RelSpeedAbs", Operator = ">=", Value = 0 } } };
            var run = SequenceRunner.Run(sequence, calculatedVariables: project.CalculatedVariables);
            var without = SequenceRunner.Run(sequence);

            // Save / reopen keeps the definitions in order.
            var reopened = HilProject.FromJson(project.CaptureLiveState(bench).ToJson());
            bool persisted = reopened.CalculatedVariables.Select(d => d.Name).SequenceEqual(["RelSpeed", "RelSpeedAbs"]);
            return (value && recorded && run.Verdict == Verdict.Passed && without.Verdict == Verdict.Error && persisted,
                $"RelSpeed={bench.Variables.Read("Calculated/RelSpeed"):F2} km/h; trigger={bench.Recorder.TriggerTime:F2} s; samples={data?.SampleCount}; " +
                $"automation={run.Verdict}, without definitions={without.Verdict}; reopened={persisted}");
        });

        Test("VAR-CALC-001", "Expression language: precedence, functions, comparisons and guards", () =>
        {
            var bench = new Bench();
            double E(string expression)
            {
                bench.ApplyCalculatedVariables([new("X", expression)]);
                return bench.Variables.Read("Calculated/X");
            }
            bool ok = E("2 + 3 * 4 ^ 2") == 50 && E("(2 + 3) * 4") == 20 && E("-2 ^ 2") == -4 && E("2 ^ -1") == 0.5 && E("2 ^ 3 ^ 2") == 512 &&
                E("7 % 4") == 3 && E("1 < 2 && 3 >= 3") == 1 && E("1 == 2 || !(1 != 1)") == 1 && E("!0") == 1 &&
                E("min(4, 2, 9) + max(1, 5)") == 7 && E("clamp(12, 0, 10)") == 10 && E("if(0, 1, 2)") == 2 &&
                E("abs(-3) + sqrt(16) + sign(-5) + round(2.5) + floor(2.7) + ceil(2.1)") == 3 + 4 - 1 + 3 + 2 + 3 &&
                E("1 / 0") == 0 && Math.Abs(E("pi") - Math.PI) < 1e-15 && E("1.5e2") == 150 &&
                E("[Simulation/Time] * 0 + [ACC/SetSpeed]") == bench.Variables.Read("ACC/SetSpeed");
            static bool Rejects(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }
            bool rejects = Rejects(() => bench.ApplyCalculatedVariables([new("X", "1 +")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("X", "[Nope/Missing] + 1")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("X", "foo(1)")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("X", "min(1)")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("A", "[Calculated/B]"), new("B", "1")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("A", "[Calculated/A] + 1")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("A", "1"), new("a", "2")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("Bad name", "1")])) &&
                Rejects(() => bench.ApplyCalculatedVariables([new("X", "1", Min: 5, Max: 5)]));
            // A rejected set leaves the previous definitions untouched.
            bench.ApplyCalculatedVariables([new("Keep", "42")]);
            Rejects(() => bench.ApplyCalculatedVariables([new("Keep", "[Missing/Var]")]));
            bool atomic = bench.Variables.Read("Calculated/Keep") == 42 && !bench.Variables.Contains("Calculated/X");
            bench.ApplyCalculatedVariables([]);
            bool removed = !bench.Variables.All.Any(v => v.Path.StartsWith("Calculated/"));
            return (ok && rejects && atomic && removed, $"evaluation={ok}; rejections={rejects}; atomic={atomic}; removed={removed}");
        });

        Test("VAR-CALC-003", "Nested undefined sign does not throw and retains the documented fallback", () =>
        {
            var bench = new Bench();
            bench.ApplyCalculatedVariables([new("UndefinedSign", "sign(sqrt(-1))"),
                new("GuardedSign", "if(0, sign(sqrt(-1)), 42)"), new("ValidSign", "sign(-5)")]);
            bool fallback = bench.Variables.Read("Calculated/UndefinedSign") == 0;
            bool lazy = bench.Variables.Read("Calculated/GuardedSign") == 42;
            bool normal = bench.Variables.Read("Calculated/ValidSign") == -1;
            return (fallback && lazy && normal, $"fallback={fallback}; lazy guard={lazy}; valid sign={normal}");
        });

        Test("VAR-CALC-004", "Invalid calculated evidence cannot pass checks or fire triggers; recorded validity and definitions are retained", () =>
        {
            var definitions = new List<CalculatedVariableDefinition>
            {
                new("Undefined", "1/0"), new("Nested", "[Calculated/Undefined] != 5"),
                new("Sqrt", "sqrt(-1)"), new("Sign", "sign(sqrt(-1))"),
                new("Guarded", "if([CalculatedValidity/Undefined], [Calculated/Undefined], 42)"),
                new("Lazy", "0 && (1/0)"), new("RealZero", "0")
            };
            var bench = new Bench(); bench.ApplyCalculatedVariables(definitions);
            bool validity = new[] {"Undefined", "Nested", "Sqrt", "Sign"}.All(n => bench.Variables.Read("CalculatedValidity/"+n)==0 &&
                double.IsNaN(bench.Variables["Calculated/"+n].ReadForEvidence())) &&
                bench.Variables.Read("Calculated/Guarded")==42 && bench.Variables.Read("CalculatedValidity/Guarded")==1 &&
                bench.Variables.Read("CalculatedValidity/Lazy")==1 && bench.Variables.Read("CalculatedValidity/RealZero")==1;
            var invalidCheck = new TestSequence { Name = "Invalid must not pass", Blocks = { new TestBlock { Kind = BlockKind.Check, Variable = "Calculated/Undefined", Operator = "==", Value = 0 } } };
            var result = SequenceRunner.Run(invalidCheck, calculatedVariables: definitions);
            var validCheck = new TestSequence { Name = "Guarded", Blocks = { new TestBlock { Kind = BlockKind.Check, Variable = "Calculated/Guarded", Operator = "==", Value = 42 } } };
            bool verdicts = result.Verdict == Verdict.Error && SequenceRunner.Run(validCheck, calculatedVariables: definitions).Verdict == Verdict.Passed &&
                SequenceRunner.HtmlReport([result]).Contains("Invalid calculated or non-finite value");
            bench.Recorder.Channels.Clear(); bench.Recorder.Channels.Add("Calculated/Undefined");
            bench.Recorder.Trigger = new("Calculated/Undefined", "==", 0) { Mode = RecorderTriggerMode.Level };
            bench.Recorder.Start(); bench.Run(.1);
            bool noTrigger = bench.Recorder.TriggerTime is null; bench.Recorder.Discard();
            bench.Recorder.Trigger = null; bench.Recorder.Start(); bench.Run(.1);
            var data = bench.Recorder.Stop();
            bool recorded = data.Channels.Count==2 && data.Channels[1].Path=="CalculatedValidity/Undefined" && data.Values[1].All(v=>v==0) && data.ToCsv().Contains("CalculatedValidity/Undefined") && data.ToMf4().Length>0;
            string setup1 = AutomationRunEvidence.SetupFingerprint(ScenarioLibrary.BuiltIn(), bench.Model.Parameters, bench.Bus, bench.Scenario, calculatedVariables: definitions);
            string setup2 = AutomationRunEvidence.SetupFingerprint(ScenarioLibrary.BuiltIn(), bench.Model.Parameters, bench.Bus, bench.Scenario, calculatedVariables: [new("Undefined","0")]);
            return (validity && verdicts && noTrigger && recorded && setup1!=setup2, $"validity={validity}; verdicts={verdicts}; trigger blocked={noTrigger}; quality recorded={recorded}; setup invalidation={setup1!=setup2}");
        });

        Test("CALC-PROJECT-005", "Calculated CAN mappings reopen against incoming project registry, not outgoing bench", () =>
        {
            var def = new CalculatedVariableDefinition("SetCopy", "[ACC/SetSpeed]", "km/h", 0, 250);
            var project = new HilProject { CalculatedVariables = [def] };
            project.BusMappings = project.BusMappings.Select(m=>m.Signal.EndsWith("ACC_SetSpeed",StringComparison.Ordinal) && m.Direction==Bus.MappingDirection.ModelToBus ? m with { Variable="Calculated/SetCopy" } : m).ToList();
            var reopened = HilProject.FromJson(project.ToJson());
            var fresh = new Bench(); reopened.ApplyTo(fresh); fresh.Step();
            bool freshOk = fresh.Bus.MappingFault is null && fresh.Bus.LatestFrame("ACC_Status") is not null;
            var existing = new Bench(); existing.ApplyCalculatedVariables([def]); reopened.ApplyTo(existing); existing.Step();
            bool same = existing.Bus.MappingFault is null && fresh.Bus.LatestFrame("ACC_Status")!.Data.SequenceEqual(existing.Bus.LatestFrame("ACC_Status")!.Data);
            var invalid = HilProject.FromJson(project.ToJson()); invalid.CalculatedVariables.Clear();
            string before = project.CaptureLiveState(existing).ToJson(); double time=existing.Time;
            bool rejected=false; try { invalid.ApplyTo(existing); } catch (InvalidDataException ex) { rejected=ex.Message.Contains("Calculated/SetCopy"); }
            bool atomic=existing.Time==time && existing.Variables.Contains("Calculated/SetCopy") && project.CaptureLiveState(existing).ToJson()==before;
            var legacy = new HilProject { CalculatedVariables=[def], DbcText="BO_ 10 One: 1 ECU\n SG_ V : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 11 Two: 1 ECU\n SG_ V : 0|8@1+ (1,0) [0|255] \"\" ECU", BusMappings=[new("V","Calculated/SetCopy",Bus.MappingDirection.ModelToBus)] };
            var scratch = new Bench(); legacy.ApplyTo(scratch,allowLegacyBusRepair:true);
            bool repair=scratch.Bus.PendingMappings.Count==1 && scratch.Variables.Contains("Calculated/SetCopy");
            return (freshOk && same && rejected && atomic && repair, $"fresh={freshOk}; identical={same}; invalid rejected={rejected}; unchanged={atomic}; legacy repair={repair}");
        });
        Test("VAR-CALC-002", "Invalid calculated variable rejects the project before touching the live bench", () =>
        {
            var bench = new Bench();
            var good = new HilProject { CalculatedVariables = [RelSpeed()] };
            good.ApplyTo(bench);
            bool loaded = bench.LoadApplication(good.Configuration).Success;
            var bad = new HilProject { Name = "Broken", CalculatedVariables = [new("Oops", "[Plant/Nope] * 2")] };
            bool rejected;
            try { bad.ApplyTo(bench); rejected = false; } catch (InvalidDataException) { rejected = true; }
            bool unchanged = loaded && bench.HasLoadedApplication && bench.Variables.Contains("Calculated/RelSpeed") && !bench.Variables.Contains("Calculated/Oops");
            bool fileRejected;
            try { HilProject.FromJson(new HilProject { CalculatedVariables = [new("1x", "1")] }.ToJson()); fileRejected = false; }
            catch (InvalidDataException) { fileRejected = true; }
            // Older project files without the property still open.
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(new HilProject().ToJson())!.AsObject();
            legacy.Remove(nameof(HilProject.CalculatedVariables));
            bool legacyOpens = HilProject.FromJson(legacy.ToJsonString()).CalculatedVariables.Count == 0;
            return (rejected && unchanged && fileRejected && legacyOpens, $"rejected={rejected}; bench unchanged={unchanged}; bad file rejected={fileRejected}; legacy opens={legacyOpens}");
        });

        Test("TC-MEAS-08", "Table Editor: time-gap CURVE changes ACC following distance during a run", () =>
        {
            var curve = Bench.CalibrationTables.Single(t => t.Name == "TimeGapFactor");
            var bench = new Bench();
            bench.Run(30);
            double baseline = bench.Variables.Read("Environment/Gap");
            bool neutral = Enumerable.Range(0, 220).All(k => bench.Model.Parameters.TimeGapFactorAt(k) == 1);
            foreach (var path in curve.ValuePathsFlat) bench.Variables.Write(path, 2);
            bench.Run(30);
            double doubled = bench.Variables.Read("Environment/Gap");
            bool calibrated = doubled > baseline * 1.6 && bench.Model.Parameters.TimeGapFactor.All(v => v == 2);
            bool journaled = bench.Events.Entries.Count(e => e.Kind == "CalibrationWrite" && e.Path.StartsWith("Parameters/TimeGapFactor/V")) == curve.ValuePaths.Count;
            // Axis points stay strictly increasing; a bad edit is rejected and changes nothing.
            var before = bench.Model.Parameters;
            bool axisGuard;
            try { bench.Variables.Write("Parameters/TimeGapFactor/X3", 20); axisGuard = false; }
            catch (ArgumentException) { axisGuard = ReferenceEquals(before, bench.Model.Parameters); }
            bench.Variables.Write("Parameters/TimeGapFactor/X6", 200);
            bool axisEdit = bench.Model.Parameters.TimeGapFactorAxis[^1] == 200 && ModelParameters.Reference.TimeGapFactorAxis[^1] == 180;
            string csv = curve.ToCsv(bench.Variables);
            bool export = csv.StartsWith("Ego speed [km/h],0,30,60,90,120,150,200\n") && csv.Contains("TimeGapFactor [-],2,2,2,2,2,2,2");
            return (neutral && calibrated && journaled && axisGuard && axisEdit && export,
                $"gap {baseline:F1} m → {doubled:F1} m with factor 2; journaled={journaled}; axis guard={axisGuard}; csv={export}");
        });

        Test("MEAS-TABLE-001", "Table Editor: AEB TTC MAP, interpolation, data-set and project round trip", () =>
        {
            var map = Bench.CalibrationTables.Single(t => t.Name == "AebTtcFactor");
            var scenario = ScenarioLibrary.BuiltIn().Single(s => s.Name == "Stopped vehicle 100 km/h");
            double? FirstAeb(Action<Bench>? calibrate)
            {
                var b = new Bench(); calibrate?.Invoke(b); b.LoadScenario(scenario);
                double? t = null; b.Stepped += () => { if (t is null && b.Variables.Read("ACC/AebActive") == 1) t = b.Time; };
                b.Run(5); return t;
            }
            double? standard = FirstAeb(null);
            double? earlier = FirstAeb(b => { foreach (var p in map.ValuePathsFlat) b.Variables.Write(p, 2); });
            var p = ModelParameters.Reference with
            {
                AebTtcFactor = [[1, 1, 1, 1, 1], [1, 1, 1, 1, 1], [1, 1, 2, 1, 1], [1, 1, 1, 1, 1], [1, 1, 1, 1, 1], [1, 1, 1, 1, 1]]
            };
            bool bilinear = p.AebTtcFactorAt(60, 10) == 2 && Math.Abs(p.AebTtcFactorAt(75, 10) - 1.5) < 1e-12 &&
                Math.Abs(p.AebTtcFactorAt(60, 7.5) - 1.5) < 1e-12 && p.AebTtcFactorAt(-5, -1) == 1 && p.AebTtcFactorAt(500, 500) == 1;
            var json = System.Text.Json.JsonSerializer.Serialize(p);
            var back = System.Text.Json.JsonSerializer.Deserialize<ModelParameters>(json)!;
            bool dataSet = back == p && back != ModelParameters.Reference && back.GetHashCode() == p.GetHashCode();
            var project = new HilProject { Calibration = p };
            var bench = new Bench();
            HilProject.FromJson(project.ToJson()).ApplyTo(bench);
            bool project1 = bench.Variables.Read(map.ValuePaths[2][2]) == 2 && bench.Model.Parameters == p;
            bool layout = new HilProject().Layout.Count(i => i.Type == "Table Editor" && i.Layout == "Calibration tables") == 2;
            bool badLayout;
            try
            {
                HilProject.FromJson(new HilProject { Layout = [new("Table Editor", ["Plant/EgoSpeed"])] }.ToJson());
                badLayout = false;
            }
            catch (InvalidDataException) { badLayout = true; }
            return (standard is not null && earlier < standard && bilinear && dataSet && project1 && layout && badLayout,
                $"AEB at {standard:F2} s → {earlier:F2} s with factor 2; bilinear={bilinear}; data set={dataSet}; project={project1}; layout={layout}");
        });
    }
}
