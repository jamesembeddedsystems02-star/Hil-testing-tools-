using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>
/// Offline display of a finished recording from the Measurement Data Pool: one plot per variable on a shared
/// time axis and a measurement cursor (move the mouse) that reads out every value at the cursor time.
/// </summary>
public sealed class RecordingWindow : Window
{
    const double PlotWidth = 900, PlotHeight = 86, PlotLeft = 60;
    readonly RecordingData data;
    readonly List<Line> cursors = new();
    readonly TextBlock readout = new() { FontFamily = Ui.Mono, FontSize = 12, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };

    public RecordingWindow(RecordingData data, string title)
    {
        this.data = data;
        Title = $"{title} — Measurement data ({data.SampleCount} samples, {data.Channels.Count} variables)";
        Width = 1040; Height = Math.Min(900, 160 + data.Channels.Count * (PlotHeight + 18)); Background = Brushes.White;
        var stack = new StackPanel { Margin = new Thickness(6) };
        double t0 = data.SampleCount > 0 ? data.Time[0] : 0, t1 = data.SampleCount > 1 ? data.Time[^1] : t0 + 1;
        for (int c = 0; c < data.Channels.Count; c++)
        {
            var values = data.Values[c];
            double min = values.Length > 0 ? values.Min() : 0, max = values.Length > 0 ? values.Max() : 1;
            if (max - min < 1e-9) { max += 1; min -= 1; }
            var canvas = new Canvas { Width = PlotWidth, Height = PlotHeight, Background = Ui.Brush("#FBFCFD"), ClipToBounds = true };
            canvas.Children.Add(new Line { X1 = PlotLeft, X2 = PlotWidth - 4, Y1 = PlotHeight - 4, Y2 = PlotHeight - 4, Stroke = Ui.Line });
            var points = new PointCollection(values.Length);
            for (int i = 0; i < values.Length; i++)
                points.Add(new Point(X(data.Time[i], t0, t1), 4 + (PlotHeight - 10) * (1 - (values[i] - min) / (max - min))));
            canvas.Children.Add(new Polyline { Points = points, Stroke = Ui.Series[c % Ui.Series.Length], StrokeThickness = 1.4 });
            AddLabel(canvas, Ui.Num(max, "0.##"), 2, 0); AddLabel(canvas, Ui.Num(min, "0.##"), 2, PlotHeight - 18);
            var cursor = new Line { Y1 = 0, Y2 = PlotHeight, Stroke = Ui.Fail, StrokeThickness = 1, Visibility = Visibility.Hidden };
            canvas.Children.Add(cursor); cursors.Add(cursor);
            canvas.MouseMove += (_, e) => MoveCursor(e.GetPosition(canvas).X, t0, t1);
            stack.Children.Add(new TextBlock { Text = $"{data.Channels[c].Path} [{data.Channels[c].Unit}]", FontWeight = FontWeights.SemiBold, Margin = new Thickness(PlotLeft, 6, 0, 1) });
            stack.Children.Add(canvas);
        }
        stack.Children.Add(new TextBlock { Text = $"Time axis: {t0:F2} s … {t1:F2} s · move the mouse over a plot for the measurement cursor", Foreground = Ui.Muted, Margin = new Thickness(PlotLeft, 4, 0, 0) });
        var dock = new DockPanel();
        var bottom = new Border { Child = readout, Background = Ui.RibbonBackground, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;
        readout.Text = "Cursor: move the mouse over a plot.";
    }

    static double X(double t, double t0, double t1) => PlotLeft + (PlotWidth - 4 - PlotLeft) * (t - t0) / Math.Max(1e-9, t1 - t0);

    static void AddLabel(Canvas c, string text, double x, double y)
    {
        var t = new TextBlock { Text = text, FontSize = 10, Foreground = Ui.Muted };
        Canvas.SetLeft(t, x); Canvas.SetTop(t, y); c.Children.Add(t);
    }

    /// <summary>Places the cursor at the sample nearest to the given x position and shows all values.</summary>
    public void MoveCursor(double x, double t0, double t1)
    {
        if (data.SampleCount == 0) return;
        double t = t0 + (x - PlotLeft) / (PlotWidth - 4 - PlotLeft) * (t1 - t0);
        int i = Array.BinarySearch(data.Time, t);
        if (i < 0) i = Math.Clamp(~i, 0, data.SampleCount - 1);
        double cx = X(data.Time[i], t0, t1);
        foreach (var c in cursors) { c.X1 = c.X2 = cx; c.Visibility = Visibility.Visible; }
        readout.Text = $"t = {data.Time[i]:F3} s   " + string.Join("   ", data.Channels.Select((ch, k) => $"{ch.Path.Split('/')[^1]} = {Ui.Num(data.Values[k][i], "0.###")} {ch.Unit}"));
    }

    public string CursorText => readout.Text;
}
