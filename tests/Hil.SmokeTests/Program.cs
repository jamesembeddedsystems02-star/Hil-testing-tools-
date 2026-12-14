using Hil.Core;
if (args is ["--export-virtual-a2l", _, _])
{
    var registry = new Bench().Variables;
    VirtualA2l.Write(args[1], registry);
    var metadata = registry.All.Select(v => new { v.Path, v.Unit, Kind = v.Kind.ToString(), v.Min, v.Max, v.Description });
    File.WriteAllText(args[2], System.Text.Json.JsonSerializer.Serialize(metadata));
    return 0;
}
var results=VirtualTestSuite.Run();
foreach(var r in results) Console.WriteLine($"{(r.Passed?"PASS":"FAIL")} {r.Id} {r.Name}: {r.Evidence}");
if(args.Length>0) File.WriteAllText(args[0],VirtualTestSuite.ToCsv(results));
return results.All(r=>r.Passed)?0:1;
