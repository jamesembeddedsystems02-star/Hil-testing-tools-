using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hil.Core;

/// <summary>Metadata for the virtual model only. No entry has a usable ECU address.</summary>
public static class VirtualA2l
{
    static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    public static void Write(string path, VariableRegistry registry) => File.WriteAllText(path, Describe(registry), Utf8Bom);

    public static string Describe(VariableRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var variables = registry.All.OrderBy(v => v.Path, StringComparer.Ordinal).ToArray();
        var units = variables.Select(v => v.Unit).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select((unit, index) => (unit, name: $"Convert_{index + 1}"))
            .ToDictionary(x => x.unit, x => x.name, StringComparer.Ordinal);
        var output = new StringBuilder();
        output.AppendLine("ASAP2_VERSION 1 71");
        output.AppendLine("/* Metadata only. CHARACTERISTIC address 0x0 is a required-field placeholder, not an ECU address. */");
        output.AppendLine("/begin PROJECT GlobalScalarVirtual \"Virtual HIL registry, no ECU backing\"");
        output.AppendLine("  /begin MODULE VirtualBench \"Metadata only; never use for ECU access\"");
        foreach (var (unit, name) in units)
            output.AppendLine($"    /begin COMPU_METHOD {name} \"Physical values already scaled\" IDENTICAL \"%24.12\" {Quote(unit)} /end COMPU_METHOD");
        if (variables.Any(v => v.Kind == VariableKind.Parameter))
        {
            output.AppendLine("    /begin RECORD_LAYOUT VirtualDouble");
            output.AppendLine("      FNC_VALUES 1 FLOAT64_IEEE ROW_DIR DIRECT");
            output.AppendLine("    /end RECORD_LAYOUT");
        }
        foreach (var variable in variables)
        {
            if (!double.IsFinite(variable.Min) || !double.IsFinite(variable.Max) || variable.Min > variable.Max)
                throw new InvalidDataException($"Cannot export invalid range for '{variable.Path}'.");
            // Restricted ASAP2 identifiers. The long identifier retains the readable model path.
            string name = "Var_" + Convert.ToHexString(SHA256.HashData(Utf8Bom.GetBytes(variable.Path)));
            string description = Quote($"{variable.Path} ({variable.Kind}, virtual only): {variable.Description}");
            string range = Number(variable.Min) + " " + Number(variable.Max);
            string conversion = units[variable.Unit];
            if (variable.Kind == VariableKind.Parameter)
            {
                output.AppendLine($"    /begin CHARACTERISTIC {name} {description} VALUE 0x0 VirtualDouble 0 {conversion} {range}");
                output.AppendLine("      READ_ONLY");
                output.AppendLine("    /end CHARACTERISTIC");
            }
            else
            {
                output.AppendLine($"    /begin MEASUREMENT {name} {description} FLOAT64_IEEE {conversion} 0 0 {range}");
                output.AppendLine("    /end MEASUREMENT");
            }
        }
        output.AppendLine("  /end MODULE");
        output.AppendLine("/end PROJECT");
        return output.ToString().ReplaceLineEndings("\n");
    }

    static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    static string Quote(string value)
    {
        if (value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new InvalidDataException("A2L text contains an unsupported control character.");
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"")
            .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";
    }
}
