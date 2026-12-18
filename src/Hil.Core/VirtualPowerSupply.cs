namespace Hil.Core;

/// <summary>Initial settings of an opt-in software-only low-voltage supply. Not an electrical circuit model.</summary>
public sealed record VirtualPowerConfiguration
{
    public bool Enabled { get; init; }
    public double NominalVoltage { get; init; } = 13.5;
    public double CrankVoltage { get; init; } = 7;
    public bool Ignition { get; init; } = true;
    public bool GroundConnected { get; init; } = true;
    public void Validate()
    {
        if (!double.IsFinite(NominalVoltage) || NominalVoltage is < 0 or > 18 ||
            !double.IsFinite(CrankVoltage) || CrankVoltage is < 0 or > 18 || CrankVoltage > NominalVoltage)
            throw new ArgumentException("Power voltages must be finite, 0–18 V, and crank voltage must not exceed nominal voltage.");
    }
}

/// <summary>Commands applied before the next fixed plant step. KL30 is independent of KL15;
/// a disconnected KL31 is modeled as loss of ECU supply, not open-circuit current.</summary>
public sealed class VirtualPowerSupply
{
    VirtualPowerConfiguration configuration = new();
    bool enabled, ignition, ground, crank, active;
    double nominal, crankVoltage, previousVoltage, previousIgnition, kl30, kl15;
    public bool Active => active;
    internal void Configure(VirtualPowerConfiguration next) { next.Validate(); configuration = next; }
    internal void Reset()
    {
        enabled = configuration.Enabled; ignition = configuration.Ignition; ground = configuration.GroundConnected;
        nominal = configuration.NominalVoltage; crankVoltage = configuration.CrankVoltage;
        crank = active = false; kl30 = kl15 = 0;
    }

    public void Register(VariableRegistry registry)
    {
        const string prefix = "Power/";
        void Switch(string name, string description, Func<bool> get, Action<bool> set) =>
            registry.Add(new(prefix + name, "-", VariableKind.Input, 0, 1, description,
                () => get() ? 1 : 0, v => { if (v is not (0 or 1)) throw new ArgumentException("Switch requires 0 or 1."); set(v == 1); }));
        void Voltage(string name, string description, Func<double> get, Action<double> set) =>
            registry.Add(new(prefix + name, "V", VariableKind.Input, 0, 18, description, get, set));
        Switch("Enable", "Opt-in: drive virtual vehicle supply and ignition", () => enabled, v => enabled = v);
        Switch("Ignition", "KL15 command; does not disconnect KL30", () => ignition, v => ignition = v);
        Switch("GroundConnected", "KL31 continuity, 0 models loss of ECU supply", () => ground, v => ground = v);
        Switch("Crank", "Hold crank dip until cleared; next plant step", () => crank, v => crank = v);
        Voltage("NominalVoltage", "KL30 command, 0–18 V", () => nominal, v => nominal = v);
        Voltage("CrankVoltage", "Crank dip command, limited by nominal voltage", () => crankVoltage, v => crankVoltage = v);
        registry.Add(new(prefix + "Active", "-", VariableKind.Measurement, 0, 1, "Power source currently applied", () => active ? 1 : 0));
        registry.Add(new(prefix + "KL30", "V", VariableKind.Measurement, 0, 18, "Applied effective supply relative to connected return; zero when inactive", () => kl30));
        registry.Add(new(prefix + "KL15", "V", VariableKind.Measurement, 0, 18, "Applied switched supply; zero when inactive or ignition off", () => kl15));
    }

    internal void Release(VariableRegistry registry) { enabled = false; Apply(registry, (_, _, _) => { }); }

    internal void Apply(VariableRegistry registry, Action<string, string, double> journal)
    {
        const string voltagePath = "Vehicle/Input/SupplyVoltage", ignitionPath = "Vehicle/Input/Ignition";
        void Drive(string path, double value)
        {
            if (registry.Read(path) != value) registry.Write(path, value);
        }
        if (!enabled)
        {
            if (active)
            {
                Drive(voltagePath, previousVoltage); Drive(ignitionPath, previousIgnition);
                journal("PowerSourceReleased", "Power/Active", 0);
            }
            active = false; kl30 = kl15 = 0;
            return;
        }
        bool starting = !active;
        if (starting)
        {
            previousVoltage = registry.Read(voltagePath); previousIgnition = registry.Read(ignitionPath);
            journal("PowerSourceEnabled", "Power/Active", 1);
        }
        double next30 = ground ? (crank ? Math.Min(nominal, crankVoltage) : nominal) : 0;
        double next15 = ignition ? next30 : 0;
        if (starting || next30 != kl30) journal("PowerVoltageChanged", "Power/KL30", next30);
        if (starting || next15 != kl15) journal("PowerVoltageChanged", "Power/KL15", next15);
        Drive(voltagePath, next30);
        Drive(ignitionPath, ignition && ground && next30 > 0 ? 1 : 0);
        active = true; kl30 = next30; kl15 = next15;
    }
}
