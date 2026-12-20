using System.Globalization;
using System.Net;
using System.Text;

namespace Hil.Core;

// #80: AutomationDesk-style report library — evaluation plots shared by the HTML and PDF reports,
// and a small self-contained PDF 1.4 writer (standard Helvetica, WinAnsi; no external package).

/// <summary>Drawing surface in top-left coordinates (points / pixels).</summary>
internal interface IPlotCanvas
{
    void Rect(double x, double y, double w, double h, string? fill, string? stroke);
    void Line(double x1, double y1, double x2, double y2, string color, double width = 1, bool dashed = false);
    void Polyline(IReadOnlyList<(double X, double Y)> points, string color, double width = 1.2, bool dashed = false);
    void Text(double x, double y, double size, string text, string color = "#1f2933", bool bold = false, bool alignRight = false);
}

internal static class PlotRenderer
{
    const double TitleHeight = 20, PanelGap = 10, AxisHeight = 16, LeftAxis = 62;

    public static double Height(EvaluationPlot plot, double panelHeight) =>
        TitleHeight + plot.Panels.Count * (panelHeight + PanelGap) + AxisHeight;

    static string N(double v) => v.ToString("G4", CultureInfo.InvariantCulture);

    public static void Draw(IPlotCanvas c, EvaluationPlot plot, double x, double y, double width, double panelHeight)
    {
        c.Text(x, y + 13, 10.5, plot.Title, bold: true);
        double left = x + LeftAxis, right = x + width - 8, top = y + TitleHeight;
        var times = plot.Panels.SelectMany(p => p.Series).SelectMany(s => s.Time).Where(double.IsFinite)
            .Append(plot.WindowStart).Append(plot.WindowEnd).ToArray();
        double t0 = times.Min(), t1 = times.Max();
        if (t1 - t0 < 1e-9) t1 = t0 + 1;
        double X(double t) => left + (right - left) * (t - t0) / (t1 - t0);
        double bottom = top;
        for (int k = 0; k < plot.Panels.Count; k++)
        {
            var panel = plot.Panels[k];
            double py = top + k * (panelHeight + PanelGap);
            bottom = py + panelHeight;
            var values = panel.Series.SelectMany(s => s.Values).Where(double.IsFinite).ToArray();
            double lo = values.Length == 0 ? 0 : values.Min(), hi = values.Length == 0 ? 1 : values.Max();
            if (hi - lo < 1e-9) { hi += 1; lo -= 1; }
            double pad = (hi - lo) * 0.08; lo -= pad; hi += pad;
            double Y(double v) => py + panelHeight * (1 - (v - lo) / (hi - lo));
            c.Rect(left, py, right - left, panelHeight, "#ffffff", null);
            if (plot.WindowEnd > plot.WindowStart)
                c.Rect(X(plot.WindowStart), py, X(plot.WindowEnd) - X(plot.WindowStart), panelHeight, "#e3f2fd", null);
            c.Rect(left, py, right - left, panelHeight, null, "#b0bec5");
            c.Text(left - 4, py + 9, 8, N(hi), "#546e7a", alignRight: true);
            c.Text(left - 4, py + panelHeight, 8, N(lo), "#546e7a", alignRight: true);
            c.Text(left + 4, py + 11, 8.5, panel.Unit.Length > 0 ? $"{panel.Label} [{panel.Unit}]" : panel.Label, "#37474f");
            foreach (var s in panel.Series)
            {
                var segment = new List<(double, double)>();
                for (int i = 0; i < Math.Min(s.Time.Length, s.Values.Length); i++)
                {
                    if (!double.IsFinite(s.Values[i]) || !double.IsFinite(s.Time[i]))
                    {
                        if (segment.Count > 1) c.Polyline(segment, s.Color, s.Dashed ? 1 : 1.4, s.Dashed);
                        segment = new();
                        continue;
                    }
                    segment.Add((X(s.Time[i]), Math.Clamp(Y(s.Values[i]), py, py + panelHeight)));
                }
                if (segment.Count > 1) c.Polyline(segment, s.Color, s.Dashed ? 1 : 1.4, s.Dashed);
            }
            // Legend, right-aligned on the panel's top line.
            double lx = right - 4;
            foreach (var s in panel.Series.Reverse().Where(s => s.Label != panel.Label))
            {
                c.Text(lx, py + 11, 8, s.Label, s.Color, alignRight: true);
                lx -= 8 + s.Label.Length * 4.3;
            }
        }
        // Marker labels are staggered below the panel label so neighbouring markers stay readable.
        int row = 0;
        foreach (var m in plot.Markers.OrderBy(m => m.Time))
        {
            if (m.Time < t0 || m.Time > t1) continue;
            c.Line(X(m.Time), top, X(m.Time), bottom, m.Color, 1, true);
            string label = $"{m.Label} {N(m.Time)} s";
            bool flip = X(m.Time) + 4 + label.Length * 4.3 > right;
            c.Text(X(m.Time) + (flip ? -3 : 3), top + 22 + 9 * (row++ % 3), 8, label, m.Color, alignRight: flip);
        }
        c.Text(left, bottom + 12, 8, N(t0) + " s", "#546e7a");
        c.Text(right, bottom + 12, 8, N(t1) + " s (phase time)", "#546e7a", alignRight: true);
        if (plot.WindowEnd > plot.WindowStart)
            c.Text((X(plot.WindowStart) + X(plot.WindowEnd)) / 2, bottom + 12, 8, $"window {N(plot.WindowStart)} … {N(plot.WindowEnd)} s", "#1565c0");
    }

