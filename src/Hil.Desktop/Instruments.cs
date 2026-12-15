using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>Base for ControlDesk-style instruments placed on a measurement layout.</summary>
internal abstract class Instrument : Border
{
    protected readonly Bench Bench;
    public InstrumentSpec Spec { get; set; }
    public event Action<Instrument>? Selected;
    readonly TextBlock caption;

    protected Instrument(Bench bench, InstrumentSpec spec, double width, double height)
    {
        Bench = bench; Spec = spec;
        Width = width; Height = height;
        Background = Brushes.White; BorderBrush = Ui.Line; BorderThickness = new Thickness(1);
        caption = new TextBlock { Text = string.IsNullOrWhiteSpace(spec.Title) ? spec.Type + ": " + string.Join(", ", spec.Variables.Select(Short)) : spec.Title,
            FontWeight = FontWeights.SemiBold, FontSize = 11.5, Margin = new Thickness(6, 3, 6, 3), TextTrimming = TextTrimming.CharacterEllipsis };
        MouseLeftButtonDown += (_, _) => Selected?.Invoke(this);
    }

    public bool IsSelected { set => BorderBrush = value ? Ui.Accent : Ui.Line; }

    protected void SetBody(UIElement body)
    {
        var dock = new DockPanel();
        var header = new Border { Background = Ui.PaneHeader, Child = caption };
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(body);
        Child = dock;
    }

    protected static string Short(string path) => path[(path.LastIndexOf('/') + 1)..];
    protected Variable Var(int i = 0) => Bench.Variables[Spec.Variables[i]];
    protected static string Format(Variable v, double value) => !double.IsFinite(value) ? "Invalid" : v.Path == "ACC/Mode" ? VariableRegistry.ModeName(value) : Ui.Num(value, Math.Abs(value) >= 100 ? "0.0" : "0.###");

    public virtual void OnStep() { }
    public abstract void Refresh();
    public virtual void Clear() { }

    public static Instrument Create(Bench bench, InstrumentSpec spec, WorkbenchViewModel? vm = null, Action? busChanged = null)
    {
        if (HilProject.IsBusInstrument(spec.Type))
            return new BusControlInstrument(bench, spec, vm ?? throw new ArgumentException("Bus controls need an attached workbench."), busChanged);
        foreach (var v in spec.Variables)
            if (!bench.Variables.Contains(v)) throw new KeyNotFoundException($"Variable '{v}' does not exist.");
        bool writable = bench.Variables[spec.Variables[0]].Writable;
        return spec.Type switch
        {
            "Time Plotter" => new TimePlotter(bench, spec),
            "XY Plotter" => new SamplePlot(bench, spec, true),
            "Index Plotter" => new SamplePlot(bench, spec, false),
            "Multistate Display" => new MultistateDisplay(bench, spec),
            "Gauge" => new Gauge(bench, spec),
            "Slider" when writable => new SliderInstrument(bench, spec),
            "Check Button" when writable => new CheckInstrument(bench, spec),
            "Lamp" => new Lamp(bench, spec),
            "Table Editor" => new TableEditor(bench, spec),
            _ => new Display(bench, spec)
        };
    }
}

