using GameServer.Core.World;

/// <summary>
/// The player's degeneration by source, points a second (Player.Degens). Each source sets its own share under its
/// own key and sets 0 when it ends, so one source ending does not cancel another's (a trial's hot plate and a roomba, a
/// Brine King tide and a ground). The total is what the player's recovery deals.
/// </summary>
public sealed class PlayerDegens
{
    // Most sources have a single element. Only a source combining several needs a separate breakdown.
    enum Elements : byte { Untyped, None, Fire, Cold, Lightning, Mixed }
    readonly record struct Share(double Physical, double Elemental, double Other, Elements Elements = Elements.Untyped)
    {
        public double Total => Physical + Elemental + Other;
    }
    readonly Dictionary<object, Share> shares = new(ReferenceEqualityComparer.Instance);
    Dictionary<object, (double Fire, double Cold, double Lightning)>? mixedElements;

    /// <summary>All the shares together.</summary>
    public double Total => Physical + Elemental + Other;
    public double Physical { get; private set; }
    public double Elemental { get; private set; }
    public double Other { get; private set; }

    /// <summary>One source's share; setting 0 (or less) removes it.</summary>
    public double this[object source]
    {
        get => shares.GetValueOrDefault(source).Total;
        set => Set(source, 0, 0, value);
    }

    public void Set(object source, DamageType type, double perSecond)
    {
        double rate = Math.Max(0, perSecond);
        if ((uint)type > (uint)DamageType.Chaos) return;
        Set(source, type switch
        {
            DamageType.Physical => new Share(rate, 0, 0),
            DamageType.Fire => new Share(0, rate, 0, Elements.Fire),
            DamageType.Cold => new Share(0, rate, 0, Elements.Cold),
            DamageType.Lightning => new Share(0, rate, 0, Elements.Lightning),
            DamageType.Chaos => new Share(0, 0, rate, Elements.None),
            _ => default,
        });
    }

    public void Set(object source, double physical, double elemental, double other) =>
        Set(source, new Share(Math.Max(0, physical), Math.Max(0, elemental), Math.Max(0, other)));

    public void Set(object source, double physical, double fire, double cold, double lightning, double chaos)
    {
        fire = Math.Max(0, fire);
        cold = Math.Max(0, cold);
        lightning = Math.Max(0, lightning);
        chaos = Math.Max(0, chaos);
        var elements = fire > 0 ? Elements.Fire : cold > 0 ? Elements.Cold : lightning > 0 ? Elements.Lightning : Elements.None;
        if ((fire > 0 && (cold > 0 || lightning > 0)) || (cold > 0 && lightning > 0))
        {
            elements = Elements.Mixed;
            (mixedElements ??= new(ReferenceEqualityComparer.Instance))[source] = (fire, cold, lightning);
        }
        Set(source, new Share(Math.Max(0, physical), fire + cold + lightning, chaos, elements));
    }

    /// <summary>Copies the known rates by damage type. The older aggregate setter supplies no type for its elemental and other rates.</summary>
    public void GetTypedRates(Span<double> rates)
    {
        rates.Clear();
        rates[(int)DamageType.Physical] = Physical;
        foreach (var (source, share) in shares)
        {
            if (share.Elements == Elements.Untyped) continue;
            rates[(int)DamageType.Chaos] += share.Other;
            switch (share.Elements)
            {
                case Elements.Fire: rates[(int)DamageType.Fire] += share.Elemental; break;
                case Elements.Cold: rates[(int)DamageType.Cold] += share.Elemental; break;
                case Elements.Lightning: rates[(int)DamageType.Lightning] += share.Elemental; break;
                case Elements.Mixed:
                    var parts = mixedElements![source];
                    rates[(int)DamageType.Fire] += parts.Fire;
                    rates[(int)DamageType.Cold] += parts.Cold;
                    rates[(int)DamageType.Lightning] += parts.Lightning;
                    break;
            }
        }
    }

    void Set(object source, Share next)
    {
        if (next.Elements != Elements.Mixed) mixedElements?.Remove(source);
        if (next.Total > 0) shares[source] = next;
        else shares.Remove(source);
        Physical = Elemental = Other = 0;
        foreach (var share in shares.Values)
        {
            Physical += share.Physical;
            Elemental += share.Elemental;
            Other += share.Other;
        }
    }
}
