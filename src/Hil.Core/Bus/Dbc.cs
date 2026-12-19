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
    /// <summary>Explicit or default GenSigStartValue encoded as raw integer bits.</summary>
    public ulong? StartRawBits { get; init; }
    public double? StartPhysical
    {
        get
        {
            if (StartRawBits is not ulong bits) return null;
            Span<byte> payload = stackalloc byte[64];
            payload.Clear();
            CanCodec.InsertRaw(payload, this, bits);
            return CanCodec.Decode(payload, this);
        }
    }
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
    public bool HasCyclicSchedule => CycleTimeMs > 0 && (SendType is null || ClassifySendType(SendType).Cyclic);
    public bool HasChangeSchedule => SendType is not null && ClassifySendType(SendType).Change;
    public int MinimumSendIntervalMs { get; init; }
    public string ScheduleDescription
    {
        get
        {
            var note = SendType is null ? null : ClassifySendType(SendType).Note;
            string change = MinimumSendIntervalMs > 0 ? $"on change, minimum {MinimumSendIntervalMs} ms" : "on change";
            string text = HasCyclicSchedule && HasChangeSchedule ? $"{CycleTimeMs} ms + {change}, start +{StartDelayMs} ms"
                : HasCyclicSchedule ? $"{CycleTimeMs} ms, start +{StartDelayMs} ms"
                : HasChangeSchedule ? change : "manual only";
            return note is null || text == "manual only" ? text : $"{text} ({note})";
        }
    }

    /// <summary>
    /// Maps a GenMsgSendType name to the simulated schedule. Accepts the simple names (cyclic, periodic,
    /// onChange) and the Vector interaction-layer enum names (Spontaneous, CyclicAndSpontaneous,
    /// CyclicIfActive, ... including Vector's "Spontanous" spelling). Note describes an approximation.
    /// </summary>
    internal static (bool Cyclic, bool Change, string? Note) ClassifySendType(string type)
    {
        string n = new string(type.Where(char.IsLetter).ToArray()).ToLowerInvariant().Replace("spontanous", "spontaneous");
        const string ifActive = "if-active condition not simulated";
        const string repetition = "repetitions not simulated";
        return n switch
        {
            "cyclic" or "periodic" => (true, false, null),
            "onchange" or "spontaneous" or "spontaneouswithdelay" => (false, true, null),
            "spontaneouswithrepetition" or "onchangewithrepetition" => (false, true, repetition),
            "cyclicandspontaneous" or "cyclicandspontaneouswithdelay" or "cyclicandonchange" or "cycliconchange" => (true, true, null),
            "cyclicifactive" or "ifactive" => (true, false, ifActive),
            "cyclicifactiveandspontaneous" or "cyclicifactiveandspontaneouswithdelay" => (true, true, ifActive),
            _ => (false, false, null)
        };
    }
    internal static bool IsChangeSendType(string type) => ClassifySendType(type).Change;
    internal static bool IsCyclicSendType(string type) => ClassifySendType(type).Cyclic;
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
/// unsupported multiplexed messages are quarantined. Value tables are not interpreted.
/// </summary>
public sealed class DbcDatabase
{
    public IReadOnlyList<string> Nodes { get; }
    public IReadOnlyList<DbcMessage> Messages { get; }
    public IReadOnlyList<string> Warnings { get; }
    public string SourceText { get; }

    readonly HashSet<string> skippedKeys = new(StringComparer.Ordinal);
    readonly HashSet<string> skippedNames = new(StringComparer.Ordinal);

    public bool IsQuarantinedSignal(string key) => key.Contains('/') ? skippedKeys.Contains(key) : skippedNames.Contains(key);

    readonly Dictionary<string, DbcSignal> signalsByKey = new(StringComparer.Ordinal);
    readonly Dictionary<string, DbcSignal?> signalsByBareName = new(StringComparer.Ordinal);

