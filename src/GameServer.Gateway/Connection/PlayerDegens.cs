using GameServer.Core.World;

/// <summary>
/// The player's degeneration by source, points a second (Player.Degens). Each source sets its own share under its
/// own key and sets 0 when it ends, so one source ending does not cancel another's (a trial's hot plate and a roomba, a
/// Brine King tide and a ground). The total is what the player's recovery deals.
/// </summary>
public sealed class PlayerDegens
{
    readonly record struct Share(double Physical, double Elemental, double Other,
        double Fire = 0, double Cold = 0, double Lightning = 0, double Chaos = 0)
    {
        public double Total => Physical + Elemental + Other;
    }
    readonly Dictionary<object, Share> shares = new(ReferenceEqualityComparer.Instance);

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
            DamageType.Fire => new Share(0, rate, 0, Fire: rate),
            DamageType.Cold => new Share(0, rate, 0, Cold: rate),
            DamageType.Lightning => new Share(0, rate, 0, Lightning: rate),
            DamageType.Chaos => new Share(0, 0, rate, Chaos: rate),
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
        Set(source, new Share(Math.Max(0, physical), fire + cold + lightning, chaos, fire, cold, lightning, chaos));
    }

    /// <summary>Copies the known rates by damage type. The older aggregate setter supplies no type for its elemental and other rates.</summary>
    public void GetTypedRates(Span<double> rates)
    {
        rates.Clear();
        rates[(int)DamageType.Physical] = Physical;
        foreach (var share in shares.Values)
        {
            rates[(int)DamageType.Fire] += share.Fire;
            rates[(int)DamageType.Cold] += share.Cold;
            rates[(int)DamageType.Lightning] += share.Lightning;
            rates[(int)DamageType.Chaos] += share.Chaos;
        }
    }

    void Set(object source, Share next)
    {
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
