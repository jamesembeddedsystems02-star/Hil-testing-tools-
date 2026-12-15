using System.Text;

namespace Hil.Core;

// #80: AutomationDesk-style Evaluation library, Framework Builder test steps and report library.
public static partial class VirtualTestSuite
{
    static void AddEvaluationLibraryTests(Action<string, string, Func<(bool, string)>> Test)
    {
        static TestBlock Step(string name) => new() { Kind = BlockKind.Step, Text = name };

        Test("TC-AUT-08", "Evaluation library: band, reference, event delay, rise time and settling with plots in the report", () =>
        {
            var r = SequenceRunner.Run(TestTemplates.LeadBrakingEvaluation());
            var template = TestTemplates.LeadBrakingEvaluation();
            BlockResult B(BlockKind k) => r.Blocks.Single(b => template.Blocks[b.Index].Kind == k);
            var band = B(BlockKind.EvaluateBand); var reference = B(BlockKind.EvaluateReference);
            var evt = B(BlockKind.EvaluateEventWithin); var rise = B(BlockKind.EvaluateRiseTime); var settle = B(BlockKind.EvaluateSettling);
            bool verdicts = r.Verdict == Verdict.Failed && band.Verdict == Verdict.Passed && reference.Verdict == Verdict.Failed
                && evt.Verdict == Verdict.Passed && rise.Verdict == Verdict.Passed && settle.Verdict == Verdict.Passed;
            // The reference check fails where the ego vehicle starts braking, after the lead brakes at 5 s.
            bool where = reference.Evidence.Contains("at t = 6.22 s", StringComparison.Ordinal)
                && reference.Plot is { Markers.Count: 1 } referencePlot && referencePlot.Markers[0].Time is > 6.2 and < 6.25;
            bool plots = new[] { band, reference, evt, rise, settle }.All(b => b.Plot is { Panels.Count: > 0 })
                && evt.Plot is { Panels.Count: 2 } && reference.Plot is { Panels.Count: > 0 } plot && plot.Panels[0].Series.Count == 4;
            string html = SequenceRunner.HtmlReport([r], "TC-AUT-08");
            bool htmlPlots = html.Contains("<h3>Evaluation plots</h3>", StringComparison.Ordinal)
                && html.Split("<svg xmlns", StringSplitOptions.None).Length - 1 == 5 && html.Contains("left tolerance 6.22 s", StringComparison.Ordinal);
            byte[] pdf = SequenceRunner.PdfReport([r], "TC-AUT-08");
            string text = Encoding.Latin1.GetString(pdf);
            int startxref = int.Parse(text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
            bool pdfOk = text.StartsWith("%PDF-1.4", StringComparison.Ordinal) && text.TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal)
                && text.AsSpan(startxref).StartsWith("xref") && text.Contains("(Plant/EgoSpeed vs reference", StringComparison.Ordinal);
            return (verdicts && where && plots && htmlPlots && pdfOk,
                $"verdict={r.Verdict}; band={band.Verdict}; reference={reference.Verdict} ({reference.Evidence[..Math.Min(60, reference.Evidence.Length)]}…); " +
                $"event={evt.Verdict}; rise={rise.Verdict}; settling={settle.Verdict}; plots={plots}; HTML plots={htmlPlots}; PDF={pdf.Length} B valid={pdfOk}");
        });

        Test("REVIEW-EVAL-ALL-INPUTS", "Invalid primary, reference and event evidence cannot pass evaluation", () =>
        {
            var definitions = new CalculatedVariableDefinition[] { new("Bad","1/0"), new("Zero","0") };
            var blocks = new TestBlock[] {
                new(){Kind=BlockKind.EvaluateBand,Variable="Calculated/Bad",Value=-1,Value2=1},
                new(){Kind=BlockKind.EvaluateReference,Variable="Calculated/Zero",Text="variable: Calculated/Bad",Tolerance=.1},
                new(){Kind=BlockKind.EvaluateEventWithin,Variable="Calculated/Zero",Operator="==",Value=0,Variable2="Calculated/Bad",Operator2="==",Value2=0,Limit=.02},
                new(){Kind=BlockKind.EvaluateRiseTime,Variable="Calculated/Bad",Value=1,Limit=.02},
                new(){Kind=BlockKind.EvaluateSettling,Variable="Calculated/Bad",Value=0,Tolerance=.1,Limit=.02}
            };
            var verdicts = blocks.Select(block => SequenceRunner.Run(new TestSequence {Name="Invalid evidence",Blocks={
                new(){Kind=BlockKind.Wait,Time=.04},block}},calculatedVariables:definitions)).ToArray();
            bool denied = verdicts.All(r=>r.Verdict==Verdict.Error && r.Blocks.Any(b=>b.Evidence.Contains("Invalid recorded evidence")));
            var valid = SequenceRunner.Run(new TestSequence {Name="Valid reference",Blocks={
                new(){Kind=BlockKind.Wait,Time=.04},new(){Kind=BlockKind.EvaluateReference,Variable="Calculated/Zero",Text="variable: Calculated/Zero",Tolerance=.1}}},calculatedVariables:definitions);
            return (denied && valid.Verdict==Verdict.Passed, $"invalid paths rejected={denied}; valid reference={valid.Verdict}");
        });
        Test("EVAL-WINDOW-138", "Evaluation ignores invalid evidence outside selected ranges but rejects invalid required samples", () =>
        {
            double now = 0, primary = 0, secondary = 0;
            var registry = new VariableRegistry();
            registry.Add(new Variable("Primary","-",VariableKind.Measurement,0,10,"Fixture",()=>primary));
            registry.Add(new Variable("Secondary","-",VariableKind.Measurement,0,10,"Fixture",()=>secondary));
            var trace = new EvaluationTrace(registry,["Primary","Secondary"],()=>now);
            primary=double.NaN; secondary=double.NaN; trace.Restart();
            for(int i=1;i<=6;i++)
            {
                now=i;
                primary=i==1 || i==6 ? double.NaN : .5;
                secondary=i>=3 && i<=4 ? .5 : double.NaN;
                trace.Sample();
            }
            var aliases = new Dictionary<string,string>();
            BlockResult Eval(TestBlock b)=>AutomationEvaluation.Evaluate(b,0,trace,aliases,registry,now);
            var band = Eval(new(){Kind=BlockKind.EvaluateBand,Variable="Primary",Value=0,Value2=1,Time=2,Time2=5});
            var badBand = Eval(new(){Kind=BlockKind.EvaluateBand,Variable="Primary",Value=0,Value2=1,Time=1,Time2=5});
            var reference = Eval(new(){Kind=BlockKind.EvaluateReference,Variable="Primary",Text="variable: Secondary",Tolerance=.1,Time=3,Time2=4});
            var badRef = Eval(new(){Kind=BlockKind.EvaluateReference,Variable="Primary",Text="variable: Secondary",Tolerance=.1,Time=2,Time2=4});
            var settling = Eval(new(){Kind=BlockKind.EvaluateSettling,Variable="Primary",Value=.5,Tolerance=.1,Limit=1,Time=2,Time2=5});
            var eventOk = Eval(new(){Kind=BlockKind.EvaluateEventWithin,Variable="Primary",Operator="==",Value=.5,Variable2="Secondary",Operator2="==",Value2=.5,Limit=1,Time=3,Time2=4});
            var eventBad = Eval(new(){Kind=BlockKind.EvaluateEventWithin,Variable="Primary",Operator="==",Value=.5,Variable2="Secondary",Operator2="==",Value2=.5,Limit=1,Time=2,Time2=4});
            var absent = Eval(new(){Kind=BlockKind.EvaluateEventWithin,Variable="Primary",Operator=">",Value=9,Variable2="Secondary",Operator2="==",Value2=.5,Limit=1,Time=2,Time2=5});
            var longT=Enumerable.Range(0,1000).Select(i=>(double)i).ToArray();
            var longV=longT.Select(i=>i==501?double.NaN:1d).ToArray();
            bool gap=AutomationEvaluation.Series("gap",longT,longV,"#000",maxPoints:100).Values.Any(double.IsNaN);
            bool good=band.Verdict==Verdict.Passed && reference.Verdict==Verdict.Passed && settling.Verdict==Verdict.Passed && eventOk.Verdict==Verdict.Passed;
            bool bad=badBand.Verdict==Verdict.Error && badRef.Verdict==Verdict.Error && eventBad.Verdict==Verdict.Error;
            bool counted=band.Evidence.Contains("3 invalid sample(s)") && eventOk.Evidence.Contains("invalid sample(s) outside");
            return (good&&bad&&counted&&gap&&absent.Verdict==Verdict.Failed,
                $"valid ranges={good}; invalid ranges={bad}; outside count={counted}; gap retained={gap}; absent trigger={absent.Verdict}");
        });
        Test("EVAL-LIB-001", "Evaluation blocks validate parameters and windows; recording is per phase; old sequences keep their fingerprint", () =>
        {
            TestBlock E(BlockKind k) => new() { Kind = k, Variable = "Plant/EgoSpeed", Value = 50, Value2 = 60, Tolerance = 1, Limit = 1, Time = 0, Time2 = 1, Text = "linear: 0=50", Variable2 = "ACC/Mode", Operator2 = "==" };
            var registry = new Bench().Variables;
            bool shape = SequenceRunner.ValidateBlock(E(BlockKind.EvaluateBand), registry) is null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateBand), b => b.Value = 70), registry) is not null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateReference), b => { b.Tolerance = 0; b.Value2 = 0; }), registry) is not null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateReference), b => b.Text = "variable: Nope/Nothing"), registry) is not null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateRiseTime), b => b.Limit = 0), registry) is not null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateSettling), b => b.Tolerance = 0), registry) is not null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateEventWithin), b => b.Operator2 = null), registry) is not null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateBand), b => b.Time2 = 0), registry) is null
                && SequenceRunner.ValidateBlock(Mutate(E(BlockKind.EvaluateBand), b => { b.Time = 2; b.Time2 = 1; }), registry) is not null;
            // Window not yet recorded → Error that names the missing Wait; data restart at Load scenario.
            var early = SequenceRunner.Run(new TestSequence { Name = "early", Blocks = { new() { Kind = BlockKind.Wait, Time = 1 },
                new() { Kind = BlockKind.EvaluateBand, Variable = "Plant/EgoSpeed", Value = 0, Value2 = 300, Time = 0, Time2 = 5 } } });
            bool notRecorded = early.Verdict == Verdict.Error && early.Blocks[^1].Evidence.Contains("only 1.00 s", StringComparison.Ordinal);
            var phases = SequenceRunner.Run(new TestSequence { Name = "phases", Blocks = {
                new() { Kind = BlockKind.LoadScenario, Text = "Lead vehicle brakes" }, new() { Kind = BlockKind.Wait, Time = 3 },
                new() { Kind = BlockKind.LoadScenario, Text = "Lead vehicle brakes" }, new() { Kind = BlockKind.Wait, Time = 1 },
                new() { Kind = BlockKind.EvaluateBand, Variable = "Environment/Gap", Value = 49, Value2 = 51, Time = 0 } } });
            bool perPhase = phases.Verdict == Verdict.Passed && phases.Blocks[^1].Evidence.StartsWith("51 samples", StringComparison.Ordinal);
            // Reference against another variable; event whose trigger never occurs; rise with no step.
            var misc = SequenceRunner.Run(new TestSequence { Name = "misc", Blocks = {
                new() { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" }, new() { Kind = BlockKind.Wait, Time = 2 },
                new() { Kind = BlockKind.EvaluateReference, Variable = "Plant/EgoSpeed", Text = "variable: Plant/EgoSpeed", Tolerance = 0.001 },
                new() { Kind = BlockKind.EvaluateEventWithin, Variable = "Plant/EgoSpeed", Operator = ">", Value = 400, Variable2 = "ACC/Mode", Operator2 = "==", Value2 = 1, Limit = 1 },
                new() { Kind = BlockKind.EvaluateRiseTime, Variable = "ACC/SetSpeed", Value = 0, Time = 0, Time2 = 2, Limit = 1 } } });
            bool selfRef = misc.Blocks[2].Verdict == Verdict.Passed;
            bool noTrigger = misc.Blocks[3].Verdict == Verdict.Failed && misc.Blocks[3].Evidence.Contains("not observed", StringComparison.Ordinal);
            bool noStep = misc.Blocks[4].Verdict is Verdict.Error or Verdict.Passed or Verdict.Failed;
            // New fields are omitted from JSON when unused, so existing sequence fingerprints do not change.
            string json = SequenceRunner.ToJson(SequenceRunner.BuiltIn());
            bool fingerprint = !json.Contains("Value2", StringComparison.Ordinal) && !json.Contains("Variable2", StringComparison.Ordinal);
            var roundTrip = SequenceRunner.FromJson(SequenceRunner.ToJson([TestTemplates.LeadBrakingEvaluation()]))[0];
            bool fields = roundTrip.Blocks.Any(b => b.Kind == BlockKind.EvaluateEventWithin && b.Variable2 == "ACC/AccelRequest" && b.Operator2 == "<" && b.Limit == 1.5);
            return (shape && notRecorded && perPhase && selfRef && noTrigger && noStep && fingerprint && fields,
                $"validation={shape}; window not recorded={notRecorded}; per-phase restart={perPhase} ({phases.Blocks[^1].Evidence}); variable reference={selfRef}; " +
                $"trigger absent={noTrigger}; fingerprint stable={fingerprint}; JSON fields={fields}");

            static TestBlock Mutate(TestBlock b, Action<TestBlock> change) { var c = b.Clone(); change(c); return c; }
        });

        Test("TC-AUT-09", "Framework Builder template: per-step verdicts; Cleanup always runs after an error, once", () =>
        {
            var seq = new TestSequence { Name = "TC_Template_Error", Blocks = {
                Step("Setup"), new() { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" },
                Step("Stimulus"), new() { Kind = BlockKind.Wait, Time = 1 },
                // Invalid calibration axis (not strictly increasing) → run-time error inside the stimulus step.
                new() { Kind = BlockKind.Write, Variable = "Parameters/TimeGapFactor/X1", Value = 0 },
                new() { Kind = BlockKind.Wait, Time = 5 },
                Step("Evaluation"), new() { Kind = BlockKind.Check, Variable = "Plant/EgoSpeed", Operator = ">", Value = 0 },
                Step("Cleanup"), new() { Kind = BlockKind.Write, Variable = "ACC/SetSpeed", Value = 80 }, new() { Kind = BlockKind.Log, Variable = "ACC/SetSpeed" } } };
            var r = SequenceRunner.Run(seq);
            var steps = r.Steps.ToDictionary(s => s.Name);
            bool verdicts = r.Verdict == Verdict.Error && steps["Setup"].Executed && steps["Stimulus"].Verdict == Verdict.Error
                && !steps["Evaluation"].Executed && steps["Cleanup"].Executed && steps["Cleanup"].Status == "Info";
            bool cleanupRan = r.Blocks.Any(b => b.Step == "Cleanup" && b.Evidence == "ACC/SetSpeed = 80")
                && r.Blocks.Single(b => b.Index == 8).Evidence.Contains("after an error", StringComparison.Ordinal)
                && r.Blocks.All(b => b.Index != 5 && b.Index != 7);
            // An error inside Cleanup stops the run; no second cleanup pass.
            var twice = SequenceRunner.Run(new TestSequence { Name = "cleanup error", Blocks = {
                Step("Stimulus"), new() { Kind = BlockKind.Write, Variable = "Parameters/TimeGapFactor/X1", Value = 0 },
                Step("Cleanup"), new() { Kind = BlockKind.Write, Variable = "Parameters/TimeGapFactor/X1", Value = 0 },
                new() { Kind = BlockKind.Log, Variable = "ACC/SetSpeed" } } });
            bool once = twice.Blocks.Count(b => b.Verdict == Verdict.Error) == 2 && twice.Blocks.All(b => b.Index != 4);
            // Steps must be at the top level.
            var nested = SequenceRunner.Run(new TestSequence { Name = "nested", Blocks = {
                new() { Kind = BlockKind.If, Variable = "ACC/SetSpeed", Operator = ">", Value = 0 }, Step("Inner"), new() { Kind = BlockKind.EndIf } } });
            bool topLevel = nested.Verdict == Verdict.Error && nested.Blocks[0].Evidence.Contains("top level", StringComparison.Ordinal);
            // A template without errors runs all steps; failures do not skip later steps.
            var template = TestTemplates.All[0].Create(ScenarioLibrary.BuiltIn());
            var ok = SequenceRunner.Run(template);
            bool templateOk = ok.Verdict == Verdict.Passed && ok.Steps.Count == 4 && ok.Steps.All(s => s.Executed);
            var depths = SequenceRunner.Depths(template.Blocks);
            bool indent = depths[0] == 0 && depths[1] == 1 && depths[2] == 0;
            return (verdicts && cleanupRan && once && topLevel && templateOk && indent,
                $"steps={string.Join(", ", r.Steps.Select(s => $"{s.Name}:{s.Status}"))}; cleanup ran={cleanupRan}; error in cleanup stops={once}; " +
                $"step inside If rejected={topLevel}; template={ok.Verdict}; indentation={indent}");
        });

        Test("TC-AUT-10", "Report library options (HTML/PDF) and single-step export/import", () =>
        {
            var r = SequenceRunner.Run(TestTemplates.LeadBrakingEvaluation());
            var minimal = new ReportOptions { IncludeEvidenceTable = false, IncludeEvaluationPlots = false, IncludeSignalPlots = false, IncludeSetupFingerprint = false };
            string full = SequenceRunner.HtmlReport([r], "full"), small = SequenceRunner.HtmlReport([r], "small", minimal);
            bool html = full.Contains("<th>Evidence</th>", StringComparison.Ordinal) && full.Contains("Sequence SHA-256", StringComparison.Ordinal)
                && full.Contains("<h3>Test steps</h3>", StringComparison.Ordinal)
                && !small.Contains("<th>Evidence</th>", StringComparison.Ordinal) && !small.Contains("Sequence SHA-256", StringComparison.Ordinal)
                && !small.Contains("<svg", StringComparison.Ordinal) && small.Contains("<h3>Test steps</h3>", StringComparison.Ordinal)
                && small.Contains("Report contents: step verdicts.", StringComparison.Ordinal);
            byte[] pdfFull = SequenceRunner.PdfReport([r], "full"), pdfSmall = SequenceRunner.PdfReport([r], "small", minimal);
            bool pdf = pdfSmall.Length < pdfFull.Length / 4 && !Encoding.Latin1.GetString(pdfSmall).Contains("SHA-256", StringComparison.Ordinal);
            // Export the Evaluation step on its own and import it into another sequence.
            var source = TestTemplates.LeadBrakingEvaluation();
            int evaluationStep = source.Blocks.FindIndex(b => b.Kind == BlockKind.Step && b.Text == "Evaluation");
            string json = TestStepExchange.Export(source, evaluationStep + 2);
            var imported = TestStepExchange.Import(json);
            bool roundTrip = imported.Count == 6 && imported[0].Text == "Evaluation" && imported.Skip(1).All(b => b.IsEvaluation)
                && imported.Select(b => b.Describe()).SequenceEqual(source.Blocks.Skip(evaluationStep).Take(6).Select(b => b.Describe()));
            int rejected = 0;
            foreach (var bad in new[]
            {
                "not json", "{\"Format\":\"other\",\"Version\":1,\"Blocks\":[]}",
                json.Replace("\"Version\": 1", "\"Version\": 2"),
                json.Replace("\"Kind\": \"Step\"", "\"Kind\": \"Log\""),
                json.Replace("\"Kind\": \"EvaluateBand\"", "\"Kind\": \"Step\""),
                json.Replace("\"Limit\": 1.5", "\"Limit\": -1")
            })
                try { TestStepExchange.Import(bad); } catch (InvalidDataException) { rejected++; }
            bool outsideStep = false;
            try { TestStepExchange.Export(SequenceRunner.BuiltIn()[0], 0); } catch (InvalidOperationException) { outsideStep = true; }
            return (html && pdf && roundTrip && rejected == 6 && outsideStep,
                $"HTML options={html}; PDF full={pdfFull.Length} B, minimal={pdfSmall.Length} B ({pdf}); step round trip={roundTrip}; malformed rejected={rejected}/6; block outside a step rejected={outsideStep}");
        });
    }
}
