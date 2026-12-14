using System.Globalization;
using System.Text.RegularExpressions;

namespace Hil.Core.Bus;

public enum ByteOrder { Intel, Motorola }
public enum DbcValueType { Integer, Float32, Float64 }

/// <summary>A signal of a CAN message as described in a DBC communication matrix.</summary>
public sealed record DbcSignal(string Name, int StartBit, int Length, ByteOrder Order, bool Signed,
    double Factor, double Offset, double Min, double Max, string Unit, IReadOnlyList<string> Receivers)
{
    public string Message { get; init; } = "";
    public DbcValueType ValueType { get; init; }
    public bool IsMultiplexer { get; init; }
    /// <summary>Raw selector value required by this branch; null denotes an always-active signal.</summary>
    public ulong? MultiplexValue { get; init; }
    public bool IsActiveFor(ulong? selectorValue) => !MultiplexValue.HasValue || MultiplexValue == selectorValue;
    public string Key => $"{Message}/{Name}";
}

public sealed record DbcMessage(uint Id, string Name, int Dlc, string Sender, IReadOnlyList<DbcSignal> Signals)
{
    /// <summary>Effective GenMsgCycleTime (ms): explicit value, attribute default, or zero.</summary>
    public int CycleTimeMs { get; init; }
    /// <summary>Delay before the first virtual transmission (ms).</summary>
    public int StartDelayMs { get; init; }
    /// <summary>Declared DBC send type; null preserves legacy cycle-only scheduling.</summary>
    public string? SendType { get; init; }
    public bool HasCyclicSchedule => CycleTimeMs > 0 && (SendType is null || IsCyclicSendType(SendType));
    internal static bool IsCyclicSendType(string type) =>
        type.Equals("cyclic", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("periodic", StringComparison.OrdinalIgnoreCase);
    public DbcSignal? Multiplexer => Signals.FirstOrDefault(s => s.IsMultiplexer);
    public ulong? ReadMultiplexValue(ReadOnlySpan<byte> payload) =>
        Multiplexer is { } selector ? CanCodec.ExtractRaw(payload, selector) : null;
    public IEnumerable<DbcSignal> ActiveSignals(ulong? selectorValue) =>
        Signals.Where(s => s.IsActiveFor(selectorValue));
    public bool Extended => (Id & 0x80000000u) != 0;
    public uint CanId => Id & 0x1FFFFFFFu;
}

/// <summary>
/// Parsed DBC file. Supports the subset needed for restbus simulation: BU_, BO_, SG_ (Intel/Motorola,
/// signed/unsigned, factor/offset, range, unit, receivers), cyclic timing, and start delay.
/// SIG_VALTYPE_ supports IEEE single and double precision. Simple single-selector multiplexing is supported;
/// nested or extended multiplex definitions are rejected. Value tables are not interpreted.
/// </summary>
public sealed class DbcDatabase
{
    public IReadOnlyList<string> Nodes { get; }
    public IReadOnlyList<DbcMessage> Messages { get; }
    public IReadOnlyList<string> Warnings { get; }
    public string SourceText { get; }

    readonly Dictionary<string, DbcSignal> signalsByKey = new(StringComparer.Ordinal);
    readonly Dictionary<string, DbcSignal?> signalsByBareName = new(StringComparer.Ordinal);

    DbcDatabase(IReadOnlyList<string> nodes, IReadOnlyList<DbcMessage> messages, List<string> warnings, string text)
    {
        Nodes = nodes;
        Messages = messages;
        Warnings = warnings;
        SourceText = text;
        foreach (var signal in AllSignals)
        {
            signalsByKey.Add(signal.Key, signal);
            if (!signalsByBareName.TryAdd(signal.Name, signal))
            {
                if (signalsByBareName[signal.Name] is not null)
                    warnings.Add($"Signal name '{signal.Name}' is ambiguous; use Message/Signal.");
                signalsByBareName[signal.Name] = null;
            }
        }
    }

