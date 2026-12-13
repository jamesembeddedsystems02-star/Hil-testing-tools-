namespace Hil.Core;

/// <summary>Local virtual instrumentation only. It never writes a model variable or a hardware channel.</summary>
public sealed class VirtualRack
{
    public const int ChannelCount = 4;
    public const double MinVolts = 0, MaxVolts = 10;
    readonly double[] analog = new double[ChannelCount];
    readonly bool[] digital = new bool[ChannelCount];
    readonly int?[] analogLoop = new int?[ChannelCount];
    readonly int?[] digitalLoop = new int?[ChannelCount];
    readonly bool[] isolated = new bool[ChannelCount];
    readonly VirtualRackSource?[] sources = new VirtualRackSource?[ChannelCount];

    public VirtualRack() => Reset();

    public void Reset()
    {
        Array.Clear(analog);
        Array.Clear(digital);
        Array.Clear(isolated);
        Array.Clear(sources);
        for (int index = 0; index < ChannelCount; index++)
            analogLoop[index] = digitalLoop[index] = index;
    }

    public void SetAnalog(int channel, double volts)
    {
        int index = Index(channel);
        if (!double.IsFinite(volts) || volts < MinVolts || volts > MaxVolts)
            throw new ArgumentOutOfRangeException(nameof(volts), "Virtual analog output accepts 0 to 10 V.");
        analog[index] = volts;
        sources[index] = null;
    }

    public void SetDigital(int channel, bool high) => digital[Index(channel)] = high;
    public void RouteAnalog(int input, int? output) => analogLoop[Index(input)] = output is int value ? Index(value) : null;
    public void RouteDigital(int input, int? output) => digitalLoop[Index(input)] = output is int value ? Index(value) : null;
    public void SetInputIsolation(int input, bool active) => isolated[Index(input)] = active;

    public void MapAnalogOutput(int channel, VariableRegistry variables, string path, double low, double high)
    {
        int index = Index(channel);
        ArgumentNullException.ThrowIfNull(variables);
        if (!variables.TryGet(path, out var source) || source.Kind != VariableKind.Measurement)
            throw new ArgumentException("Select a readable model measurement.", nameof(path));
        if (!double.IsFinite(low) || !double.IsFinite(high) || !double.IsFinite(high - low) || high <= low)
            throw new ArgumentException("Scaling requires two finite values with upper > lower.");
        sources[index] = new(source.Path, source.Unit, low, high);
    }

    public VirtualRackChannel Inspect(int channel, VariableRegistry variables)
    {
        int index = Index(channel);
        double? AnalogOutput(int i)
        {
            if (sources[i] is not { } map) return analog[i];
            if (!variables.TryGet(map.Path, out var v)) return null;
            double raw = v.Read();
            if (!double.IsFinite(raw)) return null;
            return Math.Clamp((raw - map.Low) / (map.High - map.Low), 0, 1) * MaxVolts;
        }

        return new(channel, AnalogOutput(index),
            isolated[index] || analogLoop[index] is not int ao ? null : AnalogOutput(ao),
            digital[index], isolated[index] || digitalLoop[index] is not int d ? null : digital[d],
            analogLoop[index] + 1, digitalLoop[index] + 1, isolated[index], sources[index]);
    }

    static int Index(int channel) => channel is >= 1 and <= ChannelCount ? channel - 1
        : throw new ArgumentOutOfRangeException(nameof(channel), "Virtual channel must be 1 to 4.");
}

public sealed record VirtualRackSource(string Path, string Unit, double Low, double High);
public sealed record VirtualRackChannel(int Channel, double? AnalogOut, double? AnalogIn, bool DigitalOut, bool? DigitalIn,
    int? AnalogFrom, int? DigitalFrom, bool Isolated, VirtualRackSource? Source);
