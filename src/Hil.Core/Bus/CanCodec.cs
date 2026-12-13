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
        if (s.ValueType == DbcValueType.Float32)
            value = BitConverter.Int32BitsToSingle(unchecked((int)raw));
        else if (s.ValueType == DbcValueType.Float64)
            value = BitConverter.Int64BitsToDouble(unchecked((long)raw));
        else if (s.Signed && s.Length < 64 && (raw & (1UL << (s.Length - 1))) != 0)
            value = unchecked((long)(raw | (~0UL << s.Length)));       // sign-extend two's complement
        else value = s.Signed ? unchecked((double)(long)raw) : (double)raw;
        return value * s.Factor + s.Offset;
    }

    /// <summary>Encodes a physical value after clamping it to the declared range when bounds are supplied.
    /// Integer signals quantize to raw steps; IEEE signals preserve the declared floating-point format.</summary>
    public static void Encode(Span<byte> data, DbcSignal s, double physical)
    {
        if (!double.IsFinite(physical)) physical = 0;
        // CANdb++ exports often use [0|0] when no physical limits are specified.
        bool hasBounds = s.Min != 0 || s.Max != 0;
        if (hasBounds) physical = Math.Clamp(physical, s.Min, s.Max);
        double scaled = (physical - s.Offset) / s.Factor;
        if (s.ValueType == DbcValueType.Float32)
        {
            var rawFloat = (float)Math.Clamp(scaled, -float.MaxValue, float.MaxValue);
            InsertRaw(data, s, unchecked((uint)BitConverter.SingleToInt32Bits(rawFloat)));
            return;
        }
        if (s.ValueType == DbcValueType.Float64)
        {
            var rawDouble = Math.Clamp(scaled, -double.MaxValue, double.MaxValue);
            InsertRaw(data, s, unchecked((ulong)BitConverter.DoubleToInt64Bits(rawDouble)));
            return;
        }
        double rawValue = Math.Round(scaled, MidpointRounding.AwayFromZero);
        if (hasBounds)
        {
            double a = (s.Min - s.Offset) / s.Factor;
            double b = (s.Max - s.Offset) / s.Factor;
            // If the declared interval contains raw steps, do not round beyond it.
            // One ULP allows for binary rounding of exact decimal DBC scaling.
            var lower = Math.Ceiling(Math.BitDecrement(Math.Min(a, b)));
            var upper = Math.Floor(Math.BitIncrement(Math.Max(a, b)));
            if (lower <= upper) rawValue = Math.Clamp(rawValue, lower, upper);
        }
        int magnitudeBits = s.Signed ? s.Length - 1 : s.Length;
        double exclusiveUpper = Math.ScaleB(1.0, magnitudeBits);
        ulong mask = s.Length == 64 ? ulong.MaxValue : (1UL << s.Length) - 1;
        // Compare to the exclusive power-of-two boundary before narrowing, since
        // 2^63 - 1 and 2^64 - 1 cannot be represented exactly as doubles.
        ulong raw = rawValue >= exclusiveUpper ? (s.Signed ? mask >> 1 : mask)
            : s.Signed ? unchecked((ulong)(long)Math.Max(rawValue, -exclusiveUpper)) & mask
            : (ulong)Math.Max(rawValue, 0) & mask;
        InsertRaw(data, s, raw);
    }
}
