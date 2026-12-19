using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hil.Core;

/// <summary>External device (ECU, sensor, load) with its connector pins.</summary>
public sealed class ExternalDevice
{
    public string Name { get; set; } = "";
    public List<string> Pins { get; set; } = new();
}

/// <summary>
/// I/O function block. Types follow the ConfigurationDesk function library in simplified form.
/// Direction is seen from the model: In = hardware → model, Out = model → hardware.
/// </summary>
public sealed class FunctionBlock
{
    public static readonly string[] Types = { "CAN", "Voltage In", "Voltage Out", "Digital In", "Digital Out", "PWM Out" };
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Voltage In";
    public string Direction { get; set; } = "In";
    /// <summary>Hardware resource (channel) assigned on the virtual platform, e.g. "VCAN 1" or "AI 1".</summary>
    public string Resource { get; set; } = "";
    /// <summary>External device pin wired to this function ("Device/Pin").</summary>
    public string DevicePin { get; set; } = "";
    /// <summary>Model port connected to this function.</summary>
    public string ModelPort { get; set; } = "";
    // Explicit model-only I/O: no rack or network resource is claimed.
    public bool SimulatedIo { get; set; }
    public double InitialModelValue { get; set; }
    public bool IsDigital => Type is "Digital In" or "Digital Out";
}

/// <summary>Model port block (Data Inport/Outport) exported by the behaviour model.</summary>
public sealed class ModelPort
{
    public string Name { get; set; } = "";
    public string Direction { get; set; } = "In";
    public string DataType { get; set; } = "double";
    public string Unit { get; set; } = "";
    /// <summary>Platform variable the port reads or writes.</summary>
    public string Variable { get; set; } = "";
}

public sealed record Conflict(string Severity, string Element, string Message);

public sealed record BuildResult(bool Success, string ApplicationFile, IReadOnlyList<string> Log);

