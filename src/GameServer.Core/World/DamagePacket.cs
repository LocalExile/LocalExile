namespace GameServer.Core.World;

/// <summary>The source and intermediate damage types visited by a forward conversion or gain path.</summary>
[Flags]
public enum DamageTypeHistory
{
    None = 0,
    Physical = 1,
    Lightning = 2,
    Cold = 4,
    Fire = 8,
    Chaos = 16,
    Elemental = Lightning | Cold | Fire,
}

/// <summary>
/// Path of Exile's damage-type order. Damage may only be converted to a type later in this sequence:
/// physical → lightning → cold → fire → chaos. <see cref="DamageType"/> is numbered in this order; use
/// <see cref="DamageTypes.ConversionOrder"/> whenever the order matters.
/// </summary>
public static class DamageTypes
{
    public static readonly DamageType[] ConversionOrder =
        [DamageType.Physical, DamageType.Lightning, DamageType.Cold, DamageType.Fire, DamageType.Chaos];

    public static bool IsElemental(DamageType type) =>
        type is DamageType.Fire or DamageType.Cold or DamageType.Lightning;

    /// <summary>The position of a type in the conversion sequence (physical 0 … chaos 4).</summary>
    public static int OrderOf(DamageType type) => type switch
    {
        DamageType.Physical => 0,
        DamageType.Lightning => 1,
        DamageType.Cold => 2,
        DamageType.Fire => 3,
        DamageType.Chaos => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static bool CanConvert(DamageType from, DamageType to) =>
        from != to && OrderOf(from) < OrderOf(to);

    public static DamageTypeHistory HistoryOf(DamageType type) => (DamageTypeHistory)(1 << OrderOf(type));

    public static string Name(DamageType type) => type.ToString();
}

/// <summary>A minimum/maximum damage range for one damage type. Fractions are kept until the final roll; converting
/// a fractional range and only then rounding matches the game's conversion path.</summary>
public readonly record struct DamageRange(double Min, double Max)
{
    public static DamageRange Zero => default;

    public bool IsZero => Min <= 0 && Max <= 0;
    public double Average => (Min + Max) / 2;
    public DamageRange Normalized => new(Math.Min(Min, Max), Math.Max(Min, Max));
    public DamageRange NonNegative => new(Math.Max(0, Min), Math.Max(0, Max));

    public DamageRange Add(DamageRange other) => new(Min + other.Min, Max + other.Max);

    public DamageRange Scale(double factor)
    {
        if (factor <= 0) return Zero;
        return new(Min * factor, Max * factor);
    }

    public DamageRange Round() => new(Math.Round(Min), Math.Round(Max));

    /// <summary>Roll one whole-number hit from this range. Each damage type rolls separately, as in the game.</summary>
    public int Roll(Random random, int extraRolls = 0) => Roll(random, extraRolls, unexciting: false);

    public int Roll(Random random, int extraRolls, bool unexciting)
    {
        if (!(Max > 0)) return 0;
        // A range past int.MaxValue (a hit of billions) is capped one below it: the exclusive bound max + 1 would wrap
        // to int.MinValue and make the roll throw, failing the frame that rolled it.
        const double Highest = int.MaxValue - 1;
        int min = Min > 0 ? (int)Math.Min(Highest, Math.Floor(Min + 1e-9)) : 0;
        int max = (int)Math.Min(Highest, Math.Floor(Max + 1e-9));
        if (max < min) max = min;
        return RandomRolls.Next(random, min, max + 1, extraRolls, unexciting);
    }

    public override string ToString() =>
        Min == Max ? $"{Min:0.##}" : $"{Min:0.##}-{Max:0.##}";
}

/// <summary>
/// One raw converted range, before damage modifiers. History includes the original, intermediate and final types;
/// the final type alone determines mitigation. Equal final types with different histories remain separate.
/// </summary>
public readonly record struct DamageConversionPath(DamageType Type, DamageTypeHistory History, DamageRange Range);

/// <summary>Stack-allocated 5-element rolled damage values for zero-allocation mitigation and ailment calculations.</summary>
public readonly struct DamageValues(double physical, double lightning, double cold, double fire, double chaos)
{
    public readonly double Physical = physical;
    public readonly double Lightning = lightning;
    public readonly double Cold = cold;
    public readonly double Fire = fire;
    public readonly double Chaos = chaos;

    public double this[DamageType type] => type switch
    {
        DamageType.Physical => Physical,
        DamageType.Lightning => Lightning,
        DamageType.Cold => Cold,
        DamageType.Fire => Fire,
        _ => Chaos,
    };

    public double Total => Physical + Lightning + Cold + Fire + Chaos;
    public bool IsZero => Physical <= 0 && Lightning <= 0 && Cold <= 0 && Fire <= 0 && Chaos <= 0;

    public DamageValues Scale(double factor) => factor <= 0 ? default
        : new(Physical * factor, Lightning * factor, Cold * factor, Fire * factor, Chaos * factor);

    public DamageValues Add(in DamageValues other) =>
        new(Physical + other.Physical, Lightning + other.Lightning, Cold + other.Cold, Fire + other.Fire, Chaos + other.Chaos);

    public DamagePacket ToPacket() => IsZero ? DamagePacket.Empty
        : DamagePacket.FromValues(this);

    public static DamageValues FromPacket(DamagePacket packet) => new(
        packet[DamageType.Physical].Max, packet[DamageType.Lightning].Max,
        packet[DamageType.Cold].Max, packet[DamageType.Fire].Max, packet[DamageType.Chaos].Max);
}

/// <summary>
/// A hit's damage, split by type. This is the unit the conversion pipeline, added damage, increased/more modifiers,
/// critical strikes and mitigation operate on. A packet is immutable; methods return a new packet.
/// </summary>
public sealed class DamagePacket
{
    internal static DamagePacket FromValues(in DamageValues v) => new(
        new Ranges5
        {
            R0 = new(v.Physical, v.Physical),
            R1 = new(v.Lightning, v.Lightning),
            R2 = new(v.Cold, v.Cold),
            R3 = new(v.Fire, v.Fire),
            R4 = new(v.Chaos, v.Chaos),
        }, null, default);
    private readonly DamageRange _r0, _r1, _r2, _r3, _r4;
    // Five physical-origin shares, followed when present by the pending chaos gain and its physical-origin share.
    private readonly DamageRange[]? _physicalOrigin;
    private readonly ChaosElementalShare _elementalChaos;
    private readonly ChaosElementalShare _pendingElementalChaos;