/// <summary>Scrolling time plotter (10 s window), up to four signals with a shared auto-scaled axis.</summary>
internal sealed class TimePlotter : Instrument
{
    const double Window = 10, W = 470, H = 170, Left = 46, Bottom = 22;
    readonly VirtualPlotBuffer buffer;
    readonly Line triggerMarker = new() { Stroke = Brushes.DarkOrange, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 2 }, Visibility = Visibility.Collapsed };
    readonly Canvas canvas = new() { Width = W, Height = H, ClipToBounds = true, Background = Ui.Brush("#FBFCFD") };
    readonly Polyline[] lines;
    readonly List<Polyline> gapSegments = new();
    readonly TextBlock[] legend;
    readonly TextBlock yMax = new() { FontSize = 10, Foreground = Ui.Muted }, yMin = new() { FontSize = 10, Foreground = Ui.Muted }, xLabel = new() { FontSize = 10, Foreground = Ui.Muted };

    public TimePlotter(Bench bench, InstrumentSpec spec) : base(bench, spec, W + 12, H + 62)
    {
        buffer = new VirtualPlotBuffer(bench.Variables, spec.Variables.Take(4), spec.PlotRasterMs, spec.PlotTrigger);
        int n = Math.Min(4, spec.Variables.Count);
        lines = new Polyline[n]; legend = new TextBlock[n];
        for (int y = 0; y <= 4; y++)
            canvas.Children.Add(new Line { X1 = Left, X2 = W - 6, Y1 = 6 + y * (H - Bottom - 6) / 4, Y2 = 6 + y * (H - Bottom - 6) / 4, Stroke = Ui.Brush("#E3E8EE") });
        for (int x = 0; x <= 5; x++)
            canvas.Children.Add(new Line { X1 = Left + x * (W - 6 - Left) / 5, X2 = Left + x * (W - 6 - Left) / 5, Y1 = 6, Y2 = H - Bottom, Stroke = Ui.Brush("#EEF1F4") });
        Canvas.SetLeft(yMax, 2); Canvas.SetTop(yMax, 0); Canvas.SetLeft(yMin, 2); Canvas.SetTop(yMin, H - Bottom - 12);
        Canvas.SetLeft(xLabel, Left); Canvas.SetTop(xLabel, H - Bottom + 4);
        canvas.Children.Add(yMax); canvas.Children.Add(yMin); canvas.Children.Add(xLabel);
        var legendPanel = new WrapPanel { Margin = new Thickness(6, 0, 6, 2) };
        for (int i = 0; i < n; i++)
        {
            var style = spec.TraceStyles is { } styles && i < styles.Count ? styles[i] : null;
            var stroke = style?.Color switch
            {
                "Blue" => Brushes.RoyalBlue, "Red" => Brushes.Crimson,
                "Green" => Brushes.SeaGreen, "Purple" => Brushes.Purple,
                "Black" => Brushes.Black, _ => Ui.Series[i]
            };
            lines[i] = new Polyline { Stroke = stroke, StrokeThickness = 1.6,
                StrokeDashArray = style?.Pattern switch
                {
                    "Dash" => new DoubleCollection { 4, 2 },
                    "Dot" => new DoubleCollection { 1, 2 },
                    "Dash-dot" => new DoubleCollection { 4, 2, 1, 2 },
                    _ => null
                }
            };
            canvas.Children.Add(lines[i]);
            legend[i] = new TextBlock { Foreground = stroke, FontSize = 11, Margin = new Thickness(0, 0, 12, 0) };
            legendPanel.Children.Add(legend[i]);
        }
        canvas.Children.Add(triggerMarker);
        var stack = new DockPanel();
        DockPanel.SetDock(legendPanel, Dock.Bottom);
        stack.Children.Add(legendPanel);
        stack.Children.Add(canvas);
        SetBody(stack);
    }

    internal Polyline TraceLine(int index) => lines[index];

    internal VirtualPlotBuffer DisplayBuffer => buffer;
    public override void OnStep() => buffer.Sample(Bench.Time);

    public override void Clear() { buffer.Reset(); OnStep(); Refresh(); }

    public override void Refresh()
    {
        if (buffer.Points.Count == 0) OnStep();
        var history = buffer.Points;
        if (history.Count == 0) return;
        double min = double.MaxValue, max = double.MinValue;
        foreach (var h in history) foreach (var v in h.V) if (double.IsFinite(v)) { min = Math.Min(min, v); max = Math.Max(max, v); }
        if (min > max) { min = -1; max = 1; }
        if (Spec.YMin is double lo && Spec.YMax is double hi && hi > lo) { min = lo; max = hi; }   // fixed axis from instrument properties
        else
        {
            if (max - min < 1e-6) { max += 1; min -= 1; }
            double pad = (max - min) * 0.08; max += pad; min -= pad;
        }
        double t0 = buffer.SweepStart ?? Math.Max(0, history[^1].T - Window), t1 = t0 + Window;
        triggerMarker.Visibility = buffer.TriggerTime.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (buffer.TriggerTime is double triggerTime)
        {
            triggerMarker.X1 = triggerMarker.X2 = Left + (W - 6 - Left) * (triggerTime - t0) / Window;
            triggerMarker.Y1 = 6; triggerMarker.Y2 = H - Bottom;
        }
        foreach (var extra in gapSegments) canvas.Children.Remove(extra);
        gapSegments.Clear();
        for (int i = 0; i < lines.Length; i++)
        {
            var segments = new List<PointCollection>();
            PointCollection? pts = null;
            foreach (var h in history)
            {
                if (!double.IsFinite(h.V[i])) { pts = null; continue; }
                if (pts is null) { pts = new PointCollection(); segments.Add(pts); }
                pts.Add(new Point(Left + (W - 6 - Left) * (h.T - t0) / (t1 - t0), 6 + (H - Bottom - 6) * (1 - Math.Clamp((h.V[i] - min) / (max - min), -0.05, 1.05))));
            }
            lines[i].Points = segments.Count == 0 ? new PointCollection() : segments[0];
            foreach (var segment in segments.Skip(1))
            {
                var extra = new Polyline { Stroke = lines[i].Stroke, StrokeThickness = lines[i].StrokeThickness, StrokeDashArray = lines[i].StrokeDashArray, Points = segment };
                gapSegments.Add(extra); canvas.Children.Add(extra);
            }
            var v = Var(i);
            legend[i].Text = $"■ {Short(v.Path)} = {Format(v, history[^1].V[i])} {v.Unit}";
        }
        yMax.Text = Ui.Num(max, "0.#"); yMin.Text = Ui.Num(min, "0.#");
        xLabel.Text = $"{t0:F1}–{t1:F1} s · {buffer.Status}" + (buffer.TriggerTime is double tt ? $" @ {tt:F2} s" : "") + $" · {Spec.PlotRasterMs} ms";
    }
}

