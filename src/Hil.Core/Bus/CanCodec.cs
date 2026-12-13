namespace Hil.Core.Bus;

/// <summary>
/// Packs and unpacks DBC signals. Bit numbering follows the DBC convention:
/// Intel (@1) start bit = least significant bit; Motorola (@0) start bit = most significant bit
/// in the "sawtooth" numbering (bit 7 of byte 0 is bit 7, bit 0 of byte 1 is bit 8 ...).
/// </summary>
public static class CanCodec
{
    /// <summary>Bit positions (byte*8 + bit) occupied by the signal, from least to most significant.</summary>
    public static int[] BitPositions(DbcSignal s)
    {
        var bits = new int[s.Length];
        if (s.Order == ByteOrder.Intel)
        {
            for (int i = 0; i < s.Length; i++) bits[i] = s.StartBit + i;
            return bits;
        }
        int pos = s.StartBit;
        for (int i = s.Length - 1; i >= 0; i--)      // walk from MSB to LSB
        {
            bits[i] = pos;
            pos = pos % 8 == 0 ? pos + 15 : pos - 1;
        }
        return bits;
    }

    public static void ValidateLayout(DbcSignal s, int dlc)
    {
        foreach (int bit in BitPositions(s))
            if (bit < 0 || bit >= dlc * 8)
                throw new InvalidDataException($"Signal {s.Name} does not fit in a {dlc}-byte message.");
    }

    public static ulong ExtractRaw(ReadOnlySpan<byte> data, DbcSignal s)
    {
        var bits = BitPositions(s);
        ulong raw = 0;
        for (int i = 0; i < bits.Length; i++)
            if (((data[bits[i] / 8] >> (bits[i] % 8)) & 1) != 0) raw |= 1UL << i;
        return raw;
    }

    public static void InsertRaw(Span<byte> data, DbcSignal s, ulong raw)
    {
        var bits = BitPositions(s);
        for (int i = 0; i < bits.Length; i++)
        {
            int b = bits[i];
            if (((raw >> i) & 1) != 0) data[b / 8] |= (byte)(1 << (b % 8));
            else data[b / 8] &= (byte)~(1 << (b % 8));
        }
    }

    public static double Decode(ReadOnlySpan<byte> data, DbcSignal s)
    {
        ulong raw = ExtractRaw(data, s);
        double value;
        if (s.Signed && s.Length < 64 && (raw & (1UL << (s.Length - 1))) != 0)
            value = unchecked((long)(raw | (~0UL << s.Length)));       // sign-extend two's complement
        else value = s.Signed ? unchecked((double)(long)raw) : (double)raw;
        return value * s.Factor + s.Offset;
    }

    /// <summary>Encodes a physical value. Values are rounded to the nearest raw step and saturated to the raw range.</summary>
    public static void Encode(Span<byte> data, DbcSignal s, double physical)
    {
        if (!double.IsFinite(physical)) physical = 0;
        double rawValue = Math.Round((physical - s.Offset) / s.Factor, MidpointRounding.AwayFromZero);
        double min = s.Signed ? -Math.Pow(2, s.Length - 1) : 0;
        double max = s.Signed ? Math.Pow(2, s.Length - 1) - 1 : Math.Pow(2, s.Length) - 1;
        rawValue = Math.Clamp(rawValue, min, max);
        ulong raw = s.Signed ? unchecked((ulong)(long)rawValue) : (ulong)rawValue;
        if (s.Length < 64) raw &= (1UL << s.Length) - 1;
        InsertRaw(data, s, raw);
    }
}
