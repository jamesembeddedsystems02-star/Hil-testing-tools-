namespace Hil.Core;

/// <summary>Educational multi-domain ECU observers on the shared virtual clock.
/// These models consume the ADAS plant speed/acceleration but do not control that plant.
/// No real ECU protocol, safety calibration, or physical I/O is implied.</summary>
public sealed class VehicleEcuSimulation
{
    public static IReadOnlyList<string> Domains { get; } = Array.AsReadOnly(new[] {
        "ECM", "TCM", "BMS", "VCU", "MCU", "OBC", "DCDC", "ABS", "ESC", "EPS", "EPB",
        "BCM", "HVAC", "Cluster", "IVI", "Telematics", "Gateway", "SRS", "TPMS", "Suspension",
        "Camera", "Parking", "Retarder", "SCR"
    });
    sealed record Signal(string Path, string Unit, double Min, double Max, double Initial, string Description)
    {
        public double Value;
    }
    // Resolve the fixed internal signal names once; the registry delegates share the same mutable slots.
    readonly Dictionary<string, Signal> vehicleInputs = new(StringComparer.Ordinal);
    readonly Dictionary<(string Ecu, string Name), Signal> ecuSignals = new();
    readonly List<Signal> inputs = new(), outputs = new();

    public VehicleEcuSimulation()
    {
        void I(string n, string u, double lo, double hi, double initial, string desc) =>
            inputs.Add(new("Vehicle/Input/" + n, u, lo, hi, initial, desc));
        void O(string ecu, string n, string u, double lo, double hi, double initial, string desc) =>
            outputs.Add(new("ECU/" + ecu + "/" + n, u, lo, hi, initial, desc));
        I("Ignition", "-", 0, 1, 1, "Virtual KL15 on/off");
        I("SupplyVoltage", "V", 0, 18, 13.5, "Virtual low-voltage supply");
        I("Accelerator", "%", 0, 100, 20, "Driver accelerator stimulus");
        I("Brake", "%", 0, 100, 0, "Driver brake stimulus");
        I("Steering", "deg", -540, 540, 0, "Steering wheel stimulus");
        I("AmbientTemperature", "degC", -40, 60, 25, "Ambient temperature");
        I("RoadFriction", "-", 0.05, 1, 0.9, "Simplified friction coefficient");
        I("ChargePlug", "-", 0, 1, 0, "EV charger connected");
        I("HVACSetpoint", "degC", 16, 30, 22, "Cabin target temperature");
        I("DoorOpen", "-", 0, 1, 0, "Door switch");
        I("SeatBeltLatched", "-", 0, 1, 1, "Virtual driver belt switch");
        I("LightRequest", "-", 0, 1, 0, "Headlamp switch");
        I("TyreLeak", "kPa/s", 0, 20, 0, "Front left tyre leak stimulus");
        I("ParkingDistance", "m", 0, 5, 2, "Nearest parking obstacle stimulus");
        I("NetworkLoad", "%", 0, 100, 15, "Synthetic bus utilization stimulus (not measured CAN load)");
        I("MediaVolume", "%", 0, 100, 30, "Infotainment volume request");
        foreach (var ecu in Domains)
        {
            inputs.Add(new("ECU/" + ecu + "/InjectFault", "-", 0, 1, 0, "Synthetic local ECU failure"));
            O(ecu, "Online", "-", 0, 1, 1, "Virtual power and local health status");
            O(ecu, "FaultActive", "-", 0, 1, 0, "Synthetic active fault, not an actual diagnostic trouble code");
        }
        O("ECM","EngineSpeed","rpm",0,8000,800,"Illustrative engine speed");
        O("ECM","CoolantTemperature","degC",-40,150,25,"First-order coolant model");
        O("ECM","InjectionPulse","ms",0,20,0,"Illustrative injector command");
        O("ECM","ThrottlePosition","%",0,100,0,"Throttle command");
        O("TCM","Gear","-",0,6,0,"Speed-derived gear");
        O("TCM","OilTemperature","degC",-40,150,25,"Transmission oil temperature");
        O("BMS","SOC","%",0,100,80,"Integrated illustrative charge state");
        O("BMS","PackVoltage","V",0,450,0,"Open circuit estimate");
        O("BMS","PackCurrent","A",-300,300,0,"Positive discharge, negative charge");
        O("BMS","CellTemperature","degC",-40,100,25,"First-order pack thermal state");
        O("VCU","TorqueRequest","Nm",-200,400,0,"EV request, independent of the ADAS plant");
        O("MCU","MotorSpeed","rpm",0,20000,0,"Speed-derived motor speed");
        O("MCU","MotorTorque","Nm",-200,400,0,"Illustrative motor torque");
        O("MCU","InverterTemperature","degC",-40,150,25,"First-order inverter temperature");
        O("OBC","ChargePower","kW",0,11,0,"AC charger power");
        O("DCDC","OutputVoltage","V",0,16,0,"Low-voltage converter output");
        O("ABS","WheelSpeedFL","km/h",0,216,0,"Front-left wheel estimate");
        O("ABS","WheelSpeedFR","km/h",0,216,0,"Front-right wheel estimate");
        O("ABS","WheelSpeedRL","km/h",0,216,0,"Rear-left wheel estimate");
        O("ABS","WheelSpeedRR","km/h",0,216,0,"Rear-right wheel estimate");
        O("ABS","BrakePressure","bar",0,160,0,"Pedal-derived pressure");
        O("ABS","Active","-",0,1,0,"Illustrative low-friction braking flag");
        O("ESC","YawRate","deg/s",-150,150,0,"Steering/speed derived yaw");
        O("ESC","Active","-",0,1,0,"Illustrative stability intervention flag");
        O("EPS","AssistTorque","Nm",-12,12,0,"Speed-sensitive steering assistance");
        O("EPB","Applied","-",0,1,0,"Illustrative stationary brake status");
        O("BCM","Headlamps","-",0,1,0,"Headlamp command");
        O("BCM","DoorAjar","-",0,1,0,"Door switch indication");
        O("HVAC","CabinTemperature","degC",-40,80,25,"First-order cabin thermal model");
        O("HVAC","Blower","%",0,100,0,"Temperature error based blower command");
        O("Cluster","VehicleSpeed","km/h",0,216,0,"Displayed vehicle speed");
        O("Cluster","WarningLamp","-",0,1,0,"Any synthetic ECU fault");
        O("IVI","AudioVolume","%",0,100,0,"Virtual audio setting");
        O("Telematics","TripDistance","m",0,1e9,0,"Shared plant odometer");
        O("Telematics","Connected","-",0,1,0,"Synthetic connectivity status");
        O("Gateway","BusLoad","%",0,100,0,"Synthetic load, not physical CAN telemetry");
        O("Gateway","Forwarding","-",0,1,0,"Virtual gateway readiness");
        O("SRS","BeltWarning","-",0,1,0,"Illustrative warning on moving with belt unlatched");
        O("SRS","CollisionObserved","-",0,1,0,"Plant collision indication only; no deployment model");
        O("TPMS","PressureFL","kPa",0,350,240,"Front-left pressure with simulated leak");
        O("TPMS","LowPressure","-",0,1,0,"Illustrative pressure warning");
        O("Suspension","RideHeight","mm",0,250,160,"Illustrative speed-dependent ride height");
        O("Camera","LaneConfidence","%",0,100,0,"Synthetic lane confidence, no image processing");
        O("Parking","ObstacleDistance","m",0,5,0,"Virtual parking sensor reading");
        O("Parking","Warning","-",0,1,0,"Low-speed obstacle warning");
        O("Retarder","BrakeTorque","Nm",0,2000,0,"Illustrative retarder braking request");
        O("SCR","ExhaustTemperature","degC",-40,700,25,"First-order exhaust thermal model");
        O("SCR","UreaDosing","g/s",0,2,0,"Illustrative dosing command");
        foreach (var signal in inputs.Concat(outputs))
        {
            var parts = signal.Path.Split('/');
            if (parts[0] == "Vehicle") vehicleInputs.Add(parts[2], signal);
            else ecuSignals.Add((parts[1], parts[2]), signal);
        }
        Reset();
    }