internal sealed class Display : Instrument
{
    readonly TextBlock value = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 4, 10, 0) };
    readonly TextBlock unit = new() { Foreground = Ui.Muted, Margin = new Thickness(10, 0, 10, 4) };
    public Display(Bench bench, InstrumentSpec spec) : base(bench, spec, 180, 96)
    {
        var s = new StackPanel(); s.Children.Add(value); s.Children.Add(unit); SetBody(s);
        unit.Text = $"{Var().Unit}  ·  {Var().Path}";
    }
    public override void Refresh() => value.Text = Format(Var(), Var().ReadForEvidence());
}

/// <summary>Semicircular gauge from the variable's minimum to maximum.</summary>
internal sealed class Gauge : Instrument
{
    readonly Line needle = new() { Stroke = Ui.Fail, StrokeThickness = 2.5, X1 = 90, Y1 = 92 };
    readonly TextBlock value = new() { FontSize = 15, FontWeight = FontWeights.SemiBold };
    public Gauge(Bench bench, InstrumentSpec spec) : base(bench, spec, 200, 160)
    {
        var c = new Canvas { Width = 180, Height = 112 };
        var arc = new Path { Stroke = Ui.Line, StrokeThickness = 8, Data = Geometry.Parse("M 20,92 A 70,70 0 0 1 160,92") };
        c.Children.Add(arc);
        var v = Var();
        for (int i = 0; i <= 4; i++)
        {
            double a = Math.PI * (1 - i / 4.0);
            var tick = new TextBlock { Text = Ui.Num(v.Min + (v.Max - v.Min) * i / 4, "0"), FontSize = 9, Foreground = Ui.Muted };
            Canvas.SetLeft(tick, 84 + 84 * Math.Cos(a) - 8); Canvas.SetTop(tick, 88 - 84 * Math.Sin(a) - 6);
            c.Children.Add(tick);
        }
        c.Children.Add(needle);
        Canvas.SetLeft(value, 62); Canvas.SetTop(value, 72);
        c.Children.Add(value);
        var s = new StackPanel(); s.Children.Add(c);
        s.Children.Add(new TextBlock { Text = v.Unit, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ui.Muted });
        SetBody(s);
    }
    public override void Refresh()
    {
        var v = Var(); double x = v.ReadForEvidence();
        needle.Visibility = double.IsFinite(x) ? Visibility.Visible : Visibility.Collapsed;
        if (!double.IsFinite(x)) { value.Text = "Invalid"; return; }
        double f = Math.Clamp((x - v.Min) / (v.Max - v.Min), 0, 1), a = Math.PI * (1 - f);
        needle.X2 = 90 + 62 * Math.Cos(a); needle.Y2 = 92 - 62 * Math.Sin(a);
        value.Text = Ui.Num(x, "0.0");
    }
}

/// <summary>Writes the variable through the variable port while dragging (online calibration/stimulation).</summary>
internal sealed class SliderInstrument : Instrument
{
    readonly Slider slider = new() { Margin = new Thickness(10, 8, 10, 2) };
    readonly TextBlock value = new() { Margin = new Thickness(10, 0, 10, 4) };
    bool updating;
    public SliderInstrument(Bench bench, InstrumentSpec spec) : base(bench, spec, 240, 96)
    {
        var v = Var();
        slider.Minimum = v.Min; slider.Maximum = Math.Min(v.Max, v.Unit == "km/h" ? 160 : v.Max);
        slider.ValueChanged += (_, e) => { if (!updating) Ui.Safe(() => v.Write(e.NewValue)); };
        var s = new StackPanel(); s.Children.Add(slider); s.Children.Add(value); SetBody(s);
    }
    public override void Refresh()
    {
        var v = Var(); double x = v.Read();
        updating = true; slider.Value = Math.Clamp(x, slider.Minimum, slider.Maximum); updating = false;
        value.Text = $"{Ui.Num(x, "0.0")} {v.Unit}";
    }
}

