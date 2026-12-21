using System.Text;
namespace Hil.Core;
// Original model tests (SIM/ACC/AEB/FI/CFG/MOT) plus the toolchain tests in VirtualTestSuite.Toolchain.cs.
public sealed record TestResult(string Id,string Name,bool Passed,string Evidence);
public static partial class VirtualTestSuite
{
    public static TestSequence EvaluationLoopProbe(string scenario, double end) => new()
    {
        Name = "Loop evidence",
        Blocks = {
            new() { Kind = BlockKind.LoadScenario, Text = scenario },
            new() { Kind = BlockKind.Write, Variable = "ACC/SetSpeed", Value = 30 },
            new() { Kind = BlockKind.Loop, Value = 3 },
            new() { Kind = BlockKind.Wait, Time = 2 },
            new() { Kind = BlockKind.EvaluateBand, Variable = "ACC/SetSpeed", Value = 25, Value2 = 35, Time = .02, Time2 = end },
            new() { Kind = BlockKind.Write, Variable = "ACC/SetSpeed", Value = 80 },
            new() { Kind = BlockKind.EndLoop }
        }
    };
    public static IReadOnlyList<TestResult> Run()
    {
        var results=new List<TestResult>();
        void Test(string id,string name,Func<(bool,string)> run)
        {
            try { var (pass,evidence)=run(); results.Add(new(id,name,pass,evidence)); }
            catch(Exception e) { results.Add(new(id,name,false,e.Message)); }
        }
        Test("TC-SIM-06", "Periodic observer releases, project reopen and reset", () =>
        {
            var project = new HilProject();
            project.Configuration.ObserverTasks = [new("Fast", 10, 0), new("Staggered", 100, 5)];
            var bench = new Bench();
            HilProject.FromJson(project.ToJson()).ApplyTo(bench);
            bench.Run(1);
            var results = bench.ObserverTasks.Snapshot();
            bool oneSecond = results.Count == 2 && results[0].Releases == 100 && results[0].FirstMs == 0 && results[0].LastMs == 990
                && results[1].Releases == 10 && results[1].FirstMs == 5 && results[1].LastMs == 905 && bench.Time == 1;
            bench.Reset();
            bool reset = bench.ObserverTasks.Snapshot().All(row => row.Releases == 0);
            bool Reject(List<VirtualTaskDefinition> tasks)
            {
                try { _ = new VirtualTaskSchedule(tasks); return false; } catch (ArgumentException) { return true; }
            }
            return (oneSecond && reset && Reject([new("Bad", 0, 0)]) && Reject([new("Bad", 10, 10)])
                && Reject([new("A", 10, 0), new("a", 20, 0)])
                && Reject(Enumerable.Range(0, 33).Select(i => new VirtualTaskDefinition($"T{i}", 10, 0)).ToList()),
                "100 releases at 10 ms; 10 offset releases starting at 5 ms; fixed plant cadence and reset unchanged.");
        });
        Test("TASK-EXEC-001", "Independent observer callbacks execute at ordered virtual releases with invalid samples and reset", () =>
        {
            var registry = new VariableRegistry(); var observed = new List<string>(); double voltage = 12;
            registry.Add(new Variable("Fast", "-", VariableKind.Measurement, 0, 20, "", () => { observed.Add("F"); return voltage; }));
            registry.Add(new Variable("Slow", "-", VariableKind.Measurement, 0, 20, "", () => { observed.Add("S"); return voltage; }));
            var schedule = new VirtualTaskSchedule([new("Fast", 5, 0, "Fast", 10), new("Slow", 10, 0, "Slow", 1)], registry);
            schedule.AdvancePlantStep(registry); bool order = string.Join("", observed) == "SFFSFF";
            voltage=double.NaN; schedule.AdvancePlantStep(registry); var stats=schedule.Snapshot();
            bool invalid=stats[0].Releases==8 && stats[0].ValidSamples==4 && stats[0].InvalidSamples==4 && stats[0].LastValue is null && stats[0].Minimum==12;
            voltage=7; schedule.AdvancePlantStep(registry); stats=schedule.Snapshot();
            bool recovery=stats[0].LastValue==7 && stats[0].Minimum==7 && stats[0].Maximum==12 && stats[1].Releases==6;
            schedule.Reset(); bool reset=schedule.Snapshot().All(s=>s.Releases==0 && s.ValidSamples==0 && s.LastValue is null);
            var bench=new Bench(); var cfg=SignalChainProject.Default(); cfg.ObserverTasks.Add(new("Supply",5,1,"Vehicle/Input/SupplyVoltage",2));
            bool built=bench.LoadApplication(SignalChainProject.FromJson(cfg.ToJson())).Success; bench.Run(.1);
            var sample=bench.ObserverTasks.Snapshot().Single(); bool held=sample.ValidSamples==20 && sample.FirstMs==1 && sample.LastMs==96 && sample.LastValue==13.5;
            cfg.ObserverTasks.Add(new("Missing",10,0,"No/Such/Variable")); bool rejected=!cfg.Build(bench.Variables).Success;
            return (order && invalid && recovery && reset && built && held && rejected, $"order={order}; invalid={invalid}; recovery={recovery}; reset={reset}; real callback count={sample.ValidSamples}; missing rejected={rejected}");
        });
        Test("CFG-PROJECT-001", "Blank project, virtual board selection, editable routes and multiple application persistence", () =>
        {
            var project = HilProject.Blank("Blank BMS lab"); var b = new Bench(); project.ApplyTo(b);
            var app = project.Configuration;
            bool blank = app.Functions.Count == 0 && app.Devices.Count == 0 && app.Ports.Count == 0 && app.InstalledBoards.Count == 0 && project.Sequences.Count == 0;
            app.PutDevice(null, "BMS", ["Supply", "Ground"]);
            app.PutPort(null, new ModelPort { Name = "SupplyIn", Direction = "In", Variable = "Vehicle/Input/SupplyVoltage", Unit = "V" }, b.Variables);
            app.Functions.Add(new FunctionBlock { Name = "Supply source", Type = "Voltage In", Direction = "In", Resource = "AI 1", DevicePin = "BMS/Supply", ModelPort = "SupplyIn" });
            bool blocked = !b.LoadApplication(app).Success;
            app.InstalledBoards.Add("Analog input");
            app.PutDevice(app.Devices[0], "Battery ECU", ["Supply", "Ground"]);
            bool built = b.LoadApplication(app).Success && b.IoRack.ConnectedChannelCount == 1 && app.Functions[0].DevicePin == "Battery ECU/Supply";
            var second = SignalChainProject.Blank("Second"); project.AddApplication(second); project.SelectApplication(second);
            var reopened = HilProject.FromJson(project.ToJson()); var old = reopened.AdditionalApplications.Single(); reopened.SelectApplication(old);
            var newBench = new Bench(); reopened.ApplyTo(newBench);
            bool roundTrip = reopened.Configuration.ModelName == app.ModelName && newBench.LoadApplication(reopened.Configuration).Success && newBench.IoRack.ConnectedChannelCount == 1;
            return (blank && blocked && built && roundTrip, $"blank={blank}; missing board blocked={blocked}; built={built}; multiple app round trip={roundTrip}");
        });
        Test("CFG-WIRE-006", "Graphical route operation rejects conflicting directions, pins and second sources atomically", () =>
        {
            var b = new Bench(); var chain = SignalChainProject.Blank("Wiring"); chain.InstalledBoards.Add("Analog input");
            chain.PutDevice(null, "ECU", ["A","B"]); chain.PutPort(null, new ModelPort { Name="Voltage", Direction="In", Variable="Vehicle/Input/SupplyVoltage" }, b.Variables);
            chain.PutPort(null, new ModelPort { Name="Alias", Direction="In", Variable="Vehicle/Input/SupplyVoltage" }, b.Variables);
            chain.PutPort(null, new ModelPort { Name="Speed", Direction="Out", Variable="Plant/EgoSpeed" }, b.Variables);
            var a = new FunctionBlock { Name="A", Type="Voltage In", Direction="In", Resource="AI 1" }; var z = new FunctionBlock { Name="B", Type="Voltage In", Direction="In", Resource="AI 2" };
            chain.Functions.AddRange([a,z]); chain.WireDevicePin(a,"ECU/A"); chain.WireModelPort(a,chain.Ports[0],b.Variables);
            bool Reject(Action action) { try { action(); return false; } catch (ArgumentException) { return true; } }
            bool rejected = Reject(() => chain.WireModelPort(a,chain.Ports[2],b.Variables)) && Reject(() => chain.WireModelPort(z,chain.Ports[1],b.Variables)) && Reject(() => chain.WireDevicePin(z,"ECU/A")) && Reject(() => chain.WireDevicePin(z,"ECU/missing"));
            bool atomic = a.ModelPort=="Voltage" && z.ModelPort=="" && a.DevicePin=="ECU/A" && z.DevicePin=="";
            chain.Functions.Remove(z); bool built = b.LoadApplication(chain).Success && b.IoRack.ConnectedChannelCount==1;
            return (rejected && atomic && built, $"rejected={rejected}; atomic={atomic}; executable={built}");
        });
        Test("RACK-QUALITY-001", "Invalid calculated output preserves invalid pin evidence across analog, digital and PWM", () =>
        {
            var b = new Bench();
            b.ApplyCalculatedVariables([new("Probe","1/0","-",0,10)]);
            var app = SignalChainProject.Blank("Output quality");
            app.InstalledBoards.AddRange(["Analog output","Digital output","PWM output"]);
            app.PutDevice(null,"ECU",["A","D","P"]);
            app.PutPort(null,new ModelPort { Name="Probe",Direction="Out",Variable="Calculated/Probe" },b.Variables);
            app.Functions.AddRange([
                new FunctionBlock {Name="Analog",Type="Voltage Out",Direction="Out",Resource="AO 1",DevicePin="ECU/A",ModelPort="Probe"},
                new FunctionBlock {Name="Digital",Type="Digital Out",Direction="Out",Resource="DO 1",DevicePin="ECU/D",ModelPort="Probe"},
                new FunctionBlock {Name="PWM",Type="PWM Out",Direction="Out",Resource="PWM 1",DevicePin="ECU/P",ModelPort="Probe"}
            ]);
            if (!b.LoadApplication(app).Success) return (false,"Fixture did not build");
            string[] pins=["IO/AO1","IO/DO1","IO/PWM1"];
            bool Invalid() => pins.All(p=>double.IsNaN(b.Variables[p+"/Value"].ReadForEvidence()));
            bool initial=Invalid(); b.Step(); bool step=Invalid();
            foreach(string pin in pins) b.Variables.Write(pin+"/Fault",2);
            b.Step(); bool fault=Invalid();
            bool rejected=false;
            try { _=b.Variables["IO/AO1/Value"].ReadChecked(); } catch(InvalidOperationException) { rejected=true; }
            foreach(string pin in pins) b.Variables.Write(pin+"/Fault",0);
            b.ApplyCalculatedVariables([new("Probe","0","-",0,10)]); b.Step();
            bool zero=pins.All(p=>b.Variables[p+"/Value"].ReadChecked()==0);
            b.ApplyCalculatedVariables([new("Probe","8","-",0,10)]); b.Step();
            bool recovery=Math.Abs(b.Variables.Read("IO/AO1/Value")-4)<1e-8 &&
                b.Variables.Read("IO/DO1/Value")==1 && Math.Abs(b.Variables.Read("IO/PWM1/Value")-80)<1e-8;
            b.Reset();
            bool reset=Math.Abs(b.Variables.Read("IO/AO1/Value")-4)<1e-8;
            return (initial&&step&&fault&&rejected&&zero&&recovery&&reset,
                $"init={initial}; step={step}; fault={fault}; checked read rejects={rejected}; valid zero={zero}; recovery={recovery}; reset={reset}");
        });
        Test("REVIEW-120-RACK-REBIND", "Editing a calculated output refreshes compiled rack binding", () =>
        {
            var b = new Bench(); b.ApplyCalculatedVariables([new("Probe", "1", "-", 0, 10)]);
            var app = SignalChainProject.Blank("Rack rebind"); app.InstalledBoards.Add("Analog output");
            app.PutDevice(null, "ECU", ["Output"]);
            app.PutPort(null, new ModelPort { Name="Probe", Direction="Out", Variable="Calculated/Probe" }, b.Variables);
            app.Functions.Add(new FunctionBlock { Name="Output", Type="Voltage Out", Direction="Out", Resource="AO 1", DevicePin="ECU/Output", ModelPort="Probe" });
            if (!b.LoadApplication(app).Success) return (false, "Fixture did not build");
            b.Step(); double initial = b.Variables.Read("IO/AO1/Value");
            b.ApplyCalculatedVariables([new("Probe", "9", "-", 0, 10)]); b.Step();
            double edited = b.Variables.Read("IO/AO1/Value");
            return (Math.Abs(initial-.5)<1e-9 && Math.Abs(edited-4.5)<1e-9, $"initial={initial}; edited={edited}");
        });
        Test("REVIEW-121-CAN-QUALITY", "Invalid calculated CAN source suppresses frame and recovers with valid zero", () =>
        {
            var b = new Bench();
            const string dbc = """
                BO_ 100 Probe: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BA_ "GenMsgCycleTime" BO_ 100 20;
                """;
            b.Bus.Load(Bus.DbcDatabase.Parse(dbc), [new("Probe/V", "Calculated/Probe", Bus.MappingDirection.ModelToBus)]);
            b.ApplyCalculatedVariables([new("Probe", "1/0")]); b.Step();
            bool blocked = b.Bus.Trace.Count == 0 && b.Bus.MappingFault is null && b.Bus.HasOutputSuppression("Probe");
            b.ApplyCalculatedVariables([new("Probe", "0")]); b.Step();
            bool recovery = b.Bus.MappingFault is null && !b.Bus.HasOutputSuppression("Probe") && b.Bus.Trace.Count == 1 && b.Bus.LatestFrame("Probe")?.Data[0] == 0;
            return (blocked && recovery, $"invalid blocked={blocked}; zero recovery={recovery}");
        });
        Test("REVIEW-121-CAN-EVENT-RECOVERY", "Invalid on-change and mixed frames are suppressed; valid unchanged zero recovers", () =>
        {
            var b = new Bench();
            const string dbc = """
                BO_ 100 Event: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 101 Mixed: 2 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                 SG_ Counter : 8|4@1+ (1,0) [0|15] "" ECU
                BA_DEF_ BO_ "GenMsgSendType" ENUM "Spontaneous","CyclicAndSpontaneous";
                BA_ "GenMsgSendType" BO_ 100 0;
                BA_ "GenMsgSendType" BO_ 101 1;
                BA_ "GenMsgCycleTime" BO_ 101 100;
                """;
            b.Bus.Load(Bus.DbcDatabase.Parse(dbc), [
                new("Event/V", "Calculated/Probe", Bus.MappingDirection.ModelToBus),
                new("Mixed/V", "Calculated/Probe", Bus.MappingDirection.ModelToBus)]);
            b.Bus.ConfigureAliveCounters([new("Mixed/Counter", 4)]);
            b.ApplyCalculatedVariables([new("Probe", "0")]); b.Step();
            bool first = b.Bus.Trace.Count == 2;
            b.ApplyCalculatedVariables([new("Probe", "1/0")]); b.Step();
            bool suppressed = b.Bus.Trace.Count == 2 && b.Bus.MappingFault is null && b.Bus.SuppressedOutputSignalCount == 2;
            b.ApplyCalculatedVariables([new("Probe", "0")]); b.Step();
            bool recovered = b.Bus.Trace.Count == 4 && b.Bus.MappingFault is null && b.Bus.SuppressedOutputSignalCount == 0 &&
                b.Bus.LatestFrame("Mixed")?.Data[1] == 1 && b.Bus.LatestFrame("Event")?.Data[0] == 0;
            b.Step();
            bool noDuplicate = b.Bus.Trace.Count == 4;
            return (first && suppressed && recovered && noDuplicate, $"initial={first}; suppressed={suppressed}; recovery={recovered}; no duplicate={noDuplicate}");
        });
        Test("BUS-QUALITY-136", "Online automation continues through transient source invalidity with bounded suppression evidence", () =>
        {
            var b = new Bench();
            b.ApplyCalculatedVariables([new("Inv","if([ACC/SetSpeed] == 100, 1/0, 50)")]);
            const string dbc = """
                BO_ 100 Probe: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BA_ "GenMsgCycleTime" BO_ 100 20;
                """;
            b.Bus.Load(Bus.DbcDatabase.Parse(dbc),[new("Probe/V","Calculated/Inv",Bus.MappingDirection.ModelToBus)]);
            var app=SignalChainProject.Default(); // legacy non-strict CAN outputs allow project mappings
            if(!b.LoadApplication(app).Success) return(false,"Fixture build failed");
            var seq=new TestSequence {Name="Transient bus quality",Blocks={
                new(){Kind=BlockKind.LoadScenario,Text="Manual follow (default)"},
                new(){Kind=BlockKind.Write,Variable="ACC/SetSpeed",Value=100},
                new(){Kind=BlockKind.Wait,Time=.1},
                new(){Kind=BlockKind.Write,Variable="ACC/SetSpeed",Value=90},
                new(){Kind=BlockKind.Wait,Time=.1},
                new(){Kind=BlockKind.Check,Variable="Plant/EgoSpeed",Operator=">",Value=0}
            }};
            var result=SequenceRunner.RunOnPlatformAsync(seq,b,app,ScenarioLibrary.BuiltIn()).GetAwaiter().GetResult();
            var events=b.Events.Entries.Where(e=>e.Kind.StartsWith("CanTxQuality")).ToArray();
            bool transitions=events.Length==2 && events[0].Kind=="CanTxQualitySuppressed" && events[1].Kind=="CanTxQualitySuppressionEnded" &&
                Math.Abs(events[0].VirtualTime)<1e-8 && Math.Abs(events[1].VirtualTime-.1)<1e-8;
            bool frames=b.Bus.Trace.Count==5 && b.Bus.Trace.All(x=>x.Time>=.1-1e-8);
            bool evidence=result.Blocks.Any(x=>x.Evidence.Contains("CanTxQualitySuppressed")) &&
                result.Blocks.Any(x=>x.Evidence.Contains("CanTxQualitySuppressionEnded"));
            bool recovered=b.Bus.MappingFault is null && !b.Bus.HasOutputSuppression("Probe");
            b.Bus.Mappings.Add(new("Probe/V","Missing/Variable",Bus.MappingDirection.ModelToBus));
            b.Step();
            bool fatal=b.Bus.MappingFault is not null;
            return(result.Verdict==Verdict.Passed && transitions && frames && evidence && recovered && fatal,
                $"verdict={result.Verdict}; transitions={transitions}; frames={frames}; evidence={evidence}; recovered={recovered}; fatal mapping={fatal}");
        });
        Test("REVIEW-122-TRAFFIC-CONTACT", "Initial and lateral overlap latch traffic collision; adjacent and cleared objects do not", () =>
        {
            bool Collides(TrafficObject obj, double seconds)
            {
                var b = new Bench(); var scenario = new ScenarioDefinition { Initial = new(0,0,100,0), Traffic = { obj } };
                b.LoadScenario(scenario); b.Run(seconds); return b.Model.Collided;
            }
            var initialBench = new Bench();
            initialBench.LoadScenario(new ScenarioDefinition { Initial = new(0,0,100,0), Traffic = { new("Contact", "Car", 0, 0, 0) } });
            bool initial = initialBench.Model.Collided && Collides(new("Contact", "Car", 0, 0, 0), .02);
            bool lateral = Collides(new("Cut in", "Car", -1, -3, 0, 1, 0, 3), 3);
            bool adjacent = !Collides(new("Adjacent", "Car", -1, -3, 0), 3);
            // -6 m is still inside the combined nominal ego/fellow footprint; -9 m is clear.
            bool cleared = !Collides(new("Cleared", "Car", -9, 0, 0), 3);
            var contactScenario = new ScenarioDefinition { Name="Contact fixture", Initial=new(0,0,100,0), Traffic={new("Contact","Car",0,0,0)} };
            var seq = new TestSequence { Name="No collision must fail", Blocks={
                new(){Kind=BlockKind.LoadScenario,Text=contactScenario.Name},
                new(){Kind=BlockKind.Check,Variable="Simulation/Collision",Operator="==",Value=0} } };
            bool automation = SequenceRunner.Run(seq, scenarios:[contactScenario]).Verdict == Verdict.Failed;
            return (initial && lateral && adjacent && cleared && automation, $"initial={initial}; lateral={lateral}; adjacent clear={adjacent}; longitudinal clear={cleared}; no-collision assertion fails={automation}");
        });
        Test("REVIEW-123-WAVEFORM-NULL", "Missing waveform specification is a controlled validation failure", () =>
        {
            var block = new TestBlock { Kind=BlockKind.Waveform, Variable="ACC/SetSpeed", Time=.1, Text=null! };
            var problem = SequenceRunner.ValidateBlock(block, new Bench().Variables);
            return (problem?.Contains("waveform specification") == true, problem ?? "Unexpected acceptance");
        });
        Test("POWER-001", "Virtual KL30/KL15 source drives ECU and debounced diagnostic; disable restores manual inputs", () =>
        {
            var b = new Bench(); var v = b.Variables;
            v.Write("Vehicle/Input/SupplyVoltage", 12);
            v.Write("Power/Enable", 1); b.Step();
            bool enabled = v.Read("Power/KL30") == 13.5 && v.Read("Power/KL15") == 13.5 && v.Read("ECU/BMS/Online") == 1;
            v.Write("Power/Crank", 1); b.Run(.08);
            bool debounce = v.Read("Diagnostics/Supply/UnderVoltageStatus") == 0;
            b.Step();
            bool crank = v.Read("Power/KL30") == 7 && v.Read("ECU/BMS/Online") == 0 && v.Read("Diagnostics/Supply/UnderVoltageStatus") == 9;
            v.Write("Power/Crank", 0); b.Step();
            bool recover = v.Read("ECU/BMS/Online") == 1 && v.Read("Diagnostics/Supply/UnderVoltageStatus") == 8;
            v.Write("Power/Ignition", 0); b.Step();
            bool ignition = v.Read("Power/KL30") == 13.5 && v.Read("Power/KL15") == 0 && v.Read("ECU/BMS/Online") == 0;
            v.Write("Power/Ignition", 1); v.Write("Power/GroundConnected", 0); b.Step();
            bool ground = v.Read("Power/KL30") == 0 && v.Read("Vehicle/Input/SupplyVoltage") == 0 && v.Read("ECU/BMS/Online") == 0;
            v.Write("Power/GroundConnected", 1); v.Write("Power/NominalVoltage", 17); b.Run(.1);
            bool over = v.Read("Diagnostics/Supply/OverVoltageStatus") == 9;
            v.Write("Power/Enable", 0); b.Step();
            bool released = v.Read("Power/Active") == 0 && v.Read("Vehicle/Input/SupplyVoltage") == 12 && v.Read("ECU/BMS/Online") == 1;
            bool journal = b.Events.Entries.Any(x => x.Kind == "PowerVoltageChanged") && b.Events.Entries.Any(x => x.Kind == "PowerSourceReleased");
            return (enabled && debounce && crank && recover && ignition && ground && over && released && journal,
                $"enable={enabled}; debounce={debounce}; crank={crank}; recovery={recover}; KL15={ignition}; KL31={ground}; over={over}; release={released}; journal={journal}");
        });
        Test("POWER-002", "Persisted power defaults, reset, failed build and legacy manual mode", () =>
        {
            var project = new HilProject();
            project.Configuration.PowerSupply = new() { Enabled = true, NominalVoltage = 12.4, CrankVoltage = 6, Ignition = false };
            var reopened = HilProject.FromJson(project.ToJson());
            var b = new Bench(); var v = b.Variables;
            bool loaded = b.LoadApplication(reopened.Configuration).Success && v.Read("Power/KL30") == 12.4 && v.Read("Power/KL15") == 0;
            v.Write("Power/Ignition", 1); v.Write("Power/Crank", 1); b.Step();
            bool crank = v.Read("Power/KL30") == 6;
            b.Reset();
            bool reset = v.Read("Power/KL30") == 12.4 && v.Read("Power/Crank") == 0 && v.Read("Power/KL15") == 0;
            reopened.Configuration.PowerSupply = new() { Enabled = true, NominalVoltage = 6, CrankVoltage = 10 };
            bool rejected = !b.LoadApplication(reopened.Configuration).Success && v.Read("Power/KL30") == 12.4;
            var legacy = SignalChainProject.FromJson("{}");
            b.UnloadApplication(); b.Reset(); v.Write("Vehicle/Input/SupplyVoltage", 8); b.Step();
            bool manual = !legacy.PowerSupply.Enabled && v.Read("Power/Active") == 0 && v.Read("Vehicle/Input/SupplyVoltage") == 8;
            return (loaded && crank && reset && rejected && manual, $"loaded={loaded}; crank={crank}; reset={reset}; rejected={rejected}; legacy/manual={manual}");
        });
        Test("CFG-POWER-LIFECYCLE-001", "Power default edits invalidate the application; only rebuild changes compiled defaults", () =>
        {
            var cfg = SignalChainProject.Default();
            var b = new Bench();
            var v = b.Variables;
            cfg.PowerSupply = new() { Enabled = true, NominalVoltage = 13.5, CrankVoltage = 7 };
            bool built = b.LoadApplication(cfg).Success;
            var original = cfg.PowerSupply;
            var snapshot = new ApplicationConfigurationSnapshot(cfg, b.Bus);
            var variants = new[] {
                original with { Enabled = false }, original with { NominalVoltage = 12 },
                original with { CrankVoltage = 6 }, original with { Ignition = false },
                original with { GroundConnected = false }
            };
            bool allStale = true;
            foreach (var edited in variants) { cfg.PowerSupply = edited; allStale &= !snapshot.Matches(cfg, b.Bus); }
            cfg.PowerSupply = original with { };
            bool equal = snapshot.Matches(cfg, b.Bus);
            v.Write("Power/Crank", 1); b.Step();
            bool runtimeCurrent = snapshot.Matches(cfg, b.Bus) && v.Read("Power/KL30") == 7;
            cfg.PowerSupply = original with { NominalVoltage = 12, CrankVoltage = 6, Ignition = false };
            b.Reset();
            bool stillOld = v.Read("Power/KL30") == 13.5 && v.Read("Power/KL15") == 13.5;
            bool rebuilt = b.LoadApplication(cfg).Success && v.Read("Power/KL30") == 12 && v.Read("Power/KL15") == 0;
            var replacement = new ApplicationConfigurationSnapshot(cfg, b.Bus);
            bool current = replacement.Matches(cfg, b.Bus) && !snapshot.Matches(cfg, b.Bus);
            cfg.PowerSupply = original with { NominalVoltage = 5, CrankVoltage = 7 };
            bool rejected = !b.LoadApplication(cfg).Success && !replacement.Matches(cfg, b.Bus) && v.Read("Power/KL30") == 12;
            return (built && allStale && equal && runtimeCurrent && stillOld && rebuilt && current && rejected,
                $"built={built}; all five edits stale={allStale}; equivalent={equal}; runtime current={runtimeCurrent}; old until rebuild={stillOld}; rebuilt={rebuilt}; current={current}; invalid rejected={rejected}");
        });
        Test("CFG-OBSERVER-UNLOAD-001", "Unload discards old observer tasks; a new application or project owns its own schedule", () =>
        {
            var b = new Bench();
            var config = SignalChainProject.Default();
            config.ObserverTasks = [new("Old", 5, 0, "Plant/EgoSpeed")];
            bool loaded = b.LoadApplication(config).Success;
            b.Run(.1);
            bool executed = b.ObserverTasks.Snapshot().Single().Releases == 20;
            b.UnloadApplication();
            b.Run(.1);
            bool unloaded = !b.HasLoadedApplication && b.ObserverTasks.Snapshot().Count == 0;
            config.ObserverTasks = [new("New", 10, 0, "Plant/EgoSpeed")];
            bool rebuilt = b.LoadApplication(config).Success;
            b.Run(.1);
            var next = b.ObserverTasks.Snapshot().Single();
            bool fresh = next.Name == "New" && next.Releases == 10;
            var project = new HilProject();
            project.Configuration.ObserverTasks = [new("Preview", 20, 0)];
            project.ApplyTo(b);
            b.Run(.1);
            var preview = b.ObserverTasks.Snapshot().Single();
            bool previewOnly = !b.HasLoadedApplication && preview.Name == "Preview" && preview.Releases == 5;
            return (loaded && executed && unloaded && rebuilt && fresh && previewOnly,
                $"loaded={loaded}; old releases={executed}; unloaded={unloaded}; new only={fresh}; incoming preview={previewOnly}");
        });
        Test("POWER-003", "Offline Automation drives power commands and verifies actual diagnostic evidence", () =>
        {
            var seq = new TestSequence { Name = "Power cycling", Blocks = {
                new() { Kind = BlockKind.Write, Variable = "Power/Enable", Value = 1 },
                new() { Kind = BlockKind.Write, Variable = "Power/Crank", Value = 1 },
                new() { Kind = BlockKind.Wait, Time = .1 },
                new() { Kind = BlockKind.Check, Variable = "Diagnostics/Supply/UnderVoltageStatus", Value = 9 },
                new() { Kind = BlockKind.Write, Variable = "Power/Crank", Value = 0 },
                new() { Kind = BlockKind.Wait, Time = .02 },
                new() { Kind = BlockKind.Check, Variable = "ECU/BMS/Online", Value = 1 },
                new() { Kind = BlockKind.Check, Variable = "Diagnostics/Supply/UnderVoltageStatus", Value = 8 },
                new() { Kind = BlockKind.Write, Variable = "Power/Enable", Value = 0 }
            } };
            var run = SequenceRunner.Run(seq);
            return (run.Verdict == Verdict.Passed && run.Blocks.Count(b => b.Verdict == Verdict.Passed) == 3, run.Summary);
        });
        Test("POWER-004", "Interrupted live power commands are disclosed without advancing or silently resetting the platform", () =>
        {
            var project = new HilProject();
            var scenario = project.Scenarios.First();
            var b = new Bench();
            if (!b.LoadApplication(project.Configuration).Success) return (false, "Application did not load");
            var seq = new TestSequence { Name = "Abort crank", Blocks = {
                new() { Kind = BlockKind.LoadScenario, Text = scenario.Name },
                new() { Kind = BlockKind.Write, Variable = "$PowerEnable", Value = 1 },
                new() { Kind = BlockKind.Write, Variable = "Power/Crank", Value = 1 },
                new() { Kind = BlockKind.Wait, Time = 10 }
            } };
            var aliases = new Dictionary<string, string> { ["PowerEnable"] = "Power/Enable" };
            using var cancellation = new CancellationTokenSource();
            var run = SequenceRunner.RunOnPlatformAsync(seq, b, project.Configuration, project.Scenarios, aliases,
                update: downloaded => { if (!downloaded) cancellation.Cancel(); return Task.CompletedTask; },
                cancellationToken: cancellation.Token).GetAwaiter().GetResult();
            bool interrupted = run.Verdict == Verdict.Aborted && b.Time == .02
                && b.Variables.Read("Power/Crank") == 1 && b.Variables.Read("Power/KL30") == 7
                && run.ResidualElectricalFaults.SingleOrDefault()?.Contains("Crank=1") == true
                && run.Blocks.Last().Evidence.Contains("Virtual power commands remain changed")
                && SequenceRunner.HtmlReport([run]).Contains("Virtual power commands remain changed");
            b.Reset();
            bool reset = b.Variables.Read("Power/Crank") == 0 && b.Variables.Read("Power/Enable") == 0;
            seq.Blocks.RemoveAt(3);
            seq.Blocks.Add(new() { Kind = BlockKind.Write, Variable = "Power/Crank", Value = 0 });
            seq.Blocks.Add(new() { Kind = BlockKind.Write, Variable = "Power/Enable", Value = 0 });
            seq.Blocks.Add(new() { Kind = BlockKind.Check, Variable = "Power/Crank", Value = 1 });
            var clean = SequenceRunner.RunOnPlatformAsync(seq, b, project.Configuration, project.Scenarios, aliases).GetAwaiter().GetResult();
            return (interrupted && reset && clean.Verdict == Verdict.Failed && clean.ResidualElectricalFaults.Count == 0,
                $"aborted={interrupted}; reset={reset}; clean failure={clean.Verdict}; residual={clean.ResidualElectricalFaults.Count}");
        });
        Test("AUT-OFFLINE-CANCEL", "Offline cancellation stops on virtual clock boundary", () =>
        {
            using var cancellation = new CancellationTokenSource();
            var sequence = new TestSequence { Blocks = { new() { Kind = BlockKind.Wait, Time = 3599 } } };
            double last = 0;
            var r = SequenceRunner.Run(sequence, cancellationToken: cancellation.Token, progress: t => { last = t; cancellation.Cancel(); });
            return (r.Verdict == Verdict.Aborted && r.VirtualDuration < 3599 && last >= .99 && last <= 1.01,
                $"verdict={r.Verdict}; virtual duration={r.VirtualDuration}; progress={last}");
        });
        Test("AUT-EVAL-LOOP", "Loop evaluations use their own iteration for explicit and until-now windows", () =>
        {
            var scenario = ScenarioLibrary.BuiltIn().Single(s => s.Name == "Manual follow (default)");
            bool ok = true;
            var evidence = new List<string>();
            foreach (double end in new[] { 2.0, 0.0 })
            {
                var r = SequenceRunner.Run(EvaluationLoopProbe(scenario.Name, end));
                var rows = r.Blocks.Where(b => b.Index == 4).ToArray();
                ok &= rows.Select(b => b.Verdict).SequenceEqual(new[] { Verdict.Passed, Verdict.Failed, Verdict.Failed })
                    && rows[2].Plot is { WindowStart: > 4, WindowEnd: > 5.99 }
                    && rows[2].Evidence.Contains("Iteration-relative");
                evidence.Add(string.Join("/", rows.Select(b => b.Verdict)));
            }
            return (ok, string.Join("; ", evidence));
        });
        Test("AUT-EVAL-ZERO", "Phase zero setup stimulus and window-start diagnostic", () =>
        {
            var s = new TestSequence { Blocks = {
                new() { Kind = BlockKind.LoadScenario, Text = "Manual follow (default)" },
                new() { Kind = BlockKind.Write, Variable = "ACC/SetSpeed", Value = 30 },
                new() { Kind = BlockKind.Wait, Time = 2 },
                new() { Kind = BlockKind.EvaluateBand, Variable = "ACC/SetSpeed", Value = 25, Value2 = 35, Time2 = 2 },
                new() { Kind = BlockKind.EvaluateBand, Variable = "ACC/SetSpeed", Value = 25, Value2 = 35, Time = 3 }
            } };
            var r = SequenceRunner.Run(s);
            var first = r.Blocks.Single(b => b.Index == 3);
            var second = r.Blocks.Single(b => b.Index == 4);
            return (first.Verdict == Verdict.Passed && second.Verdict == Verdict.Error && second.Evidence.Contains("window starts at 3.00"),
                first.Evidence + "; " + second.Evidence);
        });
        Test("REVIEW-EVAL-QUALITY", "Evaluation cannot pass invalid calculated evidence and preserves genuine zero", () =>
        {
            var s = new TestSequence { Name="Quality evaluation", Blocks = {
                new() { Kind=BlockKind.Wait, Time=.02 },
                new() { Kind=BlockKind.EvaluateBand, Variable="Calculated/Probe", Value=-1, Value2=1 } } };
            var invalid = SequenceRunner.Run(s, calculatedVariables:[new("Probe","1/0")]);
            var valid = SequenceRunner.Run(s, calculatedVariables:[new("Probe","0")]);
            return (invalid.Verdict==Verdict.Error && invalid.Blocks.Any(b=>b.Evidence.Contains("Invalid recorded evidence")) && valid.Verdict==Verdict.Passed, $"invalid={invalid.Verdict}; genuine zero={valid.Verdict}");
        });
        Test("SIM-001","Fixed virtual time",()=>{
            var s=new Simulation(); for(int i=0;i<500;i++)s.Step();
            return (Math.Abs(s.Current.Time-10)<1e-8,$"time={s.Current.Time:F6} s"); });
        Test("ACC-001","Following response",()=>{
            var s=new Simulation(); for(int i=0;i<500;i++)s.Step();
            return (s.Current.EgoSpeed<22.22 && s.Current.Gap>0,$"speed={s.Current.EgoSpeed:F3} m/s; gap={s.Current.Gap:F3} m"); });
        Test("AEB-001","Toy model TTC threshold",()=>{
            var s=new Simulation(); s.Reset(new(20,0,10,20)); var x=s.Step();
            return (x.Mode=="AEB demo" && x.Accel==-6,$"mode={x.Mode}; accel={x.Accel} m/s^2"); });
        Test("FI-001","Radar loss fallback",()=>{
            var s=new Simulation(); s.Step(); s.RadarValid=false; var x=s.Step();
            return (!x.RadarValid && x.Accel==0 && x.Mode=="Radar unavailable",x.Mode); });
        Test("FI-002","Radar recovery",()=>{
            var s=new Simulation(); s.RadarValid=false; s.Step(); s.RadarValid=true; var x=s.Step();
            return (x.RadarValid && x.Mode=="ACC",x.Mode); });
        Test("CFG-001","Reject invalid scenario",()=>{
            try { new Simulation().Reset(new(Gap:-1)); return (false,"Invalid gap accepted"); }
            catch(ArgumentOutOfRangeException) {return (true,"Invalid gap rejected");} });
        Test("SIM-002","Repeatable reset",()=>{
            var s=new Simulation(); var first=s.Step(); s.Reset(); var second=s.Step();
            return (first==second,"First sample equality after reset"); });
        Test("MOT-001","Ego travel integration",()=>{
            var s=new Simulation(); var initial=s.Current.EgoSpeed; var sample=s.Step();
            var expected=(initial+sample.EgoSpeed)*0.5*Simulation.StepSeconds;
            return (Math.Abs(s.EgoTravel-expected)<1e-9 && s.EgoTravel>0,$"travel={s.EgoTravel:F6} m; expected={expected:F6} m"); });
        Test("MOT-002","Travel reset and repeatability",()=>{
            var s=new Simulation(); for(int i=0;i<100;i++)s.Step(); var travel=s.EgoTravel;
            s.Reset(); var reset=s.EgoTravel==0; for(int i=0;i<100;i++)s.Step();
            return (reset && travel>0 && Math.Abs(s.EgoTravel-travel)<1e-9,$"travel={travel:F6} m; reset={reset}"); });
        Test("MOT-003","Gap changes consistently with travel",()=>{
            var s=new Simulation(); var initial=s.Current.Gap; var x=s.Step();
            var expected=initial+x.LeadSpeed*Simulation.StepSeconds-s.EgoTravel;
            return (Math.Abs(x.Gap-expected)<1e-9,$"gap={x.Gap:F6} m; expected={expected:F6} m"); });
        Test("MOT-004","Timed pedestrian crossing",()=>{
            var before=SceneMotion.Position(-4,-25,0,0,1,2,4,2,0);
            var middle=SceneMotion.Position(-4,-25,0,0,4,2,4,2,0);
            var after=SceneMotion.Position(-4,-25,0,0,10,2,4,2,0);
            return (before==(-4d,-25d)&&middle==(0d,-25d)&&after==(4d,-25d),$"before={before}; middle={middle}; after={after}"); });
        Test("MOT-005","Signal and trajectory composition",()=>{
            var pose=SceneMotion.Position(0,-4.4,30,-1,3,1,5,0,2);
            return (Math.Abs(pose.Z+30.4)<1e-9&&pose.X==0,$"pose={pose}"); });
        Test("MOT-006","Trajectory reset and invalid input",()=>{
            var reset=SceneMotion.Position(0,-20,0,0,0,0,5,1,2);
            try { SceneMotion.Position(0,0,0,0,1,0,-1,0,0); return (false,"Negative duration accepted"); }
            catch(ArgumentOutOfRangeException){return (reset==(0d,-20d),"Reset pose restored; invalid duration rejected");} });
        Test("ECU-001", "All ECU domains expose bounded live signals and fault controls", () =>
        {
            var b = new Bench();
            b.Run(1);
            var vars = b.Variables;
            bool initial = VehicleEcuSimulation.Domains.All(d => vars.Read("ECU/"+d+"/Online")==1);
            vars.Write("ECU/ABS/InjectFault",1);
            b.Step();
            bool isolation = vars.Read("ECU/ABS/FaultActive")==1 && vars.Read("ECU/ABS/Online")==0 &&
                vars.Read("ECU/ABS/BrakePressure")==0 && vars.Read("ECU/ECM/Online")==1;
            vars.Write("Vehicle/Input/SupplyVoltage",7);
            b.Step();
            bool underVoltage = VehicleEcuSimulation.Domains.All(d => vars.Read("ECU/"+d+"/FaultActive")==1 &&
                vars.Read("ECU/"+d+"/Online")==0);
            b.Reset();
            bool reset = VehicleEcuSimulation.Domains.All(d=>vars.Read("ECU/"+d+"/FaultActive")==0 && vars.Read("ECU/"+d+"/Online")==1);
            bool bounded = vars.All.Where(v=>v.Path.StartsWith("ECU/")).All(v=>double.IsFinite(v.Read()) && v.Read()>=v.Min && v.Read()<=v.Max);
            return (initial && isolation && underVoltage && reset && bounded, $"domains={VehicleEcuSimulation.Domains.Count}; local fault={isolation}; under-voltage={underVoltage}; reset={reset}");
        });
        foreach (string domain in VehicleEcuSimulation.Domains)
        {
            Test("ECU-ISOLATION-" + domain, "Individual virtual fault isolation and recovery: " + domain, () =>
            {
                var b = new Bench(); var v = b.Variables;
                double Read(string d, string leaf) => v.Read("ECU/" + d + "/" + leaf);
                bool State(string? faulted) => VehicleEcuSimulation.Domains.All(d =>
                    Read(d, "Online") == (d == faulted ? 0 : 1) &&
                    Read(d, "FaultActive") == (d == faulted ? 1 : 0));
                bool Bounded() => v.All.Where(x => x.Path.StartsWith("ECU/", StringComparison.Ordinal))
                    .All(x => double.IsFinite(x.Read()) && x.Read() >= x.Min && x.Read() <= x.Max);
                b.Step(); bool healthy = State(null) && Bounded();
                v.Write("ECU/" + domain + "/InjectFault", 1);
                b.Step(); bool fault = State(domain) && Bounded();
                v.Write("ECU/" + domain + "/InjectFault", 0);
                b.Step(); bool recovery = State(null) && Bounded();
                v.Write("ECU/" + domain + "/InjectFault", 1); b.Step(); b.Reset();
                bool reset = State(null) && Read(domain, "InjectFault") == 0 && Bounded();
                return (healthy && fault && recovery && reset,
                    $"domain={domain}; healthy={healthy}; isolated fault={fault}; recovery={recovery}; reset={reset}");
            });
        }
        Test("ECU-002", "EV charging, ABS stimulus and synchronized recorder", () =>
        {
            var b = new Bench();
            var v = b.Variables;
            b.Recorder.Channels.Clear();
            b.Recorder.Channels.AddRange(["ECU/BMS/SOC","ECU/ABS/Active","ECU/ECM/EngineSpeed"]);
            b.Recorder.Start();
            double initial = v.Read("ECU/BMS/SOC");
            v.Write("Vehicle/Input/ChargePlug",1);
            v.Write("Vehicle/Input/Brake",80);
            v.Write("Vehicle/Input/RoadFriction",0.2);
            b.Run(1);
            var capture = b.Recorder.Stop();
            bool charge = v.Read("ECU/BMS/SOC")>initial && v.Read("ECU/BMS/PackCurrent")<0 &&
                v.Read("ECU/OBC/ChargePower")>0;
            bool abs = v.Read("ECU/ABS/Active")==1 && v.Read("ECU/ABS/WheelSpeedFL")<v.Read("ECU/ABS/WheelSpeedRL");
            return (charge && abs && capture.Channels.Count==3 && capture.SampleCount>1 &&
                Math.Abs(capture.Time[^1]-b.Time)<1e-8, $"charging={charge}; ABS={abs}; samples={capture.SampleCount}");
        });
        Test("ECU-004", "ECU observer hot path does not allocate and preserves deterministic reset", () =>
        {
            var observer = new VehicleEcuSimulation();
            var registry = new VariableRegistry();
            observer.Register(registry);
            var sample = new Simulation().Current;
            for (int i = 0; i < 10000; i++) observer.Advance(sample, 0, Simulation.StepSeconds);
            observer.Reset();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 3000; i++) observer.Advance(sample, 0, Simulation.StepSeconds);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            var expected = registry.All.Select(v => v.Read()).ToArray();
            observer.Reset();
            for (int i = 0; i < 3000; i++) observer.Advance(sample, 0, Simulation.StepSeconds);
            bool repeat = registry.All.Select(v => v.Read()).SequenceEqual(expected);
            return (allocated == 0 && repeat, $"observer allocated={allocated} bytes/3000 steps; repeatable={repeat}");
        });
        Test("ECU-003", "ECU measurement dashboard variable bindings survive project round trip", () =>
        {
            var b = new Bench();
            var p = HilProject.FromJson(new HilProject().ToJson());
            var dashboards = p.Layout.Where(i=>i.Variables.Any(v=>v.StartsWith("ECU/"))).ToList();
            bool all = dashboards.SelectMany(i=>i.Variables).All(b.Variables.Contains) &&
                VehicleEcuSimulation.Domains.All(d=>dashboards.Any(i=>i.Variables.Contains("ECU/"+d+"/FaultActive")));
            return (all && dashboards.Select(i=>i.Layout).Distinct().Count()==6, $"ECU instruments={dashboards.Count}; layouts={dashboards.Select(i=>i.Layout).Distinct().Count()}");
        });
        foreach (var (recipe, scenario) in PracticalEcuLabs.Create())
        {
            Test("PRACTICAL-" + recipe.Name, "Learner ECU lab: offline/shared bench, captured evidence, persisted recipe and negative control", () =>
            {
                var project = new HilProject { Sequences = [recipe], Scenarios = [scenario], ActiveScenario = scenario.Name };
                var reopened = HilProject.FromJson(project.ToJson());
                var b = new Bench();
                reopened.ApplyTo(b);
                bool build = b.LoadApplication(reopened.Configuration).Success;
                var seq = reopened.Sequences.Single();
                var offline = SequenceRunner.Run(seq, reopened.Scenarios, b.Model.Parameters,
                    b.Bus, b.Scenario, application: reopened.Configuration);
                var live = SequenceRunner.RunOnPlatformAsync(seq, b, reopened.Configuration, reopened.Scenarios).GetAwaiter().GetResult();
                bool Evidence(SequenceResult run)
                {
                    var data = run.TriggeredCaptures.LastOrDefault()?.Data;
                    return run.Verdict == Verdict.Passed && data is not null && data.SampleCount >= 3 &&
                        data.Channels.Select(c => c.Path).SequenceEqual(seq.TriggeredCapture!.Channels) &&
                        data.Values.All(v => v.All(double.IsFinite)) &&
                        data.Values.Any(v => v.Max() > v.Min()) &&
                        SequenceRunner.HtmlReport([run]).Contains("Triggered capture (separate from default evidence)");
                }
                var negative = seq.Clone();
                var check = negative.Blocks.First(x => x.Kind == BlockKind.Check);
                check.Operator = "=="; check.Value = 999999; check.Tolerance = 0;
                var bad = SequenceRunner.Run(negative, reopened.Scenarios, application: reopened.Configuration);
                bool negativeRejected = bad.Verdict == Verdict.Failed && bad.Blocks.Any(x => x.Verdict == Verdict.Failed);
                return (build && Evidence(offline) && Evidence(live) && negativeRejected,
                    $"build={build}; offline={offline.Verdict}; shared={live.Verdict}; capture offline/shared={Evidence(offline)}/{Evidence(live)}; wrong expectation={bad.Verdict}; failed blocks={string.Join("; ", offline.Blocks.Concat(live.Blocks).Where(x => x.Verdict is Verdict.Failed or Verdict.Error).Select(x => x.Evidence))}");
            });
        }
        AddVehicleDynamicsTests(Test);
        AddFmuMetadataTests(Test);
        AddToolchainTests(Test);
        AddRecorderEdgeTests(Test);
        AddDbcCodecTests(Test);
        AddDbcMuxTests(Test);
        AddLdfPreviewTests(Test);
        AddReview58Tests(Test);
        AddReview58RobustnessTests(Test);
        AddAscReplayTests(Test);
        AddAliveCounterTests(Test);
        AddRadarMappingTests(Test);
        AddProjectPersistenceTests(Test);
        AddVirtualA2lTests(Test);
        AddCalculatedVariableTests(Test);
        AddBusNavigatorTests(Test);
        AddEvaluationLibraryTests(Test);
        return results;
    }
    public static string ToCsv(IEnumerable<TestResult> results)
    {
        static string Q(string x)=>"\""+x.Replace("\"","\"\"")+"\"";
        var b=new StringBuilder("id,name,result,evidence\n");
        foreach(var r in results) b.AppendJoin(',',Q(r.Id),Q(r.Name),r.Passed?"PASS":"FAIL",Q(r.Evidence)).Append('\n');
        return b.ToString();
    }
}
