using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>
/// Measurement workspace arranged like ControlDesk: Project Manager and Variable Browser (left),
/// layouts as document tabs with freely placed instruments (centre), Instrument Selector and editable
/// instrument Properties (right), calibration working page, measurement configuration (trigger) and
/// Measurement Data Pool (bottom). Instruments are bound to variables by path.
/// </summary>
public sealed partial class MeasurementView : UserControl, ISelfCheck
{
    const double GridStep = 10;
    WorkbenchViewModel? vm;
    readonly TreeView projectTree = new() { BorderThickness = new Thickness(0) };
    readonly ListView variables = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0) };
    readonly TextBox filter = new() { Margin = new Thickness(4) };
    readonly TabControl layoutTabs = new();
    readonly Dictionary<string, Canvas> canvases = new();
    readonly List<Instrument> instruments = new();
    readonly ListBox selector = new() { BorderThickness = new Thickness(0) };
    readonly DataGrid calibration = Ui.Table(readOnly: false);
    readonly DataGrid measurementData = Ui.Table();
    readonly TextBlock recorderStatus = Ui.Label("Recorder idle", 12);
    readonly TabControl bottom = new();
    readonly BusNavigatorPane navigator;
    readonly TabItem navigatorTab;
    // Measurement configuration (recorder)
    readonly ComboBox raster = new() { ItemsSource = new[] { "20 ms", "100 ms", "500 ms" }, SelectedIndex = 0 };
    readonly CheckBox triggerOn = new() { Content = "Start on trigger condition", VerticalAlignment = VerticalAlignment.Center };
    readonly ComboBox triggerVariable = new() { IsEditable = true };
    readonly ComboBox triggerOperator = new() { ItemsSource = SequenceRunner.Operators, SelectedItem = "<" };
    sealed record TriggerModeOption(RecorderTriggerMode Mode, string Label);
    static ComboBox TriggerModeSelector() => new()
    {
        ItemsSource = new[]
        {
            new TriggerModeOption(RecorderTriggerMode.Rising, "Becomes true"),
            new TriggerModeOption(RecorderTriggerMode.Falling, "Becomes false"),
            new TriggerModeOption(RecorderTriggerMode.Level, "Is true (legacy)")
        },
        DisplayMemberPath = nameof(TriggerModeOption.Label),
        SelectedIndex = 0,
        ToolTip = "Edges compare the condition result on successive recorder samples. The first sample sets the initial state."
    };
    readonly ComboBox triggerMode = TriggerModeSelector(), stopTriggerMode = TriggerModeSelector();
    readonly TextBox triggerValue = Ui.Field("30"), preTrigger = Ui.Field("1"), stopAfter = Ui.Field("0");
    readonly CheckBox stopTriggerOn = new() { Content = "Stop on signal condition", VerticalAlignment = VerticalAlignment.Center };
    readonly ComboBox stopTriggerVariable = new() { IsEditable = true };
    readonly ComboBox stopTriggerOperator = new() { ItemsSource = SequenceRunner.Operators, SelectedItem = ">=" };
    readonly TextBox stopTriggerValue = Ui.Field("0.4");
    // Instrument properties
    readonly TextBlock propInfo = Ui.Label("Select an instrument on the layout.", 11.5);
    readonly ComboBox propTrace = new(), propColor = new() { ItemsSource = new[] { "Auto", "Blue", "Red", "Green", "Purple", "Black" } },
        propPattern = new() { ItemsSource = new[] { "Solid", "Dash", "Dot", "Dash-dot" } };
    readonly TextBox propTitle = Ui.Field(width: 170), propYMin = Ui.Field(width: 70), propYMax = Ui.Field(width: 70);
    readonly ComboBox plotRaster = new() { ItemsSource = VirtualPlotBuffer.Rasters, SelectedItem = 20 };
    readonly CheckBox plotTriggerOn = new() { Content = "Enable display trigger" };
    readonly ComboBox plotTriggerVariable = new() { IsEditable = true, MaxWidth = 170 };
    readonly ComboBox plotTriggerOperator = new() { ItemsSource = SequenceRunner.Operators, SelectedItem = ">=" };
    readonly ComboBox plotTriggerMode = new() { ItemsSource = Enum.GetValues<RecorderTriggerMode>(), SelectedItem = RecorderTriggerMode.Rising };
    readonly TextBox plotTriggerLevel = Ui.Field("1", width: 70), plotPreTrigger = Ui.Field("1", width: 70);
    readonly CheckBox plotRepeat = new() { Content = "Repeat (re-arm after sweep)" };
    readonly StackPanel plotTriggerProperties = new();
    readonly TextBox layoutName = new() { Width = 110, Margin = new Thickness(2, 14, 2, 2), ToolTip = "Name for New layout / Rename" };
    readonly List<VariableRow> rows = new();
    readonly List<ParameterRow> parameters = new();
    readonly List<RecordingRow> recordings = new();
    readonly CheckBox showPreviousRecordings = new() { Content = "Show recordings from previous projects", Margin = new Thickness(4) };
    long projectSession;
    int recordingNumber;
    IEnumerable<RecordingRow> CurrentRecordings => recordings.Where(r => r.ProjectSession == projectSession);
    Instrument? selected;
    RecordingData? lastSeen;
    string lastState = "";
    Point dragStart; double dragLeft, dragTop; bool dragging;

    public MeasurementView()
    {
        navigator = new BusNavigatorPane(() => vm);
        var ribbon = Ui.RibbonTabs(() => vm,
            ("Home", new[]
            {
                Ui.Group("Platform",
                    Ui.Command("Go online / start", Glyph.Play, () => vm?.Start.Execute(null)),
                    Ui.Command("Stop", Glyph.Stop, () => vm?.Stop.Execute(null)),
                    Ui.Command("Reset", Glyph.Reset, () => vm?.Reset.Execute(null))),
                Ui.Group("Recorder",
                    Ui.Command("Start recording", Glyph.Record, StartRecording, "Start (or arm, when a trigger is configured) the recorder"),
                    Ui.Command("Stop recording", Glyph.Stop, () => vm?.StopRecording.Execute(null)),
                    Ui.Command("Configure", Glyph.Settings, () => bottom.SelectedIndex = 1, "Measurement configuration: raster, trigger, duration")),
                Ui.Group("Measurement data",
                    Ui.Command("Show recording", Glyph.Chart, ShowRecording, "Display the selected recording with a measurement cursor"),
                    Ui.Command("Export MF4", Glyph.Export, () => ExportDialog("mf4")),
                    Ui.Command("Export CSV", Glyph.Export, () => ExportDialog("csv")),
                    Ui.Command("Remove from pool", Glyph.Delete, RemoveRecording, "Remove selected archived capture from this session; retain the MF4 evidence on disk"),
                    Ui.Command("Open archive folder", Glyph.Open, OpenArchiveFolder)),
                Ui.Group("Bus",
                    Ui.Command("Bus Navigator", Glyph.Settings, () => { bottom.SelectedItem = navigatorTab; navigator.Rebuild(); },
                        "Run-time bus access: switch messages off, force signals, send once (saved with the experiment)")),
                Ui.Group("Calculated variables",
                    Ui.Command("New calculated", Glyph.Add, NewCalculated, "Define a calculated variable from other variables (ControlDesk calculated variable)"),
                    Ui.Command("Edit", Glyph.Settings, EditCalculated, "Edit the calculated variable selected in the Variable Browser"),
                    Ui.Command("Delete", Glyph.Delete, DeleteCalculated, "Delete the calculated variable selected in the Variable Browser"))
            }),
            ("Layouting", new[]
            {
                Ui.Group("Instruments",
                    Ui.Command("Add instrument", Glyph.Add, AddInstrumentForSelection, "Add the instrument chosen in the Instrument Selector for the selected variables"),
                    Ui.Command("Delete", Glyph.Delete, RemoveSelected)),
                Ui.Group("Layouts", layoutName,
                    Ui.Command("New layout", Glyph.New, NewLayout),
                    Ui.Command("Rename", Glyph.Settings, RenameLayout),
                    Ui.Command("Delete layout", Glyph.Delete, DeleteLayout)),
                Ui.Group("Arrange",
                    Ui.Command("Arrange", Glyph.Settings, Arrange, "Arrange the instruments of this layout on the grid"),
                    Ui.Command("Default layouts", Glyph.Reset, () => LoadLayout(HilProject.DefaultLayout())))
            }),
            ("Calibration", new[]
            {
                Ui.Group("Data set",
                    Ui.Command("Reference page", Glyph.Reset, ResetToReference, "Discard working page changes"),
                    Ui.Command("Save data set", Glyph.Save, SaveDataSet),
                    Ui.Command("Load data set", Glyph.Open, LoadDataSet),
                    Ui.Command("Export virtual A2L", Glyph.Export, ExportVirtualA2l, "Export model variable descriptions only; no ECU addresses or calibration values"))
            }));

        // Variable Browser
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Variable", DisplayMemberBinding = new Binding(nameof(VariableRow.Path)), Width = 160 });
        grid.Columns.Add(new GridViewColumn { Header = "Value", DisplayMemberBinding = new Binding(nameof(VariableRow.Value)), Width = 58 });
        grid.Columns.Add(new GridViewColumn { Header = "Unit", DisplayMemberBinding = new Binding(nameof(VariableRow.Unit)), Width = 44 });
        variables.View = grid;
        variables.ToolTip = "Select variables and double-click (or Layouting ▸ Add instrument) to place the instrument chosen in the Instrument Selector.";
        variables.MouseDoubleClick += (_, _) => Ui.Safe(AddInstrumentForSelection);
        filter.TextChanged += (_, _) => ApplyFilter();
        var browser = new DockPanel();
        var filterRow = new DockPanel();
        filterRow.Children.Add(new TextBlock { Text = Glyph.Filter, FontFamily = Ui.Icons, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        filterRow.Children.Add(filter);
        DockPanel.SetDock(filterRow, Dock.Top);
        browser.Children.Add(filterRow);
        browser.Children.Add(variables);
        var left = Ui.Rows(Ui.Pane("Project Manager", projectTree), Ui.Pane("Variable Browser", browser), 330);

        // Calibration (working page)
        calibration.Columns.Add(Ui.TextColumn("Parameter", nameof(ParameterRow.Path), 1.6));
        calibration.Columns.Add(new DataGridTextColumn
        {
            Header = "Working page", Width = new DataGridLength(0.8, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(ParameterRow.Working)) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, ValidatesOnExceptions = true }
        });
        calibration.Columns.Add(Ui.TextColumn("Reference page", nameof(ParameterRow.Reference), 0.8));
        calibration.Columns.Add(Ui.TextColumn("Unit", nameof(ParameterRow.Unit), 0.5));
        calibration.Columns.Add(Ui.TextColumn("Description", nameof(ParameterRow.Description), 2));
        calibration.ItemsSource = parameters;

        // Measurement configuration
        var config = new StackPanel { Orientation = Orientation.Vertical };
        config.Children.Add(Ui.Form(("Raster", raster), ("Stop after [s] (0 = manual)", stopAfter)));
        config.Children.Add(Ui.Form(("", triggerOn), ("Trigger variable", triggerVariable), ("Condition", triggerOperator), ("Value", triggerValue), ("Start when condition", triggerMode), ("Pre-trigger [s]", preTrigger)));
        triggerVariable.Width = 220;
        config.Children.Add(Ui.Form(("", stopTriggerOn), ("Stop variable", stopTriggerVariable), ("Stop condition", stopTriggerOperator), ("Stop threshold", stopTriggerValue), ("Stop when condition", stopTriggerMode)));
        stopTriggerVariable.Width = 220;

        // Measurement Data Pool
        measurementData.Columns.Add(Ui.TextColumn("Recording", nameof(RecordingRow.Name), 1.2));
        measurementData.Columns.Add(Ui.TextColumn("Samples", nameof(RecordingRow.Samples), 0.6));
        measurementData.Columns.Add(Ui.TextColumn("Variables", nameof(RecordingRow.Channels), 0.6));
        measurementData.Columns.Add(Ui.TextColumn("Time [s]", nameof(RecordingRow.Range), 0.9));
        measurementData.Columns.Add(Ui.TextColumn("Scenario", nameof(RecordingRow.Scenario), 1.2));
        measurementData.Columns.Add(Ui.TextColumn("Project at capture", nameof(RecordingRow.Project), 1.5));
        measurementData.Name = "MeasurementRecordingPool";
        measurementData.IsSynchronizedWithCurrentItem = false;
        RefreshRecordingArchiveFilter();
        showPreviousRecordings.Checked += (_, _) => RefreshRecordingArchiveFilter();
        showPreviousRecordings.Unchecked += (_, _) => RefreshRecordingArchiveFilter();
        measurementData.MouseDoubleClick += (_, _) => Ui.Safe(ShowRecording);
        var dataPanel = new DockPanel();
        DockPanel.SetDock(recorderStatus, Dock.Top);
        dataPanel.Children.Add(recorderStatus);
        DockPanel.SetDock(showPreviousRecordings, Dock.Top);
        dataPanel.Children.Add(showPreviousRecordings);
        dataPanel.Children.Add(measurementData);
        bottom.Items.Add(new TabItem { Header = "Calibration — working page", Content = calibration });
        bottom.Items.Add(new TabItem { Header = "Measurement configuration", Content = new ScrollViewer { Content = config } });
        bottom.Items.Add(new TabItem { Header = "Measurement Data Pool", Content = dataPanel });
        navigatorTab = new TabItem { Header = "Bus Navigator", Content = navigator };
        bottom.Items.Add(navigatorTab);

        // Instrument Selector and Properties
        foreach (var t in HilProject.InstrumentTypes) selector.Items.Add(t);
        selector.SelectedIndex = 0;
        selector.MouseDoubleClick += (_, _) => Ui.Safe(AddInstrumentForSelection);
        var props = new StackPanel();
        props.Children.Add(propInfo);
        props.Children.Add(Ui.Form(("Title", propTitle), ("Y axis min", propYMin), ("Y axis max", propYMax)));
        props.Children.Add(Ui.Form(("Plot trace", propTrace), ("Line color", propColor), ("Line style", propPattern)));
        propTrace.SelectionChanged += (_, _) => ShowTraceStyle();
        plotTriggerProperties.Children.Add(Ui.Label("Time Plotter — display acquisition", 12, true));
        plotTriggerProperties.Children.Add(Ui.Form(("Leading raster (ms)", plotRaster), ("", plotTriggerOn),
            ("Trigger variable", plotTriggerVariable), ("Condition", plotTriggerOperator), ("Level", plotTriggerLevel),
            ("Edge / level", plotTriggerMode), ("Pre-trigger (s)", plotPreTrigger), ("", plotRepeat)));
        plotTriggerProperties.Children.Add(Ui.Label("Independent of recording. Trigger checked every 20 ms; display raster 20/100/500 ms.", 11, color: Ui.Muted));
        plotTriggerProperties.Children.Add(Ui.Small("Re-arm display", () => { if (selected is TimePlotter plot) plot.Clear(); }));
        props.Children.Add(plotTriggerProperties);
        props.Children.Add(Ui.Small("Apply properties", ApplyInstrumentProperties));
        props.Children.Add(Ui.Label("Leave Y min/max empty for automatic scaling (Time Plotter).", 11, color: Ui.Muted));
        var right = Ui.Rows(Ui.Pane("Instrument Selector", selector), Ui.Pane("Properties", new ScrollViewer { Content = props }), 330);

        layoutTabs.SelectionChanged += (_, e) => { if (e.Source == layoutTabs) BuildTree(); };
        var centre = Ui.Rows(layoutTabs, Ui.Pane("Variable editor / measurement", bottom), 210);
        Content = Ui.Workspace(ribbon, Ui.Columns(left, centre, right, 290, 240));
        Loaded += (_, _) => Attach();
    }

    void Attach()
    {
        if (vm != null || DataContext is not WorkbenchViewModel model) { RefreshAll(); return; }
        vm = model;
        RebuildVariables();
        triggerVariable.Text = "Environment/Gap";
        stopTriggerVariable.Text = "Simulation/Time";
        BuildParameters();
        LoadLayout(vm.Project.Layout);
        vm.Bench.Stepped += () => { foreach (var i in instruments) i.OnStep(); };
        vm.Ticked += RefreshAll;
        vm.VariablesChanged += RebuildVariables;
        vm.PlatformReset += () => { foreach (var i in instruments) i.Clear(); BuildParameters(); };
        vm.ProjectLoaded += () =>
        {
            projectSession++;
            lastSeen = vm.Bench.Recorder.Last;
            showPreviousRecordings.IsChecked = false;
            measurementData.SelectedItem = null;
            RefreshRecordingArchiveFilter();
            RebuildVariables();
            LoadLayout(vm.Project.Layout);
            BuildParameters();
            navigator.Rebuild();
        };
        navigator.Rebuild();
        RefreshAll();
    }

    /// <summary>Re-reads the variable description (calculated variables may have been added or removed).</summary>
    void RebuildVariables()
    {
        if (vm is null) return;
        rows.Clear();
        foreach (var v in vm.Bench.Variables.All) rows.Add(new VariableRow(v));
        var paths = vm.Bench.Variables.All.Select(v => v.Path).ToList();
        string start = triggerVariable.Text, stop = stopTriggerVariable.Text;
        triggerVariable.ItemsSource = paths; triggerVariable.Text = start;
        stopTriggerVariable.ItemsSource = paths; stopTriggerVariable.Text = stop;
        ApplyFilter();
        BuildTree();
    }

    CalculatedVariableDefinition? SelectedCalculated()
    {
        var path = variables.SelectedItems.OfType<VariableRow>().FirstOrDefault()?.Path;
        return vm?.Bench.CalculatedVariables.FirstOrDefault(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    string? CheckCalculated(List<CalculatedVariableDefinition> candidate)
    {
        try { new Bench().ApplyCalculatedVariables(candidate); return null; }
        catch (ArgumentException ex) { return ex.Message; }
    }

    void NewCalculated()
    {
        if (vm is null) return;
        var list = vm.Bench.CalculatedVariables.ToList();
        var dialog = new CalculatedVariableDialog(null, vm.Bench.Variables.All.Select(v => v.Path),
            d => CheckCalculated([.. list, d])) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Result is { } created)
            vm.ApplyCalculatedVariables([.. list, created]);
    }

    void EditCalculated()
    {
        if (vm is null) return;
        var existing = SelectedCalculated() ?? throw new InvalidOperationException("Select a Calculated/… variable in the Variable Browser first.");
        var list = vm.Bench.CalculatedVariables.ToList();
        int index = list.IndexOf(existing);
        List<CalculatedVariableDefinition> With(CalculatedVariableDefinition d) { var copy = list.ToList(); copy[index] = d; return copy; }
        var dialog = new CalculatedVariableDialog(existing, vm.Bench.Variables.All.Select(v => v.Path)
            .Where(p => !p.Equals(existing.Path, StringComparison.OrdinalIgnoreCase)),
            d => !d.Name.Equals(existing.Name, StringComparison.OrdinalIgnoreCase) && vm.CalculatedVariableUsers(existing.Path).Any()
                ? $"{existing.Path} is in use; keep its name or remove the uses first." : CheckCalculated(With(d)))
        { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Result is { } edited)
        {
            vm.ApplyCalculatedVariables(With(edited));
            LoadLayout(vm.Project.Layout);
        }
    }

    void DeleteCalculated()
    {
        if (vm is null) return;
        var existing = SelectedCalculated() ?? throw new InvalidOperationException("Select a Calculated/… variable in the Variable Browser first.");
        vm.ApplyCalculatedVariables(vm.Bench.CalculatedVariables.Where(d => d != existing).ToList());
    }

    void ApplyFilter()
    {
        string f = filter.Text.Trim();
        variables.ItemsSource = rows.Where(r => f.Length == 0 || r.Path.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    void BuildParameters()
    {
        if (vm is null) return;
        parameters.Clear();
        // Table points (CURVE / MAP) are calibrated in the Table Editor, not on the scalar working page.
        foreach (var v in vm.Bench.Variables.All.Where(v => v.Kind == VariableKind.Parameter && Bench.FindTable(v.Path) is null))
            parameters.Add(new ParameterRow(v, ReferenceValue(v.Name), vm));
        calibration.Items.Refresh();
        BuildTree();
    }

    // Reference page values of table points, read from an untouched platform.
    static readonly Lazy<Bench> ReferenceBench = new(() => new Bench());

    static double ReferenceValue(string name) =>
        (double)(typeof(ModelParameters).GetProperty(name)?.GetValue(ModelParameters.Reference) ?? 0d);

    void BuildTree()
    {
        if (vm is null) return;
        projectTree.Items.Clear();
        TreeViewItem N(string text, bool open = true) => new() { Header = text, IsExpanded = open };
        var project = N($"Project: {vm.Project.Name}");
        var experiment = N("Experiment: ACC_Experiment");
        var platforms = N("Platforms/Devices");
        var platform = N($"VirtualPlatform (VEOS-like) — {(vm.IsRunning ? "online, measuring" : "online, stopped")}");
        platform.Items.Add(N($"Application: {vm.Bench.ApplicationName}.rta", false));
        platform.Items.Add(N($"Variable description: {vm.Bench.Variables.All.Count} variables", false));
        platforms.Items.Add(platform);
        platforms.Items.Add(N($"VCAN 1 (bus monitoring) — {vm.Bench.Bus.Database.Messages.Count} messages", false));
        var layouts = N("Layouts");
        foreach (var name in canvases.Keys)
            layouts.Items.Add(N($"{name} ({instruments.Count(i => i.Spec.Layout == name)} instruments){(name == ActiveLayout ? "  ◄" : "")}", false));
        var dataSets = N("Data Sets");
        int changed = parameters.Count(p => p.IsChanged);
        dataSets.Items.Add(N("Reference page (read-only)", false));
        dataSets.Items.Add(N($"Working page ({changed} changed)", false));
        var reference = ReferenceBench.Value;
        foreach (var t in Bench.CalibrationTables)
        {
            int edited = t.AllPaths.Count(p => Math.Abs(vm.Bench.Variables.Read(p) - reference.Variables.Read(p)) > 1e-12);
            dataSets.Items.Add(N($"{t.Name} ({(t.IsMap ? $"MAP {t.XPaths.Count}×{t.YPaths.Count}" : $"CURVE {t.XPaths.Count}")}, {edited} changed) — Table Editor", false));
        }
        var calculatedNode = N($"Calculated variables ({vm.Bench.CalculatedVariables.Count})", false);
        foreach (var d in vm.Bench.CalculatedVariables) calculatedNode.Items.Add(N($"{d.Path} = {d.Expression}", false));
        var data = N("Measurement Data");
        foreach (var r in CurrentRecordings) data.Items.Add(N($"{r.Name} — {r.Samples} samples", false));
        if (!CurrentRecordings.Any()) data.Items.Add(N("(no recordings in this project session)", false));
        var busNode = N($"Bus Navigator ({vm.Bench.Bus.DisabledMessages.Count} off, {vm.Bench.Bus.Overrides.Count} forced)", false);
        foreach (var m in vm.Bench.Bus.DisabledMessages.Order(StringComparer.Ordinal)) busNode.Items.Add(N($"{m}: transmission off", false));
        foreach (var o in vm.Bench.Bus.Overrides.OrderBy(o => o.Key, StringComparer.Ordinal)) busNode.Items.Add(N($"{o.Key} = {Ui.Num(o.Value, "G6")}", false));
        experiment.Items.Add(platforms); experiment.Items.Add(layouts); experiment.Items.Add(dataSets); experiment.Items.Add(calculatedNode); experiment.Items.Add(busNode); experiment.Items.Add(data);
        project.Items.Add(experiment);
        projectTree.Items.Add(project);
    }

    void RefreshAll()
    {
        if (vm is null) return;
        var rec = vm.Bench.Recorder;
        if (rec.Last != null && !ReferenceEquals(rec.Last, lastSeen))
        {
            lastSeen = rec.Last;
            recordings.Insert(0, new RecordingRow($"Recording_{++recordingNumber:000}", rec.Last, vm.Bench.Scenario.Name, vm.ProjectTitle, projectSession));
            RefreshRecordingArchiveFilter();
            measurementData.SelectedIndex = 0;
            if (!rec.IsRecording) vm.Log($"Recording finished: {rec.Last.SampleCount} samples ({(rec.TriggerTime is { } tt ? $"trigger at {tt:F2} s" : "manual")}).");
            BuildTree();
        }
        string state = $"{vm.IsRunning}|{instruments.Count}|{parameters.Count(p => p.IsChanged)}|{vm.Bench.ApplicationName}|{canvases.Count}|{vm.Bench.Bus.Overrides.Count}|{vm.Bench.Bus.DisabledMessages.Count}";
        if (state != lastState) { lastState = state; BuildTree(); }
        if (!IsVisible) return;
        foreach (var r in rows) r.Update();
        foreach (var i in instruments) i.Refresh();
        foreach (var p in parameters) p.Update();
        if (navigatorTab.IsSelected) navigator.RefreshLive();
        recorderStatus.Text = rec.IsArmed
            ? $"◌ Armed — {DescribeTrigger(rec.Trigger!)} (pre-trigger {Ui.Num(rec.PreTrigger)} s)"
            : rec.IsRecording
                ? $"● Recording {rec.Channels.Count} variables · {rec.SampleCount} samples · {rec.Duration:F1} s · raster {rec.Downsample * 20} ms{(rec.StopAfter > 0 ? $" · stops after {Ui.Num(rec.StopAfter)} s" : "")}"
                : $"{rec.StopNotice ?? "Recorder idle"} · {CurrentRecordings.Count()} current project recording(s) — double-click one to display it";
        recorderStatus.Foreground = rec.IsRecording ? Ui.Fail : Ui.Muted;
    }

    // ---------- Layouts ----------
    string ActiveLayout => (layoutTabs.SelectedItem as TabItem)?.Tag as string ?? canvases.Keys.FirstOrDefault() ?? "Layout 1";

    Canvas CanvasFor(string name)
    {
        if (canvases.TryGetValue(name, out var existing)) return existing;
        var dots = new DrawingBrush(new GeometryDrawing(Ui.Brush("#C9D2DC"), null, new EllipseGeometry(new Point(0.5, 0.5), 0.7, 0.7)))
        { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, GridStep, GridStep), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, GridStep, GridStep), ViewboxUnits = BrushMappingMode.Absolute };
        dots.Freeze();
        var canvas = new Canvas { Width = 1000, Height = 520, Background = dots };
        canvas.MouseMove += (_, e) => DragMove(canvas, e);
        canvas.MouseLeftButtonUp += (_, _) => EndDrag(canvas);
        canvases[name] = canvas;
        layoutTabs.Items.Add(new TabItem
        {
            Header = "Layout: " + name, Tag = name,
            // Avoid the Windows theme's ancestor bindings on document tabs that
            // leave the visual tree while switching or reopening projects.
            OverridesDefaultStyle = true,
            Style = (Style)FindResource("ToolTabItem"),
            Content = new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White }
        });
        return canvas;
    }

    void LoadLayout(IEnumerable<InstrumentSpec> specs)
    {
        if (vm is null) return;
        foreach (var c in canvases.Values) c.Children.Clear();
        canvases.Clear(); layoutTabs.Items.Clear(); instruments.Clear(); selected = null;
        var list = specs.ToList();
        foreach (var name in list.Select(s => s.Layout).Distinct()) CanvasFor(name);
        if (canvases.Count == 0) CanvasFor("Layout 1");
        foreach (var s in list) Ui.Safe(() => Add(s));
        layoutTabs.SelectedIndex = 0;
        StoreLayout();
        ShowProperties();
    }

    void NewLayout()
    {
        string name = layoutName.Text.Trim();
        if (name.Length == 0) { int n = canvases.Count + 1; while (canvases.ContainsKey($"Layout {n}")) n++; name = $"Layout {n}"; }
        if (canvases.ContainsKey(name)) throw new ArgumentException($"A layout named '{name}' already exists.");
        CanvasFor(name);
        layoutTabs.SelectedIndex = layoutTabs.Items.Count - 1;
        vm?.Log($"Layout '{name}' created.");
        BuildTree();
    }

    void RenameLayout()
    {
        string oldName = ActiveLayout, name = layoutName.Text.Trim();
        if (name.Length == 0) throw new ArgumentException("Type the new layout name in the box first.");
        if (canvases.ContainsKey(name)) throw new ArgumentException($"A layout named '{name}' already exists.");
        var specs = instruments.Select(i => i.Spec.Layout == oldName ? i.Spec with { Layout = name } : i.Spec).ToList();
        var order = canvases.Keys.Select(k => k == oldName ? name : k).ToList();
        LoadLayout(order.SelectMany(l => specs.Where(s => s.Layout == l)));
        foreach (var l in order) CanvasFor(l);   // keep layouts that have no instruments
        layoutTabs.SelectedIndex = order.IndexOf(name);
        StoreLayout();
        vm?.Log($"Layout '{oldName}' renamed to '{name}'.");
    }

    void DeleteLayout()
    {
        if (canvases.Count <= 1) { vm?.Log("An experiment needs at least one layout."); return; }
        string name = ActiveLayout;
        foreach (var i in instruments.Where(i => i.Spec.Layout == name).ToList()) instruments.Remove(i);
        canvases.Remove(name);
        layoutTabs.Items.Remove(layoutTabs.Items.OfType<TabItem>().First(t => (string)t.Tag == name));
        layoutTabs.SelectedIndex = 0;
        selected = null; ShowProperties();
        StoreLayout();
        vm?.Log($"Layout '{name}' deleted.");
    }

    void Add(InstrumentSpec spec)
    {
        var canvas = CanvasFor(spec.Layout);
        var i = Instrument.Create(vm!.Bench, spec, vm, navigator.Rebuild);
        if (spec.X < 0 || spec.Y < 0) { var (x, y) = FreeSpot(spec.Layout, i.Width, i.Height); i.Spec = spec with { X = x, Y = y }; }
        Canvas.SetLeft(i, i.Spec.X); Canvas.SetTop(i, i.Spec.Y);
        i.Selected += Select;
        i.MouseLeftButtonDown += (_, e) => BeginDrag(i, canvas, e);
        var menu = new ContextMenu();
        var remove = new MenuItem { Header = "Delete instrument" };
        remove.Click += (_, _) => { Select(i); RemoveSelected(); };
        menu.Items.Add(remove);
        i.ContextMenu = menu;
        instruments.Add(i);
        canvas.Children.Add(i);
        i.Clear();
        GrowCanvas(spec.Layout);
    }

    (double X, double Y) FreeSpot(string layout, double w, double h)
    {
        var others = instruments.Where(i => i.Spec.Layout == layout).ToList();
        for (double y = GridStep; y < 4000; y += GridStep * 2)
            for (double x = GridStep; x + w < 1000; x += GridStep * 2)
            {
                var r = new Rect(x, y, w, h);
                if (others.All(i => !r.IntersectsWith(new Rect(i.Spec.X - 4, i.Spec.Y - 4, i.Width + 8, i.Height + 8)))) return (x, y);
            }
        return (GridStep, GridStep);
    }

    void GrowCanvas(string layout)
    {
        var c = CanvasFor(layout);
        var list = instruments.Where(i => i.Spec.Layout == layout).ToList();
        c.Width = Math.Max(1000, list.Select(i => i.Spec.X + i.Width).DefaultIfEmpty(0).Max() + 40);
        c.Height = Math.Max(520, list.Select(i => i.Spec.Y + i.Height).DefaultIfEmpty(0).Max() + 40);
    }

    void BeginDrag(Instrument i, Canvas canvas, MouseButtonEventArgs e)
    {
        Select(i);
        dragging = true; dragStart = e.GetPosition(canvas); dragLeft = i.Spec.X; dragTop = i.Spec.Y;
        canvas.CaptureMouse();
    }

    void DragMove(Canvas canvas, MouseEventArgs e)
    {
        if (!dragging || selected is null) return;
        var p = e.GetPosition(canvas);
        double x = Math.Max(0, Math.Round((dragLeft + p.X - dragStart.X) / GridStep) * GridStep), y = Math.Max(0, Math.Round((dragTop + p.Y - dragStart.Y) / GridStep) * GridStep);
        Canvas.SetLeft(selected, x); Canvas.SetTop(selected, y);
        selected.Spec = selected.Spec with { X = x, Y = y };
    }

    void EndDrag(Canvas canvas)
    {
        if (!dragging) return;
        dragging = false; canvas.ReleaseMouseCapture();
        if (selected != null) GrowCanvas(selected.Spec.Layout);
        StoreLayout(); ShowProperties();
    }

    void Arrange()
    {
        string layout = ActiveLayout;
        var specs = instruments.Select(i => i.Spec.Layout == layout ? i.Spec with { X = -1, Y = -1 } : i.Spec).ToList();
        LoadLayout(specs);
        layoutTabs.SelectedIndex = canvases.Keys.ToList().IndexOf(layout);
        vm?.Log($"Layout '{layout}' arranged.");
    }

    void Select(Instrument i)
    {
        if (selected != null) selected.IsSelected = false;
        selected = i; i.IsSelected = true;
        ShowProperties();
    }

    void ShowProperties()
    {
        propTrace.ItemsSource = selected?.Spec is { Type: "Time Plotter" } plot ? plot.Variables.Take(4).ToList() : null;
        propTrace.SelectedIndex = propTrace.HasItems ? 0 : -1;
        ShowTraceStyle();
        plotTriggerProperties.Visibility = selected?.Spec.Type == "Time Plotter" ? Visibility.Visible : Visibility.Collapsed;
        if (selected?.Spec is { Type: "Time Plotter" } plotSpec && vm is not null)
        {
            plotRaster.SelectedItem = plotSpec.PlotRasterMs;
            plotTriggerVariable.ItemsSource = vm.Bench.Variables.All.Select(v => v.Path).ToList();
            var trigger = plotSpec.PlotTrigger;
            plotTriggerOn.IsChecked = trigger is not null;
            plotTriggerVariable.Text = trigger?.Variable ?? plotSpec.Variables[0];
            plotTriggerOperator.SelectedItem = trigger?.Operator ?? ">=";
            plotTriggerLevel.Text = Ui.Num(trigger?.Level ?? 1);
            plotTriggerMode.SelectedItem = trigger?.Mode ?? RecorderTriggerMode.Rising;
            plotPreTrigger.Text = Ui.Num(trigger?.PreTrigger ?? 1);
            plotRepeat.IsChecked = trigger?.Repeat ?? false;
        }
        if (selected is null || vm is null) { propInfo.Text = "Select an instrument on the layout."; propTitle.Text = propYMin.Text = propYMax.Text = ""; return; }
        var s = selected.Spec;
        var vars = HilProject.IsBusInstrument(s.Type) ? new[] { $"• Bus target: {s.BusTarget}" } : s.Variables.Select(p => vm.Bench.Variables[p]).Select(v => $"• {v.Path} [{v.Unit}] {(v.Writable ? "(writable)" : "(read-only)")}");
        propInfo.Text = $"Instrument: {s.Type}\nLayout: {s.Layout}\nPosition: {s.X:0}, {s.Y:0} · size {selected.Width:0} × {selected.Height:0}\nConnected variables:\n{string.Join("\n", vars)}";
        propTitle.Text = s.Title;
        propYMin.Text = s.YMin is double lo ? Ui.Num(lo) : "";
        propYMax.Text = s.YMax is double hi ? Ui.Num(hi) : "";
    }

    void ShowTraceStyle()
    {
        int i = propTrace.SelectedIndex;
        propColor.IsEnabled = propPattern.IsEnabled = i >= 0;
        var style = i >= 0 && selected?.Spec.TraceStyles is { } styles && i < styles.Count ? styles[i] : null;
        propColor.SelectedItem = style?.Color ?? "Auto";
        propPattern.SelectedItem = style?.Pattern ?? "Solid";
        if (propColor.SelectedIndex < 0) propColor.SelectedIndex = 0;
        if (propPattern.SelectedIndex < 0) propPattern.SelectedIndex = 0;
    }

    void ApplyInstrumentProperties()
    {
        if (selected is null) return;
        double? Read(TextBox box, string label) => box.Text.Trim().Length == 0 ? null : Ui.TryParse(box.Text, out var v) ? v : throw new FormatException($"{label}: enter a number or leave empty.");
        double? lo = Read(propYMin, "Y axis min"), hi = Read(propYMax, "Y axis max");
        if (lo.HasValue != hi.HasValue || (lo.HasValue && hi <= lo)) throw new ArgumentException("Give both Y min and Y max (min < max), or leave both empty.");
        var spec = selected.Spec with { Title = propTitle.Text.Trim(), YMin = lo, YMax = hi };
        if (spec.Type == "Time Plotter")
        {
            PlotTriggerSettings? trigger = null;
            if (plotTriggerOn.IsChecked == true)
            {
                if (!Ui.TryParse(plotTriggerLevel.Text, out var level) || !Ui.TryParse(plotPreTrigger.Text, out var pre))
                    throw new ArgumentException("Enter a valid trigger level and pre-trigger time.");
                trigger = new(plotTriggerVariable.Text.Trim(), (string?)plotTriggerOperator.SelectedItem ?? ">=", level,
                    (RecorderTriggerMode?)plotTriggerMode.SelectedItem ?? RecorderTriggerMode.Rising, pre, plotRepeat.IsChecked == true);
                trigger.Validate(vm!.Bench.Variables);
            }
            spec = spec with { PlotRasterMs = (int?)plotRaster.SelectedItem ?? 20, PlotTrigger = trigger };
        }
        int traceIndex = propTrace.SelectedIndex;
        if (spec.Type == "Time Plotter" && traceIndex >= 0)
        {
            var styles = new PlotTraceStyle?[Math.Min(4, spec.Variables.Count)];
            if (spec.TraceStyles is { } saved)
                for (int i = 0; i < Math.Min(styles.Length, saved.Count); i++) styles[i] = saved[i];
            string color = (string?)propColor.SelectedItem ?? "Auto";
            string pattern = (string?)propPattern.SelectedItem ?? "Solid";
            styles[traceIndex] = color == "Auto" && pattern == "Solid" ? null : new PlotTraceStyle(color, pattern);
            spec = spec with { TraceStyles = styles.Any(s => s is not null) ? styles : null };
        }
        var canvas = CanvasFor(spec.Layout);
        canvas.Children.Remove(selected); instruments.Remove(selected); selected = null;
        Add(spec);
        Select(instruments[^1]);
        if (traceIndex >= 0) propTrace.SelectedIndex = traceIndex;
        StoreLayout();
        vm?.Log($"{spec.Type} properties applied.");
    }

    void AddInstrumentForSelection()
    {
        if (vm is null) return;
        string type = selector.SelectedItem as string ?? "Display";
        string layout = ActiveLayout;
        if (HilProject.IsBusInstrument(type))
        {
            bottom.SelectedItem = navigatorTab;
            string? target = type == "Bus Message Switch" ? navigator.SelectedMessage : navigator.SelectedSignal;
            if (string.IsNullOrWhiteSpace(target)) { vm.Log("Select the message or signal in Bus Navigator first."); return; }
            Add(new InstrumentSpec(type, [], type + ": " + target, Layout: layout, BusTarget: target));
            StoreLayout();
            vm.Log($"{type} added to '{layout}' for {target}.");
            return;
        }
        var paths = variables.SelectedItems.OfType<VariableRow>().Select(r => r.Path).ToList();
        if (paths.Count == 0) { vm.Log("Select one or more variables in the Variable Browser first."); return; }
        if (type == "Table Editor")
        {
            var table = paths.Select(Bench.FindTable).FirstOrDefault(t => t is not null);
            if (table is null)
            {
                vm.Log("Table Editor: select a point of a calibration table (Parameters/TimeGapFactor/… or Parameters/AebTtcFactor/…).");
                return;
            }
            Add(new InstrumentSpec(type, table.ValuePathsFlat.ToList(), table.Name, Layout: layout));
            StoreLayout();
            vm.Log($"Table Editor for {table.Name} added to '{layout}'.");
            return;
        }
        if (type == "Time Plotter") Add(new InstrumentSpec(type, paths.Take(4).ToList(), Layout: layout));
        else if (type == "XY Plotter")
        {
            if (paths.Count != 2)
            {
                vm.Log("XY Plotter requires exactly two variables. Select X first, then Y.");
                return;
            }
            Add(new InstrumentSpec(type, paths, Layout: layout));
        }
        else foreach (var p in paths) Add(new InstrumentSpec(type, new[] { p }, Layout: layout));
        StoreLayout();
        vm.Log($"{type} added to '{layout}' for {string.Join(", ", paths)}.");
    }

    void RemoveSelected()
    {
        if (selected is null) return;
        CanvasFor(selected.Spec.Layout).Children.Remove(selected); instruments.Remove(selected); selected = null;
        ShowProperties();
        StoreLayout();
    }

    void StoreLayout() { if (vm != null) vm.Project.Layout = instruments.Select(i => i.Spec).ToList(); }

    // ---------- Recorder ----------
    static string DescribeTrigger(RecorderTrigger trigger) =>
        $"'{trigger.Variable} {trigger.Operator} {Ui.Num(trigger.Value)}' " +
        (trigger.Mode switch
        {
            RecorderTriggerMode.Rising => "becomes true",
            RecorderTriggerMode.Falling => "becomes false",
            _ => "is true (legacy level)"
        });

    void StartRecording()
    {
        if (vm is null) return;
        var rec = vm.Bench.Recorder;
        double Read(TextBox box, string label) => Ui.TryParse(box.Text, out var v) ? v : throw new FormatException($"{label}: enter a number.");
        rec.Downsample = raster.SelectedIndex switch { 1 => 5, 2 => 25, _ => 1 };
        rec.StopAfter = Read(stopAfter, "Stop after");
        rec.PreTrigger = triggerOn.IsChecked == true ? Read(preTrigger, "Pre-trigger") : 0;
        static RecorderTriggerMode SelectedMode(ComboBox box) =>
            (box.SelectedItem as TriggerModeOption)?.Mode ?? RecorderTriggerMode.Rising;
        rec.Trigger = triggerOn.IsChecked == true
            ? new RecorderTrigger(triggerVariable.Text.Trim(), triggerOperator.SelectedItem as string ?? "<", Read(triggerValue, "Trigger value"))
                { Mode = SelectedMode(triggerMode) }
            : null;
        if (rec.Trigger != null && !vm.Bench.Variables.Contains(rec.Trigger.Variable)) throw new ArgumentException($"Unknown trigger variable '{rec.Trigger.Variable}'.");
        rec.StopTrigger = stopTriggerOn.IsChecked == true
            ? new RecorderTrigger(stopTriggerVariable.Text.Trim(), stopTriggerOperator.SelectedItem as string ?? ">=", Read(stopTriggerValue, "Stop threshold"))
                { Mode = SelectedMode(stopTriggerMode) }
            : null;
        if (rec.StopTrigger != null && !vm.Bench.Variables.Contains(rec.StopTrigger.Variable))
            throw new ArgumentException($"Unknown stop trigger variable '{rec.StopTrigger.Variable}'.");
        var channels = instruments.SelectMany(i => i.Spec.Variables).Distinct().ToList();
        rec.Channels.Clear();
        rec.Channels.AddRange(channels.Count > 0 ? channels : Recorder.DefaultChannels);
        vm.StartRecording.Execute(null);
        if (rec.Trigger != null) vm.Log($"Recorder start trigger: {DescribeTrigger(rec.Trigger)}, pre-trigger {Ui.Num(rec.PreTrigger)} s.");
        if (rec.StopTrigger != null) vm.Log($"Recorder stop trigger: {DescribeTrigger(rec.StopTrigger)}.");
        if (!vm.IsRunning) vm.Log("Start the platform to capture data.");
        RefreshAll();
    }

    RecordingRow? SelectedRow => measurementData.SelectedItem as RecordingRow ?? CurrentRecordings.FirstOrDefault();

    void RefreshRecordingArchiveFilter()
    {
        measurementData.ItemsSource = (showPreviousRecordings.IsChecked == true ? recordings.AsEnumerable() : CurrentRecordings).ToArray();
        measurementData.SelectedItem = null;
    }

    void RemoveRecording()
    {
        if (vm is null || measurementData.SelectedItem is not RecordingRow row)
        {
            vm?.Log("Select a recording explicitly to remove it from the pool.");
            return;
        }
        if (!RemoveArchivedRow(row))
            vm.Log("Recording not removed: no verified MF4 archive exists. Export and retain the evidence first.");
    }

    bool RemoveArchivedRow(RecordingRow row)
    {
        if (vm?.ArchivedMeasurementPath(row.Data) is not { } path) return false;
        if (!recordings.Remove(row)) return false;
        RefreshRecordingArchiveFilter();
        BuildTree();
        vm.Log($"Removed {row.Name} from the session pool; MF4 retained at {path}");
        return true;
    }

    void OpenArchiveFolder()
    {
        string directory = WorkbenchViewModel.MeasurementArchiveDirectory();
        Directory.CreateDirectory(directory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
    }

    void ShowRecording()
    {
        if (SelectedRow is not { } row) { vm?.Log("No recording in the Measurement Data Pool yet."); return; }
        var w = new RecordingWindow(row.Data, $"{row.Project} · {row.Name}") { Owner = Window.GetWindow(this) };
        w.Show();
        lastViewer = w;
    }

    RecordingWindow? lastViewer;

    void ExportDialog(string kind)
    {
        if (SelectedRow is not { } row) { vm?.Log("No finished recording to export. Start and stop the recorder first."); return; }
        var d = new Microsoft.Win32.SaveFileDialog
        {
            Filter = kind == "mf4" ? "ASAM MDF 4 (*.mf4)|*.mf4" : "CSV (*.csv)|*.csv",
            FileName = $"{row.Name}.{kind}"
        };
        if (d.ShowDialog() == true) Export(d.FileName, kind, row.Data);
    }

    void Export(string path, string kind, RecordingData data)
    {
        Ui.EnsureDirectory(path);
        if (kind == "mf4") File.WriteAllBytes(path, data.ToMf4()); else File.WriteAllText(path, data.ToCsv());
        vm!.Log($"Recording exported ({data.SampleCount} samples): {path}");
    }

    // ---------- Calibration ----------
    void ResetToReference()
    {
        if (vm is null) return;
        vm.Calibrate(ModelParameters.Reference);
        BuildParameters();
        vm.Log("Calibration reset to the reference page.");
    }

    void SaveDataSet()
    {
        if (vm is null) return;
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Data set (*.json)|*.json", FileName = "acc-dataset.json" };
        if (d.ShowDialog() != true) return;
        File.WriteAllText(d.FileName, System.Text.Json.JsonSerializer.Serialize(vm.Bench.Model.Parameters, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        vm.Log($"Data set saved: {d.FileName}");
    }

    void LoadDataSet()
    {
        if (vm is null) return;
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Data set (*.json)|*.json" };
        if (d.ShowDialog() != true) return;
        var p = System.Text.Json.JsonSerializer.Deserialize<ModelParameters>(File.ReadAllText(d.FileName)) ?? throw new InvalidDataException("Empty data set.");
        p.Validate();
        vm.Calibrate(p);
        BuildParameters();
        vm.Log($"Data set loaded to the working page: {d.FileName}");
    }

    /// <summary>TC-BUS-10 through the real Navigator rows: radar message off → timeout reaction; override; persistence.</summary>
    string VerifyBusNavigator()
    {
        var bench = vm!.Bench;
        var bus = bench.Bus;
        if (!vm.IsApplicationCurrent && !vm.BuildAndLoadApplication(vm.Project.Configuration).Success)
            throw new InvalidOperationException("TC-BUS-10: application build failed.");
        var before = Hil.Core.Bus.BusNavigatorState.Capture(bus);
        static string BusConfiguration(HilProject p) => System.Text.Json.JsonSerializer.Serialize(new { p.DbcText, p.BusMappings, p.BusAliveCounters, p.RestbusEnabled });
        bool restbus = bus.Enabled;
        try
        {
            bus.Enabled = true;
            Hil.Core.Bus.BusNavigatorState.Clear(bus);
            string configBefore = BusConfiguration(vm.Project.CaptureLiveState(bench));
            bottom.SelectedItem = navigatorTab;
            navigator.Rebuild();
            string radar = bench.RadarReceiveMessages.FirstOrDefault()
                ?? throw new InvalidOperationException("TC-BUS-10: no mapped radar message.");
            var row = navigator.MessageRows.Single(r => r.Name == radar);
            navigator.Select(radar);
            bench.Run(.5);
            navigator.RefreshLive();
            var latestBefore = navigator.MonitorRows.First().Frame.Time;
            if (navigator.MonitorRows.Any(f => f.Message != radar))
                throw new InvalidOperationException("NAV-MON-001: selected-message filter leaked another frame.");
            row.Transmit = false;
            bench.Run(1);
            navigator.RefreshLive();
            var saved = vm.Project.CaptureLiveState(bench);
            if (row.State != "switched off · timeout" || navigator.MonitorRows.First().Frame.Time != latestBefore || !bus.IsTimedOut(radar, bench.Time) || bench.Model.Current.Mode != Simulation.ModeRadarLost
                || saved.BusNavigator?.DisabledMessages.Contains(radar) != true || BusConfiguration(saved) != configBefore
                || HilProject.FromJson(saved.ToJson()).BusNavigator?.DisabledMessages.Contains(radar) != true)
                throw new InvalidOperationException($"TC-BUS-10: switching off {radar} in the Navigator did not reach the ACC or the experiment.");
            row.Transmit = true;
            bench.Run(1);
            navigator.RefreshLive();
            if (row.State != "ok" || navigator.MonitorRows.First().Frame.Time <= latestBefore || bench.Model.Current.Mode == Simulation.ModeRadarLost)
                throw new InvalidOperationException("TC-BUS-10: radar message did not recover after switching it on.");
            string validity = Hil.Core.Bus.VirtualCanBus.SignalKey(bus.ResolveSignal(bus.Mappings.First(m => m.Variable == Bench.RadarValidityInput).Signal)!);
            navigator.Select(bus.ResolveSignal(validity)!.Message);
            var signal = navigator.SignalRows.Single(r => r.Signal == validity);
            signal.Value = 0;
            signal.Active = true;
            bench.Run(.5);
            navigator.RefreshLive();
            if (bench.Model.Current.Mode != Simulation.ModeRadarLost || signal.Live != "0" || !navigator.Status.Contains("1 override(s)", StringComparison.Ordinal))
                throw new InvalidOperationException("TC-BUS-10: Navigator signal override did not reach the bus and the ACC.");
            signal.Active = false;
            bench.Run(.5);
            if (bus.Overrides.Count != 0 || vm.Project.CaptureLiveState(bench).BusNavigator is not null)
                throw new InvalidOperationException("TC-BUS-10: releasing the override left manipulation behind.");
            // Layout instruments operate on the same manipulation state as the Navigator.
            var switchSpec = new InstrumentSpec("Bus Message Switch", [], "Radar switch", Layout: "Bus controls", BusTarget: radar);
            var overrideSpec = new InstrumentSpec("Bus Signal Override", [], "Radar validity", Layout: "Bus controls", BusTarget: validity);
            var sw = (BusControlInstrument)Instrument.Create(bench, switchSpec, vm, navigator.Rebuild);
            var ov = (BusControlInstrument)Instrument.Create(bench, overrideSpec, vm, navigator.Rebuild);
            sw.SetTransmission(false); bench.Run(1);
            if (bench.Model.Current.Mode != Simulation.ModeRadarLost) throw new InvalidOperationException("BUS-LAYOUT-001: switch did not affect simulation.");
            sw.SetTransmission(true); bench.Run(1);
            ov.SetOverride(0); bench.Run(.5);
            if (bench.Model.Current.Mode != Simulation.ModeRadarLost) throw new InvalidOperationException("BUS-LAYOUT-001: override did not affect simulation.");
            ov.SetOverride(null);
            var layoutFixture = vm.Project.CaptureLiveState(bench);
            layoutFixture.Layout.AddRange([switchSpec, overrideSpec]);
            var restoredLayout = HilProject.FromJson(layoutFixture.ToJson()).Layout.Where(i=>i.Layout=="Bus controls").ToArray();
            if (restoredLayout.Length!=2 || restoredLayout[0].BusTarget!=radar || restoredLayout[1].BusTarget!=validity ||
                !restoredLayout.All(i=>i.Variables.Count==0) || BusConfiguration(layoutFixture)!=configBefore)
                throw new InvalidOperationException("BUS-LAYOUT-001: persisted control targets or bus config incorrect.");
            foreach (var spec in restoredLayout) Instrument.Create(bench, spec, vm).Refresh();
            vm.Log("BUS-LAYOUT-001: switch and override layout controls execute and restore.");
            return $"TC-BUS-10: Bus Navigator switched {radar} off (timeout → {Simulation.ModeRadarLost}) and on again, forced {validity}=0; saved with the experiment, bus configuration unchanged.";
        }
        finally
        {
            Hil.Core.Bus.BusNavigatorState.Clear(bus);
            before?.ApplyTo(bus);
            bus.Enabled = restbus;
            navigator.Rebuild();
        }
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("View not attached.");
        yield return $"{rows.Count} variables in browser, {instruments.Count} instruments on {canvases.Count} layout(s), {parameters.Count} parameters";
        // Second layout with a plotter that has a fixed axis.
        layoutName.Text = "Bus signals";
        NewLayout();
        filter.Text = "";
        variables.SelectedItems.Clear();
        variables.SelectedItems.Add(rows.First(r => r.Path == "ACC/AccelRequest"));
        selector.SelectedItem = "Time Plotter";
        AddInstrumentForSelection();
        Select(instruments[^1]);
        propTitle.Text = "Accel request (fixed axis)"; propYMin.Text = "-7"; propYMax.Text = "3";
        ApplyInstrumentProperties();
        propColor.SelectedItem = "Red"; propPattern.SelectedItem = "Dash";
        ApplyInstrumentProperties();
        var stroke = ((TimePlotter)instruments[^1]).TraceLine(0);
        var roundTrip = HilProject.FromJson(vm.Project.ToJson()).Layout.Last();
        if (stroke.Stroke != Brushes.Crimson || stroke.StrokeDashArray is not { Count: 2 } ||
            roundTrip.TraceStyles?.FirstOrDefault() != new PlotTraceStyle("Red", "Dash"))
            throw new InvalidOperationException("TC-MEAS-03: plot trace style not applied and preserved.");
        yield return "TC-MEAS-03: plot trace color and dash rendered and persisted.";
        plotRaster.SelectedItem = 100;
        plotTriggerOn.IsChecked = true;
        plotTriggerVariable.Text = "ACC/SetSpeed";
        plotTriggerOperator.SelectedItem = ">=";
        plotTriggerLevel.Text = "100";
        plotPreTrigger.Text = "1";
        plotRepeat.IsChecked = true;
        ApplyInstrumentProperties();
        var triggeredPlot = (TimePlotter)instruments[^1];
        var triggerRoundTrip = HilProject.FromJson(vm.Project.ToJson()).Layout.Last();
        if (triggerRoundTrip.PlotRasterMs != 100 || triggerRoundTrip.PlotTrigger is not { Variable: "ACC/SetSpeed", Level: 100, PreTrigger: 1, Repeat: true })
            throw new InvalidOperationException("TC-MEAS-07: display trigger properties were not persisted.");
        vm.Bench.Variables.Write("ACC/SetSpeed", 80);
        triggeredPlot.Clear();
        vm.Bench.Step();
        vm.Bench.Variables.Write("ACC/SetSpeed", 120);
        vm.Bench.Step(); triggeredPlot.OnStep(); triggeredPlot.Refresh();
        if (triggeredPlot.DisplayBuffer.TriggerTime is null)
            throw new InvalidOperationException("TC-MEAS-07: actual Time Plotter did not detect trigger.");
        vm.Bench.Variables.Write("ACC/SetSpeed", 80);
        plotTriggerOn.IsChecked = false; plotRaster.SelectedItem = 20;
        ApplyInstrumentProperties();
        yield return "TC-MEAS-07: independent display trigger and leading raster rendered and persisted.";
        yield return $"layout '{ActiveLayout}' with {instruments.Count(i => i.Spec.Layout == "Bus signals")} instrument; axis {instruments[^1].Spec.YMin}..{instruments[^1].Spec.YMax}";
        variables.SelectedItems.Clear();
        variables.SelectedItems.Add(rows.First(r => r.Path == "Simulation/Time"));
        selector.SelectedItem = "XY Plotter";
        int countBefore = instruments.Count;
        AddInstrumentForSelection();
        if (instruments.Count != countBefore) throw new InvalidOperationException("XY accepted one variable.");
        variables.SelectedItems.Add(rows.First(r => r.Path == "Plant/EgoSpeed"));
        AddInstrumentForSelection();
        var xy = (SamplePlot)instruments[^1];
        variables.SelectedItems.Clear();
        variables.SelectedItems.Add(rows.First(r => r.Path == "Plant/EgoSpeed"));
        selector.SelectedItem = "Index Plotter";
        AddInstrumentForSelection();
        var index = (SamplePlot)instruments[^1];
        variables.SelectedItems.Clear();
        variables.SelectedItems.Add(rows.First(r => r.Path == "ACC/Mode"));
        selector.SelectedItem = "Multistate Display";
        AddInstrumentForSelection();
        var state = (MultistateDisplay)instruments[^1];
        vm.Bench.Run(0.08);
        RefreshAll();
        var persisted = HilProject.FromJson(vm.Project.ToJson()).Layout.TakeLast(3).ToArray();
        if (xy.PointCount < 2 || index.PointCount < 2 || !xy.Axes.Contains("X: Simulation/Time") ||
            !index.Axes.Contains("Sample index") || !state.StateText.Contains(":") ||
            !persisted[0].Variables.SequenceEqual(xy.Spec.Variables) ||
            persisted[1].Type != "Index Plotter" || persisted[2].Type != "Multistate Display")
            throw new InvalidOperationException("TC-MEAS-04: extra instruments did not render or persist.");
        yield return "TC-MEAS-04: XY and Index traces rendered; multistate label and project round trip verified.";
        // #116: feed both real instruments one invalid sample between valid ones.
        var gapBench = new Bench();
        gapBench.ApplyCalculatedVariables([new("Probe", "1 / ([ACC/SetSpeed] - 100)")]);
        var gapXY = new SamplePlot(gapBench, new InstrumentSpec("XY Plotter", ["Simulation/Time", "Calculated/Probe"], "XY quality", 0, 0), true);
        var gapIndex = new SamplePlot(gapBench, new InstrumentSpec("Index Plotter", ["Calculated/Probe"], "Index quality", 0, 0), false);
        foreach (double speed in new[] { 90d, 100d, 110d })
        {
            gapBench.Variables.Write("ACC/SetSpeed", speed); gapBench.Step();
            gapXY.OnStep(); gapIndex.OnStep();
        }
        gapXY.Refresh(); gapIndex.Refresh();
        foreach (var plot in new[] { gapXY, gapIndex })
            if (plot.PointCount != 2 || plot.SegmentCount != 2 || plot.InvalidCount != 1 || !plot.Axes.Contains("1 invalid skipped"))
                throw new InvalidOperationException("PLOT-QUALITY-002: invalid sample erased history or connected across the gap.");
        yield return "PLOT-QUALITY-002: XY and Index retain both valid samples in separate segments; invalid count shown.";
        // TC-VAR-05: calculated variable in the Variable Browser, on a layout, protected while in use.
        vm.ApplyCalculatedVariables([new("RelSpeed", "[Plant/EgoSpeed] - [Environment/LeadSpeed]", "km/h", -216, 216)]);
        filter.Text = "";
        variables.SelectedItems.Clear();
        variables.SelectedItems.Add(rows.First(r => r.Path == "Calculated/RelSpeed"));
        selector.SelectedItem = "Display";
        AddInstrumentForSelection();
        var calculatedDisplay = instruments[^1];
        vm.Bench.Run(0.04);
        calculatedDisplay.Refresh();
        static bool Throws(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
        bool protectedWhileUsed = Throws(() => vm.ApplyCalculatedVariables([]));
        if (!protectedWhileUsed || calculatedDisplay.Spec.Variables[0] != "Calculated/RelSpeed" ||
            !HilProject.FromJson(vm.Project.ToJson()).CalculatedVariables.Any(d => d.Name == "RelSpeed"))
            throw new InvalidOperationException("TC-VAR-05: calculated variable was not usable, protected or persisted.");
        Select(calculatedDisplay);
        RemoveSelected();
        vm.ApplyCalculatedVariables([]);
        // #115: exercise the actual VM guard with active/inactive model ports,
        // observer monitors and CAN mappings, including the validity companion.
        var original = vm.Project.Configuration;
        var taskDefinitions = original.ObserverTasks.ToList();
        var busMappings = vm.Bench.Bus.Mappings.ToList();
        var other = SignalChainProject.Blank("Calculated guard fixture");
        try
        {
            vm.ApplyCalculatedVariables([new("GuardProbe", "[ACC/SetSpeed]")]);
            original.ObserverTasks.Add(new("GuardMonitor", 10, 0, "Calculated/GuardProbe", 1));
            if (!vm.BuildAndLoadApplication(original).Success) throw new InvalidOperationException("CALC-USERS-001: build failed.");
            vm.Bench.Run(.1);
            bool Refused(string user)
            {
                try { vm.ApplyCalculatedVariables([]); return false; }
                catch (InvalidOperationException ex) { return ex.Message.Contains(user, StringComparison.Ordinal); }
            }
            if (!Refused("GuardMonitor")) throw new InvalidOperationException("CALC-USERS-001: monitor deletion allowed.");
            vm.Bench.Run(.1);
            var stats = vm.Bench.ObserverTasks.Snapshot().Single(s => s.Name == "GuardMonitor");
            if (stats.ValidSamples != 20 || stats.InvalidSamples != 0) throw new InvalidOperationException("CALC-USERS-001: monitor evidence lost.");
            original.ObserverTasks.RemoveAll(t => t.Name == "GuardMonitor");
            vm.Project.AddApplication(other);
            other.PutPort(null, new ModelPort { Name="GuardPort", Direction="Out", Variable="CalculatedValidity/GuardProbe" }, vm.Bench.Variables);
            if (!Refused("GuardPort")) throw new InvalidOperationException("CALC-USERS-001: inactive port deletion allowed.");
            other.RemovePort(other.Ports.Single());
            other.ObserverTasks.Add(new("InactiveMonitor", 20, 0, "CalculatedValidity/GuardProbe"));
            if (!Refused("InactiveMonitor")) throw new InvalidOperationException("CALC-USERS-001: inactive monitor deletion allowed.");
            other.ObserverTasks.Clear();
            original.PutPort(null, new ModelPort { Name="ActiveGuardPort", Direction="Out", Variable="Calculated/GuardProbe" }, vm.Bench.Variables);
            if (!Refused("ActiveGuardPort")) throw new InvalidOperationException("CALC-USERS-001: active port deletion allowed.");
            original.RemovePort(original.Ports.Single(p => p.Name=="ActiveGuardPort"));
            int mappingIndex = vm.Bench.Bus.Mappings.FindIndex(m=>m.Direction==Hil.Core.Bus.MappingDirection.ModelToBus);
            if (mappingIndex < 0) throw new InvalidOperationException("CALC-USERS-001: fixture has no transmit mapping.");
            vm.Bench.Bus.Mappings[mappingIndex] = vm.Bench.Bus.Mappings[mappingIndex] with { Variable="CalculatedValidity/GuardProbe" };
            if (!Refused("bus mapping")) throw new InvalidOperationException("CALC-USERS-001: bus mapping deletion allowed.");
        }
        finally
        {
            original.ObserverTasks = taskDefinitions;
            original.Ports.RemoveAll(p=>p.Name=="ActiveGuardPort");
            vm.Project.AdditionalApplications.Remove(other);
            vm.Bench.Bus.Mappings.Clear(); vm.Bench.Bus.Mappings.AddRange(busMappings);
            vm.ApplyCalculatedVariables([]);
            vm.BuildAndLoadApplication(original);
        }
        yield return "CALC-USERS-001: deletion refused for active/inactive application monitors and ports, CAN mapping and validity path; observer samples remain valid.";
        // Exercise the actual desktop view-model edit path against a compiled analog output.
        var reviewBoards = original.InstalledBoards.ToList();
        try
        {
            vm.ApplyCalculatedVariables([new("RackReviewProbe","1","-",0,10)]);
            if (!original.InstalledBoards.Contains("Analog output")) original.InstalledBoards.Add("Analog output");
            original.PutDevice(null,"Review Rack ECU",["Output"]);
            original.PutPort(null,new ModelPort {Name="RackReviewPort",Direction="Out",Variable="Calculated/RackReviewProbe"},vm.Bench.Variables);
            original.Functions.Add(new FunctionBlock {Name="RackReviewOutput",Type="Voltage Out",Direction="Out",Resource="AO 1",DevicePin="Review Rack ECU/Output",ModelPort="RackReviewPort"});
            if (!vm.BuildAndLoadApplication(original).Success) throw new InvalidOperationException("REVIEW-120-UI: fixture build failed.");
            vm.Bench.Step(); double initialRack = vm.Bench.Variables.Read("IO/AO1/Value");
            vm.ApplyCalculatedVariables([new("RackReviewProbe","9","-",0,10)]);
            vm.Bench.Step(); double editedRack = vm.Bench.Variables.Read("IO/AO1/Value");
            vm.ApplyCalculatedVariables([new("RackReviewProbe","9","-",0,20)]);
            vm.Bench.Step(); double rangeRack = vm.Bench.Variables.Read("IO/AO1/Value");
            if (!vm.IsApplicationCurrent || Math.Abs(initialRack-.5)>1e-9 || Math.Abs(editedRack-4.5)>1e-9 || Math.Abs(rangeRack-2.25)>1e-9)
                throw new InvalidOperationException($"REVIEW-120-UI: incorrect compiled rack values {initialRack}/{editedRack}/{rangeRack}.");
        }
        finally
        {
            original.Functions.RemoveAll(x=>x.Name=="RackReviewOutput");
            original.Ports.RemoveAll(x=>x.Name=="RackReviewPort");
            original.Devices.RemoveAll(x=>x.Name=="Review Rack ECU");
            original.InstalledBoards=reviewBoards;
            vm.ApplyCalculatedVariables([]);
            vm.BuildAndLoadApplication(original);
        }
        yield return "REVIEW-120-UI: expression and scaling edits update compiled rack output without a rebuild.";
        if (rows.Any(r => r.Path.StartsWith("Calculated/", StringComparison.Ordinal)))
            throw new InvalidOperationException("TC-VAR-05: removed calculated variable still listed.");
        yield return "TC-VAR-05: calculated variable created, displayed, protected while in use, persisted and removed.";
        // TC-MEAS-08: Table Editor on the default "Calibration tables" layout edits the working page.
        var curveEditor = instruments.OfType<TableEditor>().FirstOrDefault(t => t.Table.Name == "TimeGapFactor")
            ?? throw new InvalidOperationException("TC-MEAS-08: default Calibration tables layout has no time-gap Table Editor.");
        curveEditor.SetPoint(curveEditor.Table.ValuePaths[2][0], 1.5);
        variables.SelectedItems.Clear();
        variables.SelectedItems.Add(rows.First(r => r.Path == "Parameters/AebTtcFactor/V1_2"));
        selector.SelectedItem = "Table Editor";
        AddInstrumentForSelection();
        var mapEditor = instruments[^1] as TableEditor;
        if (vm.Bench.Model.Parameters.TimeGapFactor[2] != 1.5 || mapEditor?.Table.Name != "AebTtcFactor" ||
            HilProject.FromJson(vm.Project.ToJson()).Layout.Last().Type != "Table Editor" ||
            parameters.Any(p => Bench.FindTable(p.Path) is not null))
            throw new InvalidOperationException("TC-MEAS-08: Table Editor did not calibrate, add or persist correctly.");
        Select(mapEditor);
        RemoveSelected();
        yield return "TC-MEAS-08: Table Editor edited the time-gap curve on the working page; MAP editor added and persisted.";
        yield return VerifyBusNavigator();
        // Calibration
        parameters.First(p => p.Path.EndsWith("TimeGap", StringComparison.Ordinal)).Working = 1.8;
        yield return $"calibrated TimeGap → platform value {vm.Bench.Model.Parameters.TimeGap}";
        // Triggered recording: gap enters < 30 m; stop when Simulation/Time < 4 s becomes false.
        vm.Reset.Execute(null);
        triggerOn.IsChecked = true; triggerVariable.Text = "Environment/Gap"; triggerOperator.SelectedItem = "<"; triggerValue.Text = "30";
        triggerMode.SelectedIndex = 0;
        preTrigger.Text = "1"; stopAfter.Text = "0"; raster.SelectedIndex = 0;
        stopTriggerOn.IsChecked = true; stopTriggerVariable.Text = "Simulation/Time";
        stopTriggerOperator.SelectedItem = "<"; stopTriggerValue.Text = "4"; stopTriggerMode.SelectedIndex = 1;
        StartRecording();
        bool armed = vm.Bench.Recorder.IsArmed;
        vm.Bench.Run(6);
        RefreshAll();
        var row = recordings.FirstOrDefault();
        if (!armed || row is null || vm.Bench.Recorder.IsRecording ||
            vm.Bench.Recorder.StopTrigger is not { Mode: RecorderTriggerMode.Falling } ||
            vm.Bench.Recorder.StopTriggerTime is not double stoppedAt || Math.Abs(stoppedAt - 4) > 1e-8)
            throw new InvalidOperationException("Edge-triggered recording did not stop at the configured falling edge.");
        yield return $"triggered recording: armed={armed}, {row.Samples} samples, {row.Range} s";
        string file = Ui.TempFile("selfcheck.mf4");
        Export(file, "mf4", row.Data);
        yield return $"MF4 {new FileInfo(file).Length} bytes";
        ShowRecording();
        lastViewer!.MoveCursor(400, row.Data.Time[0], row.Data.Time[^1]);
        yield return "viewer cursor: " + lastViewer.CursorText[..Math.Min(90, lastViewer.CursorText.Length)];
        lastViewer.Close();
        triggerOn.IsChecked = false; stopAfter.Text = "0";
        stopTriggerOn.IsChecked = false; stopTriggerMode.SelectedIndex = 0;
        stopTriggerOperator.SelectedItem = ">="; stopTriggerValue.Text = "0.4";
        ResetToReference();
        layoutTabs.SelectedIndex = 0;
        bottom.SelectedIndex = 2;
        vm.RefreshAll();
        RefreshAll();
    }

    /// <summary>Exercises capture, project switching and the actual archive filter in Windows smoke tests.</summary>
    public void VerifyRecordingProvenance()
    {
        if (vm is null) throw new InvalidOperationException("Measurement is not attached.");
        var rec = vm.Bench.Recorder;
        if (rec.IsRecording) rec.Stop();
        rec.Trigger = null;
        rec.StopTrigger = null;
        rec.StopAfter = 0;
        rec.Downsample = 1;
        rec.Channels.Clear();
        rec.Channels.Add("Plant/EgoSpeed");
        rec.Start();
        vm.Bench.Run(0.06);
        rec.Stop();
        RefreshAll();
        var captured = CurrentRecordings.FirstOrDefault()
            ?? throw new InvalidOperationException("No completed recording was captured.");
        var sourceProject = vm.ProjectTitle;
        vm.ApplyProject(new HilProject { Name = "Fresh experiment for provenance check" }, null);
        if (measurementData.Items.Count != 0 || SelectedRow is not null)
            throw new InvalidOperationException("A previous recording appeared as current data.");
        try
        {
            showPreviousRecordings.IsChecked = true;
            if (!measurementData.Items.Contains(captured))
                throw new InvalidOperationException($"Archive did not include {captured.Name}; visible={measurementData.Items.Count}, all={recordings.Count}.");
            if (captured.Project != sourceProject)
                throw new InvalidOperationException($"Archive project label {captured.Project} did not match {sourceProject}.");
            if (SelectedRow is not null)
                throw new InvalidOperationException("An archived recording was selected implicitly for export.");
            string archive = vm.ArchivedMeasurementPath(captured.Data)
                ?? throw new InvalidOperationException("Completed capture has no persisted MF4 archive.");
            measurementData.SelectedItem = captured;
            RemoveRecording();
            if (recordings.Contains(captured) || measurementData.Items.Contains(captured) || !File.Exists(archive))
                throw new InvalidOperationException("Removing a session row did not preserve the archived MF4 evidence.");
        }
        finally { showPreviousRecordings.IsChecked = false; }
    }

    sealed class VariableRow(Variable v) : INotifyPropertyChanged
    {
        public string Path => v.Path;
        public string Unit => v.Unit;
        public string Value { get; private set; } = "";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Update()
        {
            double raw = v.ReadForEvidence();
            string text = !double.IsFinite(raw) ? "Invalid" : v.Path == "ACC/Mode" ? VariableRegistry.ModeName(raw) : Ui.Num(raw, "0.###");
            if (text == Value) return;
            Value = text;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
        }
    }

    sealed class RecordingRow(string name, RecordingData data, string scenario, string project, long projectSession)
    {
        public string Name => name;
        public RecordingData Data => data;
        public int Samples => data.SampleCount;
        public int Channels => data.Channels.Count;
        public string Range => data.SampleCount < 1 ? "-" : $"{Ui.Num(data.Time[0], "0.00")} … {Ui.Num(data.Time[^1], "0.00")}";
        public string Scenario => scenario;
        public string Project => project;
        public long ProjectSession => projectSession;
    }

    sealed class ParameterRow(Variable v, double reference, WorkbenchViewModel vm) : INotifyPropertyChanged
    {
        public string Path => v.Path;
        public string Unit => v.Unit;
        public string Description => v.Description;
        public string Reference => Ui.Num(reference);
        public bool IsChanged => Math.Abs(v.Read() - reference) > 1e-12;
        public event PropertyChangedEventHandler? PropertyChanged;
        public double Working
        {
            get => v.Read();
            set
            {
                v.Write(value);   // throws on out-of-range → DataGrid shows a validation error
                vm.Calibrate(vm.Bench.Model.Parameters);
                vm.Log($"Calibrated {v.Path} = {Ui.Num(value)} {v.Unit} (working page).");
                Notify();
            }
        }
        double last = double.NaN;
        // Notify only on real changes so an open cell editor is not overwritten while the platform runs.
        public void Update() { double now = v.Read(); if (now.Equals(last)) return; last = now; Notify(nameof(Working)); }
        void Notify([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new(name));
    }
}