    readonly record struct ChaosElementalShare(DamageRange Total, DamageRange FromPhysical)
    {
        public ChaosElementalShare Add(ChaosElementalShare other) =>
            new(Total.Add(other.Total), FromPhysical.Add(other.FromPhysical));

        public ChaosElementalShare Scale(double factor) => new(Total.Scale(factor), FromPhysical.Scale(factor));

        public ChaosElementalShare Rescale(DamageRange before, DamageRange after) =>
            new(RescaleShare(Total, before, after), RescaleShare(FromPhysical, before, after));
    }

    static DamageRange RescaleShare(DamageRange part, DamageRange before, DamageRange after) => new(
        before.Min > 0 ? part.Min / before.Min * after.Min : 0,
        before.Max > 0 ? part.Max / before.Max * after.Max : 0);

    const int PendingChaosSlot = 5;
    const int PendingPhysicalSlot = 6;

    // Five ranges kept inline: every hit path scales/selects/adds packets and a heap range array per operation
    // dominated the sweep's allocations.
    struct Ranges5
    {
        public DamageRange R0, R1, R2, R3, R4;

        public DamageRange this[int index]
        {
            get => index switch
            {
                0 => R0,
                1 => R1,
                2 => R2,
                3 => R3,
                _ => R4,
            };
            set
            {
                switch (index)
                {
                    case 0: R0 = value; break;
                    case 1: R1 = value; break;
                    case 2: R2 = value; break;
                    case 3: R3 = value; break;
                    default: R4 = value; break;
                }
            }
        }

        public static Ranges5 FromArray(DamageRange[] ranges) => new()
        {
            R0 = ranges[0], R1 = ranges[1], R2 = ranges[2], R3 = ranges[3], R4 = ranges[4],
        };

    }

    Ranges5 AsRanges() => new() { R0 = _r0, R1 = _r1, R2 = _r2, R3 = _r3, R4 = _r4 };

    public static DamagePacket Empty { get; } = new(new DamageRange[5]);

    internal DamagePacket(DamageRange[] ranges, DamageRange[]? physicalOrigin = null)
        : this(Ranges5.FromArray(ranges), physicalOrigin, default) { }

    DamagePacket(Ranges5 ranges, DamageRange[]? physicalOrigin, ChaosElementalShare elementalChaos,
        ChaosElementalShare pendingElementalChaos = default)
    {
        _r0 = ranges.R0; _r1 = ranges.R1; _r2 = ranges.R2; _r3 = ranges.R3; _r4 = ranges.R4;
        _physicalOrigin = physicalOrigin;
        _elementalChaos = elementalChaos;
        _pendingElementalChaos = pendingElementalChaos;
    }

    static DamagePacket With(Ranges5 ranges, DamageRange[]? physicalOrigin, DamageRange pendingChaosGain,
        DamageRange pendingPhysical, ChaosElementalShare elementalChaos, ChaosElementalShare pendingElementalChaos)
    {
        if (pendingChaosGain.IsZero)
        {
            if (physicalOrigin is not { Length: > PendingChaosSlot }) return new DamagePacket(ranges, physicalOrigin, elementalChaos);
            var trimmed = new DamageRange[PendingChaosSlot];
            Array.Copy(physicalOrigin, trimmed, PendingChaosSlot);
            return new DamagePacket(ranges, trimmed, elementalChaos);
        }
        var extra = new DamageRange[pendingPhysical.IsZero ? PendingChaosSlot + 1 : PendingPhysicalSlot + 1];
        if (physicalOrigin is not null) Array.Copy(physicalOrigin, extra, PendingChaosSlot);
        extra[PendingChaosSlot] = pendingChaosGain;
        if (!pendingPhysical.IsZero) extra[PendingPhysicalSlot] = pendingPhysical;
        return new DamagePacket(ranges, extra, elementalChaos, pendingElementalChaos);
    }

    /// <summary>Chaos damage that a chance-based gain of non-chaos damage as extra chaos would add at 100%, already
    /// modified like the packet's other gained chaos. It is not part of the ranges or totals: a hit roller adds the share
    /// it rolls before rolling (<see cref="WithPendingChaosGained"/>), and rolling or converting the packet drops it.
    /// Scaling, adding packets and per-type changes (as chaos) carry it along.</summary>
    public DamageRange PendingChaosGain =>
        _physicalOrigin is { Length: > PendingChaosSlot } extra ? extra[PendingChaosSlot] : default;

    /// <summary>Carry the extra chaos from a second resolution with 100% gain, including its physical-origin share.</summary>
    public DamagePacket WithPendingChaosGainFrom(DamagePacket fullGain)
    {
        static DamageRange Difference(DamageRange after, DamageRange before) =>
            new DamageRange(after.Min - before.Min, after.Max - before.Max).Normalized.NonNegative;
        int i = Index(DamageType.Chaos);
        return With(AsRanges(), _physicalOrigin, Difference(fullGain._r4, _r4),
            Difference(fullGain._physicalOrigin?[i] ?? default, _physicalOrigin?[i] ?? default), _elementalChaos,
            new(Difference(fullGain._elementalChaos.Total, _elementalChaos.Total),
                Difference(fullGain._elementalChaos.FromPhysical, _elementalChaos.FromPhysical)));
    }

    /// <summary>Add <paramref name="percent"/>% of <see cref="PendingChaosGain"/> to the chaos range, and clear it.</summary>
    public DamagePacket WithPendingChaosGained(int percent)
    {
        var pending = PendingChaosGain;
        if (pending.IsZero) return this;
        int i = Index(DamageType.Chaos);
        var physical = new DamageRange[PendingChaosSlot];
        Array.Copy(_physicalOrigin!, physical, physical.Length);
        var ranges = AsRanges();
        if (percent <= 0) return new(ranges, physical, _elementalChaos);
        double share = percent / 100.0;
        ranges[i] = ranges[i].Add(pending.Scale(share));
        if (_physicalOrigin is { Length: > PendingPhysicalSlot } origin)
            physical[i] = physical[i].Add(origin[PendingPhysicalSlot].Scale(share));
        return new(ranges, physical, _elementalChaos.Add(_pendingElementalChaos.Scale(share)));
    }

