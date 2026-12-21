namespace Hil.Core;

/// <summary>Editable learner-facing sequences; requirements are teaching fixtures, not OEM acceptance limits.
/// Every recipe starts with an explicit, independent scenario download and records its relevant ECU variables.</summary>
public static class PracticalEcuLabs
{
    static TestBlock Write(string path, double value) => new() { Kind = BlockKind.Write, Variable = path, Value = value };
    static TestBlock Wait(double seconds) => new() { Kind = BlockKind.Wait, Time = seconds };
    static TestBlock Check(string path, double value, string op = "==", double tolerance = 0) =>
        new() { Kind = BlockKind.Check, Variable = path, Operator = op, Value = value, Tolerance = tolerance };
    static TestBlock Note(string text) => new() { Kind = BlockKind.Comment, Text = text };
    const string Input = "Vehicle/Input/";
    public static IReadOnlyList<(TestSequence Sequence, ScenarioDefinition Scenario)> Create()
    {
        var labs = new List<(TestSequence, ScenarioDefinition)>();
        void Add(string id, string description, bool moving, string[] channels, params TestBlock[] steps)
        {
            var scenario = new ScenarioDefinition
            {
                Name = id + " fixture",
                Description = moving ? "Ego and lead start at 40 km/h, 80 m apart." : "Stationary ego and lead, 100 m apart.",
                Initial = moving ? new(40 / 3.6, 40 / 3.6, 80, 40 / 3.6) : new(0, 0, 100, 0),
                Duration = 10
            };
            var seq = new TestSequence
            {
                Name = id,
                Description = description + " Educational virtual observer; use a default application with the optional power source disabled.",
                Blocks = [new() { Kind = BlockKind.LoadScenario, Text = scenario.Name },
                    Wait(.02), Check("Power/Active", 0), Check(Input + "SupplyVoltage", 13.5), .. steps],
                TriggeredCapture = new(channels, new("Plant/EgoSpeed", ">=", 0) { Mode = RecorderTriggerMode.Level })
            };
            labs.Add((seq, scenario));
        }
        Add("LAB_BMS_ChargeInterlock", "Charging with ignition off, inhibit on local BMS fault, recovery and unplug.", false,
            [Input+"Ignition", Input+"ChargePlug", "ECU/BMS/InjectFault", "ECU/BMS/Online", "ECU/BMS/SOC", "ECU/BMS/PackCurrent", "ECU/OBC/ChargePower"],
            Note("Ignition off; verify charge path does not wake before plug."),
            Write(Input+"Ignition",0), Wait(.02), Check("ECU/BMS/Online",0), Check("ECU/OBC/ChargePower",0),
            Write(Input+"ChargePlug",1), Wait(.2), Check("ECU/BMS/Online",1), Check("ECU/ECM/Online",0),
            Check("ECU/OBC/ChargePower",7.2, tolerance:.001), Check("ECU/BMS/PackCurrent",-1,"<"), Check("ECU/BMS/SOC",80,">"),
            Write("ECU/BMS/InjectFault",1), Wait(.02), Check("ECU/BMS/FaultActive",1), Check("ECU/BMS/Online",0),
            Check("ECU/OBC/Online",1), Check("ECU/OBC/ChargePower",0), Check("ECU/BMS/PackCurrent",0),
            Write("ECU/BMS/InjectFault",0), Wait(.02), Check("ECU/BMS/FaultActive",0), Check("ECU/OBC/ChargePower",7.2,tolerance:.001),
            Write(Input+"ChargePlug",0), Wait(.02), Check("ECU/OBC/ChargePower",0), Check("ECU/BMS/Online",0),
            Write(Input+"Ignition",1), Wait(.02), Check("ECU/BMS/Online",1));
        Add("LAB_ECM_ThrottleFault", "Pedal response, injector-command suppression on local ECM fault and recovery.", false,
            [Input+"Accelerator", "ECU/ECM/InjectFault", "ECU/ECM/ThrottlePosition","ECU/ECM/InjectionPulse","ECU/ECM/EngineSpeed","ECU/BMS/Online"],
            Check("ECU/ECM/Online",1), Check("ECU/ECM/ThrottlePosition",20), Check("ECU/ECM/InjectionPulse",3.2,tolerance:.001),
            Write(Input+"Accelerator",60), Wait(.1), Check("ECU/ECM/ThrottlePosition",60), Check("ECU/ECM/InjectionPulse",7.6,tolerance:.001),
            Check("ECU/ECM/EngineSpeed",1000,">"),
            Write("ECU/ECM/InjectFault",1), Wait(.02), Check("ECU/ECM/FaultActive",1), Check("ECU/ECM/Online",0),
            Check("ECU/ECM/InjectionPulse",0), Check("ECU/ECM/ThrottlePosition",0), Check("ECU/BMS/Online",1),
            Write("ECU/ECM/InjectFault",0), Wait(.02), Check("ECU/ECM/FaultActive",0), Check("ECU/ECM/InjectionPulse",7.6,tolerance:.001),
            Write(Input+"Accelerator",20), Wait(.02), Check("ECU/ECM/ThrottlePosition",20));
        Add("LAB_ABS_LowGrip", "Compare brake response on normal and low grip, isolate ABS fault and restore.", true,
            [Input+"Brake",Input+"RoadFriction","Plant/EgoSpeed","ECU/ABS/Active","ECU/ABS/BrakePressure","ECU/ABS/WheelSpeedFL","ECU/ABS/WheelSpeedRL"],
            Check("Plant/EgoSpeed",5,">"), Check("ECU/ABS/Active",0), Write(Input+"Brake",80), Wait(.1),
            Check("ECU/ABS/BrakePressure",128,tolerance:.001), Check("ECU/ABS/Active",0),
            Write(Input+"RoadFriction",.2), Wait(.1), Check("ECU/ABS/Active",1), Check("ECU/ABS/WheelSpeedFL",5,">"),
            Write("ECU/ABS/InjectFault",1), Wait(.02), Check("ECU/ABS/Online",0), Check("ECU/ABS/Active",0),
            Check("ECU/ABS/BrakePressure",0), Check("ECU/ESC/Online",1),
            Write("ECU/ABS/InjectFault",0), Wait(.02), Check("ECU/ABS/Active",1),
            Write(Input+"RoadFriction",.9), Write(Input+"Brake",0), Wait(.02), Check("ECU/ABS/Active",0), Check("ECU/ABS/BrakePressure",0));
        Add("LAB_BCM_Switches", "Door/headlamp switches, local BCM failure, cluster warning and recovery.", false,
            [Input+"DoorOpen",Input+"LightRequest","ECU/BCM/InjectFault","ECU/BCM/DoorAjar","ECU/BCM/Headlamps","ECU/Cluster/WarningLamp"],
            Check("ECU/BCM/DoorAjar",0), Check("ECU/BCM/Headlamps",0),
            Write(Input+"DoorOpen",1), Write(Input+"LightRequest",1), Wait(.02), Check("ECU/BCM/DoorAjar",1), Check("ECU/BCM/Headlamps",1),
            Write("ECU/BCM/InjectFault",1), Wait(.02), Check("ECU/BCM/FaultActive",1), Check("ECU/BCM/DoorAjar",0),
            Check("ECU/BCM/Headlamps",0), Check("ECU/Cluster/WarningLamp",1), Check("ECU/Cluster/Online",1),
            Write("ECU/BCM/InjectFault",0), Wait(.02), Check("ECU/BCM/DoorAjar",1), Check("ECU/BCM/Headlamps",1), Check("ECU/Cluster/WarningLamp",0),
            Write(Input+"LightRequest",0), Write(Input+"DoorOpen",0), Wait(.02), Check("ECU/BCM/DoorAjar",0), Check("ECU/BCM/Headlamps",0));
        Add("LAB_Gateway_Recovery", "Synthetic network-load and forwarding stimulus; local gateway fault removes connectivity, then recovers.", false,
            [Input+"NetworkLoad","ECU/Gateway/InjectFault","ECU/Gateway/BusLoad","ECU/Gateway/Forwarding","ECU/Telematics/Connected","ECU/Telematics/Online"],
            Check("ECU/Gateway/Forwarding",1), Check("ECU/Telematics/Connected",1), Write(Input+"NetworkLoad",85),
            Wait(.02), Check("ECU/Gateway/BusLoad",85), Check("ECU/Gateway/Forwarding",1),
            Write("ECU/Gateway/InjectFault",1), Wait(.02), Check("ECU/Gateway/Online",0), Check("ECU/Gateway/Forwarding",0),
            Check("ECU/Gateway/BusLoad",0), Check("ECU/Telematics/Connected",0), Check("ECU/Telematics/Online",1),
            Write("ECU/Gateway/InjectFault",0), Wait(.02), Check("ECU/Gateway/Forwarding",1), Check("ECU/Gateway/BusLoad",85),
            Check("ECU/Telematics/Connected",1), Write(Input+"NetworkLoad",15), Wait(.02), Check("ECU/Gateway/BusLoad",15));
        Add("LAB_Supply_Diagnostic", "Virtual supply under/overvoltage, 100 ms debounce and retained confirmation after recovery.", false,
            [Input+"SupplyVoltage","ECU/BMS/Online","ECU/ECM/Online","Diagnostics/Supply/UnderVoltageStatus","Diagnostics/Supply/OverVoltageStatus"],
            Check("Diagnostics/Supply/UnderVoltageStatus",0), Check("Diagnostics/Supply/OverVoltageStatus",0),
            Write(Input+"SupplyVoltage",8), Wait(.08), Check("Diagnostics/Supply/UnderVoltageStatus",0), Check("ECU/BMS/Online",0),
            Wait(.02), Check("Diagnostics/Supply/UnderVoltageStatus",9), Check("Diagnostics/Supply/OverVoltageStatus",0),
            Write(Input+"SupplyVoltage",13.5), Wait(.02), Check("ECU/BMS/Online",1), Check("Diagnostics/Supply/UnderVoltageStatus",8),
            Write(Input+"SupplyVoltage",17), Wait(.08), Check("Diagnostics/Supply/OverVoltageStatus",0), Check("ECU/ECM/Online",0),
            Wait(.02), Check("Diagnostics/Supply/OverVoltageStatus",9), Write(Input+"SupplyVoltage",13.5), Wait(.02),
            Check("ECU/ECM/Online",1), Check("Diagnostics/Supply/UnderVoltageStatus",8), Check("Diagnostics/Supply/OverVoltageStatus",8));
        return labs;
    }
}
