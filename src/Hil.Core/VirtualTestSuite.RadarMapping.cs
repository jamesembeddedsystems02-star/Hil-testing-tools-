using Hil.Core.Bus;

namespace Hil.Core;

public static partial class VirtualTestSuite
{
    static void AddRadarMappingTests(Action<string, string, Func<(bool, string)>> test)
    {
        test("RBS-REVIEW-013", "Scenario suppresses a custom radar CAN message by project mapping", () =>
        {
            const string dbc = """
                VERSION ""
                BU_: Radar ACC
                BO_ 123 FrontObject: 1 Radar
                 SG_ Status : 0|1@1+ (1,0) [0|1] "" ACC
                BA_ "GenMsgCycleTime" BO_ 123 20;
                """;
            var b = new Bench();
            b.Bus.Load(DbcDatabase.Parse(dbc), new[]
            {
                new SignalMapping("FrontObject/Status", "Sensor/Radar/ObjValid", MappingDirection.ModelToBus),
                new SignalMapping("FrontObject/Status", Bench.RadarValidityInput, MappingDirection.BusToModel, 0),
            });
            b.LoadScenario(new ScenarioDefinition { Faults = { new(ScenarioDefinition.RadarMessageLoss, 0.20, 0.50) } });
            b.Run(0.16);
            bool before = b.Model.RadarValid && b.Bus.FrameCount > 0;
            b.Run(0.24);
            bool missing = !b.Model.RadarValid && b.Bus.IsTimedOut("FrontObject", b.Time);
            b.Run(0.24);
            bool recovered = b.Model.RadarValid && !b.Bus.IsTimedOut("FrontObject", b.Time);
            return (before && missing && recovered, $"baseline={before}, timed out={missing}, recovered={recovered}");
        });
    }
}
