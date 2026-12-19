using System.Text.Json;

namespace Hil.Core.Bus;

/// <summary>Bounded, native software-only virtual CAN capture; not MDF or ASC.</summary>
public sealed class VirtualBusCapture
{
    public const int MaxFileBytes = 2_000_000;
    public sealed record Entry(double Seconds, uint EncodedId, byte[] Data);
    public sealed record Document(string Format, Entry[] Frames);
    const string Format = "global-scalar-virtual-can-v1";

    public static string Write(IEnumerable<CanFrame> trace)
    {
        var frames = trace.Take(VirtualCanBus.TraceCapacity + 1).ToArray();
        double origin = frames.FirstOrDefault()?.Time ?? 0;
        var capture = new Document(Format, frames.Select(f => new Entry(f.Time - origin, f.Id, f.Data.ToArray())).ToArray());
        Validate(capture);
        return JsonSerializer.Serialize(capture);
    }

    public static Entry[] Read(string text)
    {
        if (text.Length > MaxFileBytes) throw new InvalidDataException("Virtual CAN capture is too large.");
        var capture = JsonImport.Deserialize<Document>(text, null, "Virtual CAN capture");
        Validate(capture);
        return capture!.Frames;
    }

    static void Validate(Document? capture)
    {
        if (capture is null || capture.Format != Format || capture.Frames is null ||
            capture.Frames.Length is < 1 or > VirtualCanBus.TraceCapacity)
            throw new InvalidDataException("Expected a nonempty native virtual CAN capture within the trace capacity.");
        double previous = 0;
        foreach (var f in capture.Frames)
        {
            if (f is null || !double.IsFinite(f.Seconds) || f.Seconds < previous || f.Seconds > 86400 ||
                f.Data is null || f.Data.Length is > 8 and not (12 or 16 or 20 or 24 or 32 or 48 or 64) ||
                (f.EncodedId & 0x80000000u) == 0 && f.EncodedId > 0x7FFu ||
                (f.EncodedId & 0x60000000u) != 0)
                throw new InvalidDataException("Capture contains an invalid timestamp, arbitration ID or payload length.");
            previous = f.Seconds;
        }
    }
}
