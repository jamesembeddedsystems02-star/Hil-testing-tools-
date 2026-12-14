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
    // Stable, strongly typed slot IDs; registry paths and model access refer to the same storage.
    enum Slot
    {
        Vehicle_Ignition,
        Vehicle_SupplyVoltage,
        Vehicle_Accelerator,
        Vehicle_Brake,
        Vehicle_Steering,
        Vehicle_AmbientTemperature,
        Vehicle_RoadFriction,
        Vehicle_ChargePlug,
        Vehicle_HVACSetpoint,
        Vehicle_DoorOpen,
        Vehicle_SeatBeltLatched,
        Vehicle_LightRequest,
        Vehicle_TyreLeak,
        Vehicle_ParkingDistance,
        Vehicle_NetworkLoad,
        Vehicle_MediaVolume,
        ECM_InjectFault,
        ECM_Online,
        ECM_FaultActive,
        TCM_InjectFault,
        TCM_Online,
        TCM_FaultActive,
        BMS_InjectFault,
        BMS_Online,
        BMS_FaultActive,
        VCU_InjectFault,
        VCU_Online,
        VCU_FaultActive,
        MCU_InjectFault,
        MCU_Online,
        MCU_FaultActive,
        OBC_InjectFault,
        OBC_Online,
        OBC_FaultActive,
        DCDC_InjectFault,
        DCDC_Online,
        DCDC_FaultActive,
        ABS_InjectFault,
        ABS_Online,
        ABS_FaultActive,
        ESC_InjectFault,
        ESC_Online,
        ESC_FaultActive,
        EPS_InjectFault,
        EPS_Online,
        EPS_FaultActive,
        EPB_InjectFault,
        EPB_Online,
        EPB_FaultActive,
        BCM_InjectFault,
        BCM_Online,
        BCM_FaultActive,
        HVAC_InjectFault,
        HVAC_Online,
        HVAC_FaultActive,
        Cluster_InjectFault,
        Cluster_Online,
        Cluster_FaultActive,
        IVI_InjectFault,
        IVI_Online,
        IVI_FaultActive,
        Telematics_InjectFault,
        Telematics_Online,
        Telematics_FaultActive,
        Gateway_InjectFault,
        Gateway_Online,
        Gateway_FaultActive,
        SRS_InjectFault,
        SRS_Online,
        SRS_FaultActive,
        TPMS_InjectFault,
        TPMS_Online,
        TPMS_FaultActive,
        Suspension_InjectFault,
        Suspension_Online,
        Suspension_FaultActive,
        Camera_InjectFault,
        Camera_Online,
        Camera_FaultActive,
        Parking_InjectFault,
        Parking_Online,
        Parking_FaultActive,
        Retarder_InjectFault,
        Retarder_Online,
        Retarder_FaultActive,
        SCR_InjectFault,
        SCR_Online,
        SCR_FaultActive,
        ECM_EngineSpeed,
        ECM_CoolantTemperature,
        ECM_InjectionPulse,
        ECM_ThrottlePosition,
        TCM_Gear,
        TCM_OilTemperature,
        BMS_SOC,
        BMS_PackVoltage,
        BMS_PackCurrent,
        BMS_CellTemperature,
        VCU_TorqueRequest,
        MCU_MotorSpeed,
        MCU_MotorTorque,
        MCU_InverterTemperature,
        OBC_ChargePower,
        DCDC_OutputVoltage,
        ABS_WheelSpeedFL,
        ABS_WheelSpeedFR,
        ABS_WheelSpeedRL,
        ABS_WheelSpeedRR,
        ABS_BrakePressure,
        ABS_Active,
        ESC_YawRate,
        ESC_Active,
        EPS_AssistTorque,
        EPB_Applied,
        BCM_Headlamps,
        BCM_DoorAjar,
        HVAC_CabinTemperature,
        HVAC_Blower,
        Cluster_VehicleSpeed,
        Cluster_WarningLamp,
        IVI_AudioVolume,
        Telematics_TripDistance,
        Telematics_Connected,
        Gateway_BusLoad,
        Gateway_Forwarding,
        SRS_BeltWarning,
        SRS_CollisionObserved,
        TPMS_PressureFL,
        TPMS_LowPressure,
        Suspension_RideHeight,
        Camera_LaneConfidence,
        Parking_ObstacleDistance,
        Parking_Warning,
        Retarder_BrakeTorque,
        SCR_ExhaustTemperature,
        SCR_UreaDosing,
        Count
    }
    sealed record Signal(Slot Id, string Path, string Unit, double Min, double Max, double Initial, string Description);
    readonly record struct DomainSlots(Slot InjectFault, Slot Online, Slot FaultActive, bool ChargeAwake);
    readonly double[] values = new double[(int)Slot.Count];
    readonly DomainSlots[] domainSlots = new DomainSlots[Domains.Count];
    readonly List<Signal> inputs = new(), outputs = new();
    double cachedThermalDt = double.NaN;
    double thermal80, thermal100, thermal90, thermal45, thermal70, thermal35;

    public VehicleEcuSimulation()
    {
        void I(Slot id, string n, string u, double lo, double hi, double initial, string desc) =>
            inputs.Add(new(id, "Vehicle/Input/" + n, u, lo, hi, initial, desc));
        void O(Slot id, string ecu, string n, string u, double lo, double hi, double initial, string desc) =>
            outputs.Add(new(id, "ECU/" + ecu + "/" + n, u, lo, hi, initial, desc));
        I(Slot.Vehicle_Ignition,"Ignition", "-", 0, 1, 1, "Virtual KL15 on/off");
        I(Slot.Vehicle_SupplyVoltage,"SupplyVoltage", "V", 0, 18, 13.5, "Virtual low-voltage supply");
        I(Slot.Vehicle_Accelerator,"Accelerator", "%", 0, 100, 20, "Driver accelerator stimulus");
        I(Slot.Vehicle_Brake,"Brake", "%", 0, 100, 0, "Driver brake stimulus");
        I(Slot.Vehicle_Steering,"Steering", "deg", -540, 540, 0, "Steering wheel stimulus");
        I(Slot.Vehicle_AmbientTemperature,"AmbientTemperature", "degC", -40, 60, 25, "Ambient temperature");
        I(Slot.Vehicle_RoadFriction,"RoadFriction", "-", 0.05, 1, 0.9, "Simplified friction coefficient");
        I(Slot.Vehicle_ChargePlug,"ChargePlug", "-", 0, 1, 0, "EV charger connected");
        I(Slot.Vehicle_HVACSetpoint,"HVACSetpoint", "degC", 16, 30, 22, "Cabin target temperature");
        I(Slot.Vehicle_DoorOpen,"DoorOpen", "-", 0, 1, 0, "Door switch");
        I(Slot.Vehicle_SeatBeltLatched,"SeatBeltLatched", "-", 0, 1, 1, "Virtual driver belt switch");
        I(Slot.Vehicle_LightRequest,"LightRequest", "-", 0, 1, 0, "Headlamp switch");
        I(Slot.Vehicle_TyreLeak,"TyreLeak", "kPa/s", 0, 20, 0, "Front left tyre leak stimulus");
        I(Slot.Vehicle_ParkingDistance,"ParkingDistance", "m", 0, 5, 2, "Nearest parking obstacle stimulus");
        I(Slot.Vehicle_NetworkLoad,"NetworkLoad", "%", 0, 100, 15, "Synthetic bus utilization stimulus (not measured CAN load)");
        I(Slot.Vehicle_MediaVolume,"MediaVolume", "%", 0, 100, 30, "Infotainment volume request");
        for (int i = 0; i < Domains.Count; i++)
        {
            string ecu = Domains[i];
            Slot inject = Enum.Parse<Slot>(ecu + "_InjectFault"), online = Enum.Parse<Slot>(ecu + "_Online"), fault = Enum.Parse<Slot>(ecu + "_FaultActive");
            domainSlots[i] = new(inject, online, fault, ecu is "BMS" or "OBC" or "DCDC");
            inputs.Add(new(inject, "ECU/" + ecu + "/InjectFault", "-", 0, 1, 0, "Synthetic local ECU failure"));
            O(online, ecu, "Online", "-", 0, 1, 1, "Virtual power and local health status");
            O(fault, ecu, "FaultActive", "-", 0, 1, 0, "Synthetic active fault, not an actual diagnostic trouble code");
        }
        O(Slot.ECM_EngineSpeed,"ECM","EngineSpeed","rpm",0,8000,800,"Illustrative engine speed");
        O(Slot.ECM_CoolantTemperature,"ECM","CoolantTemperature","degC",-40,150,25,"First-order coolant model");
        O(Slot.ECM_InjectionPulse,"ECM","InjectionPulse","ms",0,20,0,"Illustrative injector command");
        O(Slot.ECM_ThrottlePosition,"ECM","ThrottlePosition","%",0,100,0,"Throttle command");
        O(Slot.TCM_Gear,"TCM","Gear","-",0,6,0,"Speed-derived gear");
        O(Slot.TCM_OilTemperature,"TCM","OilTemperature","degC",-40,150,25,"Transmission oil temperature");
        O(Slot.BMS_SOC,"BMS","SOC","%",0,100,80,"Integrated illustrative charge state");
        O(Slot.BMS_PackVoltage,"BMS","PackVoltage","V",0,450,0,"Open circuit estimate");
        O(Slot.BMS_PackCurrent,"BMS","PackCurrent","A",-300,300,0,"Positive discharge, negative charge");
        O(Slot.BMS_CellTemperature,"BMS","CellTemperature","degC",-40,100,25,"First-order pack thermal state");
        O(Slot.VCU_TorqueRequest,"VCU","TorqueRequest","Nm",-200,400,0,"EV request, independent of the ADAS plant");
        O(Slot.MCU_MotorSpeed,"MCU","MotorSpeed","rpm",0,20000,0,"Speed-derived motor speed");
        O(Slot.MCU_MotorTorque,"MCU","MotorTorque","Nm",-200,400,0,"Illustrative motor torque");
        O(Slot.MCU_InverterTemperature,"MCU","InverterTemperature","degC",-40,150,25,"First-order inverter temperature");
        O(Slot.OBC_ChargePower,"OBC","ChargePower","kW",0,11,0,"AC charger power");
        O(Slot.DCDC_OutputVoltage,"DCDC","OutputVoltage","V",0,16,0,"Low-voltage converter output");
        O(Slot.ABS_WheelSpeedFL,"ABS","WheelSpeedFL","km/h",0,216,0,"Front-left wheel estimate");
        O(Slot.ABS_WheelSpeedFR,"ABS","WheelSpeedFR","km/h",0,216,0,"Front-right wheel estimate");
        O(Slot.ABS_WheelSpeedRL,"ABS","WheelSpeedRL","km/h",0,216,0,"Rear-left wheel estimate");
        O(Slot.ABS_WheelSpeedRR,"ABS","WheelSpeedRR","km/h",0,216,0,"Rear-right wheel estimate");
        O(Slot.ABS_BrakePressure,"ABS","BrakePressure","bar",0,160,0,"Pedal-derived pressure");
        O(Slot.ABS_Active,"ABS","Active","-",0,1,0,"Illustrative low-friction braking flag");
        O(Slot.ESC_YawRate,"ESC","YawRate","deg/s",-150,150,0,"Steering/speed derived yaw");
        O(Slot.ESC_Active,"ESC","Active","-",0,1,0,"Illustrative stability intervention flag");
        O(Slot.EPS_AssistTorque,"EPS","AssistTorque","Nm",-12,12,0,"Speed-sensitive steering assistance");
        O(Slot.EPB_Applied,"EPB","Applied","-",0,1,0,"Illustrative stationary brake status");
        O(Slot.BCM_Headlamps,"BCM","Headlamps","-",0,1,0,"Headlamp command");
        O(Slot.BCM_DoorAjar,"BCM","DoorAjar","-",0,1,0,"Door switch indication");
        O(Slot.HVAC_CabinTemperature,"HVAC","CabinTemperature","degC",-40,80,25,"First-order cabin thermal model");
        O(Slot.HVAC_Blower,"HVAC","Blower","%",0,100,0,"Temperature error based blower command");
        O(Slot.Cluster_VehicleSpeed,"Cluster","VehicleSpeed","km/h",0,216,0,"Displayed vehicle speed");
        O(Slot.Cluster_WarningLamp,"Cluster","WarningLamp","-",0,1,0,"Any synthetic ECU fault");
        O(Slot.IVI_AudioVolume,"IVI","AudioVolume","%",0,100,0,"Virtual audio setting");
        O(Slot.Telematics_TripDistance,"Telematics","TripDistance","m",0,1e9,0,"Shared plant odometer");
        O(Slot.Telematics_Connected,"Telematics","Connected","-",0,1,0,"Synthetic connectivity status");
        O(Slot.Gateway_BusLoad,"Gateway","BusLoad","%",0,100,0,"Synthetic load, not physical CAN telemetry");
        O(Slot.Gateway_Forwarding,"Gateway","Forwarding","-",0,1,0,"Virtual gateway readiness");
        O(Slot.SRS_BeltWarning,"SRS","BeltWarning","-",0,1,0,"Illustrative warning on moving with belt unlatched");
        O(Slot.SRS_CollisionObserved,"SRS","CollisionObserved","-",0,1,0,"Plant collision indication only; no deployment model");
        O(Slot.TPMS_PressureFL,"TPMS","PressureFL","kPa",0,350,240,"Front-left pressure with simulated leak");
        O(Slot.TPMS_LowPressure,"TPMS","LowPressure","-",0,1,0,"Illustrative pressure warning");
        O(Slot.Suspension_RideHeight,"Suspension","RideHeight","mm",0,250,160,"Illustrative speed-dependent ride height");
        O(Slot.Camera_LaneConfidence,"Camera","LaneConfidence","%",0,100,0,"Synthetic lane confidence, no image processing");
        O(Slot.Parking_ObstacleDistance,"Parking","ObstacleDistance","m",0,5,0,"Virtual parking sensor reading");
        O(Slot.Parking_Warning,"Parking","Warning","-",0,1,0,"Low-speed obstacle warning");
        O(Slot.Retarder_BrakeTorque,"Retarder","BrakeTorque","Nm",0,2000,0,"Illustrative retarder braking request");
        O(Slot.SCR_ExhaustTemperature,"SCR","ExhaustTemperature","degC",-40,700,25,"First-order exhaust thermal model");
        O(Slot.SCR_UreaDosing,"SCR","UreaDosing","g/s",0,2,0,"Illustrative dosing command");
        if (inputs.Concat(outputs).Select(s => s.Id).Distinct().Count() != (int)Slot.Count)
            throw new InvalidOperationException("ECU slot definitions are incomplete or duplicated.");
        Reset();
    }

    public void Register(VariableRegistry registry)
    {
        foreach (var s in inputs)
            registry.Add(new Variable(s.Path,s.Unit,VariableKind.Input,s.Min,s.Max,s.Description,
                () => values[(int)s.Id], v => values[(int)s.Id] = v));
        foreach (var s in outputs)
            registry.Add(new Variable(s.Path,s.Unit,VariableKind.Measurement,s.Min,s.Max,s.Description,
                () => values[(int)s.Id]));
    }

    public void Reset()
    {
        foreach (var s in inputs) values[(int)s.Id] = s.Initial;
        foreach (var s in outputs) values[(int)s.Id] = s.Initial;
    }

    double Get(Slot id) => values[(int)id];
    void Set(Slot id, double value) => values[(int)id] = value;
    bool Online(Slot id) => Get(id) == 1;
    void Command(Slot id, Slot online, double value) => Set(id, Online(online) ? value : 0);
    void Thermal(Slot id, double target, double factor)
    {
        double old = Get(id);
        Set(id, old + (target - old) * factor);
    }

    public void Advance(Sample sample,double travel,double dt)
    {
        // The time constants are fixed; recompute only when the caller changes the step duration.
        if (dt != cachedThermalDt)
        {
            cachedThermalDt = dt;
            thermal80 = 1-Math.Exp(-dt/80); thermal100 = 1-Math.Exp(-dt/100);
            thermal90 = 1-Math.Exp(-dt/90); thermal45 = 1-Math.Exp(-dt/45);
            thermal70 = 1-Math.Exp(-dt/70); thermal35 = 1-Math.Exp(-dt/35);
        }
        bool powered = Get(Slot.Vehicle_Ignition) >= 0.5 && Get(Slot.Vehicle_SupplyVoltage) >= 9 && Get(Slot.Vehicle_SupplyVoltage) <= 16;
        bool plugged = Get(Slot.Vehicle_ChargePlug) >= 0.5;
        bool supplyOk = Get(Slot.Vehicle_SupplyVoltage) >= 9 && Get(Slot.Vehicle_SupplyVoltage) <= 16;
        bool anyFault = false;
        for (int i = 0; i < domainSlots.Length; i++)
        {
            var domain = domainSlots[i];
            bool fault = !supplyOk || Get(domain.InjectFault) >= 0.5;
            bool awake = powered || (supplyOk && plugged && domain.ChargeAwake);
            anyFault |= fault;
            Set(domain.FaultActive,fault ? 1 : 0);
            Set(domain.Online,awake && !fault ? 1 : 0);
        }
        double speed = Math.Clamp(sample.EgoSpeed*3.6,0,216), pedal=Get(Slot.Vehicle_Accelerator), brake=Get(Slot.Vehicle_Brake);
        double ambient=Get(Slot.Vehicle_AmbientTemperature), steering=Get(Slot.Vehicle_Steering), friction=Get(Slot.Vehicle_RoadFriction);
        double gear=speed<1?0:Math.Clamp(1+Math.Floor(speed/25),1,6);
        Command(Slot.TCM_Gear,Slot.TCM_Online,gear);
        Command(Slot.ECM_EngineSpeed,Slot.ECM_Online,Math.Clamp(800+speed*95/Math.Max(1,gear)+pedal*12,800,8000));
        Command(Slot.ECM_ThrottlePosition,Slot.ECM_Online,pedal);
        Command(Slot.ECM_InjectionPulse,Slot.ECM_Online,1+pedal*0.11);
        Thermal(Slot.ECM_CoolantTemperature,Online(Slot.ECM_Online)?Math.Max(ambient,88+pedal*.15):ambient,thermal80);
        Thermal(Slot.TCM_OilTemperature,Online(Slot.TCM_Online)?Math.Max(ambient,65+pedal*.2):ambient,thermal100);
        double soc=Get(Slot.BMS_SOC);
        double charge=plugged && Online(Slot.BMS_Online) && Online(Slot.OBC_Online) && soc<100?7.2:0;
        double torque=!plugged && Online(Slot.BMS_Online) && Online(Slot.MCU_Online) && soc>0 ? Math.Clamp(pedal*3.2-brake*2,-200,320):0;
        Command(Slot.VCU_TorqueRequest,Slot.VCU_Online,torque);
        Command(Slot.MCU_MotorTorque,Slot.MCU_Online,Get(Slot.VCU_TorqueRequest));
        Command(Slot.MCU_MotorSpeed,Slot.MCU_Online,Math.Min(20000,speed*55));
        double voltage=Online(Slot.BMS_Online)?300+soc:0;
        double current=Online(Slot.BMS_Online) ? (charge>0?-charge*1000/voltage:Get(Slot.MCU_MotorTorque)*.65):0;
        current=Math.Clamp(current,-300,300);
        if (soc<=0 && current>0 || soc>=100 && current<0) current=0;
        Set(Slot.BMS_PackCurrent,current);
        Set(Slot.BMS_SOC,Math.Clamp(soc-current*dt/3600/150*100,0,100));
        Set(Slot.BMS_PackVoltage,Online(Slot.BMS_Online)?300+Get(Slot.BMS_SOC):0);
        Thermal(Slot.BMS_CellTemperature,ambient+Math.Abs(current)*.12,thermal90);
        Thermal(Slot.MCU_InverterTemperature,ambient+Math.Abs(current)*.25,thermal45);
        Set(Slot.OBC_ChargePower,charge);
        Command(Slot.DCDC_OutputVoltage,Slot.DCDC_Online,13.8);
        bool slipping=brake>30 && friction<0.4 && speed>5;
        Command(Slot.ABS_WheelSpeedFL,Slot.ABS_Online,speed*(slipping ? .85 : 1));
        Command(Slot.ABS_WheelSpeedFR,Slot.ABS_Online,speed*(slipping ? .92 : 1));
        Command(Slot.ABS_WheelSpeedRL,Slot.ABS_Online,speed);
        Command(Slot.ABS_WheelSpeedRR,Slot.ABS_Online,speed);
        Command(Slot.ABS_BrakePressure,Slot.ABS_Online,brake*1.6);
        Command(Slot.ABS_Active,Slot.ABS_Online,slipping?1:0);
        double yaw=Math.Clamp(steering*speed/400,-150,150);
        Command(Slot.ESC_YawRate,Slot.ESC_Online,yaw);
        Command(Slot.ESC_Active,Slot.ESC_Online,Math.Abs(yaw)>20 && friction<.5?1:0);
        Command(Slot.EPS_AssistTorque,Slot.EPS_Online,Math.Clamp(steering/30/(1+speed/40),-12,12));
        Command(Slot.EPB_Applied,Slot.EPB_Online,speed<1 && brake>50?1:0);
        Command(Slot.BCM_Headlamps,Slot.BCM_Online,Get(Slot.Vehicle_LightRequest)>=.5?1:0);
        Command(Slot.BCM_DoorAjar,Slot.BCM_Online,Get(Slot.Vehicle_DoorOpen)>=.5?1:0);
        double cabin=Get(Slot.HVAC_CabinTemperature);
        Command(Slot.HVAC_Blower,Slot.HVAC_Online,Math.Min(100,Math.Abs(cabin-Get(Slot.Vehicle_HVACSetpoint))*12));
        Thermal(Slot.HVAC_CabinTemperature,Online(Slot.HVAC_Online)?Get(Slot.Vehicle_HVACSetpoint):ambient,thermal70);
        Command(Slot.Cluster_VehicleSpeed,Slot.Cluster_Online,speed);
        Command(Slot.Cluster_WarningLamp,Slot.Cluster_Online,anyFault?1:0);
        Command(Slot.IVI_AudioVolume,Slot.IVI_Online,Get(Slot.Vehicle_MediaVolume));
        Command(Slot.Telematics_TripDistance,Slot.Telematics_Online,Math.Clamp(travel,0,1e9));
        Command(Slot.Telematics_Connected,Slot.Telematics_Online,Online(Slot.Gateway_Online)?1:0);
        Command(Slot.Gateway_BusLoad,Slot.Gateway_Online,Get(Slot.Vehicle_NetworkLoad));
        Command(Slot.Gateway_Forwarding,Slot.Gateway_Online,1);
        Command(Slot.SRS_BeltWarning,Slot.SRS_Online,speed>5 && Get(Slot.Vehicle_SeatBeltLatched)<.5?1:0);
        Command(Slot.SRS_CollisionObserved,Slot.SRS_Online,sample.Collision?1:0);
        Set(Slot.TPMS_PressureFL,Math.Max(0,Get(Slot.TPMS_PressureFL)-Get(Slot.Vehicle_TyreLeak)*dt));
        Command(Slot.TPMS_LowPressure,Slot.TPMS_Online,Get(Slot.TPMS_PressureFL)<190?1:0);
        Command(Slot.Suspension_RideHeight,Slot.Suspension_Online,160-Math.Min(30,speed*.15));
        Command(Slot.Camera_LaneConfidence,Slot.Camera_Online,Math.Clamp(95-Math.Abs(steering)*.12,0,100));
        Command(Slot.Parking_ObstacleDistance,Slot.Parking_Online,Get(Slot.Vehicle_ParkingDistance));
        Command(Slot.Parking_Warning,Slot.Parking_Online,speed<10 && Get(Slot.Vehicle_ParkingDistance)<.5?1:0);
        Command(Slot.Retarder_BrakeTorque,Slot.Retarder_Online,Math.Min(2000,brake*20)*Math.Min(1,speed/20));
        Thermal(Slot.SCR_ExhaustTemperature,Online(Slot.SCR_Online)?Math.Max(ambient,150+pedal*4):ambient,thermal35);
        Command(Slot.SCR_UreaDosing,Slot.SCR_Online,Get(Slot.SCR_ExhaustTemperature)>200?pedal*.02:0);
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
