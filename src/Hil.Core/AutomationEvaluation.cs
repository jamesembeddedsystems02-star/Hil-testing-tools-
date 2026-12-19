using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hil.Core;

// #80: AutomationDesk-style Evaluation library, Framework Builder test steps, report options and step exchange.

/// <summary>One curve of an evaluation plot (signal, reference or limit line).</summary>
public sealed record PlotSeries(string Label, double[] Time, double[] Values, string Color, bool Dashed = false);

/// <summary>One y-axis panel of an evaluation plot; panels share the phase-local time axis.</summary>
public sealed record PlotPanel(string Label, string Unit, IReadOnlyList<PlotSeries> Series);

/// <summary>Vertical marker such as the first violation, a trigger or a settling instant.</summary>
public sealed record PlotMarker(double Time, string Label, string Color = "#c62828");

/// <summary>Report plot produced by an evaluation block. Times are phase-local seconds; the window is shaded.</summary>
public sealed record EvaluationPlot(string Title, IReadOnlyList<PlotPanel> Panels, IReadOnlyList<PlotMarker> Markers,
    double WindowStart, double WindowEnd);

/// <summary>Verdict of one Framework Builder step (Setup, Stimulus, Evaluation, Cleanup, …).</summary>
public sealed record StepResult(int Number, string Name, int BlockIndex, bool Executed, Verdict Verdict, int Passed, int Failed, int Errors)
{
    public string Status => Executed ? Verdict.ToString() : "Not run";
}

/// <summary>Report library: which contents an HTML or PDF report includes.</summary>
public sealed record ReportOptions
{
    public bool IncludeStepSummary { get; init; } = true;
    public bool IncludeEvidenceTable { get; init; } = true;
    public bool IncludeEvaluationPlots { get; init; } = true;
    public bool IncludeSignalPlots { get; init; } = true;
    public bool IncludeSetupFingerprint { get; init; } = true;
    public static ReportOptions Default { get; } = new();

    public string Describe() => string.Join(", ", new[]
    {
        IncludeStepSummary ? "step verdicts" : null, IncludeEvidenceTable ? "evidence table" : null,
        IncludeEvaluationPlots ? "evaluation plots" : null, IncludeSignalPlots ? "signal plots" : null,
        IncludeSetupFingerprint ? "setup fingerprint" : null
    }.OfType<string>().DefaultIfEmpty("verdict summary only"));
}

/// <summary>Per-phase recording of the variables read by evaluation blocks, at the full 20 ms model rate.</summary>
public sealed class EvaluationTrace
{
    public const int MaxSamples = 180_100; // 3600 s at 20 ms
    readonly Variable[] variables;
    readonly Dictionary<string, int> index;
    readonly Func<double> clock;
    readonly List<double> time = new();
    readonly List<double>[] values;
    double origin;

    public EvaluationTrace(VariableRegistry registry, IReadOnlyList<string> paths, Func<double> clock)
    {
        this.clock = clock;
        variables = paths.Select(p => registry[p]).ToArray();
        index = paths.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i, StringComparer.Ordinal);
        values = paths.Select(_ => new List<double>()).ToArray();
    }

    public IReadOnlyList<string> Paths => variables.Select(v => v.Path).ToArray();
    public int Count => time.Count;
    public bool Truncated { get; private set; }
    public double Now => time.Count == 0 ? 0 : time[^1];

    public void Restart()
    {
        origin = clock();
        time.Clear();
        foreach (var list in values) list.Clear();
        Truncated = false;
        Sample();
    }

    // Before the first integration step, instantaneous setup writes define the phase's initial sample.
    internal void RefreshInitialSample()
    {
        if (time.Count != 1 || Math.Abs(clock() - origin) > 1e-9) return;
        for (int i = 0; i < variables.Length; i++) values[i][0] = variables[i].ReadForEvidence();
    }

    public void Sample()
    {
        if (time.Count >= MaxSamples) { Truncated = true; return; }
        time.Add(clock() - origin);
        for (int i = 0; i < variables.Length; i++) values[i].Add(variables[i].ReadForEvidence());
    }

    public double[] Time() => time.ToArray();
    public double[] Values(string path) => index.TryGetValue(path, out int i) ? values[i].ToArray()
        : throw new InvalidOperationException($"{path} is not recorded for evaluation.");
}

