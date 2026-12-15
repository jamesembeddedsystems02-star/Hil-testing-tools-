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
    readonly TextBlock mappingRepair = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6), Foreground = Ui.Fail };
    readonly TabControl workspaceTabs = new();
    readonly CheckBox restbus = new() { Content = "Restbus simulation", Margin = new Thickness(6, 16, 6, 0), IsChecked = true };
    readonly CheckBox pause = new() { Content = "Pause monitor", Margin = new Thickness(6, 16, 6, 0) };
    readonly DataGridComboBoxColumn variableColumn = new() { Header = "Model variable", Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) };
    readonly DataGridComboBoxColumn signalColumn = new() { Header = "Signal", Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) };
    readonly TextBox linPreview = new() { IsReadOnly = true, FontFamily = Ui.Mono,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        Text = "Import an LDF or open the LIN example. Preview only; no virtual or physical frames are sent." };
    readonly TabItem linTab = new() { Header = "LIN preview" };
    readonly TabItem counterTab = new() { Header = "Alive counters" };
    readonly ComboBox counterSignal = new() { MinWidth = 220, Margin = new Thickness(6) };
    readonly TextBox counterWidth = new() { Width = 64, Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock counterSummary = new() { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
    DbcSignal? selectedSignal;
    long lastTraceVersion = -1;

    public BusManagerView()
    {
        var ribbon = Ui.RibbonTabs(() => vm,
            ("Home", new[]
            {
                Ui.Group("Bus simulation", restbus, pause),
                Ui.Group("Bus monitoring",
                    Ui.Command("Clear trace", Glyph.Clear, () => { vm?.Bench.Bus.ClearTrace(); traceRows.Clear(); }),
                    Ui.Command("Send selected once", Glyph.Play, SendSelectedOnce, "Queue one frame from the selected message on the next virtual step"),
                    Ui.Command("Export ASC log", Glyph.Export, ExportAscDialog),
                    Ui.Command("Save virtual capture", Glyph.Export, SaveVirtualCapture),
                    Ui.Command("Arm virtual replay", Glyph.Open, ArmVirtualReplay),
                    Ui.Command("Stop virtual replay", Glyph.Reset, () => { vm?.Bench.Bus.StopReplay(); RefreshLive(); }))
            }),
            ("Communication Matrix", new[]
            {
                Ui.Group("Import",
                    Ui.Command("Import DBC", Glyph.Open, ImportDbc),
                    Ui.Command("Import LIN LDF", Glyph.Open, ImportLdf),
                    Ui.Command("Sample LIN", Glyph.Reset, () => ShowLdf(LdfPreview.Example, "Synthetic lamp example")),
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
        mappings.Columns.Add(Ui.TextColumn("Legacy signal / permitted choices", nameof(MappingRow.RepairDetail), 1.8));
        mappings.Columns.Add(new DataGridComboBoxColumn { Header = "Direction", ItemsSource = Enum.GetValues<MappingDirection>(), SelectedItemBinding = new Binding(nameof(MappingRow.Direction)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        mappings.Columns.Add(variableColumn);
        mappings.Columns.Add(Ui.TextColumn("Timeout substitute", nameof(MappingRow.TimeoutSubstitute), 0.8, false));
        mappings.CanUserDeleteRows = false;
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
        messages.Columns.Add(Ui.TextColumn("Schedule", nameof(MessageRow.Schedule), 1));
        messages.Columns.Add(new DataGridCheckBoxColumn { Header = "Transmit", Binding = new Binding(nameof(MessageRow.Enabled)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = new DataGridLength(0.5, DataGridLengthUnitType.Star) });
        messages.ItemsSource = messageRows;
        var manipulationPanel = Ui.Rows(Ui.Pane("Signal manipulation (forced values)", manipulation), Ui.Pane("Message transmission (switch off to simulate loss)", messages), 170);

        workspaceTabs.Items.Add(new TabItem { Header = "Bus monitor", Content = monitor });
        var mappingPanel = new DockPanel();
        DockPanel.SetDock(mappingRepair, Dock.Top);
        mappingPanel.Children.Add(mappingRepair);
        mappingPanel.Children.Add(mappings);
        workspaceTabs.Items.Add(new TabItem { Header = "Signal mapping", Content = mappingPanel });
        workspaceTabs.Items.Add(new TabItem { Header = "Manipulation", Content = manipulationPanel });

        linTab.Content = linPreview;
        workspaceTabs.Items.Add(linTab);
        var counters = new StackPanel { Margin = new Thickness(8) };
        counters.Children.Add(Ui.Label("Virtual transmit alive counters (no CRC, E2E or security)", 14));
        counters.Children.Add(Ui.Label("Select Message/Signal and confirm its exact DBC width (1–16 bits).", 12));
        counters.Children.Add(counterSignal);
        counters.Children.Add(counterWidth);
        counters.Children.Add(Ui.Command("Apply counter", Glyph.Check, () => ApplyCounterSelection(false)));
        counters.Children.Add(Ui.Command("Remove selected message counter", Glyph.Delete, () => ApplyCounterSelection(true)));
        counters.Children.Add(counterSummary);
        counterSignal.SelectionChanged += (_, _) =>
            counterWidth.Text = vm?.Bench.Bus.ResolveSignal(counterSignal.SelectedItem as string)?.Length.ToString() ?? "";
        counterTab.Content = new ScrollViewer { Content = counters };
        workspaceTabs.Items.Add(counterTab);

        var right = new StackPanel();
        right.Children.Add(properties);
        right.Children.Add(busStatus);
        Content = Ui.Workspace(ribbon, Ui.Columns(Ui.Pane("Buses Browser — communication matrix", matrix), Ui.Pane("Bus Configuration · VCAN 1 · 500 kbit/s (virtual)", workspaceTabs), Ui.Pane("Properties", new ScrollViewer { Content = right }), 270, 270));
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

    void Load(DbcDatabase db, IEnumerable<SignalMapping> map, IEnumerable<PendingBusMapping>? pending = null)
    {
        if (vm!.Bench.Bus.RepairMessage is { } repair) throw new InvalidOperationException(repair);
        vm.Bench.Bus.Load(db, map, pending);
        traceRows.Clear();
        Rebuild();
        foreach (var w in db.Warnings) vm.Log("DBC: " + w);
        vm.Log($"Communication matrix loaded: {db.Messages.Count} messages, {db.AllSignals.Count()} signals.");
    }

    void Rebuild()
    {
        var bus = vm!.Bench.Bus;
        restbus.IsChecked = bus.Enabled;
        selectedSignal = null;
        properties.Text = "";
        matrix.Items.Clear();
        var cluster = new TreeViewItem { Header = "Cluster VCAN 1 (CAN, 500 kbit/s)", IsExpanded = true };
        foreach (var node in bus.Database.Nodes.DefaultIfEmpty("(no nodes)"))
        {
            var ecu = new TreeViewItem { Header = $"ECU {node}{(node == "ACC" ? "  (device under test)" : "  (restbus)")}", IsExpanded = true };
            foreach (var m in bus.Database.Messages.Where(m => m.Sender == node))
            {
                var msg = new TreeViewItem { Header = $"0x{m.CanId:X3} {m.Name}  [{m.Dlc} B, {m.ScheduleDescription}]", IsExpanded = false, Tag = m };
                foreach (var s in m.Signals) msg.Items.Add(new TreeViewItem { Header = $"{s.Name}  {s.StartBit}|{s.Length}@{(s.Order == ByteOrder.Intel ? "1" : "0")}{(s.Signed ? "-" : "+")}  {s.Unit}{MultiplexLabel(s)}", Tag = s });
                ecu.Items.Add(msg);
            }
            cluster.Items.Add(ecu);
        }
        matrix.Items.Add(cluster);
        signalColumn.ItemsSource = bus.Database.AllSignals.Select(VirtualCanBus.SignalKey).ToList();
        mappingRows.Clear();
        var pendingByIndex = bus.PendingMappings.ToDictionary(p => p.Index);
        var configured = bus.ConfiguredMappings();
        for (int index = 0; index < configured.Count; index++)
        {
            var mapping = configured[index];
            var pending = pendingByIndex.GetValueOrDefault(index);
            mappingRows.Add(new MappingRow
            {
                Signal = bus.ResolveSignal(mapping.Signal) is { } signal ? VirtualCanBus.SignalKey(signal) : "",
                Direction = mapping.Direction, Variable = mapping.Variable, TimeoutSubstitute = mapping.TimeoutSubstitute,
                Pending = pending
            });
        }
        mappingRepair.Text = bus.RepairMessage is null ? "" :
            "Repair mode: select a qualified signal for ambiguous rows. Explicitly remove quarantined rows, then Apply mapping. Run and automation are blocked until repaired.";
        mappingRepair.Visibility = bus.RepairMessage is null ? Visibility.Collapsed : Visibility.Visible;
        if (bus.RepairMessage is not null) workspaceTabs.SelectedIndex = 1;
        manipulationRows.Clear();
        foreach (var s in bus.Database.AllSignals) manipulationRows.Add(new ManipulationRow(s, bus));
        messageRows.Clear();
        foreach (var m in bus.Database.Messages) messageRows.Add(new MessageRow(m, bus));
        counterSignal.ItemsSource = bus.Database.Messages.SelectMany(m => m.Signals
            .Where(s => VirtualCanBus.IsAliveCounterCandidate(m, s))).Select(VirtualCanBus.SignalKey).ToList();
        ShowCounters();
        foreach (var problem in bus.ValidateMappings(vm.Bench.Variables)) vm.Log("Bus mapping: " + problem);
    }

    void ShowCounters()
    {
        var configured = vm!.Bench.Bus.ConfiguredAliveCounters();
        counterSummary.Text = configured is null ? "No configured counters. The built-in training DBC keeps its legacy default."
            : configured.Count == 0 ? "No configured counters."
            : string.Join(Environment.NewLine, configured.Select(c => $"{c.Signal}: {c.Width} bits, generated per emitted frame"));
    }

    void ApplyCounterSelection(bool remove)
    {
        if (vm is null || vm.Bench.Bus.ResolveSignal(counterSignal.SelectedItem as string) is not { } signal)
            throw new InvalidOperationException("Select a qualified DBC counter signal.");
        var bus = vm.Bench.Bus;
        var configured = bus.ConfiguredAliveCounters() ?? [];
        configured.RemoveAll(c => bus.ResolveSignal(c.Signal)?.Message == signal.Message);
        if (!remove)
        {
            if (!int.TryParse(counterWidth.Text, out var width)) throw new InvalidOperationException("Enter the exact DBC bit width.");
            configured.Add(new(VirtualCanBus.SignalKey(signal), width));
        }
        bus.ConfigureAliveCounters(configured);
        ShowCounters();
    }

    void RefreshLive()
    {
        if (vm is null) return;
        var bus = vm.Bench.Bus;
        var radarMessages = vm.Bench.RadarReceiveMessages;
        var timedOut = bus.Enabled ? radarMessages.Where(name => bus.IsTimedOut(name, vm.Bench.Time)).ToArray() : Array.Empty<string>();
        bool radarFaultActive = vm.Bench.Scenario.FaultActive(ScenarioDefinition.RadarMessageLoss, vm.Bench.Time);
        busStatus.Text = $"Restbus {(bus.Enabled ? "running" : "off")} · {bus.FrameCount} frames since reset";
        if (bus.ReplayArmed) busStatus.Text += bus.ReplayComplete ? "\nVirtual replay complete; stop replay to resume restbus." : "\nVirtual replay armed (software only).";
        if (timedOut.Length > 0) busStatus.Text += "\n⚠ Receive timeout: " + string.Join(", ", timedOut);
        if (radarFaultActive && (!bus.Enabled || radarMessages.Count == 0))
            busStatus.Text += "\n⚠ Radar CAN loss requires an enabled restbus and a mapped ACC radar-validity input.";
        if (bus.MappingFault is { } fault) busStatus.Text += "\n⚠ " + fault;
        if (!IsVisible) return;
        if (pause.IsChecked != true && bus.TraceVersion != lastTraceVersion)
        {
            lastTraceVersion = bus.TraceVersion;
            var frames = bus.LatestFrames(200).ToList();
            var previousNewest = traceRows.FirstOrDefault()?.Frame;
            int sharedAt = frames.FindIndex(frame => ReferenceEquals(frame, previousNewest));
            if (sharedAt < 0)
            {
                traceRows.Clear();
                foreach (var frame in frames) traceRows.Add(new TraceRow(frame));
            }
            else
            {
                for (int i = sharedAt - 1; i >= 0; i--) traceRows.Insert(0, new TraceRow(frames[i]));
                while (traceRows.Count > frames.Count) traceRows.RemoveAt(traceRows.Count - 1);
            }
        }
        ShowSignal();
    }

    static string MultiplexLabel(DbcSignal s) => s.IsMultiplexer ? "  [M selector]"
        : s.MultiplexValue is ulong branch ? $"  [m{branch}]" : "";

    void ShowSignal()
    {
        if (selectedSignal is not { } s || vm is null) return;
        var bus = vm.Bench.Bus;
        var last = bus.LatestFrame(s.Message);
        string live = last is null ? "no frame yet"
            : !s.IsActiveFor(bus.Database.FindMessage(s.Message)?.ReadMultiplexValue(last.Data))
                ? "inactive in the last frame"
                : Ui.Num(CanCodec.Decode(last.Data, s)) + " " + s.Unit;
        var maps = bus.Mappings.Where(m => bus.ResolveSignal(m.Signal) == s).Select(m => $"{(m.Direction == MappingDirection.ModelToBus ? "from" : "to")} {m.Variable}");
        properties.Text = $"{s.Name}\nMessage: {s.Message}\nLayout: start bit {s.StartBit}, length {s.Length}, {s.Order}, {(s.Signed ? "signed" : "unsigned")}\n" +
            $"Scaling: phys = raw × {Ui.Num(s.Factor, "G6")} + {Ui.Num(s.Offset, "G6")}\nRange: {Ui.Num(s.Min, "G6")} … {Ui.Num(s.Max, "G6")} {s.Unit}\n" +
            $"Initial value (unmapped): {(s.StartPhysical is double initial ? Ui.Num(initial, "G6") + " " + s.Unit + $" (raw 0x{s.StartRawBits:X})" : "legacy physical zero")}\n" +
            $"Receivers: {string.Join(", ", s.Receivers)}\nMapping: {string.Join("; ", maps.DefaultIfEmpty("none"))}\n" +
            $"Forced: {(bus.TryGetOverride(s, out var f) ? Ui.Num(f) : "no")}\nLast value on bus: {live}";
    }

    void SendSelectedOnce()
    {
        if (vm is null) return;
        vm.RequireNoLiveAutomation();
        var bus = vm.Bench.Bus;
        if (!vm.IsApplicationCurrent) throw new InvalidOperationException("Build and load the current application first.");
        var name = matrix.SelectedItem is TreeViewItem item ? item.Tag switch { DbcMessage m => m.Name, DbcSignal s => s.Message, _ => null } : null;
        name ??= (messages.SelectedItem as MessageRow)?.Name;
        if (name is null) throw new ArgumentException("Select a message or signal in the matrix.");
        bus.QueueSendOnce(name);
        vm.Log($"Queued one virtual frame for {name}; transmission occurs at the next running step.");
        RefreshLive();
    }

    void SetRestbus(bool on)
    {
        if (vm is null || vm.Bench.Bus.Enabled == on) return;
        vm.Bench.Bus.Enabled = on;
        vm.Log(on ? "Restbus simulation switched on." : "Restbus simulation switched off — the ACC uses the radar status directly.");
    }

    void AddMapping()
    {
        var signal = vm!.Bench.Bus.Database.AllSignals.FirstOrDefault() ??
            throw new InvalidOperationException("Import a DBC containing signals before creating a mapping.");
        mappingRows.Add(new MappingRow { Signal = VirtualCanBus.SignalKey(signal), Direction = MappingDirection.ModelToBus, Variable = "Plant/EgoSpeed" });
        mappings.SelectedIndex = mappingRows.Count - 1;
    }

    void RemoveMapping()
    {
        if (mappings.SelectedItem is not MappingRow row) return;
        if (row.Pending is { Quarantined: false })
            throw new InvalidOperationException("Resolve this legacy row rather than discarding it. Choose a candidate in the Signal column.");
        mappingRows.Remove(row);
    }

    void ApplyMappings()
    {
        mappings.CommitEdit(DataGridEditingUnit.Row, true);
        var bus = vm!.Bench.Bus;
        var list = mappingRows.Select(r => new SignalMapping(r.Signal, r.Variable, r.Direction, r.TimeoutSubstitute)).ToList();
        foreach (var row in mappingRows.Where(r => r.Pending is not null))
        {
            var pending = row.Pending!;
            if (pending.Quarantined)
                throw new InvalidOperationException($"Remove the quarantined '{pending.Mapping.Signal}' mapping before applying.");
            if (!pending.Candidates.Contains(row.Signal, StringComparer.Ordinal) || row.Direction != pending.Mapping.Direction ||
                row.Variable != pending.Mapping.Variable || !row.TimeoutSubstitute.Equals(pending.Mapping.TimeoutSubstitute))
                throw new InvalidOperationException($"For legacy '{pending.Mapping.Signal}', change only Signal to one of: {string.Join(", ", pending.Candidates)}.");
        }
        bool repairing = bus.RepairMessage is not null;
        var removed = bus.PendingMappings.Where(p => p.Quarantined).Select(p => p.Index).ToHashSet();
        bus.ApplyRepairedMappings(list, vm.Bench.Variables, removed);
        vm.Project.BusMappings = list;
        if (repairing) { Rebuild(); vm.Log("Bus mapping repair complete; save the project to keep the replacements."); }
        vm.Log($"Signal mapping applied: {list.Count} mappings.");
    }

    void ImportLdf()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "LIN description (*.ldf)|*.ldf" };
        if (d.ShowDialog() != true) return;
        try
        {
            using var reader = File.OpenText(d.FileName);
            var buffer = new char[1_000_001];
            ShowLdf(new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length)), Path.GetFileName(d.FileName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(e.Message, "LIN preview import failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void ShowLdf(string source, string name)
    {
        var ldf = LdfPreview.Parse(source);
        var output = new System.Text.StringBuilder();
        void Line(FormattableString row) => output.AppendLine(FormattableString.Invariant(row));
        Line($"LIN preview: {name} (read-only; no frames sent)");
        Line($"Speed: {ldf.SpeedKbps} kbps | Master: {ldf.Master} | Slaves: {string.Join(", ", ldf.Slaves)}");
        output.AppendLine();
        var definitions = ldf.Signals.ToDictionary(s => s.Name);
        foreach (var frame in ldf.Frames)
        {
            Line($"0x{frame.Id:X2}  {frame.Name}  [{frame.Bytes} byte(s)]   Publisher: {frame.Publisher}");
            foreach (var location in frame.Signals)
            {
                var signal = definitions[location.Signal];
                Line($"    {signal.Name}: bit {location.Offset}, width {signal.Width}, init {signal.Initial}, subscribers: {string.Join(", ", signal.Subscribers)}");
            }
        }
        output.AppendLine();
        foreach (var schedule in ldf.Schedules)
        {
            var elapsed = 0m;
            Line($"Schedule: {schedule.Name}");
            foreach (var slot in schedule.Slots)
            {
                Line($"    +{elapsed} ms  {slot.Frame}  (slot {slot.DelayMs} ms)");
                elapsed += slot.DelayMs;
            }
            Line($"    Cycle: {elapsed} ms (nominal)");
        }
        linPreview.Text = output.ToString();
        workspaceTabs.SelectedItem = linTab;
    }

    void ImportDbc()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "CAN database (*.dbc)|*.dbc" };
        if (d.ShowDialog() != true) return;
        var db = DbcDatabase.Parse(File.ReadAllText(d.FileName));
        var bus = vm!.Bench.Bus;
        var keep = new List<SignalMapping>();
        var pending = new List<PendingBusMapping>();
        foreach (var mapping in bus.Mappings)
        {
            if (bus.ResolveSignal(mapping.Signal) is not { } signal) continue;
            string key = VirtualCanBus.SignalKey(signal);
            if (db.IsQuarantinedSignal(key))
                pending.Add(new PendingBusMapping(keep.Count + pending.Count, mapping with { Signal = key }, [], Quarantined: true));
            else if (DbcCompatibility.CanCarryMapping(bus.Database, signal, db)) keep.Add(mapping with { Signal = key });
        }
        int dropped = bus.Mappings.Count - keep.Count - pending.Count;
        Load(db, keep, pending);
        if (dropped > 0) vm.Log($"DBC changed or removed {dropped} mapped signal(s). Review and reapply those mappings before testing.");
        vm.Project.DbcText = db.SourceText;
        vm.Log($"DBC imported: {d.FileName} ({keep.Count} existing mappings kept).");
    }

    const string VirtualCaptureFilter = "Global Scalar virtual CAN capture (*.gscan)|*.gscan";

    void SaveVirtualCapture()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = VirtualCaptureFilter, FileName = "virtual-can.gscan" };
        if (dialog.ShowDialog() == true)
            File.WriteAllText(dialog.FileName, VirtualBusCapture.Write(vm!.Bench.Bus.Trace));
    }

    void ArmVirtualReplay()
    {
        if (vm!.IsRunning) throw new InvalidOperationException("Stop the virtual platform before arming replay.");
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = VirtualCaptureFilter };
        if (dialog.ShowDialog() != true) return;
        if (new FileInfo(dialog.FileName).Length > VirtualBusCapture.MaxFileBytes)
            throw new InvalidDataException("Virtual CAN capture is too large.");
        vm.Bench.Bus.ArmReplay(File.ReadAllText(dialog.FileName), vm.Bench.Time);
        vm.Log("Virtual CAN replay armed. Start the platform to replay instead of restbus traffic.");
        RefreshLive();
    }

    void ExportAscDialog()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Vector ASC log (*.asc)|*.asc", FileName = $"trace-{DateTime.Now:yyyyMMdd-HHmmss}.asc" };
        if (d.ShowDialog() == true) ExportAsc(d.FileName);
    }

    void ExportAsc(string path)
    {
        Ui.EnsureDirectory(path);
        var bus = vm!.Bench.Bus;
        // Use the first observed frame's wall-clock timestamp, not export time.
        File.WriteAllText(path, bus.ExportAsc(bus.TraceStartUtc?.ToLocalTime() ?? DateTime.Now));
        if (bus.TraceIsPartial)
            vm.Log($"WARNING: PARTIAL CAN trace exported: {bus.Trace.Count} retained, {bus.TraceDroppedCount} older frames lost. Use a dedicated full-session logger for complete evidence. {path}");
        else
            vm.Log($"Trace exported ({bus.Trace.Count} frames, complete for the current monitor session): {path}");
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("View not attached.");
        var bench = vm.Bench;
        var priorTab = workspaceTabs.SelectedItem;
        var priorPreview = linPreview.Text;
        var priorCan = bench.Bus.Database;
        try
        {
            ShowLdf(LdfPreview.Example, "Synthetic lamp example");
            if (workspaceTabs.SelectedItem != linTab || !linPreview.Text.Contains("0x12  LampRequest") ||
                !linPreview.Text.Contains("+10 ms  LampReply") || !linPreview.Text.Contains("Cycle: 25 ms") ||
                !ReferenceEquals(priorCan, bench.Bus.Database))
                throw new InvalidOperationException("LIN preview did not render the schedule or changed the CAN database.");
        }
        finally { linPreview.Text = priorPreview; workspaceTabs.SelectedItem = priorTab; }
        yield return "LIN preview shows wire IDs, slot order and 25 ms cycle without changing CAN.";
        var previousCounters = bench.Bus.ConfiguredAliveCounters();
        const string sampleCounter = "RDR_Object/RDR_AliveCounter";
        if (counterSignal.Items.Contains(sampleCounter))
        {
            var previousTab = workspaceTabs.SelectedItem;
            try
            {
                workspaceTabs.SelectedItem = counterTab;
                counterSignal.SelectedItem = sampleCounter;
                ApplyCounterSelection(false);
                if (!counterSummary.Text.Contains(sampleCounter) || bench.Bus.ConfiguredAliveCounters()?.Count < 1)
                    throw new InvalidOperationException("Alive counter selection did not update the workspace.");
                ApplyCounterSelection(true);
                if (bench.Bus.ConfiguredAliveCounters()?.Any(c => c.Signal == sampleCounter) != false)
                    throw new InvalidOperationException("Alive counter removal did not update the workspace.");
            }
            finally { bench.Bus.ConfigureAliveCounters(previousCounters); ShowCounters(); counterSignal.SelectedItem = null; workspaceTabs.SelectedItem = previousTab; }
            yield return "Alive counter selector, configure and remove passed.";
        }
        bench.Reset();
        bench.Run(1);
        RefreshLive();
        yield return $"{bench.Bus.Database.Messages.Count} messages, {mappingRows.Count} mappings, monitor rows {traceRows.Count}";
        var bus = bench.Bus;
        var map = bus.Mappings.FirstOrDefault(m => m.Direction == MappingDirection.BusToModel &&
            m.Variable.Equals(Bench.RadarValidityInput, StringComparison.OrdinalIgnoreCase));
        var signal = map is null ? null : bus.ResolveSignal(map.Signal);
        var message = signal is null ? null : bus.Database.FindMessage(signal.Message);
        if (bus.Enabled && message is { HasCyclicSchedule: true } && signal is not null && signal.Min <= 0 && signal.Max >= 0)
        {
            string key = VirtualCanBus.SignalKey(signal);
            bool hadOverride = bus.Overrides.TryGetValue(key, out double previousOverride);
            bool wasDisabled = bus.DisabledMessages.Contains(message.Name);
            // Preserve the operator's live manipulation settings even if this self-check fails.
            string forced;
            bool timeout;
            try
            {
                bus.DisabledMessages.Remove(message.Name);
                bus.Overrides[key] = 0;
                long cycleSteps = Math.Max(1, (long)Math.Ceiling(message.CycleTimeMs / (Simulation.StepSeconds * 1000)));
                for (long i = 0; i < cycleSteps + 2; i++) bench.Step();
                forced = bench.Model.Current.Mode;
                bus.Overrides.Remove(key);
                bus.DisabledMessages.Add(message.Name);
                for (long i = 0; i < 3 * cycleSteps + 2; i++) bench.Step();
                timeout = bus.IsTimedOut(message.Name, bench.Time);
            }
            finally
            {
                if (hadOverride) bus.Overrides[key] = previousOverride; else bus.Overrides.Remove(key);
                if (wasDisabled) bus.DisabledMessages.Add(message.Name); else bus.DisabledMessages.Remove(message.Name);
            }
            yield return $"forcing {key}=0 → {forced}; {message.Name} timeout={timeout}";
            if (forced != Simulation.ModeRadarLost) throw new InvalidOperationException("Manipulation did not reach the ACC.");
            if (!timeout) throw new InvalidOperationException("Receive timeout not detected.");
        }
        else yield return "Radar-specific checks skipped: no enabled cyclic radar-validity mapping with a valid zero value.";
        ApplyMappings();
        string file = Ui.TempFile("selfcheck.asc");
        ExportAsc(file);
        yield return $"ASC export {new FileInfo(file).Length} bytes";
        yield return VerifyMultiplexInspector();
        yield return VerifyReplayMonitor();
        matrix.Items.OfType<TreeViewItem>().First().IsExpanded = true;
        bench.Reset();
        bench.Run(1);          // leave a populated monitor on screen
        lastTraceVersion = -1;
        vm.RefreshAll();
        RefreshLive();
    }

    string VerifyReplayMonitor()
    {
        var bench = vm!.Bench;
        var bus = bench.Bus;
        var enabled = bus.Enabled;
        try
        {
            bus.Enabled = true;
            bench.Reset();
            bench.Run(.02);
            var source = bus.Trace.First();
            bus.ArmReplay(VirtualBusCapture.Write(new[] { source }), bench.Time);
            RefreshLive();
            if (!busStatus.Text.Contains("Virtual replay armed", StringComparison.Ordinal))
                throw new InvalidOperationException("The Bus Manager did not show armed replay.");
            bench.Step();
            RefreshLive();
            var replayed = bus.Trace.Last();
            if (replayed.Direction != "Rx" || replayed.Id != source.Id || !replayed.Data.SequenceEqual(source.Data) ||
                !busStatus.Text.Contains("Virtual replay complete", StringComparison.Ordinal))
                throw new InvalidOperationException("The Bus Manager did not show replay completion with a matching received frame.");
            return "Native virtual replay armed and completed in monitor; received ID and payload match.";
        }
        finally
        {
            bus.Enabled = enabled;
            bench.Reset();
        }
    }

    string VerifyMultiplexInspector()
    {
        // This Windows UI smoke check uses the same import/load, force-value rows
        // and Properties pane as the normal workbench.
        const string matrixText = """
            BU_: A B
            BO_ 321 MuxSmoke: 2 A
             SG_ Low m0 : 8|8@1+ (1,0) [0|255] "" B
             SG_ High m1 : 8|8@1+ (1,0) [0|255] "" B
             SG_ Selector M : 0|2@1+ (1,0) [0|3] "" B
            BA_ "GenMsgCycleTime" BO_ 321 20;
            """;
        var bench = vm!.Bench;
        var bus = bench.Bus;
        var previousMatrix = bus.Database;
        var previousMappings = bus.Mappings.ToArray();
        var previousOverrides = bus.Overrides.ToArray();
        var previousDisabled = bus.DisabledMessages.ToArray();
        bool previousEnabled = bus.Enabled;
        try
        {
            Load(DbcDatabase.Parse(matrixText), Array.Empty<SignalMapping>());
            bus.Enabled = true;
            bench.Reset();
            var selector = manipulationRows.Single(r => r.Signal == "MuxSmoke/Selector");
            var branch = manipulationRows.Single(r => r.Signal == "MuxSmoke/High");
            branch.Value = 42;
            branch.Active = true;
            selectedSignal = bus.ResolveSignal(branch.Signal);
            bench.Step();
            ShowSignal();
            if (!properties.Text.Contains("inactive in the last frame", StringComparison.Ordinal))
                throw new InvalidOperationException("Inactive multiplexed signal was reported as a measured value.");
            selector.Value = 1;
            selector.Active = true;
            bench.Step();
            ShowSignal();
            var frame = bus.LatestFrame("MuxSmoke")!;
            if (!properties.Text.Contains("Last value on bus: 42", StringComparison.Ordinal) ||
                !frame.Decoded.Contains("High=42", StringComparison.Ordinal) ||
                frame.Decoded.Contains("Low=", StringComparison.Ordinal))
                throw new InvalidOperationException("Selector override did not update the active branch in Properties and trace.");
            return "multiplexing: inactive branch labelled; selector override displays only High=42";
        }
        finally
        {
            Load(previousMatrix, previousMappings);
            bus.Enabled = previousEnabled;
            restbus.IsChecked = previousEnabled;
            foreach (var kvp in previousOverrides) bus.Overrides[kvp.Key] = kvp.Value;
            foreach (string disabled in previousDisabled) bus.DisabledMessages.Add(disabled);
        }
    }

    sealed class MappingRow
    {
        public string Signal { get; set; } = "";
        public PendingBusMapping? Pending { get; init; }
        public string RepairDetail => Pending is { } pending
            ? pending.Quarantined ? $"{pending.Mapping.Signal}: Quarantined — explicitly remove row." :
                $"{pending.Mapping.Signal}: {string.Join(", ", pending.Candidates)}" : "";
        public MappingDirection Direction { get; set; }
        public string Variable { get; set; } = "";
        public double TimeoutSubstitute { get; set; }
    }

    sealed class TraceRow(CanFrame f)
    {
        public string Time { get; } = Ui.Num(f.Time, "0.000");
        public CanFrame Frame { get; } = f;
        public string Id { get; } = f.DisplayId;
        public string Name { get; } = f.Name;
        public string Dir { get; } = f.Direction;
        public string Data { get; } = string.Join(" ", f.Data.Select(b => b.ToString("X2")));
        public string Decoded { get; } = f.Decoded;
    }

    sealed class ManipulationRow(DbcSignal s, VirtualCanBus bus)
    {
        double value = s.Min;
        public string Signal => VirtualCanBus.SignalKey(s);
        public string Message => s.Message;
        public string Unit => s.Unit;
        public bool Active
        {
            get => bus.TryGetOverride(s, out _);
            set
            {
                if (value) bus.Overrides[Signal] = this.value;
                else
                {
                    bus.Overrides.Remove(Signal);
                    if (bus.ResolveSignal(s.Name) == s) bus.Overrides.Remove(s.Name);
                }
            }
        }
        public double Value
        {
            get => value;
            set { this.value = value; if (Active) bus.Overrides[Signal] = value; }
        }
    }

    sealed class MessageRow(DbcMessage m, VirtualCanBus bus)
    {
        public string Name => m.Name;
        public string Id => "0x" + m.CanId.ToString("X3");
        public string Sender => m.Sender;
        public int Cycle => m.CycleTimeMs;
        public string Schedule => m.ScheduleDescription;
        public bool Enabled
        {
            get => !bus.DisabledMessages.Contains(m.Name);
            set { if (value) bus.DisabledMessages.Remove(m.Name); else bus.DisabledMessages.Add(m.Name); }
        }
    }
}