    public void Register(VariableRegistry registry)
    {
        foreach (var s in inputs)
            registry.Add(new Variable(s.Path,s.Unit,VariableKind.Input,s.Min,s.Max,s.Description,
                () => s.Value, v => s.Value = v));
        foreach (var s in outputs)
            registry.Add(new Variable(s.Path,s.Unit,VariableKind.Measurement,s.Min,s.Max,s.Description,
                () => s.Value));
    }

    public void Reset()
    {
        foreach (var s in inputs) s.Value = s.Initial;
        foreach (var s in outputs) s.Value = s.Initial;
    }

    double Input(string name) => vehicleInputs[name].Value;
    double Get(string ecu, string name) => ecuSignals[(ecu, name)].Value;
    void Set(string ecu, string name, double value) => ecuSignals[(ecu, name)].Value = value;
    bool Online(string ecu) => Get(ecu,"Online") == 1;
    void Command(string ecu,string name,double value) => Set(ecu,name,Online(ecu) ? value : 0);
    void Thermal(string ecu,string name,double target,double dt,double tau) =>
        Set(ecu,name,Get(ecu,name)+(target-Get(ecu,name))*(1-Math.Exp(-dt/tau)));

    public void Advance(Sample sample,double travel,double dt)
    {
        bool powered = Input("Ignition") >= 0.5 && Input("SupplyVoltage") >= 9 && Input("SupplyVoltage") <= 16;
        bool plugged = Input("ChargePlug") >= 0.5;
        bool supplyOk = Input("SupplyVoltage") >= 9 && Input("SupplyVoltage") <= 16;
        bool anyFault = false;
        for (int i = 0; i < Domains.Count; i++)
        {
            string ecu = Domains[i];
            bool fault = !supplyOk || Get(ecu,"InjectFault") >= 0.5;
            bool awake = powered || (supplyOk && plugged && ecu is ("BMS" or "OBC" or "DCDC"));
            anyFault |= fault;
            Set(ecu,"FaultActive",fault ? 1 : 0);
            Set(ecu,"Online",awake && !fault ? 1 : 0);
        }
        double speed = Math.Clamp(sample.EgoSpeed*3.6,0,216), pedal=Input("Accelerator"), brake=Input("Brake");
        double ambient=Input("AmbientTemperature"), steering=Input("Steering"), friction=Input("RoadFriction");
        double gear=speed<1?0:Math.Clamp(1+Math.Floor(speed/25),1,6);
        Command("TCM","Gear",gear);
        Command("ECM","EngineSpeed",Math.Clamp(800+speed*95/Math.Max(1,gear)+pedal*12,800,8000));
        Command("ECM","ThrottlePosition",pedal);
        Command("ECM","InjectionPulse",1+pedal*0.11);
        Thermal("ECM","CoolantTemperature",Online("ECM")?Math.Max(ambient,88+pedal*.15):ambient,dt,80);
        Thermal("TCM","OilTemperature",Online("TCM")?Math.Max(ambient,65+pedal*.2):ambient,dt,100);
        double soc=Get("BMS","SOC");
        double charge=plugged && Online("BMS") && Online("OBC") && soc<100?7.2:0;
        double torque=!plugged && Online("BMS") && Online("MCU") && soc>0 ? Math.Clamp(pedal*3.2-brake*2,-200,320):0;
        Command("VCU","TorqueRequest",torque);
        Command("MCU","MotorTorque",Get("VCU","TorqueRequest"));
        Command("MCU","MotorSpeed",Math.Min(20000,speed*55));
        double voltage=Online("BMS")?300+soc:0;
        double current=Online("BMS") ? (charge>0?-charge*1000/voltage:Get("MCU","MotorTorque")*.65):0;
        current=Math.Clamp(current,-300,300);
        if (soc<=0 && current>0 || soc>=100 && current<0) current=0;
        Set("BMS","PackCurrent",current);
        Set("BMS","SOC",Math.Clamp(soc-current*dt/3600/150*100,0,100));
        Set("BMS","PackVoltage",Online("BMS")?300+Get("BMS","SOC"):0);
        Thermal("BMS","CellTemperature",ambient+Math.Abs(current)*.12,dt,90);
        Thermal("MCU","InverterTemperature",ambient+Math.Abs(current)*.25,dt,45);
        Set("OBC","ChargePower",charge);
        Command("DCDC","OutputVoltage",13.8);
        bool slipping=brake>30 && friction<0.4 && speed>5;
        Command("ABS","WheelSpeedFL",speed*(slipping ? .85 : 1));
        Command("ABS","WheelSpeedFR",speed*(slipping ? .92 : 1));
        Command("ABS","WheelSpeedRL",speed);
        Command("ABS","WheelSpeedRR",speed);
        Command("ABS","BrakePressure",brake*1.6);
        Command("ABS","Active",slipping?1:0);
        double yaw=Math.Clamp(steering*speed/400,-150,150);
        Command("ESC","YawRate",yaw);
        Command("ESC","Active",Math.Abs(yaw)>20 && friction<.5?1:0);
        Command("EPS","AssistTorque",Math.Clamp(steering/30/(1+speed/40),-12,12));
        Command("EPB","Applied",speed<1 && brake>50?1:0);
        Command("BCM","Headlamps",Input("LightRequest")>=.5?1:0);
        Command("BCM","DoorAjar",Input("DoorOpen")>=.5?1:0);
        double cabin=Get("HVAC","CabinTemperature");
        Command("HVAC","Blower",Math.Min(100,Math.Abs(cabin-Input("HVACSetpoint"))*12));
        Thermal("HVAC","CabinTemperature",Online("HVAC")?Input("HVACSetpoint"):ambient,dt,70);
        Command("Cluster","VehicleSpeed",speed);
        Command("Cluster","WarningLamp",anyFault?1:0);
        Command("IVI","AudioVolume",Input("MediaVolume"));
        Command("Telematics","TripDistance",Math.Clamp(travel,0,1e9));
        Command("Telematics","Connected",Online("Gateway")?1:0);
        Command("Gateway","BusLoad",Input("NetworkLoad"));
        Command("Gateway","Forwarding",1);
        Command("SRS","BeltWarning",speed>5 && Input("SeatBeltLatched")<.5?1:0);
        Command("SRS","CollisionObserved",sample.Collision?1:0);
        Set("TPMS","PressureFL",Math.Max(0,Get("TPMS","PressureFL")-Input("TyreLeak")*dt));
        Command("TPMS","LowPressure",Get("TPMS","PressureFL")<190?1:0);
        Command("Suspension","RideHeight",160-Math.Min(30,speed*.15));
        Command("Camera","LaneConfidence",Math.Clamp(95-Math.Abs(steering)*.12,0,100));
        Command("Parking","ObstacleDistance",Input("ParkingDistance"));
        Command("Parking","Warning",speed<10 && Input("ParkingDistance")<.5?1:0);
        Command("Retarder","BrakeTorque",Math.Min(2000,brake*20)*Math.Min(1,speed/20));
        Thermal("SCR","ExhaustTemperature",Online("SCR")?Math.Max(ambient,150+pedal*4):ambient,dt,35);
        Command("SCR","UreaDosing",Get("SCR","ExhaustTemperature")>200?pedal*.02:0);
    }