/// <summary>Reference curve for EvaluateReference: a step/linear table over phase time, or another variable.</summary>
public sealed class ReferenceSignal
{
    public string? Variable { get; private init; }
    public string Mode { get; private init; } = "linear";
    public IReadOnlyList<(double Time, double Value)> Points { get; private init; } = Array.Empty<(double, double)>();

    public static ReferenceSignal Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 24_000)
            throw new ArgumentException("Enter a reference: linear: 0=80; 15=80, step: 0=80; 5=60, or variable: Group/Name.");
        var split = text.Split(':', 2, StringSplitOptions.TrimEntries);
        if (split.Length != 2) throw new ArgumentException("Start the reference with linear:, step: or variable:.");
        string mode = split[0].ToLowerInvariant();
        if (mode == "variable")
        {
            if (split[1].Length == 0) throw new ArgumentException("Name the reference variable after variable:.");
            if (split[1].StartsWith('$') && !AutomationVariableAliases.ValidName(split[1][1..]))
                throw new ArgumentException($"Invalid Automation alias reference '{split[1]}'.");
            return new() { Variable = split[1], Mode = mode };
        }
        if (mode is not ("linear" or "step")) throw new ArgumentException("Reference kind must be linear, step or variable.");
        var items = split[1].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (items.Length is < 1 or > 512) throw new ArgumentException("Use 1–512 reference points (time=value).");
        var points = new (double, double)[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            var p = items[i].Split('=', 2, StringSplitOptions.TrimEntries);
            if (p.Length != 2 || !TryNumber(p[0], out double t) || !TryNumber(p[1], out double v))
                throw new ArgumentException("Enter each reference point as time=value with a decimal point.");
            if (t < 0 || t > SequenceRunner.MaxVirtualSeconds || (i > 0 && t <= points[i - 1].Item1))
                throw new ArgumentException("Reference times must be 0–3600 s and strictly increasing.");
            points[i] = (t, v);
        }
        return new() { Mode = mode, Points = points };
    }

    static bool TryNumber(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    /// <summary>Value of a table reference at phase time t; ends are held.</summary>
    public double At(double t)
    {
        var p = Points;
        if (t <= p[0].Time) return p[0].Value;
        for (int i = 1; i < p.Count; i++)
        {
            if (t >= p[i].Time) continue;
            if (Mode == "step") return p[i - 1].Value;
            return double.Lerp(p[i - 1].Value, p[i].Value, (t - p[i - 1].Time) / (p[i].Time - p[i - 1].Time));
        }
        return p[^1].Value;
    }
}

public static class AutomationEvaluation
{
    const string Signal = "#1565c0", Limit = "#c62828", Reference = "#2e7d32", Second = "#6a1b9a", Accent = "#ef6c00";

    public static bool IsCleanup(string? stepName) => string.Equals(stepName?.Trim(), "Cleanup", StringComparison.OrdinalIgnoreCase);

    /// <summary>Variables an evaluation reads besides <see cref="TestBlock.Variable"/>.</summary>
    public static IEnumerable<string> ExtraReferences(TestBlock b)
    {
        if (b.Kind == BlockKind.EvaluateEventWithin && !string.IsNullOrWhiteSpace(b.Variable2)) yield return b.Variable2.Trim();
        if (b.Kind == BlockKind.EvaluateReference)
        {
            ReferenceSignal? reference = null;
            try { reference = ReferenceSignal.Parse(b.Text); } catch (ArgumentException) { }
            if (reference?.Variable is { } v) yield return v;
        }
    }

