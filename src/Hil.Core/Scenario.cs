using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hil.Core;

/// <summary>Lead-vehicle maneuver segment: from Start, ramp the lead speed to TargetKph at Accel m/s² (0 = jump).</summary>
public sealed record SpeedSegment(double Start, double TargetKph, double Accel)
{
    /// <summary>Optional simulated lead gap threshold. Start is the earliest allowed release time.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? StartWhenGapAtMost { get; init; }
}

/// <summary>Scenario-driven fault window. Faults: RadarInvalid (sensor reports invalid) or RadarMessageLoss (radar CAN frame not sent).</summary>
public sealed record FaultWindow(string Fault, double Start, double End);

/// <summary>
/// ModelDesk-style scenario: initial conditions (parameter set), lead maneuver, traffic fellows and fault events.
/// A scenario with no lead segments leaves the lead speed under manual (online) control.
/// </summary>
public sealed class ScenarioDefinition
{
    public const string RadarInvalid = "RadarInvalid", RadarMessageLoss = "RadarMessageLoss";
    public string Name { get; set; } = "Manual follow (default)";
    public string Description { get; set; } = "";
    public VirtualBenchConfig Initial { get; set; } = new();
    public List<SpeedSegment> LeadProfile { get; set; } = new();
    public List<TrafficObject> Traffic { get; set; } = new();
    public List<FaultWindow> Faults { get; set; } = new();
    public double Duration { get; set; } = 30;
    /// <summary>Opt-in longitudinal plant; null preserves legacy reference controller behavior.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VehicleDynamicsSettings? Dynamics { get; set; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100) throw new ArgumentException("Scenario needs a name (max 100 characters).");
        ArgumentNullException.ThrowIfNull(Initial);
        Initial.Validate();
        Dynamics?.Validate();
        if (LeadProfile == null || Traffic == null || Faults == null)
            throw new ArgumentException("Scenario is missing its lead profile, traffic, or fault list.");
        if (!double.IsFinite(Duration) || Duration <= 0 || Duration > 3600) throw new ArgumentOutOfRangeException(nameof(Duration));
        foreach (var s in LeadProfile)
        {
            if (s is null || !double.IsFinite(s.Start) || s.Start < 0 || !double.IsFinite(s.TargetKph) || s.TargetKph < 0 || s.TargetKph > 216
                || !double.IsFinite(s.Accel) || s.Accel < 0 || s.Accel > 15)
                throw new ArgumentOutOfRangeException(nameof(LeadProfile), "Segments need start ≥ 0 s, target 0–216 km/h and accel 0–15 m/s².");
            if (s.StartWhenGapAtMost is { } gap && (!double.IsFinite(gap) || gap < 0 || gap > 10000))
                throw new ArgumentOutOfRangeException(nameof(LeadProfile), "A lead-gap threshold must be within 0–10000 m.");
        }
        foreach (var f in Faults)
            if (f is null || f.Fault is not (RadarInvalid or RadarMessageLoss) || !double.IsFinite(f.Start) || !double.IsFinite(f.End) || f.Start < 0 || f.End <= f.Start)
                throw new ArgumentOutOfRangeException(nameof(Faults), "Faults need a known type and 0 ≤ start < end.");
        var names = new HashSet<string>();
        foreach (var t in Traffic)
        {
            ArgumentNullException.ThrowIfNull(t);
            t.Validate();
            if (!names.Add(t.Name)) throw new ArgumentException($"Duplicate traffic object name '{t.Name}'.");
        }
        if (Traffic.Count > 50) throw new ArgumentException("At most 50 traffic objects.");
    }

    /// <summary>Most recent eligible segment. An open-loop preview has no measured gap and omits conditional rows.</summary>
    public SpeedSegment? ActiveSegment(double t, Func<SpeedSegment, bool>? conditionMet = null)
    {
        SpeedSegment? result = null;
        foreach (var segment in LeadProfile)
            if (segment.Start <= t + 1e-9 && (result == null || segment.Start >= result.Start) &&
                (segment.StartWhenGapAtMost == null || conditionMet?.Invoke(segment) == true))
                result = segment;
        return result;
    }

    public bool FaultActive(string fault, double t) => Faults.Any(f => f.Fault == fault && t >= f.Start - 1e-9 && t < f.End - 1e-9);

    public ScenarioDefinition Clone() => FromJson(ToJson(this));

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string ToJson(ScenarioDefinition s) => JsonSerializer.Serialize(s, Json);
    public static ScenarioDefinition FromJson(string json)
    {
        var s = JsonImport.Deserialize<ScenarioDefinition>(json, Json, "Scenario file") ?? throw new InvalidDataException("Empty scenario file.");
        s.Validate();
        return s;
    }
}