    /// <summary>Add <paramref name="percent"/>% of <see cref="PendingChaosGain"/> to the chaos range and keep the pending
    /// gain, for a gain with its own condition (a projectile that has chained) beside the rolled chances.</summary>
    public DamagePacket WithPendingChaosShare(int percent)
    {
        var pending = PendingChaosGain;
        if (pending.IsZero || percent <= 0) return this;
        int i = Index(DamageType.Chaos);
        double share = percent / 100.0;
        var ranges = AsRanges();
        ranges[i] = ranges[i].Add(pending.Scale(share));
        var extra = (DamageRange[])_physicalOrigin!.Clone();
        if (extra.Length > PendingPhysicalSlot)
            extra[i] = extra[i].Add(extra[PendingPhysicalSlot].Scale(share));
        return new(ranges, extra, _elementalChaos.Add(_pendingElementalChaos.Scale(share)), _pendingElementalChaos);
    }

    private static int Index(DamageType type) => (int)type;

    public static DamagePacket Of(DamageType type, DamageRange range)
    {
        var ranges = default(Ranges5);
        ranges[Index(type)] = range.Normalized.NonNegative;
        return new DamagePacket(ranges, null, default);
    }

    public static DamagePacket Of(DamageType type, double min, double max) =>
        Of(type, new DamageRange(min, max));

    public static DamagePacket Of(DamageType type, int min, int max) =>
        Of(type, new DamageRange(min, max));

    public DamageRange this[DamageType type] => Index(type) switch
    {
        0 => _r0,
        1 => _r1,
        2 => _r2,
        3 => _r3,
        _ => _r4,
    };

    public double MinTotal => _r0.Min + _r1.Min + _r2.Min + _r3.Min + _r4.Min;

    public double MaxTotal => _r0.Max + _r1.Max + _r2.Max + _r3.Max + _r4.Max;

    public double AverageTotal =>
        _r0.Average + _r1.Average + _r2.Average + _r3.Average + _r4.Average;

    public bool IsZero =>
        _r0.IsZero && _r1.IsZero && _r2.IsZero && _r3.IsZero && _r4.IsZero && PendingChaosGain.IsZero;

    /// <summary>The non-zero components, in the game's conversion order.</summary>
    public IEnumerable<(DamageType Type, DamageRange Range)> Components
    {
        get
        {
            foreach (var type in DamageTypes.ConversionOrder)
                if (!this[type].IsZero) yield return (type, this[type]);
        }
    }

    public DamagePacket Add(DamagePacket other)
    {
        var ranges = new Ranges5
        {
            R0 = _r0.Add(other._r0), R1 = _r1.Add(other._r1), R2 = _r2.Add(other._r2),
            R3 = _r3.Add(other._r3), R4 = _r4.Add(other._r4),
        };
        var elemental = _elementalChaos.Add(other._elementalChaos);
        var pending = _pendingElementalChaos.Add(other._pendingElementalChaos);
        if (_physicalOrigin is not { } left || other._physicalOrigin is not { } right)
            return new DamagePacket(ranges, _physicalOrigin ?? other._physicalOrigin, elemental, pending);
        var physicalOrigin = (DamageRange[])(left.Length >= right.Length ? left : right).Clone();
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
            physicalOrigin[i] = left[i].Add(right[i]);
        return new DamagePacket(ranges, physicalOrigin, elemental, pending);
    }

    public DamagePacket Add(DamageType type, DamageRange range) => Add(type, range, physicalOrigin: false);

    /// <summary>Keeps a physical-origin portion identifiable after conversion, until a target-dependent modifier is applied.</summary>
    public DamagePacket Add(DamageType type, DamageRange range, bool physicalOrigin) =>
        Add(type, range, physicalOrigin, elementalOrigin: false);

    /// <summary>Keeps physical-origin and elemental-origin portions identifiable after conversion, until target-dependent modifiers are applied.</summary>
    public DamagePacket Add(DamageType type, DamageRange range, bool physicalOrigin, bool elementalOrigin)
    {
        range = range.Normalized.NonNegative;
        var ranges = AsRanges();
        int i = Index(type);
        ranges[i] = ranges[i].Add(range);
        var elemental = type == DamageType.Chaos && elementalOrigin
            ? _elementalChaos.Add(new(range, physicalOrigin ? range : default)) : _elementalChaos;
        if (!physicalOrigin || range.IsZero)
            return new DamagePacket(ranges, _physicalOrigin, elemental, _pendingElementalChaos);
        var physical = _physicalOrigin is null ? new DamageRange[5] : (DamageRange[])_physicalOrigin.Clone();
        physical[i] = physical[i].Add(range);
        return new DamagePacket(ranges, physical, elemental, _pendingElementalChaos);
    }

    public DamagePacket Scale(double factor)
    {
        if (factor <= 0) return Empty;
        var ranges = new Ranges5
        {
            R0 = _r0.Scale(factor), R1 = _r1.Scale(factor), R2 = _r2.Scale(factor),
            R3 = _r3.Scale(factor), R4 = _r4.Scale(factor),
        };
        var elemental = _elementalChaos.Scale(factor);
        if (_physicalOrigin is not { } physical) return new DamagePacket(ranges, null, elemental);
        var scaled = new DamageRange[physical.Length];
        for (int i = 0; i < scaled.Length; i++) scaled[i] = physical[i].Scale(factor);
        return new DamagePacket(ranges, scaled, elemental, _pendingElementalChaos.Scale(factor));
    }

    public DamagePacket ScalePhysicalOrigin(double factor) => ScalePhysicalOrigin(new DamageRange(factor, factor));

    public DamagePacket ScalePhysicalOrigin(DamageRange factors)
    {
        if (_physicalOrigin is not { } physical || factors == new DamageRange(1, 1)) return this;
        var ranges = AsRanges();
        double minChange = Math.Max(0, factors.Min) - 1, maxChange = Math.Max(0, factors.Max) - 1;
        DamageRange ScaleShare(DamageRange total, DamageRange share) => new DamageRange(
            total.Min + share.Min * minChange, total.Max + share.Max * maxChange).Normalized.NonNegative;
        for (int i = 0; i < 5; i++)
            ranges[i] = ScaleShare(ranges[i], physical[i]);
        var pending = PendingChaosGain;
        if (physical.Length > PendingPhysicalSlot)
            pending = ScaleShare(pending, physical[PendingPhysicalSlot]);
        return With(ranges, null, pending, default,
            new(ScaleShare(_elementalChaos.Total, _elementalChaos.FromPhysical), default),
            new(ScaleShare(_pendingElementalChaos.Total, _pendingElementalChaos.FromPhysical), default));
    }