    /// <summary>Checks an evaluation block's own parameters (variables are checked against the registry elsewhere).</summary>
    public static string? ValidateShape(TestBlock b)
    {
        static bool Seconds(double t) => double.IsFinite(t) && t >= 0 && t <= SequenceRunner.MaxVirtualSeconds;
        if (!Seconds(b.Time) || !Seconds(b.Time2)) return "Evaluation times must be within 0..3600 s (phase time).";
        if (b.Time2 > 0 && b.Time2 <= b.Time) return "The window end (Time 2) must be after the window start (Time), or 0 for 'until now'.";
        if (!double.IsFinite(b.Value) || !double.IsFinite(b.Value2) || !double.IsFinite(b.Tolerance) || !double.IsFinite(b.Limit))
            return "Evaluation values must be finite numbers.";
        bool limit = b.Limit > 0 && b.Limit <= SequenceRunner.MaxVirtualSeconds;
        switch (b.Kind)
        {
            case BlockKind.EvaluateBand:
                if (b.Value > b.Value2) return "Band: the lower limit (Value) must not exceed the upper limit (Value 2).";
                break;
            case BlockKind.EvaluateReference:
                try { ReferenceSignal.Parse(b.Text); }
                catch (ArgumentException e) { return e.Message; }
                if (b.Tolerance < 0 || b.Value2 < 0 || b.Value2 > 100) return "Reference: use a nonnegative absolute tolerance and a relative tolerance of 0–100 %.";
                if (b.Tolerance == 0 && b.Value2 == 0) return "Reference: enter an absolute (Tolerance) or relative (Value 2, %) tolerance.";
                break;
            case BlockKind.EvaluateRiseTime:
                if (!limit) return "Rise time: enter a time limit greater than 0 s.";
                break;
            case BlockKind.EvaluateSettling:
                if (b.Tolerance <= 0) return "Settling: enter a settling band (Tolerance) greater than 0.";
                if (!limit) return "Settling: enter a time limit greater than 0 s.";
                break;
            case BlockKind.EvaluateEventWithin:
                if (string.IsNullOrWhiteSpace(b.Variable2)) return "Event: select the event variable (Variable 2).";
                if (b.Variable2.StartsWith('$') && !AutomationVariableAliases.ValidName(b.Variable2[1..]))
                    return $"Invalid Automation alias reference '{b.Variable2}'.";
                if (!SequenceRunner.Operators.Contains(b.Operator2)) return $"Event: unknown operator '{b.Operator2}' (Operator 2).";
                if (!limit) return "Event: enter the maximum delay (Limit) greater than 0 s.";
                break;
        }
        return null;
    }

