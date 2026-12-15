using System.Text;

namespace Hil.Core;

/// <summary>In-process synthetic diagnostic monitor and UDS application-PDU subset. No ISO-TP transport or external ECU.</summary>
public sealed class VirtualDiagnosticInspector
{
    public const ushort SoftwareVersionDid = 0xF189;
    public const string SoftwareVersion = "GS-ACC-SIM-1.0";
    public const int RadarInputDtc = 0x123456; // Synthetic training identifier, not an OEM assignment.
    public const byte TestFailed = 0x01, Confirmed = 0x08, StatusAvailability = TestFailed | Confirmed;

    public const int SupplyUnderVoltageDtc = 0x123457, SupplyOverVoltageDtc = 0x123458;
    public const ushort SupplyVoltageDid = 0xF200; // Local training DID, not an OEM assignment.
    public const int VoltageDebounceSamples = 5; // 100 ms at the fixed 20 ms plant cadence.
    readonly VoltageMonitor under = new(), over = new();
    double supplyVoltage = 13.5;
    sealed class VoltageMonitor
    {
        int consecutive;
        public bool Active { get; private set; }
        public bool Stored { get; private set; }
        public byte Status => (byte)((Active ? TestFailed : 0) | (Stored ? Confirmed : 0));
        public double? FirstFailure { get; private set; }
        public void Observe(bool fault, double time)
        {
            consecutive = fault ? Math.Min(VoltageDebounceSamples, consecutive + 1) : 0;
            Active = consecutive == VoltageDebounceSamples;
            if (Active && !Stored) FirstFailure = time;
            Stored |= Active;
        }
        public void Clear() { consecutive = 0; Active = Stored = false; FirstFailure = null; }
    }
    public byte UnderVoltageStatus => under.Status;
    public byte OverVoltageStatus => over.Status;
    public byte RadarStatus => (byte)((active ? TestFailed : 0) | (stored ? Confirmed : 0));
    bool active, stored;
    double? firstFailure;
    double time;

    internal void Reset()
    {
        active = false;
        stored = false;
        firstFailure = null;
        time = 0;
        supplyVoltage = 13.5; under.Clear(); over.Clear();
    }

    internal void Observe(Sample sample, double voltage)
    {
        supplyVoltage = voltage;
        under.Observe(voltage < 9, sample.Time); over.Observe(voltage > 16, sample.Time);
        time = sample.Time;
        active = !sample.RadarValid;
        if (active && !stored) firstFailure = time;
        stored |= active;
    }

    public VirtualDiagnosticSnapshot Read() => new(time, RadarStatus, firstFailure);
    public IReadOnlyList<VirtualDtcState> ReadDtcStates() =>
    [
        new(RadarInputDtc, "Radar input", RadarStatus, firstFailure),
        new(SupplyUnderVoltageDtc, "Supply undervoltage", under.Status, under.FirstFailure),
        new(SupplyOverVoltageDtc, "Supply overvoltage", over.Status, over.FirstFailure)
    ];

    // Local dispatcher; a request is a complete diagnostic application PDU, not a CAN frame.
    // No session/security/timing or ISO-14229 conformance claim.
    public byte[] Request(ReadOnlySpan<byte> pdu)
    {
        if (pdu.IsEmpty) return [0x7F, 0, 0x13];
        byte sid = pdu[0];
        byte[] Nrc(byte code) => [0x7F, sid, code];
        switch (sid)
        {
            case 0x22:
                if (pdu.Length != 3) return Nrc(0x13);
                int did = (pdu[1] << 8) | pdu[2];
                if (did == SoftwareVersionDid) return Read().IdentityResponse();
                if (did == SupplyVoltageDid)
                {
                    int raw = (int)Math.Round(supplyVoltage * 100, MidpointRounding.AwayFromZero);
                    return [0x62, pdu[1], pdu[2], (byte)(raw >> 8), (byte)(raw & 0xFF)];
                }
                return Nrc(0x31);
            case 0x19:
                if (pdu.Length < 2) return Nrc(0x13);
                if (pdu[1] != 2) return Nrc(0x12);
                if (pdu.Length != 3) return Nrc(0x13);
                byte mask = pdu[2];
                var response = new List<byte> { 0x59, 2, StatusAvailability };
                void Append(int code, byte status)
                {
                    if ((mask & status & StatusAvailability) == 0) return;
                    response.AddRange([(byte)(code >> 16), (byte)((code >> 8) & 0xFF), (byte)(code & 0xFF), status]);
                }
                foreach (var dtc in ReadDtcStates()) Append(dtc.Code, dtc.Status);
                return response.ToArray();
            case 0x14:
                if (pdu.Length != 4) return Nrc(0x13);
                if (pdu[1] != 0xFF || pdu[2] != 0xFF || pdu[3] != 0xFF) return Nrc(0x31);
                active = stored = false; firstFailure = null; under.Clear(); over.Clear();
                return [0x54];
            default: return Nrc(0x11);
        }
    }
}

public sealed record VirtualDtcState(int Code, string Name, byte Status, double? FirstFailure)
{
    public bool Active => (Status & VirtualDiagnosticInspector.TestFailed) != 0;
    public bool Stored => (Status & VirtualDiagnosticInspector.Confirmed) != 0;
}

public sealed record VirtualDiagnosticSnapshot(double Time, byte RadarStatus, double? FirstFailure)
{
    public bool Active => (RadarStatus & VirtualDiagnosticInspector.TestFailed) != 0;
    public bool Stored => (RadarStatus & VirtualDiagnosticInspector.Confirmed) != 0;

    public string Identity => VirtualDiagnosticInspector.SoftwareVersion;

    // ReadDataByIdentifier response PDU examples; not transmitted.
    public byte[] IdentityRequest() => [0x22, (byte)(VirtualDiagnosticInspector.SoftwareVersionDid >> 8), (byte)(VirtualDiagnosticInspector.SoftwareVersionDid & 0xFF)];
    public byte[] IdentityResponse() => [0x62, .. IdentityRequest().Skip(1), .. Encoding.ASCII.GetBytes(Identity)];

    // ReadDTCInformation 0x02 reportDTCByStatusMask response PDU examples; not transmitted.
    public static byte[] RadarRequest(byte mask) => [0x19, 0x02, mask];
    public byte[] RadarResponse(byte mask)
    {
        var available = VirtualDiagnosticInspector.StatusAvailability;
        if ((mask & RadarStatus & available) == 0) return [0x59, 0x02, available];
        const int code = VirtualDiagnosticInspector.RadarInputDtc;
        return [0x59, 0x02, available, (byte)(code >> 16), (byte)((code >> 8) & 0xFF), (byte)(code & 0xFF), RadarStatus];
    }
}
