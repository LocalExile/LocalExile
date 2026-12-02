using GameServer.Core.World;

/// <summary>
/// The player's degeneration by source, points a second (Player.Degens). Each source sets its own share under its
/// own key and sets 0 when it ends, so one source ending does not cancel another's (a trial's hot plate and a roomba, a
/// Brine King tide and a ground). The total is what the player's recovery deals.
/// </summary>
public sealed class PlayerDegens
{
    // A single-type source shares an immutable unit rate. A source combining several nonphysical rates owns
    // one reusable breakdown. Keeping the multiplier on the share leaves common dictionary entries at 24 bytes.
    sealed class Rates(bool mixed = false)
    {
        public readonly bool Mixed = mixed;
        public double Elemental, Other, Fire, Cold, Lightning, Chaos;
    }

    static readonly Rates Fire = new() { Elemental = 1, Fire = 1 };
    static readonly Rates Cold = new() { Elemental = 1, Cold = 1 };
    static readonly Rates Lightning = new() { Elemental = 1, Lightning = 1 };
    static readonly Rates Chaos = new() { Other = 1, Chaos = 1 };
    static readonly Rates UntypedElemental = new() { Elemental = 1 };
    static readonly Rates UntypedOther = new() { Other = 1 };

    readonly record struct Share(double Physical, double Scale, Rates Rates)
    {
        // Zero times an infinite public input is still an absent share.
        public double Amount(double rate) => rate == 0 ? 0 : Scale * rate;
        public double Total => Physical + Amount(Rates.Elemental) + Amount(Rates.Other);

        public void AddTyped(Span<double> totals)
        {
            totals[(int)DamageType.Fire] += Amount(Rates.Fire);
            totals[(int)DamageType.Cold] += Amount(Rates.Cold);
            totals[(int)DamageType.Lightning] += Amount(Rates.Lightning);
            totals[(int)DamageType.Chaos] += Amount(Rates.Chaos);
        }
    }

    sealed class Single(object source, Share value)
    {
        public readonly object Source = source;
        public Share Value = value;
    }

    // The usual zero or one ground needs no dictionary. Promote once when independent sources overlap.
    object? sources; // null, Single, or Dictionary<object, Share>

    bool TryGetShare(object source, out Share value)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (sources is Dictionary<object, Share> all) return all.TryGetValue(source, out value);
        if (sources is Single single && ReferenceEquals(single.Source, source)) { value = single.Value; return true; }
        value = default;
        return false;
    }

    /// <summary>All the shares together.</summary>
    public double Total => Physical + Elemental + Other;
    public double Physical { get; private set; }
    public double Elemental { get; private set; }
    public double Other { get; private set; }

    /// <summary>One source's share; setting 0 (or less) removes it.</summary>
    public double this[object source]
    {
        get => TryGetShare(source, out var share) ? share.Total : 0;
        set => Set(source, new Share(0, Math.Max(0, value), UntypedOther));
    }

    public void Set(object source, DamageType type, double perSecond)
    {
        double rate = Math.Max(0, perSecond);
        switch (type)
        {
            case DamageType.Physical: Set(source, new Share(rate, 0, UntypedOther)); break;
            case DamageType.Fire: Set(source, new Share(0, rate, Fire)); break;
            case DamageType.Cold: Set(source, new Share(0, rate, Cold)); break;
            case DamageType.Lightning: Set(source, new Share(0, rate, Lightning)); break;
            case DamageType.Chaos: Set(source, new Share(0, rate, Chaos)); break;
        }
    }

    public void Set(object source, double physical, double elemental, double other)
    {
        physical = Math.Max(0, physical);
        elemental = Math.Max(0, elemental);
        other = Math.Max(0, other);
        if (elemental == 0) Set(source, new Share(physical, other, UntypedOther));
        else if (other == 0) Set(source, new Share(physical, elemental, UntypedElemental));
        else SetMixed(source, physical, elemental, other, 0, 0, 0, 0);
    }

    public void Set(object source, double physical, double fire, double cold, double lightning, double chaos)
    {
        physical = Math.Max(0, physical);
        fire = Math.Max(0, fire);
        cold = Math.Max(0, cold);
        lightning = Math.Max(0, lightning);
        chaos = Math.Max(0, chaos);
        if (fire == 0 && cold == 0 && lightning == 0) Set(source, new Share(physical, chaos, Chaos));
        else if (cold == 0 && lightning == 0 && chaos == 0) Set(source, new Share(physical, fire, Fire));
        else if (fire == 0 && lightning == 0 && chaos == 0) Set(source, new Share(physical, cold, Cold));
        else if (fire == 0 && cold == 0 && chaos == 0) Set(source, new Share(physical, lightning, Lightning));
        else SetMixed(source, physical, fire + cold + lightning, chaos, fire, cold, lightning, chaos);
    }

    void SetMixed(object source, double physical, double elemental, double other, double fire, double cold,
        double lightning, double chaos)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!(physical + elemental + other > 0)) { Set(source, new Share(0, 0, UntypedOther)); return; }
        var single = sources as Single;
        bool same = single is not null && ReferenceEquals(single.Source, source);
        var previous = same ? single!.Value.Rates :
            sources is Dictionary<object, Share> all && all.TryGetValue(source, out var old) ? old.Rates : null;
        var parts = previous is { Mixed: true } ? previous : new Rates(mixed: true);
        parts.Elemental = elemental;
        parts.Other = other;
        parts.Fire = fire;
        parts.Cold = cold;
        parts.Lightning = lightning;
        parts.Chaos = chaos;
        var next = new Share(physical, 1, parts);
        if (same)
        {
            single!.Value = next;
            Physical = physical;
            Elemental = elemental;
            Other = other;
        }
        else Set(source, next);
    }

    /// <summary>Copies the known rates by damage type. Legacy elemental and other shares have no specified type.</summary>
    public void GetTypedRates(Span<double> rates)
    {
        rates.Clear();
        rates[(int)DamageType.Physical] = Physical;
        if (sources is Single single) single.Value.AddTyped(rates);
        else if (sources is Dictionary<object, Share> all)
            foreach (var entry in all) entry.Value.AddTyped(rates);
    }

    void Set(object source, Share next)
    {
        ArgumentNullException.ThrowIfNull(source);
        double elemental = next.Amount(next.Rates.Elemental), other = next.Amount(next.Rates.Other);
        bool active = next.Physical + elemental + other > 0;
        if (sources is not Dictionary<object, Share> all)
        {
            var single = (Single?)sources;
            if (single is null || ReferenceEquals(single.Source, source))
            {
                if (!active) sources = null;
                else if (single is null) sources = new Single(source, next);
                else single.Value = next;
                Physical = active ? next.Physical : 0;
                Elemental = active ? elemental : 0;
                Other = active ? other : 0;
                return;
            }
            if (!active) return;
            all = new(ReferenceEqualityComparer.Instance) { [single.Source] = single.Value };
            sources = all;
        }
        if (active) all[source] = next;
        else all.Remove(source);
        Physical = Elemental = Other = 0;
        foreach (var entry in all)
        {
            var share = entry.Value;
            Physical += share.Physical;
            Elemental += share.Amount(share.Rates.Elemental);
            Other += share.Amount(share.Rates.Other);
        }
    }
}