    /// <summary>Apply an increased/more multiplier to every type: <c>(1 + increased / 100) × more</c>.</summary>
    public DamagePacket Scale(int increasedPct, double more = 1) =>
        Scale(Math.Max(0, 1 + increasedPct / 100.0) * Math.Max(0, more));

    public DamagePacket Select(Func<DamageType, DamageRange, DamageRange> change)
    {
        var ranges = AsRanges();
        for (int i = 0; i < 5; i++)
            ranges[i] = change((DamageType)i, ranges[i]).Normalized.NonNegative;
        int chaos = Index(DamageType.Chaos);
        var elemental = _elementalChaos.Rescale(_r4, ranges[chaos]);
        if (_physicalOrigin is not { } physical) return new DamagePacket(ranges, null, elemental);
        var scaled = new DamageRange[physical.Length];
        for (int i = 0; i < 5; i++)
            scaled[i] = RescaleShare(physical[i], this[(DamageType)i], ranges[i]);
        if (scaled.Length > PendingChaosSlot && !physical[PendingChaosSlot].IsZero)
            scaled[PendingChaosSlot] = change(DamageType.Chaos, physical[PendingChaosSlot]).Normalized.NonNegative;
        if (scaled.Length > PendingPhysicalSlot)
            scaled[PendingPhysicalSlot] = RescaleShare(physical[PendingPhysicalSlot], physical[PendingChaosSlot], scaled[PendingChaosSlot]);
        var pending = scaled.Length > PendingChaosSlot
            ? _pendingElementalChaos.Rescale(physical[PendingChaosSlot], scaled[PendingChaosSlot]) : default;
        return new DamagePacket(ranges, scaled, elemental, pending);
    }

    /// <summary>Like <see cref="Select"/>, with each of the five damage-type ranges already computed by the caller and
    /// <paramref name="pendingChaosChanged"/> the change applied to a non-zero pending chaos slot. Applies the same
    /// normalization and physical-origin/elemental-origin rescaling without a per-call delegate and closure, reading
    /// the caller's array without modifying it.</summary>
    public DamagePacket SelectRanges(DamageRange[] ranges, DamageRange pendingChaosChanged)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        return SelectRanges(ranges.AsSpan(), pendingChaosChanged);
    }

    /// <summary>Allocation-free <see cref="SelectRanges(DamageRange[], DamageRange)"/> for internal callers; the input
    /// span is not modified.</summary>
    public DamagePacket SelectRanges(ReadOnlySpan<DamageRange> ranges, DamageRange pendingChaosChanged)
    {
        if (ranges.Length < 5)
            throw new ArgumentException("At least five damage ranges are required.", nameof(ranges));
        var normalized = default(Ranges5);
        for (int i = 0; i < 5; i++) normalized[i] = ranges[i].Normalized.NonNegative;
        return SelectRangesNormalized(normalized, pendingChaosChanged);
    }

    DamagePacket SelectRangesNormalized(Ranges5 ranges, DamageRange pendingChaosChanged)
    {
        int chaos = Index(DamageType.Chaos);
        var elemental = _elementalChaos.Rescale(_r4, ranges[chaos]);
        if (_physicalOrigin is not { } physical) return new DamagePacket(ranges, null, elemental);
        var scaled = new DamageRange[physical.Length];
        for (int i = 0; i < 5; i++)
            scaled[i] = RescaleShare(physical[i], this[(DamageType)i], ranges[i]);
        if (scaled.Length > PendingChaosSlot && !physical[PendingChaosSlot].IsZero)
            scaled[PendingChaosSlot] = pendingChaosChanged.Normalized.NonNegative;
        if (scaled.Length > PendingPhysicalSlot)
            scaled[PendingPhysicalSlot] = RescaleShare(physical[PendingPhysicalSlot], physical[PendingChaosSlot], scaled[PendingChaosSlot]);
        var pending = scaled.Length > PendingChaosSlot
            ? _pendingElementalChaos.Rescale(physical[PendingChaosSlot], scaled[PendingChaosSlot]) : default;
        return new DamagePacket(ranges, scaled, elemental, pending);
    }

    public DamagePacket ScaleElementalOrigin(double factor)
    {
        if (factor == 1) return this;
        factor = Math.Max(0, factor);
        var packet = Select((type, range) => DamageTypes.IsElemental(type) ? range.Scale(factor) : range);
        if (_elementalChaos.Total.IsZero && _pendingElementalChaos.Total.IsZero) return packet;

        static DamageRange Adjust(DamageRange range, DamageRange portion, double factor) =>
            new DamageRange(range.Min + portion.Min * (factor - 1), range.Max + portion.Max * (factor - 1))
                .Normalized.NonNegative;

        int chaos = Index(DamageType.Chaos);
        var ranges = packet.AsRanges();
        ranges[chaos] = Adjust(ranges[chaos], _elementalChaos.Total, factor);
        if (packet._physicalOrigin is { } physical)
        {
            physical[chaos] = Adjust(physical[chaos], _elementalChaos.FromPhysical, factor);
            if (physical.Length > PendingChaosSlot)
                physical[PendingChaosSlot] = Adjust(physical[PendingChaosSlot], _pendingElementalChaos.Total, factor);
            if (physical.Length > PendingPhysicalSlot)
                physical[PendingPhysicalSlot] = Adjust(physical[PendingPhysicalSlot], _pendingElementalChaos.FromPhysical, factor);
        }
        return new DamagePacket(ranges, packet._physicalOrigin, _elementalChaos.Scale(factor),
            _pendingElementalChaos.Scale(factor));
    }

    public DamagePacket Round() =>
        Select(static (_, range) => range.Round());

    public DamagePacket Roll(Random random, int extraRolls = 0) => Roll(random, extraRolls, null, 0);

    public DamagePacket Roll(Random random, int extraRolls, int physicalExtraRolls) =>
        Roll(random, extraRolls, DamageType.Physical, physicalExtraRolls);

    public DamagePacket Roll(Random random, int extraRolls, DamageType? extraRollType, int typeExtraRolls) =>
        Roll(random, extraRolls, extraRollType, typeExtraRolls, null, 0);

