using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hil.Core;

namespace Hil.Desktop;

internal sealed class SamplePlot : Instrument
{
    const int Limit = 500;
    readonly bool xy;
    readonly Queue<Point> data = new();
    readonly Polyline line = new() { Stroke = Ui.Accent, StrokeThickness = 1.7 };
    readonly TextBlock axes = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
    double lastTime = double.NegativeInfinity;
    long ordinal;
    internal int PointCount => line.Points.Count;
    internal string Axes => axes.Text;

    public SamplePlot(Bench bench, InstrumentSpec spec, bool xy) : base(bench, spec, 465, 220)
    {
        this.xy = xy;
        var canvas = new Canvas { Width = 440, Height = 145, Background = Brushes.WhiteSmoke, ClipToBounds = true };
        canvas.Children.Add(new Line { X1 = 18, X2 = 432, Y1 = 133, Y2 = 133, Stroke = Ui.Muted });
        canvas.Children.Add(new Line { X1 = 18, X2 = 18, Y1 = 5, Y2 = 133, Stroke = Ui.Muted });
        canvas.Children.Add(line);
        SetBody(new StackPanel { Children = { canvas, axes } });
    }

    public override void OnStep()
    {
        if (Bench.Time < lastTime) Clear();
        if (Bench.Time == lastTime) return;
        lastTime = Bench.Time;
        double x = xy ? Var().ReadForEvidence() : ordinal++;
        double y = Var(xy ? 1 : 0).ReadForEvidence();
        if (!double.IsFinite(x) || !double.IsFinite(y)) { data.Clear(); return; }
        if (data.Count == Limit) data.Dequeue();
        data.Enqueue(new Point(x, y));
    }

    public override void Clear()
    {
        data.Clear(); line.Points = new PointCollection(); lastTime = double.NegativeInfinity; ordinal = 0;
    }

    public override void Refresh()
    {
        if (data.Count == 0) OnStep();
        string xName = xy ? $"{Var().Path} [{Var().Unit}]" : "Sample index (since reset)";
        var y = Var(xy ? 1 : 0);
        var prefix = $"X: {xName}  ·  Y: {y.Path} [{y.Unit}]";
        if (data.Count == 0) { line.Points = new PointCollection(); axes.Text = prefix + "\nNo valid samples"; return; }
        double x0 = data.Min(p => p.X), x1 = data.Max(p => p.X), y0 = data.Min(p => p.Y), y1 = data.Max(p => p.Y);
        static double Fraction(double v, double lo, double hi) => hi > lo ? Math.Clamp((v / 2 - lo / 2) / (hi / 2 - lo / 2), 0, 1) : 0.5;
        line.Points = new PointCollection(data.Select(p => new Point(18 + 414 * Fraction(p.X, x0, x1), 133 - 128 * Fraction(p.Y, y0, y1))));
        axes.Text = $"{prefix}\nX {x0:G4} … {x1:G4} · Y {y0:G4} … {y1:G4} · {data.Count} samples";
    }
}

internal sealed class MultistateDisplay : Instrument
{
    readonly TextBlock state = new() { Margin = new Thickness(10), FontSize = 17, TextWrapping = TextWrapping.Wrap };
    internal string StateText => state.Text;
    public MultistateDisplay(Bench bench, InstrumentSpec spec) : base(bench, spec, 220, 95) => SetBody(state);
    public override void Refresh()
    {
        var v = Var();
        double raw = v.ReadForEvidence();
        string label = !double.IsFinite(raw) ? "Invalid" : Math.Truncate(raw) != raw ? "Unknown" :
            v.Path.Equals("ACC/Mode", StringComparison.OrdinalIgnoreCase)
                ? raw is >= 0 and <= 4 ? VariableRegistry.ModeName(raw) : "Unknown"
                : v.Min == 0 && v.Max == 1
                    ? raw == 0 ? "Off" : raw == 1 ? "On" : "Unknown"
                    : raw >= v.Min && raw <= v.Max ? $"State {raw:G}" : "Unknown";
        state.Text = $"{v.Name}: {label} ({raw:G})";
    }
}
