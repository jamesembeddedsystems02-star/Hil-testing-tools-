using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>
/// Configuration workspace modelled on ConfigurationDesk: project/topology tree, graphical signal chain
/// (external device → function block → model port), function block table with hardware resource assignment,
/// conflicts viewer and build log. A successful build loads the application on the virtual platform.
/// </summary>
public sealed class ConfigurationView : UserControl, ISelfCheck
{
    WorkbenchViewModel? vm;
    readonly TreeView tree = new() { BorderThickness = new Thickness(0) };
    readonly Canvas diagram = new() { Background = Brushes.White };
    readonly DataGrid functions = Ui.Table(readOnly: false);
    readonly DataGrid conflicts = Ui.Table();
    readonly ListBox buildLog = new() { FontFamily = Ui.Mono, FontSize = 11.5, BorderThickness = new Thickness(0) };
    readonly TextBlock summary = Ui.Label("", 11.5, color: Ui.Muted);
    readonly TextBlock guideInstruction = new()
    {
        Text = "Follow the five ConfigurationDesk-style steps from project setup to virtual build/load.",
        TextWrapping = TextWrapping.Wrap,
        Width = 275, Margin = new Thickness(8, 4, 8, 4),
        Foreground = Ui.Muted, FontSize = 11.5
    };
    readonly TextBox taskEditor = new() { AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly ListBox taskSummary = new();
    readonly TextBox timingEditor = new() { AcceptsReturn = true, MinHeight = 55, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly ListBox timingResults = new();
    readonly ComboBox rackChannel = new() { ItemsSource = FunctionBlock.Types.Where(t => t != "CAN").SelectMany(SignalChainProject.Resources).ToArray(), SelectedIndex = 0 };
    readonly CheckBox supplyEnable = new() { Content = "Drive vehicle supply" }, supplyIgnition = new() { Content = "KL15 on", IsChecked = true },
        supplyGround = new() { Content = "KL31 connected", IsChecked = true }, supplyCrank = new() { Content = "Crank dip" };
    readonly TextBox supplyNominal = Ui.Field("13.5"), supplyCrankVoltage = Ui.Field("7");
    readonly TextBlock supplyStatus = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBox rackVoltage = new() { Text = "2.5", Width = 65 };
    readonly CheckBox rackOverride = new() { Content = "Drive input", IsChecked = true };
    readonly ComboBox rackFault = new() { ItemsSource = Enum.GetValues<VirtualPinFault>(), SelectedIndex = 0 };
    readonly TextBlock rackStatus = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock timingStatus = new() { TextWrapping = TextWrapping.Wrap };
    readonly Button taskBuild = new() { Content = "Build and load tasks" };
    readonly TextBlock fmuSummary = new() { TextWrapping = TextWrapping.Wrap };
    readonly DataGrid fmuPorts = Ui.Table();
    readonly TabControl bottom = new();
    readonly StackPanel propertyPanel = new() { Margin = new Thickness(4) };
    readonly TextBox propName = Ui.Field(width: 160);
    readonly CheckBox propSimulated = new() { Content = "Simulation only (no hardware)" };
    readonly TextBox propInitialModelValue = Ui.Field("0");
    readonly ComboBox propType = new() { ItemsSource = FunctionBlock.Types }, propDirection = new() { ItemsSource = new[] { "In", "Out" } },
        propResource = new(), propPin = new(), propPort = new();
    readonly DataGridComboBoxColumn pinColumn = new() { Header = "Device pin", Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) };
    readonly DataGridComboBoxColumn portColumn = new() { Header = "Model port", Width = new DataGridLength(1.1, DataGridLengthUnitType.Star) };
    SignalChainProject Chain => vm!.Project.Configuration;

    public ConfigurationView()
    {
        functions.Name = "FunctionBlocksEditor"; propName.Name = "FunctionNameEditor"; propType.Name = "FunctionTypeEditor";
        propDirection.Name = "FunctionDirectionEditor"; propResource.Name = "FunctionResourceEditor";
        var ribbon = Ui.RibbonTabs(() => vm,
            ("Home", new[]
            {
                Ui.Group("Conflicts",
                    Ui.Command("Check conflicts", Glyph.Warning, () => { Validate(); vm?.Log("Conflict check finished."); })),
                Ui.Group("Build",
                    Ui.Command("Build real-time application", Glyph.Build, Build, "Generate the virtual real-time application (blocked by errors)"),
                    Ui.Command("Save .rta description", Glyph.Save, SaveDescription))
            }),
            ("Project Manager", new[]
            {
                Ui.Group("Applications", Ui.Command("New application", Glyph.New, NewApplication), Ui.Command("Select application", Glyph.Open, SelectApplication), Ui.Command("Rename application", Glyph.Settings, RenameApplication), Ui.Command("Remove inactive", Glyph.Delete, RemoveApplication)),
                Ui.Group("Topology", Ui.Command("Add device", Glyph.Add, () => EditDevice(null)), Ui.Command("Edit device", Glyph.Settings, () => EditDevice(SelectedDevice())), Ui.Command("Remove device", Glyph.Delete, RemoveDevice), Ui.Command("Virtual boards", Glyph.Network, EditBoards)),
                Ui.Group("Topology exchange", Ui.Command("Import virtual topology", Glyph.Open, ImportTopology), Ui.Command("Export virtual topology", Glyph.Save, ExportTopology), Ui.Command("Export wiring list", Glyph.Export, ExportWiringList, "Export the validated editor connections and unassigned pins as CSV; software-only")),
                Ui.Group("Model", Ui.Command("Model name", Glyph.Settings, EditModelName), Ui.Command("Add port", Glyph.Add, AddPort), Ui.Command("Edit port", Glyph.Settings, () => EditPort(SelectedPort())), Ui.Command("Remove port", Glyph.Delete, RemovePort))
            }),
            ("Signal Chain", new[]
            {
                Ui.Group("Function blocks",
                    Ui.Command("Add function block", Glyph.Add, AddFunction, "Instantiate a new I/O function block"),
                    Ui.Command("Delete", Glyph.Delete, RemoveFunction)),
                Ui.Group("Model interface",
                    Ui.Command("Add model port", Glyph.Add, AddPort)),
                Ui.Group("Application",
                    Ui.Command("Default application", Glyph.Reset, () => { EnsureEdit(); var previousName = Chain.ApplicationName; vm!.Project.Configuration = SignalChainProject.Default(); Chain.ApplicationName = previousName; LoadTaskEditor(); Rebuild(); }))
            }),
            // The five official ConfigurationDesk Getting Started chapters, mapped to
            // actionable controls on our independently developed virtual platform.
            ("Getting Started", new[]
            {
                Ui.Group("1 · Project",
                    Ui.Command("Project & app", Glyph.New, () => GuideSection(0),
                        "Step 1: manage the project and application")),
                Ui.Group("2 · Topology",
                    Ui.Command("Hardware topology", Glyph.Network, () => GuideSection(2),
                        "Step 2: inspect the virtual hardware topology")),
                Ui.Group("3 · I/O",
                    Ui.Command("I/O functions", Glyph.Settings, () => GuideSection(3),
                        "Step 3: implement and inspect I/O function blocks")),
                Ui.Group("4 · Model",
                    Ui.Command("Model interfaces", Glyph.Chart, () => GuideSection(4),
                        "Step 4: inspect model interface ports and mappings")),
                Ui.Group("5 · Deploy",
                    Ui.Command("Build & load", Glyph.Build, () => { Build(); guideInstruction.Text =
                        "Step 5/5: build/load requested. Review the Conflicts Viewer and Build Log for the result."; },
                        "Step 5: validate, build and load the virtual application")),
                Ui.Group("Current lesson", guideInstruction)
            }));

        functions.Columns.Add(Ui.TextColumn("Function block", nameof(FunctionBlock.Name), 1.2, readOnly: false));
        functions.Columns.Add(new DataGridComboBoxColumn { Header = "Type", ItemsSource = FunctionBlock.Types, SelectedItemBinding = new Binding(nameof(FunctionBlock.Type)), Width = new DataGridLength(0.9, DataGridLengthUnitType.Star) });
        functions.Columns.Add(new DataGridComboBoxColumn { Header = "Direction", ItemsSource = new[] { "In", "Out" }, SelectedItemBinding = new Binding(nameof(FunctionBlock.Direction)), Width = new DataGridLength(0.6, DataGridLengthUnitType.Star) });
        functions.Columns.Add(new DataGridComboBoxColumn { Header = "Hardware resource", ItemsSource = FunctionBlock.Types.SelectMany(SignalChainProject.Resources).ToList(), SelectedItemBinding = new Binding(nameof(FunctionBlock.Resource)), Width = new DataGridLength(0.9, DataGridLengthUnitType.Star) });
        pinColumn.SelectedItemBinding = new Binding(nameof(FunctionBlock.DevicePin));
        portColumn.SelectedItemBinding = new Binding(nameof(FunctionBlock.ModelPort));
        functions.Columns.Add(pinColumn);
        functions.Columns.Add(portColumn);
        functions.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(new Action(() => Ui.Safe(Validate)), System.Windows.Threading.DispatcherPriority.Background);

        conflicts.Columns.Add(Ui.TextColumn("Severity", nameof(Conflict.Severity), 0.5));
        conflicts.Columns.Add(Ui.TextColumn("Element", nameof(Conflict.Element), 0.9));
        conflicts.Columns.Add(Ui.TextColumn("Message", nameof(Conflict.Message), 3));

        bottom.Items.Add(new TabItem { Header = "Conflicts", Content = conflicts });
        bottom.Items.Add(new TabItem { Header = "Build log", Content = buildLog });
        var taskPanel = new DockPanel();
        var taskControls = new StackPanel();
        taskControls.Children.Add(Ui.Label("Name, period ms, offset ms[, monitor variable, priority 0–255] per line. Example: Voltage, 5, 0, Vehicle/Input/SupplyVoltage, 1. Read-only observers sample held 20 ms plant state; lower priority number runs first.", 11.5));
        taskEditor.MinHeight = 45;
        taskEditor.MaxHeight = 80;
        taskControls.Children.Add(taskEditor);
        taskBuild.Click += (_, _) => Ui.Safe(Build);
        taskControls.Children.Add(taskBuild);
        taskControls.Children.Add(Ui.Small("Refresh running schedule summary", RefreshTaskSummary));
        DockPanel.SetDock(taskControls, Dock.Top);
        taskPanel.Children.Add(taskControls);
        taskPanel.Children.Add(taskSummary);
        bottom.Items.Add(new TabItem { Header = "Virtual tasks", Content = taskPanel });
        var timingPanel = new DockPanel();
        var timingControls = new StackPanel();
        timingControls.Children.Add(new TextBlock { Text = "Virtual CPU timing lab (1 s): name, period ms, offset ms, simulated execution µs. Not measured Windows timing or plant execution.", TextWrapping = TextWrapping.Wrap });
        timingControls.Children.Add(timingEditor);
        var timingButtons = new WrapPanel();
        timingButtons.Children.Add(Ui.Small("Nominal example", () => LoadTimingExample(false)));
        timingButtons.Children.Add(Ui.Small("Overloaded example", () => LoadTimingExample(true)));
        timingButtons.Children.Add(Ui.Small("Analyze timing", AnalyzeTiming));
        timingControls.Children.Add(timingButtons);
        timingControls.Children.Add(timingStatus);
        DockPanel.SetDock(timingControls, Dock.Top);
        timingPanel.Children.Add(timingControls);
        timingPanel.Children.Add(timingResults);
        bottom.Items.Add(new TabItem { Header = "Timing learning lab", Content = timingPanel });
        LoadTimingExample(false);
        var fmuPanel = new DockPanel();
        var fmuHeader = new StackPanel();
        fmuHeader.Children.Add(Ui.Small("Inspect FMU metadata…", BrowseFmu));
        fmuHeader.Children.Add(Ui.Label("Read-only metadata preview. No model import, binary loading, or co-simulation.", 11.5));
        fmuHeader.Children.Add(fmuSummary);
        DockPanel.SetDock(fmuHeader, Dock.Top);
        fmuPanel.Children.Add(fmuHeader);
        fmuPorts.Columns.Add(Ui.TextColumn("Name", nameof(FmuPort.Name), 1.7));
        fmuPorts.Columns.Add(Ui.TextColumn("Direction", nameof(FmuPort.Causality), .9));
        fmuPorts.Columns.Add(Ui.TextColumn("FMI type", nameof(FmuPort.Type), 1));
        fmuPorts.Columns.Add(Ui.TextColumn("Value reference", nameof(FmuPort.ValueReference), 1));
        fmuPorts.Columns.Add(Ui.TextColumn("Unit", nameof(FmuPort.Unit), .7));
        fmuPanel.Children.Add(fmuPorts);
        bottom.Items.Add(new TabItem { Header = "FMU metadata", Content = fmuPanel });
        var rackPanel = new StackPanel();
        rackPanel.Children.Add(new TextBlock { Text = "Virtual rack lab: build a signal chain, select a compiled scalar channel, stimulate input or inject a fault, and run the platform. Software only.", TextWrapping = TextWrapping.Wrap });
        rackPanel.Children.Add(Ui.Form(("Channel", rackChannel), ("Stimulus (channel unit)", rackVoltage), ("Input override", rackOverride), ("Fault", rackFault)));
        rackChannel.SelectionChanged += (_, _) => RefreshRackChannel();
        var rackButtons = new WrapPanel();
        rackButtons.Children.Add(Ui.Small("Apply virtual stimulus", ApplyRackStimulus));
        rackButtons.Children.Add(Ui.Small("Read rack", RefreshRackStatus));
        rackPanel.Children.Add(rackButtons);
        rackPanel.Children.Add(rackStatus);
        rackPanel.Children.Add(new TextBlock { Text = "All rack channels are available in Measurement via the IO/ variable prefix. Use a Display or Slider for values and fault controls; fault codes: 0 none, 1 open, 2 ground, 3 supply.", TextWrapping = TextWrapping.Wrap });
        bottom.Items.Add(new TabItem { Header = "Virtual rack lab", Content = new ScrollViewer { Content = rackPanel } });
        var powerPanel = new StackPanel();
        powerPanel.Children.Add(new TextBlock { Text = "Virtual low-voltage supply (software only). Enable to drive ECU observers via KL30 and KL15; open KL31 models supply loss. Crank is a held voltage dip. The supply is applied at the next 20 ms step.", TextWrapping = TextWrapping.Wrap });
        powerPanel.Children.Add(Ui.Form(("Enable", supplyEnable), ("Nominal V", supplyNominal), ("Crank V", supplyCrankVoltage),
            ("Ignition", supplyIgnition), ("Ground return", supplyGround), ("Runtime crank", supplyCrank)));
        var powerButtons = new WrapPanel();
        powerButtons.Children.Add(Ui.Small("Save application defaults", SavePowerDefaults));
        powerButtons.Children.Add(Ui.Small("Load defaults into editor", LoadPowerDefaults));
        powerButtons.Children.Add(Ui.Small("Apply runtime commands", ApplyPowerCommands));
        powerButtons.Children.Add(Ui.Small("Read supply", RefreshPowerStatus));
        powerPanel.Children.Add(powerButtons);
        powerPanel.Children.Add(supplyStatus);
        bottom.Items.Add(new TabItem { Header = "Virtual power supply", Content = new ScrollViewer { Content = powerPanel } });

        var diagramScroll = new ScrollViewer { Content = diagram, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var centre = Ui.Rows(Ui.Pane("Signal chain — global working view", diagramScroll, summary), Ui.Pane("Function blocks (model–function mapping, hardware resources)", functions), 230);
        propType.SelectionChanged += (_, _) => propResource.ItemsSource = vm is null ? Array.Empty<string>() : Chain.AvailableResources(propType.SelectedItem as string ?? "");
        propertyPanel.Children.Add(Ui.Form(("Name", propName), ("Function type", propType), ("Direction", propDirection),
            ("Hardware resource", propResource), ("External device pin", propPin), ("Model port", propPort),
            ("I/O mode", propSimulated), ("Initial input (model units)", propInitialModelValue)));
        propertyPanel.Children.Add(Ui.Label("Simulation-only: scalar functions, no device pin or rack channel. Initial input applied on load/reset; editable online.", 11, color: Ui.Muted));
        propertyPanel.Children.Add(Ui.Small("Apply properties", ApplyProperties));
        propertyPanel.Children.Add(Ui.Label("Select a function block in the signal chain or the table.", 11, color: Ui.Muted));
        functions.SelectionChanged += (_, _) => ShowProperties();
        Content = Ui.Workspace(ribbon, Ui.Rows(Ui.Columns(Ui.Pane("Project Manager", tree), centre, Ui.Pane("Properties Browser", new ScrollViewer { Content = propertyPanel }), 250, 270), Ui.Pane("Conflicts Viewer / Build Log", bottom), 170));
        Loaded += (_, _) => Attach();
    }

    /// <summary>Navigate to a real editor or topology node used in each guided lesson.</summary>
    void GuideSection(int step)
    {
        if (vm is null) return;
        if (step == 3)
        {
            functions.Focus();
            if (functions.Items.Count > 0)
            {
                functions.SelectedIndex = 0;
                functions.ScrollIntoView(functions.SelectedItem);
            }
            guideInstruction.Text = "Step 3/5: edit a function type, direction, resource and device pin in the I/O table. Check conflicts.";
            vm.Log(guideInstruction.Text);
            return;
        }
        if (tree.Items.Count == 0) Rebuild();
        if (tree.Items.Count == 0 || tree.Items[0] is not TreeViewItem application) return;
        application.IsExpanded = true;
        TreeViewItem? node = step switch
        {
            0 => application,
            2 => application.Items.Count > 1 ? application.Items[1] as TreeViewItem : null,
            4 => application.Items.Count > 2 ? application.Items[2] as TreeViewItem : null,
            _ => null
        };
        if (node == null) return;
        node.IsExpanded = true;
        node.IsSelected = true;
        node.BringIntoView();
        tree.Focus();
        string instruction = step switch
        {
            0 => "Getting Started 1/5: create/open a project, inspect the application and save the .gshil file.",
            2 => "Getting Started 2/5: inspect the virtual hardware topology and I/O resource assignments.",
            4 => "Getting Started 4/5: inspect model interface ports and connect them to function blocks.",
            _ => "Getting Started"
        };
        guideInstruction.Text = instruction;
        vm.Log(instruction);
    }

    void Attach()
    {
        if (vm == null && DataContext is WorkbenchViewModel model)
        {
            vm = model;
            vm.ProjectLoaded += () => { LoadTaskEditor(); Rebuild(); };
            LoadTaskEditor();
        }
        if (vm != null) Rebuild();
    }

    void Rebuild()
    {
        if (vm is null) return;
        pinColumn.ItemsSource = Chain.Devices.SelectMany(d => d.Pins.Select(p => $"{d.Name}/{p}")).ToList();
        portColumn.ItemsSource = Chain.Ports.Select(p => p.Name).ToList();
        functions.ItemsSource = null;
        functions.ItemsSource = Chain.Functions;
        Validate();
    }

    void Validate()
    {
        if (vm is null) return;
        var list = Chain.Validate(vm.Bench.Variables);
        conflicts.ItemsSource = list;
        int e = list.Count(c => c.Severity == "Error"), w = list.Count(c => c.Severity == "Warning");
        summary.Text = $"{Chain.Functions.Count} functions · {Chain.Ports.Count} model ports · {e} errors · {w} warnings · app: {vm.ApplicationState}";
        summary.Foreground = e > 0 ? Ui.Fail : w > 0 ? Ui.Warn : Ui.Pass;
        BuildTree();
        Draw(list);
    }

    void BuildTree()
    {
        tree.Items.Clear();
        var app = Node($"Application: {Chain.ApplicationName}", true);
        app.Tag = Chain;
        var devices = Node("External device topology", true);
        foreach (var d in Chain.Devices)
        {
            var n = Node(d.Name, false); n.Tag = d;
            n.ContextMenu = Menu(("Edit device and pins", () => EditDevice(d)), ("Remove device", () => { EnsureEdit(); Chain.RemoveDevice(d); Rebuild(); }));
            foreach (var p in d.Pins) n.Items.Add(Node(p, false));
            devices.Items.Add(n);
        }
        devices.ContextMenu = Menu(("Add external device", () => EditDevice(null)));
        var hardware = Node("Hardware topology: virtual SCALEXIO-style rack", true);
        hardware.ContextMenu = Menu(("Configure virtual boards", EditBoards));
        foreach (var type in FunctionBlock.Types)
        {
            var n = Node(type + (Chain.InstalledBoards.Contains(SignalChainProject.BoardFor(type)) ? "" : " (not installed)"), false);
            foreach (var r in Chain.AvailableResources(type))
            {
                var user = Chain.Functions.FirstOrDefault(f => f.Resource == r && f.Type == type);
                n.Items.Add(Node(user is null ? r : $"{r}  ← {user.Name}", false));
            }
            hardware.Items.Add(n);
        }
        var model = Node("Model topology: " + Chain.ModelName, true);
        model.ContextMenu = Menu(("Add model port", AddPort), ("Rename model", EditModelName));
        foreach (var p in Chain.Ports)
        {
            var node = Node($"{(p.Direction == "In" ? "▶" : "◀")} {p.Name} ({p.DataType}) → {p.Variable}", false); node.Tag = p;
            node.ContextMenu = Menu(("Edit port", () => EditPort(p)), ("Remove port", () => { EnsureEdit(); Chain.RemovePort(p); Rebuild(); }));
            model.Items.Add(node);
        }
        app.Items.Add(devices); app.Items.Add(hardware); app.Items.Add(model);
        app.ContextMenu = Menu(("Rename application", RenameApplication), ("New application", NewApplication));
        tree.Items.Add(app);
        var others = Node("Other project applications", false);
        foreach (var other in vm!.Project.AdditionalApplications)
        {
            var n = Node(other.ApplicationName, false); n.Tag = other;
            n.ContextMenu = Menu(("Activate", () => Activate(other)), ("Remove", () => { EnsureEdit(); vm.Project.RemoveInactiveApplication(other); Rebuild(); }));
            others.Items.Add(n);
        }
        tree.Items.Add(others);
    }

    static TreeViewItem Node(string text, bool expanded) => new() { Header = text, IsExpanded = expanded };

    void Draw(List<Conflict> list)
    {
        diagram.Children.Clear();
        const double colDevice = 20, colFunction = 290, colPort = 560, w = 200, h = 54, rowGap = 72;
        Header("External devices", colDevice); Header("Function blocks", colFunction); Header("Model port blocks", colPort);
        var bad = list.Where(c => c.Severity == "Error").Select(c => c.Element).ToHashSet();
        double y = 36;
        foreach (var f in Chain.Functions)
        {
            var port = Chain.Ports.FirstOrDefault(p => p.Name == f.ModelPort);
            Box(colDevice, y, w, h, f.DevicePin.Length > 0 ? f.DevicePin.Replace("/", "\n") : "(not wired)", "#ECEFF1", "#78909C", false, f.DevicePin.Length > 0 ? new PinSource(f.DevicePin) : null);
            Box(colFunction, y, w, h, $"{f.Name}\n{f.Type} · {f.Direction} · {(f.SimulatedIo ? "simulation only" : f.Resource.Length > 0 ? f.Resource : "no resource")}", "#DCE8F5", ReferenceEquals(functions.SelectedItem, f) ? "#0B5CAD" : "#1565C0", bad.Contains(f.Name), f);
            if (port != null)
                Box(colPort, y, w, h, $"{port.Name}\n{port.Direction} · {port.DataType} → {port.Variable}", port.Direction == "In" ? "#E8F5E9" : "#FFF3E0", port.Direction == "In" ? "#2E7D32" : "#EF6C00", bad.Contains(port.Name), port);
            else Box(colPort, y, w, h, "(no model port)", "#FAFAFA", "#B0BEC5", false);
            bool input = f.Direction == "In";
            if (f.DevicePin.Length > 0) Arrow(colDevice + w, y + h / 2, colFunction, y + h / 2, input);
            if (port is not null) Arrow(colFunction + w, y + h / 2, colPort, y + h / 2, input);
            y += rowGap;
        }
        foreach (var p in Chain.Ports.Where(p => Chain.Functions.All(f => f.ModelPort != p.Name)))
        {
            Box(colPort, y, w, h, $"{p.Name}\n{p.Direction} · {p.DataType} (unconnected)", "#FAFAFA", "#90A4AE", bad.Contains(p.Name), p);
            y += rowGap;
        }
        foreach (var pin in Chain.Devices.SelectMany(d => d.Pins.Select(p => d.Name + "/" + p)).Where(p => Chain.Functions.All(f => f.DevicePin != p)))
        {
            Box(colDevice, y, w, h, pin.Replace("/", "\n") + "\n(unconnected)", "#FAFAFA", "#90A4AE", false, new PinSource(pin));
            y += rowGap;
        }
        diagram.Width = colPort + w + 30;
        diagram.Height = y + 10;
    }

    void Header(string text, double x)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted };
        Canvas.SetLeft(t, x); Canvas.SetTop(t, 8); diagram.Children.Add(t);
    }

