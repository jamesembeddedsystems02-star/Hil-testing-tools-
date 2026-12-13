using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hil.Core.Bus;

namespace Hil.Core;

/// <summary>Identity of the offline recipe and starting configuration, not of live bench state.</summary>
public sealed record AutomationRunEvidence(Guid RunId, DateTime StartedUtc, string SequenceSha256,
    string SetupSha256, string InitialScenario)
{
    static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));

    public static string SequenceFingerprint(TestSequence sequence) => Hash(sequence);

    public static string SetupFingerprint(IEnumerable<ScenarioDefinition> scenarios,
        ModelParameters calibration, VirtualCanBus bus, ScenarioDefinition initialScenario) => Hash(new
    {
        Schema = 1,
        Simulation.StepSeconds,
        Scenarios = scenarios.ToArray(),
        Calibration = calibration,
        InitialScenario = initialScenario,
        Dbc = bus.Database.SourceText,
        bus.Enabled,
        Mappings = bus.Mappings.ToArray(),
        Overrides = bus.Overrides.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray(),
        DisabledMessages = bus.DisabledMessages.OrderBy(x => x, StringComparer.Ordinal).ToArray()
    });

    public bool Matches(TestSequence sequence, string setupSha256) =>
        SetupSha256 == setupSha256 && SequenceSha256 == SequenceFingerprint(sequence);
}

public sealed record AutomationPhase(int Number, string Scenario, double StartInRun, double Duration, RecordingData Capture);