    public IEnumerable<DbcSignal> AllSignals => Messages.SelectMany(m => m.Signals);
    public DbcMessage? FindMessage(string name) => Messages.FirstOrDefault(m => m.Name == name);

    /// <summary>Resolves Message/Signal or an unambiguous legacy bare name. Ambiguous bare names never bind.</summary>
    public DbcSignal? FindSignal(string name) => name.Contains('/')
        ? signalsByKey.GetValueOrDefault(name) : signalsByBareName.GetValueOrDefault(name);

    static readonly Regex MessageLine = new(@"^BO_\s+(\d+)\s+(\w+)\s*:\s*(\d+)\s+(\w+)$", RegexOptions.Compiled);
    static readonly Regex SignalLine = new(
        @"^SG_\s+(\w+)\s*(\w*)\s*:\s*(\d+)\|(\d+)@([01])([+-])\s*\(\s*([^,\s]+)\s*,\s*([^)\s]+)\s*\)\s*\[\s*([^|\s]+)\s*\|\s*([^\]\s]+)\s*\]\s*""([^""]*)""\s*(.*)$",
        RegexOptions.Compiled);
    static readonly Regex MessageTimingLine = new(
        """^BA_\s+"(GenMsgCycleTime|GenMsgStartDelayTime|GenMsgSendType)"\s+BO_\s+(\d+)\s+("[^"]*"|[^\s;]+)\s*;\s*$""",
        RegexOptions.Compiled);
    static readonly Regex DefaultTimingLine = new(
        """^BA_DEF_DEF_\s+"(GenMsgCycleTime|GenMsgStartDelayTime|GenMsgSendType)"\s+("[^"]*"|[^\s;]+)\s*;\s*$""",
        RegexOptions.Compiled);
    static readonly Regex SendTypeEnumLine = new(
        """^BA_DEF_\s+BO_\s+"GenMsgSendType"\s+ENUM\s+(.+);\s*$""", RegexOptions.Compiled);

