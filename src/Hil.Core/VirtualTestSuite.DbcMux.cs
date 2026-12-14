using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    const string BasicMuxDbc = """
        VERSION ""
        NS_ :
            SG_MUL_VAL_
        BS_:
        BU_: A B
        BO_ 321 MuxDemo: 4 A
         SG_ A0 m0 : 8|8@1+ (1,0) [0|255] "" B
         SG_ A1 m1 : 8|8@1+ (1,0) [0|255] "" B
         SG_ B1 m1 : 16|8@1+ (1,0) [0|255] "" B
         SG_ Common : 24|8@1+ (1,0) [0|255] "" B
         SG_ Mode M : 7|2@0+ (2,10) [10|16] "" B
        BA_DEF_ BO_ "GenMsgCycleTime" INT 0 10000;
        BA_ "GenMsgCycleTime" BO_ 321 20;
        """;

    static void AddDbcMuxTests(Action<string, string, Func<(bool, string)>> Test)
    {
        Test("TC-BUS-08", "DBC multiplex selector controls payload, trace, mapping and overrides", () =>
        {
            var db = DbcDatabase.Parse(BasicMuxDbc);
            var msg = db.Messages.Single();
            var vars = new VariableRegistry();
            double physicalSelector = 10, received0 = 97, received1 = 98, receivedCommon = 99;
            void Input(string path, Func<double> read, Action<double>? write = null) =>
                vars.Add(new Variable(path, "", write is null ? VariableKind.Measurement : VariableKind.Input,
                    0, 255, "", read, write));
            Input("source/mode", () => physicalSelector);
            Input("source/a0", () => 17);
            Input("source/a1", () => 33);
            Input("source/b1", () => 44);
            Input("source/common", () => 9);
            Input("target/a0", () => received0, v => received0 = v);
            Input("target/a1", () => received1, v => received1 = v);
            Input("target/common", () => receivedCommon, v => receivedCommon = v);
            var bus = new VirtualCanBus(db, new SignalMapping[]
            {
                new("MuxDemo/Mode", "source/mode", MappingDirection.ModelToBus),
                new("MuxDemo/A0", "source/a0", MappingDirection.ModelToBus),
                new("MuxDemo/A1", "source/a1", MappingDirection.ModelToBus),
                new("MuxDemo/B1", "source/b1", MappingDirection.ModelToBus),
                new("MuxDemo/Common", "source/common", MappingDirection.ModelToBus),
                new("MuxDemo/A0", "target/a0", MappingDirection.BusToModel),
                new("MuxDemo/A1", "target/a1", MappingDirection.BusToModel),
                new("MuxDemo/Common", "target/common", MappingDirection.BusToModel),
            });

            // Fixture verified independently with cantools. Values are physical, selector branches use raw IDs.
            byte[] expected0 = [0x00, 0x11, 0x00, 0x09];
            byte[] expected1 = [0x40, 0x21, 0x2C, 0x09];
            byte[] expectedUnknown = [0x80, 0x00, 0x00, 0x09];
            bus.Process(0, vars);
            var f0 = bus.LatestFrame("MuxDemo")!;
            bool zero = f0.Data.SequenceEqual(expected0) && msg.ReadMultiplexValue(f0.Data) == 0
                && f0.Decoded.Contains("A0=17") && !f0.Decoded.Contains("A1=") && !f0.Decoded.Contains("B1=")
                && received0 == 17 && received1 == 98 && receivedCommon == 9;
            // Selector override wins over its model mapping, and inactive branch overrides cannot leak into the frame.
            bus.Overrides["MuxDemo/Mode"] = 12;
            bus.Overrides["MuxDemo/A0"] = 77;
            bus.Process(0.02, vars);
            var f1 = bus.LatestFrame("MuxDemo")!;
            bool one = f1.Data.SequenceEqual(expected1) && msg.ReadMultiplexValue(f1.Data) == 1
                && f1.Decoded.Contains("A1=33") && f1.Decoded.Contains("B1=44") && !f1.Decoded.Contains("A0=")
                && received0 == 17 && received1 == 33 && receivedCommon == 9;
            bus.Overrides["MuxDemo/A1"] = 55;
            bus.Process(0.04, vars);
            bool activeOverride = bus.LatestFrame("MuxDemo")!.Data[1] == 55 && received1 == 55;
            bus.Overrides.Remove("MuxDemo/Mode");
            physicalSelector = 14;
            bus.Process(0.06, vars);
            var unknown = bus.LatestFrame("MuxDemo")!;
            bool unknownSelector = unknown.Data.SequenceEqual(expectedUnknown) &&
                msg.ReadMultiplexValue(unknown.Data) == 2 && unknown.Decoded.Contains("Mode=14") &&
                unknown.Decoded.Contains("Common=9") && !unknown.Decoded.Contains("A0=") &&
                !unknown.Decoded.Contains("A1=") && !unknown.Decoded.Contains("B1=") &&
                received0 == 17 && received1 == 55 && receivedCommon == 9;
            bool ok = db.Warnings.Count == 0 && zero && one && activeOverride && unknownSelector &&
                bus.MappingFault is null && bus.FrameCount == 4;
            return (ok, $"m0={zero}; m1={one}; override={activeOverride}; unknown common-only={unknownSelector}");
        });

        Test("BUS-MUX-002", "Only selected branches timeout; inactive mappings retain last data", () =>
        {
            var db = DbcDatabase.Parse(BasicMuxDbc);
            var vars = new VariableRegistry();
            double a0 = 17, a1 = 18, common = 19;
            void Input(string path, Func<double> read, Action<double> write) =>
                vars.Add(new Variable(path, "", VariableKind.Input, 0, 255, "", read, write));
            Input("target/a0", () => a0, v => a0 = v);
            Input("target/a1", () => a1, v => a1 = v);
            Input("target/common", () => common, v => common = v);
            var bus = new VirtualCanBus(db, new SignalMapping[]
            {
                new("MuxDemo/A0", "target/a0", MappingDirection.BusToModel, 91),
                new("MuxDemo/A1", "target/a1", MappingDirection.BusToModel, 92),
                new("MuxDemo/Common", "target/common", MappingDirection.BusToModel, 93),
            });
            var transitions = new List<(string Event, string Path)>();
            bus.InputApplied += (kind, path, _) => transitions.Add((kind, path));
            bus.DisabledMessages.Add("MuxDemo");
            bus.Process(.08, vars);
            bool initial = a0 == 17 && a1 == 18 && common == 93 &&
                transitions.SequenceEqual(new[] { ("CanRxTimeout", "target/common") });
            bus.DisabledMessages.Clear();
            bus.Overrides["MuxDemo/Mode"] = 12;
            bus.Overrides["MuxDemo/A1"] = 44;
            bus.Overrides["MuxDemo/Common"] = 7;
            bus.Process(.10, vars);
            bus.DisabledMessages.Add("MuxDemo");
            bus.Process(.16, vars);
            bool exactThreshold = a0 == 17 && a1 == 44 && common == 7;
            bus.Process(.18, vars);
            bool loss = a0 == 17 && a1 == 92 && common == 93 &&
                transitions.Contains(("CanRxTimeout", "target/a1")) &&
                !transitions.Contains(("CanRxTimeout", "target/a0"));
            bus.DisabledMessages.Clear();
            bus.Process(.20, vars);
            bool recover = a0 == 17 && a1 == 44 && common == 7 &&
                transitions.Contains(("CanRxRecovered", "target/a1"));
            bus.Overrides["MuxDemo/Mode"] = 14; // does not select a declared branch
            bus.Process(.22, vars);
            bus.DisabledMessages.Add("MuxDemo");
            bus.Process(.30, vars);
            bool unknownLoss = a0 == 17 && a1 == 44 && common == 93;
            bus.Mappings.Add(new SignalMapping("MuxDemo/A0", "target/a1", MappingDirection.BusToModel));
            bool aliasRejected = bus.ValidateMappings(vars).Any(e => e.Contains("both write variable"));
            return (initial && exactThreshold && loss && recover && unknownLoss && aliasRejected,
                $"before first frame={initial}; exact threshold={exactThreshold}; only active loss={loss}; recovery={recover}; unknown loss={unknownLoss}; alias rejected={aliasRejected}");
        });

        Test("BUS-MUX-003", "Unsupported and overlapping declarations fail rather than drop signals", () =>
        {
            bool nested = Throws<InvalidDataException>(() => DbcDatabase.Parse(BasicMuxDbc.Replace("A1 m1", "A1 m1M")));
            bool extended = Throws<InvalidDataException>(() => DbcDatabase.Parse(BasicMuxDbc + "\nSG_MUL_VAL_ 321 A0 Mode 0-1;"));
            bool missing = Throws<InvalidDataException>(() => DbcDatabase.Parse(BasicMuxDbc.Replace("Mode M", "Mode")));
            bool multiple = Throws<InvalidDataException>(() => DbcDatabase.Parse(BasicMuxDbc.Replace("SG_ Common :", "SG_ Common M :")));
            bool signed = Throws<InvalidDataException>(() => DbcDatabase.Parse(BasicMuxDbc.Replace("7|2@0+", "7|2@0-")));
            bool tooWide = Throws<InvalidDataException>(() => DbcDatabase.Parse(BasicMuxDbc.Replace("A1 m1", "A1 m4")));
            bool overlap = Throws<InvalidDataException>(() => DbcDatabase.Parse(BasicMuxDbc.Replace("A1 m1", "A1 m0")));
            return (nested && extended && missing && multiple && signed && tooWide && overlap,
                $"nested={nested}; extended={extended}; missing={missing}; multiple={multiple}; signed={signed}; width={tooWide}; overlapping={overlap}");
        });

        Test("BUS-MUX-004", "Replacement DBC requires identical mux gate and selector interpretation", () =>
        {
            var original = DbcDatabase.Parse(BasicMuxDbc);
            var field = original.FindSignal("MuxDemo/A1")!;
            var same = DbcDatabase.Parse(BasicMuxDbc);
            var gateChanged = DbcDatabase.Parse(BasicMuxDbc.Replace("A1 m1", "A1 m2"));
            var selectorChanged = DbcDatabase.Parse(BasicMuxDbc.Replace("(2,10) [10|16]", "(1,0) [0|3]"));
            return (DbcCompatibility.CanCarryMapping(original, field, same)
                && !DbcCompatibility.CanCarryMapping(original, field, gateChanged)
                && !DbcCompatibility.CanCarryMapping(original, field, selectorChanged),
                "An unchanged mux mapping carries over; changed gate or selector scaling requires explicit remapping.");
        });
    }
}