    /// <summary>One plot with a panel per recorded channel (phase evidence capture).</summary>
    public static EvaluationPlot? FromRecording(string title, RecordingData data)
    {
        if (data.SampleCount < 2) return null;
        string[] colors = { "#1565c0", "#ef6c00", "#2e7d32", "#6a1b9a", "#455a64" };
        var panels = data.Channels.Select((ch, i) => new PlotPanel(ch.Path, ch.Unit,
            new[] { AutomationEvaluation.Series(ch.Path, data.Time, data.Values[i], colors[i % colors.Length]) })).ToArray();
        return new EvaluationPlot(title, panels, Array.Empty<PlotMarker>(), 0, 0);
    }
}

internal sealed class SvgCanvas : IPlotCanvas
{
    readonly StringBuilder b = new();
    static string F(double v) => v.ToString("F1", CultureInfo.InvariantCulture);
    static string E(string s) => WebUtility.HtmlEncode(s);

    public static string Render(EvaluationPlot plot, double width = 760, double panelHeight = 120)
    {
        var c = new SvgCanvas();
        double height = PlotRenderer.Height(plot, panelHeight) + 4;
        c.b.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(F(width)).Append("\" height=\"").Append(F(height))
         .Append("\" font-family=\"Segoe UI,Arial,sans-serif\" style=\"display:block;margin:6px 0 14px\">");
        PlotRenderer.Draw(c, plot, 0, 0, width, panelHeight);
        return c.b.Append("</svg>").ToString();
    }

    public void Rect(double x, double y, double w, double h, string? fill, string? stroke) =>
        b.Append("<rect x=\"").Append(F(x)).Append("\" y=\"").Append(F(y)).Append("\" width=\"").Append(F(w)).Append("\" height=\"").Append(F(h))
         .Append("\" fill=\"").Append(fill ?? "none").Append("\" stroke=\"").Append(stroke ?? "none").Append("\"/>");
    public void Line(double x1, double y1, double x2, double y2, string color, double width = 1, bool dashed = false) =>
        b.Append("<line x1=\"").Append(F(x1)).Append("\" y1=\"").Append(F(y1)).Append("\" x2=\"").Append(F(x2)).Append("\" y2=\"").Append(F(y2))
         .Append("\" stroke=\"").Append(color).Append("\" stroke-width=\"").Append(F(width)).Append(dashed ? "\" stroke-dasharray=\"4 3\"/>" : "\"/>");
    public void Polyline(IReadOnlyList<(double X, double Y)> points, string color, double width = 1.2, bool dashed = false)
    {
        b.Append("<polyline fill=\"none\" stroke=\"").Append(color).Append("\" stroke-width=\"").Append(F(width))
         .Append(dashed ? "\" stroke-dasharray=\"5 3" : "").Append("\" points=\"");
        foreach (var (x, y) in points) b.Append(F(x)).Append(',').Append(F(y)).Append(' ');
        b.Append("\"/>");
    }
    public void Text(double x, double y, double size, string text, string color = "#1f2933", bool bold = false, bool alignRight = false) =>
        b.Append("<text x=\"").Append(F(x)).Append("\" y=\"").Append(F(y)).Append("\" font-size=\"").Append(F(size)).Append("\" fill=\"").Append(color)
         .Append(bold ? "\" font-weight=\"600" : "").Append(alignRight ? "\" text-anchor=\"end" : "").Append("\">").Append(E(text)).Append("</text>");
}