    public DamagePacket Roll(Random random, int extraRolls, int physicalExtraRolls, int lightningExtraRolls) =>
        Roll(random, extraRolls, DamageType.Physical, physicalExtraRolls, DamageType.Lightning, lightningExtraRolls);

    /// <summary>Roll each type with its own extra-roll count (each count is absolute: 0 is "neither lucky nor unlucky").</summary>
    public DamagePacket RollPerType(Random random, int physicalExtraRolls, int lightningExtraRolls, int coldExtraRolls,
        int fireExtraRolls, int chaosExtraRolls) =>
        RollCore(random, physicalExtraRolls, lightningExtraRolls, coldExtraRolls, fireExtraRolls, chaosExtraRolls);

    public DamagePacket RollPerType(Random random, int physicalExtraRolls, int lightningExtraRolls, int coldExtraRolls,
        int fireExtraRolls, int chaosExtraRolls, bool unexciting) =>
        RollCore(random, physicalExtraRolls, lightningExtraRolls, coldExtraRolls, fireExtraRolls, chaosExtraRolls, unexciting);

    /// <summary>Rolls each damage type independently using <paramref name="elementalExtraRolls"/> for Fire/Cold/Lightning
    /// and <paramref name="extraRolls"/> for Physical/Chaos, preserving converted physical-origin shares.</summary>
    public DamagePacket RollElemental(Random random, int extraRolls, int elementalExtraRolls) =>
        RollCore(random, extraRolls, elementalExtraRolls, elementalExtraRolls, elementalExtraRolls, extraRolls);

    DamagePacket Roll(Random random, int extraRolls, DamageType? extraRollType, int typeExtraRolls,
        DamageType? secondType, int secondTypeRolls)
    {
        int changed = extraRollType is DamageType type ? (int)type : -1;
        int second = secondType is DamageType otherType ? (int)otherType : -1;
        int CountOf(DamageType t) => (int)t == changed ? typeExtraRolls : (int)t == second ? secondTypeRolls : extraRolls;
        return RollCore(random, CountOf(DamageType.Physical), CountOf(DamageType.Lightning), CountOf(DamageType.Cold),
            CountOf(DamageType.Fire), CountOf(DamageType.Chaos));
    }

    // Per-type counts as plain arguments: this runs for every hit, so no delegate or closure.
    DamagePacket RollCore(Random random, int physicalRolls, int lightningRolls, int coldRolls, int fireRolls, int chaosRolls, bool unexciting = false)
    {
        var ranges = default(Ranges5);
        var physicalOrigin = _physicalOrigin is null ? null : new DamageRange[5];
        for (int i = 0; i < 5; i++)
        {
            var range = this[(DamageType)i];
            int count = i switch
            {
                (int)DamageType.Physical => physicalRolls,
                (int)DamageType.Lightning => lightningRolls,
                (int)DamageType.Cold => coldRolls,
                (int)DamageType.Fire => fireRolls,
                _ => chaosRolls,
            };
            int roll = range.Roll(random, count, unexciting);
            ranges[i] = new(roll, roll);
            if (physicalOrigin is null || _physicalOrigin![i].IsZero) continue;
            var physical = _physicalOrigin[i];
            double position = range.Max > range.Min ? Math.Clamp((roll - range.Min) / (range.Max - range.Min), 0, 1) : 0;
            double portion = Math.Clamp(physical.Min + (physical.Max - physical.Min) * position, 0, roll);
            physicalOrigin[i] = new(portion, portion);
        }
        if (_elementalChaos.Total.IsZero) return new DamagePacket(ranges, physicalOrigin, default);
        int chaos = Index(DamageType.Chaos);
        var original = _r4;
        double rollChaos = ranges[chaos].Min;
        double chaosPosition = original.Max > original.Min
            ? Math.Clamp((rollChaos - original.Min) / (original.Max - original.Min), 0, 1) : 0;
        DamageRange RolledShare(DamageRange share)
        {
            double portion = Math.Clamp(share.Min + (share.Max - share.Min) * chaosPosition, 0, rollChaos);
            return new(portion, portion);
        }
        return new DamagePacket(ranges, physicalOrigin,
            new(RolledShare(_elementalChaos.Total), RolledShare(_elementalChaos.FromPhysical)));
    }

    public int RollTotal(Random random)
    {
        int total = 0;
        foreach (var (_, range) in Components) total += range.Roll(random);
        return total;
    }

    public DamagePacket Critical(int multiplier) => Scale(Math.Max(0, multiplier) / 100.0);

    public DamagePacket Convert(DamageConversion conversion) => conversion.Apply(this);

    public override string ToString() =>
        string.Join(", ", Components.Select(c => $"{DamageTypes.Name(c.Type)} {c.Range}"));
}

/// <summary>
/// Conversion and "gain as extra" percentages. Percentages are per source type; a conversion may only go forward in
/// <see cref="DamageTypes.ConversionOrder"/>. When more than 100% of one type is converted, the outgoing conversions
/// are scaled down to exactly 100%, as Path of Building does (the skill's own conversion first, then global conversion).
/// </summary>
public sealed class DamageConversion
{
    // Skill conversion takes precedence over global conversion when their sum exceeds 100%, as in PoB's
    // buildConversionTable: skill conversion is scaled and global conversion is discarded or reduced.
    private readonly int[,] _global = new int[5, 5];
    private readonly int[,] _skill = new int[5, 5];
    private readonly int[,] _gain = new int[5, 5];
    private int _physicalColdOrLightningGain;
    private int _physicalRandomElementGain;
    private int _physicalRandomElementConvert;
    private int _physicalRandomElementChance;
    private int _randomElementChanceGain;
    // Zero means unchanged. Three one-based destinations fit in the existing alignment padding.
    private byte _finalElementalTo, _finalPhysicalTo, _finalChaosTo;

    private static byte Destination(DamageType type) => type is >= DamageType.Physical and <= DamageType.Chaos
        ? (byte)((int)type + 1) : throw new ArgumentOutOfRangeException(nameof(type));

    /// <summary>Redirects all remaining elemental damage (Fire/Cold/Lightning) to <paramref name="to"/> after standard conversion.</summary>
    public DamageConversion SetFinalElementalTo(DamageType to) { _finalElementalTo = Destination(to); return this; }
    /// <summary>Redirects all remaining Physical damage to <paramref name="to"/> after standard conversion.</summary>
    public DamageConversion SetFinalPhysicalTo(DamageType to) { _finalPhysicalTo = Destination(to); return this; }
    /// <summary>Redirects all remaining Chaos damage to <paramref name="to"/> after standard conversion.</summary>
    public DamageConversion SetFinalChaosTo(DamageType to) { _finalChaosTo = Destination(to); return this; }