    static string N(double x) => x.ToString("G6", CultureInfo.InvariantCulture);
    static string S(double t) => t.ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>Evaluates a recorded phase. Windows are phase-local; data after "now" is not yet recorded.</summary>
    public static BlockResult Evaluate(TestBlock b, int index, EvaluationTrace trace, IReadOnlyDictionary<string, string> aliases,
        VariableRegistry registry, double benchTime, double? iterationStart = null)
    {
        string d = b.Describe();
        int outsideInvalid = 0;
        double offset = iterationStart ?? 0;
        double now = trace.Now, t1 = offset + b.Time, t2 = b.Time2 > 0 ? offset + b.Time2 : now;
        string scope = iterationStart.HasValue
            ? $" Iteration-relative [{S(b.Time)}, {S(t2 - offset)}] s; phase window [{S(t1)}, {S(t2)}] s (origin {S(offset)} s)."
            : "";
        BlockResult Result(Verdict v, string evidence, EvaluationPlot? plot = null) => new(index, d, v, benchTime,
            evidence + scope + (outsideInvalid > 0 ? $" {outsideInvalid} invalid sample(s) outside evaluated ranges (not used)." : "")) { Plot = plot };
        string Resolve(string reference) => AutomationVariableAliases.Resolve(reference, aliases)
            ?? throw new InvalidOperationException($"Unmapped Automation alias '{reference}'.");

        if (trace.Truncated) return Result(Verdict.Error, "The evaluation recording exceeded 3600 s in this phase.");
        if (t1 > now + 1e-9)
            return Result(Verdict.Error, $"The evaluation window starts at {S(t1)} s, but this phase has recorded only {S(now)} s. Add a Wait or stimulus before the evaluation block.");
        if (iterationStart.HasValue && now <= offset + 1e-9)
            return Result(Verdict.Error, "No platform step recorded in this loop iteration; add a Wait or stimulus.");
        if (t2 > now + 1e-9)
            return Result(Verdict.Error, $"The evaluation window ends at {S(t2)} s, but this phase has recorded only {S(now)} s. " +
                "Add a Wait or stimulus before the evaluation block.");
        var T = trace.Time();
        int i0 = Array.FindIndex(T, t => t >= t1 - 1e-9), i1 = Array.FindLastIndex(T, t => t <= t2 + 1e-9);
        if (i0 < 0 || i1 < i0) return Result(Verdict.Error, $"No samples recorded in [{S(t1)}, {S(t2)}] s.");
        string path = Resolve(b.Variable);
        var variable = registry[path];
        var V = trace.Values(path);
        // The full phase is plotted, but only the requested evaluation ranges
        // determine validity. Never let an invalid sample in a required range pass.
        string? InvalidEvidence(string source, double[] samples, int from, int to)
        {
            int bad = -1;
            for (int i = 0; i < samples.Length; i++)
            {
                if (double.IsFinite(samples[i])) continue;
                if (i < from || i > to) outsideInvalid++;
                else if (bad < 0) bad = i;
            }
            return bad < 0 ? null : $"Invalid recorded evidence: {source} at t = {S(T[bad])} s. Guard the expression or record a valid evaluation range.";
        }
        if (InvalidEvidence(path, V, i0, i1) is { } invalid) return Result(Verdict.Error, invalid);
        string unit = variable.Unit;
        string label = b.Variable == path ? path : $"{b.Variable} ({path})";

        switch (b.Kind)
        {
            case BlockKind.EvaluateBand:
            {
                double lo = b.Value, hi = b.Value2, min = double.MaxValue, max = double.MinValue;
                int bad = 0, first = -1, n = i1 - i0 + 1;
                for (int i = i0; i <= i1; i++)
                {
                    min = Math.Min(min, V[i]); max = Math.Max(max, V[i]);
                    if (V[i] < lo - 1e-9 || V[i] > hi + 1e-9) { bad++; if (first < 0) first = i; }
                }
                var markers = first < 0 ? new List<PlotMarker>() : new List<PlotMarker> { new(T[first], "left band") };
                var plot = new EvaluationPlot($"{label} in band {N(lo)} … {N(hi)} {unit}", new[]
                {
                    new PlotPanel(label, unit, new[] { Series(label, T, V, Signal),
                        new PlotSeries("lower", new[] { t1, t2 }, new[] { lo, lo }, Limit, true),
                        new PlotSeries("upper", new[] { t1, t2 }, new[] { hi, hi }, Limit, true) })
                }, markers, t1, t2);
                return first < 0
                    ? Result(Verdict.Passed, $"{n} samples in [{S(t1)}, {S(t2)}] s within {N(lo)} … {N(hi)} {unit} (min {N(min)}, max {N(max)}).", plot)
                    : Result(Verdict.Failed, $"Left the band at t = {S(T[first])} s ({b.Variable} = {N(V[first])} {unit}); " +
                        $"{bad}/{n} samples outside {N(lo)} … {N(hi)} (min {N(min)}, max {N(max)}).", plot);
            }
            case BlockKind.EvaluateReference:
            {
                var reference = ReferenceSignal.Parse(b.Text);
                double[] R = reference.Variable is { } rv ? trace.Values(Resolve(rv)) : T.Select(t => reference.At(t - offset)).ToArray();
                if (InvalidEvidence(reference.Variable ?? "reference", R, i0, i1) is { } invalidReference) return Result(Verdict.Error, invalidReference);
                var upper = new double[i1 - i0 + 1];
                var lower = new double[upper.Length];
                int bad = 0, first = -1, worst = i0;
                double maxError = -1;
                for (int i = i0; i <= i1; i++)
                {
                    double allowed = Math.Max(b.Tolerance, b.Value2 / 100 * Math.Abs(R[i]));
                    upper[i - i0] = R[i] + allowed; lower[i - i0] = R[i] - allowed;
                    double error = Math.Abs(V[i] - R[i]);
                    if (error > maxError) { maxError = error; worst = i; }
                    if (error > allowed + 1e-9) { bad++; if (first < 0) first = i; }
                }
                var window = T[i0..(i1 + 1)];
                string refLabel = reference.Variable is { } name ? name : "reference";
                var markers = first < 0 ? new List<PlotMarker>() : new List<PlotMarker> { new(T[first], "left tolerance") };
                var plot = new EvaluationPlot($"{label} vs {refLabel} (± {N(b.Tolerance)} {unit} abs, ± {N(b.Value2)} % rel)", new[]
                {
                    new PlotPanel(label, unit, new[] { Series(label, T, V, Signal), Series(refLabel, T, R, Reference, true),
                        Series("upper", window, upper, Limit, true), Series("lower", window, lower, Limit, true) })
                }, markers, t1, t2);
                string tol = $"± {N(b.Tolerance)} {unit} / ± {N(b.Value2)} %";
                return first < 0
                    ? Result(Verdict.Passed, $"Within {tol} of {refLabel} in [{S(t1)}, {S(t2)}] s; max |error| {N(maxError)} {unit} at t = {S(T[worst])} s.", plot)
                    : Result(Verdict.Failed, $"Left {tol} of {refLabel} at t = {S(T[first])} s ({b.Variable} = {N(V[first])}, reference {N(R[first])} {unit}); " +
                        $"{bad}/{i1 - i0 + 1} samples outside; max |error| {N(maxError)} {unit} at t = {S(T[worst])} s.", plot);
            }
            case BlockKind.EvaluateRiseTime:
            {
                if (i1 - i0 < 1) return Result(Verdict.Error, "Rise time needs at least two samples in the window.");
                double v0 = V[i0], final = b.Value, amp = final - v0;
                if (Math.Abs(amp) < 1e-9) return Result(Verdict.Error, $"{b.Variable} is already at {N(final)} {unit} at t = {S(t1)} s; the rise time is undefined.");
                double l10 = v0 + 0.1 * amp, l90 = v0 + 0.9 * amp, sign = Math.Sign(amp);
                double? c10 = Crossing(T, V, i0, i1, l10, sign, i0);
                double? c90 = c10 is null ? null : Crossing(T, V, Array.FindIndex(T, t => t >= c10.Value - 1e-12), i1, l90, sign, i0);
                var markers = new List<PlotMarker>();
                if (c10 is { } m10) markers.Add(new(m10, "10 %", Accent));
                if (c90 is { } m90) markers.Add(new(m90, "90 %", Accent));
                var plot = new EvaluationPlot($"Rise time of {label}: {N(v0)} → {N(final)} {unit}", new[]
                {
                    new PlotPanel(label, unit, new[] { Series(label, T, V, Signal),
                        new PlotSeries("10 %", new[] { t1, t2 }, new[] { l10, l10 }, Accent, true),
                        new PlotSeries("90 %", new[] { t1, t2 }, new[] { l90, l90 }, Accent, true),
                        new PlotSeries("final", new[] { t1, t2 }, new[] { final, final }, Reference, true) })
                }, markers, t1, t2);
                if (c90 is null)
                    return Result(Verdict.Failed, $"Did not reach 90 % of the step ({N(l90)} {unit}) in [{S(t1)}, {S(t2)}] s" +
                        (c10 is null ? $"; 10 % ({N(l10)}) not reached either." : $"; 10 % reached at t = {S(c10!.Value)} s."), plot);
                double rise = c90.Value - c10!.Value;
                string ev = FormattableString.Invariant($"Rise time 10–90 % = {rise:F3} s (t10 = {c10.Value:F3} s, t90 = {c90.Value:F3} s, step {N(v0)} → {N(final)} {unit}; limit {N(b.Limit)} s).");
                return Result(rise <= b.Limit + 1e-9 ? Verdict.Passed : Verdict.Failed, ev, plot);
            }
            case BlockKind.EvaluateSettling:
            {
                double final = b.Value, band = b.Tolerance;
                int lastOutside = -1;
                for (int i = i0; i <= i1; i++)
                    if (Math.Abs(V[i] - final) > band + 1e-9) lastOutside = i;
                double? settledAt = lastOutside == i1 ? null : lastOutside < 0 ? T[i0] : T[lastOutside + 1];
                var markers = settledAt is { } s ? new List<PlotMarker> { new(s, "settled", Reference) } : new List<PlotMarker>();
                if (b.Limit > 0 && t1 + b.Limit <= t2) markers.Add(new(t1 + b.Limit, "limit", Accent));
                var plot = new EvaluationPlot($"Settling of {label} into {N(final)} ± {N(band)} {unit}", new[]
                {
                    new PlotPanel(label, unit, new[] { Series(label, T, V, Signal),
                        new PlotSeries("upper", new[] { t1, t2 }, new[] { final + band, final + band }, Limit, true),
                        new PlotSeries("lower", new[] { t1, t2 }, new[] { final - band, final - band }, Limit, true) })
                }, markers, t1, t2);
                if (settledAt is null)
                    return Result(Verdict.Failed, $"Not settled within {N(final)} ± {N(band)} {unit} by t = {S(T[i1])} s ({b.Variable} = {N(V[i1])}).", plot);
                double settle = settledAt.Value - t1;
                return Result(settle <= b.Limit + 1e-9 ? Verdict.Passed : Verdict.Failed,
                    $"Settled within {N(final)} ± {N(band)} {unit} after {S(settle)} s (t = {S(settledAt.Value)} s; limit {N(b.Limit)} s).", plot);
            }
            case BlockKind.EvaluateEventWithin:
            {
                string eventPath = Resolve(b.Variable2!.Trim());
                var E = trace.Values(eventPath);
                 string eventUnit = registry[eventPath].Unit;
                string trigger = $"{b.Variable} {b.Operator} {N(b.Value)}", eventText = $"{b.Variable2} {b.Operator2} {N(b.Value2)}";
                int it = -1;
                for (int i = i0; i <= i1 && it < 0; i++)
                    if (SequenceRunner.Compare(V[i], b.Operator, b.Value, b.Tolerance)) it = i;
                var markers = new List<PlotMarker>();
                int ie = -1;
                double deadline = it < 0 ? t2 : T[it] + b.Limit;
                int eventEnd = it < 0 ? -1 : Array.FindLastIndex(T, t => t <= deadline + 1e-9);
                if (InvalidEvidence(eventPath, E, it < 0 ? 0 : it, eventEnd) is { } invalidEvent)
                    return Result(Verdict.Error, invalidEvent);
                if (it >= 0)
                {
                    markers.Add(new(T[it], "trigger", Signal));
                    markers.Add(new(deadline, "limit", Accent));
                    // Only the deadline interval can establish a passing event.
                    for (int j = it; j <= eventEnd && ie < 0; j++)
                        if (SequenceRunner.Compare(E[j], b.Operator2!, b.Value2)) ie = j;
                    if (ie >= 0) markers.Add(new(T[ie], "event", ie >= 0 && T[ie] <= deadline + 1e-9 ? Reference : Limit));
                }
                var plot = new EvaluationPlot($"{eventText} within {N(b.Limit)} s after {trigger}", new[]
                {
                    new PlotPanel(label, unit, new[] { Series(label, T, V, Signal),
                        new PlotSeries("threshold", new[] { 0, now }, new[] { b.Value, b.Value }, Signal, true) }),
                    new PlotPanel(b.Variable2!, eventUnit, new[] { Series(b.Variable2!, T, E, Second),
                        new PlotSeries("threshold", new[] { 0, now }, new[] { b.Value2, b.Value2 }, Second, true) })
                }, markers, t1, t2);
                if (it < 0) return Result(Verdict.Failed, $"Trigger {trigger} not observed in [{S(t1)}, {S(t2)}] s.", plot);
                if (ie >= 0 && T[ie] <= deadline + 1e-9)
                    return Result(Verdict.Passed, FormattableString.Invariant(
                        $"Trigger at t = {T[it]:F2} s; event {eventText} at t = {T[ie]:F2} s (delay {T[ie] - T[it]:F2} s ≤ {N(b.Limit)} s)."), plot);
                if (now < deadline - 1e-9)
                    return Result(Verdict.Error, $"Trigger at t = {S(T[it])} s, but the phase has recorded only {S(now)} s of the {N(b.Limit)} s limit. Add a Wait before the evaluation.", plot);
                return Result(Verdict.Failed, $"Trigger at t = {S(T[it])} s; event {eventText} not observed within {N(b.Limit)} s.", plot);
            }
            default:
                throw new NotSupportedException($"{b.Kind} is not an evaluation block.");
        }
    }