    static readonly Regex ValueTypeLine = new(@"^SIG_VALTYPE_\s+(\d+)\s+(\w+)\s*:\s*(\d+)\s*;\s*$", RegexOptions.Compiled);
    public static DbcDatabase Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 5_000_000) throw new InvalidDataException("DBC file too large (max 5 MB).");
        var nodes = new List<string>();
        var warnings = new List<string>();
        var messages = new List<(uint Id, string Name, int Dlc, string Sender, List<DbcSignal> Signals)>();
        var messageIds = new HashSet<uint>();
        var messageNames = new HashSet<string>(StringComparer.Ordinal);
        var timing = new Dictionary<(uint Id, string Key), (string Value, int Line)>();
        var defaults = new Dictionary<string, (string Value, int Line)>(StringComparer.Ordinal);
        string[] sendTypeEnum = Array.Empty<string>();
        var valueTypes = new Dictionary<(uint Id, string Signal), (DbcValueType Type, int Line)>();
        bool skipIndependentSignals = false;
        int lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.StartsWith("BU_:", StringComparison.Ordinal) || line.StartsWith("BU_ :", StringComparison.Ordinal))
            {
                nodes.AddRange(line[(line.IndexOf(':') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                continue;
            }
            if (line == "BO_" || (line.Length > 3 && line.StartsWith("BO_", StringComparison.Ordinal) && char.IsWhiteSpace(line[3])))
            {
                var m = MessageLine.Match(line);
                if (!m.Success)
                    throw new InvalidDataException($"Line {lineNo}: invalid BO_ message definition.");
                if (!uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                    throw new InvalidDataException($"Line {lineNo}: BO_ message ID is not an unsigned 32-bit integer.");
                if (!int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int dlc))
                    throw new InvalidDataException($"Line {lineNo}: BO_ payload length is not a supported integer.");
                skipIndependentSignals = id == 0xC0000000u || m.Groups[2].Value == "VECTOR__INDEPENDENT_SIG_MSG";
                if (skipIndependentSignals)
                {
                    warnings.Add($"Line {lineNo}: skipped CANdb++ independent-signal placeholder (not a bus message).");
                    continue;
                }
                bool extended = (id & 0x80000000u) != 0;
                if (extended && (id & 0x60000000u) != 0)
                    throw new InvalidDataException($"Line {lineNo}: extended BO_ message ID 0x{id:X8} sets reserved bits 29 or 30.");
                if (!extended && id > 0x7FFu)
                    throw new InvalidDataException($"Line {lineNo}: standard BO_ message ID 0x{id:X} exceeds 11 bits.");
                if (dlc is < 0 or (> 8 and not (12 or 16 or 20 or 24 or 32 or 48 or 64)))
                    throw new InvalidDataException($"Line {lineNo}: {dlc} bytes is not a valid CAN/CAN FD payload length.");
                if (!messageIds.Add(id)) throw new InvalidDataException($"Line {lineNo}: duplicate message id {id}.");
                var name = m.Groups[2].Value;
                if (!messageNames.Add(name)) throw new InvalidDataException($"Line {lineNo}: duplicate message name {name}.");
                messages.Add((id, name, dlc, m.Groups[4].Value, new List<DbcSignal>()));
                continue;
            }
            if (line.Length > 11 && line.StartsWith("SG_MUL_VAL_", StringComparison.Ordinal) && char.IsWhiteSpace(line[11]))
                throw new InvalidDataException($"Line {lineNo}: extended multiplexing (SG_MUL_VAL_) is not supported. Use one M selector and simple mN branches.");
            if (line == "SG_" || (line.Length > 3 && line.StartsWith("SG_", StringComparison.Ordinal) && char.IsWhiteSpace(line[3])))
            {
                if (skipIndependentSignals) continue;
                if (messages.Count == 0) throw new InvalidDataException($"Line {lineNo}: signal before any message.");
                var s = SignalLine.Match(line);
                if (!s.Success) throw new InvalidDataException($"Line {lineNo}: cannot parse signal definition.");
                string marker = s.Groups[2].Value;
                ulong? multiplexValue = null;
                if (marker.Length > 0 && marker != "M")
                {
                    if (marker[0] != 'm' || !ulong.TryParse(marker.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                        throw new InvalidDataException($"Line {lineNo}: unsupported multiplex marker '{marker}'; expected M or mN (a nonnegative integer).");
                    multiplexValue = value;
                }
                var msg = messages[^1];
                var signal = new DbcSignal(s.Groups[1].Value,
                    int.Parse(s.Groups[3].Value, CultureInfo.InvariantCulture), int.Parse(s.Groups[4].Value, CultureInfo.InvariantCulture),
                    s.Groups[5].Value == "1" ? ByteOrder.Intel : ByteOrder.Motorola, s.Groups[6].Value == "-",
                    Num(s.Groups[7].Value, lineNo), Num(s.Groups[8].Value, lineNo), Num(s.Groups[9].Value, lineNo), Num(s.Groups[10].Value, lineNo),
                    s.Groups[11].Value,
                    s.Groups[12].Value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    { Message = msg.Name, IsMultiplexer = marker == "M", MultiplexValue = multiplexValue };
                if (signal.Length is < 1 or > 64) throw new InvalidDataException($"Line {lineNo}: signal length {signal.Length} out of range.");
                if (signal.Factor == 0) throw new InvalidDataException($"Line {lineNo}: factor must not be zero.");
                if (signal.Min > signal.Max) throw new InvalidDataException($"Line {lineNo}: signal minimum exceeds maximum.");
                CanCodec.ValidateLayout(signal, msg.Dlc);
                if (msg.Signals.Any(x => x.Name == signal.Name)) throw new InvalidDataException($"Line {lineNo}: duplicate signal {signal.Name}.");
                msg.Signals.Add(signal);
                continue;
            }
            if (line.StartsWith("SIG_VALTYPE_", StringComparison.Ordinal) && line != "SIG_VALTYPE_")
            {
                var type = ValueTypeLine.Match(line);
                if (!type.Success) throw new InvalidDataException($"Line {lineNo}: invalid SIG_VALTYPE_ declaration.");
                uint id = uint.Parse(type.Groups[1].Value, CultureInfo.InvariantCulture);
                var signal = type.Groups[2].Value;
                if (id == 0xC0000000u) continue;
                var kind = type.Groups[3].Value switch
                {
                    "0" => DbcValueType.Integer,
                    "1" => DbcValueType.Float32,
                    "2" => DbcValueType.Float64,
                    _ => throw new InvalidDataException($"Line {lineNo}: unsupported SIG_VALTYPE_ for {signal}.")
                };
                if (!valueTypes.TryAdd((id, signal), (kind, lineNo)))
                    throw new InvalidDataException($"Line {lineNo}: duplicate SIG_VALTYPE_ for message {id}, signal {signal}.");
                continue;
            }
            var attribute = MessageTimingLine.Match(line);
            if (attribute.Success)
            {
                if (!uint.TryParse(attribute.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                    throw new InvalidDataException($"Line {lineNo}: invalid timing attribute message ID.");
                timing[(id, attribute.Groups[1].Value)] = (attribute.Groups[3].Value, lineNo);
                continue;
            }
            var attributeDefault = DefaultTimingLine.Match(line);
            if (attributeDefault.Success)
            {
                defaults[attributeDefault.Groups[1].Value] = (attributeDefault.Groups[2].Value, lineNo);
                continue;
            }
            var sendTypeDeclaration = SendTypeEnumLine.Match(line);
            if (sendTypeDeclaration.Success)
                sendTypeEnum = Regex.Matches(sendTypeDeclaration.Groups[1].Value, "\"([^\"]*)\"")
                    .Select(x => x.Groups[1].Value).ToArray();
        }
        if (messages.Count == 0) throw new InvalidDataException("No BO_ message definitions found.");
        foreach (var message in messages)
        {
            for (int i = 0; i < message.Signals.Count; i++)
            {
                var signal = message.Signals[i];
                if (!valueTypes.Remove((message.Id, signal.Name), out var type)) continue;
                if (type.Type == DbcValueType.Float32 && signal.Length != 32 ||
                    type.Type == DbcValueType.Float64 && signal.Length != 64)
                    throw new InvalidDataException($"Line {type.Line}: {type.Type} does not match signal {message.Name}.{signal.Name} width {signal.Length}.");
                message.Signals[i] = signal with { ValueType = type.Type };
            }
            ValidateMultiplexing(message.Name, message.Signals);
        }
        foreach (var (key, type) in valueTypes)
            warnings.Add($"Line {type.Line}: SIG_VALTYPE_ for absent or skipped signal {key.Id}.{key.Signal} ignored.");
        (string Value, int Line)? Attribute(uint id, string key) =>
            timing.TryGetValue((id, key), out var value) ? value :
            defaults.TryGetValue(key, out value) ? value : null;
        int TimeMs(uint id, string key)
        {
            if (Attribute(id, key) is not { } a) return 0;
            if (int.TryParse(a.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms >= 0)
                return ms;
            throw new InvalidDataException($"Line {a.Line}: {key} must be a nonnegative integer in milliseconds.");
        }
        var result = messages.Select(x =>
        {
            string? sendType = null;
            if (Attribute(x.Id, "GenMsgSendType") is { } a)
            {
                sendType = a.Value.Trim('"');
                if (int.TryParse(sendType, NumberStyles.None, CultureInfo.InvariantCulture, out int index) &&
                    index >= 0 && index < sendTypeEnum.Length)
                    sendType = sendTypeEnum[index];
                if (!DbcMessage.IsCyclicSendType(sendType))
                    warnings.Add($"Line {a.Line}: '{x.Name}' uses GenMsgSendType '{sendType}'; only cyclic send types are simulated. No cyclic frames will be generated for this message.");
            }
            return new DbcMessage(x.Id, x.Name, x.Dlc, x.Sender, x.Signals)
            {
                CycleTimeMs = TimeMs(x.Id, "GenMsgCycleTime"),
                StartDelayMs = TimeMs(x.Id, "GenMsgStartDelayTime"),
                SendType = sendType,
            };
        }).ToList();
        return new DbcDatabase(nodes, result, warnings, text);
    }

    static void ValidateMultiplexing(string message, List<DbcSignal> signals)
    {
        var selectors = signals.Where(s => s.IsMultiplexer).ToArray();
        bool hasBranches = signals.Any(s => s.MultiplexValue.HasValue);
        if (selectors.Length == 0 && !hasBranches) return;
        if (selectors.Length != 1)
            throw new InvalidDataException($"Message '{message}': simple multiplexing requires exactly one M selector.");
        var selector = selectors[0];
        if (selector.Signed || selector.ValueType != DbcValueType.Integer)
            throw new InvalidDataException($"Message '{message}': the M selector must be an unsigned integer.");
        ulong max = selector.Length == 64 ? ulong.MaxValue : (1UL << selector.Length) - 1;
        var common = new HashSet<int>();
        var branches = new Dictionary<ulong, HashSet<int>>();
        // Mutually exclusive branches may reuse a field; co-active signals may not.
        foreach (var signal in signals.Where(s => !s.MultiplexValue.HasValue))
            foreach (int bit in CanCodec.BitPositions(signal))
                if (!common.Add(bit))
                    throw new InvalidDataException($"Message '{message}': common signal '{signal.Name}' overlaps another always-active signal.");
        foreach (var signal in signals.Where(s => s.MultiplexValue.HasValue))
        {
            ulong raw = signal.MultiplexValue!.Value;
            if (raw > max)
                throw new InvalidDataException($"Message '{message}': branch m{raw} does not fit the {selector.Length}-bit selector.");
            if (!branches.TryGetValue(raw, out var used)) branches[raw] = used = new HashSet<int>();
            foreach (int bit in CanCodec.BitPositions(signal))
                if (common.Contains(bit) || !used.Add(bit))
                    throw new InvalidDataException($"Message '{message}': branch signal '{signal.Name}' overlaps a signal active for m{raw}.");
        }
    }

    static double Num(string text, int line) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? v : throw new InvalidDataException($"Line {line}: invalid number '{text}'.");

    /// <summary>Communication matrix of the virtual ACC bench (radar ECU, ESP and the ACC ECU under test).</summary>
    public const string SampleDbc = """
        VERSION ""

        NS_ :
            BA_DEF_
            BA_

        BS_:

        BU_: RADAR ESP ACC

        BO_ 768 RDR_Object: 8 RADAR
         SG_ RDR_ObjDistance : 0|16@1+ (0.01,0) [0|655.35] "m" ACC
         SG_ RDR_ObjRelSpeed : 16|16@1- (0.01,0) [-327.68|327.67] "m/s" ACC
         SG_ RDR_ObjValid : 32|1@1+ (1,0) [0|1] "" ACC
         SG_ RDR_AliveCounter : 56|4@1+ (1,0) [0|15] "" ACC

        BO_ 512 ESP_VehicleSpeed: 8 ESP
         SG_ ESP_VehSpeed : 7|16@0+ (0.01,0) [0|655.35] "km/h" ACC

        BO_ 640 ACC_Status: 8 ACC
         SG_ ACC_Mode : 0|3@1+ (1,0) [0|7] "" ESP
         SG_ ACC_AccelRequest : 8|16@1- (0.001,0) [-32.768|32.767] "m/s2" ESP
         SG_ ACC_SetSpeed : 24|8@1+ (1,0) [0|250] "km/h" ESP
         SG_ ACC_AebActive : 32|1@1+ (1,0) [0|1] "" ESP

        BA_DEF_ BO_ "GenMsgCycleTime" INT 0 10000;
        BA_ "GenMsgCycleTime" BO_ 768 20;
        BA_ "GenMsgCycleTime" BO_ 512 20;
        BA_ "GenMsgCycleTime" BO_ 640 100;
        """;
}
