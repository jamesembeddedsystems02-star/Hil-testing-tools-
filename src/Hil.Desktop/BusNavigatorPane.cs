using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Hil.Core;
using Hil.Core.Bus;

namespace Hil.Desktop;

/// <summary>
/// ControlDesk-style Bus Navigator (#78): run-time view of the virtual CAN bus inside the Measurement
/// experiment. Messages with live state and a Transmit switch; signals of the selected message with
/// live decoded value and an override. Bus Manager keeps the configuration (matrix, mapping, counters).
/// The manipulation is saved with the experiment (HilProject.BusNavigator).
/// </summary>
internal sealed class BusNavigatorPane : DockPanel
{
    readonly Func<WorkbenchViewModel?> model;
    readonly DataGrid messages = Ui.Table(readOnly: false);
    readonly DataGrid signals = Ui.Table(readOnly: false);
    readonly ObservableCollection<MessageRow> messageRows = new();
    readonly ObservableCollection<SignalRow> signalRows = new();
    readonly TextBlock status = Ui.Label("", 11.5, color: Ui.Muted);
    DbcDatabase? shown;
    readonly DataGrid trace = Ui.Table();
    readonly CheckBox filterSelected = new() { Content = "Selected message only", IsChecked = true, Margin = new Thickness(6) };
    readonly TextBlock traceStatus = Ui.Label("", 11, color: Ui.Muted);
    const int DisplayLimit = 300;
    long traceVersion = -1;
    string? traceFilter;
    internal sealed record MonitorRow(CanFrame Frame)
    {
        public string Time => Ui.Num(Frame.Time, "0.000");
        public string Id => Frame.DisplayId;
        public string Message => Frame.Name;
        public string Direction => Frame.Direction;
        public int Length => Frame.Data.Length;
        public string Data => string.Join(" ", Frame.Data.Select(b => b.ToString("X2")));
        public string Decoded => Frame.Decoded;
    }
    internal IReadOnlyList<MonitorRow> MonitorRows => (trace.ItemsSource as MonitorRow[]) ?? [];


    public BusNavigatorPane(Func<WorkbenchViewModel?> model)
    {
        this.model = model;
        messages.Columns.Add(Ui.TextColumn("Message", nameof(MessageRow.Name), 1.2));
        messages.Columns.Add(Ui.TextColumn("ID", nameof(MessageRow.Id), 0.5));
        messages.Columns.Add(Ui.TextColumn("Sender", nameof(MessageRow.Sender), 0.7));
        messages.Columns.Add(Ui.TextColumn("Schedule", nameof(MessageRow.Schedule), 1.2));
        messages.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = "Transmit", Width = new DataGridLength(0.5, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(MessageRow.Transmit)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
        });
        messages.Columns.Add(Ui.TextColumn("Last frame [s]", nameof(MessageRow.Last), 0.6));
        messages.Columns.Add(Ui.TextColumn("State", nameof(MessageRow.State), 0.9));
        messages.ItemsSource = messageRows;
        messages.SelectionChanged += (_, _) => { ShowSignals(); RefreshMonitor(); };