    // Only the first sample of the window has no predecessor to interpolate from. A search that
    // resumes later (the 90 % level after the 10 % crossing) may find the level already passed at
    // its first sample: both crossings then lie in the same sample interval and are interpolated alike.
    static double? Crossing(double[] T, double[] V, int from, int to, double level, double sign, int windowStart)
    {
        if (from < 0) return null;
        for (int i = from; i <= to; i++)
        {
            if ((V[i] - level) * sign < 0) continue;
            if (i <= windowStart) return T[i];
            double a = V[i - 1], c = V[i];
            double f = Math.Abs(c - a) < 1e-12 ? 1 : (level - a) / (c - a);
            return T[i - 1] + f * (T[i] - T[i - 1]);
        }
        return null;
    }

    /// <summary>Min/max-preserving decimation so violations stay visible in report plots.</summary>
    public static PlotSeries Series(string label, double[] t, double[] v, string color, bool dashed = false, int maxPoints = 900)
    {
        int n = Math.Min(t.Length, v.Length);
        if (n <= maxPoints) return new(label, t[..n], v[..n], color, dashed);
        int buckets = maxPoints / 2, size = (int)Math.Ceiling((double)n / buckets);
        var ti = new List<double>(maxPoints + 2);
        var vi = new List<double>(maxPoints + 2);
        for (int start = 0; start < n; start += size)
        {
            int end = Math.Min(n, start + size), lo = -1, hi = -1, invalid = -1;
            for (int i = start; i < end; i++)
            {
                if (!double.IsFinite(v[i])) { if (invalid < 0) invalid = i; continue; }
                if (lo < 0 || v[i] < v[lo]) lo = i;
                if (hi < 0 || v[i] > v[hi]) hi = i;
            }
            // Keep a gap marker in every bucket containing invalid samples.
            foreach (int i in new[] { lo, hi, invalid }.Where(i => i >= 0).Distinct().Order())
            {
                if (ti.Count > 0 && ti[^1] == t[i]) continue;
                ti.Add(t[i]); vi.Add(v[i]);
            }
        }
        return new(label, ti.ToArray(), vi.ToArray(), color, dashed);
    }