internal sealed class CheckInstrument : Instrument
{
    readonly CheckBox box = new() { Margin = new Thickness(10, 10, 10, 4), VerticalContentAlignment = VerticalAlignment.Center };
    bool updating;
    public CheckInstrument(Bench bench, InstrumentSpec spec) : base(bench, spec, 200, 76)
    {
        box.Content = Short(spec.Variables[0]);
        box.Checked += (_, _) => { if (!updating) Ui.Safe(() => Var().Write(1)); };
        box.Unchecked += (_, _) => { if (!updating) Ui.Safe(() => Var().Write(0)); };
        SetBody(box);
    }
    public override void Refresh() { updating = true; box.IsChecked = Var().Read() >= 0.5; updating = false; }
}

internal sealed class Lamp : Instrument
{
    readonly Ellipse lamp = new() { Width = 26, Height = 26, Stroke = Ui.Line, Margin = new Thickness(10, 8, 10, 8) };
    readonly TextBlock state = new() { VerticalAlignment = VerticalAlignment.Center };
    public Lamp(Bench bench, InstrumentSpec spec) : base(bench, spec, 180, 76)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal }; s.Children.Add(lamp); s.Children.Add(state); SetBody(s);
    }
    public override void Refresh()
    {
        double raw = Var().ReadForEvidence();
        if (!double.IsFinite(raw)) { lamp.Fill = Ui.Warn; state.Text = "Invalid"; return; }
        bool on = raw >= 0.5;
        lamp.Fill = on ? Ui.Fail : Ui.Brush("#E0E4E8");
        state.Text = on ? "ON" : "off";
    }
}

/// <summary>
/// ControlDesk-style Table Editor for one calibration CURVE or MAP. Axis points and values are edited in
/// place on the working page (written through the variable port, so every change is journaled as a
/// calibration write); the cell nearest the live operating point is highlighted.
/// </summary>
internal sealed class TableEditor : Instrument
{
    readonly CalibrationTableInfo table;
    readonly Dictionary<string, TextBox> cells = new(StringComparer.OrdinalIgnoreCase);
    readonly TextBlock operating = new() { Margin = new Thickness(6, 2, 6, 2), FontSize = 11, Foreground = Ui.Muted };
    TextBox? highlighted;
    const double CellWidth = 58, HeaderWidth = 112, RowHeight = 24;

