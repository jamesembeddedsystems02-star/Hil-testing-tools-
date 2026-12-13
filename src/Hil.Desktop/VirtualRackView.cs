using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>Independent virtual I/O exercise, not a vendor hardware emulator.</summary>
public sealed class VirtualRackView : UserControl, ISelfCheck
{
    readonly VirtualRack rack = new();
    readonly TextBlock status = Ui.Label("", 13, true);
    readonly TextBlock readings = Ui.Label("", 14);
    readonly ComboBox channel = new() { ItemsSource = Enumerable.Range(1, VirtualRack.ChannelCount), SelectedIndex = 0, MinWidth = 68 };
    readonly ComboBox aoRoute = Route(), doRoute = Route(), signal = new() { MinWidth = 230 };
    readonly TextBox volts = new() { Text = "0", Width = 60 };
    readonly TextBox low = new() { Text = "0", Width = 60 };
    readonly TextBox high = new() { Text = "100", Width = 60 };
    readonly CheckBox digital = new() { Content = "Digital output high" };
    readonly CheckBox isolation = new() { Content = "Isolate both inputs on this channel (simulation only)" };
    WorkbenchViewModel? vm;
    int Channel => channel.SelectedItem is int n ? n : 1;
    static ComboBox Route() => new() { ItemsSource = new[] { "Disconnected", "1", "2", "3", "4" }, SelectedIndex = 1, MinWidth = 108 };

