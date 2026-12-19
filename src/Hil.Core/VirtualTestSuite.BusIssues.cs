using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddBusIssueTests(Action<string, string, Func<(bool, string)>> Test)
    {
        Test("RBS-FIRST-DEADLINE", "Never-received radar frame times out at deadline, not one 20 ms step early", () =>
        {
            var b = new Bench();
            b.Bus.DisabledMessages.Add("RDR_Object");
            b.Run(0.06);
            var before = b.Events.Entries.Where(e => e.Kind == "CanRxTimeout").ToArray();
            bool notEarly = before.Length == 0;
            b.Run(0.02);
            var timedOut = b.Events.Entries.Where(e => e.Kind == "CanRxTimeout").ToArray();
            bool atDeadline = timedOut.Length == 1 &&
                Math.Abs(timedOut[0].VirtualTime - 0.06) < 1e-8 &&
                timedOut[0].Path == Bench.RadarValidityInput;
            b.Bus.DisabledMessages.Clear();
            b.Run(0.04);
            var recovered = b.Events.Entries.Where(e => e.Kind == "CanRxRecovered").ToArray();
            bool didRecover = recovered.Length == 1 && recovered[0].VirtualTime >= 0.08;
            return (notEarly && atDeadline && didRecover,
                $"beforeDeadline={before.Length}; timeout={string.Join(",", timedOut.Select(e => e.VirtualTime))}; recovery={recovered.Length}");
        });


        Test("BUS-11-FORMAT", "Native capture preserves extended CAN FD records and rejects invalid order", () =>
        {
            var raw = new byte[12];
            raw[11] = 0xA5;
            var input = new[] { new CanFrame(.004, 0x98FECA15u, "", raw, "Tx", ""),
                new CanFrame(.0065, 0x111, "", new byte[] { 1, 2 }, "Tx", "") };
            var bus = new VirtualCanBus();
            bus.ArmReplay(VirtualBusCapture.Write(input), .1);
            bus.Process(.1, new Bench().Variables, windowSeconds: .02);
            var replayed = bus.Trace.ToArray();
            var preserved = replayed.Length == 2 && replayed[0].Extended && replayed[0].CanId == 0x18FECA15
                && replayed[0].Data.SequenceEqual(raw) && Math.Abs(replayed[1].Time - .1025) < 1e-9;
            var rejected = Throws<InvalidDataException>(() => VirtualBusCapture.Write(input.Reverse()));
            return (preserved && rejected, $"Extended FD retained={preserved}; invalid order rejected={rejected}");
        });

        Test("BUS-11-VIRTUAL", "Native capture replays ten seconds of virtual traffic with unchanged IDs, payloads and timing", () =>
        {
            var source = new Bench();
            source.Run(10);
            var initial = source.Bus.Trace.ToArray();
            var saved = VirtualBusCapture.Write(initial);
            var reopened = VirtualBusCapture.Read(saved);
            var recipient = new Bench();
            recipient.Bus.ArmReplay(saved, recipient.Time);
            recipient.Run(10.02);
            var received = recipient.Bus.Trace.ToArray();
            bool equal = initial.Length > 1000 && reopened.Length == initial.Length && received.Length == initial.Length
                && received.Zip(initial).All(pair => pair.First.Id == pair.Second.Id &&
                    pair.First.Data.SequenceEqual(pair.Second.Data) && Math.Abs(pair.First.Time - (pair.Second.Time - initial[0].Time)) < .001 &&
                    pair.First.Direction == "Rx" && pair.First.Name == pair.Second.Name);
            bool delivered = !recipient.Bus.IsTimedOut("RDR_Object", 10.02);
            bool complete = recipient.Bus.ReplayComplete;
            recipient.Bus.StopReplay();
            recipient.Run(.12);
            bool resuming = recipient.Bus.Trace.Reverse().Take(8).Any(f => f.Direction == "Tx");
            return (equal && delivered && complete && resuming,
                $"Frames={received.Length}; identical={equal}; DBC receive={delivered}; complete={complete}; restbus resumed={resuming}");
        });


        Test("TC-BUS-03", "DBC cyclic timing uses defaults, honors explicit overrides and starts on phase", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 100 Uses_Default: 8 A
                 SG_ X : 0|8@1+ (1,0) [0|255] "" B
                BO_ 101 Explicit_50ms: 8 A
                 SG_ Y : 0|8@1+ (1,0) [0|255] "" B
                BO_ 102 Noncyclic_Override: 1 A
                BO_ 103 Explicit_Zero_Delay: 1 A
                BA_DEF_ BO_ "GenMsgCycleTime" INT 0 10000;
                BA_DEF_ BO_ "GenMsgStartDelayTime" INT 0 10000;
                BA_DEF_DEF_ "GenMsgCycleTime" 100;
                BA_DEF_DEF_ "GenMsgStartDelayTime" 3;
                BA_ "GenMsgCycleTime" BO_ 101 50;
                BA_ "GenMsgStartDelayTime" BO_ 101 7;
                BA_ "GenMsgCycleTime" BO_ 102 0;
                BA_ "GenMsgStartDelayTime" BO_ 103 0;
                """);
            var b = new Bench();
            b.Bus.Load(db, Array.Empty<SignalMapping>());
            b.Run(1);
            var a = b.Bus.Trace.Where(f => f.Id == 100).Select(f => f.Time).ToArray();
            var e = b.Bus.Trace.Where(f => f.Id == 101).Select(f => f.Time).ToArray();
            var exact = a.Length == 10 && a.Where((t, i) => Math.Abs(t - (.003 + i * .1)) < 1e-9).Count() == a.Length
                && e.Length == 20 && e.Where((t, i) => Math.Abs(t - (.007 + i * .05)) < 1e-9).Count() == e.Length;
            var zeros = !b.Bus.Trace.Any(f => f.Id == 102) && b.Bus.Trace.First(f => f.Id == 103).Time == 0;
            b.Bus.DisabledMessages.Add("Explicit_50ms");
            b.Run(.1);
            b.Bus.DisabledMessages.Clear();
            b.Run(.1);
            var resumed = b.Bus.Trace.Where(f => f.Id == 101 && f.Time >= 1).Select(f => f.Time).ToArray();
            return (exact && zeros && resumed.SequenceEqual(new[] { 1.107, 1.157 }),
                $"Default frames={a.Length}; explicit frames={e.Length}; exact delayed phase={exact}; zero overrides={zeros}; resumed={resumed.Length}");
        });

        Test("TC-BUS-03-SENDTYPE", "DBC send types honor enum/default and warn on unsupported schedules", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 100 Defaults_To_Cyclic: 1 A
                BO_ 101 Event: 1 A
                BO_ 102 Delayed: 1 A
                BO_ 103 Mixed: 1 A
                BA_DEF_ BO_ "GenMsgSendType" ENUM "onWrite", "cyclic";
                BA_DEF_DEF_ "GenMsgSendType" "cyclic";
                BA_DEF_DEF_ "GenMsgCycleTime" 100;
                BA_ "GenMsgSendType" BO_ 101 0;
                BA_ "GenMsgSendType" BO_ 102 1;
                BA_ "GenMsgStartDelayTime" BO_ 102 650;
                BA_ "GenMsgSendType" BO_ 103 "cyclicAndSpontaneous";
                """);
            var bus = new VirtualCanBus(db, Array.Empty<SignalMapping>());
            var noPrematureTimeout = !bus.IsTimedOut("Delayed", .949) && bus.IsTimedOut("Delayed", .950)
                && !bus.IsTimedOut("Event", 30);
            bus.Process(0, new VariableRegistry(), windowSeconds: 1);
            // #117: cyclicAndSpontaneous keeps its 100 ms cycle; an unchanged payload adds no event frames.
            var noEvents = bus.Trace.All(f => f.Id is 100 or 102 or 103)
                && bus.Trace.First(f => f.Id == 102).Time == .650 && bus.Trace.Count(f => f.Id == 103) == 10;
            var warned = db.Warnings.Count == 1 && db.Warnings.Any(w => w.Contains("onWrite", StringComparison.Ordinal));
            return (noPrematureTimeout && noEvents && warned,
                $"Unsupported send type warnings={db.Warnings.Count}; cyclic frames only, mixed type cyclic={noEvents}; delayed timeout gate={noPrematureTimeout}");
        });


        Test("BUS-83-CHANGE", "On-change encoded payload and minimum interval; manual sends, suppression and timeout behavior", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 100 Change: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 101 Manual: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BA_DEF_ BO_ "GenMsgSendType" ENUM "cyclic","onChange","onWrite";
                BA_ "GenMsgSendType" BO_ 100 1;
                BA_ "GenMsgDelayTime" BO_ 100 60;
                BA_ "GenMsgSendType" BO_ 101 2;
                """);
            var b = new Bench(); var v = b.Variables;
            var bus = new VirtualCanBus(db,[new("Change/V","ACC/SetSpeed",MappingDirection.ModelToBus),new("Manual/V","ACC/SetSpeed",MappingDirection.ModelToBus)]);
            v.Write("ACC/SetSpeed",50); bus.Process(0,v,windowSeconds:.02);
            bus.Process(.02,v,windowSeconds:.02); v.Write("ACC/SetSpeed",51); bus.Process(.04,v,windowSeconds:.02); bus.Process(.06,v,windowSeconds:.02);
            bus.Process(.12,v,windowSeconds:.02); bool changes = bus.Trace.Count==2 && bus.Trace.Last().Time==.06 && bus.Trace.Last().Data[0]==51 && !bus.IsTimedOut("Change",100);
            bus.QueueSendOnce("Manual"); bus.QueueSendOnce("Manual"); bus.Process(.14,v,windowSeconds:.02);
            bool one = bus.Trace.Count==3 && bus.Trace.Last().Name=="Manual" && bus.PendingOneShotCount==0;
            bus.QueueSendOnce("Change"); bus.Process(.16,v,windowSeconds:.02); bool forced=bus.Trace.Count==4;
            bus.QueueSendOnce("Manual"); bus.DisabledMessages.Add("Manual"); bus.Process(.18,v,windowSeconds:.02); bus.DisabledMessages.Clear(); bus.Process(.20,v,windowSeconds:.02);
            bool suppressed=bus.Trace.Count==4; bus.Reset(); bus.Process(0,v,windowSeconds:.02); bool reset=bus.Trace.Count==1;
            return (changes && one && forced && suppressed && reset && db.Messages[0].MinimumSendIntervalMs==60, $"change={changes}; manual={one}; force={forced}; suppressed={suppressed}; reset={reset}");
        });
        Test("BUS-117-VECTOR-SENDTYPES", "Vector interaction-layer send types: cyclic plus change, spontaneous, if-active, counters", () =>
        {
            // Enum exactly as written by common DBC editors, including Vector's "Spontanous" spelling.
            var db = DbcDatabase.Parse("""
                BO_ 100 CycSpont: 2 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                 SG_ AliveCounter : 8|4@1+ (1,0) [0|15] "" ECU
                BO_ 101 Spont: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 102 CycIfActive: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 103 SpontDelay: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 104 IfActiveSpont: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BO_ 105 None: 1 ECU
                 SG_ V : 0|8@1+ (1,0) [0|255] "" ECU
                BA_DEF_ BO_ "GenMsgSendType" ENUM "Cyclic","Spontaneous","CyclicIfActive","SpontaneousWithDelay","CyclicAndSpontaneous","CyclicAndSpontaneousWithDelay","SpontaneousWithRepetition","CyclicIfActiveAndSpontanous","CyclicIfActiveAndSpontanousWithDelay","NoMsgSendType";
                BA_DEF_ BO_ "GenMsgCycleTime" INT 0 65535;
                BA_ "GenMsgSendType" BO_ 100 4;
                BA_ "GenMsgCycleTime" BO_ 100 100;
                BA_ "GenMsgSendType" BO_ 101 1;
                BA_ "GenMsgSendType" BO_ 102 2;
                BA_ "GenMsgCycleTime" BO_ 102 100;
                BA_ "GenMsgSendType" BO_ 103 3;
                BA_ "GenMsgDelayTime" BO_ 103 100;
                BA_ "GenMsgSendType" BO_ 104 7;
                BA_ "GenMsgCycleTime" BO_ 104 200;
                BA_ "GenMsgSendType" BO_ 105 9;
                """);
            var v = new Bench().Variables;
            var bus = new VirtualCanBus(db, db.Messages.Select(m => new SignalMapping($"{m.Name}/V", "ACC/SetSpeed", MappingDirection.ModelToBus)).ToArray());
            bus.ConfigureAliveCounters([new AliveCounterConfig("CycSpont/AliveCounter", 4)]);
            v.Write("ACC/SetSpeed", 50);
            for (int i = 0; i < 50; i++)
            {
                if (i == 21) v.Write("ACC/SetSpeed", 60);   // change at 0.42 s, between cycle slots
                if (i == 22) v.Write("ACC/SetSpeed", 61);   // second change 20 ms later (inside SpontDelay's 100 ms)
                bus.Process(i * .02, v, windowSeconds: .02);
            }
            double[] T(string name) => bus.Trace.Where(f => f.Name == name).Select(f => Math.Round(f.Time, 3)).ToArray();
            var cyc = T("CycSpont");
            bool mixed = cyc.Length == 12 && cyc.Contains(.42) && cyc.Contains(.44) && cyc.Contains(.5) && cyc.Contains(.9)
                && db.Messages[0].HasCyclicSchedule && db.Messages[0].HasChangeSchedule && bus.IsTimedOut("CycSpont", 1.3);
            // Counter advances once per transmitted frame and is not itself a change.
            var counters = bus.Trace.Where(f => f.Name == "CycSpont").Select(f => f.Data[1] & 0xF).ToArray();
            bool counter = counters.SequenceEqual(Enumerable.Range(0, cyc.Length).Select(i => i % 16));
            bool spont = T("Spont").SequenceEqual(new[] { 0, .42, .44 });
            bool delayed = T("SpontDelay").SequenceEqual(new[] { 0, .42, .52 });
            bool ifActive = T("CycIfActive").Length == 10 && db.Messages[2].ScheduleDescription.Contains("if-active condition not simulated");
            var ifSpont = T("IfActiveSpont");
            bool ifActiveSpont = ifSpont.Length == 7 && ifSpont.Contains(.42) && ifSpont.Contains(.44);
            bool none = T("None").Length == 0 && db.Messages[5].ScheduleDescription == "manual only";
            bool warnings = db.Warnings.Count(w => w.Contains("if-active", StringComparison.Ordinal)) == 2
                && db.Warnings.Count(w => w.Contains("manual transmission only", StringComparison.Ordinal)) == 1;
            return (mixed && counter && spont && delayed && ifActive && ifActiveSpont && none && warnings,
                $"cyclic+change={string.Join(",", cyc)} ok={mixed}; counter={counter}; spontaneous={spont}; with delay={delayed}; if-active={ifActive}; if-active+change={ifActiveSpont}; none={none}; warnings={warnings}");
        });
        Test("MAP-001", "Mapping preflight rejects duplicate transmit and receive destinations", () =>
        {
            var bus = new VirtualCanBus();
            var bench = new Bench();
            // Legacy and qualified keys name the same radar signal; one direction of each is valid.
            var defaultValid = !bus.ValidateMappings(bench.Variables).Any();
            bus.Mappings.Add(new("RDR_Object/RDR_ObjValid", "Sensor/Radar/ObjValid", MappingDirection.ModelToBus));
            bus.Mappings.Add(new("ACC_Status/ACC_AebActive", "acc/radarvalidin", MappingDirection.BusToModel));
            var messages = bus.ValidateMappings(bench.Variables).ToArray();
            var both = messages.Length == 2
                && messages.Any(x => x.Contains("both supply CAN signal 'RDR_Object/RDR_ObjValid'", StringComparison.Ordinal))
                && messages.Any(x => x.Contains("both write variable 'ACC/RadarValidIn'", StringComparison.Ordinal));
            bus.Process(0, bench.Variables, windowSeconds: Simulation.StepSeconds);
            var blocked = bus.MappingFault is not null && bus.FrameCount == 0;

            var project = new HilProject { BusMappings = bus.Mappings.ToList(), RestbusEnabled = false };
            var rejected = Throws<InvalidDataException>(() => project.ApplyTo(bench));
            var unchanged = bench.Bus.Enabled && bench.Bus.Mappings.SequenceEqual(VirtualCanBus.DefaultMappings());
            return (defaultValid && both && blocked && rejected && unchanged,
                $"Legacy valid={defaultValid}; both conflicts={both}; bus blocked={blocked}; project rejected unchanged={rejected && unchanged}");
        });

        Test("MAP-002", "Invalid rows fail before execution; shared sources and explicit qualified inputs still work", () =>
        {
            var bench = new Bench();
            var bus = bench.Bus;
            bus.Mappings.Add(null!);
            bus.Mappings.Add(new(null!, "Plant/EgoSpeed", MappingDirection.ModelToBus));
            bus.Mappings.Add(new("RDR_ObjValid", " ", MappingDirection.ModelToBus));
            bus.Mappings.Add(new("RDR_ObjValid", "Plant/EgoSpeed", (MappingDirection)99));
            var problems = bus.ValidateMappings(bench.Variables).ToArray();
            var rowValidation = problems.Length == 4
                && problems.Any(x => x.Contains("is empty", StringComparison.Ordinal))
                && problems.Any(x => x.Contains("no signal", StringComparison.Ordinal))
                && problems.Any(x => x.Contains("no variable", StringComparison.Ordinal))
                && problems.Any(x => x.Contains("unknown direction", StringComparison.Ordinal));
            bench.Step();
            var blocked = bus.MappingFault is not null && bus.FrameCount == 0;
            bus.Mappings.Clear();
            bus.Mappings.Add(new("RDR_ObjValid", "Sensor/Radar/ObjValid", MappingDirection.ModelToBus));
            bus.Mappings.Add(new("ACC_Status/ACC_AebActive", "Sensor/Radar/ObjValid", MappingDirection.ModelToBus));
            bus.Mappings.Add(new("RDR_Object/RDR_ObjValid", "ACC/RadarValidIn", MappingDirection.BusToModel));
            var recovered = !bus.ValidateMappings(bench.Variables).Any();
            bench.Step();
            recovered &= bus.MappingFault is null && bus.FrameCount > 0;
            return (rowValidation && blocked && recovered,
                $"Malformed rows rejected={rowValidation}; runtime blocked={blocked}; valid fan-out/recovery={recovered}");
        });

        Test("FIX-005", "Invalid CAN timeout substitutes are rejected before changing the active bench", () =>
        {
            var b = new Bench();
            var bad = VirtualCanBus.DefaultMappings().Select(m => m.Direction == MappingDirection.BusToModel
                ? m with { TimeoutSubstitute = 5 } : m).ToList();
            var p = new HilProject { BusMappings = bad, RestbusEnabled = false };
            var original = b.Bus.Mappings.ToArray();
            var rejected = Throws<InvalidDataException>(() => p.ApplyTo(b))
                && b.Bus.Enabled && b.Bus.Mappings.SequenceEqual(original);
            b.Bus.Load(b.Bus.Database, bad);
            b.Bus.DisabledMessages.Add("RDR_Object");
            b.Bus.Process(0.2, b.Variables);
            var diagnosed = b.Bus.MappingFault?.Contains("Timeout", StringComparison.OrdinalIgnoreCase) == true;
            return (rejected && diagnosed, $"Rejected atomically={rejected}, runtime guard diagnosed={diagnosed}");
        });

        Test("FIX-007", "Sub-step CAN messages keep cadence and do not catch up after disable", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 300 F10: 8 A
                 SG_ X : 0|8@1+ (1,0) [0|255] "" B
                BO_ 301 F5: 8 A
                 SG_ Y : 0|8@1+ (1,0) [0|255] "" B
                BA_ "GenMsgCycleTime" BO_ 300 10;
                BA_ "GenMsgCycleTime" BO_ 301 5;
                """);
            var b = new Bench();
            b.Bus.Load(db, Array.Empty<SignalMapping>());
            b.Run(1);
            var fast = b.Bus.Trace.Where(f => f.Name == "F5").ToArray();
            var slow = b.Bus.Trace.Count(f => f.Name == "F10");
            var exact = fast.Where((f, i) => Math.Abs(f.Time - i * .005) < 1e-9).Count() == fast.Length;
            var ordered = b.Bus.Trace.Select(f => f.Time).SequenceEqual(b.Bus.Trace.Select(f => f.Time).Order());
            b.Bus.DisabledMessages.Add("F5");
            b.Run(.1);
            b.Bus.DisabledMessages.Clear();
            b.Run(.02);
            var resumed = b.Bus.Trace.Where(f => f.Name == "F5" && f.Time >= 1.0).ToArray();
            return (fast.Length == 200 && slow == 100 && exact && ordered && resumed.Length == 4 && resumed[0].Time == 1.1,
                $"5 ms frames={fast.Length}; 10 ms frames={slow}; resumed={resumed.Length}; ordered={ordered}");
        });

        Test("FIX-009", "Duplicate signal names require qualification and never share an override", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 100 MA: 8 A
                 SG_ CRC : 0|8@1+ (1,0) [0|255] "" B
                BO_ 101 MB: 8 A
                 SG_ CRC : 0|8@1+ (1,0) [0|255] "" B
                BA_ "GenMsgCycleTime" BO_ 100 20;
                BA_ "GenMsgCycleTime" BO_ 101 20;
                """);
            var variables = new VariableRegistry();
            double a = -1, b = -1;
            variables.Add(new Variable("A", "", VariableKind.Input, 0, 255, "", () => a, v => a = v));
            variables.Add(new Variable("B", "", VariableKind.Input, 0, 255, "", () => b, v => b = v));
            var bus = new VirtualCanBus(db, new[]
            {
                new SignalMapping("MA/CRC", "A", MappingDirection.BusToModel),
                new SignalMapping("MB/CRC", "B", MappingDirection.BusToModel),
            });
            var valid = !bus.ValidateMappings(variables).Any();
            bus.Overrides["CRC"] = 199;
            bus.Overrides["MB/CRC"] = 23;
            bus.Process(0, variables);
            return (valid && db.FindSignal("CRC") is null && a == 0 && b == 23, $"Qualified A={a}, B={b}; ambiguous ignored");
        });

        Test("FIX-010", "ASC uses the 29-bit arbitration ID and writes CAN FD records with encoded DLC", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 2566834709 EXT: 8 A
                BO_ 400 FD: 12 A
                BA_ "GenMsgCycleTime" BO_ 2566834709 10;
                BA_ "GenMsgCycleTime" BO_ 400 10;
                """);
            var bus = new VirtualCanBus(db, Array.Empty<SignalMapping>());
            bus.Process(0, new VariableRegistry());
            var records = bus.ExportAsc(new DateTime(2026, 12, 13, 14, 56, 0)).Split('\n')
                .Select(line => string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries))).ToArray();
            return (records.Any(r => r.StartsWith("0.000000 1 18FECA15x Tx d 8 ", StringComparison.Ordinal))
                && records.Any(r => r.StartsWith("0.000000 CANFD 1 Tx 190 0 0 9 12 ", StringComparison.Ordinal)),
                string.Join(" | ", records.Where(r => r.Contains(" Tx ", StringComparison.Ordinal))));
        });

        Test("FIX-013-TRACE", "Trace newest lookup and bounded reverse view stay consistent after eviction and clear", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 100 ONLY: 1 A
                BO_ 101 ONCE: 1 A
                BA_ "GenMsgCycleTime" BO_ 100 1;
                BA_ "GenMsgCycleTime" BO_ 101 1;
                """);
            var bus = new VirtualCanBus(db, Array.Empty<SignalMapping>());
            var v = new VariableRegistry();
            bus.Process(0, v);
            bus.DisabledMessages.Add("ONCE");
            bus.Process(.001, v, windowSeconds: 5.001);
            var frames = bus.LatestFrames(3).ToArray();
            var bounded = frames.Length == 3 && frames[0].Time > frames[1].Time
                && bus.Trace.Count == VirtualCanBus.TraceCapacity && bus.LatestFrame("ONCE") is null
                && ReferenceEquals(bus.LatestFrame("ONLY"), frames[0]);
            var before = bus.TraceVersion;
            bus.ClearTrace();
            var cleared = bus.LatestFrame("ONLY") is null && !bus.LatestFrames(3).Any() && bus.TraceVersion > before;
            return (bounded && cleared, $"Bounded and indexed={bounded}; cleared={cleared}");
        });
    }
}
