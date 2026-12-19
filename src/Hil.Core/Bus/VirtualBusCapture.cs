using System.Globalization;
using System.Text.Json;

namespace Hil.Core.Bus;

/// <summary>Bounded software-only virtual CAN capture: native JSON for saving, plus Vector ASC log import for replay.</summary>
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

    /// <summary>Largest Vector ASC text accepted for import (characters).</summary>
    public const int MaxAscChars = 20_000_000;

    /// <summary>Frames of a native capture or a Vector ASC log, with a one-line description of what was loaded.</summary>
    public sealed record ImportResult(Entry[] Frames, string Format, string Summary);

    public static Entry[] Read(string text) => Import(text).Frames;

    /// <summary>
    /// Reads a native virtual capture (JSON) or a Vector ASC log, as written by CANoe/CANalyzer, python-can
    /// and this tool's own "Export ASC log". From an ASC log the classical CAN and CAN FD data frames of the
    /// first channel are taken; the first frame becomes time zero, like a native capture. Remote and error
    /// frames, bus statistics and other channels are not replayed and are counted in the summary.
    /// </summary>
    public static ImportResult Import(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.AsSpan().TrimStart().StartsWith("{"))
        {
            if (text.Length > MaxFileBytes) throw new InvalidDataException("Virtual CAN capture is too large.");
            var capture = JsonImport.Deserialize<Document>(text, null, "Virtual CAN capture");
            Validate(capture);
            return new(capture!.Frames, "native", $"Native virtual capture: {capture.Frames.Length} frame(s) over {capture.Frames[^1].Seconds.ToString("F3", CultureInfo.InvariantCulture)} s.");
        }
        return ReadAsc(text);
    }

    static ImportResult ReadAsc(string text)
    {
        if (text.Length > MaxAscChars) throw new InvalidDataException("ASC log is too large (20 million characters at most).");
        bool hex = true, relative = false;
        var frames = new List<Entry>();
        double clock = 0, origin = 0, previous = 0;
        int? channel = null;
        int otherChannels = 0, ignoredEvents = 0, beyondCapacity = 0, lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var t = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) continue;
            if (t[0] == "base" && t.Length >= 2)
            {
                // "base hex  timestamps absolute" or "base dec  timestamps relative"
                hex = t[1] != "dec";
                relative = Array.IndexOf(t, "relative") > 0;
                continue;
            }
            // Event lines start with a plain decimal time stamp; header, comment and trigger-block lines do not.
            if (!t[0].All(c => char.IsAsciiDigit(c) || c == '.') || !char.IsAsciiDigit(t[0][0]) ||
                !double.TryParse(t[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double stamp) || !double.IsFinite(stamp))
                continue;
            // Relative stamps are the distance to the previous event of any kind.
            double time = relative ? clock + stamp : stamp;
            clock = time;
            if (!TryAscFrame(t, hex, out int ch, out uint id, out byte[] data, out string? problem))
            {
                if (problem is not null) throw new InvalidDataException($"Line {lineNo}: {problem}");
                if (t.Length > 1 && t[1] != "Start") ignoredEvents++; // "Start of measurement" is not a bus event
                continue;
            }
            channel ??= ch;
            if (ch != channel) { otherChannels++; continue; }
            if (frames.Count == 0) origin = time;
            double seconds = time - origin;
            if (seconds < previous) throw new InvalidDataException($"Line {lineNo}: time stamp goes backwards.");
            if (seconds > 86400) throw new InvalidDataException($"Line {lineNo}: the log spans more than 24 hours.");
            if (frames.Count == VirtualCanBus.TraceCapacity) { beyondCapacity++; continue; }
            previous = seconds;
            frames.Add(new(seconds, id, data));
        }
        if (frames.Count == 0)
            throw new InvalidDataException("No CAN data frames found. Expected a native virtual capture (*.gscan) or a Vector ASC log (*.asc).");
        var summary = new System.Text.StringBuilder(FormattableString.Invariant(
            $"Vector ASC log: {frames.Count} CAN frame(s) of channel {channel} over {previous:F3} s"));
        if (beyondCapacity > 0) summary.Append(FormattableString.Invariant($"; {beyondCapacity} later frame(s) beyond the {VirtualCanBus.TraceCapacity}-frame replay limit not loaded"));
        if (otherChannels > 0) summary.Append(FormattableString.Invariant($"; {otherChannels} frame(s) of other channels ignored"));
        if (ignoredEvents > 0) summary.Append(FormattableString.Invariant($"; {ignoredEvents} non-data event(s) ignored"));
        return new(frames.ToArray(), "asc", summary.Append('.').ToString());
    }

    // Classical: <time> <channel> <id>[x] <Rx|Tx> d <dlc> <bytes...> [Length = ...]
    // CAN FD:    <time> CANFD <channel> <Rx|Tx> <id>[x] [name] <brs> <esi> <dlc> <length> <bytes...> ...
    // Returns false without a problem for an event that is not a data frame.
    static bool TryAscFrame(string[] t, bool hex, out int channel, out uint encodedId, out byte[] data, out string? problem)
    {
        channel = 0; encodedId = 0; data = []; problem = null;
        var style = hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        bool fd = t.Length > 1 && t[1] == "CANFD";
        int at = fd ? 2 : 1;
        if (t.Length < at + 4 || !int.TryParse(t[at], NumberStyles.None, CultureInfo.InvariantCulture, out channel)) return false;
        string direction = fd ? t[at + 1] : t[at + 2], idText = fd ? t[at + 2] : t[at + 1];
        if (direction is not ("Rx" or "Tx")) return false;
        bool extended = idText.EndsWith('x') || idText.EndsWith('X');
        if (!uint.TryParse(extended ? idText[..^1] : idText, style, CultureInfo.InvariantCulture, out uint id)) return false;
        int length, first;
        if (fd)
        {
            int next = at + 3;
            // Optional symbolic message name before the BRS and ESI flags.
            if (next < t.Length && !t[next].All(char.IsAsciiDigit)) next++;
            if (t.Length < next + 4 || !int.TryParse(t[next + 3], NumberStyles.None, CultureInfo.InvariantCulture, out length))
            { problem = "incomplete CAN FD frame."; return false; }
            if (length is < 0 or (> 8 and not (12 or 16 or 20 or 24 or 32 or 48 or 64)))
            { problem = $"{length} bytes is not a CAN FD payload length."; return false; }
            first = next + 4;
        }
        else
        {
            if (t[at + 3] != "d") return false; // remote frame or another event
            if (t.Length < at + 5 || !int.TryParse(t[at + 4], style, CultureInfo.InvariantCulture, out int dlc) || dlc is < 0 or > 15)
            { problem = "invalid data length code."; return false; }
            length = Math.Min(dlc, 8);
            first = at + 5;
        }
        if (extended ? id > 0x1FFFFFFFu : id > 0x7FFu)
        { problem = extended ? "extended identifier exceeds 29 bits." : "standard identifier exceeds 11 bits (extended identifiers end with x)."; return false; }
        if (t.Length < first + length) { problem = "fewer data bytes than the frame length."; return false; }
        data = new byte[length];
        for (int i = 0; i < length; i++)
            if (!byte.TryParse(t[first + i], style, CultureInfo.InvariantCulture, out data[i]))
            { problem = $"invalid data byte '{t[first + i]}'."; return false; }
        encodedId = extended ? id | 0x80000000u : id;
        return true;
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