/// <summary>Built-in scenario library. Every entry is exercised by the regression suite.</summary>
public static class ScenarioLibrary
{
    public static IReadOnlyList<ScenarioDefinition> BuiltIn() => new[]
    {
        new ScenarioDefinition { Name = "Manual follow (default)", Description = "Original bench: ego 80 km/h, lead 50 km/h at 40 m. Lead speed and radar validity are controlled online." },
        new ScenarioDefinition
        {
            Name = "Lead vehicle brakes", Duration = 30,
            Description = "Both at 100 km/h, 50 m apart. Lead brakes to 30 km/h at 4 m/s² from t = 5 s, then accelerates to 80 km/h from t = 15 s.",
            Initial = new(27.78, 27.78, 50, 27.78),
            LeadProfile = { new(5, 30, 4), new(15, 80, 1.5) }
        },
        new ScenarioDefinition
        {
            Name = "Stopped vehicle 50 km/h", Duration = 15,
            Description = "Ego at 50 km/h approaches a stationary vehicle 60 m ahead. Expected: stop without contact.",
            Initial = new(13.89, 0, 60, 13.89)
        },
        new ScenarioDefinition
        {
            Name = "Stopped vehicle 100 km/h", Duration = 15,
            Description = "Ego at 100 km/h, stationary vehicle 80 m ahead. Demonstrates the AEB design limit: with TTC 1.5 s and −6 m/s² only closing speeds below about 65 km/h are avoidable, so a collision is expected.",
            Initial = new(27.78, 0, 80, 27.78)
        },
        new ScenarioDefinition
        {
            Name = "Radar dropout", Duration = 15,
            Description = "Default follow scenario; the radar reports invalid between 5 s and 8 s.",
            Faults = { new(ScenarioDefinition.RadarInvalid, 5, 8) }
        },
        new ScenarioDefinition
        {
            Name = "Radar CAN message loss", Duration = 15,
            Description = "The radar ECU stops sending RDR_Object between 5 s and 8 s. The ACC detects the timeout (3 × 20 ms cycle) and substitutes 'invalid'.",
            Faults = { new(ScenarioDefinition.RadarMessageLoss, 5, 8) }
        },
        new ScenarioDefinition
        {
            Name = "Cut-in", Duration = 20,
            Description = "Ego at 100 km/h, lead 120 m ahead. A slower car (80 km/h) 25 m ahead in the left lane cuts in from t = 2 s over 3 s.",
            Initial = new(27.78, 27.78, 120, 27.78),
            Traffic = { new("Cut-in car", "Car", 25, -3.6, 22.22, 1.2, 2, 3) }
        },
        new ScenarioDefinition
        {
            Name = "Pedestrian crossing", Duration = 15,
            Description = "Ego at 50 km/h. A pedestrian 60 m ahead crosses from the left kerb at 1.4 m/s. Expected: AEB stop before the pedestrian.",
            Initial = new(13.89, 13.89, 200, 13.89),
            Traffic = { new("Pedestrian", "Pedestrian", 60, -5.5, 0, 1.4, 0, 8) }
        },
        new ScenarioDefinition
        {
            Name = "Adjacent lane overtaking", Duration = 20,
            Description = "A faster car starts 15 m behind in the left lane. It overtakes without entering the ego path. Observe it pass while ACC keeps tracking the same-lane lead.",
            Initial = new(20, 20, 80, 20),
            Traffic = { new("Passing car", "Car", -15, -3.6, 27) }
        },
        new ScenarioDefinition
        {
            Name = "Right-lane merge", Duration = 18,
            Description = "A slower car 24 m ahead moves from the right lane to the ego lane from 2 to 5 s. Watch the controller switch targets and settle behind the merger.",
            Initial = new(22.22, 22.22, 120, 22.22),
            Traffic = { new("Right merge car", "Car", 24, 3.6, 17.5, -1.2, 2, 3) }
        },
        new ScenarioDefinition
        {
            Name = "Lead cut-out to stopped vehicle", Duration = 14,
            Description = "The moving car 26 m ahead exits to the left from 2 to 5 s. Target selection switches to a stopped car 73 m ahead at reset; observe virtual AEB and clearance. This is nearest in-path selection, not an occlusion model.",
            Initial = new(16.67, 16.67, 200, 16.67),
            Traffic =
            {
                new("Moving lead", "Car", 26, 0, 16.67, -1.2, 2, 3),
                new("Stopped car", "Car", 73, 0, 0)
            }
        },
        new ScenarioDefinition
        {
            Name = "Staged pedestrian crossings", Duration = 16,
            Description = "Two pedestrians cross at different distances and times from opposite sides. Verify that the active radar target changes as each enters and clears the lane.",
            Initial = new(11.11, 11.11, 200, 11.11),
            Traffic =
            {
                new("First pedestrian", "Pedestrian", 41, -4, 0, 1.4, 0, 6),
                new("Second pedestrian", "Pedestrian", 62, 4.2, 0, -1.4, 2.4, 6)
            }
        },
        new ScenarioDefinition
        {
            Name = "Grip lab - dry road", Duration = 15,
            Description = "72 km/h approaching a stopped lead 70 m ahead. Friction-limited actuator with 0.15 s time constant and nominal dry grip 0.9. Compare with low grip.",
            Initial = new(20, 0, 70, 20), Dynamics = new(0.9, 0.15)
        },
        new ScenarioDefinition
        {
            Name = "Grip lab - low grip", Duration = 15,
            Description = "Same initial conditions as dry road. Grip 0.2 limits available deceleration; collision may occur even with AEB commanded. This is synthetic, not an NCAP test.",
            Initial = new(20, 0, 70, 20), Dynamics = new(0.2, 0.15)
        },
        new ScenarioDefinition
        {
            Name = "Queue stop and go", Duration = 24,
            Description = "Both vehicles start near 30 km/h. At 3 s the lead brakes to a stop, holds, then pulls away at 12 s. Observe ego slow to a crawl and then resume following.",
            Initial = new(8.33, 8.33, 28, 8.33),
            LeadProfile = { new(3, 0, 3), new(12, 25, 1.5) }
        },
    };

    public static ScenarioDefinition Default => BuiltIn()[0];
}
