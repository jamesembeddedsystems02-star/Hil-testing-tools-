using System.Text.Json;
using Hil.Core.Bus;

namespace Hil.Core;

// #78: ControlDesk Bus Navigator — run-time bus manipulation saved with the experiment, not the bus configuration.
public static partial class VirtualTestSuite
{
    static void AddBusNavigatorTests(Action<string, string, Func<(bool, string)>> Test)
    {
        static string BusConfiguration(HilProject p) => JsonSerializer.Serialize(new
        {
            p.DbcText, p.BusMappings, p.BusAliveCounters, p.RestbusEnabled
        });

        Test("BUS-LAYOUT-PERSIST-001", "Bus control instruments persist stable targets separately from model variable paths", () =>
        {
            var p = new HilProject();
            p.Layout.Add(new("Bus Message Switch", [], "Message", Layout:"Bus controls", BusTarget:"Radar_Status"));
            p.Layout.Add(new("Bus Signal Override", [], "Signal", Layout:"Bus controls", BusTarget:"Radar_Status/RadarValid"));
            var reopened = HilProject.FromJson(p.ToJson());
            var controls = reopened.Layout.Where(x=>x.Layout=="Bus controls").ToArray();
            bool restored = controls.Length==2 && controls[0].BusTarget=="Radar_Status" &&
                controls[1].BusTarget=="Radar_Status/RadarValid" && controls.All(x=>x.Variables.Count==0) &&
                BusConfiguration(p)==BusConfiguration(reopened);
            p.Layout.Add(new("Bus Signal Override", [], "Missing", Layout:"Bus controls"));
            bool rejected=false; try { _=HilProject.FromJson(p.ToJson()); } catch(InvalidDataException) { rejected=true; }
            return (restored && rejected,$"layout restored={restored}; missing target rejected={rejected}");
        });
        Test("TC-BUS-10", "Bus Navigator: switch off the radar message at run time; state persists with the experiment, bus configuration unchanged", () =>
        {
            var project = new HilProject();
            var bench = new Bench();
            project.ApplyTo(bench);
            bool built = bench.LoadApplication(project.Configuration).Success;
            string configBefore = BusConfiguration(project.CaptureLiveState(bench));
            bench.Run(1);
            string radar = bench.RadarReceiveMessages.First();
            string modeBefore = bench.Model.Current.Mode;
            bench.Bus.DisabledMessages.Add(radar);                     // Navigator: Transmit off
            bench.Run(1);
            bool reaction = bench.Bus.IsTimedOut(radar, bench.Time) && bench.Model.Current.Mode == Simulation.ModeRadarLost;
            var saved = project.CaptureLiveState(bench);
            bool configUnchanged = BusConfiguration(saved) == configBefore;
            bool stored = saved.BusNavigator?.DisabledMessages.SequenceEqual(new[] { radar }) == true && saved.BusNavigator.Overrides.Count == 0;

            var reopened = HilProject.FromJson(saved.ToJson());
            var fresh = new Bench();
            reopened.ApplyTo(fresh);
            fresh.LoadApplication(reopened.Configuration);
            fresh.Run(1);
            bool restored = fresh.Bus.DisabledMessages.Contains(radar) && fresh.Bus.IsTimedOut(radar, fresh.Time)
                && fresh.Model.Current.Mode == Simulation.ModeRadarLost;

            bench.Bus.DisabledMessages.Remove(radar);                  // Navigator: Transmit on
            bench.Run(1);
            bool recovered = !bench.Bus.IsTimedOut(radar, bench.Time) && bench.Model.Current.Mode != Simulation.ModeRadarLost;
            bool cleared = project.CaptureLiveState(bench).BusNavigator is null;

            // Signal override from the Navigator: stored, reapplied and effective.
            string validity = VirtualCanBus.SignalKey(bench.Bus.ResolveSignal(bench.Bus.Mappings.First(m => m.Variable == Bench.RadarValidityInput).Signal)!);
            bench.Bus.Overrides[validity] = 0;
            bench.Run(.5);
            bool forced = bench.Model.Current.Mode == Simulation.ModeRadarLost;
            var withOverride = HilProject.FromJson(project.CaptureLiveState(bench).ToJson());
            var second = new Bench(); withOverride.ApplyTo(second);
            bool overrideRestored = second.Bus.Overrides.TryGetValue(validity, out double v) && v == 0 && BusConfiguration(withOverride) == configBefore;

            // Invalid Navigator state is rejected before the live bench changes.
            var bad = HilProject.FromJson(saved.ToJson());
            bad.BusNavigator!.DisabledMessages.Add("NoSuchMessage");
            double time = fresh.Time;
            bool rejected = false;
            try { bad.ApplyTo(fresh); } catch (InvalidDataException e) { rejected = e.Message.Contains("NoSuchMessage", StringComparison.Ordinal); }
            bool atomic = fresh.Time == time && fresh.HasLoadedApplication && fresh.Bus.DisabledMessages.Contains(radar);
            // Older project files without Navigator state open with no manipulation.
            var legacy = HilProject.FromJson(new HilProject().ToJson().Replace("\"BusNavigator\": null,", ""));
            var third = new Bench(); third.Bus.DisabledMessages.Add(radar); legacy.ApplyTo(third);
            bool legacyOk = third.Bus.DisabledMessages.Count == 0 && third.Bus.Overrides.Count == 0;
            return (built && reaction && configUnchanged && stored && restored && recovered && cleared && forced && overrideRestored && rejected && atomic && legacyOk,
                $"{radar} off: {modeBefore} → timeout reaction={reaction}; bus config unchanged={configUnchanged}; stored={stored}; reopen restored={restored}; " +
                $"on again recovered={recovered}; cleared={cleared}; override {validity}=0 forced={forced}, restored={overrideRestored}; invalid rejected={rejected}, atomic={atomic}; legacy={legacyOk}");
        });
    }
}