    /// <summary>Unresolved "gain X% of Physical Damage as Extra Damage of a random Element" percentage.
    /// Real hits resolve this to one element via <see cref="ResolveRandomElement"/> or <see cref="WithRandomElement"/>;
    /// unresolved panel/tooltip projections split it evenly across Fire, Cold, and Lightning.</summary>
    public int PhysicalRandomElementGain => _physicalRandomElementGain;
    /// <summary>Unresolved "X% of Physical Damage Converted to a random Element" percentage.</summary>
    public int PhysicalRandomElementConvert => _physicalRandomElementConvert;
    /// <summary>Per-hit chance (percent) to gain <see cref="RandomElementChanceGainPercent"/> of Physical as extra
    /// damage of a random element; rolled in <see cref="ResolveRandomElement"/>.</summary>
    public int PhysicalRandomElementChance => _physicalRandomElementChance;
    public int RandomElementChanceGainPercent => _randomElementChanceGain;
    public bool HasRandomElementGain => _physicalRandomElementGain > 0 || _physicalRandomElementConvert > 0
        || _physicalRandomElementChance > 0 || _physicalColdOrLightningGain > 0;

    public bool IsEmpty
    {
        get
        {
            if (HasRandomElementGain
                || HasRedirects) return false;
            for (int from = 0; from < 5; from++)
                for (int to = 0; to < 5; to++)
                    if (_global[from, to] != 0 || _skill[from, to] != 0 || _gain[from, to] != 0) return false;
            return true;
        }
    }

    /// <summary>Add a global conversion, e.g. 50% of physical to fire. Throws for a conversion against the sequence.
    /// Use <see cref="AddSkill"/> for a skill's own ("Skill…ConvertTo…") conversion.</summary>
    public DamageConversion Add(DamageType from, DamageType to, int percent) => AddGlobal(from, to, percent);

    /// <summary>Add a global conversion, e.g. 50% of physical to fire.</summary>
    public DamageConversion AddGlobal(DamageType from, DamageType to, int percent) =>
        AddTo(_global, from, to, percent);

    /// <summary>Add a skill's own conversion. It is applied before global conversion and wins when both overflow
    /// 100%, matching Path of Building's conversion table.</summary>
    public DamageConversion AddSkill(DamageType from, DamageType to, int percent) =>
        AddTo(_skill, from, to, percent);

    private DamageConversion AddTo(int[,] table, DamageType from, DamageType to, int percent)
    {
        if (percent <= 0) return this;
        if (!DamageTypes.CanConvert(from, to))
            throw new ArgumentOutOfRangeException(nameof(to),
                $"{from} cannot be converted to {to}; the conversion order is physical → lightning → cold → fire → chaos");
        table[(int)from, (int)to] += percent;
        return this;
    }

    /// <summary>Add "gain <paramref name="percent"/>% of <paramref name="from"/> as extra <paramref name="to"/>". The
    /// source damage is not consumed. Gains may go forward in the sequence only, as in the game.</summary>
    public DamageConversion AddGain(DamageType from, DamageType to, int percent)
    {
        if (percent <= 0) return this;
        if (!DamageTypes.CanConvert(from, to))
            throw new ArgumentOutOfRangeException(nameof(to),
                $"{from} cannot be gained as {to}; the conversion order is physical → lightning → cold → fire → chaos");
        _gain[(int)from, (int)to] = _gain[(int)from, (int)to] + percent;
        return this;
    }

    /// <summary>Add "gain <paramref name="percent"/>% of Physical Damage as Extra Damage of a random Element".</summary>
    public DamageConversion AddPhysicalRandomElementGain(int percent)
    {
        if (percent <= 0) return this;
        _physicalRandomElementGain = (int)Math.Clamp((long)_physicalRandomElementGain + percent, 0, int.MaxValue);
        return this;
    }

    /// <summary>Add "<paramref name="chancePercent"/>% chance for Hits to gain <paramref name="gainPercent"/>% of Physical
    /// Damage as Extra Damage of a random Element", rolled once per hit.</summary>
    public DamageConversion AddPhysicalRandomElementChanceGain(int chancePercent, int gainPercent)
    {
        if (chancePercent <= 0 || gainPercent <= 0) return this;
        _physicalRandomElementChance = Math.Min(100, _physicalRandomElementChance + chancePercent);
        _randomElementChanceGain = Math.Max(_randomElementChanceGain, gainPercent);
        return this;
    }

    /// <summary>Add "convert <paramref name="percent"/>% of Physical Damage to a random Element".</summary>
    public DamageConversion AddPhysicalRandomElementConvert(int percent)
    {
        if (percent <= 0) return this;
        _physicalRandomElementConvert = (int)Math.Clamp((long)_physicalRandomElementConvert + percent, 0, int.MaxValue);
        return this;
    }

    public DamageConversion AddPhysicalColdOrLightningGain(int percent)
    {
        if (percent > 0)
            _physicalColdOrLightningGain = (int)Math.Min((long)_physicalColdOrLightningGain + percent, int.MaxValue);
        return this;
    }

    /// <summary>Resolve unrestricted random-element conversion and gain onto one element for a hit.</summary>
    public DamageConversion WithRandomElement(DamageType element)
    {
        if (_physicalRandomElementGain <= 0 && _physicalRandomElementConvert <= 0) return this;
        if (!DamageTypes.IsElemental(element))
            throw new ArgumentOutOfRangeException(nameof(element), "Random element requires Fire, Cold, or Lightning.");
        var result = new DamageConversion();
        Array.Copy(_global, result._global, _global.Length);
        Array.Copy(_skill, result._skill, _skill.Length);
        Array.Copy(_gain, result._gain, _gain.Length);
        if (_physicalRandomElementConvert > 0)
            result.AddGlobal(DamageType.Physical, element, _physicalRandomElementConvert);
        if (_physicalRandomElementGain > 0)
            result.AddGain(DamageType.Physical, element, _physicalRandomElementGain);
        result._physicalColdOrLightningGain = _physicalColdOrLightningGain;
        CopyFinalRedirects(result);
        return result;
    }

