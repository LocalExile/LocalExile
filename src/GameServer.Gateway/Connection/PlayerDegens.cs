using GameServer.Core.World;

/// <summary>
/// The player's degeneration by source, points a second (Player.Degens). Each source sets its own share under its
/// own key and sets 0 when it ends, so one source ending does not cancel another's (a trial's hot plate and a roomba, a
/// Brine King tide and a ground). The total is what the player's recovery deals.
/// </summary>
public sealed class PlayerDegens
{
    enum Element : byte { Untyped, None, Fire, Cold, Lightning, Mixed }

    readonly record struct Rate(double Physical, double Elemental, double Other, double RawChaos = 0)
    {
        public double Total => Physical + Elemental + Other + RawChaos;
    }

    // Most sources have only one element. Keep the three exact rates only while one source combines elements.
    sealed class Mixed
    {
        public object? Source;
        public double Fire, Cold, Lightning;
    }

    struct Entry
    {
        public object? Source; // the source itself, or its Mixed breakdown
        public Rate Rate;
        public int NextFree;
        public Element Element;
    }

    Entry[] entries = [];
    int used, free = -1;
    public double Total => Physical + Elemental + Other + RawChaos;
    public double Physical { get; private set; }
    public double Elemental { get; private set; }
    public double Other { get; private set; }
    public double RawChaos { get; private set; }

    int Find(object source)
    {
        ArgumentNullException.ThrowIfNull(source);
        for (int i = 0; i < used; i++)
        {
            var stored = entries[i].Source;
            if (ReferenceEquals(stored, source) || stored is Mixed mixed && ReferenceEquals(mixed.Source, source)) return i;
        }
        return -1;
    }

    double elementalFactor = 1, chaosFactor = 1;

    /// <summary>Applies current damage-taken modifiers while the caller settles ground damage in the area frame.</summary>
    public DamageFactors GroundDamageFactors(double elemental, double chaos) => new(this, elemental, chaos);

    public readonly struct DamageFactors : IDisposable
    {
        readonly PlayerDegens owner;
        readonly double elemental, chaos;

        internal DamageFactors(PlayerDegens owner, double elemental, double chaos)
        {
            this.owner = owner;
            this.elemental = owner.elementalFactor;
            this.chaos = owner.chaosFactor;
            owner.ApplyFactors(elemental, chaos);
        }

        public void Dispose()
        {
            owner.ApplyFactors(elemental, chaos);
        }
    }

    void ApplyFactors(double elemental, double chaos)
    {
        if (elemental == elementalFactor && chaos == chaosFactor) return;
        elementalFactor = elemental;
        chaosFactor = chaos;
        double elementalRate = 0, otherRate = 0;
        for (int i = 0; i < used; i++)
        {
            ref readonly var entry = ref entries[i];
            elementalRate += entry.Rate.Elemental;
            otherRate += entry.Rate.Other * (entry.Element == Element.Untyped ? 1 : chaos);
        }
        Elemental = elementalRate * elemental;
        Other = otherRate;
    }

    /// <summary>One source's share. A nonpositive amount removes the source.</summary>
    public double this[object source]
    {
        get
        {
            int index = Find(source);
            return index >= 0 ? entries[index].Rate.Total : 0;
        }
        set => Set(source, 0, 0, value);
    }

    public void Set(object source, DamageType type, double perSecond)
    {
        double rate = Math.Max(0, perSecond);
        switch (type)
        {
            case DamageType.Physical: Set(source, new(rate, 0, 0), Element.None); break;
            case DamageType.Fire: Set(source, new(0, rate, 0), Element.Fire); break;
            case DamageType.Cold: Set(source, new(0, rate, 0), Element.Cold); break;
            case DamageType.Lightning: Set(source, new(0, rate, 0), Element.Lightning); break;
            case DamageType.Chaos: Set(source, new(0, 0, rate), Element.None); break;
        }
    }

    public void Set(object source, double physical, double elemental, double other) =>
        Set(source, new(Math.Max(0, physical), Math.Max(0, elemental), Math.Max(0, other)), Element.Untyped);

    /// <summary>Chaos damage whose resistance and resource allocation are resolved as it is taken.</summary>
    public void SetRawChaos(object source, double perSecond) =>
        Set(source, new(0, 0, 0, Math.Max(0, perSecond)), Element.None);

