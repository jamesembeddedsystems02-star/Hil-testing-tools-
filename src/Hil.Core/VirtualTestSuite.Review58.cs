using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    /// <summary>Build 58 learner-workflow review: reset, file import and DBC tolerance.</summary>
    static void AddReview58Tests(Action<string, string, Func<(bool, string)>> test)
    {
        test("RESET-LEAD-001", "Platform reset returns the lead vehicle to the scenario maneuver after an online lead-speed write", () =>
        {
            var scenario = ScenarioLibrary.BuiltIn().First(s => s.Name == "Lead vehicle brakes");
            var b = new Bench();
            b.LoadScenario(scenario);
            b.Run(2);
            b.Variables.Write("Environment/LeadSpeed", 90);
            bool manual = b.ManualLeadControl;
            b.Run(1);
            b.Reset();
            bool released = !b.ManualLeadControl;
            b.Run(12); // the maneuver brakes the lead to 30 km/h from t = 5 s
            double lead = b.Model.LeadSpeed * 3.6;
            // Within one run the online write still wins until the next reset or download.
            b.Variables.Write("Environment/LeadSpeed", 70);
            b.Run(1);
            bool held = Math.Abs(b.Model.LeadSpeed * 3.6 - 70) < 1e-6;
            return (manual && released && Math.Abs(lead - 30) < 0.5 && held,
                $"manual after write={manual}; released by reset={released}; lead at 12 s={lead:F1} km/h; online write held={held}");
        });

        test("IMPORT-JSON-001", "Malformed native files are rejected as invalid data, never as a raw JSON exception", () =>
        {
            string[] inputs = ["<?xml version=\"1.0\"?><Topology/>", "", "hello", "{\"Format\":\"x\",\"Frames\":[{\"Seconds\":0",
                "{\"Name\":5}", DbcDatabase.SampleDbc, new HilProject().ToJson()[..2000]];
            (string Name, Action<string> Load)[] loaders =
            [
                ("project", s => HilProject.FromJson(s)),
                ("sequences", s => SequenceRunner.FromJson(s)),
                ("scenario", s => ScenarioDefinition.FromJson(s)),
                ("topology", s => SignalChainProject.Default().ImportVirtualTopology(s)),
                ("configuration", s => SignalChainProject.FromJson(s)),
                ("bus capture", s => new Bench().Bus.ArmReplay(s, 0)),
            ];
            int rejected = 0;
            foreach (var (name, load) in loaders)
                foreach (var input in inputs)
                {
                    try { load(input); }
                    catch (InvalidDataException e) when (e.InnerException is null || e.InnerException is ArgumentException) { rejected++; continue; }
                    catch (Exception e) { return (false, $"{name}: {e.GetType().Name} escaped for '{input[..Math.Min(20, input.Length)]}'"); }
                    // {"Name":5} deserializes into an otherwise default configuration object only.
                    if (name != "configuration") return (false, $"{name} accepted '{input[..Math.Min(20, input.Length)]}'");
                }
            var wrongType = System.Text.Json.Nodes.JsonNode.Parse(new HilProject().ToJson())!;
            wrongType["Configuration"]!["ApplicationName"] = 5;
            wrongType["RestbusEnabled"] = true;
            bool typed; string message = "";
            try { HilProject.FromJson(wrongType.ToJsonString()); typed = false; }
            catch (InvalidDataException e) { typed = e.InnerException is null && e.Message.Contains("ApplicationName"); message = e.Message; }
            var noTasks = System.Text.Json.Nodes.JsonNode.Parse(new HilProject().ToJson())!;
            noTasks["Configuration"]!["ObserverTasks"] = null;
            bool tasks;
            try { HilProject.FromJson(noTasks.ToJsonString()); tasks = false; }
            catch (InvalidDataException) { tasks = true; }
            var bench = new Bench();
            bool unchanged = bench.Time == 0 && !bench.Bus.ReplayArmed;
            return (typed && tasks && unchanged, $"{rejected} malformed inputs rejected; wrong field type named={typed}; null task list rejected={tasks}; {message}");
        });

        const string header = "VERSION \"\"\n\nNS_ :\n\nBS_:\n\nBU_: A B\n\n";
        const string message100 = "BO_ 100 M1: 8 A\n SG_ S1 : 0|8@1+ (1,0) [0|255] \"\" B\n\n";
        test("DBC-COMMENT-001", "Multi-line CM_ comments are free text, including lines that start with a DBC keyword", () =>
        {
            var db = DbcDatabase.Parse(header + message100 +
                "CM_ SG_ 100 S1 \"first line\nSG_ is described here\nBO_ 999 looks like a message\nBA_ \"GenMsgCycleTime\" BO_ 100 5;\nlast \\\"quoted\\\" line\";\n" +
                "CM_ BO_ 100 \"single line\";\n" +
                "BA_DEF_ BO_ \"GenMsgCycleTime\" INT 0 10000;\nBA_ \"GenMsgCycleTime\" BO_ 100 20;\n");
            var m = db.Messages.Single();
            bool bad;
            try { DbcDatabase.Parse(header + message100 + "CM_ \"closed\";\nSG_ broken\n"); bad = false; }
            catch (InvalidDataException) { bad = true; }
            // Overlapping signals in a plain message import with a diagnostic (c reaches into d's first bit).
            var overlap = DbcDatabase.Parse(header + "BO_ 101 M2: 8 A\n SG_ c : 27|5@0+ (1,0) [0|31] \"\" B\n SG_ d : 32|13@1- (1,0) [0|0] \"\" B\n SG_ e : 48|8@1+ (1,0) [0|255] \"\" B\n");
            int overlapWarnings = overlap.Warnings.Count(w => w.Contains("'c' and 'd' overlap"));
            int cleanWarnings = db.Warnings.Count(w => w.Contains("overlap")) + DbcDatabase.Parse(DbcDatabase.SampleDbc).Warnings.Count;
            return (db.Messages.Count == 1 && m.Signals.Count == 1 && m.CycleTimeMs == 20 && bad && overlapWarnings == 1 && cleanWarnings == 0,
                $"messages={db.Messages.Count}; signals={m.Signals.Count}; cycle={m.CycleTimeMs} ms; definition after a closed comment still validated={bad}; overlap warnings={overlapWarnings}; clean matrices warn={cleanWarnings}");
        });

        test("DBC-TIMING-FLOAT-001", "FLOAT-typed timing attributes (10.0, 1E+01, 2.5) import; fractional values round with a warning", () =>
        {
            const string def = "BA_DEF_ BO_ \"GenMsgCycleTime\" FLOAT 0 10000;\n";
            int Cycle(string value, out int warnings)
            {
                var db = DbcDatabase.Parse(header + message100 + def + $"BA_ \"GenMsgCycleTime\" BO_ 100 {value};\n");
                warnings = db.Warnings.Count(w => w.Contains("rounded"));
                return db.Messages.Single().CycleTimeMs;
            }
            int a = Cycle("10.0", out int wa), b = Cycle("1E+01", out int wb), c = Cycle("2.5", out int wc), d = Cycle("20", out int wd);
            bool negative, text;
            try { Cycle("-1.0", out _); negative = false; } catch (InvalidDataException) { negative = true; }
            try { Cycle("fast", out _); text = false; } catch (InvalidDataException) { text = true; }
            var bench = new Bench();
            bench.Bus.Load(DbcDatabase.Parse(header + message100 + def + "BA_ \"GenMsgCycleTime\" BO_ 100 10.0;\n"), []);
            bench.Run(1);
            int frames = bench.Bus.Trace.Count(f => f.Name == "M1");
            return (a == 10 && wa == 0 && b == 10 && wb == 0 && c == 3 && wc == 1 && d == 20 && wd == 0 && negative && text && frames == 100,
                $"10.0→{a}; 1E+01→{b}; 2.5→{c} ({wc} warning); 20→{d}; negative rejected={negative}; text rejected={text}; {frames} frames in 1 s at 10 ms");
        });
    }
}
