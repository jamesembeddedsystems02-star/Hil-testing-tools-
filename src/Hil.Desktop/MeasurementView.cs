using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>
/// Measurement workspace modelled on ControlDesk: variable browser (left), instrument layout (centre),
/// calibration working page and recorder (right). Instruments are bound to platform variables by path.
/// </summary>
public sealed class MeasurementView : UserControl, ISelfCheck
{
    WorkbenchViewModel? vm;
    readonly ListView variables = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0) };
    readonly TextBox filter = new() { Margin = new Thickness(4) };
    readonly WrapPanel layout = new() { Margin = new Thickness(4) };
    readonly List<Instrument> instruments = new();
    readonly ComboBox instrumentType = new() { ItemsSource = HilProject.InstrumentTypes, SelectedIndex = 0, Width = 110, Margin = new Thickness(2, 12, 2, 2) };
    readonly ComboBox raster = new() { ItemsSource = new[] { "20 ms", "100 ms", "500 ms" }, SelectedIndex = 0, Width = 80, Margin = new Thickness(2, 12, 2, 2) };
    readonly DataGrid calibration = Ui.Table(readOnly: false);
    readonly TextBlock recorderStatus = Ui.Label("Recorder idle", 12);
    readonly TextBlock selection = Ui.Label("No instrument selected", 11, color: Ui.Muted);
    readonly List<VariableRow> rows = new();
    readonly List<ParameterRow> parameters = new();
    Instrument? selected;

    public MeasurementView()
    {
        var ribbon = Ui.Ribbon(
            Ui.Group("Platform",
                Ui.Command("Start measuring", Glyph.Play, () => vm?.Start.Execute(null)),
                Ui.Command("Stop", Glyph.Stop, () => vm?.Stop.Execute(null)),
                Ui.Command("Reset", Glyph.Reset, () => vm?.Reset.Execute(null))),
            Ui.Group("Recorder",
                Ui.Command("Start recording", Glyph.Record, StartRecording),
                Ui.Command("Stop recording", Glyph.Stop, () => vm?.StopRecording.Execute(null)),
                raster,
                Ui.Command("Export MF4", Glyph.Export, () => ExportDialog("mf4")),
                Ui.Command("Export CSV", Glyph.Export, () => ExportDialog("csv"))),
            Ui.Group("Layout",
                instrumentType,
                Ui.Command("Add instrument", Glyph.Add, AddInstrumentForSelection, "Add an instrument for the variables selected in the variable browser"),
                Ui.Command("Remove", Glyph.Delete, RemoveSelected),
                Ui.Command("Default layout", Glyph.Reset, () => LoadLayout(HilProject.DefaultLayout()))),
            Ui.Group("Calibration",
                Ui.Command("Reference page", Glyph.Reset, ResetToReference, "Discard working page changes"),
                Ui.Command("Save data set", Glyph.Save, SaveDataSet),
                Ui.Command("Load data set", Glyph.Open, LoadDataSet)));

        // Variable browser
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Variable", DisplayMemberBinding = new Binding(nameof(VariableRow.Path)), Width = 170 });
        grid.Columns.Add(new GridViewColumn { Header = "Value", DisplayMemberBinding = new Binding(nameof(VariableRow.Value)), Width = 62 });
        grid.Columns.Add(new GridViewColumn { Header = "Unit", DisplayMemberBinding = new Binding(nameof(VariableRow.Unit)), Width = 44 });
        variables.View = grid;
        variables.ToolTip = "Select variables, choose an instrument type and click Add instrument (or double-click).";
        variables.MouseDoubleClick += (_, _) => Ui.Safe(AddInstrumentForSelection);
        filter.TextChanged += (_, _) => ApplyFilter();
        var browser = new DockPanel();
        var filterRow = new DockPanel();
        filterRow.Children.Add(new TextBlock { Text = Glyph.Filter, FontFamily = Ui.Icons, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        filterRow.Children.Add(filter);
        DockPanel.SetDock(filterRow, Dock.Top);
        browser.Children.Add(filterRow);
        browser.Children.Add(variables);

        // Calibration working page
        calibration.Columns.Add(Ui.TextColumn("Parameter", nameof(ParameterRow.Name), 1.4));
        calibration.Columns.Add(new DataGridTextColumn
        {
            Header = "Working", Width = new DataGridLength(0.8, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(ParameterRow.Working)) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, ValidatesOnExceptions = true }
        });
        calibration.Columns.Add(Ui.TextColumn("Reference", nameof(ParameterRow.Reference), 0.8));
        calibration.Columns.Add(Ui.TextColumn("Unit", nameof(ParameterRow.Unit), 0.6));
        calibration.ItemsSource = parameters;
        var right = new DockPanel();
        var recorderBox = new StackPanel();
        recorderBox.Children.Add(recorderStatus);
        recorderBox.Children.Add(Ui.Label("Recorded variables: the variables of all instruments on the layout (or the default set).", 11, color: Ui.Muted));
        var recorderPane = Ui.Pane("Recorder", recorderBox);
        DockPanel.SetDock(recorderPane, Dock.Bottom);
        right.Children.Add(recorderPane);
        var instrumentPane = Ui.Pane("Instrument", selection);
        DockPanel.SetDock(instrumentPane, Dock.Bottom);
        right.Children.Add(instrumentPane);
        right.Children.Add(Ui.Pane("Calibration — working page", calibration));

        var layoutScroll = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Ui.Brush("#F7F9FB") };
        Content = Ui.Workspace(ribbon, Ui.Columns(Ui.Pane("Variable browser", browser), Ui.Pane("Layout: ACC measurement", layoutScroll), right, 300, 320));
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
    }

    static double ReferenceValue(string name) =>
        (double)(typeof(ModelParameters).GetProperty(name)?.GetValue(ModelParameters.Reference) ?? 0d);

    void RefreshAll()
    {
        if (vm is null || !IsVisible) return;
        foreach (var r in rows) r.Update();
        foreach (var i in instruments) i.Refresh();
        foreach (var p in parameters) p.Update();
        var rec = vm.Bench.Recorder;
        recorderStatus.Text = rec.IsRecording
            ? $"● Recording {rec.Channels.Count} variables · {rec.SampleCount} samples · {rec.Duration:F1} s"
            : rec.Last is { } last ? $"Idle — last recording {last.SampleCount} samples, {last.Channels.Count} variables" : "Idle — no recording yet";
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
        i.Selected += Select;
        var menu = new ContextMenu();
        var remove = new MenuItem { Header = "Remove instrument" };
        remove.Click += (_, _) => { Select(i); RemoveSelected(); };
        menu.Items.Add(remove);
        i.ContextMenu = menu;
        instruments.Add(i);
        layout.Children.Add(i);
        i.Clear();
    }

    void Select(Instrument i)
    {
        if (selected != null) selected.IsSelected = false;
        selected = i; i.IsSelected = true;
        selection.Text = $"{i.Spec.Type}\n{string.Join("\n", i.Spec.Variables)}";
    }

    void AddInstrumentForSelection()
    {
        if (vm is null) return;
        var paths = variables.SelectedItems.OfType<VariableRow>().Select(r => r.Path).ToList();
        if (paths.Count == 0) { vm.Log("Select one or more variables in the variable browser first."); return; }
        string type = (string)instrumentType.SelectedItem;
        if (type == "Time Plotter") Add(new InstrumentSpec(type, paths.Take(4).ToList()));
        else foreach (var p in paths) Add(new InstrumentSpec(type, new[] { p }));
        StoreLayout();
        vm.Log($"{type} added for {string.Join(", ", paths)}.");
    }

    void RemoveSelected()
    {
        if (selected is null) return;
        layout.Children.Remove(selected); instruments.Remove(selected); selected = null;
        selection.Text = "No instrument selected";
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
        if (!vm.IsRunning) vm.Log("Recorder armed — start measuring to capture data.");
    }

    void ExportDialog(string kind)
    {
        if (vm?.Bench.Recorder.Last is null) { vm?.Log("No finished recording to export. Start and stop the recorder first."); return; }
        var d = new Microsoft.Win32.SaveFileDialog
        {
            Filter = kind == "mf4" ? "ASAM MDF 4 (*.mf4)|*.mf4" : "CSV (*.csv)|*.csv",
            FileName = $"recording-{DateTime.Now:yyyyMMdd-HHmmss}.{kind}"
        };
        if (d.ShowDialog() == true) Export(d.FileName, kind);
    }

    void Export(string path, string kind)
    {
        var data = vm!.Bench.Recorder.Last!;
        Ui.EnsureDirectory(path);
        if (kind == "mf4") File.WriteAllBytes(path, data.ToMf4()); else File.WriteAllText(path, data.ToCsv());
        vm.Log($"Recording exported ({data.SampleCount} samples): {path}");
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
        variables.ItemsSource = rows;
        variables.SelectedItems.Add(rows.First(r => r.Path == "Sensor/Radar/ObjDistance"));
        instrumentType.SelectedItem = "Display";
        AddInstrumentForSelection();
        yield return $"instrument added → {instruments.Count} instruments";
        parameters.First(p => p.Name == "TimeGap").Working = 1.8;
        yield return $"calibrated TimeGap → platform value {vm.Bench.Model.Parameters.TimeGap}";
        raster.SelectedIndex = 1;
        StartRecording();
        vm.Bench.Run(2);
        vm.StopRecording.Execute(null);
        string file = Ui.TempFile("selfcheck.mf4");
        Export(file, "mf4");
        long size = new FileInfo(file).Length;
        if (size < 1000) throw new InvalidOperationException("MF4 export too small.");
        yield return $"recorded {vm.Bench.Recorder.Last!.SampleCount} samples, MF4 {size} bytes";
        ResetToReference();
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

    sealed class ParameterRow(Variable v, double reference, WorkbenchViewModel vm) : INotifyPropertyChanged
    {
        public string Name => v.Name;
        public string Unit => v.Unit;
        public string Reference => Ui.Num(reference);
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
