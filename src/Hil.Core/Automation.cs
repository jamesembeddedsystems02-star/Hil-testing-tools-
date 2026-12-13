using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hil.Core;

/// <summary>Sequence blocks, modelled on the AutomationDesk main/XIL libraries.</summary>
public enum BlockKind
{
    Comment,        // documentation only
    LoadScenario,   // ModelDesk-style download of a scenario (Text = scenario name); resets the platform
    Write,          // MAPort write: Variable := Value
    Wait,           // advance virtual time by Time seconds
    WaitUntil,      // advance until Variable Operator Value holds; fails after Time seconds (timeout)
    Check,          // evaluate Variable Operator Value now
    CheckWhile,     // Variable Operator Value must hold at every step for Time seconds
    Log             // record the current value of Variable in the result
}

public sealed class TestBlock
{
    public BlockKind Kind { get; set; }
    public string Variable { get; set; } = "";
    public string Operator { get; set; } = "==";
    public double Value { get; set; }
    public double Time { get; set; }
    public double Tolerance { get; set; }
    public string Text { get; set; } = "";

    public TestBlock Clone() => (TestBlock)MemberwiseClone();

    public string Describe()
    {
        string v = Value.ToString("G6", CultureInfo.InvariantCulture), t = Time.ToString("G6", CultureInfo.InvariantCulture);
        string tol = Tolerance > 0 ? $" ± {Tolerance.ToString("G4", CultureInfo.InvariantCulture)}" : "";
        return Kind switch
        {
            BlockKind.Comment => "// " + Text,
            BlockKind.LoadScenario => $"Load scenario '{Text}'",
            BlockKind.Write => $"Write {Variable} := {v}",
            BlockKind.Wait => $"Wait {t} s",
            BlockKind.WaitUntil => $"Wait until {Variable} {Operator} {v}{tol} (timeout {t} s)",
            BlockKind.Check => $"Check {Variable} {Operator} {v}{tol}",
            BlockKind.CheckWhile => $"Check {Variable} {Operator} {v}{tol} for {t} s",
            BlockKind.Log => $"Log {Variable}",
            _ => Kind.ToString()
        };
    }
}

public sealed class TestSequence
{
    public string Name { get; set; } = "New sequence";
    public string Description { get; set; } = "";
    public List<TestBlock> Blocks { get; set; } = new();
    public TestSequence Clone() => new() { Name = Name, Description = Description, Blocks = Blocks.Select(b => b.Clone()).ToList() };
}

public enum Verdict { Passed, Failed, Error, Info }

public sealed record BlockResult(int Index, string Block, Verdict Verdict, double Time, string Evidence)
{
    /// <summary>1-based block number as shown in the sequence builder.</summary>
    public int Number => Index + 1;
}

public sealed record SequenceResult(string Name, Verdict Verdict, IReadOnlyList<BlockResult> Blocks, double VirtualDuration,
    TimeSpan WallTime, RecordingData Capture)
{
    public string Summary => $"{Name}: {Verdict} ({Blocks.Count(b => b.Verdict == Verdict.Passed)} passed, " +
        $"{Blocks.Count(b => b.Verdict == Verdict.Failed)} failed, {Blocks.Count(b => b.Verdict == Verdict.Error)} errors)";
}

/// <summary>
/// Executes sequences on a fresh offline platform (like running AutomationDesk against VEOS):
/// deterministic, faster than real time and independent of the live workbench.
/// </summary>
public static class SequenceRunner
{
    public const double MaxVirtualSeconds = 3600;
    public static readonly string[] Operators = { "==", "!=", "<", "<=", ">", ">=" };
    public static readonly string[] CaptureChannels = { "Plant/EgoSpeed", "Environment/LeadSpeed", "Environment/Gap", "ACC/AccelRequest", "ACC/Mode" };

