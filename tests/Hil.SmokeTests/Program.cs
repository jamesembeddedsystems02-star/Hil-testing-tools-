using Hil.Core;
var results=VirtualTestSuite.Run();
foreach(var r in results) Console.WriteLine($"{(r.Passed?"PASS":"FAIL")} {r.Id} {r.Name}: {r.Evidence}");
if(args.Length>0) File.WriteAllText(args[0],VirtualTestSuite.ToCsv(results));
return results.All(r=>r.Passed)?0:1;
