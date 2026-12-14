using System.Text;

namespace Hil.Core;

/// <summary>In-process virtual reference monitor. No diagnostic transport, external ECU, or service dispatcher.</summary>
public sealed class VirtualDiagnosticInspector
{
    public const ushort SoftwareVersionDid = 0xF189;
    public const string SoftwareVersion = "GS-ACC-SIM-1.0";
    public const int RadarInputDtc = 0x123456; // Synthetic training identifier, not an OEM assignment.
    public const byte TestFailed = 0x01, Confirmed = 0x08, StatusAvailability = TestFailed | Confirmed;

    bool active, stored;
    double? firstFailure;
    double time;

    internal void Reset()
    {
        active = false;
        stored = false;
        firstFailure = null;
        time = 0;
    }

    internal void Observe(Sample sample)
    {
        time = sample.Time;
        active = !sample.RadarValid;
        if (active && !stored) firstFailure = time;
        stored |= active;
    }

    public VirtualDiagnosticSnapshot Read() => new(time, (byte)((active ? TestFailed : 0) | (stored ? Confirmed : 0)), firstFailure);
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
