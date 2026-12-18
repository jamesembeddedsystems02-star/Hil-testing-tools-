namespace Hil.Core;

/// <summary>Engineering-only virtual acceptance. Never an ISO 26262 qualification or physical ECU verdict.</summary>
public sealed record SafetyCheck(string Requirement, string Scenario, string Expected, string Actual, string Verdict);
public sealed record VirtualSafetyEvidence(string Scope, string QualificationStatus, string SourceRevision,
    string GeneratedUtc, string Acceptance, IReadOnlyList<SafetyCheck> Checks);

public static class SafetyReadiness
{
    public const string Scope = "Software-only virtual ADAS and diagnostic model; no physical ECU or real-time hardware validation.";
    public static VirtualSafetyEvidence Run(string revision)
    {
        var checks = new List<SafetyCheck>();
        var (sequence, scenarios) = AebReferenceRegression.Create();
        var run = SequenceRunner.Run(sequence, scenarios);
        var loads = sequence.Blocks.Select((b, i) => (Block: b, Index: i))
            .Where(x => x.Block.Kind == BlockKind.LoadScenario).Select(x => x.Index).ToArray();
        if (loads.Length != 4 || scenarios.Count != 4)
            throw new InvalidOperationException("Safety fixture changed: expected three speeds and one fault scenario.");
        void Check(string id, string scenario, string expected, int expectedCount, int[] indexes)
        {
            var actual = indexes.Select(index => run.Blocks.Where(b => b.Index == index).ToArray()).ToArray();
            bool complete = indexes.Length == expectedCount && actual.All(rows => rows.Length == 1);
            string verdict = !complete ? "ERROR" : actual.SelectMany(x => x).Any(b => b.Verdict is Verdict.Error or Verdict.Aborted or Verdict.Info)
                ? "ERROR" : actual.SelectMany(x => x).All(b => b.Verdict == Verdict.Passed) ? "PASS" : "FAIL";
            checks.Add(new(id, scenario, expected,
                ($"Expected {expectedCount} result(s), matched {indexes.Length}. " + string.Join(" | ", indexes.Select((index, i) => actual[i].Length != 1
                    ? $"Block {index + 1}: expected one result; observed {actual[i].Length}."
                    : FormattableString.Invariant($"Block {index + 1}, t={actual[i][0].Time:F2}s: {actual[i][0].Verdict}: {actual[i][0].Evidence}")))), verdict));
        }
        for (int i = 0; i < 3; i++)
        {
            int speed = new[] { 20, 40, 50 }[i];
            int[] Matching(Func<TestBlock, bool> predicate) => Enumerable.Range(loads[i] + 1, loads[i + 1] - loads[i] - 1)
                .Where(idx => predicate(sequence.Blocks[idx])).ToArray();
            var name = scenarios[i].Name;
            Check($"V-AEB-{speed}-SETUP", name, $"Ego speed {speed} km/h, initial gap {speed * 1.5} m", 2,
                Matching(b => b.Kind == BlockKind.Check && b.Variable is ("Plant/EgoSpeed" or "Environment/Gap")));
            Check($"V-AEB-{speed}-GAP", name, "Positive minimum gap throughout 15 s; no collision", 2,
                Matching(b => b.Kind == BlockKind.EvaluateBand || b.Kind == BlockKind.Check && b.Variable == "Simulation/Collision"));
            Check($"V-AEB-{speed}-REACTION", name, "Measured TTC < 1.5 s occurs; AEB active within 0.22 s", 1,
                Matching(b => b.Kind == BlockKind.EvaluateEventWithin));
        }
        Check("V-RADAR-LOSS-RECOVERY", scenarios[3].Name, "Five validity/mode checks before, during and after 500 ms CAN loss", 5,
            Enumerable.Range(loads[3] + 1, sequence.Blocks.Count - loads[3] - 1)
                .Where(idx => sequence.Blocks[idx].Kind == BlockKind.Check).ToArray());
        // Independent local diagnostic monitor, not UDS over a physical network.
        var bench = new Bench();
        bench.LoadScenario(scenarios[3]);
        bench.Run(4.9);
        var healthy = bench.Diagnostics.Read();
        bench.Run(.2);
        var failed = bench.Diagnostics.Read();
        bench.Run(.5);
        var recovered = bench.Diagnostics.Read();
        bench.Reset();
        var reset = bench.Diagnostics.Read();
        bool diagnostic = healthy.RadarStatus == 0 && failed.RadarStatus == 9 &&
            failed.FirstFailure is > 5.05 and < 5.12 && recovered.RadarStatus == 8 &&
            recovered.FirstFailure == failed.FirstFailure && reset.RadarStatus == 0 && reset.FirstFailure is null &&
            failed.RadarResponse(0x09).SequenceEqual(new byte[] { 0x59, 0x02, 0x09, 0x12, 0x34, 0x56, 0x09 });
        checks.Add(new("V-RADAR-DTC", scenarios[3].Name, "Local fixture DTC 123456: healthy=00, active=09, recovered history=08, reset=00; first qualification 5.05–5.12 s",
            FormattableString.Invariant($"Healthy={healthy.RadarStatus:X2}; active={failed.RadarStatus:X2}; first qualification={failed.FirstFailure:F2}s; recovered={recovered.RadarStatus:X2}; reset={reset.RadarStatus:X2}; local response={Convert.ToHexString(failed.RadarResponse(0x09))}"),
            diagnostic ? "PASS" : "FAIL"));
        foreach (int speed in new[] { 20, 40, 50 })
        {
            var controlled = AebTriggerRegression.Execute(speed);
            checks.Add(new($"V-AEB-{speed}-CONTROLLED", controlled.Name,
                "Initial TTC not triggered; virtual lead speed step at 0.10 s; TTC < 1.5 s, response within 0.22 s; positive gap and no collision",
                AebTriggerRegression.Evidence(controlled),
                AebTriggerRegression.Complete(controlled) ? "PASS" :
                    controlled.Verdict == Verdict.Failed ? "FAIL" : "ERROR"));
        }
        if (checks.Count != 14 || checks.Select(c => c.Requirement).Distinct(StringComparer.Ordinal).Count() != checks.Count)
            throw new InvalidOperationException("Incomplete or duplicate virtual safety requirements.");
        return new(Scope, "NOT QUALIFIED — no production safety release approval", revision, DateTime.UtcNow.ToString("O"),
            checks.All(c => c.Verdict == "PASS") ? "PASS" : "BLOCKED", checks.AsReadOnly());
    }
}