    public static bool Compare(double actual, string op, double expected, double tolerance = 0) => op switch
    {
        "==" => Math.Abs(actual - expected) <= tolerance + 1e-9,
        "!=" => Math.Abs(actual - expected) > tolerance + 1e-9,
        "<" => actual < expected + tolerance,
        "<=" => actual <= expected + tolerance + 1e-9,
        ">" => actual > expected - tolerance,
        ">=" => actual >= expected - tolerance - 1e-9,
        _ => throw new ArgumentException($"Unknown operator '{op}'.")
    };

    public static SequenceResult Run(TestSequence sequence, IEnumerable<ScenarioDefinition>? scenarios = null, ModelParameters? calibration = null)
    {
        var library = (scenarios ?? ScenarioLibrary.BuiltIn()).ToList();
        var bench = new Bench();
        if (calibration != null) bench.Model.Parameters = calibration;
        var results = new List<BlockResult>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bench.Recorder.Channels.Clear();
        bench.Recorder.Channels.AddRange(CaptureChannels);
        bench.Recorder.Downsample = 5;
        bench.Recorder.Start();
        bool aborted = false;
        for (int i = 0; i < sequence.Blocks.Count && !aborted; i++)
        {
            var block = sequence.Blocks[i];
            BlockResult r;
            try { r = Execute(bench, block, i, library); }
            catch (Exception ex) { r = new(i, block.Describe(), Verdict.Error, bench.Time, ex.Message); }
            results.Add(r);
            if (r.Verdict == Verdict.Error) aborted = true;
        }
        var capture = bench.Recorder.IsRecording ? bench.Recorder.Stop() : bench.Recorder.Last
            ?? new RecordingData(Array.Empty<(string, string)>(), Array.Empty<double>(), Array.Empty<double[]>(), DateTime.UtcNow);
        var verdict = results.Any(r => r.Verdict == Verdict.Error) ? Verdict.Error
            : results.Any(r => r.Verdict == Verdict.Failed) ? Verdict.Failed
            : results.Any(r => r.Verdict == Verdict.Passed) ? Verdict.Passed : Verdict.Info;
        return new(sequence.Name, verdict, results, bench.Time, watch.Elapsed, capture);
    }

    static BlockResult Execute(Bench bench, TestBlock b, int index, List<ScenarioDefinition> library)
    {
        string d = b.Describe();
        string Value(double x) => x.ToString("G6", CultureInfo.InvariantCulture);
        switch (b.Kind)
        {
            case BlockKind.Comment:
                return new(index, d, Verdict.Info, bench.Time, "");
            case BlockKind.LoadScenario:
            {
                var s = library.FirstOrDefault(x => string.Equals(x.Name, b.Text, StringComparison.OrdinalIgnoreCase))
                        ?? throw new KeyNotFoundException($"Scenario '{b.Text}' not found.");
                var channels = bench.Recorder.Channels.ToList();
                bench.LoadScenario(s);   // resets the platform (and the capture)
                bench.Recorder.Channels.Clear(); bench.Recorder.Channels.AddRange(channels);
                bench.Recorder.Start();
                return new(index, d, Verdict.Info, bench.Time, s.Description);
            }
            case BlockKind.Write:
                bench.Variables.Write(b.Variable, b.Value);
                return new(index, d, Verdict.Info, bench.Time, $"{b.Variable} = {Value(bench.Variables.Read(b.Variable))}");
            case BlockKind.Wait:
                CheckTime(bench, b.Time);
                bench.Run(b.Time);
                return new(index, d, Verdict.Info, bench.Time, "");
            case BlockKind.WaitUntil:
            {
                CheckTime(bench, b.Time);
                var v = bench.Variables[b.Variable];
                double end = bench.Time + b.Time;
                while (!Compare(v.Read(), b.Operator, b.Value, b.Tolerance))
                {
                    if (bench.Time >= end - 1e-9)
                        return new(index, d, Verdict.Failed, bench.Time, $"Timeout: {b.Variable} = {Value(v.Read())}");
                    bench.Step();
                }
                return new(index, d, Verdict.Passed, bench.Time, $"Reached at t = {bench.Time:F2} s ({b.Variable} = {Value(v.Read())})");
            }
            case BlockKind.Check:
            {
                double actual = bench.Variables.Read(b.Variable);
                bool ok = Compare(actual, b.Operator, b.Value, b.Tolerance);
                return new(index, d, ok ? Verdict.Passed : Verdict.Failed, bench.Time, $"{b.Variable} = {Value(actual)}");
            }
            case BlockKind.CheckWhile:
            {
                CheckTime(bench, b.Time);
                var v = bench.Variables[b.Variable];
                double end = bench.Time + b.Time, min = double.MaxValue, max = double.MinValue;
                while (true)
                {
                    double actual = v.Read();
                    min = Math.Min(min, actual); max = Math.Max(max, actual);
                    if (!Compare(actual, b.Operator, b.Value, b.Tolerance))
                        return new(index, d, Verdict.Failed, bench.Time, $"Violated at t = {bench.Time:F2} s: {b.Variable} = {Value(actual)}");
                    if (bench.Time >= end - 1e-9) break;
                    bench.Step();
                }
                return new(index, d, Verdict.Passed, bench.Time, $"Held for {b.Time} s (min {Value(min)}, max {Value(max)})");
            }
            case BlockKind.Log:
                return new(index, d, Verdict.Info, bench.Time, $"{b.Variable} = {Value(bench.Variables.Read(b.Variable))}");
            default:
                throw new NotSupportedException($"Block {b.Kind} is not supported.");
        }
    }