/// <summary>ConfigurationDesk-style application: external device topology, function blocks, model ports and their mapping.</summary>
public sealed class SignalChainProject
{
    public string ApplicationName { get; set; } = "ACC_VirtualBench";
    public string Platform { get; set; } = "Virtual platform (VEOS-like, 20 ms task)";
    public List<ExternalDevice> Devices { get; set; } = new();
    public List<FunctionBlock> Functions { get; set; } = new();
    public List<VirtualTaskDefinition> ObserverTasks { get; set; } = new();
    public List<ModelPort> Ports { get; set; } = new();
    // One software rack; board groups enable the corresponding fixed virtual resources.
    public static readonly string[] BoardTypes = ["CAN", "Analog input", "Analog output", "Digital input", "Digital output", "PWM output"];
    public List<string> InstalledBoards { get; set; } = BoardTypes.ToList();
    public VirtualPowerConfiguration PowerSupply { get; set; } = new();
    public string ModelName { get; set; } = "ACC_Model";
    public bool StrictCanOutputRoutes { get; set; }
    public static string BoardFor(string functionType) => functionType switch
    {
        "CAN" => "CAN", "Voltage In" => "Analog input", "Voltage Out" => "Analog output",
        "Digital In" => "Digital input", "Digital Out" => "Digital output", "PWM Out" => "PWM output", _ => ""
    };
    public IReadOnlyList<string> AvailableResources(string type) => InstalledBoards.Contains(BoardFor(type)) ? Resources(type) : Array.Empty<string>();
    public string ExportVirtualTopology() => JsonSerializer.Serialize(new VirtualTopology("GlobalScalar.VirtualTopology", 1, InstalledBoards), Json);
    sealed record VirtualTopology(string Format, int Version, List<string> Boards);
    public void ImportVirtualTopology(string json)
    {
        VirtualTopology? topology;
        try { topology = JsonImport.Deserialize<VirtualTopology>(json, Json, "Topology file"); }
        catch (InvalidDataException) { throw new InvalidDataException("Not a supported Global Scalar virtual topology; dSPACE .htfx is not supported."); }
        if (topology is null || topology.Format != "GlobalScalar.VirtualTopology" || topology.Version != 1 ||
            topology.Boards is null || topology.Boards.Any(b => !BoardTypes.Contains(b)) ||
            topology.Boards.Distinct(StringComparer.Ordinal).Count() != topology.Boards.Count)
            throw new InvalidDataException("Not a supported Global Scalar virtual topology; dSPACE .htfx is not supported.");
        InstalledBoards = topology.Boards.ToList();
    }
    public static SignalChainProject Blank(string name) => new()
    {
        ApplicationName = RequireName(name), ModelName = "Virtual_Model",
        Platform = "Virtual SCALEXIO-style rack (software only)", InstalledBoards = [], StrictCanOutputRoutes = true
    };
    public static string RequireName(string value)
    {
        value = value?.Trim() ?? "";
        if (value.Length is < 1 or > 80 || value.Contains('/') || value.Any(char.IsControl))
            throw new ArgumentException("Enter a printable name of 1–80 characters without a slash.");
        return value;
    }
    public void PutDevice(ExternalDevice? old, string name, IEnumerable<string> pins)
    {
        name = RequireName(name);
        var list = pins.Select(RequireName).ToList();
        if (list.Count == 0 || list.Distinct(StringComparer.OrdinalIgnoreCase).Count() != list.Count ||
            Devices.Any(d => d != old && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Device names and pins must be unique, with at least one pin.");
        if (old is null) { Devices.Add(new() { Name = name, Pins = list }); return; }
        if (!Devices.Contains(old)) throw new ArgumentException("Device is not part of this application.");
        string prefix = old.Name + "/";
        foreach (var f in Functions.Where(f => f.DevicePin.StartsWith(prefix, StringComparison.Ordinal)))
        {
            string pin = f.DevicePin[prefix.Length..];
            f.DevicePin = list.Contains(pin) ? name + "/" + pin : "";
        }
        old.Name = name; old.Pins = list;
    }
    public void RemoveDevice(ExternalDevice device)
    {
        foreach (var f in Functions.Where(f => f.DevicePin.StartsWith(device.Name + "/", StringComparison.Ordinal))) f.DevicePin = "";
        Devices.Remove(device);
    }
    public void PutPort(ModelPort? old, ModelPort next, VariableRegistry registry)
    {
        next.Name = RequireName(next.Name);
        if (next.Direction is not ("In" or "Out") || next.DataType is not ("double" or "bool") ||
            !registry.TryGet(next.Variable, out var v) || (next.Direction == "In" && !v.Writable) ||
            Ports.Any(p => p != old && p.Name.Equals(next.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Select a unique port name, valid direction/type and compatible platform variable.");
        if (old is null) { Ports.Add(next); return; }
        int i = Ports.IndexOf(old); if (i < 0) throw new ArgumentException("Port is not in this application.");
        foreach (var f in Functions.Where(f => f.ModelPort == old.Name)) f.ModelPort = next.Name;
        Ports[i] = next;
    }
    // Graphical wiring and keyboard/context-menu wiring share this checked operation.
    public void WireModelPort(FunctionBlock function, ModelPort port, VariableRegistry registry)
    {
        if (!Functions.Contains(function) || !Ports.Contains(port)) throw new ArgumentException("Select elements from the active application.");
        if (port.Direction != function.Direction) throw new ArgumentException("Function and model port directions must match.");
        if (!registry.TryGet(port.Variable, out var variable) || (port.Direction == "In" && !variable.Writable))
            throw new ArgumentException("The model variable does not support the requested direction.");
        if (function.Type != "CAN" && port.Variable.StartsWith("IO/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A rack channel cannot connect to its own I/O variables.");
        if (port.Direction == "In" && Functions.Any(f => !ReferenceEquals(f, function) && f.Direction == "In" &&
            Ports.Any(p => p.Name == f.ModelPort && p.Variable.Equals(port.Variable, StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("This input already has a source; disconnect it first.");
        function.ModelPort = port.Name;
    }
    public void WireDevicePin(FunctionBlock function, string path)
    {
        if (!Functions.Contains(function) || !Devices.Any(d => d.Pins.Any(p => d.Name + "/" + p == path)))
            throw new ArgumentException("Select an existing external device pin and function from this application.");
        if (Functions.Any(f => !ReferenceEquals(f, function) && f.DevicePin == path && (f.Type != "CAN" || function.Type != "CAN")))
            throw new ArgumentException("This pin is already wired; disconnect the existing non-CAN connection first.");
        function.DevicePin = path;
    }
    public void RemovePort(ModelPort port)
    {
        foreach (var f in Functions.Where(f => f.ModelPort == port.Name)) f.ModelPort = "";
        Ports.Remove(port);
    }

    public static IReadOnlyList<string> Resources(string type) => type switch
    {
        "CAN" => new[] { "VCAN 1", "VCAN 2" },
        "Voltage In" => Enumerable.Range(1, 8).Select(i => $"AI {i}").ToArray(),
        "Voltage Out" => Enumerable.Range(1, 8).Select(i => $"AO {i}").ToArray(),
        "Digital In" => Enumerable.Range(1, 16).Select(i => $"DI {i}").ToArray(),
        "Digital Out" => Enumerable.Range(1, 16).Select(i => $"DO {i}").ToArray(),
        "PWM Out" => Enumerable.Range(1, 4).Select(i => $"PWM {i}").ToArray(),
        _ => Array.Empty<string>()
    };

    public static SignalChainProject Default() => new()
    {
        Devices =
        {
            new() { Name = "Radar ECU", Pins = { "CAN_H", "CAN_L", "KL30", "KL31" } },
            new() { Name = "ESP ECU", Pins = { "CAN_H", "CAN_L" } },
            new() { Name = "Driver controls", Pins = { "SetSpeed_Pot", "Main_Switch" } },
            new() { Name = "Brake lamp", Pins = { "Lamp_Plus" } },
        },
        Functions =
        {
            new() { Name = "Chassis CAN", Type = "CAN", Direction = "In", Resource = "VCAN 1", DevicePin = "Radar ECU/CAN_H", ModelPort = "RadarValid_In" },
            new() { Name = "ACC status CAN", Type = "CAN", Direction = "Out", Resource = "VCAN 2", DevicePin = "ESP ECU/CAN_H", ModelPort = "AccelRequest_Out" },
            new() { Name = "Set speed input", Type = "Voltage In", Direction = "In", Resource = "AI 1", DevicePin = "Driver controls/SetSpeed_Pot", ModelPort = "SetSpeed_In" },
            new() { Name = "AEB brake lamp", Type = "Digital Out", Direction = "Out", Resource = "DO 1", DevicePin = "Brake lamp/Lamp_Plus", ModelPort = "AebActive_Out" },
        },
        Ports =
        {
            new() { Name = "RadarValid_In", Direction = "In", DataType = "bool", Variable = "ACC/RadarValidIn" },
            new() { Name = "SetSpeed_In", Direction = "In", DataType = "double", Unit = "km/h", Variable = "ACC/SetSpeed" },
            new() { Name = "AccelRequest_Out", Direction = "Out", DataType = "double", Unit = "m/s²", Variable = "ACC/AccelRequest" },
            new() { Name = "AebActive_Out", Direction = "Out", DataType = "bool", Variable = "ACC/AebActive" },
            new() { Name = "EgoSpeed_Out", Direction = "Out", DataType = "double", Unit = "km/h", Variable = "Plant/EgoSpeed" },
        }
    };

    /// <summary>Conflict check, comparable to the ConfigurationDesk Conflicts Viewer.</summary>
    public List<Conflict> Validate(VariableRegistry? variables = null)
    {
        var c = new List<Conflict>();
        try { (PowerSupply ?? throw new ArgumentException("Missing virtual power settings.")).Validate(); }
        catch (ArgumentException ex) { c.Add(new("Error", "Virtual power supply", ex.Message)); }
        if (string.IsNullOrWhiteSpace(ApplicationName) || string.IsNullOrWhiteSpace(ModelName)) c.Add(new("Error", "Application", "Application and model names are required."));
        if (InstalledBoards is null || InstalledBoards.Any(b => !BoardTypes.Contains(b)) || InstalledBoards.Distinct().Count() != InstalledBoards.Count)
            c.Add(new("Error", "Hardware topology", "Invalid or duplicate virtual board group."));
        var pins = Devices.SelectMany(d => d.Pins.Select(p => $"{d.Name}/{p}")).ToHashSet(StringComparer.Ordinal);
        foreach (var dup in Devices.GroupBy(d => d.Name).Where(g => g.Count() > 1)) c.Add(new("Error", dup.Key, "Duplicate external device name."));
        foreach (var dup in Functions.GroupBy(f => f.Name).Where(g => g.Count() > 1)) c.Add(new("Error", dup.Key, "Duplicate function block name."));
        foreach (var dup in Ports.GroupBy(p => p.Name).Where(g => g.Count() > 1)) c.Add(new("Error", dup.Key, "Duplicate model port name."));
        foreach (var f in Functions)
        {
            if (string.IsNullOrWhiteSpace(f.Name)) c.Add(new("Error", "(unnamed)", "Function block needs a name."));
            if (!FunctionBlock.Types.Contains(f.Type)) c.Add(new("Error", f.Name, $"Unknown function type '{f.Type}'."));
            if (f.Direction is not ("In" or "Out")) c.Add(new("Error", f.Name, "Direction must be In or Out."));
            if (f.Type is "Voltage In" or "Digital In" && f.Direction != "In") c.Add(new("Error", f.Name, $"{f.Type} can only provide model inputs."));
            if (f.Type is "Voltage Out" or "Digital Out" or "PWM Out" && f.Direction != "Out") c.Add(new("Error", f.Name, $"{f.Type} can only drive outputs."));
            if (f.SimulatedIo)
            {
                if (f.Type == "CAN") c.Add(new("Error", f.Name, "Simulated I/O supports scalar analog, digital and PWM functions, not CAN."));
                if (!string.IsNullOrWhiteSpace(f.Resource) || !string.IsNullOrWhiteSpace(f.DevicePin))
                    c.Add(new("Error", f.Name, "Simulation-only I/O must not claim a hardware resource or device pin."));
                var simulatedPort = Ports.FirstOrDefault(p => p.Name == f.ModelPort);
                if (simulatedPort is null) c.Add(new("Error", f.Name, "Simulation-only I/O requires a mapped model port."));
                else if (f.Direction == "In")
                {
                    if (!double.IsFinite(f.InitialModelValue) || ((simulatedPort.DataType == "bool" || f.IsDigital) && f.InitialModelValue != 0 && f.InitialModelValue != 1))
                        c.Add(new("Error", f.Name, "Initial model value must be finite (0 or 1 for Boolean/digital input)."));
                    if (variables != null && variables.TryGet(simulatedPort.Variable, out var input) &&
                        (input.Kind != VariableKind.Input || !input.Writable || f.InitialModelValue < input.Min || f.InitialModelValue > input.Max))
                        c.Add(new("Error", f.Name, $"Simulation-only input requires a writable model input and initial value in {input.Min}..{input.Max} {input.Unit}."));
                }
                c.Add(new("Info", f.Name, "Simulation-only I/O: input initialized at reset in model units; output measurable, no physical channel."));
                if (f.Direction == "In" && simulatedPort != null && simulatedPort.Variable.Equals(Bench.RadarValidityInput, StringComparison.OrdinalIgnoreCase))
                    c.Add(new("Info", f.Name, "Simulated radar command is gated by scenario sensor validity; sensor faults take precedence and clear restores the command."));
            }
            else if (string.IsNullOrWhiteSpace(f.Resource)) c.Add(new("Error", f.Name, "No hardware resource assigned."));
            else if (InstalledBoards is null || !AvailableResources(f.Type).Contains(f.Resource)) c.Add(new("Error", f.Name, $"Resource '{f.Resource}' is not available for {f.Type}."));
            if (string.IsNullOrWhiteSpace(f.DevicePin) && !f.SimulatedIo) c.Add(new("Warning", f.Name, "Not connected to an external device pin."));
            else if (!string.IsNullOrWhiteSpace(f.DevicePin) && !pins.Contains(f.DevicePin)) c.Add(new("Error", f.Name, $"Device pin '{f.DevicePin}' does not exist."));
            if (string.IsNullOrWhiteSpace(f.ModelPort)) c.Add(new("Warning", f.Name, "Not mapped to a model port."));
            else
            {
                var port = Ports.FirstOrDefault(p => p.Name == f.ModelPort);
                if (port is null) c.Add(new("Error", f.Name, $"Model port '{f.ModelPort}' does not exist."));
                else
                {
                    if (f.Type != "CAN" && port.Variable.StartsWith("IO/", StringComparison.OrdinalIgnoreCase))
                        c.Add(new("Error", f.Name, "A virtual I/O channel cannot be wired back to its own rack variables."));
                    if (port.Direction != f.Direction) c.Add(new("Error", f.Name, $"Direction mismatch: function is {f.Direction}, model port {port.Name} is {port.Direction}."));
                    if (f.IsDigital && port.DataType != "bool") c.Add(new("Warning", f.Name, $"Digital function mapped to {port.DataType} port {port.Name}; values are thresholded at 0.5."));
                    if (!f.IsDigital && f.Type != "CAN" && port.DataType == "bool") c.Add(new("Warning", f.Name, $"Analog function mapped to bool port {port.Name}."));
                }
            }
        }
        foreach (var g in Functions.Where(f => !string.IsNullOrWhiteSpace(f.Resource)).GroupBy(f => f.Resource).Where(g => g.Count() > 1))
            if (!g.All(f => f.Type == "CAN")) c.Add(new("Error", g.Key, $"Hardware resource used by several functions: {string.Join(", ", g.Select(f => f.Name))}."));
        foreach (var group in Functions.Where(f => f.Direction == "In" &&
            (f.SimulatedIo || !string.IsNullOrWhiteSpace(f.DevicePin) || (f.Type == "CAN" && !StrictCanOutputRoutes))).Select(f => Ports.FirstOrDefault(p => p.Name == f.ModelPort))
            .Where(p => p is not null).GroupBy(p => p!.Variable, StringComparer.OrdinalIgnoreCase))
            if (group.Count() > 1) c.Add(new("Error", group.Key, "Several virtual input routes drive the same model variable."));
        foreach (var g in Functions.Where(f => !string.IsNullOrWhiteSpace(f.DevicePin)).GroupBy(f => f.DevicePin).Where(g => g.Count() > 1))
            if (!g.All(f => f.Type == "CAN")) c.Add(new("Error", g.Key, "External pin is wired to multiple non-CAN or mixed functions."));
        foreach (var p in Ports)
        {
            var drivers = Functions.Where(f => f.ModelPort == p.Name).ToList();
            if (p.Direction == "In" && drivers.Count == 0) c.Add(new("Warning", p.Name, "Model input is not driven by any function block (keeps its default value)."));
            if (p.Direction == "In" && drivers.Count > 1) c.Add(new("Error", p.Name, "Model input is driven by more than one function block."));
            if (p.Direction == "Out" && drivers.Count == 0) c.Add(new("Info", p.Name, "Model output is not connected to hardware (still measurable)."));
            if (variables != null && !variables.Contains(p.Variable)) c.Add(new("Error", p.Name, $"Model variable '{p.Variable}' does not exist."));
            else if (variables != null && p.Direction == "In" && !variables[p.Variable].Writable) c.Add(new("Error", p.Name, $"Model variable '{p.Variable}' is read-only."));
        }
        return c;
    }

    /// <summary>Builds the virtual real-time application description. Fails when the conflict list has errors.</summary>
    public BuildResult Build(VariableRegistry variables)
    {
        var log = new List<string> { $"Build started {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}", $"Application: {ApplicationName}", $"Platform: {Platform}" };
        var conflicts = Validate(variables);
        VirtualTaskSchedule? schedule = null;
        try { schedule = new VirtualTaskSchedule(ObserverTasks, variables); }
        catch (ArgumentException ex) { conflicts.Add(new("Error", "Virtual observer tasks", ex.Message)); }
        foreach (var x in conflicts) log.Add($"{x.Severity}: {x.Element}: {x.Message}");
        int errors = conflicts.Count(x => x.Severity == "Error");
        if (errors > 0)
        {
            log.Add($"Build failed: {errors} error(s). Resolve the conflicts and build again.");
            return new(false, "", log);
        }
        log.Add($"Validated the virtual bindings for {Functions.Count} function block(s) and {Ports.Count} model port(s); no hardware I/O code generated.");
        log.Add($"Virtual power source: {(PowerSupply.Enabled ? "enabled" : "manual inputs")} · nominal {PowerSupply.NominalVoltage:G} V · crank {PowerSupply.CrankVoltage:G} V; software only.");
        log.Add("Plant configuration: fixed 20 ms (model step, bus cycle, recorder).");
        log.Add("Observer release forecast [0,1000 ms): independent read-only sample callbacks on held plant state; no sub-step plant execution or hardware timing guarantee.");
        foreach (var task in schedule!.Summarize(1000))
            log.Add($"Observer {task.Name}: {task.PeriodMs} ms period, {task.OffsetMs} ms offset, {task.Releases} releases, first {task.FirstMs?.ToString() ?? "—"} ms, last {task.LastMs?.ToString() ?? "—"} ms.");
        log.Add($"Build finished: {ApplicationName}.rta (virtual) — {conflicts.Count(x => x.Severity == "Warning")} warning(s).");
        return new(true, ApplicationName + ".rta", log);
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static SignalChainProject FromJson(string json) => JsonImport.Deserialize<SignalChainProject>(json, Json, "Configuration") ?? throw new InvalidDataException("Empty configuration.");

    /// <summary>Text description of the built application (written next to the project on build).</summary>
    public string ExportWiringList(VariableRegistry variables)
    {
        var conflicts = Validate(variables);
        if (conflicts.Any(c => c.Severity == "Error"))
            throw new InvalidOperationException("Resolve configuration conflicts before exporting the wiring list.");
        // All user-supplied text is quoted and spreadsheet formula prefixes neutralized.
        static string Cell(string value)
        {
            if (value.Length > 0 && ("=+-@".Contains(value.TrimStart().FirstOrDefault()) || char.IsControl(value[0])))
                value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        var csv = new StringBuilder();
        void Row(params string[] fields) => csv.AppendLine(string.Join(",", fields.Select(Cell)));
        Row("Application", "Model", "Connection status", "Device", "Pin", "Function", "Type", "Direction (model)", "Virtual resource", "Model port", "Platform variable", "Unit", "Initial model input");
        foreach (var function in Functions)
        {
            var port = Ports.FirstOrDefault(p => p.Name == function.ModelPort);
            var device = Devices.FirstOrDefault(d => d.Pins.Any(pin => d.Name + "/" + pin == function.DevicePin));
            string pin = device is null ? "" : device.Pins.Single(p => device.Name + "/" + p == function.DevicePin);
            string status = function.SimulatedIo ? "Simulation only" : device is null || port is null ? "Incomplete mapping" : "Mapped";
            string initial = function.SimulatedIo && function.Direction == "In" ? function.InitialModelValue.ToString("R", CultureInfo.InvariantCulture) : "";
            Row(ApplicationName, ModelName, status, device?.Name ?? "", pin, function.Name, function.Type, function.Direction,
                function.Resource, port?.Name ?? "", port?.Variable ?? "", port?.Unit ?? "", initial);
        }
        foreach (var device in Devices)
            foreach (var pin in device.Pins)
                if (!Functions.Any(f => f.DevicePin == device.Name + "/" + pin))
                    Row(ApplicationName, ModelName, "Unassigned pin", device.Name, pin, "", "", "", "", "", "", "", "");
        foreach (var port in Ports.Where(p => !Functions.Any(f => f.ModelPort == p.Name)))
            Row(ApplicationName, ModelName, "Unassigned model port", "", "", "", "", port.Direction, "", port.Name, port.Variable, port.Unit, "");
        return csv.ToString();
    }

    public string ApplicationDescription()
    {
        var b = new StringBuilder();
        b.AppendLine($"# {ApplicationName}.rta — virtual real-time application description");
        b.AppendLine($"platform: {Platform}");
        b.AppendLine($"model: {ModelName}");
        b.AppendLine("virtual_boards: " + string.Join(", ", InstalledBoards));
        b.AppendLine($"virtual_power: enabled={PowerSupply.Enabled}, nominal={PowerSupply.NominalVoltage.ToString(CultureInfo.InvariantCulture)} V, crank={PowerSupply.CrankVoltage.ToString(CultureInfo.InvariantCulture)} V, ignition={PowerSupply.Ignition}, ground={PowerSupply.GroundConnected}");
        b.AppendLine("virtual_observer_tasks (no sub-step plant execution):");
        foreach (var task in new VirtualTaskSchedule(ObserverTasks).Summarize(1000))
            b.AppendLine($"  - {task.Name}: period {task.PeriodMs} ms; offset {task.OffsetMs} ms; priority {task.Priority}; monitor {task.MonitorVariable}");
        b.AppendLine("io:");
        foreach (var f in Functions)
            b.AppendLine($"  - {f.Name}: {f.Type} {f.Direction} on {(f.SimulatedIo ? "simulation only" : f.Resource)}; device {f.DevicePin}; model port {f.ModelPort}" + (f.SimulatedIo && f.Direction == "In" ? $"; initial model value {f.InitialModelValue.ToString(CultureInfo.InvariantCulture)}" : ""));
        return b.ToString();
    }
}
