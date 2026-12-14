using System.Globalization;

namespace Hil.Core;

public enum VariableKind { Measurement, Input, Parameter }

/// <summary>
/// One model variable as exposed to tools, similar to an entry of a dSPACE variable description
/// accessed through an ASAM XIL MAPort (read/write by path).
/// </summary>
public sealed class Variable(string path, string unit, VariableKind kind, double min, double max, string description,
    Func<double> read, Action<double>? write = null, Func<double>? evidenceRead = null)
{
    public string Path { get; } = path;
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public string Group => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";
    public string Unit { get; } = unit;
    public VariableKind Kind { get; } = kind;
    public double Min { get; } = min;
    public double Max { get; } = max;
    public string Description { get; } = description;
    public bool Writable => write != null;
    public double Read() => read();
    // Calculated variables preserve the legacy numeric display fallback but expose raw validity for evidence.
    public double ReadForEvidence() => evidenceRead is null ? read() : evidenceRead();
    public double ReadChecked()
    {
        double value = ReadForEvidence();
        if (!double.IsFinite(value)) throw new InvalidOperationException($"Invalid calculated or non-finite value: {Path}. Guard the expression or test its validity explicitly.");
        return value;
    }

    public void Write(double value)
    {
        if (write == null) throw new InvalidOperationException($"{Path} is read-only.");
        if (!double.IsFinite(value) || value < Min || value > Max)
            throw new ArgumentOutOfRangeException(Path, value, $"{Path} accepts {Min.ToString(CultureInfo.InvariantCulture)}..{Max.ToString(CultureInfo.InvariantCulture)} {Unit}.");
        write(value);
    }

    public override string ToString() => $"{Path} [{Unit}]";
}

/// <summary>Model access port: lookup, read and write of named variables of one bench.</summary>
public sealed class VariableRegistry
{
    readonly Dictionary<string, Variable> byPath = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Variable> ordered = new();

    public IReadOnlyList<Variable> All => ordered;
    /// <summary>Raised only after a successful write through the registry.</summary>
    public event Action<Variable, double>? Written;
    public bool Contains(string path) => byPath.ContainsKey(path);
    public Variable this[string path] => byPath.TryGetValue(path, out var v) ? v : throw new KeyNotFoundException($"Unknown variable '{path}'.");
    public bool TryGet(string path, out Variable variable) => byPath.TryGetValue(path, out variable!);
    public double Read(string path) => this[path].Read();
    public void Write(string path, double value)
    {
        var variable = this[path];
        variable.Write(value);
        Written?.Invoke(variable, value);
    }

    /// <summary>Removes a variable (used when calculated variables are redefined). Returns false if absent.</summary>
    public bool Remove(string path)
    {
        if (!byPath.Remove(path, out var v)) return false;
        ordered.Remove(v);
        return true;
    }

    public void Add(Variable v)
    {
        if (!byPath.TryAdd(v.Path, v)) throw new ArgumentException($"Duplicate variable '{v.Path}'.");
        ordered.Add(v);
    }

    /// <summary>Mode codes used by the Mode variable: 0 Ready, 1 ACC, 2 AEB, 3 Radar unavailable, 4 Collision.</summary>
    public static double ModeCode(string mode) => mode switch
    {
        Simulation.ModeAcc => 1, Simulation.ModeAeb => 2, Simulation.ModeRadarLost => 3, Simulation.ModeCollision => 4, _ => 0
    };

    public static string ModeName(double code) => (int)Math.Round(code) switch
    {
        1 => Simulation.ModeAcc, 2 => Simulation.ModeAeb, 3 => Simulation.ModeRadarLost, 4 => Simulation.ModeCollision, _ => Simulation.ModeReady
    };
}
