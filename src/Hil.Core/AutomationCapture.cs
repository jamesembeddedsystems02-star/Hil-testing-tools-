namespace Hil.Core;

/// <summary>Optional recorder armed independently at the start of every offline scenario phase.</summary>
public sealed record AutomationCapture(string[] Channels, RecorderTrigger Start, RecorderTrigger? Stop = null,
    int Downsample = 1, double PreTrigger = 0, double StopAfter = 0)
{
    public const int MaxChannels = 16;

    public void ValidateShape()
    {
        if (Channels is null || Channels.Length is < 1 or > MaxChannels || Channels.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException($"Triggered capture needs 1–{MaxChannels} channel paths or aliases.");
        if (Downsample is < 1 or > 1000 || !double.IsFinite(PreTrigger) || PreTrigger is < 0 or > 60
            || !double.IsFinite(StopAfter) || StopAfter is < 0 or > 3600)
            throw new ArgumentException("Triggered capture requires raster steps 1–1000, pre-trigger 0–60 s and duration 0–3600 s.");
        void Validate(RecorderTrigger t)
        {
            if (string.IsNullOrWhiteSpace(t.Variable) || !SequenceRunner.Operators.Contains(t.Operator)
                || !double.IsFinite(t.Value) || !Enum.IsDefined(t.Mode))
                throw new ArgumentException("Invalid triggered capture condition.");
        }
        Validate(Start ?? throw new ArgumentException("Triggered capture requires a start condition."));
        if (Stop is not null) Validate(Stop);
    }

    public Recorder MakeRecorder(VariableRegistry registry, Func<double> clock, IReadOnlyDictionary<string, string> aliases)
    {
        ValidateShape();
        string Path(string raw) => AutomationVariableAliases.Resolve(raw, aliases) is { } path && registry.TryGet(path, out var v)
            ? v.Path : throw new ArgumentException($"Unknown triggered capture variable '{raw}'.");
        RecorderTrigger Resolve(RecorderTrigger t) => t with { Variable = Path(t.Variable) };
        var recorder = new Recorder(registry, clock)
        {
            Trigger = Resolve(Start), StopTrigger = Stop is null ? null : Resolve(Stop),
            Downsample = Downsample, PreTrigger = PreTrigger, StopAfter = StopAfter
        };
        recorder.Channels.Clear();
        recorder.Channels.AddRange(Channels.Select(Path).Distinct(StringComparer.OrdinalIgnoreCase));
        return recorder;
    }
}

public sealed record AutomationCaptureResult(int Phase, AutomationCapture Settings,
    string Status, double? StartTime, double? StopTime, RecordingData? Data);