    public TableEditor(Bench bench, InstrumentSpec spec) : base(bench, spec,
        HeaderWidth + 8 + CellWidth * ColumnCount(spec), 64 + RowHeight * RowCount(spec))
    {
        table = Bench.FindTable(spec.Variables[0]) ?? throw new KeyNotFoundException($"'{spec.Variables[0]}' is not a calibration table point.");
        var grid = new Grid { Margin = new Thickness(4, 2, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(HeaderWidth) });
        int columns = table.IsMap ? table.YPaths.Count : table.XPaths.Count;
        for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CellWidth) });
        int rows = table.IsMap ? table.XPaths.Count + 1 : 2;
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowHeight) });

        void Header(string text, int row, int column, string tip)
        {
            var label = new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = tip, Foreground = Ui.Muted };
            Grid.SetRow(label, row); Grid.SetColumn(label, column); grid.Children.Add(label);
        }
        void Cell(string path, int row, int column, bool axis)
        {
            var box = new TextBox { FontSize = 11, Margin = new Thickness(1), TextAlignment = TextAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center, Background = axis ? Ui.PaneHeader : Brushes.White,
                ToolTip = path + " — " + Bench.Variables[path].Description };
            box.LostKeyboardFocus += (_, _) => Commit(path, box);
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(path, box); else if (e.Key == Key.Escape) Show(path, box); };
            cells[path] = box;
            Grid.SetRow(box, row); Grid.SetColumn(box, column); grid.Children.Add(box);
        }

        if (!table.IsMap)
        {
            Header($"{table.XLabel} [{table.XUnit}]", 0, 0, "Axis points (strictly increasing)");
            Header($"Factor [{table.ValueUnit}]", 1, 0, table.Description);
            for (int i = 0; i < table.XPaths.Count; i++) { Cell(table.XPaths[i], 0, i + 1, true); Cell(table.ValuePaths[i][0], 1, i + 1, false); }
        }
        else
        {
            Header($"{table.XLabel} ↓ / {table.YLabel} →", 0, 0, $"Rows: {table.XLabel} [{table.XUnit}]; columns: {table.YLabel} [{table.YUnit}]");
            for (int j = 0; j < table.YPaths.Count; j++) Cell(table.YPaths[j], 0, j + 1, true);
            for (int i = 0; i < table.XPaths.Count; i++)
            {
                Cell(table.XPaths[i], i + 1, 0, true);
                for (int j = 0; j < table.YPaths.Count; j++) Cell(table.ValuePaths[i][j], i + 1, j + 1, false);
            }
        }
        var footer = new DockPanel { Margin = new Thickness(2, 2, 2, 2) };
        var export = Ui.Small("Export CSV", ExportCsv, "Export the table as CSV (axis points and values)");
        DockPanel.SetDock(export, Dock.Right);
        footer.Children.Add(export);
        footer.Children.Add(operating);
        var body = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        body.Children.Add(grid);
        SetBody(body);
        Refresh();
    }

    static CalibrationTableInfo TableOf(InstrumentSpec spec) =>
        Bench.FindTable(spec.Variables[0]) ?? throw new KeyNotFoundException($"'{spec.Variables[0]}' is not a calibration table point.");
    static int ColumnCount(InstrumentSpec spec) { var t = TableOf(spec); return t.IsMap ? t.YPaths.Count : t.XPaths.Count; }
    static int RowCount(InstrumentSpec spec) { var t = TableOf(spec); return t.IsMap ? t.XPaths.Count + 1 : 2; }

    public CalibrationTableInfo Table => table;

    /// <summary>Writes one point (used by the cell editors and the UI self-check).</summary>
    public void SetPoint(string path, double value)
    {
        Bench.Variables.Write(path, value);
        Refresh();
    }

    void Commit(string path, TextBox box)
    {
        var variable = Bench.Variables[path];
        string text = box.Text.Trim().Replace(',', '.');
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
        { Show(path, box); return; }
        if (Math.Abs(value - variable.Read()) < 1e-12) { Show(path, box); return; }
        Ui.Safe(() => Bench.Variables.Write(path, value));
        Show(path, box);
    }

    void Show(string path, TextBox box) => box.Text = Ui.Num(Bench.Variables.Read(path), "0.###");

    static int Nearest(VariableRegistry variables, IReadOnlyList<string> axis, double x)
    {
        int best = 0;
        for (int i = 1; i < axis.Count; i++)
            if (Math.Abs(variables.Read(axis[i]) - x) < Math.Abs(variables.Read(axis[best]) - x)) best = i;
        return best;
    }

    public override void Refresh()
    {
        foreach (var (path, box) in cells)
            if (!box.IsKeyboardFocusWithin) Show(path, box);
        var v = Bench.Variables;
        double x = v.Read(table.XInputPath);
        int i = Nearest(v, table.XPaths, x);
        string point;
        string valuePath;
        if (table.IsMap)
        {
            double y = v.Read(table.YInputPath!);
            int j = Nearest(v, table.YPaths, y);
            valuePath = table.ValuePaths[i][j];
            point = $"{Ui.Num(x, "0.0")} {table.XUnit}, {Ui.Num(y, "0.0")} {table.YUnit} → factor {Ui.Num(Bench.Model.Parameters.AebTtcFactorAt(x, y), "0.00")}";
        }
        else
        {
            valuePath = table.ValuePaths[i][0];
            point = $"{Ui.Num(x, "0.0")} {table.XUnit} → factor {Ui.Num(Bench.Model.Parameters.TimeGapFactorAt(x), "0.00")}";
        }
        if (cells.TryGetValue(valuePath, out var current) && !ReferenceEquals(current, highlighted))
        {
            if (highlighted is not null) highlighted.Background = Brushes.White;
            current.Background = Ui.AccentLight;
            highlighted = current;
        }
        operating.Text = "Operating point: " + point;
    }

    void ExportCsv()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = table.Name + ".csv" };
        if (d.ShowDialog() == true) System.IO.File.WriteAllText(d.FileName, table.ToCsv(Bench.Variables));
    }
}


