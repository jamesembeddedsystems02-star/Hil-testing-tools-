using System.Globalization;
using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    // Written by python-can 4.x ASCWriter (independent implementation), not by this tool: classical standard
    // and extended frames, a remote frame, a CAN FD frame, an error frame and a frame on a second channel.
    const string PythonCanAscFixture = """
        date Sat Dec 19 23:41:34.334 2026
        base hex  timestamps absolute
        internal events logged
        Begin Triggerblock Thu Jan 01 05:31:40.000 1970
         0.000000 Start of measurement
         0.000000 1  300             Rx   d 8 A0 0F 41 03 00 00 00 00
         0.020000 1  18FEF1FEx       Tx   d 3 01 02 03
         0.025000 1  123             Rx   r 2 
         0.030000 CANFD   1 Rx        400                                   1 0 9 12 00 01 02 03 04 05 06 07 08 09 0A 0B        0    0     3000        0        0        0        0        0
         0.035000 1  ErrorFrame
         0.040000 2  200             Rx   d 2 1F 3F
         0.060000 1  300             Rx   d 8 00 00 00 00 01 00 00 00
        End TriggerBlock
        """;

    /// <summary>Vector ASC log import for virtual replay (Bus Manager ▸ Arm virtual replay).</summary>
    static void AddAscReplayTests(Action<string, string, Func<(bool, string)>> test)
    {
        static string Hex(byte[] data) => Convert.ToHexString(data);

        test("ASC-IMPORT-001", "Import a Vector ASC log written by an independent tool (python-can)", () =>
        {
            var log = VirtualBusCapture.Import(PythonCanAscFixture);
            var f = log.Frames;
            bool frames = f.Length == 4 &&
                f[0] is { Seconds: 0, EncodedId: 0x300 } && Hex(f[0].Data) == "A00F410300000000" &&
                Math.Abs(f[1].Seconds - 0.02) < 1e-9 && f[1].EncodedId == 0x98FEF1FEu && Hex(f[1].Data) == "010203" &&
                Math.Abs(f[2].Seconds - 0.03) < 1e-9 && f[2].EncodedId == 0x400 && Hex(f[2].Data) == "000102030405060708090A0B" &&
                Math.Abs(f[3].Seconds - 0.06) < 1e-9 && Hex(f[3].Data) == "0000000001000000";
            bool summary = log.Format == "asc" && log.Summary.Contains("4 CAN frame(s) of channel 1") &&
                log.Summary.Contains("1 frame(s) of other channels") && log.Summary.Contains("2 non-data event(s)");
            return (frames && summary, log.Summary);
        });

        test("ASC-IMPORT-002", "ASC export of the virtual trace imports back with identical identifiers, payloads and spacing", () =>
        {
            string dbc = DbcDatabase.SampleDbc +
                "\nBO_ 2566844926 EXT: 8 RADAR\n SG_ X : 0|8@1+ (1,0) [0|0] \"\" ACC\n" +
                "BO_ 1024 FD64: 64 RADAR\n SG_ Y : 504|8@1+ (1,0) [0|0] \"\" ACC\n" +
                "BA_ \"GenMsgCycleTime\" BO_ 2566844926 40;\nBA_ \"GenMsgCycleTime\" BO_ 1024 60;\n";
            var bus = new VirtualCanBus(DbcDatabase.Parse(dbc), VirtualCanBus.DefaultMappings());
            bus.Overrides["EXT/X"] = 0xAB; bus.Overrides["FD64/Y"] = 0xCD;
            var variables = new Bench().Variables;
            for (int k = 5; k < 30; k++) bus.Process(k * 0.02, variables, null, 0.02);
            var trace = bus.Trace.ToArray();
            var back = VirtualBusCapture.Import(bus.ExportAsc(new DateTime(2026, 12, 19, 23, 5, 7, DateTimeKind.Utc))).Frames;
            bool same = back.Length == trace.Length && trace.Zip(back).All(p =>
                p.First.Id == p.Second.EncodedId && p.First.Data.AsSpan().SequenceEqual(p.Second.Data) &&
                Math.Abs(p.First.Time - trace[0].Time - p.Second.Seconds) < 1e-6);
            bool kinds = trace.Any(x => x.Extended) && trace.Any(x => x.Data.Length == 64);
            // The native format still loads through the same entry point.
            var native = VirtualBusCapture.Import(VirtualBusCapture.Write(trace));
            return (same && kinds && native.Format == "native" && native.Frames.Length == trace.Length,
                $"{trace.Length} frames (standard, extended, 64-byte FD) round-trip={same}; native capture still accepted={native.Format == "native"}");
        });

        test("ASC-IMPORT-003", "ASC decimal base, relative time stamps, the replay limit and malformed lines", () =>
        {
            // 768 = 0x300; relative stamps are distances to the previous event, including ignored ones.
            var relative = VirtualBusCapture.Import(
                "base dec  timestamps relative\n" +
                "   0.500000 1  768             Rx   d 2 160 15\n" +
                "   0.010000 1  ErrorFrame\n" +
                "   0.010000 1  419361278x      Rx   d 1 255\n").Frames;
            bool dec = relative.Length == 2 && relative[0].EncodedId == 0x300 && Hex(relative[0].Data) == "A00F" &&
                relative[1].EncodedId == 0x98FEF1FEu && Hex(relative[1].Data) == "FF" && Math.Abs(relative[1].Seconds - 0.02) < 1e-9;

            var many = new System.Text.StringBuilder("base hex  timestamps absolute\n");
            for (int i = 0; i < VirtualCanBus.TraceCapacity + 7; i++)
                many.Append((i * 0.001).ToString("F6", CultureInfo.InvariantCulture)).Append(" 1  300             Rx   d 1 00\n");
            var limited = VirtualBusCapture.Import(many.ToString());
            bool capped = limited.Frames.Length == VirtualCanBus.TraceCapacity && limited.Summary.Contains("7 later frame(s)");

            int rejected = 0;
            string[] malformed =
            [
                "0.1 1  300 Rx d 8 01 02\n",                         // fewer bytes than the DLC
                "0.1 1  800 Rx d 1 00\n",                            // 11-bit identifier overflow without x
                "0.1 1  300 Rx d 1 GG\n",                            // not a hexadecimal byte
                "0.2 1  300 Rx d 1 00\n0.1 1  300 Rx d 1 00\n",      // time goes backwards
                "0.1 CANFD 1 Rx 400 0 0 9 11 00 01 02 03 04 05 06 07 08 09 0A\n", // 11 is not an FD length
                "date Sat Dec 19 2026\nbase hex  timestamps absolute\n",          // no frames at all
                "not a log\n"
            ];
            foreach (var text in malformed)
                try { VirtualBusCapture.Import(text); }
                catch (InvalidDataException) { rejected++; }
            return (dec && capped && rejected == malformed.Length,
                $"decimal/relative={dec}; capped at {limited.Frames.Length} with notice={capped}; malformed rejected={rejected}/{malformed.Length}");
        });

        test("BUS-ROLE-001", "Frames of the ECU under test are Rx, simulated ECUs are Tx; the role is editable and saved", () =>
        {
            var bench = new Bench();
            bench.Run(1);
            string Directions(Bench b) => string.Join(" ", b.Bus.Database.Messages.Select(m =>
                $"{m.Name}:{string.Concat(b.Bus.Trace.Where(f => f.Name == m.Name).Select(f => f.Direction).Distinct())}"));
            string training = Directions(bench);
            bool defaults = training == "RDR_Object:Tx ESP_VehicleSpeed:Tx ACC_Status:Rx" && bench.Bus.IsUnderTest("ACC");
            bool asc = bench.Bus.ExportAsc(DateTime.UtcNow).Split('\n').Any(l => l.Contains(" 280 ") && l.Contains(" Rx ")) &&
                bench.Bus.ExportAsc(DateTime.UtcNow).Split('\n').Any(l => l.Contains(" 300 ") && l.Contains(" Tx "));
            // An unchanged project stores no role list, so existing project files and fingerprints are unaffected.
            bool unchanged = !new HilProject().CaptureLiveState(bench).ToJson().Contains("BusEcusUnderTest");

            bench.Bus.SetEcuRole("ACC", false);
            bench.Bus.SetEcuRole("RADAR", true);
            var project = new HilProject().CaptureLiveState(bench);
            var reopened = new Bench();
            HilProject.FromJson(project.ToJson()).ApplyTo(reopened);
            reopened.Run(1);
            string edited = Directions(reopened);
            bool saved = edited == "RDR_Object:Rx ESP_VehicleSpeed:Tx ACC_Status:Tx" && project.BusEcusUnderTest is ["RADAR"];
            reopened.Bus.SetEcuRole("RADAR", false);
            reopened.Bus.SetEcuRole("ACC", true);
            bool backToDefault = reopened.Bus.ConfiguredEcusUnderTest() is null;

            // An imported matrix starts with every ECU simulated.
            var imported = new VirtualCanBus(DbcDatabase.Parse(DbcDatabase.SampleDbc + "\nCM_ \"imported\";\n"), VirtualCanBus.DefaultMappings());
            bool importedDefault = imported.EcusUnderTest.Count == 0;
            bool rejected;
            project.BusEcusUnderTest = ["GATEWAY"];
            try { HilProject.FromJson(project.ToJson()); rejected = false; }
            catch (InvalidDataException) { rejected = true; }
            return (defaults && asc && unchanged && saved && backToDefault && importedDefault && rejected,
                $"training matrix: {training}; ASC directions={asc}; edited and reopened: {edited}; default not stored={unchanged && backToDefault}; imported matrix all simulated={importedDefault}; unknown node rejected={rejected}");
        });

        test("BUS-ROLE-002", "ECU roles are retained in offline Automation, configuration snapshots and evidence", () =>
        {
            var bench = new Bench();
            var config = SignalChainProject.Default();
            var recipe = new TestSequence { Name = "Role evidence", Blocks = [
                new TestBlock { Kind = BlockKind.Wait, Time = .1 },
                new TestBlock { Kind = BlockKind.Check, Variable = "Plant/EgoSpeed", Operator = ">=", Value = 0 }
            ] };
            var snapshot = new ApplicationConfigurationSnapshot(config, bench.Bus);
            string Build() => SequenceRunner.ApplicationBuildFingerprint(config, bench.Bus);
            string Setup() => AutomationRunEvidence.SetupFingerprint(ScenarioLibrary.BuiltIn(),
                bench.Model.Parameters, bench.Bus, bench.Scenario);
            string initialBuild = Build(), initialSetup = Setup();
            var initial = SequenceRunner.Run(recipe, projectBus: bench.Bus);
            bench.Bus.ConfigureEcusUnderTest(["RADAR"]);
            bool stale = !snapshot.Matches(config, bench.Bus) && Build() != initialBuild && Setup() != initialSetup &&
                initial.Evidence is { } previous && !previous.Matches(recipe, Setup());
            var editedSnapshot = new ApplicationConfigurationSnapshot(config, bench.Bus);
            string editedBuild = Build(), editedSetup = Setup();
            var edited = SequenceRunner.Run(recipe, projectBus: bench.Bus);
            bool copied = initial.Verdict == Verdict.Passed && edited.Verdict == Verdict.Passed &&
                initial.Evidence?.EcusUnderTest.SequenceEqual(["ACC"]) == true &&
                edited.Evidence is { } editedEvidence && editedEvidence.EcusUnderTest.SequenceEqual(["RADAR"]) &&
                editedEvidence.SetupSha256 == editedSetup &&
                SequenceRunner.HtmlReport(new[] { edited }).Contains("Virtual ECUs under test (Rx): RADAR");
            bool rejected = false;
            try { bench.Bus.SetEcuRole("UNKNOWN", false); }
            catch (InvalidDataException) { rejected = true; }
            bool stable = editedSnapshot.Matches(config, bench.Bus) && Build() == editedBuild && Setup() == editedSetup;
            bench.Bus.ConfigureEcusUnderTest([]);
            var none = SequenceRunner.Run(recipe, projectBus: bench.Bus);
            bool empty = none.Verdict == Verdict.Passed && none.Evidence?.EcusUnderTest.Count == 0 &&
                bench.Bus.ConfiguredEcusUnderTest() is { Count: 0 };
            bench.Bus.ConfigureEcusUnderTest(["ACC"]);
            bool reset = snapshot.Matches(config, bench.Bus) && Build() == initialBuild &&
                Setup() == initialSetup && bench.Bus.ConfiguredEcusUnderTest() is null;
            return (stale && copied && rejected && stable && empty && reset,
                $"stale={stale}; offline roles={copied}; invalid node={rejected}; unchanged={stable}; explicit empty={empty}; default restored={reset}");
        });

        test("ASC-REPLAY-001", "An armed ASC log replaces the restbus and drives the mapped model input", () =>
        {
            // RDR_Object (0x300) every 20 ms: RDR_ObjValid (byte 4, bit 0) is 0 for the first six frames, then 1.
            var log = new System.Text.StringBuilder("date Sat Dec 19 23:05:07.000 2026\nbase hex  timestamps absolute\nBegin Triggerblock\n   0.000000 Start of measurement\n");
            for (int i = 0; i < 15; i++)
                log.Append((7.5 + i * 0.02).ToString("F6", CultureInfo.InvariantCulture)).Append(" 1  300             Rx   d 8 A0 0F 00 00 ")
                    .Append(i < 6 ? "00" : "01").Append(" 00 00 00\n");
            log.Append("End TriggerBlock\n");
            var bench = new Bench();
            bench.Run(0.1);
            double before = bench.Variables.Read(Bench.RadarValidityInput);
            bench.Bus.ArmReplay(log.ToString(), bench.Time);
            string? summary = bench.Bus.ReplaySummary;
            bench.Run(0.06);
            double during = bench.Variables.Read(Bench.RadarValidityInput);
            string mode = bench.Model.Current.Mode;
            bench.Run(0.14);
            double after = bench.Variables.Read(Bench.RadarValidityInput);
            var replayed = bench.Bus.Trace.Where(f => f.Direction == "Rx" && f.Time >= 0.1 - 1e-9).ToArray();
            bool spacing = replayed.Length >= 9 && Math.Abs(replayed[0].Time - 0.1) < 1e-9 && Math.Abs(replayed[1].Time - 0.12) < 1e-9;
            bench.Bus.StopReplay();
            bench.Run(0.1);
            bool resumed = bench.Bus.ReplaySummary is null && bench.Bus.Trace.Reverse().Take(8).Any(f => f.Direction == "Tx");
            return (before == 1 && during == 0 && mode == Simulation.ModeRadarLost && after == 1 && spacing && resumed &&
                    summary?.Contains("15 CAN frame(s)") == true,
                $"radar validity before/during/after replay = {before}/{during}/{after}; mode during='{mode}'; replay spacing kept={spacing}; restbus resumed={resumed}");
        });
    }
}
