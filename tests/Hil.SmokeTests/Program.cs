using Hil.Core;
if (args is ["--export-virtual-a2l", _, _])
{
    var registry = new Bench().Variables;
    VirtualA2l.Write(args[1], registry);
    var metadata = registry.All.Select(v => new { v.Path, v.Unit, Kind = v.Kind.ToString(), v.Min, v.Max, v.Description });
    File.WriteAllText(args[2], System.Text.Json.JsonSerializer.Serialize(metadata));
    return 0;
}
if (args is ["--safety-evidence" or "--require-safety-acceptance", _])
{
    bool strict = args[0] == "--require-safety-acceptance";
    var evidence = SafetyReadiness.Run(Environment.GetEnvironmentVariable("GITHUB_SHA") ?? "local-unpinned");
    var json = System.Text.Json.JsonSerializer.Serialize(evidence, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    File.WriteAllText(args[1], json);
    Console.WriteLine($"Virtual safety acceptance: {evidence.Acceptance}; qualification: {evidence.QualificationStatus}");
    foreach (var check in evidence.Checks) Console.WriteLine($"{check.Verdict} {check.Requirement}: {check.Actual}");
    return evidence.Checks.Any(c => c.Verdict == "ERROR") || (strict && evidence.Acceptance != "PASS") ? 1 : 0;
}
if (args.Length > 1 || (args.Length == 1 && args[0].StartsWith("--", StringComparison.Ordinal)))
    throw new ArgumentException("Invalid smoke test arguments.");
var results=VirtualTestSuite.Run();
var ids = results.Select(r => r.Id).ToArray();
var missing = RegressionBaseline.Required.Except(ids, StringComparer.Ordinal).ToArray();
if (ids.Length == 0 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length || missing.Length != 0)
{
    Console.Error.WriteLine($"Regression inventory invalid: count={ids.Length}, unique={ids.Distinct(StringComparer.Ordinal).Count()}, missing={string.Join(", ", missing)}");
    return 1;
}
foreach(var r in results) Console.WriteLine($"{(r.Passed?"PASS":"FAIL")} {r.Id} {r.Name}: {r.Evidence}");
if(args.Length>0) File.WriteAllText(args[0],VirtualTestSuite.ToCsv(results));
return results.All(r=>r.Passed)?0:1;