/// <summary>Minimal PDF 1.4 writer: A4 pages, Helvetica / Helvetica-Bold (WinAnsi), lines, rectangles and text.</summary>
internal sealed class PdfDocument : IPlotCanvas
{
    public const double PageWidth = 595.28, PageHeight = 841.89;
    readonly List<StringBuilder> pages = new();
    StringBuilder Page => pages.Count > 0 ? pages[^1] : throw new InvalidOperationException("Add a page first.");
    public int PageCount => pages.Count;

    public void NewPage() => pages.Add(new StringBuilder());

    static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    static string Rgb(string hex)
    {
        int c = int.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return $"{F(((c >> 16) & 255) / 255.0)} {F(((c >> 8) & 255) / 255.0)} {F((c & 255) / 255.0)}";
    }

    // Helvetica AFM widths for ASCII 32..126 (1/1000 em).
    static readonly short[] Widths =
    {
        278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,
        278,278,584,584,584,556,1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,
        611,722,667,944,667,667,611,278,278,278,469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,
        556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584
    };

    public static double TextWidth(string text, double size, bool bold = false)
    {
        double w = 0;
        foreach (char ch in Encode(text)) w += ch is >= ' ' and <= '~' ? Widths[ch - 32] : 556;
        return w * size / 1000 * (bold ? 1.06 : 1);
    }

    /// <summary>Maps text to WinAnsi (CP1252) code points; unsupported characters become close ASCII.</summary>
    static string Encode(string text)
    {
        var b = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            switch (ch)
            {
                case '–': b.Append('\u0096'); break;
                case '—': b.Append('\u0097'); break;
                case '…': b.Append('\u0085'); break;
                case '’': b.Append('\u0092'); break;
                case '‘': b.Append('\u0091'); break;
                case '“': b.Append('\u0093'); break;
                case '”': b.Append('\u0094'); break;
                case '•': b.Append('\u0095'); break;
                case '€': b.Append('\u0080'); break;
                case '→': b.Append("->"); break;
                case '←': b.Append("<-"); break;
                case '≤': b.Append("<="); break;
                case '≥': b.Append(">="); break;
                case '≠': b.Append("!="); break;
                case '⚠': b.Append("!"); break;
                case 'Δ': b.Append('d'); break;
                default:
                    b.Append(ch is >= ' ' and <= '~' || ch is >= ' ' and <= 'ÿ' ? ch : '?');
                    break;
            }
        }
        return b.ToString();
    }

    static string Literal(string text)
    {
        var b = new StringBuilder("(");
        foreach (char ch in Encode(text))
        {
            if (ch is '(' or ')' or '\\') b.Append('\\').Append(ch);
            else if (ch < ' ' || ch > '~') b.Append('\\').Append(Convert.ToString(ch, 8).PadLeft(3, '0'));
            else b.Append(ch);
        }
        return b.Append(')').ToString();
    }

    public void Rect(double x, double y, double w, double h, string? fill, string? stroke)
    {
        if (fill is not null) Page.Append(Rgb(fill)).Append(" rg ").Append(F(x)).Append(' ').Append(F(PageHeight - y - h)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re f\n");
        if (stroke is not null) Page.Append(Rgb(stroke)).Append(" RG 0.6 w [] 0 d ").Append(F(x)).Append(' ').Append(F(PageHeight - y - h)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re S\n");
    }

    public void Line(double x1, double y1, double x2, double y2, string color, double width = 1, bool dashed = false) =>
        Page.Append(Rgb(color)).Append(" RG ").Append(F(width)).Append(" w ").Append(dashed ? "[3 2] 0 d " : "[] 0 d ")
            .Append(F(x1)).Append(' ').Append(F(PageHeight - y1)).Append(" m ").Append(F(x2)).Append(' ').Append(F(PageHeight - y2)).Append(" l S\n");

    public void Polyline(IReadOnlyList<(double X, double Y)> points, string color, double width = 1.2, bool dashed = false)
    {
        if (points.Count < 2) return;
        Page.Append(Rgb(color)).Append(" RG ").Append(F(width)).Append(" w 1 j ").Append(dashed ? "[4 2] 0 d " : "[] 0 d ");
        Page.Append(F(points[0].X)).Append(' ').Append(F(PageHeight - points[0].Y)).Append(" m");
        for (int i = 1; i < points.Count; i++) Page.Append(' ').Append(F(points[i].X)).Append(' ').Append(F(PageHeight - points[i].Y)).Append(" l");
        Page.Append(" S\n");
    }

    public void Text(double x, double y, double size, string text, string color = "#1f2933", bool bold = false, bool alignRight = false)
    {
        if (alignRight) x -= TextWidth(text, size, bold);
        Page.Append("BT /").Append(bold ? "F2 " : "F1 ").Append(F(size)).Append(" Tf ").Append(Rgb(color)).Append(" rg ")
            .Append(F(x)).Append(' ').Append(F(PageHeight - y)).Append(" Td ").Append(Literal(text)).Append(" Tj ET\n");
    }

    public byte[] Save(string title)
    {
        var latin1 = Encoding.Latin1;
        var output = new MemoryStream();
        var offsets = new List<long>();
        void Write(string s) { var bytes = latin1.GetBytes(s); output.Write(bytes, 0, bytes.Length); }
        void Obj(string body) { offsets.Add(output.Position); Write($"{offsets.Count} 0 obj\n{body}\nendobj\n"); }
        Write("%PDF-1.4\n%âãÏÓ\n");
        int n = pages.Count;
        // 1 catalog, 2 pages, 3/4 fonts, 5 info, then (page, content) pairs.
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, n).Select(i => $"{6 + 2 * i} 0 R")) + $"] /Count {n} >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        Obj($"<< /Title {Literal(title)} /Producer (Global Scalar HIL Testing Setup) /CreationDate (D:{DateTime.UtcNow:yyyyMMddHHmmss}Z) >>");
        for (int i = 0; i < n; i++)
        {
            string content = pages[i] + $"BT /F1 8 Tf 0.45 0.5 0.55 rg {F(PageWidth - 90)} 24 Td {Literal($"Page {i + 1} / {n}")} Tj ET\n";
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(PageWidth)} {F(PageHeight)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {7 + 2 * i} 0 R >>");
            Obj($"<< /Length {latin1.GetByteCount(content)} >>\nstream\n{content}endstream");
        }
        long xref = output.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long o in offsets) Write($"{o:D10} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info 5 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }
}

