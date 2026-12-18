using System.Globalization;
using System.Text;
using Hil.Core.Bus;

namespace Hil.Core;

// Regression tests for the dSPACE-style toolchain layer: calibration, collision, traffic, scenarios,
// variable access, recorder/MF4, DBC/CAN codec, restbus, automation, signal chain and project files.
public static partial class VirtualTestSuite
{
    static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    static void AddToolchainTests(Action<string, string, Func<(bool, string)>> Test)
    {
        AddBusIssueTests(Test);
        AddMotionScenarioTests(Test);
        Test("AUT-AEB-REF-01", "Reference AEB sweep creates unique scenarios and measured evidence", () =>
        {
            var (sequence, scenarios) = AebReferenceRegression.Create(new[] { "AEB reference 20 km/h" });
            var replay = SequenceRunner.FromJson(SequenceRunner.ToJson(new[] { sequence })).Single();
            var bench = new Bench();
            bool shape = scenarios.Count == 4 && scenarios.Select(s => s.Name).Distinct().Count() == 4
                && scenarios[0].Name != "AEB reference 20 km/h"
                && scenarios.Take(3).Select(s => s.Initial.Gap).SequenceEqual(new[] { 30d, 60d, 75d })
                && scenarios[3].Faults.Single() == new FaultWindow(ScenarioDefinition.RadarMessageLoss, 5, 5.5)
                && replay.Blocks.All(b => SequenceRunner.ValidateBlock(b, bench.Variables, scenarios) is null);
            var run = SequenceRunner.Run(replay, scenarios);
            var evaluations = run.Blocks.Where(b => b.Index >= 0 && b.Index < replay.Blocks.Count && replay.Blocks[b.Index].IsEvaluation).ToArray();
            // Offline execution captures an initial setup phase before the first explicit LoadScenario.
            // Bind assertions to the actual load block, not a hard-coded phase number.
            int faultLoad = replay.Blocks.FindLastIndex(b => b.Kind == BlockKind.LoadScenario);
            var faultPhase = run.Blocks.Single(b => b.Index == faultLoad).Phase;
            var faultChecks = run.Blocks.Where(b => b.Phase == faultPhase && b.Index > faultLoad && b.Index < replay.Blocks.Count
                && replay.Blocks[b.Index].Kind == BlockKind.Check).ToArray();
            var loads = run.Blocks.Where(b => b.Index >= 0 && b.Index < replay.Blocks.Count
                && replay.Blocks[b.Index].Kind == BlockKind.LoadScenario).ToArray();
            bool evidence = run.Phases.Count == 5 && loads.Length == 4 && loads.Select(b => b.Phase).Distinct().Count() == 4
                && evaluations.Length == 6
                && evaluations.All(b => b.Plot is not null && b.Verdict is Verdict.Passed or Verdict.Failed)
                && faultChecks.Length == 5 && faultChecks.All(b => b.Verdict == Verdict.Passed)
                && run.Verdict is Verdict.Passed or Verdict.Failed;
            return (shape && evidence, $"shape={shape}; phases={run.Phases.Count}; evaluations={evaluations.Length}; " +
                $"fault checks={faultChecks.Count(b => b.Verdict == Verdict.Passed)}/{faultChecks.Length}; sequence={run.Verdict}");
        });
        foreach (int speed in new[] { 20, 40, 50 })
        {
            Test($"AUT-AEB-TRIGGER-{speed}", "Controlled TTC stimulus and measured AEB response at " + speed + " km/h", () =>
            {
                var run = AebTriggerRegression.Execute(speed);
                return (AebTriggerRegression.Complete(run), AebTriggerRegression.Evidence(run));
            });
        }
        Test("AUT-AEB-TRIGGER-NEGATIVE", "AEB acceptance rejects missing stimulus and suppressed response", () =>
        {
            var missing = AebTriggerRegression.Execute(40, applyStimulus: false);
            var disabled = AebTriggerRegression.Execute(40, calibration: ModelParameters.Reference with { AebTtc = 0 });
            bool missingRejected = missing.Blocks.SingleOrDefault(b => b.Index == 10)?.Verdict == Verdict.Failed;
            bool disabledRejected = disabled.Blocks.SingleOrDefault(b => b.Index == 10)?.Verdict == Verdict.Failed;
            return (missingRejected && disabledRejected && !AebTriggerRegression.Complete(missing) && !AebTriggerRegression.Complete(disabled),
                $"missing stimulus rejected={missingRejected}; disabled response rejected={disabledRejected}");
        });
        Test("INT-002", "Successful calibration write is journaled; rejected writes are not", () =>
        {
            var b = new Bench();
            b.Run(0.04);
            b.Variables.Write("Parameters/TimeGap", 2.5);
            var e = b.Events.Entries[^1];
            bool recorded = e.Kind == "CalibrationWrite" && e.Path == "Parameters/TimeGap"
                && e.Value == 2.5 && Math.Abs(e.VirtualTime - b.Time) < 1e-8;
            int count = b.Events.Entries.Count;
            bool rejected = Throws<ArgumentOutOfRangeException>(() => b.Variables.Write("Parameters/TimeGap", -1))
                && Throws<InvalidOperationException>(() => b.Variables.Write("Plant/EgoSpeed", 20));
            bool noSpuriousEvents = b.Events.Entries.Count == count;
            return (recorded && rejected && noSpuriousEvents,
                $"recorded={recorded}; rejected={rejected}; unchanged={noSpuriousEvents}");
        });
        Test("INT-001", "Platform journal follows the virtual clock", () =>
        {
            var b = new Bench();
            b.Run(1);
            var status = b.Events.LastModelStep;
            bool ok = b.Events.Entries.Count == 0 && b.Events.DroppedCount == 0 &&
                status is { StepIndex: 50 } && Math.Abs(status.VirtualTime - 1) < 1e-8;
            return (ok, $"evidence events={b.Events.Entries.Count}; last step={status}");
        });
        Test("INT-010", "Early CAN timeout and recovery evidence survives long nominal runs", () =>
        {
            var b = new Bench();
            b.Run(0.1);
            b.Bus.DisabledMessages.Add("RDR_Object");
            b.Run(0.8);
            b.Bus.DisabledMessages.Clear();
            b.Run(0.1);
            var early = b.Events.Entries.Where(e => e.Source == "VirtualCanBus").ToArray();
            b.Run(250);
            var retained = b.Events.Entries.Where(e => e.Source == "VirtualCanBus").ToArray();
            bool ok = early.Select(e => e.Kind).SequenceEqual(new[] { "CanRxTimeout", "CanRxRecovered" })
                && early.Select(e => e.Value).SequenceEqual(new double?[] { 0, 1 })
                && early.All(e => e.Path == Bench.RadarValidityInput && e.VirtualTime < 1)
                && retained.SequenceEqual(early) && b.Events.DroppedCount == 0
                && b.Events.LastModelStep is { StepIndex: 12550, VirtualTime: 251 };
            return (ok, $"{string.Join(", ", retained.Select(e => $"{e.Kind}@{F(e.VirtualTime)}s"))}; last step={b.Events.LastModelStep}");
        });
        Test("INT-003", "Bus timeouts, recovered input and fresh changes are journaled without flooding", () =>
        {
            var b = new Bench();
            b.Run(0.1);
            b.Bus.Overrides["RDR_ObjValid"] = 0;
            b.Run(0.1);
            b.Bus.Overrides.Clear();
            b.Bus.DisabledMessages.Add("RDR_Object");
            b.Run(0.2);
            b.Bus.DisabledMessages.Clear();
            b.Run(0.1);
            var changed = b.Events.Entries.Where(e => e.Source == "VirtualCanBus").ToArray();
            var expected = new[] { "CanRxApplied", "CanRxTimeout", "CanRxRecovered" };
            bool ok = changed.Select(e => e.Kind).SequenceEqual(expected) &&
                changed.All(e => e.Path == Bench.RadarValidityInput) &&
                changed.Select(e => e.Value).SequenceEqual(new double?[] { 0, 0, 1 });
            return (ok, string.Join(", ", changed.Select(e => $"{e.Kind}@{F(e.VirtualTime)}:{e.Value}")));
        });
        Test("FIX-020-COUNTER", "Sample alive counter survives CRLF, but is not applied to custom DBCs", () =>
        {
            int[] Counter(string dbc)
            {
                var b = new Bench();
                b.Bus.Load(DbcDatabase.Parse(dbc), VirtualCanBus.DefaultMappings());
                b.Run(0.08);
                return b.Bus.Trace.Where(x => x.Name == "RDR_Object").Select(f => f.Data[7] & 0xF).ToArray();
            }
            var original = Counter(DbcDatabase.SampleDbc);
            var windows = Counter(DbcDatabase.SampleDbc.ReplaceLineEndings("\r\n") + "\r\n");
            var custom = Counter(DbcDatabase.SampleDbc.Replace(" RADAR", " RADAR_ALT"));
            return (original.SequenceEqual(new[] { 0, 1, 2, 3 }) && windows.SequenceEqual(original) &&
                custom.SequenceEqual(new[] { 0, 0, 0, 0 }), $"CRLF={string.Join(',', windows)}; custom={string.Join(',', custom)}");
        });
        Test("INT-005", "Reset and replay produce identical virtual event history", () =>
        {
            var b = new Bench();
            void Replay() { b.Run(0.1); b.Bus.DisabledMessages.Add("RDR_Object"); b.Run(0.5); b.Bus.DisabledMessages.Clear(); b.Run(1.4); }
            Replay();
            string first = b.Events.ToJson();
            b.Reset(); Replay();
            return (b.Events.Entries.Count == 2 && first == b.Events.ToJson(), $"replay event count={b.Events.Entries.Count}");
        });
        Test("INT-008", "Event journal CSV escaping and JSON serialization", () =>
        {
            var j = new PlatformEventJournal(2);
            j.Append(1, 0.02, "Bus, Manager", "RX", "CAN/\"Radar\"", -1.25);
            bool csv = j.ToCsv().Contains("\"Bus, Manager\"") && j.ToCsv().Contains("\"CAN/\"\"Radar\"\"\"");
            bool json = System.Text.Json.JsonSerializer.Deserialize<PlatformEvent[]>(j.ToJson())?.Length == 1;
            return (csv && json, $"csv={csv}; json={json}");
        });
        Test("INT-009", "Bounded journal evicts oldest and rejects backwards time", () =>
        {
            var j = new PlatformEventJournal(2);
            j.Append(1, 0.02, "Platform", "Step", "Time");
            j.Append(2, 0.04, "Platform", "Step", "Time");
            j.Append(3, 0.06, "Platform", "Step", "Time");
            bool bounded = j.Entries.Count == 2 && j.Entries[0].Sequence == 2;
            bool backwards = Throws<InvalidOperationException>(() => j.Append(1, 0.01, "Platform", "Step", "Time"));
            bool backwardsStep = Throws<InvalidOperationException>(() => j.Append(2, 0.08, "Platform", "Step", "Time"));
            j.Reset();
            bool reset = j.Entries.Count == 0 && j.Append(1, 0.02, "Platform", "Step", "Time").Sequence == 1;
            return (bounded && backwards && backwardsStep && reset,
                $"bounded={bounded}; backwardsTime={backwards}; backwardsStep={backwardsStep}; reset={reset}");
        });

        Test("PAR-001", "Reference calibration equals original model; invalid parameter rejected", () =>
        {
            var s = new Simulation();
            bool same = s.Parameters == new ModelParameters();
            try { s.Parameters = s.Parameters with { AebTtc = -1 }; return (false, "Negative TTC accepted"); }
            catch (ArgumentOutOfRangeException) { return (same, "defaults match; AebTtc=-1 rejected"); }
        });
        Test("COL-001", "Collision detected and latched (100 km/h, stopped vehicle)", () =>
        {
            var b = new Bench(); b.LoadScenario(Scenario("Stopped vehicle 100 km/h")); b.Run(15);
            var c = b.Model.Current;
            return (c.Collision && c.Mode == Simulation.ModeCollision && b.Model.ImpactSpeed > 0 && c.EgoSpeed == 0 && c.Gap == 0,
                $"collision={c.Collision}; impact={F(b.Model.ImpactSpeed * 3.6)} km/h; with={b.Model.CollisionWith}");
        });
        Test("COL-002", "Stop without contact from 50 km/h", () =>
        {
            var b = new Bench(); b.LoadScenario(Scenario("Stopped vehicle 50 km/h")); b.Run(15);
            var c = b.Model.Current;
            return (!c.Collision && c.EgoSpeed < 0.1 && c.Gap > 0, $"speed={F(c.EgoSpeed)} m/s; gap={F(c.Gap)} m");
        });
        Test("TRF-001", "Pedestrian crossing triggers AEB without contact", () =>
        {
            var b = new Bench(); b.LoadScenario(Scenario("Pedestrian crossing"));
            bool aeb = false; string target = "";
            for (int i = 0; i < 750; i++) { var x = b.Step(); if (x.Mode == Simulation.ModeAeb && !aeb) { aeb = true; target = x.Target; } }
            return (aeb && target == "Pedestrian" && !b.Model.Collided, $"AEB={aeb} on '{target}'; collision={b.Model.Collided}");
        });
        Test("TRF-002", "Object outside the ego path is ignored by the radar", () =>
        {
            var s = new Simulation();
            s.Traffic.Add(new TrafficObject("Parked car", "Car", 10, 3.6, 0));
            var x = s.Step();
            return (x.Target == "Lead vehicle" && x.Mode == Simulation.ModeAcc, $"target={x.Target}; mode={x.Mode}");
        });
        Test("SCN-001", "Lead maneuver ramps at the configured deceleration", () =>
        {
            var b = new Bench(); b.LoadScenario(Scenario("Lead vehicle brakes"));
            b.Run(5); double v0 = b.Model.LeadSpeed; b.Run(1); double v1 = b.Model.LeadSpeed;
            return (Math.Abs(v0 - v1 - 4) < 0.03, $"lead {F(v0 * 3.6)} → {F(v1 * 3.6)} km/h in 1 s");
        });
        Test("SCN-002", "All built-in scenarios survive JSON round trip and validation", () =>
        {
            foreach (var s in ScenarioLibrary.BuiltIn())
            {
                var json = ScenarioDefinition.ToJson(s);
                if (ScenarioDefinition.ToJson(ScenarioDefinition.FromJson(json)) != json) return (false, s.Name);
            }
            return (true, $"{ScenarioLibrary.BuiltIn().Count} scenarios");
        });
        Test("SCN-003", "Invalid scenario rejected", () =>
        {
            var s = ScenarioLibrary.Default.Clone(); s.LeadProfile.Add(new SpeedSegment(1, 50, -2));
            try { s.Validate(); return (false, "negative accel accepted"); } catch (ArgumentOutOfRangeException) { return (true, "negative accel rejected"); }
        });
        Test("VAR-001", "Variable access: calibration write, read-only and range protection", () =>
        {
            var b = new Bench();
            b.Variables.Write("Parameters/TimeGap", 2);
            bool written = b.Model.Parameters.TimeGap == 2;
            bool ro = Throws<InvalidOperationException>(() => b.Variables.Write("Plant/EgoSpeed", 10));
            bool range = Throws<ArgumentOutOfRangeException>(() => b.Variables.Write("ACC/SetSpeed", 999));
            bool unknown = Throws<KeyNotFoundException>(() => b.Variables.Read("Nope/Nothing"));
            return (written && ro && range && unknown, $"{b.Variables.All.Count} variables; write={written}; readOnly={ro}; range={range}");
        });
        Test("REC-CAPACITY-001", "Recorder stops at exact capacity and emits evidence once", () =>
        {
            var b = new Bench();
            var rec = new Recorder(b.Variables, () => b.Time, 10);
            rec.Channels.Clear();
            rec.Channels.AddRange(["Plant/EgoSpeed","Environment/Gap"]);
            int finished = 0;
            string? notice = null;
            rec.Finished += _ => { finished++; notice = rec.StopNotice; };
            rec.Start();
            for (int i = 0; i < 8; i++) { b.Step(); rec.Capture(); }
            bool stopped = !rec.IsRecording && rec.Truncated && rec.Last?.SampleCount == 3 && finished == 1 &&
                notice == "Stopped: size limit reached" && rec.StopNotice == notice;
            rec.Start();
            bool rearm = rec.IsRecording && !rec.Truncated && rec.StopNotice is null;
            rec.Stop();
            return (stopped && rearm && finished == 2, $"bounded={stopped}; notice={notice ?? "reset"}; rearm={rearm}; finished={finished}");
        });
        Test("REC-015", "Reset, scenario download and project apply preserve finished recording evidence", () =>
        {
            var b = new Bench();
            var events = new List<RecordingData>();
            b.Recorder.Finished += events.Add;
            b.Recorder.Start();
            b.Run(0.2);
            b.Reset();
            bool resetKept = events.Count == 1 && !b.Recorder.IsRecording &&
                b.Recorder.Last == events[0] && events[0].SampleCount == 11 &&
                Math.Abs(events[0].Time[^1] - 0.2) < 1e-8;

            b.Recorder.Start();
            b.Run(0.14);
            b.LoadScenario(ScenarioLibrary.BuiltIn()[0]);
            bool downloadKept = events.Count == 2 && b.Recorder.Last == events[1] &&
                events[1].SampleCount == 8 && events[0].SampleCount == 11;

            b.Recorder.Start();
            b.Run(0.08);
            new HilProject().ApplyTo(b);
            bool projectKept = events.Count == 3 && b.Recorder.Last == events[2] &&
                events[2].SampleCount == 5 && events[1].SampleCount == 8;

            b.Reset();
            bool noDuplicate = events.Count == 3 && b.Recorder.Last == events[2];
            return (resetKept && downloadKept && projectKept && noDuplicate,
                $"reset={resetKept}; download={downloadKept}; apply={projectKept}; unique finish events={events.Count}");
        });
        Test("REC-001", "Recorder raster and CSV export", () =>
        {
            var b = new Bench(); b.Recorder.Downsample = 5; b.Recorder.Start(); b.Run(1); var r = b.Recorder.Stop();
            var csv = r.ToCsv();
            return (r.SampleCount == 11 && Math.Abs(r.Time[^1] - 1) < 1e-9 && csv.StartsWith("time[s],\"Plant/EgoSpeed [km/h]\"", StringComparison.Ordinal),
                $"samples={r.SampleCount}; channels={r.Channels.Count}");
        });
        Test("REC-010", "Signal start and stop triggers capture a bounded measurement window", () =>
        {
            var b = new Bench();
            b.Recorder.Trigger = new RecorderTrigger("Simulation/Time", ">=", 0.2);
            b.Recorder.StopTrigger = new RecorderTrigger("Simulation/Time", ">=", 0.4);
            b.Recorder.PreTrigger = 0.04;
            b.Recorder.Start();
            b.Run(1);
            var r = b.Recorder.Last;
            bool ok = r is not null && !b.Recorder.IsRecording &&
                Math.Abs(b.Recorder.TriggerTime.GetValueOrDefault() - 0.2) < 1e-8 &&
                Math.Abs(b.Recorder.StopTriggerTime.GetValueOrDefault() - 0.4) < 1e-8 &&
                Math.Abs(r.Time[0] - 0.16) < 1e-8 && Math.Abs(r.Time[^1] - 0.4) < 1e-8;
            return (ok, $"start={F(b.Recorder.TriggerTime ?? -1)}; stop={F(b.Recorder.StopTriggerTime ?? -1)}; samples={r?.SampleCount}");
        });
        Test("REC-011", "Stop trigger is ignored while the start trigger remains armed", () =>
        {
            var b = new Bench();
            b.Recorder.Trigger = new RecorderTrigger("Simulation/Time", ">=", 0.3);
            b.Recorder.StopTrigger = new RecorderTrigger("Simulation/Time", "<", 0.1);
            b.Recorder.Start();
            b.Run(0.2);
            bool armed = b.Recorder.IsArmed && b.Recorder.IsRecording;
            b.Run(0.2);
            bool running = !b.Recorder.IsArmed && b.Recorder.IsRecording && b.Recorder.StopTriggerTime is null;
            var r = b.Recorder.Stop();
            return (armed && running && r.SampleCount > 0, $"armed={armed}; running after trigger={running}");
        });
        Test("REC-012", "Recorder validates stop trigger path, operator and finite threshold", () =>
        {
            var b = new Bench();
            b.Recorder.StopTrigger = new RecorderTrigger("NoSuch/Variable", ">=", 1);
            bool path = Throws<KeyNotFoundException>(() => b.Recorder.Start());
            b.Recorder.StopTrigger = new RecorderTrigger("Simulation/Time", "???", 1);
            bool op = Throws<ArgumentException>(() => b.Recorder.Start());
            b.Recorder.StopTrigger = new RecorderTrigger("Simulation/Time", ">=", double.NaN);
            bool finite = Throws<ArgumentOutOfRangeException>(() => b.Recorder.Start());
            return (path && op && finite && !b.Recorder.IsRecording,
                $"path={path}; operator={op}; finite={finite}; running={b.Recorder.IsRecording}");
        });
        Test("REC-013", "40 ms pulse triggers despite 1 s recording raster, and duration stops at exact step", () =>
        {
            var b = new Bench();
            b.Recorder.Channels.Clear();
            b.Recorder.Channels.Add("ACC/SetSpeed");
            b.Recorder.Downsample = 50; // store ordinary samples only once per second
            b.Recorder.Trigger = new RecorderTrigger("ACC/SetSpeed", ">", 150);
            b.Recorder.StopAfter = 0.5;
            b.Recorder.Start();
            b.Run(1);
            b.Variables.Write("ACC/SetSpeed", 180);
            b.Run(0.04); // short event between 1 s acquisition ticks
            b.Variables.Write("ACC/SetSpeed", 80);
            b.Run(0.6);
            var r = b.Recorder.Last;
            bool passed = !b.Recorder.IsRecording && r is not null &&
                Math.Abs(b.Recorder.TriggerTime.GetValueOrDefault(-1) - 1.02) < 1e-8 &&
                r.Time.Any(t => Math.Abs(t - 1.02) < 1e-8) &&
                Math.Abs(r.Time[^1] - 1.52) < 1e-8 &&
                Math.Abs(r.Values[0][0] - 180) < 1e-6;
            return (passed, $"trigger={F(b.Recorder.TriggerTime ?? -1)}; end={F(r?.Time.LastOrDefault() ?? -1)}; samples={r?.SampleCount}");
        });
        Test("REC-014", "40 ms stop-trigger pulse is detected and preserved between 1 s rasters", () =>
        {
            var b = new Bench();
            b.Recorder.Channels.Clear();
            b.Recorder.Channels.Add("ACC/SetSpeed");
            b.Recorder.Downsample = 50;
            b.Recorder.StopTrigger = new RecorderTrigger("ACC/SetSpeed", ">", 150);
            b.Recorder.Start();
            b.Run(1);
            b.Variables.Write("ACC/SetSpeed", 180);
            b.Run(0.04);
            b.Variables.Write("ACC/SetSpeed", 80);
            var r = b.Recorder.Last;
            bool passed = !b.Recorder.IsRecording && r is not null &&
                Math.Abs(b.Recorder.StopTriggerTime.GetValueOrDefault(-1) - 1.02) < 1e-8 &&
                Math.Abs(r.Time[^1] - 1.02) < 1e-8 &&
                Math.Abs(r.Values[0][^1] - 180) < 1e-6;
            return (passed, $"stop={F(b.Recorder.StopTriggerTime ?? -1)}; last sample={F(r?.Time.LastOrDefault() ?? -1)}");
        });
        Test("AUT-021", "Automation capture uses per-step triggers even with downsampled storage and aliases", () =>
        {
            var b = new Bench();
            var settings = new AutomationCapture(
                ["$Speed"], new RecorderTrigger("$Speed", ">", 150),
                Downsample: 50, PreTrigger: 0, StopAfter: 0.5);
            var recorder = settings.MakeRecorder(b.Variables, () => b.Time,
                new Dictionary<string, string> { ["Speed"] = "ACC/SetSpeed" });
            recorder.Start();
            void Advance(int steps)
            {
                for (int i = 0; i < steps; ++i) { b.Step(); recorder.Capture(); }
            }
            Advance(50);
            b.Variables.Write("ACC/SetSpeed", 180);
            Advance(2);
            b.Variables.Write("ACC/SetSpeed", 80);
            Advance(30);
            var r = recorder.Last;
            bool passed = r is not null && !recorder.IsRecording &&
                Math.Abs(recorder.TriggerTime.GetValueOrDefault(-1) - 1.02) < 1e-8 &&
                Math.Abs(r.Time[^1] - 1.52) < 1e-8 &&
                r.Channels.Single().Path == "ACC/SetSpeed" &&
                Math.Abs(r.Values.Single()[0] - 180) < 1e-6;
            return (passed, $"alias capture start={F(recorder.TriggerTime ?? -1)}, end={F(r?.Time.LastOrDefault() ?? -1)}");
        });

        Test("REC-002", "Recorder start trigger with pre-trigger and automatic stop", () =>
        {
            var b = new Bench();
            b.Recorder.Trigger = new RecorderTrigger("Environment/Gap", "<", 30);
            b.Recorder.PreTrigger = 1; b.Recorder.StopAfter = 2;
            b.Recorder.Start();
            bool armed = b.Recorder.IsArmed;
            b.Run(20);
            var r = b.Recorder.Last;
            double t0 = b.Recorder.TriggerTime ?? -1;
            bool ok = armed && !b.Recorder.IsRecording && r != null && t0 > 0
                      && Math.Abs(r.Time[0] - (t0 - 1)) < 0.021 && Math.Abs(r.Time[^1] - (t0 + 2)) < 0.021;
            return (ok, $"trigger at {F(t0)} s; recorded {F(r?.Time[0] ?? -1)} … {F(r?.Time[^1] ?? -1)} s ({r?.SampleCount} samples)");
        });
        Test("MDF-001", "MF4 export structure (ID, HD, DG/CG/CN, DT size)", () =>
        {
            var b = new Bench(); b.Recorder.Start(); b.Run(2); var r = b.Recorder.Stop();
            var bytes = r.ToMf4();
            string id = Encoding.ASCII.GetString(bytes, 0, 16);
            int dt = IndexOf(bytes, "##DT"u8.ToArray());
            long dtLen = dt < 0 ? 0 : BitConverter.ToInt64(bytes, dt + 8);
            long expected = 24 + (long)r.SampleCount * 8 * (r.Channels.Count + 1);
            return (id == "MDF     4.10    " && BitConverter.ToUInt16(bytes, 28) == 410 && dtLen == expected && IndexOf(bytes, "##HD"u8.ToArray()) == 64,
                $"{bytes.Length} bytes; DT={dtLen} (expected {expected})");
        });
        Test("DBC-001", "Sample DBC parses messages, signals and cycle times", () =>
        {
            var db = DbcDatabase.Parse(DbcDatabase.SampleDbc);
            var cycles = string.Join("/", db.Messages.Select(m => m.CycleTimeMs));
            var esp = db.FindSignal("ESP_VehSpeed");
            return (db.Messages.Count == 3 && db.AllSignals.Count() == 9 && cycles == "20/20/100" && esp?.Order == ByteOrder.Motorola && db.Nodes.Count == 3,
                $"messages={db.Messages.Count}; signals={db.AllSignals.Count()}; cycles={cycles}");
        });
        Test("CAN-001", "Intel and Motorola bit layout", () =>
        {
            var intel = new DbcSignal("I", 0, 16, ByteOrder.Intel, false, 1, 0, 0, 65535, "", Array.Empty<string>());
            var moto = new DbcSignal("M", 7, 16, ByteOrder.Motorola, false, 1, 0, 0, 65535, "", Array.Empty<string>());
            var a = new byte[8]; CanCodec.Encode(a, intel, 0x1234);
            var m = new byte[8]; CanCodec.Encode(m, moto, 0x1234);
            bool ok = a[0] == 0x34 && a[1] == 0x12 && m[0] == 0x12 && m[1] == 0x34 && CanCodec.Decode(a, intel) == 0x1234 && CanCodec.Decode(m, moto) == 0x1234;
            return (ok, $"intel={a[0]:X2} {a[1]:X2}; motorola={m[0]:X2} {m[1]:X2}");
        });
        Test("CAN-002", "Signed scaling round trip and saturation", () =>
        {
            var db = DbcDatabase.Parse(DbcDatabase.SampleDbc);
            var rel = db.FindSignal("RDR_ObjRelSpeed")!; var dist = db.FindSignal("RDR_ObjDistance")!;
            var d = new byte[8];
            CanCodec.Encode(d, rel, -12.34); double back = CanCodec.Decode(d, rel);
            CanCodec.Encode(d, dist, 9999); double sat = CanCodec.Decode(d, dist);
            return (Math.Abs(back + 12.34) < 1e-9 && Math.Abs(sat - 655.35) < 1e-9 && Math.Abs(CanCodec.Decode(d, rel) + 12.34) < 1e-9,
                $"relSpeed={F(back)}; distance saturated={F(sat)}");
        });
        Test("RBS-001", "Restbus transmits at GenMsgCycleTime", () =>
        {
            var b = new Bench(); b.Run(1);
            int rdr = b.Bus.Trace.Count(f => f.Name == "RDR_Object"), acc = b.Bus.Trace.Count(f => f.Name == "ACC_Status");
            var last = b.Bus.Trace.Last(f => f.Name == "RDR_Object");
            return (rdr == 50 && acc == 10 && last.Decoded.Contains("RDR_ObjValid=1", StringComparison.Ordinal), $"RDR_Object={rdr}; ACC_Status={acc}");
        });
        Test("RBS-002", "Radar message loss: COM timeout substitutes invalid, then recovers", () =>
        {
            var b = new Bench(); b.LoadScenario(Scenario("Radar CAN message loss"));
            double invalidAt = -1, recoveredAt = -1;
            for (int i = 0; i < 500; i++)
            {
                b.Step();
                bool valid = b.Variables.Read("ACC/RadarValidIn") >= 0.5;
                if (!valid && invalidAt < 0) invalidAt = b.Time;
                if (valid && invalidAt > 0 && recoveredAt < 0) recoveredAt = b.Time;
            }
            return (invalidAt > 5.05 && invalidAt < 5.12 && recoveredAt > 7.99 && recoveredAt < 8.05, $"invalid at {F(invalidAt)} s; valid again at {F(recoveredAt)} s");
        });
        Test("DIA-001", "Virtual diagnostic identity is a fixed local byte fixture", () =>
        {
            var b = new Bench();
            var view = b.Diagnostics.Read();
            byte[] expected = [0x62, 0xF1, 0x89, 0x47, 0x53, 0x2D, 0x41, 0x43, 0x43, 0x2D, 0x53, 0x49, 0x4D, 0x2D, 0x31, 0x2E, 0x30];
            var first = view.IdentityResponse();
            first[0] = 0x00; // Read buffers are fresh and cannot change the model or identity.
            var response = view.IdentityResponse();
            return (response.SequenceEqual(expected) && view.IdentityRequest().SequenceEqual(new byte[] { 0x22, 0xF1, 0x89 })
                && b.Time == 0 && b.Bus.Trace.Count == 0, Convert.ToHexString(response));
        });
        Test("DIA-002", "Radar CAN timeout activates virtual DTC, recovery retains history, reset removes it", () =>
        {
            var b = new Bench();
            b.LoadScenario(Scenario("Radar CAN message loss"));
            b.Run(5.04);
            var healthy = b.Diagnostics.Read();
            b.Run(0.16);
            var failed = b.Diagnostics.Read();
            b.Run(3.0);
            var recovered = b.Diagnostics.Read();
            b.Reset();
            var reset = b.Diagnostics.Read();
            byte[] empty = [0x59, 0x02, 0x09];
            bool ok = healthy.RadarResponse(0x09).SequenceEqual(empty)
                && failed.RadarResponse(0x09).SequenceEqual(new byte[] { 0x59, 0x02, 0x09, 0x12, 0x34, 0x56, 0x09 })
                && failed.RadarResponse(0x80).SequenceEqual(empty)
                && recovered.RadarResponse(0x09).SequenceEqual(new byte[] { 0x59, 0x02, 0x09, 0x12, 0x34, 0x56, 0x08 })
                && recovered.RadarResponse(0x01).SequenceEqual(empty)
                && failed.FirstFailure is > 5.05 and < 5.12 && recovered.FirstFailure == failed.FirstFailure
                && reset.FirstFailure is null && reset.RadarResponse(0x09).SequenceEqual(empty);
            return (ok, FormattableString.Invariant($"healthy {healthy.RadarStatus:X2}, fail {failed.RadarStatus:X2} at {failed.FirstFailure:F2}s, recovered {recovered.RadarStatus:X2}, reset {reset.RadarStatus:X2}"));
        });
        Test("DIA-VOLT-003", "Local diagnostic service subset: voltage debounce, recovery, clear and negative responses", () =>
        {
            var b = new Bench(); var d = b.Diagnostics;
            b.Variables.Write("Vehicle/Input/SupplyVoltage",7); b.Run(.08);
            bool debounce = d.UnderVoltageStatus==0; b.Step();
            bool under = d.Request([0x19,2,1]).SequenceEqual(new byte[] {0x59,2,9,0x12,0x34,0x57,9}) && b.Variables.Read("Diagnostics/Supply/UnderVoltageStatus")==9;
            bool did = d.Request([0x22,0xF2,0]).SequenceEqual(new byte[] {0x62,0xF2,0,2,188});
            b.Variables.Write("Vehicle/Input/SupplyVoltage",17); b.Run(.1);
            bool over = d.UnderVoltageStatus==8 && d.OverVoltageStatus==9 && d.Request([0x19,2,9]).SequenceEqual(new byte[] {0x59,2,9,0x12,0x34,0x57,8,0x12,0x34,0x58,9});
            bool clear = d.Request([0x14,0xFF,0xFF,0xFF]).SequenceEqual(new byte[] {0x54}) && d.OverVoltageStatus==0;
            b.Run(.1); bool requalified = d.OverVoltageStatus==9;
            b.Variables.Write("Vehicle/Input/SupplyVoltage",13.5); b.Step(); bool recovered = d.OverVoltageStatus==8;
            bool nrc = d.Request([0x22]).SequenceEqual(new byte[] {0x7F,0x22,0x13}) && d.Request([0x22,0,0]).SequenceEqual(new byte[] {0x7F,0x22,0x31}) && d.Request([0x27,1]).SequenceEqual(new byte[] {0x7F,0x27,0x11});
            return (debounce && under && did && over && clear && requalified && recovered && nrc, $"debounce={debounce}; under={under}; over={over}; DID={did}; clear={clear}; requalified={requalified}; recovered={recovered}; NRC={nrc}");
        });
        Test("DIA-STATES-004", "All DTC monitors retain their first qualification time until cleared", () =>
        {
            var b=new Bench(); var d=b.Diagnostics;
            b.Variables.Write("Vehicle/Input/SupplyVoltage",7); b.Run(.1);
            var initial=d.ReadDtcStates();
            bool under=initial.Count==3 && initial[1].Active && initial[1].Stored && Math.Abs(initial[1].FirstFailure!.Value-.1)<1e-9;
            b.Variables.Write("Vehicle/Input/SupplyVoltage",17); b.Run(.1);
            var states=d.ReadDtcStates();
            bool over=!states[1].Active && states[1].Stored && states[1].FirstFailure==initial[1].FirstFailure && states[2].Active && Math.Abs(states[2].FirstFailure!.Value-.2)<1e-9;
            d.Request([0x14,0xFF,0xFF,0xFF]); bool clear=d.ReadDtcStates().All(s=>s.Status==0 && s.FirstFailure is null);
            b.Run(.1); bool requal=d.ReadDtcStates()[2].Active && Math.Abs(d.ReadDtcStates()[2].FirstFailure!.Value-.3)<1e-9;
            return (under && over && clear && requal,$"under={under}; over={over}; clear={clear}; requal={requal}");
        });
        Test("RBS-003", "Bus manipulation of RDR_ObjValid reaches the ACC", () =>
        {
            var b = new Bench(); b.Run(1); b.Bus.Overrides["RDR_ObjValid"] = 0; b.Run(0.2);
            string mode = b.Model.Current.Mode; b.Bus.Overrides.Clear(); b.Run(0.2);
            return (mode == Simulation.ModeRadarLost && b.Model.Current.Mode == Simulation.ModeAcc, $"forced: {mode}; released: {b.Model.Current.Mode}");
        });
        Test("ASC-TRACE-002", "Long CAN export explicitly identifies evicted frames and retained interval", () =>
        {
            var b = new Bench();
            b.Run(0.1);
            var complete = b.Bus.ExportAsc(new DateTime(2026, 12, 14, 10, 0, 0));
            bool initial = !b.Bus.TraceIsPartial && b.Bus.TraceDroppedCount == 0 &&
                b.Bus.TraceStartUtc is not null &&
                !complete.Contains("PARTIAL VIRTUAL CAN TRACE", StringComparison.Ordinal);
            var start = b.Bus.TraceStartUtc;
            b.Run(120);
            var bus = b.Bus;
            var asc = bus.ExportAsc(new DateTime(2026, 12, 14, 10, 0, 0));
            bool truncated = bus.TraceIsPartial && bus.Trace.Count == VirtualCanBus.TraceCapacity &&
                bus.TraceDroppedCount == bus.FrameCount - bus.Trace.Count &&
                bus.TraceStartUtc == start &&
                asc.Contains("PARTIAL VIRTUAL CAN TRACE", StringComparison.Ordinal) &&
                asc.Contains($"{bus.TraceDroppedCount} frames missing.", StringComparison.Ordinal) &&
                asc.Contains("This is NOT a complete recording.", StringComparison.Ordinal) &&
                asc.Contains(bus.Trace.First().Time.ToString("0.000000", CultureInfo.InvariantCulture)) &&
                asc.Contains(bus.Trace.Last().Time.ToString("0.000000", CultureInfo.InvariantCulture));
            bus.ClearTrace();
            bool cleared = bus.TraceDroppedCount == 0 && bus.TraceStartUtc is null &&
                bus.Trace.Count == 0 && !bus.TraceIsPartial;
            return (initial && truncated && cleared,
                $"before={initial}; dropped={bus.FrameCount - VirtualCanBus.TraceCapacity}; labeled={truncated}; clear={cleared}");
        });
        Test("ASC-001", "Trace exports in Vector ASC format", () =>
        {
            var b = new Bench(); b.Run(0.1);
            var lines = b.Bus.ExportAsc(new DateTime(2026, 12, 13, 7, 0, 0)).Split('\n');
            var frame = lines.FirstOrDefault(l => l.Contains(" 300 ", StringComparison.Ordinal)) ?? "";
            return (lines[0].StartsWith("date ", StringComparison.Ordinal) && lines[1] == "base hex  timestamps absolute" && frame.Contains("Tx   d 8", StringComparison.Ordinal),
                frame.Trim());
        });
        foreach (var seq in SequenceRunner.BuiltIn())
            Test("AUT-" + seq.Name, "Built-in sequence: " + seq.Description, () =>
            {
                var r = SequenceRunner.Run(seq);
                var bad = r.Blocks.FirstOrDefault(x => x.Verdict is Verdict.Failed or Verdict.Error);
                return (r.Verdict == Verdict.Passed, bad is null ? $"{r.Blocks.Count} blocks; {F(r.VirtualDuration)} s virtual" : $"{bad.Block}: {bad.Evidence}");
            });
        AddAutomationReviewTests(Test);
        Test("AUT-002", "Failed checks and errors are reported, not hidden", () =>
        {
            var fail = SequenceRunner.Run(new TestSequence { Name = "f", Blocks = { new() { Kind = BlockKind.Check, Variable = "Plant/EgoSpeed", Operator = ">", Value = 500 } } });
            var err = SequenceRunner.Run(new TestSequence { Name = "e", Blocks = { new() { Kind = BlockKind.Check, Variable = "No/Such", Operator = ">", Value = 0 }, new() { Kind = BlockKind.Wait, Time = 1 } } });
            return (fail.Verdict == Verdict.Failed && err.Verdict == Verdict.Error && err.Blocks.Count == 1, $"fail={fail.Verdict}; error={err.Verdict} after {err.Blocks.Count} block");
        });
        Test("AUT-003", "Sequence JSON round trip and HTML report", () =>
        {
            var json = SequenceRunner.ToJson(SequenceRunner.BuiltIn());
            var back = SequenceRunner.FromJson(json);
            var report = SequenceRunner.HtmlReport(new[] { SequenceRunner.Run(back[0]) });
            return (SequenceRunner.ToJson(back) == json && report.Contains("Passed", StringComparison.Ordinal) && report.Contains("<svg", StringComparison.Ordinal),
                $"{back.Count} sequences; report {report.Length} chars");
        });
        Test("AUT-004", "Control flow: If/Else branches, Loop count, Ramp stimulus, structure errors", () =>
        {
            TestBlock B(BlockKind k, string v = "", string op = "==", double x = 0, double t = 0) => new() { Kind = k, Variable = v, Operator = op, Value = x, Time = t };
            var seq = new TestSequence { Name = "cf", Blocks =
            {
                B(BlockKind.Loop, x: 3), B(BlockKind.Wait, t: 1), B(BlockKind.EndLoop),
                B(BlockKind.If, "Simulation/Time", ">=", 3), B(BlockKind.Log, "Simulation/Time"), B(BlockKind.Else), B(BlockKind.Check, "Plant/EgoSpeed", ">", 999), B(BlockKind.EndIf),
                B(BlockKind.Ramp, "ACC/SetSpeed", x: 60, t: 2), B(BlockKind.Check, "ACC/SetSpeed", "==", 60, 0)
            }};
            var r = SequenceRunner.Run(seq);
            bool time = Math.Abs(r.VirtualDuration - 5) < 1e-6;             // 3 × 1 s loop + 2 s ramp
            bool branch = r.Blocks.Any(b => b.Block.StartsWith("If ", StringComparison.Ordinal) && b.Evidence.Contains("then", StringComparison.Ordinal))
                          && r.Blocks.All(b => !b.Block.StartsWith("Check Plant", StringComparison.Ordinal));
            var bad1 = SequenceRunner.Structure(new[] { B(BlockKind.Else) }).Error;
            var bad2 = SequenceRunner.Structure(new[] { B(BlockKind.Loop, x: 2), B(BlockKind.Wait, t: 1) }).Error;
            var bad3 = SequenceRunner.Run(new TestSequence { Name = "u", Blocks = { B(BlockKind.If, "Plant/EgoSpeed", ">", 0), B(BlockKind.EndLoop) } });
            return (r.Verdict == Verdict.Passed && time && branch && bad1 != null && bad2 != null && bad3.Verdict == Verdict.Error,
                $"verdict={r.Verdict}; t={F(r.VirtualDuration)} s; then-branch={branch}; errors: '{bad1?.Message}', '{bad2?.Message}'");
        });
        Test("CFG-SIMIO-001", "Intentional unassigned scalar I/O initializes model at load/reset and preserves strict validation", () =>
        {
            var bench = new Bench();
            var project = HilProject.Blank("Simulation only");
            var cfg = project.Configuration;
            cfg.Ports.Add(new(){Name="Speed",Direction="In",Variable="ACC/SetSpeed",Unit="km/h"});
            cfg.Functions.Add(new(){Name="Speed source",Type="Voltage In",Direction="In",ModelPort="Speed",SimulatedIo=true,InitialModelValue=72});
            cfg.Ports.Add(new(){Name="Radar",Direction="In",DataType="bool",Variable=Bench.RadarValidityInput});
            cfg.Functions.Add(new(){Name="Radar source",Type="Digital In",Direction="In",ModelPort="Radar",SimulatedIo=true,InitialModelValue=0});
            cfg.Ports.Add(new(){Name="Accel",Direction="Out",Variable="ACC/AccelRequest"});
            cfg.Functions.Add(new(){Name="Observed output",Type="Voltage Out",Direction="Out",ModelPort="Accel",SimulatedIo=true});
            bool built = bench.LoadApplication(cfg).Success;
            bool initialized = Math.Abs(bench.Variables.Read("ACC/SetSpeed")-72)<1e-8 && bench.Variables.Read(Bench.RadarValidityInput)==0 && bench.IoRack.ConnectedChannelCount==0;
            bench.Step();
            bool radarHeld = bench.Variables.Read(Bench.RadarValidityInput)==0;
            bench.Variables.Write("ACC/SetSpeed",90);
            bench.Step();
            bool editable = Math.Abs(bench.Variables.Read("ACC/SetSpeed")-90)<1e-8;
            var snap = new ApplicationConfigurationSnapshot(cfg,bench.Bus);
            cfg.Functions[0].InitialModelValue=100;
            bool stale = !snap.Matches(cfg,bench.Bus);
            bench.Reset();
            bool reset = Math.Abs(bench.Variables.Read("ACC/SetSpeed")-72)<1e-8 &&
                bench.Events.Entries.Any(e=>e.Kind=="SimulatedInputInitialValue" && e.Path=="ACC/SetSpeed");
            var reopened = HilProject.FromJson(project.ToJson());
            bool persisted = reopened.Configuration.Functions[0].SimulatedIo && reopened.Configuration.Functions[0].InitialModelValue==100 &&
                bench.LoadApplication(reopened.Configuration).Success && Math.Abs(bench.Variables.Read("ACC/SetSpeed")-100)<1e-8;
            var bad = reopened.Configuration;
            bad.Functions[0].SimulatedIo=false;
            bool strict = !bench.LoadApplication(bad).Success;
            bad.Functions[0].SimulatedIo=true; bad.Functions[0].Resource="AI 1";
            bool conflict = !bench.LoadApplication(bad).Success;
            bad.Functions[0].Resource=""; bad.Functions[0].InitialModelValue=999;
            bool range = !bench.LoadApplication(bad).Success;
            bad.Functions[0].InitialModelValue=72; bad.Functions[1].InitialModelValue=.5;
            bool digital = !bench.LoadApplication(bad).Success;
            bad.Functions[1].InitialModelValue=0;
            bad.Ports.Add(new(){Name="Duplicate",Direction="In",Variable="ACC/SetSpeed"});
            bad.Functions.Add(new(){Name="Duplicate",Type="Voltage In",Direction="In",ModelPort="Duplicate",SimulatedIo=true});
            bool duplicate = !bench.LoadApplication(bad).Success;
            bench.Reset();
            bool failedBuildPreserves = Math.Abs(bench.Variables.Read("ACC/SetSpeed")-100)<1e-8;
            return (built && initialized && radarHeld && editable && stale && reset && persisted && strict && conflict && range && digital && duplicate && failedBuildPreserves,
                $"built={built}; init={initialized}; radar={radarHeld}; online edit={editable}; stale={stale}; reset={reset}; persisted={persisted}; strict={strict}; conflict={conflict}; range={range}; bool={digital}; duplicate={duplicate}; atomic={failedBuildPreserves}");
        });
        Test("CFG-SIMIO-RADAR-137", "Simulated radar input respects scenario sensor faults and recovers the requested value", () =>
        {
            var b = new Bench();
            var app = SignalChainProject.Blank("Radar simulation");
            app.Ports.Add(new(){Name="Radar",Direction="In",DataType="bool",Variable=Bench.RadarValidityInput});
            app.Functions.Add(new(){Name="Radar source",Type="Digital In",Direction="In",ModelPort="Radar",SimulatedIo=true,InitialModelValue=1});
            bool built=b.LoadApplication(app).Success;
            b.LoadScenario(ScenarioLibrary.BuiltIn().Single(s=>s.Name=="Radar dropout"));
            b.Run(4);
            bool healthy=b.Model.Current.RadarValid;
            b.Run(2);
            bool dropped=!b.Model.Current.RadarValid && b.Model.Current.Mode==Simulation.ModeRadarLost &&
                b.Variables.Read(Bench.RadarValidityInput)==0;
            b.Variables.Write(Bench.RadarValidityInput,1);
            b.Step();
            bool faultWins=!b.Model.Current.RadarValid;
            b.Run(2.98);
            bool recovered=b.Model.Current.RadarValid;
            b.Variables.Write(Bench.RadarValidityInput,0);
            b.Step();
            bool disabled=!b.Model.Current.RadarValid;
            b.RadarSensorOk=false;
            b.Variables.Write(Bench.RadarValidityInput,1);
            b.Step();
            bool manualFault=!b.Model.Current.RadarValid;
            b.RadarSensorOk=true;
            b.Step();
            bool manualRecovery=b.Model.Current.RadarValid;
            b.Reset();
            bool reset=b.Variables.Read(Bench.RadarValidityInput)==1;
            return (built&&healthy&&dropped&&faultWins&&recovered&&disabled&&manualFault&&manualRecovery&&reset,
                $"built={built}; healthy={healthy}; dropout={dropped}; fault precedence={faultWins}; recovered={recovered}; command zero={disabled}; manual fault={manualFault}; manual recovery={manualRecovery}; reset={reset}");
        });
        Test("CFG-WIRING-001", "Virtual wiring list describes assigned routes, unmapped pins, simulation-only I/O and rejects conflicts", () =>
        {
            var b = new Bench(); var cfg = SignalChainProject.Default();
            cfg.Devices.Add(new(){Name="=Fixture, \"A\"", Pins=["Spare"]});
            cfg.Functions.Add(new(){Name="Observe",Type="Voltage Out",Direction="Out",ModelPort="EgoSpeed_Out",SimulatedIo=true});
            string csv = cfg.ExportWiringList(b.Variables);
            bool mapped = csv.Contains("\"Radar ECU\",\"CAN_H\",\"Chassis CAN\"") && csv.Contains("\"VCAN 1\",\"RadarValid_In\",\"ACC/RadarValidIn\"");
            bool unused = csv.Contains("\"Unassigned pin\",\"Radar ECU\",\"CAN_L\"");
            bool escaped = csv.Contains("\"'=Fixture, \"\"A\"\"\",\"Spare\"");
            bool simulated = csv.Contains("\"Simulation only\",\"\",\"\",\"Observe\"") && csv.Contains("\"EgoSpeed_Out\",\"Plant/EgoSpeed\"");
            var copy = SignalChainProject.FromJson(cfg.ToJson());
            bool stable = copy.ExportWiringList(b.Variables) == csv;
            cfg.Functions[0].Resource="Nonexistent";
            bool rejected = Throws<InvalidOperationException>(() => cfg.ExportWiringList(b.Variables));
            return (mapped && unused && escaped && simulated && stable && rejected,
                $"mapped={mapped}; unassigned={unused}; escaped={escaped}; simulation={simulated}; reopen={stable}; conflict rejected={rejected}");
        });
        Test("CFG-002", "Default signal chain has no conflicts and builds", () =>
        {
            var chain = SignalChainProject.Default(); var b = new Bench();
            var conflicts = chain.Validate(b.Variables); var build = chain.Build(b.Variables);
            return (!conflicts.Any(c => c.Severity is "Error" or "Warning") && build.Success, $"{conflicts.Count} info; {build.ApplicationFile}");
        });
        Test("CFG-004", "Virtual application CAN model inputs obey compiled signal-chain connectivity", () =>
        {
            var config = SignalChainProject.Default();
            var live = new Bench();
            var loaded = live.LoadApplication(config);
            bool connected = loaded.Success && live.HasLoadedApplication &&
                live.LoadedCanInputs.Contains(Bench.RadarValidityInput) &&
                live.ApplicationName == config.ApplicationName;
            // Editing the user-facing project must not hot-patch a loaded application.
            config.Functions[0].ModelPort = "";
            live.Bus.Overrides["RDR_Object/RDR_ObjValid"] = 0;
            live.Run(0.04);
            bool immutableRuntime = live.Model.RadarValid == false &&
                live.Bus.Trace.Any(f => f.Name == "RDR_Object");
            // An unconnected CAN function must NOT drive the ECU even if the
            // bus DBC and BusToModel mapping still contain that variable.
            var disconnected = SignalChainProject.Default();
            disconnected.Functions[0].ModelPort = "";
            var separate = new Bench();
            var buildDisconnected = separate.LoadApplication(disconnected);
            separate.Bus.Overrides["RDR_Object/RDR_ObjValid"] = 0;
            separate.Run(0.04);
            bool isolated = buildDisconnected.Success && separate.HasLoadedApplication &&
                separate.LoadedCanInputs.Count == 0 && separate.Model.RadarValid &&
                separate.Bus.Trace.Any(f => f.Name == "RDR_Object");
            return (connected && immutableRuntime && isolated,
                $"loaded={connected}; snapshot={immutableRuntime}; disconnected={isolated}; inputPaths={separate.LoadedCanInputs.Count}");
        });
        Test("CFG-ROUTE-005", "Strict application gates CAN model output routes and preserves the build snapshot", () =>
        {
            var config = SignalChainProject.Blank("Strict output");
            var b = new Bench(); config.InstalledBoards.Add("CAN");
            config.PutDevice(null, "ECU", ["CAN_H","CAN_L"]);
            config.PutPort(null, new ModelPort { Name="SetSpeedOut", Direction="Out", Variable="ACC/SetSpeed" }, b.Variables);
            bool build1 = b.LoadApplication(config).Success;
            b.Variables.Write("ACC/SetSpeed",130); b.Step();
            double Decode() => CanCodec.Decode(b.Bus.LatestFrame("ACC_Status")!.Data, b.Bus.ResolveSignal("ACC_Status/ACC_SetSpeed")!);
            bool disconnected = Decode()==0;
            config.Functions.Add(new FunctionBlock { Name="Status", Type="CAN", Direction="Out", Resource="VCAN 1", DevicePin="ECU/CAN_H", ModelPort="SetSpeedOut" });
            b.Run(.1); bool unchanged = Decode()==0;
            bool build2 = b.LoadApplication(config).Success;
            b.Variables.Write("ACC/SetSpeed",130); b.Step(); bool connected = Decode()==130 && b.LoadedCanOutputs.Contains("ACC/SetSpeed");
            var topo = SignalChainProject.Blank("Topology"); topo.ImportVirtualTopology(config.ExportVirtualTopology());
            bool roundTrip = topo.InstalledBoards.SequenceEqual(config.InstalledBoards);
            bool rejected = false; try { topo.ImportVirtualTopology("{\"Format\":\"other\",\"Version\":1,\"Boards\":[]}"); } catch (InvalidDataException) { rejected = true; }
            return (build1 && build2 && disconnected && unchanged && connected && roundTrip && rejected, $"disconnected={disconnected}; immutable={unchanged}; connected={connected}; topology={roundTrip}; rejected={rejected}");
        });
        Test("AUT-LIVE-001", "Online and offline radar timeout verdicts agree; shared measurement captures transitions", () =>
        {
            var b = new Bench(); var config = SignalChainProject.Default();
            b.LoadApplication(config); b.Run(0.06);
            var seq = SequenceRunner.BuiltIn().Single(s => s.Name == "TC_BUS_RadarTimeout");
            var offline = SequenceRunner.Run(seq, application: config);
            int resetCount = 0, steps = 0;
            var live = SequenceRunner.RunOnPlatformAsync(seq, b, config, ScenarioLibrary.BuiltIn(), update: loaded =>
            {
                if (loaded)
                {
                    resetCount++;
                    b.Recorder.Channels.Clear(); b.Recorder.Channels.Add("ACC/Mode");
                    b.Recorder.Downsample = 1; b.Recorder.Start();
                }
                else steps++;
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
            var measurement = b.Recorder.Stop();
            var modeIndex = live.Capture.Channels.ToList().FindIndex(x => x.Path == "ACC/Mode");
            bool same = live.Verdict == Verdict.Passed && offline.Verdict == live.Verdict &&
                Math.Abs(offline.VirtualDuration - live.VirtualDuration) < 1e-8 &&
                live.Blocks.Select(x => (x.Index, x.Verdict, x.Time)).SequenceEqual(offline.Blocks.Select(x => (x.Index, x.Verdict, x.Time)));
            bool visible = modeIndex >= 0 && measurement.SampleCount == steps + 1 &&
                live.Capture.Time.SequenceEqual(measurement.Time) &&
                live.Capture.Values[modeIndex].SequenceEqual(measurement.Values[0]) &&
                measurement.Values[0].Contains(3) && measurement.Values[0][^1] != 3;
            return (same && visible && resetCount == 1 && live.InitialPlatformTime == .06,
                $"same verdict/times={same}; shared samples={measurement.SampleCount}; reset count={resetCount}; same capture={visible}");
        });
        Test("AUT-LIVE-002", "Aborted online run retains evidence and stops advancing virtual time", () =>
        {
            var b = new Bench(); var config = SignalChainProject.Default(); b.LoadApplication(config);
            using var cancel = new CancellationTokenSource();
            var seq = SequenceRunner.BuiltIn().Single(s => s.Name == "TC_BUS_RadarTimeout");
            var result = SequenceRunner.RunOnPlatformAsync(seq, b, config, ScenarioLibrary.BuiltIn(),
                update: loaded => { if (!loaded && b.Time >= .1 - 1e-9) cancel.Cancel(); return Task.CompletedTask; },
                cancellationToken: cancel.Token).GetAwaiter().GetResult();
            bool pass = result.Verdict == Verdict.Aborted && Math.Abs(b.Time - .1) < 1e-8 &&
                result.Capture.SampleCount == 6 && result.Blocks.Last().Evidence.Contains("aborted") &&
                SequenceRunner.HtmlReport([result]).Contains("Aborted");
            return (pass, $"verdict={result.Verdict}; t={b.Time:F2}; samples={result.Capture.SampleCount}");
        });
        Test("AUT-LIVE-003", "Online run requires explicit scenario download before altering the shared platform", () =>
        {
            var b = new Bench(); var config = SignalChainProject.Default(); b.LoadApplication(config); b.Run(.04);
            var seq = new TestSequence { Name = "Invalid live sequence", Blocks = { new() { Kind = BlockKind.Wait, Time = 1 } } };
            var r = SequenceRunner.RunOnPlatformAsync(seq, b, config, ScenarioLibrary.BuiltIn()).GetAwaiter().GetResult();
            return (r.Verdict == Verdict.Error && Math.Abs(b.Time - .04) < 1e-8 && r.Capture.SampleCount == 0,
                $"verdict={r.Verdict}; original time={b.Time:F2}");
        });
        Test("AUT-LOADED-001", "Automation verdict and evidence match the compiled application", () =>
        {
            var connected = SignalChainProject.Default();
            var disconnected = SignalChainProject.Default();
            disconnected.Functions[0].ModelPort = "";
            var bus = new Bench().Bus;
            bus.Overrides["RDR_Object/RDR_ObjValid"] = 0;
            var sequence = new TestSequence { Name = "Compiled radar route", Blocks = {
                new() { Kind = BlockKind.WaitUntil, Variable = "ACC/Mode", Operator = "==", Value = 3, Time = 0.20 }
            }};
            var pass = SequenceRunner.Run(sequence, projectBus: bus, includeLiveBusManipulations: true, application: connected);
            var fail = SequenceRunner.Run(sequence, projectBus: bus, includeLiveBusManipulations: true, application: disconnected);
            var offline = SequenceRunner.Run(sequence, projectBus: bus, includeLiveBusManipulations: true);
            var report = SequenceRunner.HtmlReport(new[] { pass, fail, offline });
            bool ok = pass.Verdict == Verdict.Passed && fail.Verdict == Verdict.Failed &&
                pass.ApplicationBuildSha256 == SequenceRunner.ApplicationBuildFingerprint(connected, bus) &&
                fail.ApplicationBuildSha256 != pass.ApplicationBuildSha256 &&
                offline.ApplicationBuildSha256 is null && report.Contains(pass.ApplicationBuildSha256!) &&
                report.Contains(connected.ApplicationName) && report.Contains("Standalone offline");
            return (ok, $"connected={pass.Verdict}; disconnected={fail.Verdict}; standalone={offline.Verdict}; distinct build evidence={ok}");
        });
        Test("CFG-HOTPATH-001", "Loaded application checks allocate no memory and detect editor changes", () =>
        {
            var config = SignalChainProject.Default();
            var bus = new VirtualCanBus(DbcDatabase.Parse(DbcDatabase.SampleDbc + "\nCM_ \"" + new string('x', 1_300_000) + "\";\n"), VirtualCanBus.DefaultMappings());
            var snapshot = new ApplicationConfigurationSnapshot(config, bus);
            bool same = true;
            for (int i = 0; i < 100; i++) same &= snapshot.Matches(config, bus);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) same &= snapshot.Matches(config, bus);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            var original = bus.Mappings[0];
            bus.Mappings[0] = original with { TimeoutSubstitute = 1 };
            bool mapping = !snapshot.Matches(config, bus);
            bus.Mappings[0] = original;
            config.Functions[0].ModelPort = "";
            bool function = !snapshot.Matches(config, bus);
            config.Functions[0].ModelPort = "RadarValid_In";
            config.ObserverTasks.Add(new("Fast", 10, 0));
            bool task = !snapshot.Matches(config, bus);
            config.ObserverTasks.Clear();
            bus.ConfigureAliveCounters([]);
            bool counter = !snapshot.Matches(config, bus);
            bus.ConfigureAliveCounters(null);
            bus.Overrides["RDR_Object/RDR_ObjValid"] = 0;
            bool transient = snapshot.Matches(config, bus);
            bus.Load(DbcDatabase.Parse(DbcDatabase.SampleDbc), VirtualCanBus.DefaultMappings());
            bool matrix = !snapshot.Matches(config, bus);
            return (same && allocated == 0 && mapping && function && task && counter && transient && matrix,
                $"1,000 checks: {allocated} allocated bytes; mapping={mapping}; function={function}; task={task}; counter={counter}; matrix={matrix}; transient excluded={transient}");
        });
        Test("TIMING-LAB-001", "Nominal multi-rate CPU releases and deadline analysis", () =>
        {
            var a = VirtualTimingLab.Run(VirtualTimingLab.Sample(), 1000);
            var b = VirtualTimingLab.Run(VirtualTimingLab.Sample(), 1000);
            bool pass = a.Tasks.Select(t => t.Jobs).SequenceEqual(new[] { 1000, 100, 50 }) &&
                a.Tasks.All(t => t.DeadlineMisses == 0) && a.Tasks.SequenceEqual(b.Tasks) &&
                Math.Abs(a.OfferedUtilization - .135) < 1e-12;
            return (pass, $"jobs={string.Join(",", a.Tasks.Select(t => t.Jobs))}; load={a.OfferedUtilization:P1}; deterministic={pass}");
        });
        Test("TIMING-LAB-002", "Overload and non-preemptive blocking produce measurable virtual deadline misses", () =>
        {
            var overloaded = VirtualTimingLab.Run(VirtualTimingLab.Sample(true), 1000);
            var blocking = VirtualTimingLab.Run([new("Fast", 1, 1-1, 100), new("Slow", 20, 0, 2200)], 5);
            var fast = blocking.Tasks[0];
            bool pass = overloaded.OfferedUtilization > 1 && overloaded.Tasks.Sum(t => t.DeadlineMisses) > 0 &&
                fast.DeadlineMisses > 0 && fast.MaxStartDelayUs == 1300 && fast.MaxResponseUs == 1400;
            return (pass, $"overloaded misses={overloaded.Tasks.Sum(t => t.DeadlineMisses)}; blocking delay={fast.MaxStartDelayUs}; response={fast.MaxResponseUs}");
        });
        Test("TIMING-LAB-003", "Timing lab rejects invalid task declarations and uses half-open horizon", () =>
        {
            bool invalid = false;
            try { VirtualTimingLab.Run([new("Bad", 10, 10, 100)], 100); }
            catch (ArgumentException) { invalid = true; }
            var run = VirtualTimingLab.Run([new("Offset", 10, 5, 100)], 5);
            return (invalid && run.Tasks[0].Jobs == 0 && run.LastCompletionUs == 0,
                $"invalid={invalid}; excluded endpoint={run.Tasks[0].Jobs == 0}");
        });
        Test("PLOT-QUALITY-001", "Display raster keeps invalid samples distinct from genuine zero and recovery", () =>
        {
            var b = new Bench(); b.ApplyCalculatedVariables([new("VoltageRatio","1/([Vehicle/Input/SupplyVoltage]-7)")]);
            var plot = new VirtualPlotBuffer(b.Variables, ["Calculated/VoltageRatio"]);
            plot.Sample(0); b.Variables.Write("Vehicle/Input/SupplyVoltage",7); b.Step(); plot.Sample(b.Time);
            b.Variables.Write("Vehicle/Input/SupplyVoltage",8); b.Step(); plot.Sample(b.Time);
            var points = plot.Points;
            bool ok = points.Count == 3 && double.IsFinite(points[0].V[0]) && double.IsNaN(points[1].V[0]) && points[2].V[0] == 1;
            return (ok, $"samples={points.Count}; invalid gap retained={ok}");
        });
        Test("PLOT-TRIG-001", "Display captures a 40 ms pulse, one second pre-trigger, single-shot hold independent of recorder", () =>
        {
            var b = new Bench();
            var plot = new VirtualPlotBuffer(b.Variables, ["ACC/SetSpeed"], 20,
                new("ACC/SetSpeed", ">=", 100, RecorderTriggerMode.Rising, 1));
            b.Variables.Write("ACC/SetSpeed", 80);
            plot.Sample(b.Time);
            b.Recorder.Channels.Clear(); b.Recorder.Channels.Add("ACC/SetSpeed");
            b.Recorder.Start();
            for (int i = 1; i <= 650; i++)
            {
                if (i == 101 || i == 601) b.Variables.Write("ACC/SetSpeed", 120);
                if (i == 103 || i == 603) b.Variables.Write("ACC/SetSpeed", 80);
                b.Step(); plot.Sample(b.Time);
            }
            bool independent = b.Recorder.IsRecording && b.Recorder.SampleCount == 651;
            var captured = b.Recorder.Stop();
            bool pass = plot.Frozen && Math.Abs(plot.TriggerTime!.Value - 2.02) < 1e-8 &&
                Math.Abs(plot.Points[0].T - 1.02) < 1e-8 && plot.Points.Count(p => p.V[0] > 100) == 2 &&
                independent && captured.SampleCount == 651;
            return (pass, $"trigger={plot.TriggerTime:F2}; pre={plot.Points[0].T:F2}; pulse samples={plot.Points.Count(p => p.V[0] > 100)}; recorder independent={independent}");
        });
        Test("PLOT-TRIG-002", "Repeat mode catches off-raster edges and re-arms after completed sweep", () =>
        {
            var b = new Bench();
            var plot = new VirtualPlotBuffer(b.Variables, ["ACC/SetSpeed"], 500,
                new("ACC/SetSpeed", ">=", 100, RecorderTriggerMode.Rising, 1, true));
            b.Variables.Write("ACC/SetSpeed", 80); plot.Sample(0);
            for (int i = 1; i <= 1150; i++)
            {
                if (i == 101 || i == 601) b.Variables.Write("ACC/SetSpeed", 120);
                if (i == 103 || i == 603) b.Variables.Write("ACC/SetSpeed", 80);
                b.Step(); plot.Sample(b.Time);
            }
            bool pass = plot.Frozen && Math.Abs(plot.TriggerTime!.Value - 12.02) < 1e-8 &&
                plot.Points.Any(p => Math.Abs(p.T - 12.02) < 1e-8 && Math.Abs(p.V[0] - 120) < 1e-8) &&
                plot.Points.Count < 30 && !b.Recorder.IsRecording && b.Recorder.Last is null;
            string evidence = $"latest={plot.TriggerTime:F2}; frozen={plot.Frozen}; samples={plot.Points.Count}; pulse={plot.Points.Any(p => Math.Abs(p.T - 12.02) < 1e-8 && Math.Abs(p.V[0] - 120) < 1e-8)}; recorder idle={!b.Recorder.IsRecording && b.Recorder.Last is null}";
            plot.Reset(); plot.Sample(b.Time);
            return (pass && plot.TriggerTime is null && !plot.Frozen,
                $"{evidence}; reset armed={plot.TriggerTime is null}");
        });
        Test("PLOT-TRIG-003", "Display falling/level trigger and project settings round trip", () =>
        {
            var b = new Bench(); b.Variables.Write("ACC/SetSpeed", 120);
            var settings = new PlotTriggerSettings("ACC/SetSpeed", ">=", 100, RecorderTriggerMode.Falling, 1, true);
            var falling = new VirtualPlotBuffer(b.Variables, ["ACC/SetSpeed"], 100, settings);
            var level = new VirtualPlotBuffer(b.Variables, ["ACC/SetSpeed"], 100, settings with { Mode = RecorderTriggerMode.Level });
            falling.Sample(0); level.Sample(0);
            b.Variables.Write("ACC/SetSpeed", 80); b.Step(); falling.Sample(b.Time);
            var project = new HilProject();
            project.Layout.Add(new("Time Plotter", ["ACC/SetSpeed"], PlotRasterMs: 100, PlotTrigger: settings));
            var saved = HilProject.FromJson(project.ToJson()).Layout.Last();
            bool pass = level.TriggerTime == 0 && Math.Abs(falling.TriggerTime!.Value - .02) < 1e-8 &&
                saved.PlotRasterMs == 100 && saved.PlotTrigger == settings;
            return (pass, $"level={level.TriggerTime}; falling={falling.TriggerTime}; round trip={saved.PlotTrigger == settings}");
        });
        Test("AUT-EES-001", "Virtual electrical fault blocks execute on compiled pins, reject unconnected routes and recover", () =>
        {
            var config=SignalChainProject.Default();
            var s=new TestSequence { Name="Virtual electrical fault training", Blocks = {
                new() { Kind=BlockKind.LoadScenario, Text=ScenarioLibrary.Default.Name },
                new() { Kind=BlockKind.Write, Variable="ACC/SetSpeed", Value=80 },
                new() { Kind=BlockKind.SetPinFault, Variable="$PotFault", Value=1 },
                new() { Kind=BlockKind.Wait, Time=.02 },
                new() { Kind=BlockKind.Check, Variable="ACC/SetSpeed", Operator="==", Value=0 },
                new() { Kind=BlockKind.SetPinFault, Variable="$PotFault", Value=3 },
                new() { Kind=BlockKind.Wait, Time=.02 },
                new() { Kind=BlockKind.Check, Variable="ACC/SetSpeed", Operator="==", Value=216 },
                new() { Kind=BlockKind.SetPinFault, Variable="$PotFault", Value=0 },
                new() { Kind=BlockKind.Wait, Time=.02 },
                new() { Kind=BlockKind.Check, Variable="ACC/SetSpeed", Operator="==", Value=80 } } };
            var aliases=new Dictionary<string,string> { ["PotFault"]="IO/AI1/Fault" };
            var offline=SequenceRunner.Run(s,application:config,variableAliases:aliases);
            var live=new Bench(); live.LoadApplication(config);
            var online=SequenceRunner.RunOnPlatformAsync(s,live,config,ScenarioLibrary.BuiltIn(),aliases).GetAwaiter().GetResult();
            var disconnected=SequenceRunner.Run(s,application:SignalChainProject.Blank("Disconnected"),variableAliases:aliases);
            bool rejects=SequenceRunner.ValidateBlock(new TestBlock {Kind=BlockKind.SetPinFault,Variable="ACC/SetSpeed",Value=1},live.Variables)!=null && SequenceRunner.ValidateBlock(new TestBlock {Kind=BlockKind.SetPinFault,Variable="IO/AI1/Fault",Value=1.5},live.Variables)!=null;
            bool recovery=live.Variables.Read("IO/AI1/Fault")==0 && live.Variables.Read("ACC/SetSpeed")==80;
            bool report=SequenceRunner.HtmlReport([online]).Contains("OpenCircuit") && SequenceRunner.HtmlReport([online]).Contains("ShortToSupply");
            return (offline.Verdict==Verdict.Passed && online.Verdict==Verdict.Passed && disconnected.Verdict==Verdict.Error && rejects && recovery && report,$"offline={offline.Verdict}; online={online.Verdict}; disconnected={disconnected.Verdict}; invalid={rejects}; recovery={recovery}; report={report}");
        });
        Test("AUT-EES-ERROR-ABORT", "Online electrical error and cancellation report latched pins; explicit cleanup clears them", () =>
        {
            var cfg = SignalChainProject.Default();
            TestBlock Load() => new(){Kind=BlockKind.LoadScenario,Text=ScenarioLibrary.Default.Name};
            TestBlock Fault(int value) => new(){Kind=BlockKind.SetPinFault,Variable="$Pin",Value=value};
            TestBlock Error() => new(){Kind=BlockKind.Write,Variable="Parameters/TimeGapFactor/X1",Value=0};
            var aliases = new Dictionary<string,string>{{"Pin","IO/AI1/Fault"}};
            var b = new Bench(); b.LoadApplication(cfg);
            var error = SequenceRunner.RunOnPlatformAsync(new TestSequence{Name="error",Blocks={Load(),Fault(1),new(){Kind=BlockKind.Wait,Time=.02},Error(),Fault(0)}},b,cfg,ScenarioLibrary.BuiltIn(),aliases).GetAwaiter().GetResult();
            bool warned = error.Verdict==Verdict.Error && b.Variables.Read("IO/AI1/Fault")==1 && error.ResidualElectricalFaults.Count==1 &&
                SequenceRunner.HtmlReport([error]).Contains("Electrical fault still active: IO/AI1/Fault");
            using var cts = new CancellationTokenSource();
            var abort = SequenceRunner.RunOnPlatformAsync(new TestSequence{Name="abort",Blocks={Load(),Fault(3),new(){Kind=BlockKind.Wait,Time=.1},Fault(0)}},b,cfg,ScenarioLibrary.BuiltIn(),aliases,
                update: loaded=>{if(!loaded)cts.Cancel();return Task.CompletedTask;},cancellationToken:cts.Token).GetAwaiter().GetResult();
            bool aborted = abort.Verdict==Verdict.Aborted && b.Variables.Read("IO/AI1/Fault")==3 && abort.ResidualElectricalFaults.Count==1 &&
                SequenceRunner.HtmlReport([abort]).Contains("Electrical fault still active: IO/AI1/Fault");
            var cleanup = SequenceRunner.RunOnPlatformAsync(new TestSequence{Name="cleanup",Blocks={
                Load(),new(){Kind=BlockKind.Step,Text="Stimulus"},Fault(1),Error(),new(){Kind=BlockKind.Step,Text="Cleanup"},Fault(0),new(){Kind=BlockKind.Wait,Time=.02}}},b,cfg,ScenarioLibrary.BuiltIn(),aliases).GetAwaiter().GetResult();
            bool cleared = cleanup.Verdict==Verdict.Error && b.Variables.Read("IO/AI1/Fault")==0 && cleanup.ResidualElectricalFaults.Count==0;
            return (warned && aborted && cleared,$"error warning={warned}; abort warning={aborted}; explicit cleanup={cleared}");
        });
        Test("AUT-CALC-APP-001", "Offline compilation installs calculated monitor variables before loading the application", () =>
        {
            var cfg=SignalChainProject.Default(); cfg.ObserverTasks.Add(new("CalculatedSpeed",5,0,"Calculated/Copy"));
            var s=new TestSequence {Name="Calculated observer", Blocks={new(){Kind=BlockKind.Write,Variable="ACC/SetSpeed",Value=80},new(){Kind=BlockKind.Wait,Time=.02},new(){Kind=BlockKind.Check,Variable="Calculated/Copy",Operator="==",Value=80}}};
            var result=SequenceRunner.Run(s,application:cfg,calculatedVariables:[new("Copy","[ACC/SetSpeed]")]);
            return (result.Verdict==Verdict.Passed,$"offline={result.Verdict}");
        });
        Test("IO-LAB-001", "Compiled analog input scales virtual voltage and models faults and recovery", () =>
        {
            var b = new Bench(); var c = SignalChainProject.Default();
            var built = b.LoadApplication(c);
            b.Variables.Write("IO/AI1/Stimulus", 2.5);
            b.Variables.Write("IO/AI1/Override", 1);
            b.Step();
            bool nominal = b.Variables.Read("ACC/SetSpeed") == 108 && b.Variables.Read("IO/AI1/Value") == 2.5;
            b.Variables.Write("IO/AI1/Fault", 1); b.Step();
            bool open = b.Variables.Read("ACC/SetSpeed") == 0;
            b.Variables.Write("IO/AI1/Fault", 3); b.Step();
            bool supply = b.Variables.Read("ACC/SetSpeed") == 216;
            b.Variables.Write("IO/AI1/Fault", 0); b.Step();
            bool recovery = b.Variables.Read("ACC/SetSpeed") == 108;
            b.Reset();
            bool reset = b.Variables.Read("IO/AI1/Override") == 0 && b.Variables.Read("IO/AI1/Fault") == 0;
            return (built.Success && nominal && open && supply && recovery && reset,
                $"nominal={nominal}; open={open}; supply={supply}; recovery={recovery}; reset={reset}");
        });
        Test("IO-LAB-002", "Digital output follows the model, fault stays on pin and rebuild disconnects", () =>
        {
            var b = new Bench(); var c = SignalChainProject.Default();
            c.Ports.Single(p => p.Name == "AebActive_Out").Variable = "Environment/RadarSensorOk";
            var built = b.LoadApplication(c); b.Step();
            bool nominal = b.Variables.Read("IO/DO1/Connected") == 1 && b.Variables.Read("IO/DO1/Value") == 1;
            b.Variables.Write("IO/DO1/Fault", 2); b.Step();
            bool isolated = b.Variables.Read("IO/DO1/Value") == 0 && b.Variables.Read("Environment/RadarSensorOk") == 1;
            c.Functions.Single(f => f.Resource == "DO 1").ModelPort = "";
            b.Step();
            bool snapshot = b.Variables.Read("IO/DO1/Connected") == 1;
            bool rebuild = b.LoadApplication(c).Success && b.Variables.Read("IO/DO1/Connected") == 0;
            b.UnloadApplication();
            bool unload = b.Variables.Read("IO/AI1/Connected") == 0;
            return (built.Success && nominal && isolated && snapshot && rebuild && unload,
                $"nominal={nominal}; isolated={isolated}; snapshot={snapshot}; rebuild={rebuild}; unload={unload}");
        });
        Test("IO-LAB-003", "Virtual rack values share recorder timestamps and reject recursive routing", () =>
        {
            var b = new Bench(); var c = SignalChainProject.Default(); b.LoadApplication(c);
            b.Recorder.Channels.Clear(); b.Recorder.Channels.AddRange(["IO/AI1/Value", "ACC/SetSpeed"]);
            b.Recorder.Start(); b.Variables.Write("IO/AI1/Stimulus", 1.25); b.Variables.Write("IO/AI1/Override", 1); b.Step();
            var captured = b.Recorder.Stop();
            bool synchronous = captured.SampleCount == 2 && captured.Values[0][1] == 1.25 && captured.Values[1][1] == 54;
            c.Ports.Single(p => p.Name == "SetSpeed_In").Variable = "IO/AI1/Stimulus";
            bool rejected = !b.LoadApplication(c).Success;
            return (synchronous && rejected, $"synchronous={synchronous}; invalid route rejected={rejected}");
        });
        Test("CFG-005", "Failed build leaves loaded routing intact; project switch unloads prior application", () =>
        {
            var bench = new Bench();
            var project = new HilProject();
            project.ApplyTo(bench);
            bool notInitiallyLoaded = !bench.HasLoadedApplication;
            var good = bench.LoadApplication(project.Configuration);
            var compiled = bench.LoadedCanInputs.ToArray();
            var broken = SignalChainProject.Default();
            broken.Functions[2].Resource = "DO 1";
            var bad = bench.LoadApplication(broken);
            bool failedSafely = good.Success && !bad.Success && bench.HasLoadedApplication &&
                bench.LoadedCanInputs.SequenceEqual(compiled) &&
                bench.ApplicationName == project.Configuration.ApplicationName;
            new HilProject { Name = "Changed configuration" }.ApplyTo(bench);
            bool resetOnProject = !bench.HasLoadedApplication;
            return (notInitiallyLoaded && failedSafely && resetOnProject,
                $"initialUnloaded={notInitiallyLoaded}; failurePreservesOld={failedSafely}; switchInvalidates={resetOnProject}");
        });
        Test("CFG-003", "Conflicts block the build (resource clash, direction mismatch)", () =>
        {
            var chain = SignalChainProject.Default();
            chain.Functions[2].Resource = "AI 1";
            chain.Functions.Add(new FunctionBlock { Name = "Extra AI", Type = "Voltage In", Direction = "In", Resource = "AI 1", ModelPort = "AccelRequest_Out", DevicePin = "Driver controls/Main_Switch" });
            var conflicts = chain.Validate(new Bench().Variables);
            bool clash = conflicts.Any(c => c.Message.Contains("several functions", StringComparison.Ordinal));
            bool dir = conflicts.Any(c => c.Message.StartsWith("Direction mismatch", StringComparison.Ordinal));
            return (clash && dir && !chain.Build(new Bench().Variables).Success, $"{conflicts.Count(c => c.Severity == "Error")} errors");
        });
        Test("PRJ-001", "Project file round trip and apply to platform", () =>
        {
            var p = new HilProject { ActiveScenario = "Cut-in" };
            p.Calibration = p.Calibration with { TimeGap = 2 };
            var json = p.ToJson(); var back = HilProject.FromJson(json);
            var b = new Bench(); back.ApplyTo(b);
            return (back.ToJson() == json && b.Scenario.Name == "Cut-in" && b.Model.Parameters.TimeGap == 2 && b.Model.Traffic.Count == 1,
                $"{json.Length} chars; scenario={b.Scenario.Name}");
        });
    }

    static ScenarioDefinition Scenario(string name) => ScenarioLibrary.BuiltIn().First(s => s.Name == name);

    static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; } catch (T) { return true; }
    }

    static int IndexOf(byte[] data, byte[] pattern)
    {
        for (int i = 0; i <= data.Length - pattern.Length; i++)
        {
            int j = 0;
            while (j < pattern.Length && data[i + j] == pattern[j]) j++;
            if (j == pattern.Length) return i;
        }
        return -1;
    }
}