    static void CheckTime(Bench bench, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > MaxVirtualSeconds)
            throw new ArgumentOutOfRangeException(nameof(seconds), $"Time must be within 0..{MaxVirtualSeconds} s.");
        if (bench.Time + seconds > MaxVirtualSeconds) throw new InvalidOperationException("Sequence exceeds the 3600 s virtual time limit.");
    }

    // ---------- Built-in test library ----------
    static TestBlock Load(string scenario) => new() { Kind = BlockKind.LoadScenario, Text = scenario };
    static TestBlock Comment(string text) => new() { Kind = BlockKind.Comment, Text = text };
    static TestBlock Wait(double s) => new() { Kind = BlockKind.Wait, Time = s };
    static TestBlock Check(string v, string op, double x, double tol = 0) => new() { Kind = BlockKind.Check, Variable = v, Operator = op, Value = x, Tolerance = tol };
    static TestBlock Until(string v, string op, double x, double timeout) => new() { Kind = BlockKind.WaitUntil, Variable = v, Operator = op, Value = x, Time = timeout };
    static TestBlock While(string v, string op, double x, double s) => new() { Kind = BlockKind.CheckWhile, Variable = v, Operator = op, Value = x, Time = s };
    static TestBlock Write(string v, double x) => new() { Kind = BlockKind.Write, Variable = v, Value = x };
    static TestBlock Log(string v) => new() { Kind = BlockKind.Log, Variable = v };

    public static IReadOnlyList<TestSequence> BuiltIn() => new[]
    {
        new TestSequence { Name = "TC_ACC_Following", Description = "ACC settles behind a slower lead vehicle without contact.", Blocks =
        {
            Load("Manual follow (default)"), Comment("Lead at 50 km/h, ego set speed 80 km/h"),
            While("Simulation/Collision", "==", 0, 25), Check("Plant/EgoSpeed", "==", 50, 1.5),
            Check("Environment/Gap", ">=", 20), Check("ACC/Mode", "==", 1), Log("Environment/Gap")
        }},
        new TestSequence { Name = "TC_ACC_LeadBraking", Description = "Lead brakes to 30 km/h at 4 m/s² and recovers; no contact, gap stays above 5 m.", Blocks =
        {
            Load("Lead vehicle brakes"), While("Environment/Gap", ">", 5, 30), Check("Simulation/Collision", "==", 0), Log("Plant/EgoSpeed")
        }},
        new TestSequence { Name = "TC_AEB_StoppedVehicle_50kph", Description = "AEB/ACC stop before a stationary vehicle from 50 km/h.", Blocks =
        {
            Load("Stopped vehicle 50 km/h"), Until("Plant/EgoSpeed", "<=", 0.1, 15),
            Check("Simulation/Collision", "==", 0), Check("Environment/Gap", ">", 0), Log("Environment/Gap")
        }},
        new TestSequence { Name = "TC_AEB_Limit_100kph", Description = "Documents the AEB design limit: a collision is expected from 100 km/h (closing speed above ~65 km/h).", Blocks =
        {
            Load("Stopped vehicle 100 km/h"), Until("Simulation/Collision", "==", 1, 15), Check("Simulation/ImpactSpeed", ">", 0), Log("Simulation/ImpactSpeed")
        }},
        new TestSequence { Name = "TC_FI_RadarDropout", Description = "Radar invalid 5–8 s: controller degrades to zero request and recovers afterwards.", Blocks =
        {
            Load("Radar dropout"), Wait(6), Check("ACC/Mode", "==", 3), Check("ACC/AccelRequest", "==", 0),
            Until("ACC/Mode", "!=", 3, 3), Check("ACC/RadarValidIn", "==", 1)
        }},
        new TestSequence { Name = "TC_BUS_RadarTimeout", Description = "RDR_Object not sent 5–8 s: COM timeout (60 ms) substitutes invalid; recovers when frames return.", Blocks =
        {
            Load("Radar CAN message loss"), Wait(5.1), Check("ACC/RadarValidIn", "==", 0), Check("ACC/Mode", "==", 3),
            Wait(3), Check("ACC/RadarValidIn", "==", 1)
        }},
        new TestSequence { Name = "TC_AEB_Pedestrian", Description = "AEB brakes for a crossing pedestrian; no contact.", Blocks =
        {
            Load("Pedestrian crossing"), Until("ACC/AebActive", "==", 1, 8), While("Simulation/Collision", "==", 0, 7), Log("Plant/EgoSpeed")
        }},
        new TestSequence { Name = "TC_ACC_CutIn", Description = "A slower car cuts in 25 m ahead; ACC/AEB adapt without contact.", Blocks =
        {
            Load("Cut-in"), While("Simulation/Collision", "==", 0, 20), Check("Plant/EgoSpeed", "<=", 81), Log("Environment/Gap")
        }},
        new TestSequence { Name = "TC_CAL_TimeGap", Description = "Calibration: a larger time gap gives a larger steady-state gap.", Blocks =
        {
            Load("Manual follow (default)"), Write("Parameters/TimeGap", 2.5), Wait(40),
            Check("Environment/Gap", ">=", 36, 0.5), Check("Simulation/Collision", "==", 0)
        }},
    };

    // ---------- Persistence and reporting ----------
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string ToJson(IEnumerable<TestSequence> sequences) => JsonSerializer.Serialize(sequences.ToList(), Json);
    public static List<TestSequence> FromJson(string json)
    {
        var list = JsonSerializer.Deserialize<List<TestSequence>>(json, Json) ?? throw new InvalidDataException("Empty sequence file.");
        foreach (var s in list)
        {
            if (string.IsNullOrWhiteSpace(s.Name)) throw new InvalidDataException("Sequence without name.");
            foreach (var b in s.Blocks)
                if (b.Kind is BlockKind.WaitUntil or BlockKind.Check or BlockKind.CheckWhile && !Operators.Contains(b.Operator))
                    throw new InvalidDataException($"Unknown operator '{b.Operator}' in {s.Name}.");
        }
        return list;
    }

    /// <summary>Self-contained HTML report with verdict summary, block table and signal plots per sequence.</summary>
    public static string HtmlReport(IEnumerable<SequenceResult> results, string title = "Test report")
    {
        var list = results.ToList();
        var b = new StringBuilder();
        string E(string s) => WebUtility.HtmlEncode(s);
        string Color(Verdict v) => v switch { Verdict.Passed => "#1e7d32", Verdict.Failed => "#c62828", Verdict.Error => "#8e24aa", _ => "#546e7a" };
        b.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title><style>")
         .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#1f2933}table{border-collapse:collapse;width:100%;margin:8px 0 20px}")
         .Append("td,th{border:1px solid #cfd8dc;padding:4px 8px;text-align:left;font-size:13px}th{background:#eceff1}")
         .Append(".v{color:#fff;padding:1px 8px;border-radius:3px;font-weight:600}h2{border-bottom:2px solid #1565c0;padding-bottom:4px}")
         .Append("</style></head><body>");
        b.Append("<h1>").Append(E(title)).Append("</h1><p>Generated ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
         .Append(" · Global Scalar HIL Testing Setup · virtual model only, not production ECU validation.</p>");
        b.Append("<table><tr><th>Sequence</th><th>Verdict</th><th>Virtual time</th><th>Blocks</th></tr>");
        foreach (var r in list)
            b.Append("<tr><td>").Append(E(r.Name)).Append("</td><td><span class=v style=\"background:").Append(Color(r.Verdict)).Append("\">")
             .Append(r.Verdict).Append("</span></td><td>").Append(r.VirtualDuration.ToString("F2", CultureInfo.InvariantCulture)).Append(" s</td><td>")
             .Append(r.Blocks.Count).Append("</td></tr>");
        b.Append("</table>");
        foreach (var r in list)
        {
            b.Append("<h2>").Append(E(r.Name)).Append(" — <span class=v style=\"background:").Append(Color(r.Verdict)).Append("\">").Append(r.Verdict).Append("</span></h2>");
            b.Append("<table><tr><th>#</th><th>Block</th><th>Verdict</th><th>t [s]</th><th>Evidence</th></tr>");
            foreach (var x in r.Blocks)
                b.Append("<tr><td>").Append(x.Index + 1).Append("</td><td>").Append(E(x.Block)).Append("</td><td style=\"color:").Append(Color(x.Verdict))
                 .Append(";font-weight:600\">").Append(x.Verdict).Append("</td><td>").Append(x.Time.ToString("F2", CultureInfo.InvariantCulture))
                 .Append("</td><td>").Append(E(x.Evidence)).Append("</td></tr>");
            b.Append("</table>");
            b.Append(Plot(r.Capture));
        }
        b.Append("</body></html>");
        return b.ToString();
    }

    static string Plot(RecordingData data)
    {
        if (data.SampleCount < 2) return "";
        var b = new StringBuilder("<div style=\"display:flex;flex-wrap:wrap;gap:12px\">");
        string[] colors = { "#1565c0", "#ef6c00", "#2e7d32", "#6a1b9a", "#455a64" };
        for (int c = 0; c < data.Channels.Count; c++)
        {
            var values = data.Values[c];
            double min = values.Min(), max = values.Max();
            if (max - min < 1e-9) { max += 1; min -= 1; }
            double t0 = data.Time[0], t1 = data.Time[^1];
            var points = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                double x = 40 + 330 * (data.Time[i] - t0) / Math.Max(1e-9, t1 - t0);
                double y = 10 + 110 * (1 - (values[i] - min) / (max - min));
                points.Append(x.ToString("F1", CultureInfo.InvariantCulture)).Append(',').Append(y.ToString("F1", CultureInfo.InvariantCulture)).Append(' ');
            }
            b.Append("<svg width=\"380\" height=\"150\" style=\"border:1px solid #cfd8dc\"><text x=\"4\" y=\"140\" font-size=\"11\">")
             .Append(WebUtility.HtmlEncode($"{data.Channels[c].Path} [{data.Channels[c].Unit}]  {min:G4} … {max:G4}"))
             .Append("</text><polyline fill=\"none\" stroke=\"").Append(colors[c % colors.Length]).Append("\" stroke-width=\"1.5\" points=\"")
             .Append(points).Append("\"/></svg>");
        }
        return b.Append("</div>").ToString();
    }
}