/// <summary>Flowing page layout on top of <see cref="PdfDocument"/> (top-left coordinates, A4, 40 pt margins).</summary>
internal sealed class PdfFlow
{
    public const double Margin = 40, ContentWidth = PdfDocument.PageWidth - 2 * Margin;
    public readonly PdfDocument Doc = new();
    double y;

    public PdfFlow() { Doc.NewPage(); y = Margin; }

    public void Ensure(double height)
    {
        if (y + height <= PdfDocument.PageHeight - Margin) return;
        Doc.NewPage();
        y = Margin;
    }

    public void Space(double h) => y += h;

    public void Heading(string text, double size, string color = "#1f2933")
    {
        Ensure(size + 14);
        y += size;
        Doc.Text(Margin, y, size, text, color, bold: true);
        y += 6;
    }

    public void Paragraph(string text, double size = 9, string color = "#1f2933")
    {
        foreach (var line in Wrap(text, ContentWidth, size, false))
        {
            Ensure(size + 3);
            y += size + 2;
            Doc.Text(Margin, y, size, line, color);
        }
        y += 5;
    }

    public static List<string> Wrap(string text, double width, double size, bool bold)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = new StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (PdfDocument.TextWidth(candidate, size, bold) <= width) { line.Clear().Append(candidate); continue; }
                if (line.Length > 0) { lines.Add(line.ToString()); line.Clear(); }
                string rest = word;
                while (PdfDocument.TextWidth(rest, size, bold) > width && rest.Length > 1)
                {
                    int cut = rest.Length - 1;
                    while (cut > 1 && PdfDocument.TextWidth(rest[..cut], size, bold) > width) cut--;
                    lines.Add(rest[..cut]);
                    rest = rest[cut..];
                }
                line.Append(rest);
            }
            lines.Add(line.ToString());
        }
        return lines;
    }

    /// <summary>Table with wrapped cells; the header repeats after a page break.</summary>
    public void Table(string[] headers, double[] fractions, IEnumerable<(string[] Cells, string?[]? Colors)> rows, double size = 8)
    {
        double total = fractions.Sum();
        var widths = fractions.Select(f => ContentWidth * f / total).ToArray();
        void Row(string[] cells, string?[]? colors, bool header)
        {
            var wrapped = cells.Select((c, i) => Wrap(c, widths[i] - 6, size, header)).ToArray();
            double h = wrapped.Max(w => w.Count) * (size + 2) + 5;
            if (y + h > PdfDocument.PageHeight - Margin)
            {
                Doc.NewPage(); y = Margin;
                if (!header) Row(headers, null, true);
            }
            double x = Margin;
            for (int i = 0; i < cells.Length; i++)
            {
                Doc.Rect(x, y, widths[i], h, header ? "#eceff1" : null, "#cfd8dc");
                double ty = y + size + 2;
                foreach (var line in wrapped[i])
                {
                    Doc.Text(x + 3, ty, size, line, colors?[i] ?? "#1f2933", header || colors?[i] is not null);
                    ty += size + 2;
                }
                x += widths[i];
            }
            y += h;
        }
        Ensure(3 * (size + 7));
        Row(headers, null, true);
        foreach (var (cells, colors) in rows) Row(cells, colors, false);
        y += 8;
    }

    public void Plot(EvaluationPlot plot, double panelHeight = 70)
    {
        double h = PlotRenderer.Height(plot, panelHeight);
        Ensure(h + 6);
        PlotRenderer.Draw(Doc, plot, Margin, y, ContentWidth, panelHeight);
        y += h + 6;
    }
}

