namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddVehicleDynamicsTests(Action<string, string, Func<(bool, string)>> test)
    {
        static Bench Grip(double mu, double tau = .15)
        {
            var b = new Bench();
            b.LoadScenario(new ScenarioDefinition { Initial = new(20, 0, 500, 20), Dynamics = new(mu, tau) });
            return b;
        }

        test("SIM-GRIP-001", "Driver braking stopping distance changes with road grip; actuator command and actual acceleration differ", () =>
        {
            // Disable speed gain so driver-brake comparison is independent of ACC request.
            // A separate priority test below uses an active positive controller request.
            (double StopDistance, double PeakDecel, bool Valid, double First, double Final) Run(double mu)
            {
                var b = Grip(mu);
                b.Model.Parameters = b.Model.Parameters with { KpSpeed = 0 };
                b.Variables.Write("Vehicle/Input/Brake", 100);
                double peak = 0, first = 0;
                bool valid = true;
                for (int i = 0; i < 1500 && b.Model.Current.EgoSpeed > 0; i++)
                {
                    var before = b.Model.Current.EgoSpeed;
                    var s = b.Step();
                    if (i == 0) first = s.Accel;
                    peak = Math.Max(peak, -s.Accel);
                    valid &= Math.Abs(s.Accel) <= mu * VehicleDynamicsSettings.Gravity + 1e-9 &&
                        Math.Abs(s.Accel - (s.EgoSpeed - before) / Simulation.StepSeconds) < 1e-8 &&
                        s.EgoSpeed >= 0 && !s.Collision && s.AccelRequest == 0;
                }
                return (b.Model.EgoTravel, peak, valid, first, b.Model.Current.EgoSpeed);
            }
            var dry = Run(.9); var low = Run(.2);
            double idealDry = 400 / (2 * .9 * VehicleDynamicsSettings.Gravity);
            double idealLow = 400 / (2 * .2 * VehicleDynamicsSettings.Gravity);
            return (dry.Valid && low.Valid && dry.Final == 0 && low.Final == 0 &&
                dry.StopDistance > idealDry && dry.StopDistance < idealDry + 4 &&
                low.StopDistance > idealLow && low.StopDistance < idealLow + 4 &&
                low.StopDistance > 3 * dry.StopDistance && dry.First > -dry.PeakDecel && low.First > -low.PeakDecel,
                $"dry stop={dry.StopDistance:F3}m (ideal {idealDry:F3}m), peak={dry.PeakDecel:F3}m/s²; low grip stop={low.StopDistance:F3}m (ideal {idealLow:F3}m), peak={low.PeakDecel:F3}m/s²; initial accel={dry.First:F3}/{low.First:F3}; valid={dry.Valid}/{low.Valid}");
        });
        test("SIM-GRIP-002", "Same stopped-lead scenario: dry clearance, low-grip collision despite AEB command", () =>
        {
            (bool Aeb, bool Collision, double Gap, double Impact, double MinAccel) Run(string name)
            {
                var b = new Bench();
                b.LoadScenario(ScenarioLibrary.BuiltIn().Single(s => s.Name == name));
                bool aeb = false; double min = 0;
                for (int i = 0; i < 750; i++)
                {
                    var s = b.Step(); aeb |= s.Mode == Simulation.ModeAeb;
                    min = Math.Min(min, s.Accel);
                }
                return (aeb, b.Model.Collided, b.Model.Current.Gap, b.Model.ImpactSpeed, min);
            }
            var dry = Run("Grip lab - dry road"); var low = Run("Grip lab - low grip");
            return (!dry.Collision && dry.Gap > 0 && low.Collision && low.Aeb && low.Impact > 0 &&
                low.MinAccel >= -.2 * VehicleDynamicsSettings.Gravity - 1e-9,
                $"dry gap={dry.Gap:F3}m, peak decel={dry.MinAccel:F3}; low AEB={low.Aeb}, collision={low.Collision}, impact={low.Impact*3.6:F3}km/h, peak decel={low.MinAccel:F3}");
        });
        test("SIM-GRIP-003", "Online friction drop and brake priority drive the plant, not just ECU indicators", () =>
        {
            var b = Grip(.9);
            b.Variables.Write("ACC/SetSpeed", 100);
            b.Run(.5);
            bool accelerating = b.Model.Current.Accel > 0;
            b.Variables.Write("Vehicle/Input/RoadFriction", .2);
            b.Variables.Write("Vehicle/Input/Brake", 100);
            bool bounded = true;
            for (int i = 0; i < 50; i++) bounded &= Math.Abs(b.Step().Accel) <= .2 * VehicleDynamicsSettings.Gravity + 1e-9;
            bool priority = b.Model.Current.Accel < -1 && b.Variables.Read("ACC/AccelRequest") > 0 &&
                b.Variables.Read("Plant/EgoAccel") < 0;
            b.Reset();
            bool reset = b.Variables.Read("Vehicle/Input/RoadFriction") == .9 &&
                b.Variables.Read("Vehicle/Input/Brake") == 0 && b.Model.Current.Accel == 0;
            return (accelerating && bounded && priority && reset, $"accelerating={accelerating}; low grip bounded={bounded}; brake priority={priority}; reset={reset}");
        });
        test("SIM-GRIP-004", "Standstill has zero actual acceleration and no reverse displacement under continued braking", () =>
        {
            var b = new Bench();
            b.LoadScenario(new ScenarioDefinition { Initial = new(.05, 0, 500, 0), Dynamics = new(.9,.02) });
            b.Variables.Write("Vehicle/Input/Brake", 100);
            b.Run(.2);
            double travel = b.Model.EgoTravel;
            b.Run(1);
            return (b.Model.Current.EgoSpeed == 0 && b.Model.Current.Accel == 0 &&
                travel > 0 && travel < .001 && b.Model.EgoTravel == travel,
                $"travel={travel:F7}m, speed={b.Model.Current.EgoSpeed}, accel={b.Model.Current.Accel}");
        });
        test("SIM-GRIP-005", "Grip settings round-trip through native scenario and project; invalid values rejected", () =>
        {
            var lab = ScenarioLibrary.BuiltIn().Single(s => s.Name == "Grip lab - low grip");
            var p = new HilProject();
            var reopened = HilProject.FromJson(p.ToJson());
            bool same = lab.Clone().Dynamics == lab.Dynamics && reopened.Scenarios.Single(s => s.Name == lab.Name).Dynamics == lab.Dynamics;
            bool legacy = ScenarioLibrary.Default.Clone().Dynamics is null;
            bool rejected = new[] {new VehicleDynamicsSettings(0,.15), new VehicleDynamicsSettings(double.NaN,.15), new VehicleDynamicsSettings(.9,0), new VehicleDynamicsSettings(.9,3)}
                .All(settings => Throws<ArgumentOutOfRangeException>(() => new ScenarioDefinition { Dynamics = settings }.Validate()));
            return (same && legacy && rejected, $"scenario/project roundtrip={same}; legacy={legacy}; invalid rejected={rejected}");
        });
        test("SIM-FOOTPRINT-001", "Full ego body detects side/rear overlap, with truly cleared and adjacent negative controls", () =>
        {
            bool Collides(double distance, double lateral)
            {
                var b = new Bench();
                b.LoadScenario(new ScenarioDefinition { Initial = new(0,0,100,0), Traffic = { new("Other car","Car",distance,lateral,0) } });
                return b.Model.Collided;
            }
            bool rear = Collides(-6,0), clear = !Collides(-9,0), adjacent = !Collides(-6,3.6);
            return (rear && clear && adjacent, $"rear overlap={rear}; separated={clear}; adjacent={adjacent}");
        });
        test("SIM-RADAR-001", "Initial forward target selection and out-of-range TTC match sensor geometry", () =>
        {
            var b = new Bench();
            b.LoadScenario(new ScenarioDefinition { Initial = new(20,0,500,20), Traffic = {new("Near car","Car",40,0,10)} });
            bool acquired = b.Model.Current.Target == "Near car" && b.Variables.Read("Sensor/Radar/TargetDetected") == 1 &&
                b.Variables.Read("Sensor/Radar/TTC") == 4;
            b.LoadScenario(new ScenarioDefinition { Initial = new(20,0,500,20) });
            bool outOfRange = b.Variables.Read("Sensor/Radar/TargetDetected") == 0 && b.Variables.Read("Sensor/Radar/TTC") == 99 &&
                b.Variables.Read("Sensor/Radar/ObjValid") == 1;
            return (acquired && outOfRange, $"initial target acquired={acquired}; healthy but out of range={outOfRange}");
        });
        test("SIM-ALL-SCENARIOS", "Execute every built-in scenario twice: finite, deterministic, nonnegative and collision latch invariants", () =>
        {
            var outcomes = new List<string>(); bool ok = true;
            var expectedCollisions = new HashSet<string> { "Stopped vehicle 100 km/h", "Grip lab - low grip" };
            var scenarios = ScenarioLibrary.BuiltIn();
            foreach (var scenario in scenarios)
            {
                var b = new Bench(); b.LoadScenario(scenario);
                var first = new List<Sample>();
                double travel = 0;
                int count = (int)Math.Round(scenario.Duration / Simulation.StepSeconds);
                for (int i = 0; i < count; i++)
                {
                    var old = b.Model.Current;
                    var s = b.Step();
                    ok &= new[] {s.Time,s.EgoSpeed,s.LeadSpeed,s.Gap,s.Accel,s.AccelRequest,s.TargetDistance,b.Model.EgoTravel}.All(double.IsFinite) &&
                        s.EgoSpeed >= 0 && s.LeadSpeed >= 0 && s.Gap >= 0 && b.Model.EgoTravel >= travel &&
                        Math.Abs(s.Time - (i+1)*Simulation.StepSeconds) < 1e-8 && (!old.Collision || s.Collision);
                    if (!s.Collision && !old.Collision) ok &= Math.Abs((s.EgoSpeed - old.EgoSpeed) / Simulation.StepSeconds - s.Accel) < 1e-8;
                    travel = b.Model.EgoTravel;
                    first.Add(s);
                }
                bool expected = b.Model.Collided == expectedCollisions.Contains(scenario.Name);
                var final = (b.Model.Current, b.Model.EgoTravel, b.Model.ImpactSpeed, b.Model.CollisionWith);
                b.Reset();
                bool repeat = true;
                for (int i = 0; i < count; i++) repeat &= b.Step() == first[i];
                repeat &= final == (b.Model.Current, b.Model.EgoTravel, b.Model.ImpactSpeed, b.Model.CollisionWith);
                ok &= repeat && expected;
                outcomes.Add($"{scenario.Name}: collision={b.Model.Collided}, expected={expected}, repeat={repeat}, end speed={b.Model.Current.EgoSpeed*3.6:F1}km/h");
            }
            return (ok && scenarios.Count >= 15, string.Join(" | ", outcomes));
        });
    }
}
