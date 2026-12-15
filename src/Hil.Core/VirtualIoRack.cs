namespace Hil.Core;

public enum VirtualPinFault { None, OpenCircuit, ShortToGround, ShortToSupply }

/// <summary>Software-only channels. Analog uses a nominal 0–5 V teaching
/// range, digital 0/1, PWM duty 0–100%. No electrical hardware is driven.</summary>
public sealed class VirtualIoRack
{
    sealed class Channel(string name, string type, bool input, double fullScale)
    {
        public string Name { get; } = name;
        public string Type { get; } = type;
        public bool Input { get; } = input;
        public double FullScale { get; } = fullScale;
        public Variable? Model;
        public bool Override, RestoreInput;
        public double PreFaultValue;
        public double Stimulus, Effective;
        public VirtualPinFault Fault;
    }
    readonly List<Channel> channels = [];
    public int ConnectedChannelCount => channels.Count(ch => ch.Model is not null);
    public VirtualIoRack()
    {
        foreach (var type in new[] { "Voltage In", "Voltage Out", "Digital In", "Digital Out", "PWM Out" })
            foreach (var resource in SignalChainProject.Resources(type))
                channels.Add(new(resource, type, type.EndsWith(" In", StringComparison.Ordinal),
                    type.StartsWith("Voltage", StringComparison.Ordinal) ? 5 : type == "PWM Out" ? 100 : 1));
    }

    public void Register(VariableRegistry registry)
    {
        foreach (var ch in channels)
        {
            string path = "IO/" + ch.Name.Replace(" ", "");
            string unit = ch.FullScale == 5 ? "V" : ch.FullScale == 100 ? "%" : "-";
            registry.Add(new(path + "/Connected", "-", VariableKind.Measurement, 0, 1,
                "Compiled non-CAN route is connected", () => ch.Model is null ? 0 : 1));
            registry.Add(new(path + "/Value", unit, VariableKind.Measurement, 0, ch.FullScale,
                "Effective virtual pin value after modeled fault", () => ch.Effective));
            registry.Add(new(path + "/Fault", "-", VariableKind.Input, 0, 3,
                "Virtual FIU: 0 none, 1 open, 2 ground, 3 supply", () => (int)ch.Fault,
                v =>
                {
                    if (v != Math.Truncate(v)) throw new ArgumentException("Fault must be an integer 0..3.");
                    var next = (VirtualPinFault)(int)v;
                    if (ch.Input && ch.Model is { } model)
                    {
                        if (ch.Fault == VirtualPinFault.None && next != VirtualPinFault.None)
                        {
                            ch.PreFaultValue = model.Read();
                            ch.RestoreInput = false;
                        }
                        else if (ch.Fault != VirtualPinFault.None && next == VirtualPinFault.None)
                            ch.RestoreInput = true;
                    }
                    ch.Fault = next;
                }));
            if (ch.Input)
            {
                registry.Add(new(path + "/Override", "-", VariableKind.Input, 0, 1,
                    "1 drives model from pin stimulus; 0 observes existing model input", () => ch.Override ? 1 : 0,
                    v => ch.Override = v >= 0.5));
                registry.Add(new(path + "/Stimulus", unit, VariableKind.Input, 0, ch.FullScale,
                    "Virtual external sensor stimulus", () => ch.Stimulus, v => ch.Stimulus = v));
            }
        }
    }

    internal void Compile(SignalChainProject chain, VariableRegistry registry)
    {
        foreach (var ch in channels)
        {
            var f = chain.Functions.FirstOrDefault(f => f.Resource == ch.Name &&
                f.Type == ch.Type && !string.IsNullOrWhiteSpace(f.DevicePin));
            var port = f is null ? null : chain.Ports.FirstOrDefault(p => p.Name == f.ModelPort);
            ch.Model = port is null ? null : registry[port.Variable];
        }
        Reset();
    }

    // Calculated definitions replace registry objects; keep compiled routes bound to the current path.
    internal void RefreshModelBindings(VariableRegistry registry)
    {
        foreach (var ch in channels)
            if (ch.Model is { } old && CalculatedVariableDefinition.IsManagedPath(old.Path))
                ch.Model = registry.TryGet(old.Path, out var current) ? current : null;
    }

    internal void Unload()
    {
        foreach (var ch in channels) ch.Model = null;
        Reset();
    }

    internal void Reset()
    {
        foreach (var ch in channels)
        {
            ch.Override = false;
            ch.RestoreInput = false;
            ch.Fault = VirtualPinFault.None;
            ch.Effective = Encode(ch);
            ch.Stimulus = double.IsFinite(ch.Effective) ? ch.Effective : 0;
        }
    }

    static double Encode(Channel ch)
    {
        if (ch.Model is not { } model) return 0;
        double span = model.Max - model.Min;
        double raw = model.ReadForEvidence();
        if (!double.IsFinite(raw)) return double.NaN;
        double normalized = span > 0 ? Math.Clamp((raw - model.Min) / span, 0, 1) : 0;
        return ch.FullScale == 1 ? (normalized >= .5 ? 1 : 0) : normalized * ch.FullScale;
    }

    // Invalid model evidence must never be disguised by a nominal fault voltage.
    static double Faulted(Channel ch, double value) => !double.IsFinite(value) ? double.NaN : ch.Fault switch
    {
        VirtualPinFault.OpenCircuit or VirtualPinFault.ShortToGround => 0,
        VirtualPinFault.ShortToSupply => ch.FullScale,
        _ => value
    };

    internal void ApplyInputs()
    {
        foreach (var ch in channels)
        {
            if (!ch.Input) continue;
            if (ch.Model is not { } model) { ch.Effective = 0; continue; }
            if (ch.RestoreInput)
            {
                if (!ch.Override) model.Write(ch.PreFaultValue);
                ch.RestoreInput = false;
            }
            double pin = ch.Override ? ch.Stimulus : Encode(ch);
            if (ch.FullScale == 1 && double.IsFinite(pin)) pin = pin >= .5 ? 1 : 0;
            ch.Effective = Faulted(ch, pin);
            if (double.IsFinite(ch.Effective) && (ch.Override || ch.Fault != VirtualPinFault.None))
                model.Write(model.Min + (model.Max - model.Min) * ch.Effective / ch.FullScale);
        }
    }

    internal void SampleOutputs()
    {
        foreach (var ch in channels)
            if (!ch.Input) ch.Effective = ch.Model is null ? 0 : Faulted(ch, Encode(ch));
    }
}