public static class AutomationReport
{
    public static string VerdictColor(Verdict v) => v switch
    {
        Verdict.Passed => "#1e7d32", Verdict.Failed => "#c62828", Verdict.Error => "#8e24aa", Verdict.Aborted => "#ef6c00", _ => "#546e7a"
    };

    static string N(double v, string f = "F2") => v.ToString(f, CultureInfo.InvariantCulture);

    /// <summary>Evaluation plots as inline SVG for the HTML report.</summary>
    public static string EvaluationPlotsHtml(SequenceResult r)
    {
        var b = new StringBuilder();
        foreach (var x in r.Blocks.Where(x => x.Plot is not null))
            b.Append("<p style=\"margin:10px 0 0\"><b>Block ").Append(x.Index + 1).Append("</b> · <span style=\"color:").Append(VerdictColor(x.Verdict))
             .Append(";font-weight:600\">").Append(x.Verdict).Append("</span> · ").Append(WebUtility.HtmlEncode(x.Evidence)).Append("</p>")
             .Append(SvgCanvas.Render(x.Plot!));
        return b.ToString();
    }

    public static string StepTableHtml(SequenceResult r)
    {
        var b = new StringBuilder("<table><tr><th>Step</th><th>Name</th><th>Verdict</th><th>Passed</th><th>Failed</th><th>Errors</th></tr>");
        foreach (var s in r.Steps)
            b.Append("<tr><td>").Append(s.Number).Append("</td><td>").Append(WebUtility.HtmlEncode(s.Name)).Append("</td><td style=\"color:")
             .Append(s.Executed ? VerdictColor(s.Verdict) : "#90a4ae").Append(";font-weight:600\">").Append(s.Status).Append("</td><td>")
             .Append(s.Passed).Append("</td><td>").Append(s.Failed).Append("</td><td>").Append(s.Errors).Append("</td></tr>");
        return b.Append("</table>").ToString();
    }