    DbcDatabase(IReadOnlyList<string> nodes, IReadOnlyList<DbcMessage> messages, List<string> warnings, string text, IEnumerable<DbcSignal> skipped)
    {
        Nodes = nodes;
        Messages = messages;
        Warnings = warnings;
        SourceText = text;
        foreach (var signal in skipped)
        {
            skippedKeys.Add(signal.Key);
            skippedNames.Add(signal.Name);
        }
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
        ? signalsByKey.GetValueOrDefault(name) : IsQuarantinedSignal(name) ? null : signalsByBareName.GetValueOrDefault(name);

    static readonly Regex MessageLine = new(@"^BO_\s+(\d+)\s+(\w+)\s*:\s*(\d+)\s+(\w+)$", RegexOptions.Compiled);
    static readonly Regex SignalLine = new(
        @"^SG_\s+(\w+)\s*(\w*)\s*:\s*(\d+)\|(\d+)@([01])([+-])\s*\(\s*([^,\s]+)\s*,\s*([^)\s]+)\s*\)\s*\[\s*([^|\s]+)\s*\|\s*([^\]\s]+)\s*\]\s*""([^""]*)""\s*(.*)$",
        RegexOptions.Compiled);
    static readonly Regex MessageTimingLine = new(
        """^BA_\s+"(GenMsgCycleTime|GenMsgStartDelayTime|GenMsgDelayTime|GenMsgSendType)"\s+BO_\s+(\d+)\s+("[^"]*"|[^\s;]+)\s*;\s*$""",
        RegexOptions.Compiled);
    static readonly Regex DefaultTimingLine = new(
        """^BA_DEF_DEF_\s+"(GenMsgCycleTime|GenMsgStartDelayTime|GenMsgDelayTime|GenMsgSendType)"\s+("[^"]*"|[^\s;]+)\s*;\s*$""",
        RegexOptions.Compiled);
    static readonly Regex SignalStartLine = new(
        """^BA_\s+"GenSigStartValue"\s+SG_\s+(\d+)\s+(\w+)\s+([^\s;]+)\s*;\s*$""", RegexOptions.Compiled);
    static readonly Regex DefaultSignalStartLine = new(
        """^BA_DEF_DEF_\s+"GenSigStartValue"\s+([^\s;]+)\s*;\s*$""", RegexOptions.Compiled);
    static readonly Regex SendTypeEnumLine = new(
        """^BA_DEF_\s+BO_\s+"GenMsgSendType"\s+ENUM\s+(.+);\s*$""", RegexOptions.Compiled);

    static readonly Regex ExtendedMuxLine = new(@"^SG_MUL_VAL_\s+(\d+)\s+(\w+)\s+(\w+)\s+[-+]?\d+\s*-\s*[-+]?\d+(?:\s*,\s*[-+]?\d+\s*-\s*[-+]?\d+)*\s*;\s*$", RegexOptions.Compiled);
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
        var starts = new Dictionary<(uint Id, string Signal), (string Value, int Line)>();
        (string Value, int Line)? defaultStart = null;
        var valueTypes = new Dictionary<(uint Id, string Signal), (DbcValueType Type, int Line)>();
        var nested = new HashSet<uint>();
        var extendedMux = new List<(uint Id, string Signal, string Selector, int Line)>();
        var skipped = new List<DbcSignal>();
        var quarantined = new HashSet<uint>();
        bool skipIndependentSignals = false;
        int lineNo = 0;
        bool inComment = false;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            // CM_ "..." may span several lines (CANdb++ keeps the line breaks). Its continuation
            // lines are free text: one that starts with BO_, SG_ or BA_ is not a definition.
            if (inComment)
            {
                if (HasOpenQuote(line)) inComment = false;
                continue;
            }
            if (line.StartsWith("CM_", StringComparison.Ordinal) && (line.Length == 3 || char.IsWhiteSpace(line[3])))
            {
                inComment = HasOpenQuote(line);
                continue;
            }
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
            {
                var mux = ExtendedMuxLine.Match(line);
                if (!mux.Success || !uint.TryParse(mux.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                    throw new InvalidDataException($"Line {lineNo}: invalid SG_MUL_VAL_ declaration.");
                extendedMux.Add((id, mux.Groups[2].Value, mux.Groups[3].Value, lineNo));
                continue;
            }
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
                    bool isNested = marker.StartsWith('m') && marker.EndsWith('M');
                    if (marker[0] != 'm' || !ulong.TryParse(marker.AsSpan(1, marker.Length - (isNested ? 2 : 1)), NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                        throw new InvalidDataException($"Line {lineNo}: unsupported multiplex marker '{marker}'; expected M or mN (a nonnegative integer).");
                    multiplexValue = value;
                    if (isNested) nested.Add(messages[^1].Id);
                }
                var msg = messages[^1];
                // \d+ also matches numbers beyond Int32; report them with the line, like every other DBC error.
                if (!int.TryParse(s.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int startBit) ||
                    !int.TryParse(s.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int bitLength))
                    throw new InvalidDataException($"Line {lineNo}: signal start bit or length is not a supported integer.");
                var signal = new DbcSignal(s.Groups[1].Value,
                    startBit, bitLength,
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
                if (!uint.TryParse(type.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                    throw new InvalidDataException($"Line {lineNo}: invalid SIG_VALTYPE_ message ID.");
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
            var signalStart = SignalStartLine.Match(line);
            if (signalStart.Success)
            {
                if (!uint.TryParse(signalStart.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                    throw new InvalidDataException($"Line {lineNo}: invalid GenSigStartValue message ID.");
                starts[(id, signalStart.Groups[2].Value)] = (signalStart.Groups[3].Value, lineNo);
                continue;
            }
            var defaultSignalStart = DefaultSignalStartLine.Match(line);
            if (defaultSignalStart.Success)
            {
                defaultStart = (defaultSignalStart.Groups[1].Value, lineNo);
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
        var signalsById = messages.ToDictionary(m => m.Id, m => m.Signals.ToDictionary(s => s.Name));
        var gatesById = new Dictionary<uint, HashSet<string>>();
        foreach (var gate in extendedMux)
        {
            if (gate.Id == 0xC0000000u) continue;
            if (!signalsById.TryGetValue(gate.Id, out var names) || !names.ContainsKey(gate.Signal) ||
                !names.ContainsKey(gate.Selector) || gate.Signal == gate.Selector)
                throw new InvalidDataException($"Line {gate.Line}: SG_MUL_VAL_ references an absent signal or message, or gates itself.");
            if (!gatesById.TryGetValue(gate.Id, out var gates)) gatesById[gate.Id] = gates = new(StringComparer.Ordinal);
            gates.Add(gate.Signal);
        }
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
            for (int i = 0; i < message.Signals.Count; i++)
            {
                var signal = message.Signals[i];
                bool explicitStart = starts.Remove((message.Id, signal.Name), out var declared);
                var start = explicitStart ? declared : defaultStart;
                if (start is not { } a) continue;
                if (signal.ValueType != DbcValueType.Integer)
                {
                    if (explicitStart) warnings.Add($"Line {a.Line}: floating-point GenSigStartValue for {signal.Key} is not supported.");
                    continue;
                }
                // Decimal retains all 64-bit integer values without double rounding.
                if (!decimal.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal raw) ||
                    raw != decimal.Truncate(raw))
                    throw new InvalidDataException($"Line {a.Line}: GenSigStartValue for {signal.Key} must be an integer raw value.");
                decimal modulus = (decimal)(1UL << (signal.Length - 1)) * 2;
                decimal min = signal.Signed ? -modulus / 2 : 0;
                decimal max = signal.Signed ? modulus / 2 - 1 : modulus - 1;
                if (raw < min || raw > max)
                    throw new InvalidDataException($"Line {a.Line}: GenSigStartValue for {signal.Key} is outside its raw bit range.");
                message.Signals[i] = signal with { StartRawBits = (ulong)(raw < 0 ? raw + modulus : raw) };
            }
            gatesById.TryGetValue(message.Id, out var extendedGates);
            bool complex = nested.Contains(message.Id) || extendedGates is not null;
            if (complex)
                ValidateCommonLayouts(message.Name, message.Signals.Where(s => !s.MultiplexValue.HasValue &&
                    extendedGates?.Contains(s.Name) != true));
            else
                ValidateMultiplexing(message.Name, message.Signals);
            // A plain message with overlapping signals stays importable (legacy matrices contain
            // them), but the restbus packs the signals in order, so shared bits need a diagnostic.
            if (!complex && !message.Signals.Any(s => s.IsMultiplexer || s.MultiplexValue.HasValue))
            {
                var owner = new Dictionary<int, string>();
                var reported = new HashSet<(string, string)>();
                foreach (var signal in message.Signals)
                    foreach (int bit in CanCodec.BitPositions(signal))
                        if (!owner.TryAdd(bit, signal.Name) && reported.Add((owner[bit], signal.Name)))
                            warnings.Add($"Message '{message.Name}': signals '{owner[bit]}' and '{signal.Name}' overlap; the later signal overwrites the shared bits on transmission.");
            }
            bool signed = message.Signals.Any(s => s.IsMultiplexer && s.Signed);
            if (complex || signed)
            {
                quarantined.Add(message.Id);
                skipped.AddRange(message.Signals);
                var reason = complex ? "nested or extended multiplexing" : "signed multiplex selector";
                warnings.Add($"Message '{message.Name}' skipped ({reason}); no transmission or reception. Skipped signals: {string.Join(", ", message.Signals.Select(s => s.Name))}.");
            }
        }
        foreach (var (key, start) in starts)
            if (key.Id != 0xC0000000u) warnings.Add($"Line {start.Line}: GenSigStartValue for absent signal {key.Id}.{key.Signal} ignored.");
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
            // Attributes declared FLOAT are written as 10.0, 2.5 or 1E+01 by some editors.
            if (double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) &&
                double.IsFinite(real) && real >= 0 && real <= int.MaxValue)
            {
                int rounded = (int)Math.Round(real, MidpointRounding.AwayFromZero);
                if (rounded != real)
                    warnings.Add($"Line {a.Line}: {key} {a.Value} ms rounded to {rounded} ms (1 ms resolution).");
                return rounded;
            }
            throw new InvalidDataException($"Line {a.Line}: {key} must be a nonnegative number in milliseconds.");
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
                var kind = DbcMessage.ClassifySendType(sendType);
                if (!kind.Cyclic && !kind.Change)
                    warnings.Add($"Line {a.Line}: '{x.Name}' uses GenMsgSendType '{sendType}'; unsupported automatic schedule; manual transmission only.");
                else if (kind.Note is { } note)
                    warnings.Add($"Line {a.Line}: '{x.Name}' uses GenMsgSendType '{sendType}'; {note}.");
            }
            return new DbcMessage(x.Id, x.Name, x.Dlc, x.Sender, x.Signals)
            {
                CycleTimeMs = TimeMs(x.Id, "GenMsgCycleTime"),
                StartDelayMs = TimeMs(x.Id, "GenMsgStartDelayTime"),
                MinimumSendIntervalMs = TimeMs(x.Id, "GenMsgDelayTime"),
                SendType = sendType,
            };
        }).Where(m => !quarantined.Contains(m.Id)).ToList();
        return new DbcDatabase(nodes, result, warnings, text, skipped);
    }

    static void ValidateMultiplexing(string message, List<DbcSignal> signals)
    {
        var selectors = signals.Where(s => s.IsMultiplexer).ToArray();
        bool hasBranches = signals.Any(s => s.MultiplexValue.HasValue);
        if (selectors.Length == 0 && !hasBranches) return;
        if (selectors.Length != 1)
            throw new InvalidDataException($"Message '{message}': simple multiplexing requires exactly one M selector.");
        var selector = selectors[0];
        if (selector.ValueType != DbcValueType.Integer)
            throw new InvalidDataException($"Message '{message}': the M selector must be an unsigned integer.");
        ulong max = selector.Length == 64 ? ulong.MaxValue : (1UL << selector.Length) - 1;
        var common = ValidateCommonLayouts(message, signals.Where(s => !s.MultiplexValue.HasValue));
        var branches = new Dictionary<ulong, HashSet<int>>();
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

    static HashSet<int> ValidateCommonLayouts(string message, IEnumerable<DbcSignal> signals)
    {
        var common = new HashSet<int>();
        foreach (var signal in signals)
            foreach (int bit in CanCodec.BitPositions(signal))
                if (!common.Add(bit))
                    throw new InvalidDataException($"Message '{message}': common signal '{signal.Name}' overlaps another always-active signal.");
        return common;
    }

    /// <summary>True when the line leaves a quoted string open (odd number of unescaped quotes).</summary>
    static bool HasOpenQuote(string line)
    {
        bool open = false;
        for (int i = 0; i < line.Length; i++)
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\')) open = !open;
        return open;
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
