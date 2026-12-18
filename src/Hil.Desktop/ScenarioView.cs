using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>
/// Scenario workspace modelled on ModelDesk: scenario list (project), parameter set (initial conditions),
/// maneuver (lead vehicle speed segments), traffic fellows, fault events, preview and download to the platform.
/// Online control (lead speed / radar health) changes the running platform directly.
/// </summary>
public sealed class ScenarioView : UserControl, ISelfCheck
{
    WorkbenchViewModel? vm;
    readonly ListBox list = new() { BorderThickness = new Thickness(0) };
    readonly TextBox name = Ui.Field(width: 260), description = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 54 };
    readonly TextBox ego = Ui.Field(), lead = Ui.Field(), gap = Ui.Field(), setSpeed = Ui.Field(), duration = Ui.Field();
    readonly CheckBox useDynamics = new() { Content = "Grip-limited vehicle plant", VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox roadFriction = Ui.Field(), actuatorTime = Ui.Field();
    readonly CheckBox radarOk = new() { Content = "Radar sensor healthy at start", VerticalAlignment = VerticalAlignment.Center };
    readonly DataGrid segments = Ui.Table(readOnly: false), traffic = Ui.Table(readOnly: false), faults = Ui.Table(readOnly: false);
    readonly List<SegmentRow> segmentRows = new();
    readonly List<TrafficRow> trafficRows = new();
    readonly List<FaultRow> faultRows = new();
    readonly Canvas profile = new() { Height = 150, Background = Brushes.White, ClipToBounds = true };
    readonly Canvas topView = new() { Height = 120, Background = Ui.Brush("#DDE5DA"), ClipToBounds = true };
    readonly TextBlock status = Ui.Label("", 11.5);
    readonly TextBlock profileCaption = Ui.Label("Lead speed profile and fault windows (red)", 11, color: Ui.Muted);
    readonly Slider leadSlider = new() { Minimum = 0, Maximum = 140, Width = 160, Margin = new Thickness(4, 14, 4, 0) };
    readonly TextBlock leadValue = new() { Width = 70, Margin = new Thickness(2, 16, 2, 0) };
    readonly CheckBox onlineRadar = new() { Content = "Radar OK", Margin = new Thickness(6, 16, 6, 0) };
    readonly DataGrid sweepResults = Ui.Table();
    readonly TextBox sweepLow = Ui.Field(), sweepHigh = Ui.Field(), sweepCount = Ui.Field();
    readonly TextBlock sweepStatus = Ui.Label("", 11.5);
    readonly TextBlock sweepSetup = Ui.Label("First lead segment ramp rate. Each run uses the editor scenario, the built-in sample DBC and CAN mappings, and reference ACC calibration. Active project bus configuration and calibration are not used.", 11.5);
    readonly Button sweepRun = new() { Content = "Run virtual sweep" };
    readonly TabControl scenarioTabs = new();
    bool updating;

    public ScenarioView()
    {
        var ribbon = Ui.RibbonTabs(() => vm,
            ("Home", new[]
            {
                Ui.Group("Simulation",
                    Ui.Command("Download", Glyph.Download, () => Download(), "Validate, store and download to the platform (resets it)"),
                    Ui.Command("Download & start", Glyph.Play, DownloadAndStart),
                    Ui.Command("Stop", Glyph.Stop, () => vm?.Stop.Execute(null))),
                Ui.Group("Edit",
                    Ui.Command("Apply changes", Glyph.Check, () => Apply(true), "Validate and store the edited scenario in the project")),
                Ui.Group("Online control", leadSlider, leadValue, onlineRadar)
            }),
            ("Scenario", new[]
            {
                Ui.Group("Scenarios",
                    Ui.Command("New", Glyph.New, NewScenario),
                    Ui.Command("Duplicate", Glyph.Copy, Duplicate),
                    Ui.Command("Delete", Glyph.Delete, Delete)),
                Ui.Group("Exchange",
                    Ui.Command("Import", Glyph.Open, Import),
                    Ui.Command("Export", Glyph.Save, Export))
            }));

        leadSlider.ValueChanged += (_, e) => { if (!updating && vm != null) vm.LeadKph = e.NewValue; };
        onlineRadar.Checked += (_, _) => { if (!updating && vm != null) vm.RadarValid = true; };
        onlineRadar.Unchecked += (_, _) => { if (!updating && vm != null) vm.RadarValid = false; };
        list.SelectionChanged += (_, _) => Ui.Safe(ShowSelected);

        segments.Columns.Add(Ui.TextColumn("Earliest start [s]", nameof(SegmentRow.Start), 1, false));
        segments.Columns.Add(Ui.TextColumn("Target speed [km/h]", nameof(SegmentRow.TargetKph), 1.3, false));
        segments.Columns.Add(Ui.TextColumn("Accel/decel [m/s²] (0 = step)", nameof(SegmentRow.Accel), 1.6, false));
        segments.Columns.Add(Ui.TextColumn("Lead gap ≤ [m] (optional)", nameof(SegmentRow.GapThreshold), 1.25, false));
        segments.ItemsSource = segmentRows;
        traffic.Columns.Add(Ui.TextColumn("Name", nameof(TrafficRow.Name), 1.2, false));
        traffic.Columns.Add(new DataGridComboBoxColumn { Header = "Kind", ItemsSource = new[] { "Car", "Pedestrian" }, SelectedItemBinding = new System.Windows.Data.Binding(nameof(TrafficRow.Kind)), Width = new DataGridLength(0.9, DataGridLengthUnitType.Star) });
        traffic.Columns.Add(Ui.TextColumn("Distance [m]", nameof(TrafficRow.Distance), 0.9, false));
        traffic.Columns.Add(Ui.TextColumn("Lateral [m]", nameof(TrafficRow.Lateral), 0.8, false));
        traffic.Columns.Add(Ui.TextColumn("Speed [km/h]", nameof(TrafficRow.SpeedKph), 0.9, false));
        traffic.Columns.Add(Ui.TextColumn("Lat. speed [m/s]", nameof(TrafficRow.LateralSpeed), 0.9, false));
        traffic.Columns.Add(Ui.TextColumn("Lat. start [s]", nameof(TrafficRow.Start), 0.8, false));
        traffic.Columns.Add(Ui.TextColumn("Lat. duration [s]", nameof(TrafficRow.Duration), 0.9, false));
        traffic.ItemsSource = trafficRows;
        faults.Columns.Add(new DataGridComboBoxColumn { Header = "Fault", ItemsSource = new[] { ScenarioDefinition.RadarInvalid, ScenarioDefinition.RadarMessageLoss }, SelectedItemBinding = new System.Windows.Data.Binding(nameof(FaultRow.Fault)), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star) });
        faults.Columns.Add(Ui.TextColumn("Start [s]", nameof(FaultRow.Start), 1, false));
        faults.Columns.Add(Ui.TextColumn("End [s]", nameof(FaultRow.End), 1, false));
        faults.ItemsSource = faultRows;

        var parameterSet = new StackPanel();
        parameterSet.Children.Add(Ui.Form(("Name", name), ("Description", description)));
        parameterSet.Children.Add(Ui.Label("Initial conditions (parameter set)", 12, true));
        parameterSet.Children.Add(Ui.Form(("Ego speed [km/h]", ego), ("Lead speed [km/h]", lead), ("Gap to lead [m]", gap),
            ("ACC set speed [km/h]", setSpeed), ("Duration [s]", duration), ("", radarOk)));
        parameterSet.Children.Add(Ui.Label("Longitudinal dynamics (optional)", 12, true));
        parameterSet.Children.Add(Ui.Form(("", useDynamics), ("Initial road grip [μ]", roadFriction), ("Actuator time constant [s]", actuatorTime)));
        parameterSet.Children.Add(Ui.Label("With grip-limited plant enabled, RoadFriction and Brake inputs affect motion. Otherwise the original reference plant is used.", 11.5, color: Ui.Muted));
        useDynamics.Checked += (_, _) => { roadFriction.IsEnabled = actuatorTime.IsEnabled = true; };
        useDynamics.Unchecked += (_, _) => { roadFriction.IsEnabled = actuatorTime.IsEnabled = false; };

        var tabs = scenarioTabs;
        tabs.Items.Add(new TabItem { Header = "Parameter set", Content = new ScrollViewer { Content = parameterSet } });
        tabs.Items.Add(new TabItem { Header = "Maneuver (lead vehicle)", Content = Editable(segments, () => { segmentRows.Add(new SegmentRow { Start = Last(segmentRows.Select(r => r.Start)) + 5, TargetKph = 50, Accel = 2 }); segments.Items.Refresh(); }, () => RemoveSelected(segments, segmentRows)) });
        tabs.Items.Add(new TabItem { Header = "Traffic (fellows)", Content = Editable(traffic, () => { trafficRows.Add(new TrafficRow { Name = $"Fellow {trafficRows.Count + 1}", Kind = "Car", Distance = 40, Lateral = -3.6, SpeedKph = 60 }); traffic.Items.Refresh(); }, () => RemoveSelected(traffic, trafficRows)) });
        tabs.Items.Add(new TabItem { Header = "Fault events", Content = Editable(faults, () => { faultRows.Add(new FaultRow { Fault = ScenarioDefinition.RadarInvalid, Start = 5, End = 8 }); faults.Items.Refresh(); }, () => RemoveSelected(faults, faultRows)) });
        tabs.Items.Add(new TabItem { Header = "Parameter sweep", Content = SweepPanel() });

        var preview = new StackPanel();
        preview.Children.Add(profileCaption);
        preview.Children.Add(profile);
        preview.Children.Add(Ui.Label("Top view at t = 0 (ego blue, lead orange, fellows grey; arrows = lateral motion)", 11, color: Ui.Muted));
        preview.Children.Add(topView);
        preview.Children.Add(status);
        profile.SizeChanged += (_, _) => DrawPreview();

        Content = Ui.Workspace(ribbon, Ui.Columns(Ui.Pane("Project Navigator — scenarios", list), Ui.Pane("Scenario Editor", tabs), Ui.Pane("Scenario Preview", new ScrollViewer { Content = preview }), 230, 380));
        Loaded += (_, _) => Attach();
    }

    static UIElement Editable(DataGrid grid, Action add, Action remove)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
        bar.Children.Add(Ui.Small("Add row", add));
        bar.Children.Add(Ui.Small("Remove row", remove));
        var d = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        d.Children.Add(bar); d.Children.Add(grid);
        return d;
    }

    static double Last(IEnumerable<double> values) => values.DefaultIfEmpty(0).Max();

    FrameworkElement SweepPanel()
    {
        var panel = new DockPanel();
        var controls = new WrapPanel();
        foreach (var (field, label, value) in new[] { (sweepLow, "From (m/s²)", "2"), (sweepHigh, "To (m/s²)", "6"), (sweepCount, "Runs", "3") })
        {
            field.Text = value;
            System.Windows.Automation.AutomationProperties.SetName(field, label);
            controls.Children.Add(Ui.Label(label, 11.5));
            controls.Children.Add(field);
        }
        sweepRun.Click += (_, _) => Ui.Safe(() =>
        {
            try { RunSweep(); }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                sweepStatus.Text = ex.Message;
                sweepStatus.Foreground = Ui.Fail;
            }
        });
        controls.Children.Add(sweepRun);
        var heading = new StackPanel();
        heading.Children.Add(sweepSetup);
        heading.Children.Add(controls);
        heading.Children.Add(sweepStatus);
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        sweepResults.AutoGenerateColumns = false;
        sweepResults.Columns.Add(Ui.TextColumn("Run", nameof(ScenarioSweepResult.Run), .5));
        sweepResults.Columns.Add(Ui.TextColumn("Ramp rate [m/s²]", nameof(ScenarioSweepResult.RampRate), 1));
        sweepResults.Columns.Add(Ui.TextColumn("Minimum gap [m]", nameof(ScenarioSweepResult.MinimumGap), 1));
        sweepResults.Columns.Add(Ui.TextColumn("Final lead [km/h]", nameof(ScenarioSweepResult.FinalLeadKph), 1));
        sweepResults.Columns.Add(Ui.TextColumn("Collision", nameof(ScenarioSweepResult.Collision), 1));
        panel.Children.Add(sweepResults);
        return panel;
    }

    void RunSweep()
    {
        sweepResults.ItemsSource = null;
        sweepStatus.Text = "";
        sweepStatus.Foreground = Ui.Muted;
        if (!Ui.TryParse(sweepLow.Text, out double low) || !Ui.TryParse(sweepHigh.Text, out double high) || !int.TryParse(sweepCount.Text, out int count))
            throw new FormatException("Enter numeric range endpoints and a whole number of runs.");
        var scenario = FromEditor();
        var results = ScenarioSweep.Run(scenario, low, high, count);
        sweepResults.ItemsSource = results;
        sweepStatus.Text = $"{scenario.Name}: {results.Count} virtual runs, {results.Count(r => r.Collision)} with collision. Not a hardware test or a requirement verdict.";
    }

    static void RemoveSelected<T>(DataGrid grid, List<T> rows)
    {
        if (grid.SelectedItem is T row) { rows.Remove(row); grid.Items.Refresh(); }
    }

    void Attach()
    {
        if (vm == null && DataContext is WorkbenchViewModel model)
        {
            vm = model;
            vm.ProjectLoaded += () => FillList(vm.Project.ActiveScenario);
            vm.ScenarioAdded += FillList;
            vm.Ticked += UpdateOnline;
            FillList(vm.Project.ActiveScenario);
        }
        UpdateOnline();
    }

    void UpdateOnline()
    {
        if (vm is null) return;
        updating = true;
        leadSlider.Value = Math.Min(140, vm.LeadKph);
        leadValue.Text = $"{vm.LeadKph:F0} km/h";
        onlineRadar.IsChecked = vm.RadarValid;
        updating = false;
    }

    void FillList(string? select)
    {
        list.Items.Clear();
        foreach (var s in vm!.Project.Scenarios) list.Items.Add(s.Name);
        list.SelectedItem = select != null && list.Items.Contains(select) ? select : list.Items.Count > 0 ? list.Items[0] : null;
    }

    ScenarioDefinition? Selected => vm?.Project.Scenarios.FirstOrDefault(s => s.Name == list.SelectedItem as string);

    void ShowSelected()
    {
        var s = Selected;
        if (s is null) return;
        sweepResults.ItemsSource = null; sweepStatus.Text = "";
        name.Text = s.Name; description.Text = s.Description;
        ego.Text = Ui.Num(s.Initial.EgoSpeed * 3.6, "0.#"); lead.Text = Ui.Num(s.Initial.LeadSpeed * 3.6, "0.#");
        gap.Text = Ui.Num(s.Initial.Gap); setSpeed.Text = Ui.Num(s.Initial.SetSpeed * 3.6, "0.#"); duration.Text = Ui.Num(s.Duration);
        radarOk.IsChecked = s.Initial.RadarValid;
        useDynamics.IsChecked = s.Dynamics is not null;
        roadFriction.Text = Ui.Num(s.Dynamics?.InitialRoadFriction ?? 0.9, "G17");
        actuatorTime.Text = Ui.Num(s.Dynamics?.ActuatorTimeConstant ?? 0.15, "G17");
        roadFriction.IsEnabled = actuatorTime.IsEnabled = useDynamics.IsChecked == true;
        segmentRows.Clear(); segmentRows.AddRange(s.LeadProfile.Select(x => new SegmentRow
        {
            Start = x.Start, TargetKph = x.TargetKph, Accel = x.Accel,
            GapThreshold = x.StartWhenGapAtMost is { } threshold ? Ui.Num(threshold, "G17") : ""
        }));
        trafficRows.Clear(); trafficRows.AddRange(s.Traffic.Select(x => new TrafficRow { Name = x.Name, Kind = x.Kind, Distance = x.Distance, Lateral = x.Lateral, SpeedKph = Math.Round(x.Speed * 3.6, 2), LateralSpeed = x.LateralSpeed, Start = x.Start, Duration = x.Duration }));
        faultRows.Clear(); faultRows.AddRange(s.Faults.Select(x => new FaultRow { Fault = x.Fault, Start = x.Start, End = x.End }));
        segments.Items.Refresh(); traffic.Items.Refresh(); faults.Items.Refresh();
        status.Text = vm!.Bench.Scenario.Name == s.Name ? "Active on the platform." : "Not downloaded.";
        status.Foreground = Ui.Muted;
        DrawPreview();
    }

    /// <summary>Builds a scenario from the editor; throws with a readable message on invalid input.</summary>
    ScenarioDefinition FromEditor()
    {
        foreach (var g in new[] { segments, traffic, faults })
            if (!g.CommitEdit(DataGridEditingUnit.Row, true)) throw new FormatException("Correct the invalid value in the scenario grid.");
        double Read(TextBox box, string label) => Ui.TryParse(box.Text, out var v) ? v : throw new FormatException($"{label}: enter a number (decimal point).");
        static double? ReadThreshold(string value) => string.IsNullOrWhiteSpace(value) ? null
            : Ui.TryParse(value, out var v) ? v : throw new FormatException("Lead gap condition: enter a number or leave blank.");
        var s = new ScenarioDefinition
        {
            Name = name.Text.Trim(), Description = description.Text.Trim(), Duration = Read(duration, "Duration"),
            Dynamics = useDynamics.IsChecked == true ? new VehicleDynamicsSettings(Read(roadFriction, "Road grip"), Read(actuatorTime, "Actuator time constant")) : null,
            Initial = new VirtualBenchConfig(Read(ego, "Ego speed") / 3.6, Read(lead, "Lead speed") / 3.6, Read(gap, "Gap"), Read(setSpeed, "Set speed") / 3.6, radarOk.IsChecked == true),
            LeadProfile = segmentRows.Select(r => new SpeedSegment(r.Start, r.TargetKph, r.Accel)
                { StartWhenGapAtMost = ReadThreshold(r.GapThreshold) }).ToList(),
            Traffic = trafficRows.Select(r => new TrafficObject(r.Name.Trim(), r.Kind, r.Distance, r.Lateral, r.SpeedKph / 3.6, r.LateralSpeed, r.Start, r.Duration)).ToList(),
            Faults = faultRows.Select(r => new FaultWindow(r.Fault, r.Start, r.End)).ToList()
        };
        s.Validate();
        return s;
    }

    bool Apply(bool log)
    {
        if (vm is null) return false;
        ScenarioDefinition s;
        try { s = FromEditor(); }
        catch (Exception ex) { status.Text = "Invalid scenario: " + ex.Message; status.Foreground = Ui.Fail; return false; }
        int index = vm.Project.Scenarios.FindIndex(x => x.Name == list.SelectedItem as string);
        if (vm.Project.Scenarios.Any(x => x.Name == s.Name) && (index < 0 || vm.Project.Scenarios[index].Name != s.Name))
        { status.Text = $"A scenario named '{s.Name}' already exists."; status.Foreground = Ui.Fail; return false; }
        if (index >= 0) vm.Project.Scenarios[index] = s; else vm.Project.Scenarios.Add(s);
        FillList(s.Name);
        if (log) vm.Log($"Scenario '{s.Name}' validated and stored in the project.");
        status.Text = "Valid — stored in the project."; status.Foreground = Ui.Pass;
        return true;
    }

    bool Download()
    {
        if (!Apply(false) || Selected is not { } s) return false;
        vm!.LoadScenario(s);
        status.Text = "Downloaded to the platform."; status.Foreground = Ui.Pass;
        return true;
    }

    void DownloadAndStart()
    {
        if (Download()) vm!.Start.Execute(null);
    }

    void NewScenario()
    {
        var s = ScenarioLibrary.Default.Clone();
        s.Name = Unique("New scenario"); s.Description = "";
        vm!.Project.Scenarios.Add(s);
        FillList(s.Name);
    }

    void Duplicate()
    {
        if (Selected is not { } s) return;
        var copy = s.Clone(); copy.Name = Unique(s.Name + " (copy)");
        vm!.Project.Scenarios.Add(copy);
        FillList(copy.Name);
    }

    void Delete()
    {
        if (Selected is not { } s || vm is null) return;
        if (vm.Project.Scenarios.Count <= 1) { vm.Log("A project needs at least one scenario."); return; }
        vm.Project.Scenarios.Remove(s);
        FillList(null);
        vm.Log($"Scenario '{s.Name}' deleted from the project.");
    }

    string Unique(string baseName)
    {
        string n = baseName; int i = 2;
        while (vm!.Project.Scenarios.Any(s => s.Name == n)) n = $"{baseName} {i++}";
        return n;
    }

    void Import()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Scenario (*.json)|*.json" };
        if (d.ShowDialog() != true) return;
        if (new FileInfo(d.FileName).Length > 2_000_000) throw new InvalidDataException("Scenario file too large.");
        var s = ScenarioDefinition.FromJson(File.ReadAllText(d.FileName));
        s.Name = Unique(s.Name);
        vm!.Project.Scenarios.Add(s);
        FillList(s.Name);
        vm.Log($"Scenario imported: {d.FileName}");
    }

    void Export()
    {
        if (!Apply(false) || Selected is not { } s) return;
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Scenario (*.json)|*.json", FileName = s.Name + ".json" };
        if (d.ShowDialog() != true) return;
        File.WriteAllText(d.FileName, ScenarioDefinition.ToJson(s));
        vm!.Log($"Scenario exported: {d.FileName}");
    }

    void DrawPreview()
    {
        profile.Children.Clear(); topView.Children.Clear();
        ScenarioDefinition s;
        try { s = FromEditor(); } catch { return; }
        double width = Math.Max(200, profile.ActualWidth > 0 ? profile.ActualWidth : 340), height = profile.Height, T = s.Duration;
        profileCaption.Text = s.LeadProfile.Any(x => x.StartWhenGapAtMost != null)
            ? "Time-only preview: gap-triggered maneuvers are evaluated only while running."
            : "Lead speed profile and fault windows (red)";
        // Simulate only the time-based lead maneuver to draw its speed over time.
        var pts = new PointCollection();
        double v = s.Initial.LeadSpeed, maxV = Math.Max(10, Math.Max(s.Initial.LeadSpeed * 3.6, s.LeadProfile.Select(x => x.TargetKph).DefaultIfEmpty(0).Max()) * 1.15);
        for (double t = 0; t <= T + 1e-9; t += Simulation.StepSeconds)
        {
            if (s.ActiveSegment(t) is { } seg)
            {
                double max = seg.Accel <= 0 ? double.PositiveInfinity : seg.Accel * Simulation.StepSeconds;
                v = Math.Max(0, v + Math.Clamp(seg.TargetKph / 3.6 - v, -max, max));
            }
            if (Math.Abs(t / 0.1 - Math.Round(t / 0.1)) < 1e-6) pts.Add(new Point(30 + (width - 40) * t / T, 10 + (height - 30) * (1 - v * 3.6 / maxV)));
        }
        foreach (var f in s.Faults)
        {
            var r = new Rectangle { Width = Math.Max(1, (width - 40) * (Math.Min(f.End, T) - f.Start) / T), Height = height - 30, Fill = Ui.Brush("#33C62828") };
            Canvas.SetLeft(r, 30 + (width - 40) * f.Start / T); Canvas.SetTop(r, 10); profile.Children.Add(r);
        }
        profile.Children.Add(new Line { X1 = 30, X2 = width - 10, Y1 = height - 20, Y2 = height - 20, Stroke = Ui.Line });
        profile.Children.Add(new Polyline { Points = pts, Stroke = Ui.Series[1], StrokeThickness = 2 });
        AddText(profile, $"{maxV:F0} km/h", 0, 2); AddText(profile, "0", 14, height - 28); AddText(profile, $"{T:F0} s", width - 40, height - 18);
        if (s.LeadProfile.Count == 0) AddText(profile, "No maneuver: lead speed is constant / controlled online", 40, 40);

        // Top view: x = distance ahead (0..range), y = lateral offset.
        double tw = Math.Max(200, topView.ActualWidth > 0 ? topView.ActualWidth : 340), th = topView.Height;
        double range = Math.Max(60, Math.Min(250, Math.Max(s.Initial.Gap, s.Traffic.Select(o => o.Distance).DefaultIfEmpty(0).Max()) + 20));
        double X(double d) => 30 + (tw - 40) * d / range;
        double Y(double lat) => th / 2 + lat * (th / 14);
        var road = new Rectangle { Width = tw, Height = 8 * th / 14, Fill = Ui.Brush("#5F6670") };
        Canvas.SetTop(road, Y(-4)); topView.Children.Add(road);
        topView.Children.Add(new Line { X1 = 0, X2 = tw, Y1 = Y(-1.9), Y2 = Y(-1.9), Stroke = Brushes.White, StrokeDashArray = new DoubleCollection { 4, 4 } });
        Car(X(-4.4), Y(0), 4.4, Ui.Series[0]);
        if (s.Initial.Gap <= range) Car(X(s.Initial.Gap), Y(0), 4.4, Ui.Series[1]);
        foreach (var o in s.Traffic.Where(o => o.Distance <= range))
        {
            Car(X(o.Distance), Y(o.Lateral), o.Length, Ui.Brush("#455A64"));
            if (o.LateralSpeed != 0 && o.Duration > 0)
                topView.Children.Add(new Line { X1 = X(o.Distance), X2 = X(o.Distance), Y1 = Y(o.Lateral), Y2 = Y(o.Lateral + o.LateralSpeed * o.Duration), Stroke = Brushes.White, StrokeThickness = 1.5 });
        }
        AddText(topView, $"{range:F0} m", tw - 44, 2);

        void Car(double x, double y, double length, Brush fill)
        {
            var r = new Rectangle { Width = Math.Max(4, (tw - 40) * length / range), Height = 1.9 * th / 14, Fill = fill, RadiusX = 2, RadiusY = 2 };
            Canvas.SetLeft(r, x); Canvas.SetTop(r, y - r.Height / 2); topView.Children.Add(r);
        }
    }

    static void AddText(Canvas c, string text, double x, double y)
    {
        var t = new TextBlock { Text = text, FontSize = 10, Foreground = Ui.Muted };
        Canvas.SetLeft(t, x); Canvas.SetTop(t, y); c.Children.Add(t);
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("View not attached.");
        yield return $"{vm.Project.Scenarios.Count} scenarios in project";
        list.SelectedItem = "Pedestrian crossing";
        yield return $"editor shows '{name.Text}' with {trafficRows.Count} fellow(s)";
        Download();
        if (vm.Bench.Scenario.Name != "Pedestrian crossing") throw new InvalidOperationException("Download did not reach the platform.");
        vm.Bench.Run(6);
        yield return $"after 6 s on platform: mode={vm.Bench.Model.Current.Mode}, collision={vm.Bench.Model.Collided}, ego={vm.Bench.Model.Current.EgoSpeed * 3.6:F1} km/h";
        gap.Text = "abc";
        bool rejected = !Apply(false);
        yield return $"invalid input rejected: {rejected} ({status.Text})";
        if (!rejected) throw new InvalidOperationException("Invalid gap was accepted.");
        var timeBefore = vm.Bench.Time;
        DownloadAndStart();
        if (vm.IsRunning || vm.Bench.Time != timeBefore || vm.Bench.Scenario.Name != "Pedestrian crossing")
            throw new InvalidOperationException("Invalid scenario started the previous simulation.");
        yield return "Download & start refuses invalid edits instead of running the previous scenario.";
        ShowSelected();
        list.SelectedItem = "Lead vehicle brakes";
        if (name.Text != "Lead vehicle brakes") throw new InvalidOperationException("Sweep scenario not loaded in the editor.");
        var priorTab = scenarioTabs.SelectedItem;
        scenarioTabs.SelectedItem = scenarioTabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Parameter sweep"));
        duration.Text = "7";
        sweepLow.Text = "1"; sweepHigh.Text = "5"; sweepCount.Text = "3";
        var projectBefore = vm.Project.ToJson();
        var benchBefore = (vm.Bench.Time, vm.Bench.Model.Current, vm.Bench.Model.Parameters,
            ScenarioDefinition.ToJson(vm.Bench.Scenario), vm.Bench.Bus.Database, vm.Bench.Bus.Enabled);
        var mappingsBefore = vm.Bench.Bus.Mappings.ToArray();
        sweepLow.Text = "0";
        sweepRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, sweepRun));
        if (sweepResults.ItemsSource is not null || !sweepStatus.Text.Contains("Zero means an instant speed step"))
            throw new InvalidOperationException("A zero rate was accepted or not explained in the parameter sweep.");
        yield return "Scenario sweep rejects zero because zero means an instant step.";
        sweepLow.Text = "1";
        sweepRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, sweepRun));
        if (sweepResults.ItemsSource is not IReadOnlyList<ScenarioSweepResult> results || sweepResults.Items.Count != 3
            || !results.Select(result => result.RampRate).SequenceEqual(new[] { 1d, 3d, 5d })
            || !sweepSetup.Text.Contains("built-in sample DBC and CAN mappings, and reference ACC calibration")
            || !sweepStatus.Text.Contains("Not a hardware test or a requirement verdict"))
            throw new InvalidOperationException("The Scenario sweep button did not populate its labeled three-run summary.");
        if (projectBefore != vm.Project.ToJson() || benchBefore != (vm.Bench.Time, vm.Bench.Model.Current,
            vm.Bench.Model.Parameters, ScenarioDefinition.ToJson(vm.Bench.Scenario), vm.Bench.Bus.Database, vm.Bench.Bus.Enabled)
            || !mappingsBefore.SequenceEqual(vm.Bench.Bus.Mappings))
            throw new InvalidOperationException("The virtual sweep changed the active project or bench.");
        yield return "Scenario sweep button: three labeled reference-bench results; active project and bench unchanged.";
        scenarioTabs.SelectedItem = priorTab;
        // Exercise real controls and round-trip the new model selection through Download.
        list.SelectedItem = "Grip lab - low grip";
        if (useDynamics.IsChecked != true || FromEditor().Dynamics != new VehicleDynamicsSettings(0.2, 0.15))
            throw new InvalidOperationException("Grip lab parameters were not retained by the scenario editor.");
        roadFriction.Text = "0";
        if (Apply(false)) throw new InvalidOperationException("Invalid grip accepted.");
        ShowSelected();
        Download();
        if (!vm.Bench.Model.UsesVehicleDynamics || vm.Bench.Variables.Read("Vehicle/Input/RoadFriction") != 0.2)
            throw new InvalidOperationException("Grip-limited scenario did not reach the platform.");
        vm.Bench.Run(1);
        if (Math.Abs(vm.Bench.Model.Current.Accel) > 0.2 * VehicleDynamicsSettings.Gravity + 1e-9)
            throw new InvalidOperationException("Applied acceleration exceeded low grip.");
        yield return "SIM-GRIP-UI: grip parameters retained, invalid grip rejected, download and physical bound verified.";
        list.SelectedItem = "Manual follow (default)";
        Download();
        vm.RefreshAll();
    }

    sealed class SegmentRow
    {
        public double Start { get; set; }
        public double TargetKph { get; set; }
        public double Accel { get; set; }
        public string GapThreshold { get; set; } = "";
    }
    sealed class FaultRow { public string Fault { get; set; } = ScenarioDefinition.RadarInvalid; public double Start { get; set; } public double End { get; set; } }
    sealed class TrafficRow
    {
        public string Name { get; set; } = ""; public string Kind { get; set; } = "Car";
        public double Distance { get; set; } public double Lateral { get; set; } public double SpeedKph { get; set; }
        public double LateralSpeed { get; set; } public double Start { get; set; } public double Duration { get; set; }
    }
}