    private void CopyFinalRedirects(DamageConversion target)
    {
        target._finalElementalTo = _finalElementalTo;
        target._finalPhysicalTo = _finalPhysicalTo;
        target._finalChaosTo = _finalChaosTo;
    }

    private bool HasRedirects => (_finalElementalTo | _finalPhysicalTo | _finalChaosTo) != 0;

    // Each final rule can fire once per path, after normal conversion and gain. Consume the
    // rule locally so a cycle can return to its starting type without repeating or affecting
    // other paths. The three elements share one rule. History also includes intermediate types.
    private DamageType RedirectFinal(DamageType type, out DamageTypeHistory visited)
    {
        byte physical = _finalPhysicalTo, elemental = _finalElementalTo, chaos = _finalChaosTo;
        visited = DamageTypeHistory.None;
        while (true)
        {
            byte destination;
            switch (type)
            {
                case DamageType.Physical:
                    destination = physical;
                    physical = 0;
                    break;
                case DamageType.Chaos:
                    destination = chaos;
                    chaos = 0;
                    break;
                default:
                    destination = elemental;
                    elemental = 0;
                    break;
            }
            if (destination == 0) return type;
            type = (DamageType)(destination - 1);
            visited |= DamageTypes.HistoryOf(type);
        }
    }

    /// <summary>Roll a random element (Fire, Cold, or Lightning) for any pending random-element conversion and/or gain.</summary>
    public DamageConversion ResolveRandomElement(Random random)
    {
        bool chanceHit = _physicalRandomElementChance > 0 && random.Next(100) < _physicalRandomElementChance;
        if (_physicalRandomElementGain <= 0 && _physicalRandomElementConvert <= 0 && _physicalColdOrLightningGain <= 0 && !chanceHit) return this;
        var result = new DamageConversion();
        Array.Copy(_global, result._global, _global.Length);
        Array.Copy(_skill, result._skill, _skill.Length);
        Array.Copy(_gain, result._gain, _gain.Length);
        static DamageType RollElement(Random rng) => rng.Next(3) switch
        {
            0 => DamageType.Fire,
            1 => DamageType.Cold,
            _ => DamageType.Lightning,
        };
        if (_physicalRandomElementConvert > 0)
            result.AddGlobal(DamageType.Physical, RollElement(random), _physicalRandomElementConvert);
        DamageType gainElement = DamageType.Fire;
        if (_physicalRandomElementGain > 0)
        {
            gainElement = RollElement(random);
            result.AddGain(DamageType.Physical, gainElement, _physicalRandomElementGain);
        }
        if (_physicalColdOrLightningGain > 0)
            result.AddGain(DamageType.Physical, random.Next(2) == 0 ? DamageType.Cold : DamageType.Lightning,
                _physicalColdOrLightningGain);
        // The chance-based gain shares the always-on gain's element when both apply.
        if (chanceHit)
            result.AddGain(DamageType.Physical,
                _physicalRandomElementGain > 0 ? gainElement : RollElement(random), _randomElementChanceGain);
        CopyFinalRedirects(result);
        return result;
    }

    public DamageConversion WithAdditionalGain(DamageType from, DamageType to, int percent)
    {
        if (percent <= 0) return this;
        var result = Clone();
        return result.AddGain(from, to, percent);
    }

    /// <summary>The raw skill + global conversion for a pair, before the 100% cap.</summary>
    public int ConversionPercent(DamageType from, DamageType to) =>
        _skill[(int)from, (int)to] + _global[(int)from, (int)to];

    public int GainPercent(DamageType from, DamageType to) => _gain[(int)from, (int)to];

    public DamageConversion Clone()
    {
        var copy = new DamageConversion();
        Array.Copy(_global, copy._global, _global.Length);
        Array.Copy(_skill, copy._skill, _skill.Length);
        Array.Copy(_gain, copy._gain, _gain.Length);
        copy._physicalRandomElementGain = _physicalRandomElementGain;
        copy._physicalColdOrLightningGain = _physicalColdOrLightningGain;
        copy._physicalRandomElementConvert = _physicalRandomElementConvert;
        copy._physicalRandomElementChance = _physicalRandomElementChance;
        copy._randomElementChanceGain = _randomElementChanceGain;
        CopyFinalRedirects(copy);
        return copy;
    }

    double ProjectedGainPercent(int from, int to)
    {
        double gain = _gain[from, to];
        if (from != (int)DamageType.Physical) return gain;
        var destination = (DamageType)to;
        if (DamageTypes.IsElemental(destination)) gain += _physicalRandomElementGain / 3.0;
        if (destination is DamageType.Cold or DamageType.Lightning) gain += _physicalColdOrLightningGain / 2.0;
        return gain;
    }

    // Shared coefficient calculation only. Apply retains its original quantity accumulation and floating order.
    double[] NormalizedConversions(int from, out double kept)
    {
        bool hasRandomConvert = from == (int)DamageType.Physical && _physicalRandomElementConvert > 0;
        double thirdRandomConvert = hasRandomConvert ? _physicalRandomElementConvert / 3.0 : 0;
        double skillTotal = 0, globalTotal = hasRandomConvert ? _physicalRandomElementConvert : 0;
        for (int to = from + 1; to < 5; to++)
        {
            skillTotal += _skill[from, to];
            globalTotal += _global[from, to];
        }

        double skillScale = skillTotal > 100 ? 100 / skillTotal : 1;
        double globalScale = skillTotal > 100 ? 0
            : globalTotal > 0 ? Math.Min(1, Math.Max(0, (100 - skillTotal) / globalTotal)) : 1;

        double convertedTotal = 0;
        var converted = new double[5];
        for (int to = from + 1; to < 5; to++)
        {
            double globalTerm = _global[from, to] + (hasRandomConvert && DamageTypes.IsElemental((DamageType)to) ? thirdRandomConvert : 0);
            double raw = _skill[from, to] * skillScale + globalTerm * globalScale;
            // Preserve per-destination whole-percent rounding unless unresolved random-element conversion splits
            // 1/3 evenly across Fire/Cold/Lightning (avoiding 33% * 3 = 99% truncation residual).
            double percent = hasRandomConvert && DamageTypes.IsElemental((DamageType)to)
                ? raw
                : Math.Floor(raw + 0.5);
            converted[to] = percent;
            convertedTotal += percent;
        }
        kept = Math.Max(0, 1 - Math.Min(100, convertedTotal) / 100.0);
        return converted;
    }