        signals.Columns.Add(Ui.TextColumn("Signal", nameof(SignalRow.Signal), 1.4));
        signals.Columns.Add(Ui.TextColumn("Value on bus", nameof(SignalRow.Live), 0.8));
        signals.Columns.Add(Ui.TextColumn("Unit", nameof(SignalRow.Unit), 0.4));
        signals.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = "Override", Width = new DataGridLength(0.5, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(SignalRow.Active)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
        });
        signals.Columns.Add(Ui.TextColumn("Forced value", nameof(SignalRow.Value), 0.7, false));
        signals.ItemsSource = signalRows;

        var tools = new WrapPanel();
        tools.Children.Add(Ui.Small("Send selected once", SendSelectedOnce, "Queue one frame of the selected message for the next running step"));
        tools.Children.Add(Ui.Small("All messages on", () => Manipulate(bus => bus.DisabledMessages.Clear(), "all messages switched on")));
        tools.Children.Add(Ui.Small("Clear manipulations", () => Manipulate(BusNavigatorState.Clear, "overrides and switched-off messages cleared")));
        tools.Children.Add(status);
        SetDock(tools, Dock.Top);
        Children.Add(tools);
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(messages, 0);
        var splitter = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(signals, 2);
        split.Children.Add(messages); split.Children.Add(splitter); split.Children.Add(signals);
        trace.Columns.Add(Ui.TextColumn("Time [s]", nameof(MonitorRow.Time), .7));
        trace.Columns.Add(Ui.TextColumn("ID", nameof(MonitorRow.Id), .6));
        trace.Columns.Add(Ui.TextColumn("Message", nameof(MonitorRow.Message), 1.2));
        trace.Columns.Add(Ui.TextColumn("Dir", nameof(MonitorRow.Direction), .4));
        trace.Columns.Add(Ui.TextColumn("Bytes", nameof(MonitorRow.Length), .45));
        trace.Columns.Add(Ui.TextColumn("Data", nameof(MonitorRow.Data), 1.5));
        trace.Columns.Add(Ui.TextColumn("Decoded signals", nameof(MonitorRow.Decoded), 2));
        filterSelected.Checked += (_, _) => RefreshMonitor();
        filterSelected.Unchecked += (_, _) => RefreshMonitor();
        var monitor = new DockPanel();
        var monitorTools = new WrapPanel();
        monitorTools.Children.Add(filterSelected);
        monitorTools.Children.Add(traceStatus);
        DockPanel.SetDock(monitorTools, Dock.Top);
        monitor.Children.Add(monitorTools);
        monitor.Children.Add(trace);
        var views = new TabControl();
        views.Items.Add(new TabItem { Header = "Message controls", Content = split });
        views.Items.Add(new TabItem { Header = "Live frame monitor", Content = monitor });
        views.SelectionChanged += (_, _) => RefreshMonitor();
        Children.Add(views);
    }

    internal IReadOnlyList<MessageRow> MessageRows => messageRows;
    internal IReadOnlyList<SignalRow> SignalRows => signalRows;
    internal string Status => status.Text;
    internal string? SelectedMessage => (messages.SelectedItem as MessageRow)?.Name;
    internal string? SelectedSignal => (signals.SelectedItem as SignalRow)?.Signal;

    /// <summary>Rebuilds the rows for the bus's current communication matrix.</summary>
    public void Rebuild()
    {
        if (model() is not { } vm) return;
        var bus = vm.Bench.Bus;
        shown = bus.Database;
        string? selectedName = (messages.SelectedItem as MessageRow)?.Name;
        messageRows.Clear();
        foreach (var m in bus.Database.Messages) messageRows.Add(new MessageRow(m, vm));
        messages.SelectedItem = messageRows.FirstOrDefault(r => r.Name == selectedName) ?? messageRows.FirstOrDefault();
        ShowSignals();
        RefreshLive();
    }

    public void Select(string message)
    {
        messages.SelectedItem = messageRows.FirstOrDefault(r => r.Name == message);
        ShowSignals();
    }

    void ShowSignals()
    {
        signalRows.Clear();
        if (model() is not { } vm || messages.SelectedItem is not MessageRow row) return;
        foreach (var s in row.Message.Signals) signalRows.Add(new SignalRow(s, vm));
        foreach (var r in signalRows) r.Update();
    }

    /// <summary>Updates live values; rebuilds when Bus Manager loaded another matrix.</summary>
    public void RefreshLive()
    {
        if (model() is not { } vm) return;
        var bus = vm.Bench.Bus;
        if (!ReferenceEquals(shown, bus.Database)) { Rebuild(); return; }
        foreach (var r in messageRows) r.Update();
        foreach (var r in signalRows) r.Update();
        int off = bus.DisabledMessages.Count, forced = bus.Overrides.Count;
        RefreshMonitor();
        status.Text = $"  Restbus {(bus.Enabled ? "on" : "off")} · {off} message(s) switched off · {forced} override(s) · saved with the experiment";
    }

    void RefreshMonitor()
    {
        if (model() is not { } vm) return;
        var bus = vm.Bench.Bus;
        string? selected = filterSelected.IsChecked == true ? SelectedMessage : null;
        if (traceVersion == bus.TraceVersion && traceFilter == selected) return;
        traceVersion = bus.TraceVersion;
        traceFilter = selected;
        var matching = bus.Trace.Where(f => selected is null || f.Name == selected).ToArray();
        trace.ItemsSource = matching.Reverse().Take(DisplayLimit).Select(f => new MonitorRow(f)).ToArray();
        traceStatus.Text = $"{Math.Min(matching.Length, DisplayLimit)}/{matching.Length} retained matching frames · {bus.TraceDroppedCount} older frames discarded globally · capture/replay/export in Bus Manager";
    }

    void Manipulate(Action<VirtualCanBus> change, string what)
    {
        if (model() is not { } vm) return;
        vm.RequireNoLiveAutomation();
        change(vm.Bench.Bus);
        vm.Log($"Bus Navigator: {what}.");
        foreach (var r in messageRows) r.Changed();
        foreach (var r in signalRows) r.Changed();
        RefreshLive();
    }

    void SendSelectedOnce()
    {
        if (model() is not { } vm) return;
        vm.RequireNoLiveAutomation();
        if (!vm.IsApplicationCurrent) throw new InvalidOperationException("Build and load the current application first.");
        if (messages.SelectedItem is not MessageRow row) throw new ArgumentException("Select a message in the Bus Navigator.");
        vm.Bench.Bus.QueueSendOnce(row.Name);
        vm.Log($"Bus Navigator: queued one virtual frame for {row.Name}; transmission occurs at the next running step.");
    }

    static bool Allowed(WorkbenchViewModel vm)
    {
        try { vm.RequireNoLiveAutomation(); return true; }
        catch (InvalidOperationException e) { vm.Log("Bus Navigator: " + e.Message); return false; }
    }

    internal sealed class MessageRow(DbcMessage m, WorkbenchViewModel vm) : INotifyPropertyChanged
    {
        VirtualCanBus Bus => vm.Bench.Bus;
        public DbcMessage Message => m;
        public string Name => m.Name;
        public string Id => "0x" + m.CanId.ToString("X3");
        public string Sender => m.Sender;
        public string Schedule => m.ScheduleDescription;
        public string Last { get; private set; } = "";
        public string State { get; private set; } = "";
        public bool Transmit
        {
            get => !Bus.DisabledMessages.Contains(m.Name);
            set
            {
                if (value == Transmit) return;
                if (!Allowed(vm)) { Changed(); return; }
                if (value) Bus.DisabledMessages.Remove(m.Name); else Bus.DisabledMessages.Add(m.Name);
                vm.Log($"Bus Navigator: {m.Name} transmission {(value ? "on" : "off")}.");
                Changed();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Changed() { PropertyChanged?.Invoke(this, new(nameof(Transmit))); Update(); }
        public void Update()
        {
            var frame = Bus.LatestFrame(m.Name);
            string last = frame is null ? "—" : Ui.Num(frame.Time, "0.000");
            string state = !Bus.Enabled ? "restbus off"
                : Bus.DisabledMessages.Contains(m.Name) ? (Bus.IsTimedOut(m.Name, vm.Bench.Time) ? "switched off · timeout" : "switched off")
                : Bus.HasOutputSuppression(m.Name) ? "invalid source; suppressed"
                : Bus.IsTimedOut(m.Name, vm.Bench.Time) ? "⚠ timeout"
                : frame is null ? "no frame yet" : "ok";
            if (last == Last && state == State) return;
            Last = last; State = state;
            PropertyChanged?.Invoke(this, new(nameof(Last)));
            PropertyChanged?.Invoke(this, new(nameof(State)));
        }
    }

    internal sealed class SignalRow(DbcSignal s, WorkbenchViewModel vm) : INotifyPropertyChanged
    {
        VirtualCanBus Bus => vm.Bench.Bus;
        double value = s.StartPhysical is double initial ? initial : Math.Clamp(0, s.Min, Math.Max(s.Min, s.Max));
        public string Signal => VirtualCanBus.SignalKey(s);
        public string Unit => s.Unit;
        public string Live { get; private set; } = "";
        public bool Active
        {
            get => Bus.TryGetOverride(s, out _);
            set
            {
                if (value == Active) return;
                if (!Allowed(vm)) { Changed(); return; }
                if (value) Bus.Overrides[Signal] = this.value;
                else
                {
                    Bus.Overrides.Remove(Signal);
                    if (Bus.ResolveSignal(s.Name) == s) Bus.Overrides.Remove(s.Name);
                }
                vm.Log(value ? $"Bus Navigator: {Signal} forced to {Ui.Num(this.value, "G6")} {s.Unit}." : $"Bus Navigator: {Signal} override released.");
                Changed();
            }
        }
        public double Value
        {
            get => Bus.TryGetOverride(s, out var forced) ? forced : value;
            set
            {
                if (!double.IsFinite(value)) { vm.Log("Bus Navigator: enter a finite forced value."); Changed(); return; }
                if (Active && !Allowed(vm)) { Changed(); return; }
                this.value = value;
                if (Active) { Bus.Overrides[Signal] = value; vm.Log($"Bus Navigator: {Signal} forced to {Ui.Num(value, "G6")} {s.Unit}."); }
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Changed()
        {
            PropertyChanged?.Invoke(this, new(nameof(Active)));
            PropertyChanged?.Invoke(this, new(nameof(Value)));
            Update();
        }
        public void Update()
        {
            var frame = Bus.LatestFrame(s.Message);
            string live = frame is null ? "—"
                : !s.IsActiveFor(Bus.Database.FindMessage(s.Message)?.ReadMultiplexValue(frame.Data)) ? "inactive"
                : Ui.Num(CanCodec.Decode(frame.Data, s), "0.###");
            if (live == Live) return;
            Live = live;
            PropertyChanged?.Invoke(this, new(nameof(Live)));
        }
    }
}