    public VirtualRackView()
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(Ui.Label("Virtual I/O Rack", 27, true));
        var notice = Ui.Label("Software-only training box. No physical I/O, vendor hardware compatibility, electrical behavior, or real-time guarantee.", 13);
        notice.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(notice);
        panel.Children.Add(status);
        var slots = new WrapPanel { Margin = new Thickness(0, 8, 0, 10) };
        slots.Children.Add(Slot("01", "Virtual CPU", "Model clock and run state"));
        slots.Children.Add(Slot("02", "Analog I/O", "4 AI / 4 AO · 0–10 V virtual"));
        slots.Children.Add(Slot("03", "Digital I/O", "4 DI / 4 DO · high/low"));
        slots.Children.Add(Slot("04", "Virtual CAN", "Shared bus status · read only"));
        slots.Children.Add(Slot("05", "Input isolation", "Logical unavailable status"));
        panel.Children.Add(slots);
        panel.Children.Add(readings);
        var input = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        input.Children.Add(Row(("Channel", channel)));
        input.Children.Add(Row(("Manual analog out [V]", volts), ("", Button("Apply analog output", () => Set(() => rack.SetAnalog(Channel, Number(volts)))))));
        input.Children.Add(Row(("", digital), ("", Button("Apply digital output", () => Set(() => rack.SetDigital(Channel, digital.IsChecked == true))))));
        input.Children.Add(Row(("Analog input receives output", aoRoute), ("Digital input receives output", doRoute),
            ("", Button("Apply loopback", () => Set(() => { rack.RouteAnalog(Channel, RouteIndex(aoRoute)); rack.RouteDigital(Channel, RouteIndex(doRoute)); })))));
        input.Children.Add(Row(("Read-only model measurement", signal), ("0 V at", low), ("10 V at", high),
            ("", Button("Map to analog output", () => Set(() =>
            {
                if (signal.SelectedItem is not Variable variable) throw new InvalidOperationException("Select a model measurement first.");
                rack.MapAnalogOutput(Channel, vm!.Bench.Variables, variable.Path, Number(low), Number(high));
            })))));
        input.Children.Add(Row(("", isolation), ("", Button("Apply isolation", () => Set(() => rack.SetInputIsolation(Channel, isolation.IsChecked == true)))),
            ("", Button("Reset rack", ResetRack))));
        panel.Children.Add(input);
        var exercise = Ui.Label("Try it: apply 6.25 V to output 1 and observe input 1. Rotate the loopback to another output or isolate the input; its reading becomes unavailable, not zero. Then map ego speed to a 0–10 V scale and start the virtual platform.", 13);
        exercise.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(exercise);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        channel.SelectionChanged += (_, _) => Sync();
        Loaded += (_, _) =>
        {
            if (vm is null && DataContext is WorkbenchViewModel model)
            {
                vm = model;
                signal.ItemsSource = model.Bench.Variables.All.Where(v => v.Kind == VariableKind.Measurement).ToArray();
                model.Ticked += Refresh;
                model.ProjectLoaded += ResetRack;
            }
            Sync();
        };
    }

    static Border Slot(string number, string title, string details)
    {
        var body = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
        body.Children.Add(Ui.Label("SLOT " + number, 11.5, true));
        body.Children.Add(Ui.Label(title, 15, true));
        body.Children.Add(Ui.Label(details, 11.5));
        return new Border { BorderBrush = Brushes.SlateGray, BorderThickness = new Thickness(1),
            Background = Brushes.AliceBlue, CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 8, 8), Child = body };
    }

    static Button Button(string label, Action action)
    {
        var b = new Button { Content = label, VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(8, 5, 8, 5) };
        b.Click += (_, _) => Ui.Safe(action);
        return b;
    }
    static FrameworkElement Row(params (string title, FrameworkElement body)[] elements)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        foreach (var (title, body) in elements)
        {
            var item = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Bottom };
            if (title.Length > 0) item.Children.Add(Ui.Label(title, 12));
            item.Children.Add(body);
            row.Children.Add(item);
        }
        return row;
    }
    static double Number(TextBox field) => double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
        ? value : throw new FormatException("Enter a finite number using a decimal point.");
    static int? RouteIndex(ComboBox picker) => picker.SelectedIndex > 0 ? picker.SelectedIndex : null;
    void Set(Action action) { if (vm is null) return; action(); Sync(); }
    void ResetRack() { rack.Reset(); Sync(); }

    void Sync()
    {
        if (vm is null) return;
        var row = rack.Inspect(Channel, vm.Bench.Variables);
        volts.Text = row.AnalogOut?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
        digital.IsChecked = row.DigitalOut;
        isolation.IsChecked = row.Isolated;
        aoRoute.SelectedIndex = row.AnalogFrom ?? 0;
        doRoute.SelectedIndex = row.DigitalFrom ?? 0;
        if (row.Source is { } s)
        {
            low.Text = s.Low.ToString("G", CultureInfo.InvariantCulture);
            high.Text = s.High.ToString("G", CultureInfo.InvariantCulture);
            signal.SelectedItem = vm.Bench.Variables[s.Path];
        }
        else { signal.SelectedIndex = -1; low.Text = "0"; high.Text = "100"; }
        Refresh();
    }

    void Refresh()
    {
        if (vm is null) return;
        var bench = vm.Bench;
        status.Text = $"CPU: {vm.RunState}  |  virtual t = {bench.Time:0.00} s  |  CAN: {(bench.Bus.Enabled ? "On" : "Off")}  |  {bench.Bus.FrameCount} frames";
        static string V(double? value) => value is double number ? $"{number:0.###} V" : "unavailable";
        static string D(bool? value) => value is bool high ? high ? "High" : "Low" : "unavailable";
        readings.Text = string.Join("\n", Enumerable.Range(1, VirtualRack.ChannelCount).Select(n =>
        {
            var c = rack.Inspect(n, bench.Variables);
            return $"CH{n}   AO {V(c.AnalogOut)} · AI {V(c.AnalogIn)} (from AO {c.AnalogFrom?.ToString() ?? "none"})    |    DO {D(c.DigitalOut)} · DI {D(c.DigitalIn)} (from DO {c.DigitalFrom?.ToString() ?? "none"})"
                + (c.Isolated ? "    |    Inputs isolated" : "")
                + (c.Source is { } s ? $"    |    AO source: {s.Path} [{s.Unit}]" : "");
        }));
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("Virtual rack not attached.");
        try
        {
            rack.SetAnalog(1, 6.25);
            rack.SetDigital(1, true);
            rack.RouteDigital(2, 1);
            var a = rack.Inspect(1, vm.Bench.Variables);
            var b = rack.Inspect(2, vm.Bench.Variables);
            if (a.AnalogIn != 6.25 || b.DigitalIn != true) throw new InvalidOperationException("Virtual rack loopback failed.");
            rack.SetInputIsolation(1, true);
            if (rack.Inspect(1, vm.Bench.Variables).AnalogIn is not null) throw new InvalidOperationException("Virtual rack isolation failed.");
            yield return "Virtual rack analog/digital loopback and input isolation passed.";
        }
        finally { ResetRack(); }
    }
}