    public static IEnumerable<InstrumentSpec> DashboardLayouts()
    {
        foreach (var (layout, ecus, plot) in new (string,string[],string[])[] {
            ("Powertrain",["ECM","TCM","SCR","Retarder"],["ECU/ECM/EngineSpeed"]),
            ("Electric vehicle",["BMS","VCU","MCU","OBC","DCDC"],["ECU/BMS/SOC"]),
            ("Chassis",["ABS","ESC","EPS","EPB","Suspension"],["ECU/ABS/WheelSpeedFL","ECU/ABS/WheelSpeedFR","ECU/ABS/WheelSpeedRL","ECU/ABS/WheelSpeedRR"]),
            ("Body and comfort",["BCM","HVAC","Cluster","IVI"],["ECU/HVAC/CabinTemperature"]),
            ("Network and safety",["Gateway","Telematics","SRS","TPMS"],["ECU/TPMS/PressureFL"]),
            ("Driver assistance",["Camera","Parking"],["ECU/Parking/ObstacleDistance"])
        })
        {
            yield return new("Time Plotter",plot,layout+" live trace",10,10,layout);
            for (int i=0;i<ecus.Length;i++)
            {
                yield return new("Lamp",new[]{"ECU/"+ecus[i]+"/FaultActive"},ecus[i]+" fault",510,10+i*85,layout);
                yield return new("Check Button",new[]{"ECU/"+ecus[i]+"/InjectFault"},ecus[i]+" inject fault",710,10+i*85,layout);
            }
        }
        yield return new("Slider",new[]{"Vehicle/Input/SupplyVoltage"},"KL30 supply",10,270,"Powertrain");
        yield return new("Slider",new[]{"Vehicle/Input/Accelerator"},"Accelerator",260,270,"Powertrain");
        yield return new("Check Button",new[]{"Vehicle/Input/ChargePlug"},"Charger",10,270,"Electric vehicle");
        yield return new("Slider",new[]{"Vehicle/Input/Brake"},"Brake pedal",10,270,"Chassis");
        yield return new("Slider",new[]{"Vehicle/Input/RoadFriction"},"Road friction",260,270,"Chassis");
        yield return new("Check Button",new[]{"Vehicle/Input/LightRequest"},"Lights",10,270,"Body and comfort");
        yield return new("Slider",new[]{"Vehicle/Input/HVACSetpoint"},"Cabin setpoint",260,270,"Body and comfort");
        yield return new("Slider",new[]{"Vehicle/Input/TyreLeak"},"Tyre leak",10,270,"Network and safety");
        yield return new("Slider",new[]{"Vehicle/Input/ParkingDistance"},"Obstacle distance",10,270,"Driver assistance");
    }
}
