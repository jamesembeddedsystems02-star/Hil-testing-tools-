using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddDbcCodecTests(Action<string, string, Func<(bool, string)>> Test)
    {
        Test("DBC-START-001", "DBC raw start values initialize unmapped signals and preserve override priority", () =>
        {
            var db = DbcDatabase.Parse("""
                BU_: A B
                BO_ 100 Temp: 2 A
                 SG_ CoolantTemp : 0|8@1+ (1,-40) [-40|215] "degC" B
                 SG_ Status : 8|4@1+ (1,0) [0|15] "" B
                BA_ "GenMsgCycleTime" BO_ 100 100;
                BA_ "GenSigStartValue" SG_ 100 CoolantTemp 130;
                BA_ "GenSigStartValue" SG_ 100 Status 15;
                """);
            var bus = new VirtualCanBus(db, []);
            var variables = new VariableRegistry();
            bus.Process(0, variables);
            var first = bus.LatestFrame("Temp")!;
            bus.Overrides["Temp/CoolantTemp"] = 50;
            bus.Process(.1, variables);
            var forced = bus.LatestFrame("Temp")!;
            bus.Overrides.Clear(); bus.Reset(); bus.Process(0, variables);
            bool pass = first.Data.SequenceEqual(new byte[] { 130, 15 }) &&
                db.FindSignal("Temp/CoolantTemp")!.StartPhysical == 90 &&
                forced.Data[0] == 90 && bus.LatestFrame("Temp")!.Data[0] == 130;
            return (pass, $"initial={first.Data[0]}, {first.Data[1]}; override={forced.Data[0]}; reset={bus.LatestFrame("Temp")!.Data[0]}");
        });

        Test("DBC-START-002", "Signed, default and multiplexed DBC initial values use raw encoding", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 101 Mux: 3 A
                 SG_ Selector M : 0|8@1+ (1,0) [0|255] "" B
                 SG_ Signed m1 : 8|8@1- (1,0) [-128|127] "" B
                 SG_ Common : 16|8@1+ (2,1) [1|511] "" B
                BA_ "GenMsgCycleTime" BO_ 101 20;
                BA_DEF_DEF_ "GenSigStartValue" 3;
                BA_ "GenSigStartValue" SG_ 101 Selector 1;
                BA_ "GenSigStartValue" SG_ 101 Signed -2;
                """);
            var bus = new VirtualCanBus(db, []);
            bus.Process(0, new VariableRegistry());
            var data = bus.LatestFrame("Mux")!.Data;
            return (data.SequenceEqual(new byte[] { 1, 254, 3 }) &&
                db.FindSignal("Mux/Signed")!.StartPhysical == -2 &&
                db.FindSignal("Mux/Common")!.StartPhysical == 7,
                $"raw={Convert.ToHexString(data)}");
        });

        Test("DBC-START-003", "Out-of-range raw start rejected; 64-bit value preserved exactly", () =>
        {
            const string small = """
                BO_ 102 Small: 1 A
                 SG_ Signal : 0|8@1+ (1,0) [0|255] "" B
                """;
            var invalid = Throws<InvalidDataException>(() => DbcDatabase.Parse(small + "\nBA_ \"GenSigStartValue\" SG_ 102 Signal 256;"));
            var wide = DbcDatabase.Parse("""
                BO_ 103 Wide: 8 A
                 SG_ Value : 0|64@1+ (1,0) [0|18446744073709551615] "" B
                BA_ "GenSigStartValue" SG_ 103 Value 18446744073709551615;
                BA_ "GenMsgCycleTime" BO_ 103 20;
                """);
            var bus = new VirtualCanBus(wide, []);
            bus.Process(0, new VariableRegistry());
            return (invalid && bus.LatestFrame("Wide")!.Data.All(x => x == 255), $"invalid rejected={invalid}; exact 64-bit start={wide.FindSignal("Wide/Value")!.StartRawBits}");
        });

        Test("DBC-101", "CANdb++ independent-signal placeholder is not a bus message", () =>
        {
            var db = DbcDatabase.Parse("""
                NS_ :
                    SIG_VALTYPE_
                BU_: A B
                BO_ 100 M1: 8 A
                 SG_ S1 : 0|8@1+ (1,0) [0|255] "" B
                BO_ 3221225472 VECTOR__INDEPENDENT_SIG_MSG: 0 Vector__XXX
                 SG_ Orphan : 0|8@1+ (1,0) [0|255] "" Vector__XXX
                BO_ 101 M2: 8 B
                 SG_ S2 : 0|8@1+ (1,0) [0|255] "" A
                """);
            return (db.Messages.Count == 2 && db.AllSignals.Count() == 2 &&
                db.FindSignal("M1/S1") is not null && db.FindSignal("M2/S2") is not null &&
                db.FindSignal("Orphan") is null && db.Warnings.Any(w => w.Contains("independent-signal")),
                "Both real frames parsed; orphan signals excluded with warning.");
        });

        Test("DBC-102", "IEEE float32 and float64 round trip with DBC byte order and scaling", () =>
        {
            var db = DbcDatabase.Parse("""
                BO_ 101 Little: 8 A
                 SG_ Test : 0|32@1- (2,1) [-100|100] "" B
                BO_ 102 Big: 8 A
                 SG_ Test : 7|64@0+ (-2,1) [-100|100] "" B
                BO_ 103 Integer: 1 A
                 SG_ Test : 0|8@1+ (1,0) [0|255] "" B
                SIG_VALTYPE_ 101 Test : 1;
                SIG_VALTYPE_ 102 Test : 2;
                """);
            var little = db.FindSignal("Little/Test")!;
            var big = db.FindSignal("Big/Test")!;
            var integer = db.FindSignal("Integer/Test")!;
            byte[] floatBytes = [0x00, 0x00, 0xC0, 0x3F, 0, 0, 0, 0];  // IEEE float 1.5
            byte[] doubleBytes = [0xBF, 0xF8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]; // IEEE double -1.5
            byte[] encodedFloat = new byte[8];
            byte[] encodedDouble = new byte[8];
            CanCodec.Encode(encodedFloat, little, 4);
            CanCodec.Encode(encodedDouble, big, 4);
            return (little.ValueType == DbcValueType.Float32 && big.ValueType == DbcValueType.Float64 &&
                integer.ValueType == DbcValueType.Integer && db.FindSignal("Test") is null &&
                db.Warnings.Any(w => w.Contains("ambiguous")) &&
                CanCodec.Decode(floatBytes, little) == 4 && CanCodec.Decode(doubleBytes, big) == 4 &&
                floatBytes.SequenceEqual(encodedFloat) && doubleBytes.SequenceEqual(encodedDouble),
                "Known IEEE byte vectors decode to 4; encoding recreates exact bytes.");
        });

        Test("DBC-103", "Malformed float widths and unsupported value types fail explicitly", () =>
        {
            const string matrix = """
                BO_ 101 M: 8 A
                 SG_ Value : 0|16@1+ (1,0) [0|100] "" B
                """;
            bool width = Throws<InvalidDataException>(() => DbcDatabase.Parse(matrix + "\nSIG_VALTYPE_ 101 Value : 1;"));
            bool type = Throws<InvalidDataException>(() => DbcDatabase.Parse(matrix + "\nSIG_VALTYPE_ 101 Value : 3;"));
            return (width && type, "Rejected a 16-bit float and an unknown value-type code.");
        });

        Test("DBC-104", "Encode honors physical limits for integer and scaled inputs", () =>
        {
            var speed = DbcDatabase.Parse(DbcDatabase.SampleDbc).FindSignal("ACC_SetSpeed")!;
            byte[] data = new byte[8];
            CanCodec.Encode(data, speed, 300);
            bool upper = data[3] == 250 && CanCodec.Decode(data, speed) == 250;
            CanCodec.Encode(data, speed, -10);
            bool lower = data[3] == 0 && CanCodec.Decode(data, speed) == 0;
            var scaled = new DbcSignal("S", 0, 8, ByteOrder.Intel, false, -2, 10, 1, 9, "", []);
            CanCodec.Encode(data, scaled, 100);
            bool negativeFactorUpper = CanCodec.Decode(data, scaled) == 8;
            CanCodec.Encode(data, scaled, -100);
            bool negativeFactorLower = CanCodec.Decode(data, scaled) == 2;
            var noBounds = scaled with { Min = 0, Max = 0, Factor = 1, Offset = 0 };
            CanCodec.Encode(data, noBounds, 37);
            return (upper && lower && negativeFactorUpper && negativeFactorLower &&
                CanCodec.Decode(data, noBounds) == 37,
                "Set speed saturates at 0..250; quantized negative-factor values stay within 1..9; [0|0] has no declared limits.");
        });

        Test("DBC-105", "CAN FD accepts only valid payload sizes and message keys must be unique", () =>
        {
            var fd = DbcDatabase.Parse("BO_ 123 FD: 12 A");
            bool length = Throws<InvalidDataException>(() => DbcDatabase.Parse("BO_ 123 Bad: 13 A"));
            bool names = Throws<InvalidDataException>(() => DbcDatabase.Parse("BO_ 123 Duplicate: 8 A\nBO_ 124 Duplicate: 8 A"));
            return (fd.Messages.Single().Dlc == 12 && length && names, "Accepted 12 bytes, rejected 13 bytes and duplicate message names.");
        });

        Test("DBC-106", "64-bit integers saturate without an overflowing cast", () =>
        {
            var unsigned = new DbcSignal("U", 0, 64, ByteOrder.Intel, false, 1, 0, 0, 0, "", []);
            var signed = unsigned with { Name = "S", Signed = true };
            byte[] data = new byte[8];
            CanCodec.Encode(data, unsigned, double.MaxValue);
            bool u = CanCodec.ExtractRaw(data, unsigned) == ulong.MaxValue;
            CanCodec.Encode(data, signed, double.MaxValue);
            bool s = CanCodec.ExtractRaw(data, signed) == (ulong)long.MaxValue;
            CanCodec.Encode(data, signed, -double.MaxValue);
            bool lower = CanCodec.ExtractRaw(data, signed) == 0x8000000000000000UL;
            return (u && s && lower, "Exact UInt64 max and Int64 min/max bit patterns after saturation.");
        });

        Test("DBC-107", "Malformed BO_ declarations reject the import instead of reusing the preceding frame", () =>
        {
            const string prefix = "BO_ 100 First: 8 A\n SG_ Existing : 0|8@1+ (1,0) [0|255] \"\" A\n";
            const string suffix = "\n SG_ Misplaced : 8|8@1+ (1,0) [0|255] \"\" A";
            bool rejected = new[] { "BO_", "BO_\t101 Broken 8 A", "BO_ 101 Broken: 8 A unexpected",
                "BO_ 4294967296 TooLarge: 8 A", "BO_ 101 TooLong: 2147483648 A" }
                .All(line => Throws<InvalidDataException>(() => DbcDatabase.Parse(prefix + line + suffix)));
            bool relatedSyntax = DbcDatabase.Parse(prefix + "BO_TX_BU_ 100 : A;").Messages.Count == 1;
            return (rejected && relatedSyntax, "Missing fields, malformed syntax, trailing tokens, and overflow rejected; BO_TX_BU_ unaffected.");
        });

        Test("DBC-108", "Frame identifiers enforce classic and extended width without admitting reserved bits", () =>
        {
            var matrix = DbcDatabase.Parse("""
                BO_ 2047 StandardMax: 0 A
                BO_ 2684354559 ExtendedMax: 0 A
                BO_ 3221225472 VECTOR__INDEPENDENT_SIG_MSG: 0 Vector__XXX
                """);
            var standard = matrix.FindMessage("StandardMax")!;
            var extended = matrix.FindMessage("ExtendedMax")!;
            bool malformed = new[] { 0x800u, 0x20000000u, 0xA0000000u, 0xC0000001u, 0xFFFFFFFFu }
                .All(id => Throws<InvalidDataException>(() => DbcDatabase.Parse(FormattableString.Invariant($"BO_ {id} Invalid: 0 A"))));
            return (!standard.Extended && standard.CanId == 0x7FFu && extended.Extended &&
                extended.CanId == 0x1FFFFFFFu && matrix.Messages.Count == 2 && matrix.Warnings.Count == 1 && malformed,
                "Accepted both legal maximum identifiers and retained the placeholder exception; rejected out-of-range and reserved encodings.");
        });
    }
}