    public void Set(object source, double physical, double fire, double cold, double lightning, double chaos) =>
        Set(source, physical, fire, cold, lightning, chaos, 0);

    public void Set(object source, double physical, double fire, double cold, double lightning, double chaos, double rawChaos)
    {
        fire = Math.Max(0, fire);
        cold = Math.Max(0, cold);
        lightning = Math.Max(0, lightning);
        var element = fire > 0 ? Element.Fire : cold > 0 ? Element.Cold : lightning > 0 ? Element.Lightning : Element.None;
        if (fire > 0 && (cold > 0 || lightning > 0) || cold > 0 && lightning > 0) element = Element.Mixed;
        Set(source, new(Math.Max(0, physical), fire + cold + lightning, Math.Max(0, chaos), Math.Max(0, rawChaos)),
            element, fire, cold, lightning);
    }

    void Set(object source, Rate next, Element element, double fire = 0, double cold = 0, double lightning = 0)
    {
        int index = Find(source);
        double typedChaos = 0;
        if (next.Total > 0)
        {
            if (index < 0)
            {
                if (free >= 0)
                {
                    index = free;
                    free = entries[index].NextFree;
                }
                else
                {
                    if (used == entries.Length) Array.Resize(ref entries, used == 0 ? 4 : checked(used * 2 + 1));
                    index = used++;
                }
            }
            ref var entry = ref entries[index];
            var parts = entry.Source as Mixed;
            if (parts is not null || element == Element.Mixed)
            {
                parts ??= new Mixed();
                parts.Source = source;
                parts.Fire = fire;
                parts.Cold = cold;
                parts.Lightning = lightning;
                entry.Source = parts;
            }
            else entry.Source = source;
            entry.Rate = next;
            entry.Element = element;
        }
        else
        {
            if (index < 0) return;
            // Reuse freed slots in dictionary order so floating-point sums coincide after a removal and re-add.
            ref var removed = ref entries[index];
            if (removed.Source is Mixed parts) parts.Source = null;
            else removed.Source = null;
            removed.Rate = default;
            removed.Element = Element.Untyped;
            removed.NextFree = free;
            free = index;
        }
        double physical = 0, elemental = 0, other = 0, rawChaos = 0;
        for (int i = 0; i < used; i++)
        {
            ref readonly var entry = ref entries[i].Rate;
            if (entries[i].Element != Element.Untyped) typedChaos += entry.Other;
            physical += entry.Physical;
            elemental += entry.Elemental;
            other += entry.Other;
            rawChaos += entry.RawChaos;
        }
        elemental *= elementalFactor;
        other += typedChaos * (chaosFactor - 1);
        Physical = physical;
        Elemental = elemental;
        Other = other;
        RawChaos = rawChaos;
    }

    /// <summary>Copies the known rates by damage type. Legacy elemental and other shares have no specified type.</summary>
    public void GetTypedRates(Span<double> rates)
    {
        rates.Clear();
        rates[(int)DamageType.Physical] = Physical;
        for (int i = 0; i < used; i++)
        {
            ref readonly var entry = ref entries[i];
            if (entry.Element == Element.Untyped) continue;
            rates[(int)DamageType.Chaos] += entry.Rate.Other;
            switch (entry.Element)
            {
                case Element.Fire: rates[(int)DamageType.Fire] += entry.Rate.Elemental; break;
                case Element.Cold: rates[(int)DamageType.Cold] += entry.Rate.Elemental; break;
                case Element.Lightning: rates[(int)DamageType.Lightning] += entry.Rate.Elemental; break;
                case Element.Mixed:
                    var mix = (Mixed)entry.Source!;
                    rates[(int)DamageType.Fire] += mix.Fire;
                    rates[(int)DamageType.Cold] += mix.Cold;
                    rates[(int)DamageType.Lightning] += mix.Lightning;
                    break;
            }
        }
        rates[(int)DamageType.Fire] *= elementalFactor;
        rates[(int)DamageType.Cold] *= elementalFactor;
        rates[(int)DamageType.Lightning] *= elementalFactor;
        rates[(int)DamageType.Chaos] *= chaosFactor;
    }
}