    void Box(double x, double y, double w, double h, string text, string fill, string stroke, bool error, object? tag = null)
    {
        var b = new Border
        {
            Width = w, Height = h, Background = Ui.Brush(fill), BorderBrush = error ? Ui.Fail : Ui.Brush(stroke),
            BorderThickness = new Thickness(error ? 2.5 : 1.2), CornerRadius = new CornerRadius(3), Tag = tag,
            Child = new TextBlock { Text = text, FontSize = 11, Margin = new Thickness(6, 4, 6, 4), TextWrapping = TextWrapping.Wrap }
        };
        if (tag is FunctionBlock f)
        {
            b.Cursor = System.Windows.Input.Cursors.Hand;
            b.AllowDrop = true;
            b.ToolTip = "Drop a model port or external pin here. Right-click for connect/disconnect commands.";
            b.MouseLeftButtonDown += (_, _) => functions.SelectedItem = f;
            b.DragOver += (_, e) => { e.Effects = !vm!.IsRunning && (e.Data.GetDataPresent(PortDrag) || e.Data.GetDataPresent(PinDrag)) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
            b.Drop += (_, e) =>
            {
                e.Handled = true; e.Effects = DragDropEffects.None;
                Ui.Safe(() =>
                {
                    if (e.Data.GetDataPresent(PortDrag) && e.Data.GetData(PortDrag) is string portName)
                        WirePort(f, Chain.Ports.Single(p => p.Name == portName));
                    else if (e.Data.GetDataPresent(PinDrag) && e.Data.GetData(PinDrag) is string pinPath)
                        WirePin(f, pinPath);
                    else return;
                    e.Effects = DragDropEffects.Link;
                });
            };
            b.ContextMenu = Menu(("Connect model port…", () => ChoosePort(f)), ("Connect external pin…", () => ChoosePin(f)),
                ("Disconnect model port", () => { EnsureEdit(); f.ModelPort = ""; Rebuild(); }),
                ("Disconnect external pin", () => { EnsureEdit(); f.DevicePin = ""; Rebuild(); }));
        }
        else if (tag is ModelPort port) MakeDragSource(b, PortDrag, port.Name);
        else if (tag is PinSource pin) MakeDragSource(b, PinDrag, pin.Path);
        Canvas.SetLeft(b, x); Canvas.SetTop(b, y); diagram.Children.Add(b);
    }

    const string PortDrag = "GlobalScalar.ModelPort", PinDrag = "GlobalScalar.DevicePin";
    sealed record PinSource(string Path);
    void MakeDragSource(Border element, string format, string value)
    {
        element.Cursor = System.Windows.Input.Cursors.Hand;
        element.ToolTip = "Drag onto a function block to connect.";
        Point origin = default; bool armed = false;
        element.PreviewMouseLeftButtonDown += (_, e) => { origin = e.GetPosition(element); armed = true; };
        element.PreviewMouseLeftButtonUp += (_, _) => armed = false;
        element.PreviewMouseMove += (_, e) =>
        {
            if (!armed || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) { armed = false; return; }
            var p = e.GetPosition(element);
            if (Math.Abs(p.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            armed = false;
            Ui.Safe(() => { EnsureEdit(); DragDrop.DoDragDrop(element, new DataObject(format, value), DragDropEffects.Link); });
        };
    }
    void WirePort(FunctionBlock function, ModelPort port) { EnsureEdit(); Chain.WireModelPort(function, port, vm!.Bench.Variables); Rebuild(); vm.Log($"Connected {function.Name} ↔ {port.Name}"); }
    void WirePin(FunctionBlock function, string pin) { EnsureEdit(); Chain.WireDevicePin(function, pin); Rebuild(); vm!.Log($"Connected {function.Name} ↔ {pin}"); }
    void ChoosePort(FunctionBlock function)
    {
        EnsureEdit();
        var choice = new ComboBox { ItemsSource = Chain.Ports.Where(p => p.Direction == function.Direction).ToArray(), DisplayMemberPath = nameof(ModelPort.Name), SelectedIndex = 0 };
        EditDialog("Connect model port", Ui.Form(("Port", choice)), () => WirePort(function, choice.SelectedItem as ModelPort ?? throw new ArgumentException("Select a compatible port.")));
    }
    void ChoosePin(FunctionBlock function)
    {
        EnsureEdit();
        var choice = new ComboBox { ItemsSource = Chain.Devices.SelectMany(d => d.Pins.Select(p => d.Name + "/" + p)).ToArray(), SelectedIndex = 0 };
        EditDialog("Connect external pin", Ui.Form(("Pin", choice)), () => WirePin(function, choice.SelectedItem as string ?? throw new ArgumentException("Select a pin.")));
    }

    void Arrow(double x1, double y1, double x2, double y2, bool towardsModel)
    {
        diagram.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = Ui.Muted, StrokeThickness = 1.4 });
        double tip = towardsModel ? x2 : x1, dir = towardsModel ? -1 : 1;
        diagram.Children.Add(new Polygon { Fill = Ui.Muted, Points = new PointCollection { new(tip, y2), new(tip + dir * 8, y2 - 4), new(tip + dir * 8, y2 + 4) } });
    }

    void ShowProperties()
    {
        if (functions.SelectedItem is not FunctionBlock f || vm is null) return;
        propPin.ItemsSource = Chain.Devices.SelectMany(d => d.Pins.Select(p => $"{d.Name}/{p}")).ToList();
        propPort.ItemsSource = Chain.Ports.Select(p => p.Name).ToList();
        propName.Text = f.Name; propType.SelectedItem = f.Type; propDirection.SelectedItem = f.Direction;
        propResource.ItemsSource = Chain.AvailableResources(f.Type);
        propResource.SelectedItem = f.Resource; propPin.SelectedItem = f.DevicePin; propPort.SelectedItem = f.ModelPort;
        propSimulated.IsChecked = f.SimulatedIo;
        propInitialModelValue.Text = Ui.Num(f.InitialModelValue, "G17");
        Draw(Chain.Validate(vm.Bench.Variables));
    }

    void ApplyProperties()
    {
        EnsureEdit();
        if (functions.SelectedItem is not FunctionBlock f) return;
        string name = propName.Text.Trim();
        if (name.Length == 0) throw new ArgumentException("Function block name must not be empty.");
        bool simulated = propSimulated.IsChecked == true;
        double initial = 0;
        if (simulated && (propDirection.SelectedItem as string ?? f.Direction) == "In" &&
            (!Ui.TryParse(propInitialModelValue.Text, out initial) || !double.IsFinite(initial)))
            throw new ArgumentException("Enter a finite initial input value in model units.");
        f.SimulatedIo = simulated; f.InitialModelValue = initial;
        f.Name = name; f.Type = propType.SelectedItem as string ?? f.Type; f.Direction = propDirection.SelectedItem as string ?? f.Direction;
        f.Resource = simulated ? "" : propResource.SelectedItem as string ?? ""; f.DevicePin = simulated ? "" : propPin.SelectedItem as string ?? ""; f.ModelPort = propPort.SelectedItem as string ?? "";
        functions.Items.Refresh();
        Validate();
        functions.SelectedItem = f;
        vm!.Log($"Function block '{f.Name}' updated.");
    }

    void AddFunction()
    {
        EnsureEdit();
        int n = Chain.Functions.Count + 1;
        while (Chain.Functions.Any(f => f.Name == $"Function {n}")) n++;
        Chain.Functions.Add(new FunctionBlock { Name = $"Function {n}", Type = "Digital In", Direction = "In" });
        Rebuild();
        vm!.Log($"Function block 'Function {n}' added — assign a resource, device pin and model port.");
    }

    void RemoveFunction()
    {
        EnsureEdit();
        if (functions.SelectedItem is not FunctionBlock f) { vm?.Log("Select a function block in the table first."); return; }
        Chain.Functions.Remove(f);
        Rebuild();
        vm!.Log($"Function block '{f.Name}' removed.");
    }

    void EnsureEdit()
    {
        vm!.RequireNoLiveAutomation();
        if (vm.IsRunning || vm.Bench.Recorder.IsRecording) throw new InvalidOperationException("Stop the platform and recorder before editing topology.");
    }

    ContextMenu Menu(params (string Text, Action Run)[] items)
    {
        var menu = new ContextMenu();
        foreach (var item in items) { var entry = new MenuItem { Header = item.Text }; entry.Click += (_, _) => Ui.Safe(item.Run); menu.Items.Add(entry); }
        return menu;
    }

    void EditDialog(string title, UIElement form, Action apply)
    {
        var panel = new StackPanel { Margin = new Thickness(12) }; panel.Children.Add(form);
        var error = new TextBlock { Foreground = Ui.Fail, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(error);
        var dialog = new Window { Title = title, Width = 570, SizeToContent = SizeToContent.Height, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (Window.GetWindow(this) is { } owner) dialog.Owner = owner;
        panel.Children.Add(Ui.Small("Apply", () => { try { apply(); dialog.DialogResult = true; } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { error.Text = ex.Message; } }));
        dialog.ShowDialog();
    }

    void NewApplication()
    {
        EnsureEdit();
        var name = new TextBox { Text = "Application_" + (vm!.Project.AdditionalApplications.Count + 2) };
        var template = new ComboBox { ItemsSource = new[] { "Blank", "Copy active configuration" }, SelectedIndex = 0 };
        EditDialog("New application", Ui.Form(("Name", name), ("Template", template)), () =>
        {
            var app = template.SelectedIndex == 0 ? SignalChainProject.Blank(name.Text) : SignalChainProject.FromJson(Chain.ToJson());
            app.ApplicationName = SignalChainProject.RequireName(name.Text);
            vm.Project.AddApplication(app); Activate(app);
        });
    }

    void Activate(SignalChainProject app) { EnsureEdit(); vm!.SelectApplication(app); LoadTaskEditor(); Rebuild(); }
    void SelectApplication()
    {
        EnsureEdit();
        var options = vm!.Project.Applications.ToArray();
        var choice = new ComboBox { ItemsSource = options, DisplayMemberPath = nameof(SignalChainProject.ApplicationName), SelectedItem = Chain };
        EditDialog("Select application", Ui.Form(("Application", choice)), () => Activate((SignalChainProject)choice.SelectedItem));
    }
    void RenameApplication()
    {
        EnsureEdit();
        var name = new TextBox { Text = Chain.ApplicationName };
        EditDialog("Rename active application", Ui.Form(("Name", name)), () =>
        {
            string n = SignalChainProject.RequireName(name.Text);
            if (vm!.Project.AdditionalApplications.Any(a => a.ApplicationName.Equals(n, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Name already exists.");
            Chain.ApplicationName = n; Rebuild();
        });
    }
    void RemoveApplication()
    {
        EnsureEdit();
        var choice = new ComboBox { ItemsSource = vm!.Project.AdditionalApplications.ToArray(), DisplayMemberPath = nameof(SignalChainProject.ApplicationName), SelectedIndex = 0 };
        EditDialog("Remove inactive application", Ui.Form(("Application", choice)), () =>
        {
            if (choice.SelectedItem is not SignalChainProject app) throw new ArgumentException("Select an inactive application.");
            vm.Project.RemoveInactiveApplication(app); Rebuild();
        });
    }
    ExternalDevice SelectedDevice() => (tree.SelectedItem as TreeViewItem)?.Tag as ExternalDevice ?? throw new ArgumentException("Select an external device in Project Manager.");
    ModelPort SelectedPort() => (tree.SelectedItem as TreeViewItem)?.Tag as ModelPort ?? throw new ArgumentException("Select a model port in Project Manager.");
    void EditDevice(ExternalDevice? device)
    {
        EnsureEdit();
        var name = new TextBox { Text = device?.Name ?? "ECU" };
        var pins = new TextBox { Text = device is null ? "Signal, Ground" : string.Join(", ", device.Pins), TextWrapping = TextWrapping.Wrap };
        EditDialog("External device / connector pins", Ui.Form(("Device name", name), ("Pins (comma-separated)", pins)), () =>
        { Chain.PutDevice(device, name.Text, pins.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)); Rebuild(); });
    }
    void RemoveDevice() { EnsureEdit(); Chain.RemoveDevice(SelectedDevice()); Rebuild(); }
    void EditBoards()
    {
        EnsureEdit();
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "Select installed virtual board groups. No physical SCALEXIO hardware is connected.", TextWrapping = TextWrapping.Wrap });
        var choices = SignalChainProject.BoardTypes.Select(t => new CheckBox { Content = t, IsChecked = Chain.InstalledBoards.Contains(t), Margin = new Thickness(4) }).ToArray();
        foreach (var choice in choices) panel.Children.Add(choice);
        var strict = new CheckBox { Content = "Enforce compiled CAN input and output routes", IsChecked = Chain.StrictCanOutputRoutes, Margin = new Thickness(4) };
        panel.Children.Add(strict);
        panel.Children.Add(new TextBlock { Text = "New blank applications enforce routes; legacy ACC templates keep their existing simulated restbus behavior until enabled.", TextWrapping = TextWrapping.Wrap });
        EditDialog("Virtual hardware topology", panel, () => { Chain.InstalledBoards = choices.Where(x => x.IsChecked == true).Select(x => (string)x.Content).ToList(); Chain.StrictCanOutputRoutes = strict.IsChecked == true; Rebuild(); });
    }
    void ImportTopology()
    {
        EnsureEdit();
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Global Scalar virtual topology (*.gshil-topology.json)|*.gshil-topology.json", CheckFileExists = true };
        if (d.ShowDialog() != true) return;
        if (new System.IO.FileInfo(d.FileName).Length > 65536) throw new InvalidOperationException("Topology file is too large.");
        Chain.ImportVirtualTopology(System.IO.File.ReadAllText(d.FileName)); Rebuild();
        vm!.Log("Native virtual topology imported. Review conflicts and rebuild; no physical hardware was scanned.");
    }
    void ExportTopology()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Global Scalar virtual topology (*.gshil-topology.json)|*.gshil-topology.json", FileName = "VirtualRack.gshil-topology.json" };
        if (d.ShowDialog() == true) System.IO.File.WriteAllText(d.FileName, Chain.ExportVirtualTopology());
    }
    void EditModelName()
    {
        EnsureEdit();
        var name = new TextBox { Text = Chain.ModelName };
        EditDialog("Model interface name", Ui.Form(("Model", name)), () => { Chain.ModelName = SignalChainProject.RequireName(name.Text); Rebuild(); });
    }
    void AddPort() => EditPort(null);
    void EditPort(ModelPort? port)
    {
        EnsureEdit();
        var name = new TextBox { Text = port?.Name ?? "Port_" + (Chain.Ports.Count + 1) };
        var direction = new ComboBox { ItemsSource = new[] { "In", "Out" }, SelectedItem = port?.Direction ?? "Out" };
        var type = new ComboBox { ItemsSource = new[] { "double", "bool" }, SelectedItem = port?.DataType ?? "double" };
        var variable = new ComboBox { IsEditable = true, ItemsSource = vm!.Bench.Variables.All.Select(v => v.Path).ToList(), Text = port?.Variable ?? "Plant/EgoSpeed" };
        EditDialog("Model port", Ui.Form(("Name", name), ("Direction", direction), ("Data type", type), ("Platform variable", variable)), () =>
        {
            string path = variable.Text.Trim();
            if (!vm.Bench.Variables.TryGet(path, out var v)) throw new ArgumentException("Unknown platform variable.");
            Chain.PutPort(port, new ModelPort { Name = name.Text, Direction = (string)direction.SelectedItem, DataType = (string)type.SelectedItem, Variable = v.Path, Unit = v.Unit }, vm.Bench.Variables); Rebuild();
        });
    }
    void RemovePort() { EnsureEdit(); Chain.RemovePort(SelectedPort()); Rebuild(); }

    void LoadTimingExample(bool overload)
    {
        timingEditor.Text = string.Join(Environment.NewLine, VirtualTimingLab.Sample(overload).Select(t =>
            FormattableString.Invariant($"{t.Name}, {t.PeriodMs}, {t.OffsetMs}, {t.ExecutionUs}")));
        AnalyzeTiming();
    }

    void AnalyzeTiming()
    {
        if (timingEditor.Text.Length > 4096) throw new ArgumentException("Timing editor exceeds 4096 characters.");
        var tasks = new List<TimingLabTask>();
        foreach (var line in timingEditor.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 4 || !int.TryParse(fields[1], out int period) ||
                !int.TryParse(fields[2], out int offset) || !int.TryParse(fields[3], out int cost))
                throw new ArgumentException("Expected name, period ms, offset ms, execution µs.");
            tasks.Add(new(fields[0], period, offset, cost));
        }
        var run = VirtualTimingLab.Run(tasks, 1000);
        timingStatus.Text = $"Offered load {run.OfferedUtilization:P1} · deadline misses {run.Tasks.Sum(t => t.DeadlineMisses)} · simulated CPU only";
        timingResults.ItemsSource = run.Tasks.Select(t => $"{t.Name}: {t.Jobs} jobs; {t.DeadlineMisses} misses; delay {t.MaxStartDelayUs} µs; response {t.MaxResponseUs} µs; period deviation {t.MaxPeriodDeviationUs} µs").ToArray();
    }

    string RackPath => "IO/" + ((rackChannel.SelectedItem as string ?? "AI 1").Replace(" ", ""));
    void RefreshRackChannel()
    {
        if (vm is null) return;
        var v = vm.Bench.Variables;
        string path = RackPath;
        bool input = v.TryGet(path + "/Stimulus", out var stimulus);
        rackVoltage.IsEnabled = rackOverride.IsEnabled = input;
        if (input)
        {
            rackVoltage.Text = Ui.Num(stimulus.Read(), "G6");
            rackOverride.IsChecked = v.Read(path + "/Override") == 1;
        }
        rackFault.SelectedItem = (VirtualPinFault)(int)v.Read(path + "/Fault");
        RefreshRackStatus();
    }
    void ApplyRackStimulus()
    {
        if (vm is null) return;
        vm.RequireNoLiveAutomation();
        if (!vm.IsApplicationCurrent) throw new InvalidOperationException("Build and load the application before using the rack.");
        var v = vm.Bench.Variables;
        string path = RackPath;
        if (v.Read(path + "/Connected") == 0) throw new InvalidOperationException("Selected channel is not connected in the loaded application.");
        if (v.TryGet(path + "/Stimulus", out var stimulus))
        {
            if (!double.TryParse(rackVoltage.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value) || value < stimulus.Min || value > stimulus.Max)
                throw new ArgumentException($"Stimulus requires {stimulus.Min}..{stimulus.Max} {stimulus.Unit}.");
            v.Write(path + "/Stimulus", value);
            v.Write(path + "/Override", rackOverride.IsChecked == true ? 1 : 0);
        }
        v.Write(path + "/Fault", (int)(rackFault.SelectedItem is VirtualPinFault fault ? fault : VirtualPinFault.None));
        vm.Log($"Virtual rack {path}: commands staged for next 20 ms step.");
        RefreshRackStatus();
    }

    void RefreshRackStatus()
    {
        if (vm is null) return;
        var v = vm.Bench.Variables;
        string p = RackPath;
        rackStatus.Text = FormattableString.Invariant($"t={vm.Bench.Time:F2} s · {p} connected={v.Read(p + "/Connected"):F0}, effective={v.Read(p + "/Value"):F2} {v[p + "/Value"].Unit} · ACC set speed={v.Read("ACC/SetSpeed"):F1} km/h · DO1={v.Read("IO/DO1/Value"):F0}");
    }

    VirtualPowerConfiguration ReadPowerEditor()
    {
        double Parse(TextBox field) => double.TryParse(field.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value)
            ? value : throw new ArgumentException("Enter a numeric voltage using a decimal point.");
        var config = new VirtualPowerConfiguration { Enabled = supplyEnable.IsChecked == true, NominalVoltage = Parse(supplyNominal),
            CrankVoltage = Parse(supplyCrankVoltage), Ignition = supplyIgnition.IsChecked == true, GroundConnected = supplyGround.IsChecked == true };
        config.Validate();
        return config;
    }

    void LoadPowerDefaults()
    {
        if (vm is null) return;
        var config = Chain.PowerSupply;
        supplyEnable.IsChecked = config.Enabled; supplyNominal.Text = Ui.Num(config.NominalVoltage, "G6");
        supplyCrankVoltage.Text = Ui.Num(config.CrankVoltage, "G6"); supplyIgnition.IsChecked = config.Ignition;
        supplyGround.IsChecked = config.GroundConnected; supplyCrank.IsChecked = false;
        RefreshPowerStatus();
    }

    void SavePowerDefaults()
    {
        EnsureEdit();
        Chain.PowerSupply = ReadPowerEditor();
        Validate();
        vm!.Log("Virtual power defaults saved to application; build/load to activate them on reset.");
    }

    void ApplyPowerCommands()
    {
        if (vm is null) return;
        vm.RequireNoLiveAutomation();
        if (!vm.IsApplicationCurrent) throw new InvalidOperationException("Build and load the current application first.");
        var p = ReadPowerEditor();
        var v = vm.Bench.Variables;
        v.Write("Power/NominalVoltage", p.NominalVoltage); v.Write("Power/CrankVoltage", p.CrankVoltage);
        v.Write("Power/Ignition", p.Ignition ? 1 : 0); v.Write("Power/GroundConnected", p.GroundConnected ? 1 : 0);
        v.Write("Power/Crank", supplyCrank.IsChecked == true ? 1 : 0); v.Write("Power/Enable", p.Enabled ? 1 : 0);
        vm.Log("Virtual power commands staged for next step.");
        RefreshPowerStatus();
    }

    void RefreshPowerStatus()
    {
        if (vm is null) return;
        var v = vm.Bench.Variables;
        supplyStatus.Text = FormattableString.Invariant($"t={vm.Bench.Time:F2} s · source active={v.Read("Power/Active"):F0} · KL30={v.Read("Power/KL30"):F2} V · KL15={v.Read("Power/KL15"):F2} V · ECU supply={v.Read("Vehicle/Input/SupplyVoltage"):F2} V · BMS online={v.Read("ECU/BMS/Online"):F0} · under/over status={v.Read("Diagnostics/Supply/UnderVoltageStatus"):F0}/{v.Read("Diagnostics/Supply/OverVoltageStatus"):F0}");
    }

    void LoadTaskEditor()
    {
        LoadPowerDefaults();
        taskEditor.Text = string.Join(Environment.NewLine, Chain.ObserverTasks.Select(task =>
            FormattableString.Invariant($"{task.Name}, {task.PeriodMs}, {task.OffsetMs}, {task.MonitorVariable}, {task.Priority}")));
        RefreshTaskSummary();
    }

    List<VirtualTaskDefinition> ReadTaskEditor()
    {
        if (taskEditor.Text.Length > 4096) throw new ArgumentException("Virtual task editor exceeds 4096 characters.");
        var tasks = new List<VirtualTaskDefinition>();
        foreach (string line in taskEditor.Text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            int priority = 0;
            if (fields.Length is < 3 or > 5 || !int.TryParse(fields[1], out int period) || !int.TryParse(fields[2], out int offset) ||
                (fields.Length == 5 && !int.TryParse(fields[4], out priority)))
                throw new ArgumentException("Each virtual task needs name, integer period, offset and optional monitor path and priority.");
            tasks.Add(new(fields[0], period, offset, fields.Length >= 4 ? fields[3] : "", priority));
        }
        return tasks;
    }

    void RefreshTaskSummary()
    {
        if (vm is null) return;
        var schedule = vm.Bench.ObserverTasks;
        var lines = new List<string> { $"Executed observer releases [0,{schedule.ElapsedMs} ms) since build/reset. Held plant state; virtual timestamps only." };
        lines.AddRange(schedule.Snapshot().Select(task =>
            $"{task.Name}: {task.Releases} releases; first {task.FirstMs?.ToString() ?? "—"} ms; last {task.LastMs?.ToString() ?? "—"} ms" +
            (task.MonitorVariable.Length == 0 ? "" : $" | {task.MonitorVariable}: {task.ValidSamples} valid, {task.InvalidSamples} invalid; last {task.LastValue?.ToString("G6") ?? "Invalid"}; min {task.Minimum?.ToString("G6") ?? "—"}; max {task.Maximum?.ToString("G6") ?? "—"}")));
        taskSummary.ItemsSource = lines;
    }

    void Build()
    {
        if (vm is null) return;
        functions.CommitEdit(DataGridEditingUnit.Row, true);
        List<VirtualTaskDefinition> taskDefinitions;
        VirtualTaskSchedule schedule;
        try
        {
            taskDefinitions = ReadTaskEditor();
            schedule = new(taskDefinitions, vm.Bench.Variables);
        }
        catch (ArgumentException ex)
        {
            buildLog.ItemsSource = new[] { "Build failed: " + ex.Message };
            bottom.SelectedIndex = 1;
            return;
        }
        var previous = Chain.ObserverTasks;
        Chain.ObserverTasks = taskDefinitions;
        var result = vm.BuildAndLoadApplication(Chain);
        if (!result.Success) Chain.ObserverTasks = previous;
        buildLog.ItemsSource = result.Log;
        bottom.SelectedIndex = 1;
        Validate();
        if (result.Success)
        {
            RefreshTaskSummary();
            vm.Log($"Loaded application routes: {string.Join(", ", vm.Bench.LoadedCanInputs)}.");
            vm.Log($"Virtual I/O rack: {vm.Bench.IoRack.ConnectedChannelCount} connected analog/digital/PWM channel(s); software only, no physical hardware output.");
        }
        else vm.Log("Build failed — resolve conflicts before starting the virtual platform.");
    }

    void BrowseFmu()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Functional Mock-up Unit (*.fmu)|*.fmu", CheckFileExists = true };
        if (dialog.ShowDialog() == true) InspectFmu(dialog.FileName);
    }