    /// <summary>PDF version of the Automation report, with the same report options as the HTML report.</summary>
    public static byte[] Pdf(IEnumerable<SequenceResult> results, string title = "Test report", ReportOptions? options = null)
    {
        var o = options ?? ReportOptions.Default;
        var list = results.ToList();
        var flow = new PdfFlow();
        flow.Heading(title, 18);
        flow.Paragraph($"Generated {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} · Global Scalar HIL Testing Setup · virtual model only, not production ECU validation. Report contents: {o.Describe()}.", 8.5, "#546e7a");
        flow.Table(new[] { "Sequence", "Verdict", "Virtual time", "Blocks", "Steps" }, new[] { 3.0, 1, 1, 0.7, 2.3 },
            list.Select(r => (new[] { r.Name, r.Verdict.ToString(), N(r.VirtualDuration) + " s", r.Blocks.Count.ToString(CultureInfo.InvariantCulture),
                r.Steps.Count == 0 ? "–" : string.Join(", ", r.Steps.Select(s => $"{s.Name}: {s.Status}")) },
                (string?[]?)new string?[] { null, VerdictColor(r.Verdict), null, null, null })));
        foreach (var r in list)
        {
            flow.Ensure(120);
            flow.Heading($"{r.Name} — {r.Verdict}", 13, VerdictColor(r.Verdict));
            var setup = new StringBuilder($"Execution mode: {r.ExecutionMode} · Initial platform time: {N(r.InitialPlatformTime)} s");
            if (r.Pacing is { } pacing) setup.Append("\nTiming evidence: ").Append(pacing.Describe());
            if (o.IncludeSetupFingerprint)
            {
                setup.Append($"\nExecution application: {r.ApplicationName} · build SHA-256: {r.ApplicationBuildSha256 ?? "not applicable (standalone offline)"}");
                if (r.Evidence is { } e)
                    setup.Append($"\nRun ID: {e.RunId} · UTC start: {e.StartedUtc.ToString("O", CultureInfo.InvariantCulture)} · Initial scenario: {e.InitialScenario}")
                         .Append($"\nSequence SHA-256: {e.SequenceSha256}\nSetup SHA-256: {e.SetupSha256}\n{e.BusManipulation.Describe()}")
                         .Append("\nVirtual ECUs under test (Rx): ").Append(e.EcusUnderTest.Count == 0 ? "none" : string.Join(", ", e.EcusUnderTest));
            }
            flow.Paragraph(setup.ToString(), 8.5);
            if (o.IncludeStepSummary && r.Steps.Count > 0)
                flow.Table(new[] { "Step", "Name", "Verdict", "Passed", "Failed", "Errors" }, new[] { 0.6, 2.5, 1.2, 0.8, 0.8, 0.8 },
                    r.Steps.Select(s => (new[] { s.Number.ToString(CultureInfo.InvariantCulture), s.Name, s.Status, s.Passed.ToString(CultureInfo.InvariantCulture),
                        s.Failed.ToString(CultureInfo.InvariantCulture), s.Errors.ToString(CultureInfo.InvariantCulture) },
                        (string?[]?)new string?[] { null, null, s.Executed ? VerdictColor(s.Verdict) : "#90a4ae", null, null, null })));
            if (o.IncludeEvidenceTable)
            {
                bool steps = r.Steps.Count > 0;
                var headers = steps ? new[] { "#", "Step", "Block", "Verdict", "t [s]", "Evidence" } : new[] { "#", "Phase", "Block", "Verdict", "t [s]", "Evidence" };
                flow.Table(headers, new[] { 0.35, 0.9, 2.6, 0.75, 0.55, 3.6 },
                    r.Blocks.Select(x => (new[] { (x.Index + 1).ToString(CultureInfo.InvariantCulture),
                        steps ? x.Step ?? "–" : x.Phase == 0 ? "–" : x.Phase.ToString(CultureInfo.InvariantCulture),
                        x.Block, x.Verdict.ToString(), N(x.Time), x.Evidence },
                        (string?[]?)new string?[] { null, null, null, VerdictColor(x.Verdict), null, null })), 7.5);
            }
            if (o.IncludeEvaluationPlots)
                foreach (var x in r.Blocks.Where(x => x.Plot is not null))
                {
                    flow.Ensure(150);
                    flow.Paragraph($"Block {x.Index + 1} · {x.Verdict} · {x.Evidence}", 8, VerdictColor(x.Verdict));
                    flow.Plot(x.Plot!);
                }
            if (o.IncludeSignalPlots)
            {
                if (r.Phases.Count == 0 && PlotRenderer.FromRecording("Evidence capture", r.Capture) is { } single) flow.Plot(single, 48);
                foreach (var phase in r.Phases)
                    if (PlotRenderer.FromRecording($"Phase {phase.Number}: {phase.Scenario} ({N(phase.Duration)} s, {phase.Capture.SampleCount} samples)", phase.Capture) is { } plot)
                        flow.Plot(plot, 48);
            }
        }
        return flow.Doc.Save(title);
    }
}
