using System.Globalization;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddVirtualA2lTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("A2L-001", "Virtual descriptions export every registry entry without usable ECU addresses", () =>
        {
            var variables = new Bench().Variables;
            var text = VirtualA2l.Describe(variables);
            var count = text.Split("/begin MEASUREMENT ").Length + text.Split("/begin CHARACTERISTIC ").Length - 2;
            return (count == variables.All.Count && !text.Contains("ECU_ADDRESS", StringComparison.Ordinal) &&
                text.Contains("VALUE 0x0 VirtualDouble") && text.Contains("READ_ONLY") &&
                text.Contains("Plant/EgoAccel") && text.Contains("\"m/s²\""), $"entries={count}; registry={variables.All.Count}");
        });
        test("A2L-002", "Virtual A2L metadata export never reads values; stable text and invariant limits", () =>
        {
            var vars = new VariableRegistry();
            vars.Add(new Variable("Demo/Read", "%", VariableKind.Measurement, -2.25, 3.5, "test \"quoted\" path\\name",
                () => throw new InvalidOperationException("Exporter sampled the bench")));
            var old = CultureInfo.CurrentCulture;
            string text;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                text = VirtualA2l.Describe(vars);
            }
            finally { CultureInfo.CurrentCulture = old; }
            return (text == VirtualA2l.Describe(vars) && text.Contains("0 0 -2.25 3.5") &&
                text.Contains("test \\\"quoted\\\" path\\\\name"), "no samples; stable export; punctuation escaped");
        });
        test("A2L-003", "Virtual A2L rejects nonsensical limits", () =>
        {
            foreach (var (min, max) in new[] { (double.NaN, 1d), (2d, 1d), (0d, double.PositiveInfinity) })
            {
                var vars = new VariableRegistry();
                vars.Add(new Variable("Demo/Invalid", "", VariableKind.Measurement, min, max, "", () => 0));
                try { VirtualA2l.Describe(vars); return (false, "Invalid range accepted."); }
                catch (InvalidDataException) { }
            }
            return (true, "NaN, reversed and infinite bounds rejected.");
        });
    }
}