    void InspectFmu(string path)
    {
        fmuPorts.ItemsSource = null;
        fmuSummary.Text = "";
        using var file = System.IO.File.OpenRead(path);
        var metadata = FmuMetadataReader.Read(file);
        fmuSummary.Text = $"FMI {metadata.FmiVersion} · {metadata.ModelName} · {metadata.Ports.Count} I/O ports. Declared interfaces: {metadata.Interfaces}.";
        fmuPorts.ItemsSource = metadata.Ports;
    }

    void ExportWiringList()
    {
        if (vm is null) return;
        string csv = Chain.ExportWiringList(vm.Bench.Variables);
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Virtual wiring list (*.csv)|*.csv", FileName = "VirtualWiring.csv" };
        if (d.ShowDialog() != true) return;
        System.IO.File.WriteAllText(d.FileName, csv, new System.Text.UTF8Encoding(true));
        vm.Log($"Virtual wiring list saved from validated editor configuration: {d.FileName}");
    }

    void SaveDescription()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Application description (*.txt)|*.txt", FileName = Chain.ApplicationName + ".rta.txt" };
        if (d.ShowDialog() != true) return;
        System.IO.File.WriteAllText(d.FileName, Chain.ApplicationDescription());
        vm?.Log($"Application description saved: {d.FileName}");
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("View not attached.");
        Build();
        yield return $"default build: {(buildLog.Items.Count > 0 ? buildLog.Items[buildLog.Items.Count - 1] : "no log")}";
        if (vm.Bench.IoRack.ConnectedChannelCount != 2 || !vm.Messages.Any(line => line.Contains("Virtual I/O rack: 2 connected analog/digital/PWM channel(s)")) || vm.Messages.Any(line => line.Contains("remain preview-only")))
            throw new InvalidOperationException("Build log did not describe the actual compiled virtual rack.");
        yield return "Build log reports two compiled virtual I/O bindings.";
        string wiring = Chain.ExportWiringList(vm.Bench.Variables);
        if (!wiring.Contains("\"Radar ECU\",\"CAN_H\"") || !wiring.Contains("\"Unassigned pin\"") ||
            !wiring.Contains("\"ACC/SetSpeed\""))
            throw new InvalidOperationException("CFG-WIRING-UI: wiring export missing configured mapping or unassigned pin.");
        yield return "CFG-WIRING-UI: validated editor wiring export contains model mappings and unassigned pins.";
        LoadTimingExample(false);
        if (!timingStatus.Text.Contains("deadline misses 0") || timingResults.Items.Count != 3)
            throw new InvalidOperationException("Nominal timing lab did not show three schedulable tasks.");
        LoadTimingExample(true);
        if (timingStatus.Text.Contains("deadline misses 0"))
            throw new InvalidOperationException("Overloaded timing lab did not show deadline misses.");
        LoadTimingExample(false);
        yield return "Timing learning lab: nominal and overloaded virtual CPU cases analyzed.";
        string priorTasks = taskEditor.Text;
        taskEditor.Text = "Monitor, 10, 0, Vehicle/Input/SupplyVoltage, 1\nStaggered, 100, 5";
        bottom.SelectedIndex = 2;
        taskBuild.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, taskBuild));
        if (Chain.ObserverTasks.Count != 2 || !buildLog.Items.OfType<string>().Any(line => line.Contains("100 releases"))
            || !buildLog.Items.OfType<string>().Any(line => line.Contains("first 5 ms")))
            throw new InvalidOperationException("The Configuration task editor did not build 10 ms and offset tasks.");
        vm.Bench.Run(.1); RefreshTaskSummary();
        if (!taskSummary.Items.OfType<string>().Any(line => line.Contains("10 valid, 0 invalid")))
            throw new InvalidOperationException("Runtime observer did not execute ten independent voltage samples.");
        taskEditor.Text = priorTasks;
        Build();
        yield return "virtual observer editor built 100 releases and a 5 ms first release";
        rackVoltage.Text = "2.5";
        rackOverride.IsChecked = true;
        rackFault.SelectedItem = VirtualPinFault.None;
        ApplyRackStimulus(); vm.Bench.Step(); RefreshRackStatus();
        if (vm.Bench.Variables.Read("ACC/SetSpeed") != 108 || !rackStatus.Text.Contains("108.0"))
            throw new InvalidOperationException("Virtual rack stimulus did not drive compiled analog input.");
        rackFault.SelectedItem = VirtualPinFault.OpenCircuit;
        ApplyRackStimulus(); vm.Bench.Step();
        if (vm.Bench.Variables.Read("ACC/SetSpeed") != 0)
            throw new InvalidOperationException("Virtual rack open circuit did not affect model input.");
        rackFault.SelectedItem = VirtualPinFault.None;
        ApplyRackStimulus(); vm.Bench.Step();
        if (vm.Bench.Variables.Read("ACC/SetSpeed") != 108)
            throw new InvalidOperationException("Virtual rack did not recover.");
        vm.Bench.Reset();
        rackChannel.SelectedItem = "DO 1";
        rackFault.SelectedItem = VirtualPinFault.ShortToSupply;
        ApplyRackStimulus(); vm.Bench.Step();
        if (vm.Bench.Variables.Read("IO/DO1/Value") != 1) throw new InvalidOperationException("RACK-GENERAL: DO1 fault not applied.");
        rackFault.SelectedItem = VirtualPinFault.None;
        ApplyRackStimulus(); vm.Bench.Step(); rackChannel.SelectedItem = "AI 1";
        vm.Bench.Reset();
        yield return "Virtual rack lab: analog stimulus, output fault selection, recovery and reset verified.";
        supplyEnable.IsChecked = true; supplyNominal.Text = "13.5"; supplyCrankVoltage.Text = "7";
        supplyGround.IsChecked = true; supplyIgnition.IsChecked = true;
        supplyCrank.IsChecked = true; ApplyPowerCommands(); vm.Bench.Run(.1); RefreshPowerStatus();
        if (vm.Bench.Variables.Read("Diagnostics/Supply/UnderVoltageStatus") != 9 || !supplyStatus.Text.Contains("KL30=7.00") ||
            vm.Bench.Variables.Read("ECU/BMS/Online") != 0)
            throw new InvalidOperationException("POWER-UI: crank command did not affect ECU observer and diagnostic.");
        supplyCrank.IsChecked = false; ApplyPowerCommands(); vm.Bench.Step();
        if (vm.Bench.Variables.Read("ECU/BMS/Online") != 1 || vm.Bench.Variables.Read("Diagnostics/Supply/UnderVoltageStatus") != 8)
            throw new InvalidOperationException("POWER-UI: recovery did not reach ECU observer and diagnostic.");
        supplyEnable.IsChecked = false; ApplyPowerCommands(); vm.Bench.Step(); vm.Bench.Reset();
        LoadPowerDefaults();
        yield return "POWER-UI: real power editor commands, crank dip, synthetic DTC qualification and recovery verified.";
        var savedPower = Chain.PowerSupply;
        supplyEnable.IsChecked = true; supplyNominal.Text = "12"; supplyCrankVoltage.Text = "6";
        supplyGround.IsChecked = true; supplyIgnition.IsChecked = false;
        SavePowerDefaults();
        vm.Start.Execute(null);
        if (vm.IsRunning || vm.ApplicationState != "Out of date")
            throw new InvalidOperationException("POWER-BUILD-UI: edited defaults did not invalidate the loaded application.");
        if (!vm.BuildAndLoadApplication(Chain).Success || !vm.IsApplicationCurrent ||
            vm.Bench.Variables.Read("Power/KL30") != 12 || vm.Bench.Variables.Read("Power/KL15") != 0)
            throw new InvalidOperationException("POWER-BUILD-UI: rebuild did not install the changed defaults.");
        Chain.PowerSupply = savedPower;
        if (!vm.BuildAndLoadApplication(Chain).Success || !vm.IsApplicationCurrent)
            throw new InvalidOperationException("POWER-BUILD-UI: original defaults could not be restored.");
        LoadPowerDefaults();
        yield return "POWER-BUILD-UI: saved defaults block stale start, rebuild applies KL30/KL15, original restored.";
        string fmuFixture = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hil-smoke-{Guid.NewGuid():N}.fmu");
        try
        {
            using (var archive = System.IO.Compression.ZipFile.Open(fmuFixture, System.IO.Compression.ZipArchiveMode.Create))
            using (var output = new System.IO.StreamWriter(archive.CreateEntry("modelDescription.xml").Open()))
                output.Write("""<fmiModelDescription fmiVersion="3.0" modelName="Fixture"><CoSimulation modelIdentifier="Fixture"/><ModelVariables><Float64 name="Speed" causality="input" valueReference="9" unit="m/s"/></ModelVariables></fmiModelDescription>""");
            string before = vm.Project.ToJson();
            InspectFmu(fmuFixture);
            if (!fmuSummary.Text.Contains("FMI 3.0") || fmuPorts.Items.Count != 1 ||
                fmuPorts.Items[0] is not FmuPort { Name: "Speed", ValueReference: 9, Unit: "m/s" } ||
                vm.Project.ToJson() != before)
                throw new InvalidOperationException("The FMU preview did not show the named, typed port without changing the project.");
        }
        finally
        {
            fmuPorts.ItemsSource = null;
            fmuSummary.Text = "";
            System.IO.File.Delete(fmuFixture);
        }
        yield return "FMU metadata preview displayed the typed fixture port without project changes";
        Chain.Functions[2].Resource = "DO 1";
        Validate();
        int errors = ((List<Conflict>)conflicts.ItemsSource).Count(c => c.Severity == "Error");
        yield return $"after assigning AI function to DO 1: {errors} error(s) shown";
        if (errors == 0) throw new InvalidOperationException("Resource conflict was not detected.");
        Chain.Functions[2].Resource = "AI 1";
        Rebuild();
        yield return "conflict resolved, diagram redrawn";
        var original = Chain.Functions[2];
        string oldResource = original.Resource, oldPin = original.DevicePin;
        try
        {
            functions.SelectedItem = original; ShowProperties();
            propSimulated.IsChecked = true; propInitialModelValue.Text = "72";
            ApplyProperties(); Build();
            if (!vm.IsApplicationCurrent || !original.SimulatedIo || original.Resource != "" ||
                Math.Abs(vm.Bench.Variables.Read("ACC/SetSpeed") - 72) > 1e-8 || vm.Bench.IoRack.ConnectedChannelCount != 1)
                throw new InvalidOperationException("CFG-SIMIO-UI: simulation-only property did not initialize the model without hardware.");
            vm.Bench.Variables.Write("ACC/SetSpeed", 90); vm.Bench.Reset();
            if (Math.Abs(vm.Bench.Variables.Read("ACC/SetSpeed") - 72) > 1e-8)
                throw new InvalidOperationException("CFG-SIMIO-UI: reset did not restore initial value.");
        }
        finally
        {
            original.SimulatedIo = false; original.InitialModelValue = 0; original.Resource = oldResource; original.DevicePin = oldPin;
            Rebuild(); Build();
        }
        yield return "CFG-SIMIO-UI: simulation-only property, build, initial value and reset verified.";
    }
}
