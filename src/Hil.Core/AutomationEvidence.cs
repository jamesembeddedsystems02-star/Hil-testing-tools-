using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hil.Core.Bus;

namespace Hil.Core;

/// <summary>Identity of the offline recipe and starting configuration, not of live bench state.</summary>
public sealed record AutomationRunEvidence(Guid RunId, DateTime StartedUtc, string SequenceSha256,
    string SetupSha256, string InitialScenario)
{
    public required AutomationBusManipulation BusManipulation { get; init; }
    public IReadOnlyList<KeyValuePair<string, string>> VariableAliases { get; init; } = Array.Empty<KeyValuePair<string, string>>();

    public IReadOnlyList<string> EcusUnderTest { get; init; } = Array.Empty<string>();

    static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));

    public static string SequenceFingerprint(TestSequence sequence) => Hash(sequence);

    public static string SetupFingerprint(IEnumerable<ScenarioDefinition> scenarios,
        ModelParameters calibration, VirtualCanBus bus, ScenarioDefinition initialScenario,
        bool includeLiveBusManipulations = false, IReadOnlyDictionary<string, string>? variableAliases = null,
        IReadOnlyList<CalculatedVariableDefinition>? calculatedVariables = null) => Hash(new
    {
        Schema = 7,
        CalculatedVariables = calculatedVariables?.ToArray() ?? Array.Empty<CalculatedVariableDefinition>(),
        VariableAliases = AutomationVariableAliases.Snapshot(variableAliases),
        Simulation.StepSeconds,
        Scenarios = scenarios.ToArray(),
        Calibration = calibration,
        InitialScenario = initialScenario,
        Dbc = bus.Database.SourceText,
        bus.Enabled,
        Mappings = bus.Mappings.ToArray(),
        AliveCounters = bus.ConfiguredAliveCounters()?.OrderBy(c => c.Signal, StringComparer.Ordinal).ToArray(),
        EcusUnderTest = bus.EcusUnderTest.Order(StringComparer.Ordinal).ToArray(),
        PendingMappings = bus.PendingMappings.ToArray(),
        IncludeLiveBusManipulations = includeLiveBusManipulations,
        Overrides = includeLiveBusManipulations && bus.Enabled ? bus.Overrides.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray()
            : Array.Empty<KeyValuePair<string, double>>(),
        DisabledMessages = includeLiveBusManipulations && bus.Enabled ? bus.DisabledMessages.OrderBy(x => x, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>()
    });

    public bool Matches(TestSequence sequence, string setupSha256) =>
        SetupSha256 == setupSha256 && SequenceSha256 == SequenceFingerprint(sequence);
}

/// <summary>Snapshot of the live manipulations observed at run start, with their inclusion policy.</summary>
public sealed record AutomationBusManipulation(bool Requested, bool RestbusEnabled,
    IReadOnlyList<KeyValuePair<string, double>> Overrides, IReadOnlyList<string> DisabledMessages)
{
    public static AutomationBusManipulation Capture(VirtualCanBus bus, bool requested) => new(
        requested, bus.Enabled, bus.Overrides.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray(),
        bus.DisabledMessages.OrderBy(x => x, StringComparer.Ordinal).ToArray());

    public bool Applied => Requested && RestbusEnabled;

    public string Describe()
    {
        string policy = Applied ? "included by opt-in" : Requested ? "ignored (restbus off)" : "ignored (baseline)";
        string overrides = Overrides.Count == 0 ? "none" : string.Join(", ",
            Overrides.Select(x => x.Key + "=" + x.Value.ToString("R", CultureInfo.InvariantCulture)));
        string disabled = DisabledMessages.Count == 0 ? "none" : string.Join(", ", DisabledMessages);
        return $"Restbus {(RestbusEnabled ? "on" : "off")}; live manipulations {policy}; " +
            $"signal overrides at start: {overrides}; disabled messages at start: {disabled}.";
    }
}

public sealed record AutomationPhase(int Number, string Scenario, double StartInRun, double Duration, RecordingData Capture);