/// <summary>Live bus controls retain a stable message/signal key and resolve it against the current DBC.</summary>
internal sealed class BusControlInstrument : Instrument
{
    readonly WorkbenchViewModel vm;
    readonly Action? changed;
    readonly TextBlock status = Ui.Label("", 12);
    readonly TextBox entry = Ui.Field("0");
    readonly StackPanel body = new() { Margin = new Thickness(5) };
    readonly WrapPanel controls = new();
    bool IsMessage => Spec.Type == "Bus Message Switch";
    string Target => Spec.BusTarget ?? "";
    public BusControlInstrument(Bench bench, InstrumentSpec spec, WorkbenchViewModel vm, Action? changed)
        : base(bench, spec, 300, spec.Type == "Bus Message Switch" ? 115 : 148)
    {
        this.vm = vm; this.changed = changed;
        body.Children.Add(Ui.Label(Target, 11));
        body.Children.Add(status);
        if (IsMessage)
        {
            controls.Children.Add(Ui.Small("Transmit on", () => SetTransmission(true)));
            controls.Children.Add(Ui.Small("Transmit off", () => SetTransmission(false)));
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Label("Physical value", 11)); row.Children.Add(entry);
            body.Children.Add(row);
            controls.Children.Add(Ui.Small("Apply override", () => {
                if (!Ui.TryParse(entry.Text, out var value)) throw new ArgumentException("Enter a finite physical value.");
                SetOverride(value);
            }));
            controls.Children.Add(Ui.Small("Release", () => SetOverride(null)));
        }
        body.Children.Add(controls); SetBody(body); Refresh();
    }

    internal void SetTransmission(bool enabled)
    {
        vm.RequireNoLiveAutomation();
        if (!IsMessage || Bench.Bus.Database.FindMessage(Target) is null)
            throw new InvalidOperationException("Bus message target is unavailable.");
        if (enabled) Bench.Bus.DisabledMessages.Remove(Target); else Bench.Bus.DisabledMessages.Add(Target);
        vm.Log($"Layout Bus Navigator: {Target} transmission {(enabled ? "on" : "off")}.");
        changed?.Invoke(); Refresh();
    }

    internal void SetOverride(double? value)
    {
        vm.RequireNoLiveAutomation();
        if (IsMessage || Bench.Bus.ResolveSignal(Target) is not { } signal ||
            Hil.Core.Bus.VirtualCanBus.SignalKey(signal) != Target)
            throw new InvalidOperationException("Bus signal target is unavailable.");
        if (value is double v)
        {
            if (!double.IsFinite(v) || v < signal.Min || v > signal.Max)
                throw new ArgumentException($"Enter a finite value in {signal.Min}..{signal.Max} {signal.Unit}.");
            Bench.Bus.Overrides[Target] = v;
        }
        else
        {
            Bench.Bus.Overrides.Remove(Target);
            if (Bench.Bus.ResolveSignal(signal.Name) == signal) Bench.Bus.Overrides.Remove(signal.Name);
        }
        vm.Log($"Layout Bus Navigator: {Target} {(value.HasValue ? "forced to " + Ui.Num(value.Value) : "released")}.");
        changed?.Invoke(); Refresh();
    }

    public override void Refresh()
    {
        if (IsMessage)
        {
            bool available = Bench.Bus.Database.FindMessage(Target) is not null;
            controls.IsEnabled = available;
            status.Text = !available ? "Target unavailable in current matrix" : !Bench.Bus.Enabled ? "Restbus off" :
                Bench.Bus.DisabledMessages.Contains(Target) ? "Transmit off" : Bench.Bus.IsTimedOut(Target, Bench.Time) ? "Timeout" : "Transmit on";
            return;
        }
        var signal = Bench.Bus.ResolveSignal(Target);
        bool valid = signal is not null && Hil.Core.Bus.VirtualCanBus.SignalKey(signal) == Target;
        controls.IsEnabled = valid; entry.IsEnabled = valid;
        if (!valid || signal is null) { status.Text = "Target unavailable in current matrix"; return; }
        var frame = Bench.Bus.LatestFrame(signal.Message);
        string live = frame is null ? "—" :
            !signal.IsActiveFor(Bench.Bus.Database.FindMessage(signal.Message)?.ReadMultiplexValue(frame.Data)) ? "inactive" :
            Ui.Num(Hil.Core.Bus.CanCodec.Decode(frame.Data, signal), "0.###");
        status.Text = $"Live: {live} {signal.Unit} · " + (Bench.Bus.TryGetOverride(signal, out var forced) ? $"Forced: {Ui.Num(forced)}" : "Not forced");
    }
}