    /// <summary>Per-step verdicts: each top-level Step owns the blocks up to the next Step.</summary>
    public static IReadOnlyList<StepResult> StepVerdicts(IReadOnlyList<TestBlock> blocks, IReadOnlyList<BlockResult> results)
    {
        var starts = Enumerable.Range(0, blocks.Count).Where(i => blocks[i]?.Kind == BlockKind.Step).ToArray();
        var steps = new List<StepResult>();
        for (int k = 0; k < starts.Length; k++)
        {
            int start = starts[k], end = k + 1 < starts.Length ? starts[k + 1] : blocks.Count;
            var own = results.Where(r => r.Index >= start && r.Index < end).ToList();
            steps.Add(new(k + 1, blocks[start].Text.Trim(), start, own.Any(r => r.Index == start), Aggregate(own.Select(r => r.Verdict)),
                own.Count(r => r.Verdict == Verdict.Passed), own.Count(r => r.Verdict == Verdict.Failed),
                own.Count(r => r.Verdict is Verdict.Error or Verdict.Aborted)));
        }
        return steps.AsReadOnly();
    }

    public static Verdict Aggregate(IEnumerable<Verdict> verdicts)
    {
        var all = verdicts.ToList();
        return all.Contains(Verdict.Aborted) ? Verdict.Aborted : all.Contains(Verdict.Error) ? Verdict.Error
            : all.Contains(Verdict.Failed) ? Verdict.Failed : all.Contains(Verdict.Passed) ? Verdict.Passed : Verdict.Info;
    }
}

