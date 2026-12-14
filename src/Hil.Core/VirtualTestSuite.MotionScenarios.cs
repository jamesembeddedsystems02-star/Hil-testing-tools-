namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddMotionScenarioTests(Action<string, string, Func<(bool, string)>> test)
    {
        static (Bench Bench, Sample[] Samples) Run(string name)
        {
            var scenario = ScenarioLibrary.BuiltIn().Single(s => s.Name == name);
            var bench = new Bench();
            bench.LoadScenario(ScenarioDefinition.FromJson(ScenarioDefinition.ToJson(scenario)));
            var samples = new Sample[(int)Math.Round(scenario.Duration / Simulation.StepSeconds)];
            for (int i = 0; i < samples.Length; i++) samples[i] = bench.Step();
            return (bench, samples);
        }

        test("SCN-GAP-01", "Conditional lead braking waits for a measured gap and re-arms on reset", () =>
        {
            var s = new ScenarioDefinition { Initial = new(20, 10, 50, 20), LeadProfile =
                { new SpeedSegment(0.2, 0, 4) { StartWhenGapAtMost = 45 } } };
            s = ScenarioDefinition.FromJson(ScenarioDefinition.ToJson(s));
            var b = new Bench();
            b.LoadScenario(s);
            b.Run(0.2);
            bool waited = Math.Abs(b.Model.LeadSpeed - 10) < 1e-8 && !b.Events.Entries.Any(e => e.Kind == "LeadGapConditionTriggered");
            b.Run(1);
            var first = b.Events.Entries.SingleOrDefault(e => e.Kind == "LeadGapConditionTriggered");
            bool fired = first != null && first.VirtualTime > 0.2 && first.Value <= 45 && b.Model.LeadSpeed < 10;
            b.Reset();
            b.Run(1.2);
            var repeated = b.Events.Entries.SingleOrDefault(e => e.Kind == "LeadGapConditionTriggered");
            return (waited && fired && first == repeated
                && s.LeadProfile[0].StartWhenGapAtMost == 45 && s.ActiveSegment(1) == null,
                $"waited={waited}; triggered={first?.VirtualTime:F2}s at {first?.Value:F3}m; repeat={first == repeated}");
        });
        test("SCN-GAP-02", "A released gap condition stays active as the gap opens", () =>
        {
            var b = new Bench();
            var s = new ScenarioDefinition { Initial = new(0, 5, 5, 0), LeadProfile =
                { new SpeedSegment(0, 36, 2) { StartWhenGapAtMost = 5 } } };
            b.LoadScenario(s);
            b.Run(1);
            bool latched = b.Model.Current.Gap > 5 && b.Model.LeadSpeed > 6.9 &&
                b.Events.Entries.Count(e => e.Kind == "LeadGapConditionTriggered") == 1;
            s.LeadProfile[0] = s.LeadProfile[0] with { StartWhenGapAtMost = -1 };
            bool rejects = Throws<ArgumentOutOfRangeException>(() => s.Validate());
            return (latched && rejects, $"gap={b.Model.Current.Gap:F2}m; speed={b.Model.LeadSpeed:F2}m/s; invalid threshold rejected={rejects}");
        });
        test("TC-SCN-07", "Sweep lead ramp rate independently without modifying the scenario", () =>
        {
            var scenario = ScenarioLibrary.BuiltIn().Single(s => s.Name == "Lead vehicle brakes");
            scenario.Duration = 7;
            var before = ScenarioDefinition.ToJson(scenario);
            var result = ScenarioSweep.Run(scenario, 1, 5, 3);
            var repeated = ScenarioSweep.Run(scenario, 1, 5, 3);
            bool Reject(double low, double high, int count) {
                try { ScenarioSweep.Run(scenario, low, high, count); return false; }
                catch (ArgumentException) { return true; }
            }
            return (result.Select(x => x.RampRate).SequenceEqual(new[] { 1d, 3d, 5d })
                && result[0].FinalLeadKph > result[1].FinalLeadKph && result[1].FinalLeadKph > result[2].FinalLeadKph
                && result.SequenceEqual(repeated) && before == ScenarioDefinition.ToJson(scenario)
                && Reject(0, 5, 3) && Reject(double.NaN, 5, 3) && Reject(4, 2, 3) && Reject(1, 16, 3)
                && Reject(1, 5, 26) && Reject(1, Math.BitIncrement(1), 3),
                $"3 deterministic virtual runs; final lead speeds: {string.Join(", ", result.Select(x => F(x.FinalLeadKph)))} km/h");
        });
        test("MOT-SCN-001", "Adjacent overtake stays outside the target path", () =>
        {
            var (bench, samples) = Run("Adjacent lane overtaking");
            var car = bench.Scenario.Traffic.Single();
            var final = car.StateAt(bench.Time, bench.Model.EgoTravel);
            bool stable = samples.All(s => s.Target == "Lead vehicle" && s.Mode == Simulation.ModeAcc && !s.Collision);
            return (car.Distance < 0 && final.Distance > car.Length && !car.InPath(final.Lateral) && stable,
                $"passing car moved from {F(car.Distance)} to {F(final.Distance)} m; original target held={stable}");
        });

        test("MOT-SCN-002", "Right-lane merger becomes the new target and ACC adjusts", () =>
        {
            var (_, samples) = Run("Right-lane merge");
            var first = samples.FirstOrDefault(s => s.Target == "Right merge car");
            var end = samples[^1];
            return (samples[0].Target == "Lead vehicle" && first is not null && first.Time is >= 3.3 and <= 3.6 &&
                end.Target == "Right merge car" && Math.Abs(end.EgoSpeed - 17.5) < 0.2 && samples.All(s => !s.Collision),
                $"new target at {F(first?.Time ?? -1)} s; final speed={F(end.EgoSpeed)} m/s; final gap={F(end.TargetDistance)} m");
        });

        test("MOT-SCN-003", "Cut-out exposes new stopped target and AEB stops short", () =>
        {
            var (_, samples) = Run("Lead cut-out to stopped vehicle");
            var aeb = samples.FirstOrDefault(s => s.Target == "Stopped car" && s.Mode == Simulation.ModeAeb);
            var end = samples[^1];
            return (samples[0].Target == "Moving lead" && aeb is not null && aeb.Time is >= 2.8 and <= 3.5 &&
                end.EgoSpeed < 0.05 && end.TargetDistance > 1 && samples.All(s => !s.Collision),
                $"stopped-target AEB at {F(aeb?.Time ?? -1)} s; end clearance={F(end.TargetDistance)} m");
        });

        test("MOT-SCN-004", "Staged crossings track each pedestrian in order and recover", () =>
        {
            var (_, samples) = Run("Staged pedestrian crossings");
            var first = samples.FirstOrDefault(s => s.Target == "First pedestrian");
            var second = samples.FirstOrDefault(s => s.Target == "Second pedestrian");
            var end = samples[^1];
            return (first is not null && second is not null && first.Time < second.Time &&
                samples.Any(s => s.Target == "First pedestrian" && s.Mode == Simulation.ModeAeb) &&
                end.Target == "Lead vehicle" && end.EgoSpeed > 10.5 && samples.All(s => !s.Collision),
                $"pedestrian acquisition at {F(first?.Time ?? -1)} s then {F(second?.Time ?? -1)} s; final speed={F(end.EgoSpeed)} m/s");
        });

        test("MOT-SCN-005", "Queue stop and go decelerates to a crawl and resumes following", () =>
        {
            var (_, samples) = Run("Queue stop and go");
            var hold = samples.Where(s => s.Time is >= 6 and <= 12).ToArray();
            var crawl = hold.Min(s => s.EgoSpeed);
            var end = samples[^1];
            return (hold.All(s => s.LeadSpeed < 0.01) && crawl < 0.5 &&
                Math.Abs(end.EgoSpeed - 25 / 3.6) < 0.2 && samples.All(s => !s.Collision),
                $"ego crawl={F(crawl)} m/s; resumed following={F(end.EgoSpeed)} m/s; final gap={F(end.Gap)} m");
        });
    }
}