    /// <summary>
    /// Trace raw conversion/gain quantities without applying damage modifiers. A path retains every visited type,
    /// including intermediate elemental types after conversion to chaos. The forward pass has at most 31 nonempty histories.
    /// Final rules then extend each path independently, including paths that return to their starting type.
    /// </summary>
    public IReadOnlyList<DamageConversionPath> Trace(DamagePacket packet)
    {
        Span<DamageRange> incoming = stackalloc DamageRange[5 * 32];
        foreach (var (type, range) in packet.Components)
            incoming[(int)type * 32 + (int)DamageTypes.HistoryOf(type)] = range;

        var result = new List<DamageConversionPath>(31);
        int from = 0;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            var converted = NormalizedConversions(from, out double kept);
            for (int history = 1; history < 32; history++)
            {
                var range = incoming[from * 32 + history];
                if (range.IsZero) continue;
                var remaining = range.Scale(kept);
                if (!remaining.IsZero) result.Add(new(type, (DamageTypeHistory)history, remaining));

                for (int to = from + 1; to < 5; to++)
                {
                    int nextHistory = history | (int)DamageTypes.HistoryOf((DamageType)to);
                    if (converted[to] != 0)
                        incoming[to * 32 + nextHistory] = incoming[to * 32 + nextHistory].Add(
                            new(range.Min * converted[to] / 100.0, range.Max * converted[to] / 100.0));
                    double gained = ProjectedGainPercent(from, to) / 100.0;
                    if (gained != 0)
                        incoming[to * 32 + nextHistory] = incoming[to * 32 + nextHistory].Add(
                            new(range.Min * gained, range.Max * gained));
                }
            }
            from++;
        }
        if (HasRedirects)
        {
            for (int i = 0; i < result.Count; i++)
            {
                var p = result[i];
                var dst = RedirectFinal(p.Type, out var visited);
                result[i] = new(dst, p.History | visited, p.Range);
            }
        }
        return result.AsReadOnly();
    }

    /// <summary>Apply conversion and gain in the game's order. Converted paths stay fractional until the caller rolls
    /// the final packet. Per source, skill conversion is applied first; global conversion fills the remaining
    /// percentage, and a source's total outgoing conversion is capped at 100%.</summary>
    public DamagePacket Apply(DamagePacket packet)
    {
        var incomingMin = new double[5];
        var incomingMax = new double[5];
        var result = new DamageRange[5];
        int from = 0;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            var source = packet[type];
            double min = source.Min + incomingMin[from];
            double max = source.Max + incomingMax[from];

            var converted = NormalizedConversions(from, out double kept);
            var remaining = new DamageRange(min * kept, max * kept);
            if (HasRedirects)
            {
                int destination = (int)RedirectFinal(type, out _);
                result[destination] = result[destination].Add(remaining);
            }
            else result[from] = remaining;

            for (int to = from + 1; to < 5; to++)
            {
                double gained = ProjectedGainPercent(from, to) / 100.0;
                if (converted[to] != 0)
                {
                    incomingMin[to] += min * converted[to] / 100.0;
                    incomingMax[to] += max * converted[to] / 100.0;
                }
                if (gained != 0)
                {
                    incomingMin[to] += min * gained;
                    incomingMax[to] += max * gained;
                }
            }
            from++;
        }
        return new DamagePacket(result);
    }
}

/// <summary>The damaging ailments modelled by the server. Non-damaging ailments (chill, freeze, shock) are separate.</summary>
public enum Ailment { Ignite, Bleed, Poison, Burning, CorruptedBlood }

/// <summary>
/// A single damage-over-time effect. Unlike a hit it has one damage type and cannot critically strike. Ticks carry the
/// fractional remainder so a 0.35 s server tick does not lose damage.
/// </summary>
public readonly record struct DamageOverTime(
    DamageType Type, double DamagePerSecond, double RemainingSeconds, Ailment? Ailment = null)
{
    public bool Expired => RemainingSeconds <= 0;
    public double TotalRemainingDamage => Math.Max(0, DamagePerSecond) * Math.Max(0, RemainingSeconds);

    public DamageOverTime Advance(double seconds) =>
        this with { RemainingSeconds = Math.Max(0, RemainingSeconds - Math.Max(0, seconds)) };

    /// <summary>Whole damage for this tick and the fraction to carry into the next one. A tick never runs past the
    /// effect's remaining duration.</summary>
    public (int Damage, double Carry) Tick(double seconds, double carry = 0)
    {
        if (RemainingSeconds <= 0) return (0, 0);
        double effective = Math.Min(Math.Max(0, seconds), RemainingSeconds);
        double total = Math.Max(0, carry) + Math.Max(0, DamagePerSecond) * effective;
        int whole = (int)Math.Truncate(total);
        return (whole, total - whole);
    }
}

/// <summary>The ailment damage formulas. Ignite, bleed and poison use the base damage of the hit after conversion:
/// ignite fire (90%/s for 4 s), bleed physical (70%/s for 5 s) and poison physical + chaos (30%/s for 2 s, stacking).</summary>
public static class Ailments
{
    public const double IgniteDurationSeconds = 4;
    public const double BleedDurationSeconds = 5;
    public const double PoisonDurationSeconds = 2;

    public static DamageOverTime Ignite(DamagePacket baseHit, double increasedPct = 0, double more = 1) =>
        new(DamageType.Fire, baseHit[DamageType.Fire].Average * 0.9 * Scale(increasedPct, more),
            IgniteDurationSeconds, Ailment.Ignite);

    public static DamageOverTime Bleed(DamagePacket baseHit, double increasedPct = 0, double more = 1) =>
        new(DamageType.Physical, baseHit[DamageType.Physical].Average * 0.7 * Scale(increasedPct, more),
            BleedDurationSeconds, Ailment.Bleed);

    public static DamageOverTime Poison(DamagePacket baseHit, double increasedPct = 0, double more = 1) =>
        new(DamageType.Chaos,
            (baseHit[DamageType.Physical].Average + baseHit[DamageType.Chaos].Average) * 0.3 * Scale(increasedPct, more),
            PoisonDurationSeconds, Ailment.Poison);

    private static double Scale(double increasedPct, double more) =>
        Math.Max(0, 1 + increasedPct / 100.0) * Math.Max(0, more);
}