/// <summary>Framework Builder templates: reusable test skeletons with Setup, Stimulus, Evaluation and Cleanup steps.</summary>
public static class TestTemplates
{
    public sealed record Template(string Name, string Description, Func<IReadOnlyList<ScenarioDefinition>, TestSequence> Create);

    static TestBlock Step(string name) => new() { Kind = BlockKind.Step, Text = name };

    public static IReadOnlyList<Template> All { get; } = new[]
    {
        new Template("Framework test (Setup / Stimulus / Evaluation / Cleanup)",
            "Empty four-step test: download a scenario, stimulate, evaluate the recorded signals, then clean up (always runs).",
            scenarios => new TestSequence
            {
                Name = "TC_Template", Description = "Framework test: Setup, Stimulus, Evaluation and Cleanup steps. Cleanup always runs.",
                Blocks =
                {
                    Step("Setup"), new() { Kind = BlockKind.LoadScenario, Text = scenarios.FirstOrDefault()?.Name ?? "Manual follow (default)" },
                    Step("Stimulus"), new() { Kind = BlockKind.Wait, Time = 10 },
                    Step("Evaluation"),
                    new() { Kind = BlockKind.EvaluateBand, Variable = "Environment/Gap", Value = 5, Value2 = 1000, Time = 0, Time2 = 10 },
                    Step("Cleanup"), new() { Kind = BlockKind.Log, Variable = "Plant/EgoSpeed" }
                }
            }),
        new Template("Signal evaluation example (Lead vehicle brakes)",
            "Records 'Lead vehicle brakes' for 30 s, then evaluates a gap band, a speed reference, the braking reaction and the recovery.",
            _ => LeadBrakingEvaluation())
    };

