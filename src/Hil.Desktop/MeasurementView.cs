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
/// layout canvas with freely placed instruments (centre), Instrument Selector and Properties (right),
/// calibration working page and Measurement Data Pool (bottom). Instruments are bound to variables by path.
/// </summary>
public sealed class MeasurementView : UserControl, ISelfCheck
{
    const double GridStep = 10;
    WorkbenchViewModel? vm;
    readonly TreeView projectTree = new() { BorderThickness = new Thickness(0) };
    readonly ListView variables = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0) };
    readonly TextBox filter = new() { Margin = new Thickness(4) };
    readonly Canvas layout = new() { Width = 1000, Height = 520 };
    readonly List<Instrument> instruments = new();
    readonly ListBox selector = new() { BorderThickness = new Thickness(0) };
    readonly ComboBox raster = new() { ItemsSource = new[] { "20 ms", "100 ms", "500 ms" }, SelectedIndex = 0, Width = 80, Margin = new Thickness(2, 14, 2, 2), ToolTip = "Recorder raster" };
    readonly DataGrid calibration = Ui.Table(readOnly: false);
    readonly DataGrid measurementData = Ui.Table();
    readonly TextBlock recorderStatus = Ui.Label("Recorder idle", 12);
    readonly TextBlock properties = Ui.Label("Select an instrument on the layout.", 11.5);
    readonly List<VariableRow> rows = new();
    readonly List<ParameterRow> parameters = new();
    readonly List<RecordingRow> recordings = new();
    Instrument? selected;
    RecordingData? lastSeen;
    string lastState = "";
    Point dragStart; double dragLeft, dragTop; bool dragging;

    public MeasurementView()
    {
        var ribbon = Ui.RibbonTabs(() => vm,
            ("Home", new[]
            {
                Ui.Group("Platform",
                    Ui.Command("Go online / start", Glyph.Play, () => vm?.Start.Execute(null)),
                    Ui.Command("Stop", Glyph.Stop, () => vm?.Stop.Execute(null)),
                    Ui.Command("Reset", Glyph.Reset, () => vm?.Reset.Execute(null))),
                Ui.Group("Recorder",
                    Ui.Command("Start recording", Glyph.Record, StartRecording),
                    Ui.Command("Stop recording", Glyph.Stop, () => vm?.StopRecording.Execute(null)),
                    raster),
                Ui.Group("Measurement data",
                    Ui.Command("Export MF4", Glyph.Export, () => ExportDialog("mf4")),
                    Ui.Command("Export CSV", Glyph.Export, () => ExportDialog("csv")))
            }),
            ("Layouting", new[]
            {
                Ui.Group("Instruments",
                    Ui.Command("Add instrument", Glyph.Add, AddInstrumentForSelection, "Add the instrument chosen in the Instrument Selector for the selected variables"),
                    Ui.Command("Delete", Glyph.Delete, RemoveSelected)),
                Ui.Group("Layout",
                    Ui.Command("Arrange", Glyph.Settings, Arrange, "Arrange instruments on the grid"),
                    Ui.Command("Default layout", Glyph.Reset, () => LoadLayout(HilProject.DefaultLayout())))
            }),
            ("Calibration", new[]
            {
                Ui.Group("Data set",
                    Ui.Command("Reference page", Glyph.Reset, ResetToReference, "Discard working page changes"),
                    Ui.Command("Save data set", Glyph.Save, SaveDataSet),
                    Ui.Command("Load data set", Glyph.Open, LoadDataSet))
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

        // Layout canvas with dotted grid; instruments are placed and dragged freely.
        var dots = new DrawingBrush(new GeometryDrawing(Ui.Brush("#C9D2DC"), null, new EllipseGeometry(new Point(0.5, 0.5), 0.7, 0.7)))
        { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, GridStep, GridStep), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, GridStep, GridStep), ViewboxUnits = BrushMappingMode.Absolute };
        dots.Freeze();
        layout.Background = dots;
        layout.MouseMove += DragMove;
        layout.MouseLeftButtonUp += (_, _) => EndDrag();
        var layoutTabs = new TabControl();
        layoutTabs.Items.Add(new TabItem { Header = "Layout: ACC measurement", Content = new ScrollViewer { Content = layout, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White } });

        // Calibration (working page) and Measurement Data Pool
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
        measurementData.Columns.Add(Ui.TextColumn("Recording", nameof(RecordingRow.Name), 1.2));
        measurementData.Columns.Add(Ui.TextColumn("Samples", nameof(RecordingRow.Samples), 0.6));
        measurementData.Columns.Add(Ui.TextColumn("Variables", nameof(RecordingRow.Channels), 0.6));
        measurementData.Columns.Add(Ui.TextColumn("Duration [s]", nameof(RecordingRow.Duration), 0.6));
        measurementData.Columns.Add(Ui.TextColumn("Scenario", nameof(RecordingRow.Scenario), 1.2));
        measurementData.ItemsSource = recordings;
        var dataPanel = new DockPanel();
        DockPanel.SetDock(recorderStatus, Dock.Top);
        dataPanel.Children.Add(recorderStatus);
        dataPanel.Children.Add(measurementData);
        var bottom = new TabControl();
        bottom.Items.Add(new TabItem { Header = "Calibration — working page", Content = calibration });
        bottom.Items.Add(new TabItem { Header = "Measurement Data Pool", Content = dataPanel });

        // Instrument Selector and Properties
        foreach (var t in HilProject.InstrumentTypes) selector.Items.Add(t);
        selector.SelectedIndex = 0;
        selector.MouseDoubleClick += (_, _) => Ui.Safe(AddInstrumentForSelection);
        var right = Ui.Rows(Ui.Pane("Instrument Selector", selector), Ui.Pane("Properties", new ScrollViewer { Content = properties }), 260);

        var centre = Ui.Rows(layoutTabs, Ui.Pane("Variable editor / data", bottom), 210);
        Content = Ui.Workspace(ribbon, Ui.Columns(left, centre, right, 290, 230));
        Loaded += (_, _) => Attach();
    }

    void Attach()
    {
        if (vm != null || DataContext is not WorkbenchViewModel model) { RefreshAll(); return; }
        vm = model;
        foreach (var v in vm.Bench.Variables.All) rows.Add(new VariableRow(v));
        ApplyFilter();
        BuildParameters();
        LoadLayout(vm.Project.Layout);
        vm.Bench.Stepped += () => { foreach (var i in instruments) i.OnStep(); };
        vm.Ticked += RefreshAll;
        vm.PlatformReset += () => { foreach (var i in instruments) i.Clear(); BuildParameters(); };
        vm.ProjectLoaded += () => { LoadLayout(vm.Project.Layout); BuildParameters(); };
        RefreshAll();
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
        foreach (var v in vm.Bench.Variables.All.Where(v => v.Kind == VariableKind.Parameter))
            parameters.Add(new ParameterRow(v, ReferenceValue(v.Name), vm));
        calibration.Items.Refresh();
        BuildTree();
    }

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
        layouts.Items.Add(N($"ACC measurement ({instruments.Count} instruments)", false));
        var dataSets = N("Data Sets");
        int changed = parameters.Count(p => p.IsChanged);
        dataSets.Items.Add(N("Reference page (read-only)", false));
        dataSets.Items.Add(N($"Working page ({changed} changed)", false));
        var data = N("Measurement Data");
        foreach (var r in recordings) data.Items.Add(N($"{r.Name} — {r.Samples} samples", false));
        if (recordings.Count == 0) data.Items.Add(N("(no recordings)", false));
        experiment.Items.Add(platforms); experiment.Items.Add(layouts); experiment.Items.Add(dataSets); experiment.Items.Add(data);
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
            recordings.Insert(0, new RecordingRow($"Recording_{recordings.Count + 1:000}", rec.Last, vm.Bench.Scenario.Name));
            measurementData.Items.Refresh();
            BuildTree();
        }
        string state = $"{vm.IsRunning}|{instruments.Count}|{parameters.Count(p => p.IsChanged)}|{vm.Bench.ApplicationName}";
        if (state != lastState) { lastState = state; BuildTree(); }
        if (!IsVisible) return;
        foreach (var r in rows) r.Update();
        foreach (var i in instruments) i.Refresh();
        foreach (var p in parameters) p.Update();
        recorderStatus.Text = rec.IsRecording
            ? $"● Recording {rec.Channels.Count} variables · {rec.SampleCount} samples · {rec.Duration:F1} s · raster {rec.Downsample * 20} ms"
            : $"Recorder idle · {recordings.Count} recording(s) in the data pool — select one and use Home ▸ Export";
        recorderStatus.Foreground = rec.IsRecording ? Ui.Fail : Ui.Muted;
    }

    void LoadLayout(IEnumerable<InstrumentSpec> specs)
    {
        if (vm is null) return;
        layout.Children.Clear(); instruments.Clear(); selected = null;
        foreach (var s in specs) Ui.Safe(() => Add(s));
        StoreLayout();
    }

    void Add(InstrumentSpec spec)
    {
        var i = Instrument.Create(vm!.Bench, spec);
        if (spec.X < 0 || spec.Y < 0) { var (x, y) = FreeSpot(i.Width, i.Height); i.Spec = spec with { X = x, Y = y }; }
        Canvas.SetLeft(i, i.Spec.X); Canvas.SetTop(i, i.Spec.Y);
        i.Selected += Select;
        i.MouseLeftButtonDown += (_, e) => BeginDrag(i, e);
        var menu = new ContextMenu();
        var remove = new MenuItem { Header = "Delete instrument" };
        remove.Click += (_, _) => { Select(i); RemoveSelected(); };
        menu.Items.Add(remove);
        i.ContextMenu = menu;
        instruments.Add(i);
        layout.Children.Add(i);
        i.Clear();
        GrowCanvas();
    }

    (double X, double Y) FreeSpot(double w, double h)
    {
        for (double y = GridStep; y < 4000; y += GridStep * 2)
            for (double x = GridStep; x + w < Math.Max(layout.Width, 1000); x += GridStep * 2)
            {
                var r = new Rect(x, y, w, h);
                if (instruments.All(i => !r.IntersectsWith(new Rect(i.Spec.X - 4, i.Spec.Y - 4, i.Width + 8, i.Height + 8)))) return (x, y);
            }
        return (GridStep, GridStep);
    }

    void GrowCanvas()
    {
        layout.Width = Math.Max(1000, instruments.Select(i => i.Spec.X + i.Width).DefaultIfEmpty(0).Max() + 40);
        layout.Height = Math.Max(520, instruments.Select(i => i.Spec.Y + i.Height).DefaultIfEmpty(0).Max() + 40);
    }

    void BeginDrag(Instrument i, MouseButtonEventArgs e)
    {
        Select(i);
        dragging = true; dragStart = e.GetPosition(layout); dragLeft = i.Spec.X; dragTop = i.Spec.Y;
        layout.CaptureMouse();
    }

    void DragMove(object sender, MouseEventArgs e)
    {
        if (!dragging || selected is null) return;
        var p = e.GetPosition(layout);
        double x = Math.Max(0, Math.Round((dragLeft + p.X - dragStart.X) / GridStep) * GridStep), y = Math.Max(0, Math.Round((dragTop + p.Y - dragStart.Y) / GridStep) * GridStep);
        Canvas.SetLeft(selected, x); Canvas.SetTop(selected, y);
        selected.Spec = selected.Spec with { X = x, Y = y };
    }

    void EndDrag()
    {
        if (!dragging) return;
        dragging = false; layout.ReleaseMouseCapture();
        GrowCanvas(); StoreLayout(); ShowProperties();
    }

    void Arrange()
    {
        var specs = instruments.Select(i => i.Spec with { X = -1, Y = -1 }).ToList();
        LoadLayout(specs);
        vm?.Log("Layout arranged.");
    }

    void Select(Instrument i)
    {
        if (selected != null) selected.IsSelected = false;
        selected = i; i.IsSelected = true;
        ShowProperties();
    }

    void ShowProperties()
    {
        if (selected is null || vm is null) { properties.Text = "Select an instrument on the layout."; return; }
        var s = selected.Spec;
        var vars = s.Variables.Select(p => vm.Bench.Variables[p]).Select(v => $"• {v.Path} [{v.Unit}] {(v.Writable ? "(writable)" : "(read-only)")}");
        properties.Text = $"Instrument: {s.Type}\nTitle: {(s.Title.Length > 0 ? s.Title : "(automatic)")}\nPosition: {s.X:0}, {s.Y:0}\nSize: {selected.Width:0} × {selected.Height:0}\n\nConnected variables:\n{string.Join("\n", vars)}";
    }

    void AddInstrumentForSelection()
    {
        if (vm is null) return;
        var paths = variables.SelectedItems.OfType<VariableRow>().Select(r => r.Path).ToList();
        if (paths.Count == 0) { vm.Log("Select one or more variables in the Variable Browser first."); return; }
        string type = selector.SelectedItem as string ?? "Display";
        if (type == "Time Plotter") Add(new InstrumentSpec(type, paths.Take(4).ToList()));
        else foreach (var p in paths) Add(new InstrumentSpec(type, new[] { p }));
        StoreLayout();
        vm.Log($"{type} added for {string.Join(", ", paths)}.");
    }

    void RemoveSelected()
    {
        if (selected is null) return;
        layout.Children.Remove(selected); instruments.Remove(selected); selected = null;
        ShowProperties();
        StoreLayout();
    }

    void StoreLayout() { if (vm != null) vm.Project.Layout = instruments.Select(i => i.Spec).ToList(); }

    void StartRecording()
    {
        if (vm is null) return;
        var rec = vm.Bench.Recorder;
        rec.Downsample = raster.SelectedIndex switch { 1 => 5, 2 => 25, _ => 1 };
        var channels = instruments.SelectMany(i => i.Spec.Variables).Distinct().ToList();
        rec.Channels.Clear();
        rec.Channels.AddRange(channels.Count > 0 ? channels : Recorder.DefaultChannels);
        vm.StartRecording.Execute(null);
        if (!vm.IsRunning) vm.Log("Recorder armed — start the platform to capture data.");
    }

    RecordingData? SelectedRecording => (measurementData.SelectedItem as RecordingRow)?.Data ?? vm?.Bench.Recorder.Last;

    void ExportDialog(string kind)
    {
        if (SelectedRecording is null) { vm?.Log("No finished recording to export. Start and stop the recorder first."); return; }
        var d = new Microsoft.Win32.SaveFileDialog
        {
            Filter = kind == "mf4" ? "ASAM MDF 4 (*.mf4)|*.mf4" : "CSV (*.csv)|*.csv",
            FileName = $"recording-{DateTime.Now:yyyyMMdd-HHmmss}.{kind}"
        };
        if (d.ShowDialog() == true) Export(d.FileName, kind, SelectedRecording);
    }

    void Export(string path, string kind, RecordingData data)
    {
        Ui.EnsureDirectory(path);
        if (kind == "mf4") File.WriteAllBytes(path, data.ToMf4()); else File.WriteAllText(path, data.ToCsv());
        vm!.Log($"Recording exported ({data.SampleCount} samples): {path}");
    }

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

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("View not attached.");
        yield return $"{rows.Count} variables in browser, {instruments.Count} instruments, {parameters.Count} parameters";
        variables.SelectedItems.Clear();
        filter.Text = "";
        variables.SelectedItems.Add(rows.First(r => r.Path == "Sensor/Radar/ObjDistance"));
        selector.SelectedItem = "Display";
        AddInstrumentForSelection();
        var added = instruments[^1];
        yield return $"instrument added at ({added.Spec.X}, {added.Spec.Y}) → {instruments.Count} instruments";
        parameters.First(p => p.Path.EndsWith("TimeGap", StringComparison.Ordinal)).Working = 1.8;
        yield return $"calibrated TimeGap → platform value {vm.Bench.Model.Parameters.TimeGap}";
        raster.SelectedIndex = 1;
        StartRecording();
        vm.Bench.Run(2);
        vm.StopRecording.Execute(null);
        RefreshAll();
        string file = Ui.TempFile("selfcheck.mf4");
        Export(file, "mf4", SelectedRecording!);
        long size = new FileInfo(file).Length;
        if (size < 1000) throw new InvalidOperationException("MF4 export too small.");
        yield return $"recorded {recordings[0].Samples} samples into the data pool, MF4 {size} bytes";
        ResetToReference();
        RemoveSelected();
        RefreshAll();
    }

    sealed class VariableRow(Variable v) : INotifyPropertyChanged
    {
        public string Path => v.Path;
        public string Unit => v.Unit;
        public string Value { get; private set; } = "";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Update()
        {
            string text = v.Path == "ACC/Mode" ? VariableRegistry.ModeName(v.Read()) : Ui.Num(v.Read(), "0.###");
            if (text == Value) return;
            Value = text;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
        }
    }

    sealed class RecordingRow(string name, RecordingData data, string scenario)
    {
        public string Name => name;
        public RecordingData Data => data;
        public int Samples => data.SampleCount;
        public int Channels => data.Channels.Count;
        public string Duration => data.SampleCount < 2 ? "0" : Ui.Num(data.Time[^1] - data.Time[0], "0.0");
        public string Scenario => scenario;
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
