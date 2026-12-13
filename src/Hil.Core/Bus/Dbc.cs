using System.Globalization;
using System.Text.RegularExpressions;

namespace Hil.Core.Bus;

public enum ByteOrder { Intel, Motorola }

/// <summary>A signal of a CAN message as described in a DBC communication matrix.</summary>
public sealed record DbcSignal(string Name, int StartBit, int Length, ByteOrder Order, bool Signed,
    double Factor, double Offset, double Min, double Max, string Unit, IReadOnlyList<string> Receivers)
{
    public string Message { get; init; } = "";
}

public sealed record DbcMessage(uint Id, string Name, int Dlc, string Sender, IReadOnlyList<DbcSignal> Signals)
{
    /// <summary>Cycle time from the GenMsgCycleTime attribute (ms); 0 = not cyclic.</summary>
    public int CycleTimeMs { get; init; }
    public bool Extended => (Id & 0x80000000u) != 0;
    public uint CanId => Id & 0x1FFFFFFFu;
}

/// <summary>
/// Parsed DBC file. Supports the subset needed for restbus simulation: BU_, BO_, SG_ (Intel/Motorola,
/// signed/unsigned, factor/offset, range, unit, receivers) and the GenMsgCycleTime attribute.
/// Multiplexed signals, value tables and floating-point signals are not supported and are reported as errors.
/// </summary>
public sealed class DbcDatabase
{
    public IReadOnlyList<string> Nodes { get; }
    public IReadOnlyList<DbcMessage> Messages { get; }
    public IReadOnlyList<string> Warnings { get; }
    public string SourceText { get; }

    DbcDatabase(IReadOnlyList<string> nodes, IReadOnlyList<DbcMessage> messages, IReadOnlyList<string> warnings, string text)
    { Nodes = nodes; Messages = messages; Warnings = warnings; SourceText = text; }

    public IEnumerable<DbcSignal> AllSignals => Messages.SelectMany(m => m.Signals);
    public DbcMessage? FindMessage(string name) => Messages.FirstOrDefault(m => m.Name == name);
    public DbcSignal? FindSignal(string name) => AllSignals.FirstOrDefault(s => s.Name == name);

    static readonly Regex MessageLine = new(@"^BO_\s+(\d+)\s+(\w+)\s*:\s*(\d+)\s+(\w+)", RegexOptions.Compiled);
    static readonly Regex SignalLine = new(
        @"^SG_\s+(\w+)\s*(\w*)\s*:\s*(\d+)\|(\d+)@([01])([+-])\s*\(\s*([^,\s]+)\s*,\s*([^)\s]+)\s*\)\s*\[\s*([^|\s]+)\s*\|\s*([^\]\s]+)\s*\]\s*""([^""]*)""\s*(.*)$",
        RegexOptions.Compiled);
    static readonly Regex CycleLine = new(@"^BA_\s+""GenMsgCycleTime""\s+BO_\s+(\d+)\s+(\d+)\s*;", RegexOptions.Compiled);

    public static DbcDatabase Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 5_000_000) throw new InvalidDataException("DBC file too large (max 5 MB).");
        var nodes = new List<string>();
        var warnings = new List<string>();
        var messages = new List<(uint Id, string Name, int Dlc, string Sender, List<DbcSignal> Signals)>();
        var cycles = new Dictionary<uint, int>();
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
            var m = MessageLine.Match(line);
            if (m.Success)
            {
                uint id = uint.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int dlc = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (dlc is < 0 or > 64) throw new InvalidDataException($"Line {lineNo}: DLC {dlc} out of range.");
                if (messages.Any(x => x.Id == id)) throw new InvalidDataException($"Line {lineNo}: duplicate message id {id}.");
                messages.Add((id, m.Groups[2].Value, dlc, m.Groups[4].Value, new List<DbcSignal>()));
                continue;
            }
            if (line.StartsWith("SG_ ", StringComparison.Ordinal))
            {
                if (messages.Count == 0) throw new InvalidDataException($"Line {lineNo}: signal before any message.");
                var s = SignalLine.Match(line);
                if (!s.Success) throw new InvalidDataException($"Line {lineNo}: cannot parse signal definition.");
                if (s.Groups[2].Value.Length > 0) { warnings.Add($"Line {lineNo}: multiplexed signal {s.Groups[1].Value} skipped (not supported)."); continue; }
                var msg = messages[^1];
                var signal = new DbcSignal(s.Groups[1].Value,
                    int.Parse(s.Groups[3].Value, CultureInfo.InvariantCulture), int.Parse(s.Groups[4].Value, CultureInfo.InvariantCulture),
                    s.Groups[5].Value == "1" ? ByteOrder.Intel : ByteOrder.Motorola, s.Groups[6].Value == "-",
                    Num(s.Groups[7].Value, lineNo), Num(s.Groups[8].Value, lineNo), Num(s.Groups[9].Value, lineNo), Num(s.Groups[10].Value, lineNo),
                    s.Groups[11].Value,
                    s.Groups[12].Value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)) { Message = msg.Name };
                if (signal.Length is < 1 or > 64) throw new InvalidDataException($"Line {lineNo}: signal length {signal.Length} out of range.");
                if (signal.Factor == 0) throw new InvalidDataException($"Line {lineNo}: factor must not be zero.");
                CanCodec.ValidateLayout(signal, msg.Dlc);
                if (msg.Signals.Any(x => x.Name == signal.Name)) throw new InvalidDataException($"Line {lineNo}: duplicate signal {signal.Name}.");
                msg.Signals.Add(signal);
                continue;
            }
            var c = CycleLine.Match(line);
            if (c.Success) cycles[uint.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture)] = int.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        if (messages.Count == 0) throw new InvalidDataException("No BO_ message definitions found.");
        var result = messages.Select(x => new DbcMessage(x.Id, x.Name, x.Dlc, x.Sender, x.Signals)
            { CycleTimeMs = cycles.TryGetValue(x.Id, out var ms) ? ms : 0 }).ToList();
        return new DbcDatabase(nodes, result, warnings, text);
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