    /// <summary>Evaluation-library example used by TC-AUT-08; the reference check fails by design and shows where.</summary>
    public static TestSequence LeadBrakingEvaluation() => new()
    {
        Name = "TC_EVAL_LeadBraking",
        Description = "Evaluation library: gap band 5–15 s, ego speed vs 100 km/h reference (fails by design), braking reaction within 1.5 s, rise time and settling towards 80 km/h.",
        Blocks =
        {
            Step("Setup"), new() { Kind = BlockKind.LoadScenario, Text = "Lead vehicle brakes" },
            Step("Stimulus"), new() { Kind = BlockKind.Wait, Time = 30 },
            Step("Evaluation"),
            new() { Kind = BlockKind.EvaluateBand, Variable = "Environment/Gap", Value = 5, Value2 = 1000, Time = 5, Time2 = 15 },
            new() { Kind = BlockKind.EvaluateReference, Variable = "Plant/EgoSpeed", Text = "linear: 0=100; 30=100", Tolerance = 2, Time = 0, Time2 = 15 },
            new() { Kind = BlockKind.EvaluateEventWithin, Variable = "Environment/LeadSpeed", Operator = "<", Value = 95,
                Variable2 = "ACC/AccelRequest", Operator2 = "<", Value2 = -0.5, Limit = 1.5, Time = 0, Time2 = 15 },
            new() { Kind = BlockKind.EvaluateRiseTime, Variable = "Plant/EgoSpeed", Value = 80, Time = 15, Time2 = 30, Limit = 10 },
            new() { Kind = BlockKind.EvaluateSettling, Variable = "Plant/EgoSpeed", Value = 80, Tolerance = 2, Time = 15, Time2 = 30, Limit = 15 },
            Step("Cleanup"), new() { Kind = BlockKind.Log, Variable = "Environment/Gap" }
        }
    };
}

/// <summary>Fine-grained exchange: one Framework Builder step as its own JSON file, for reuse and version control.</summary>
public static class TestStepExchange
{
    public const string Format = "gshil-automation-step";
    public const int MaxBlocks = 1000;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    sealed class StepFile
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public string Name { get; set; } = "";
        public List<TestBlock>? Blocks { get; set; }
    }

    /// <summary>The step containing block <paramref name="index"/>: its Step block up to the next Step.</summary>
    public static (int Start, int End) StepRange(IReadOnlyList<TestBlock> blocks, int index)
    {
        if (index < 0 || index >= blocks.Count) throw new ArgumentOutOfRangeException(nameof(index), "Select a block of a test step.");
        int start = index;
        while (start >= 0 && blocks[start].Kind != BlockKind.Step) start--;
        if (start < 0) throw new InvalidOperationException("The selected block is not inside a test step. Add a Step block first.");
        int end = start + 1;
        while (end < blocks.Count && blocks[end].Kind != BlockKind.Step) end++;
        return (start, end);
    }

    public static string Export(TestSequence sequence, int index)
    {
        var (start, end) = StepRange(sequence.Blocks, index);
        var blocks = sequence.Blocks.Skip(start).Take(end - start).Select(b => b.Clone()).ToList();
        return JsonSerializer.Serialize(new StepFile { Format = Format, Version = 1, Name = blocks[0].Text.Trim(), Blocks = blocks }, Json);
    }

    /// <summary>Reads and validates a step file; variables are checked by the caller against its project.</summary>
    public static List<TestBlock> Import(string json)
    {
        StepFile? file;
        try { file = JsonSerializer.Deserialize<StepFile>(json, Json); }
        catch (JsonException ex) { throw new InvalidDataException("Not a test step file: " + ex.Message); }
        if (file is null || file.Format != Format) throw new InvalidDataException($"Not a test step file (expected format '{Format}').");
        if (file.Version != 1) throw new InvalidDataException($"Unsupported test step file version {file.Version}.");
        var blocks = file.Blocks ?? throw new InvalidDataException("The step file has no blocks.");
        if (blocks.Count is 0 or > MaxBlocks) throw new InvalidDataException($"A step file holds 1–{MaxBlocks} blocks.");
        if (blocks[0]?.Kind != BlockKind.Step) throw new InvalidDataException("A step file must start with its Step block.");
        if (blocks.Skip(1).Any(b => b?.Kind == BlockKind.Step)) throw new InvalidDataException("A step file holds exactly one step.");
        for (int i = 0; i < blocks.Count; i++)
            if ((blocks[i] is { } b ? SequenceRunner.ValidateBlock(b) : "Missing block.") is { } problem)
                throw new InvalidDataException($"Step block {i + 1}: {problem}");
        if (SequenceRunner.Structure(blocks).Error is { } e) throw new InvalidDataException($"Step block {e.Index + 1}: {e.Message}");
        return blocks;
    }
}
