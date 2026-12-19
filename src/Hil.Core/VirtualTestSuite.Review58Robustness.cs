using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    /// <summary>Build 58 robustness review: inputs that passed validation but crashed or corrupted an export.</summary>
    static void AddReview58RobustnessTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("CALC-DEPTH-001", "Calculated variable nesting is bounded so a long operator chain cannot exhaust the stack", () =>
        {
            // Run on a 1 MB stack, the size of the Windows UI thread that loads projects.
            string report = "";
            bool ok = false;
            var worker = new Thread(() =>
            {
                int rejected = 0;
                string[] deep =
                [
                    new string('-', 999) + "1", new string('!', 999) + "1",
                    new string('(', 499) + "1" + new string(')', 499),
                    string.Join("^", Enumerable.Repeat("2", 500)), string.Join("+", Enumerable.Repeat("1", 500)),
                    string.Concat(Enumerable.Repeat("abs(", 199)) + "1" + new string(')', 199)
                ];
                foreach (var expression in deep)
                    try { new CalculatedVariableDefinition("Deep", expression).ValidateShape(); }
                    catch (ArgumentException e) when (e.Message.Contains("nested")) { rejected++; }
                var bench = new Bench();
                string limit = new string('-', CalculatedExpression.MaxNesting - 1) + "[Plant/EgoSpeed]";
                bench.ApplyCalculatedVariables([new("AtLimit", limit), new("Usual", "abs(([Plant/EgoSpeed] - [Environment/LeadSpeed]) / 3.6) * 2")]);
                double expected = (CalculatedExpression.MaxNesting - 1) % 2 == 0 ? bench.Variables.Read("Plant/EgoSpeed") : -bench.Variables.Read("Plant/EgoSpeed");
                bool atLimit = bench.Variables["Calculated/AtLimit"].ReadForEvidence() == expected;
                bool usual = bench.Variables.Read("CalculatedValidity/Usual") == 1;
                ok = rejected == deep.Length && atLimit && usual;
                report = $"rejected {rejected}/{deep.Length} with a nesting diagnostic; {CalculatedExpression.MaxNesting}-level expression evaluates={atLimit}; ordinary formula valid={usual}";
            }, 1024 * 1024);
            worker.Start();
            worker.Join();
            return (ok, report);
        });

        test("REC-CSV-UNIT-001", "Recorder CSV header stays one quoted cell when a unit contains a quote or comma", () =>
        {
            var bench = new Bench();
            bench.ApplyCalculatedVariables([new("Inch", "[Plant/EgoTravel] * 39.37", "in\""), new("Pair", "[Plant/EgoSpeed]", "km/h, raw")]);
            bench.Recorder.Channels.Clear();
            bench.Recorder.Channels.AddRange(["Calculated/Inch", "Calculated/Pair"]);
            bench.Recorder.Start();
            bench.Run(0.1);
            var lines = bench.Recorder.Stop().ToCsv().Split('\n');
            var header = SplitCsv(lines[0]);
            // Two selected channels plus their automatic validity channels.
            bool cells = header.Count == 5 && header[1] == "Calculated/Inch [in\"]" && header[2] == "Calculated/Pair [km/h, raw]";
            bool rows = lines.Skip(1).Where(l => l.Length > 0).All(l => l.Split(',').Length == header.Count);
            return (cells && rows, $"header cells={header.Count}; units preserved={cells}; rows match header={rows}");

            static List<string> SplitCsv(string line)
            {
                var result = new List<string>();
                var cell = new System.Text.StringBuilder();
                bool quoted = false;
                for (int i = 0; i < line.Length; i++)
                {
                    char c = line[i];
                    if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
                    else if (c == '"') quoted = !quoted;
                    else if (c == ',' && !quoted) { result.Add(cell.ToString()); cell.Clear(); }
                    else cell.Append(c);
                }
                result.Add(cell.ToString());
                return result;
            }
        });

        test("DBC-INT-RANGE-001", "DBC numbers beyond 32 bits are rejected with the line number, not a runtime overflow", () =>
        {
            int diagnosed = 0;
            (string From, string To)[] mutations =
            [
                ("RDR_ObjDistance : 0|16", "RDR_ObjDistance : 4294967296|16"),
                ("RDR_ObjDistance : 0|16", "RDR_ObjDistance : 0|99999999999"),
                ("BA_DEF_ BO_", "SIG_VALTYPE_ 99999999999 RDR_ObjDistance : 1;\nBA_DEF_ BO_")
            ];
            foreach (var (from, to) in mutations)
                try { DbcDatabase.Parse(DbcDatabase.SampleDbc.Replace(from, to)); }
                catch (InvalidDataException e) when (e.Message.StartsWith("Line ", StringComparison.Ordinal)) { diagnosed++; }
            return (diagnosed == mutations.Length, $"{diagnosed}/{mutations.Length} rejected as InvalidDataException with a line number");
        });
    }
}
