using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Hil.Core;
using Hil.Core.Bus;

namespace Hil.Desktop;

/// <summary>
/// Bus Manager workspace: communication matrix (DBC) browser, signal mapping to model variables,
/// restbus simulation switch, live bus monitor (trace), manipulation (signal overrides, message switch-off)
/// and Vector ASC trace export.
/// </summary>
public sealed class BusManagerView : UserControl, ISelfCheck
{
    WorkbenchViewModel? vm;
    readonly TreeView matrix = new() { BorderThickness = new Thickness(0) };
    readonly DataGrid mappings = Ui.Table(readOnly: false);
    readonly ObservableCollection<MappingRow> mappingRows = new();
    readonly ListView monitor = new() { FontFamily = Ui.Mono, FontSize = 11.5, BorderThickness = new Thickness(0) };
    readonly ObservableCollection<TraceRow> traceRows = new();
    readonly DataGrid manipulation = Ui.Table(readOnly: false);
    readonly ObservableCollection<ManipulationRow> manipulationRows = new();
    readonly DataGrid messages = Ui.Table(readOnly: false);
    readonly ObservableCollection<MessageRow> messageRows = new();
    readonly TextBlock properties = Ui.Label("Select a signal in the communication matrix.", 12);
    readonly TextBlock busStatus = Ui.Label("", 11.5, color: Ui.Muted);
    readonly CheckBox restbus = new() { Content = "Restbus simulation", Margin = new Thickness(6, 16, 6, 0), IsChecked = true };
    readonly CheckBox pause = new() { Content = "Pause monitor", Margin = new Thickness(6, 16, 6, 0) };
    readonly DataGridComboBoxColumn variableColumn = new() { Header = "Model variable", Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) };
    readonly DataGridComboBoxColumn signalColumn = new() { Header = "Signal", Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) };
    DbcSignal? selectedSignal;
    long lastFrameCount = -1;

    public BusManagerView()
    {
        var ribbon = Ui.RibbonTabs(() => vm,
            ("Home", new[]
            {
                Ui.Group("Bus simulation", restbus, pause),
                Ui.Group("Bus monitoring",
                    Ui.Command("Clear trace", Glyph.Clear, () => { vm?.Bench.Bus.ClearTrace(); traceRows.Clear(); }),
                    Ui.Command("Export ASC log", Glyph.Export, ExportAscDialog))
            }),
            ("Communication Matrix", new[]
            {
                Ui.Group("Import",
                    Ui.Command("Import DBC", Glyph.Open, ImportDbc),
                    Ui.Command("Sample matrix", Glyph.Reset, () => Load(DbcDatabase.Parse(DbcDatabase.SampleDbc), VirtualCanBus.DefaultMappings())))
            }),
            ("Mapping", new[]
            {
                Ui.Group("Signal mapping",
                    Ui.Command("Add mapping", Glyph.Add, AddMapping),
                    Ui.Command("Delete mapping", Glyph.Delete, RemoveMapping),
                    Ui.Command("Apply mapping", Glyph.Check, ApplyMappings))
            }));
        restbus.Checked += (_, _) => SetRestbus(true);
        restbus.Unchecked += (_, _) => SetRestbus(false);
        matrix.SelectedItemChanged += (_, _) => { if (matrix.SelectedItem is TreeViewItem { Tag: DbcSignal s }) { selectedSignal = s; ShowSignal(); } };

        signalColumn.SelectedItemBinding = new Binding(nameof(MappingRow.Signal));
        variableColumn.SelectedItemBinding = new Binding(nameof(MappingRow.Variable));
        mappings.Columns.Add(signalColumn);
        mappings.Columns.Add(new DataGridComboBoxColumn { Header = "Direction", ItemsSource = Enum.GetValues<MappingDirection>(), SelectedItemBinding = new Binding(nameof(MappingRow.Direction)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        mappings.Columns.Add(variableColumn);
        mappings.Columns.Add(Ui.TextColumn("Timeout substitute", nameof(MappingRow.TimeoutSubstitute), 0.8, false));
        mappings.ItemsSource = mappingRows;

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Time [s]", DisplayMemberBinding = new Binding(nameof(TraceRow.Time)), Width = 70 });
        grid.Columns.Add(new GridViewColumn { Header = "ID", DisplayMemberBinding = new Binding(nameof(TraceRow.Id)), Width = 50 });
        grid.Columns.Add(new GridViewColumn { Header = "Message", DisplayMemberBinding = new Binding(nameof(TraceRow.Name)), Width = 120 });
        grid.Columns.Add(new GridViewColumn { Header = "Dir", DisplayMemberBinding = new Binding(nameof(TraceRow.Dir)), Width = 34 });
        grid.Columns.Add(new GridViewColumn { Header = "Data", DisplayMemberBinding = new Binding(nameof(TraceRow.Data)), Width = 190 });
        grid.Columns.Add(new GridViewColumn { Header = "Decoded signals", DisplayMemberBinding = new Binding(nameof(TraceRow.Decoded)), Width = 520 });
        monitor.View = grid;
        monitor.ItemsSource = traceRows;

        manipulation.Columns.Add(Ui.TextColumn("Signal", nameof(ManipulationRow.Signal), 1.3));
        manipulation.Columns.Add(Ui.TextColumn("Message", nameof(ManipulationRow.Message), 1));
        manipulation.Columns.Add(new DataGridCheckBoxColumn { Header = "Override", Binding = new Binding(nameof(ManipulationRow.Active)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = new DataGridLength(0.5, DataGridLengthUnitType.Star) });
        manipulation.Columns.Add(Ui.TextColumn("Forced value", nameof(ManipulationRow.Value), 0.7, false));
        manipulation.Columns.Add(Ui.TextColumn("Unit", nameof(ManipulationRow.Unit), 0.4));
        manipulation.ItemsSource = manipulationRows;
        messages.Columns.Add(Ui.TextColumn("Message", nameof(MessageRow.Name), 1.2));
        messages.Columns.Add(Ui.TextColumn("ID", nameof(MessageRow.Id), 0.5));
        messages.Columns.Add(Ui.TextColumn("Sender", nameof(MessageRow.Sender), 0.7));
        messages.Columns.Add(Ui.TextColumn("Cycle [ms]", nameof(MessageRow.Cycle), 0.6));
        messages.Columns.Add(new DataGridCheckBoxColumn { Header = "Transmit", Binding = new Binding(nameof(MessageRow.Enabled)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = new DataGridLength(0.5, DataGridLengthUnitType.Star) });
        messages.ItemsSource = messageRows;
        var manipulationPanel = Ui.Rows(Ui.Pane("Signal manipulation (forced values)", manipulation), Ui.Pane("Message transmission (switch off to simulate loss)", messages), 170);

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Bus monitor", Content = monitor });
        tabs.Items.Add(new TabItem { Header = "Signal mapping", Content = mappings });
        tabs.Items.Add(new TabItem { Header = "Manipulation", Content = manipulationPanel });

        var right = new StackPanel();
        right.Children.Add(properties);
        right.Children.Add(busStatus);
        Content = Ui.Workspace(ribbon, Ui.Columns(Ui.Pane("Buses Browser — communication matrix", matrix), Ui.Pane("Bus Configuration · VCAN 1 · 500 kbit/s (virtual)", tabs), Ui.Pane("Properties", new ScrollViewer { Content = right }), 270, 270));
        Loaded += (_, _) => Attach();
    }

    void Attach()
    {
        if (vm == null && DataContext is WorkbenchViewModel model)
        {
            vm = model;
            vm.Ticked += RefreshLive;
            vm.ProjectLoaded += Rebuild;
            vm.PlatformReset += () => traceRows.Clear();
            variableColumn.ItemsSource = vm.Bench.Variables.All.Select(v => v.Path).ToList();
            Rebuild();
        }
        RefreshLive();
    }

    void Load(DbcDatabase db, IEnumerable<SignalMapping> map)
    {
        vm!.Bench.Bus.Load(db, map);
        traceRows.Clear();
        Rebuild();
        foreach (var w in db.Warnings) vm.Log("DBC: " + w);
        vm.Log($"Communication matrix loaded: {db.Messages.Count} messages, {db.AllSignals.Count()} signals.");
    }

    void Rebuild()
    {
        var bus = vm!.Bench.Bus;
        restbus.IsChecked = bus.Enabled;
        matrix.Items.Clear();
        var cluster = new TreeViewItem { Header = "Cluster VCAN 1 (CAN, 500 kbit/s)", IsExpanded = true };
        foreach (var node in bus.Database.Nodes.DefaultIfEmpty("(no nodes)"))
        {
            var ecu = new TreeViewItem { Header = $"ECU {node}{(node == "ACC" ? "  (device under test)" : "  (restbus)")}", IsExpanded = true };
            foreach (var m in bus.Database.Messages.Where(m => m.Sender == node))
            {
                var msg = new TreeViewItem { Header = $"0x{m.CanId:X3} {m.Name}  [{m.Dlc} B, {(m.CycleTimeMs > 0 ? m.CycleTimeMs + " ms" : "event")}]", IsExpanded = false, Tag = m };
                foreach (var s in m.Signals) msg.Items.Add(new TreeViewItem { Header = $"{s.Name}  {s.StartBit}|{s.Length}@{(s.Order == ByteOrder.Intel ? "1" : "0")}{(s.Signed ? "-" : "+")}  {s.Unit}", Tag = s });
                ecu.Items.Add(msg);
            }
            cluster.Items.Add(ecu);
        }
        matrix.Items.Add(cluster);
        signalColumn.ItemsSource = bus.Database.AllSignals.Select(s => s.Name).ToList();
        mappingRows.Clear();
        foreach (var m in bus.Mappings) mappingRows.Add(new MappingRow { Signal = m.Signal, Direction = m.Direction, Variable = m.Variable, TimeoutSubstitute = m.TimeoutSubstitute });
        manipulationRows.Clear();
        foreach (var s in bus.Database.AllSignals) manipulationRows.Add(new ManipulationRow(s, bus));
        messageRows.Clear();
        foreach (var m in bus.Database.Messages) messageRows.Add(new MessageRow(m, bus));
        foreach (var problem in bus.ValidateMappings(vm.Bench.Variables)) vm.Log("Bus mapping: " + problem);
    }

    void RefreshLive()
    {
        if (vm is null) return;
        var bus = vm.Bench.Bus;
        busStatus.Text = $"Restbus {(bus.Enabled ? "running" : "off")} · {bus.FrameCount} frames since reset" +
            (bus.IsTimedOut("RDR_Object", vm.Bench.Time) ? "\n⚠ RDR_Object receive timeout — ACC substitutes invalid radar" : "");
        if (!IsVisible) return;
        if (pause.IsChecked != true && bus.FrameCount != lastFrameCount)
        {
            lastFrameCount = bus.FrameCount;
            traceRows.Clear();
            foreach (var f in bus.Trace.Reverse().Take(200)) traceRows.Add(new TraceRow(f));
        }
        ShowSignal();
    }

    void ShowSignal()
    {
        if (selectedSignal is not { } s || vm is null) return;
        var bus = vm.Bench.Bus;
        var last = bus.Trace.LastOrDefault(f => f.Name == s.Message);
        string live = last is null ? "no frame yet" : Ui.Num(CanCodec.Decode(last.Data, s)) + " " + s.Unit;
        var maps = bus.Mappings.Where(m => m.Signal == s.Name).Select(m => $"{(m.Direction == MappingDirection.ModelToBus ? "from" : "to")} {m.Variable}");
        properties.Text = $"{s.Name}\nMessage: {s.Message}\nLayout: start bit {s.StartBit}, length {s.Length}, {s.Order}, {(s.Signed ? "signed" : "unsigned")}\n" +
            $"Scaling: phys = raw × {Ui.Num(s.Factor, "G6")} + {Ui.Num(s.Offset, "G6")}\nRange: {Ui.Num(s.Min, "G6")} … {Ui.Num(s.Max, "G6")} {s.Unit}\n" +
            $"Receivers: {string.Join(", ", s.Receivers)}\nMapping: {string.Join("; ", maps.DefaultIfEmpty("none"))}\n" +
            $"Forced: {(bus.Overrides.TryGetValue(s.Name, out var f) ? Ui.Num(f) : "no")}\nLast value on bus: {live}";
    }

    void SetRestbus(bool on)
    {
        if (vm is null || vm.Bench.Bus.Enabled == on) return;
        vm.Bench.Bus.Enabled = on;
        vm.Log(on ? "Restbus simulation switched on." : "Restbus simulation switched off — the ACC uses the radar status directly.");
    }

    void AddMapping()
    {
        mappingRows.Add(new MappingRow { Signal = vm!.Bench.Bus.Database.AllSignals.First().Name, Direction = MappingDirection.ModelToBus, Variable = "Plant/EgoSpeed" });
        mappings.SelectedIndex = mappingRows.Count - 1;
    }

    void RemoveMapping()
    {
        if (mappings.SelectedItem is MappingRow r) mappingRows.Remove(r);
    }

    void ApplyMappings()
    {
        mappings.CommitEdit(DataGridEditingUnit.Row, true);
        var bus = vm!.Bench.Bus;
        var list = mappingRows.Select(r => new SignalMapping(r.Signal, r.Variable, r.Direction, r.TimeoutSubstitute)).ToList();
        var probe = new VirtualCanBus(bus.Database, list);
        var problems = probe.ValidateMappings(vm.Bench.Variables).ToList();
        if (problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));
        bus.Mappings.Clear(); bus.Mappings.AddRange(list);
        vm.Project.BusMappings = list;
        vm.Log($"Signal mapping applied: {list.Count} mappings.");
    }

    void ImportDbc()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "CAN database (*.dbc)|*.dbc" };
        if (d.ShowDialog() != true) return;
        var db = DbcDatabase.Parse(File.ReadAllText(d.FileName));
        var keep = vm!.Bench.Bus.Mappings.Where(m => db.FindSignal(m.Signal) != null).ToList();
        Load(db, keep);
        vm.Project.DbcText = db.SourceText;
        vm.Log($"DBC imported: {d.FileName} ({keep.Count} existing mappings kept).");
    }

    void ExportAscDialog()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Vector ASC log (*.asc)|*.asc", FileName = $"trace-{DateTime.Now:yyyyMMdd-HHmmss}.asc" };
        if (d.ShowDialog() == true) ExportAsc(d.FileName);
    }

    void ExportAsc(string path)
    {
        Ui.EnsureDirectory(path);
        File.WriteAllText(path, vm!.Bench.Bus.ExportAsc(DateTime.Now));
        vm.Log($"Trace exported ({vm.Bench.Bus.Trace.Count} frames): {path}");
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("View not attached.");
        var bench = vm.Bench;
        bench.Reset();
        bench.Run(1);
        RefreshLive();
        yield return $"{bench.Bus.Database.Messages.Count} messages, {mappingRows.Count} mappings, monitor rows {traceRows.Count}";
        var valid = manipulationRows.First(r => r.Signal == "RDR_ObjValid");
        valid.Value = 0; valid.Active = true;
        bench.Run(0.2);
        string forced = bench.Model.Current.Mode;
        valid.Active = false;
        bench.Run(0.2);
        yield return $"forcing RDR_ObjValid=0 → {forced}; released → {bench.Model.Current.Mode}";
        if (forced != Simulation.ModeRadarLost) throw new InvalidOperationException("Manipulation did not reach the ACC.");
        var radar = messageRows.First(m => m.Name == "RDR_Object");
        radar.Enabled = false; bench.Run(0.2);
        bool timeout = bench.Bus.IsTimedOut("RDR_Object", bench.Time);
        radar.Enabled = true; bench.Run(0.2);
        yield return $"RDR_Object switched off → timeout={timeout}; ACC input after recovery={bench.Variables.Read("ACC/RadarValidIn")}";
        if (!timeout) throw new InvalidOperationException("Receive timeout not detected.");
        ApplyMappings();
        string file = Ui.TempFile("selfcheck.asc");
        ExportAsc(file);
        yield return $"ASC export {new FileInfo(file).Length} bytes";
        matrix.Items.OfType<TreeViewItem>().First().IsExpanded = true;
        bench.Reset();
        bench.Run(1);          // leave a populated monitor on screen
        lastFrameCount = -1;
        vm.RefreshAll();
        RefreshLive();
    }

    sealed class MappingRow
    {
        public string Signal { get; set; } = "";
        public MappingDirection Direction { get; set; }
        public string Variable { get; set; } = "";
        public double TimeoutSubstitute { get; set; }
    }

    sealed class TraceRow(CanFrame f)
    {
        public string Time { get; } = Ui.Num(f.Time, "0.000");
        public string Id { get; } = "0x" + f.Id.ToString("X3");
        public string Name { get; } = f.Name;
        public string Dir { get; } = f.Direction;
        public string Data { get; } = string.Join(" ", f.Data.Select(b => b.ToString("X2")));
        public string Decoded { get; } = f.Decoded;
    }

    sealed class ManipulationRow(DbcSignal s, VirtualCanBus bus)
    {
        double value = s.Min;
        public string Signal => s.Name;
        public string Message => s.Message;
        public string Unit => s.Unit;
        public bool Active
        {
            get => bus.Overrides.ContainsKey(s.Name);
            set { if (value) bus.Overrides[s.Name] = this.value; else bus.Overrides.Remove(s.Name); }
        }
        public double Value
        {
            get => value;
            set { this.value = value; if (Active) bus.Overrides[s.Name] = value; }
        }
    }

    sealed class MessageRow(DbcMessage m, VirtualCanBus bus)
    {
        public string Name => m.Name;
        public string Id => "0x" + m.CanId.ToString("X3");
        public string Sender => m.Sender;
        public int Cycle => m.CycleTimeMs;
        public bool Enabled
        {
            get => !bus.DisabledMessages.Contains(m.Name);
            set { if (value) bus.DisabledMessages.Remove(m.Name); else bus.DisabledMessages.Add(m.Name); }
        }
    }
}
