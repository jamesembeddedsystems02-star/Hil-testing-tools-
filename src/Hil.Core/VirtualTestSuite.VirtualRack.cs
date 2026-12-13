namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddVirtualRackTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("RACK-001", "Virtual rack routes signals and distinguishes unavailable from zero", () =>
        {
            var rack = new VirtualRack();
            var vars = new Bench().Variables;
            rack.SetAnalog(1, 6.25);
            rack.SetDigital(1, true);
            rack.RouteAnalog(2, 1);
            rack.RouteDigital(2, 1);
            var live = rack.Inspect(2, vars);
            rack.SetInputIsolation(2, true);
            var isolated = rack.Inspect(2, vars);
            rack.SetInputIsolation(2, false);
            var recovered = rack.Inspect(2, vars);
            rack.RouteAnalog(2, null);
            rack.RouteDigital(2, null);
            var disconnected = rack.Inspect(2, vars);
            rack.Reset();
            var reset = rack.Inspect(2, vars);
            bool pass = live.AnalogIn == 6.25 && live.DigitalIn == true &&
                isolated.AnalogIn is null && isolated.DigitalIn is null && isolated.Isolated &&
                recovered.AnalogIn == 6.25 && recovered.DigitalIn == true &&
                disconnected.AnalogIn is null && disconnected.DigitalIn is null &&
                reset.AnalogIn == 0 && reset.DigitalIn == false;
            return (pass, $"loopback={live.AnalogIn} V; isolation and routing clear on reset");
        });

        test("RACK-002", "Virtual rack scales a model measurement read-only and rejects invalid configuration", () =>
        {
            var rack = new VirtualRack();
            var b = new Bench();
            const string source = "Plant/EgoSpeed";
            double before = b.Variables.Read(source);
            rack.MapAnalogOutput(1, b.Variables, source, 0, before * 2);
            bool mapped = Math.Abs(rack.Inspect(1, b.Variables).AnalogIn.GetValueOrDefault() - 5) < 1e-9;
            bool unchanged = b.Variables.Read(source) == before;
            bool invalid;
            try { rack.SetAnalog(1, double.NaN); invalid = false; }
            catch (ArgumentOutOfRangeException) { invalid = true; }
            bool badRoute;
            try { rack.RouteDigital(2, 5); badRoute = false; }
            catch (ArgumentOutOfRangeException) { badRoute = true; }
            bool badScale;
            try { rack.MapAnalogOutput(1, b.Variables, source, 100, 100); badScale = false; }
            catch (ArgumentException) { badScale = true; }
            rack.SetAnalog(1, 1.25);
            var manual = rack.Inspect(1, b.Variables);
            return (mapped && unchanged && invalid && badRoute && badScale && manual.AnalogIn == 1.25 && manual.Source is null,
                "5 V mapped without model write; invalid voltage, route and scale rejected; manual mode restored");
        });
    }
}
