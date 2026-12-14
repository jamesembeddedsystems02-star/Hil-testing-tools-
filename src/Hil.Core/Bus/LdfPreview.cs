using System.Globalization;
using System.Text.RegularExpressions;

namespace Hil.Core.Bus;

public sealed record LinSignal(string Name, int Width, ulong Initial, string Publisher, IReadOnlyList<string> Subscribers);
public sealed record LinPlacement(string Signal, int Offset);
public sealed record LinFrame(string Name, int Id, string Publisher, int Bytes, IReadOnlyList<LinPlacement> Signals);
public sealed record LinSlot(string Frame, decimal DelayMs);
public sealed record LinSchedule(string Name, IReadOnlyList<LinSlot> Slots);

/// <summary>Read-only LIN 2.x scalar/unconditional LDF preview; never opens a bus.</summary>
public sealed record LdfPreview(decimal SpeedKbps, string Master, IReadOnlyList<string> Slaves,
    IReadOnlyList<LinSignal> Signals, IReadOnlyList<LinFrame> Frames, IReadOnlyList<LinSchedule> Schedules)
{
    public static LdfPreview Parse(string source) => new Parser(source).Parse();

    public const string Example = """
        LIN_description_file;
        LIN_protocol_version = "2.1";
        LIN_language_version = "2.1";
        LIN_speed = 19.2 kbps;
        Nodes { Master: Tester, 5 ms, 0.1 ms; Slaves: DemoLamp; }
        Signals {
            LampCommand: 1, 0, Tester, DemoLamp;
            LampStatus: 8, 0x10, DemoLamp, Tester;
        }
        Frames {
            LampRequest: 0x12, Tester, 1 { LampCommand, 0; }
            LampReply: 0x13, DemoLamp, 1 { LampStatus, 0; }
        }
        Schedule_tables {
            Normal { LampRequest delay 10 ms; LampReply delay 15 ms; }
        }
        """;

    sealed class Parser(string source)
    {
        static readonly Regex Lex = new(@"\G(?:\s+|//[^\r\n]*|/\*[\s\S]*?\*/|(""[^""\r\n]*""|0[xX][0-9a-fA-F]+|[0-9]+(?:\.[0-9]+)?|[A-Za-z_][A-Za-z0-9_]*|[{}:,;=]))");
        int p, tokenStart;
        string token = "";
        void Next()
        {
            token = "";
            while (p < source.Length)
            {
                tokenStart = p;
                var m = Lex.Match(source, p);
                if (!m.Success) throw Error("Unrecognized syntax");
                p += m.Length;
                if (m.Groups[1].Success) { token = m.Groups[1].Value; return; }
            }
            tokenStart = p;
        }
        FormatException Error(string message) => new($"{message} at line {source.Take(tokenStart).Count(c => c == '\n') + 1}.");
        bool Eat(string expected) { if (token != expected) return false; Next(); return true; }
        void Need(string expected) { if (!Eat(expected)) throw Error($"Expected '{expected}', found '{token}'"); }
        string Name()
        {
            if (token.Length == 0 || !(char.IsAsciiLetter(token[0]) || token[0] == '_')) throw Error("Expected identifier");
            var value = token; Next(); return value;
        }
        ulong Integer()
        {
            var hex = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (!ulong.TryParse(hex ? token[2..] : token, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out var value)) throw Error("Expected unsigned integer");
            Next(); return value;
        }
        int Bounded(int min, int max)
        {
            var v = Integer();
            return v >= (ulong)min && v <= (ulong)max ? (int)v : throw Error($"Integer outside {min}–{max}");
        }
        decimal Number()
        {
            if (!decimal.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v))
                throw Error("Expected decimal number");
            Next(); return v;
        }
        void Version(string field)
        {
            Need(field); Need("=");
            if (token is not ("\"2.0\"" or "\"2.1\"" or "\"2.2\"")) throw Error($"Unsupported {field}");
            Next(); Need(";");
        }
        public LdfPreview Parse()
        {
            if (source.Length > 1_000_000) throw Error("LDF preview exceeds 1,000,000 characters");
            Next(); Need("LIN_description_file"); Need(";");
            Version("LIN_protocol_version"); Version("LIN_language_version");
            Need("LIN_speed"); Need("="); var speed = Number(); Need("kbps"); Need(";");
            if (speed is <= 0 or > 20) throw Error("LIN speed must be above 0 and at most 20 kbps");
            Need("Nodes"); Need("{"); Need("Master"); Need(":"); var master = Name(); Need(",");
            var timeBase = Number(); Need("ms"); Need(","); var jitter = Number(); Need("ms"); Need(";");
            if (timeBase <= 0 || jitter >= timeBase) throw Error("Invalid master time base or jitter");
            Need("Slaves"); Need(":"); var slaves = new List<string> { Name() };
            while (Eat(",")) slaves.Add(Name());
            Need(";"); Need("}");
            var nodes = slaves.ToHashSet(StringComparer.Ordinal);
            if (nodes.Count != slaves.Count || !nodes.Add(master)) throw Error("Duplicate node name");

            Need("Signals"); Need("{"); var signals = new Dictionary<string, LinSignal>(StringComparer.Ordinal);
            while (!Eat("}"))
            {
                var name = Name(); Need(":"); var width = Bounded(1, 16); Need(","); var init = Integer(); Need(",");
                var pub = Name(); Need(","); var subs = new List<string> { Name() };
                while (Eat(",")) subs.Add(Name());
                Need(";");
                if (init >= (1UL << width)) throw Error($"Initial value exceeds width for {name}");
                if (!nodes.Contains(pub) || subs.Any(n => !nodes.Contains(n) || n == pub) || subs.Distinct().Count() != subs.Count)
                    throw Error($"Invalid publisher/subscribers for {name}");
                if (!signals.TryAdd(name, new(name, width, init, pub, subs.AsReadOnly()))) throw Error($"Duplicate signal {name}");
            }
            Need("Frames"); Need("{"); var frames = new Dictionary<string, LinFrame>(StringComparer.Ordinal); var ids = new HashSet<int>();
            while (!Eat("}"))
            {
                var name = Name(); Need(":"); var id = Bounded(0, 59); Need(","); var pub = Name(); Need(",");
                var bytes = Bounded(1, 8); Need("{");
                var placements = new List<LinPlacement>(); var bits = new bool[bytes * 8]; var names = new HashSet<string>(StringComparer.Ordinal);
                while (!Eat("}"))
                {
                    var signal = Name(); Need(","); var offset = Bounded(0, 63); Need(";");
                    if (!signals.TryGetValue(signal, out var def) || def.Publisher != pub)
                        throw Error($"Unknown signal or inconsistent publisher for {name}/{signal}");
                    if (!names.Add(signal) || offset + def.Width > bits.Length || bits.Skip(offset).Take(def.Width).Any(b => b))
                        throw Error($"Duplicate, overlapping or out-of-frame signal {name}/{signal}");
                    Array.Fill(bits, true, offset, def.Width);
                    placements.Add(new(signal, offset));
                }
                if (!nodes.Contains(pub) || placements.Count == 0) throw Error($"Missing publisher or signals for {name}");
                if (!ids.Add(id) || !frames.TryAdd(name, new(name, id, pub, bytes, placements.AsReadOnly())))
                    throw Error($"Duplicate frame name or ID for {name}");
            }
            Need("Schedule_tables"); Need("{"); var schedules = new Dictionary<string, LinSchedule>(StringComparer.Ordinal);
            while (!Eat("}"))
            {
                var name = Name(); Need("{"); var slots = new List<LinSlot>();
                while (!Eat("}"))
                {
                    var frame = Name(); Need("delay"); var delay = Number(); Need("ms"); Need(";");
                    if (!frames.ContainsKey(frame)) throw Error($"Unknown or unsupported schedule entry {frame}");
                    if (delay <= 0 || delay > 60000 || delay % timeBase != 0) throw Error($"Delay for {frame} must be a positive master time-base multiple up to 60000 ms");
                    slots.Add(new(frame, delay));
                }
                if (slots.Count == 0 || !schedules.TryAdd(name, new(name, slots.AsReadOnly()))) throw Error($"Empty or duplicate schedule {name}");
            }
            if (token.Length != 0) throw Error($"Unsupported section '{token}'");
            if (frames.Count == 0 || schedules.Count == 0) throw Error("At least one frame and schedule are required");
            return new(speed, master, slaves.AsReadOnly(), signals.Values.ToList().AsReadOnly(),
                frames.Values.ToList().AsReadOnly(), schedules.Values.ToList().AsReadOnly());
        }
    }
}
