using System.Text.Json;
using System.Text.Json.Serialization;
using Hil.Core.Bus;

namespace Hil.Core;

/// <summary>Instrument on a measurement layout (ControlDesk-style).</summary>
public sealed record InstrumentSpec(string Type, IReadOnlyList<string> Variables, string Title = "");

/// <summary>
/// One project file (*.gshil) holding the whole experiment, like a dSPACE project/experiment:
/// configuration (signal chain), bus configuration, scenarios, test sequences, layout and calibration data set.
/// </summary>
public sealed class HilProject
{
    public const int FormatVersion = 1;
    public static readonly string[] InstrumentTypes = { "Time Plotter", "Display", "Gauge", "Slider", "Check Button", "Lamp" };

    public int Version { get; set; } = FormatVersion;
    public string Name { get; set; } = "ACC virtual bench";
    public SignalChainProject Configuration { get; set; } = SignalChainProject.Default();
    public string DbcText { get; set; } = DbcDatabase.SampleDbc;
    public List<SignalMapping> BusMappings { get; set; } = VirtualCanBus.DefaultMappings().ToList();
    public bool RestbusEnabled { get; set; } = true;
    public List<ScenarioDefinition> Scenarios { get; set; } = ScenarioLibrary.BuiltIn().ToList();
    public string ActiveScenario { get; set; } = ScenarioLibrary.Default.Name;
    public List<TestSequence> Sequences { get; set; } = SequenceRunner.BuiltIn().ToList();
    public List<InstrumentSpec> Layout { get; set; } = DefaultLayout();
    public ModelParameters Calibration { get; set; } = ModelParameters.Reference;

    public static List<InstrumentSpec> DefaultLayout() => new()
    {
        new("Time Plotter", new[] { "Plant/EgoSpeed", "Environment/LeadSpeed" }, "Speeds"),
        new("Time Plotter", new[] { "Environment/Gap", "Sensor/Radar/TTC" }, "Distance and TTC"),
        new("Gauge", new[] { "Plant/EgoSpeed" }),
        new("Display", new[] { "ACC/AccelRequest" }),
        new("Display", new[] { "ACC/Mode" }),
        new("Lamp", new[] { "ACC/AebActive" }),
        new("Slider", new[] { "Environment/LeadSpeed" }),
        new("Check Button", new[] { "Environment/RadarSensorOk" }),
    };

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static HilProject FromJson(string json)
    {
        var p = JsonSerializer.Deserialize<HilProject>(json, Json) ?? throw new InvalidDataException("Empty project file.");
        if (p.Version > FormatVersion) throw new InvalidDataException($"Project format {p.Version} is newer than this application supports ({FormatVersion}).");
        p.Calibration.Validate();
        DbcDatabase.Parse(p.DbcText);
        foreach (var s in p.Scenarios) s.Validate();
        if (p.Scenarios.GroupBy(s => s.Name).Any(g => g.Count() > 1)) throw new InvalidDataException("Duplicate scenario names.");
        foreach (var i in p.Layout)
            if (!InstrumentTypes.Contains(i.Type) || i.Variables.Count == 0) throw new InvalidDataException($"Invalid instrument '{i.Type}'.");
        return p;
    }

    /// <summary>Applies configuration, bus setup, calibration and active scenario to a platform.</summary>
    public void ApplyTo(Bench bench)
    {
        bench.Bus.Load(DbcDatabase.Parse(DbcText), BusMappings);
        bench.Bus.Enabled = RestbusEnabled;
        bench.Model.Parameters = Calibration;
        bench.ApplicationName = Configuration.ApplicationName;
        bench.LoadScenario(Scenarios.FirstOrDefault(s => s.Name == ActiveScenario) ?? Scenarios.FirstOrDefault() ?? ScenarioLibrary.Default);
    }
}
