namespace Hil.Core.Bus;

public static class DbcCompatibility
{
    /// <summary>Reuse a mapping only when frame identity and signal interpretation did not change.</summary>
    public static bool CanCarryMapping(DbcDatabase previous, DbcSignal source, DbcDatabase replacement)
    {
        var target = replacement.FindSignal(source.Key);
        var oldFrame = previous.FindMessage(source.Message);
        var newFrame = target is null ? null : replacement.FindMessage(target.Message);
        return target is not null && oldFrame is not null && newFrame is not null
            && oldFrame.Id == newFrame.Id && oldFrame.Dlc == newFrame.Dlc && oldFrame.CycleTimeMs == newFrame.CycleTimeMs
            && oldFrame.StartDelayMs == newFrame.StartDelayMs && oldFrame.HasCyclicSchedule == newFrame.HasCyclicSchedule
            && oldFrame.HasChangeSchedule == newFrame.HasChangeSchedule
            && SameEncoding(source, target)
            && (!source.MultiplexValue.HasValue ||
                oldFrame.Multiplexer is { } oldSelector && newFrame.Multiplexer is { } newSelector &&
                oldSelector.Key == newSelector.Key && SameEncoding(oldSelector, newSelector));
    }

    static bool SameEncoding(DbcSignal source, DbcSignal target) =>
        source.StartBit == target.StartBit && source.Length == target.Length && source.Order == target.Order
        && source.Signed == target.Signed && source.ValueType == target.ValueType && source.Factor == target.Factor
        && source.Offset == target.Offset && source.Min == target.Min && source.Max == target.Max && source.Unit == target.Unit
        && source.IsMultiplexer == target.IsMultiplexer && source.MultiplexValue == target.MultiplexValue;
}
