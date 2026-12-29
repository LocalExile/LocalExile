using GameServer.Core.World;

/// <summary>
/// The damaging ailments other objects have put on the player. Every accepted bleed is retained so a weaker
/// bleed can continue after a stronger one expires; only the strongest active bleed deals damage. Poison stacks
/// expire independently. Resource damage is advanced only by the player recovery owner in the area's frame.
/// </summary>
public sealed class IncomingDamagingAilments
{
    public readonly record struct State(bool Bleeding, double BleedUntil, int Poisons, double PoisonUntil,
        long BleedRevision, long PoisonRevision);

    // When a cleanse precedes settlement, retain the natural deadline for movement-based expiry.
    readonly record struct Bleed(double From, double Until, double DamagePerSecond, uint? Source, bool Reflected,
        double? NaturalUntil = null);
    readonly record struct Poison(double From, double Until, double DamagePerSecond, uint? Source, bool Reflected, int? SourceCategory);

    readonly List<Bleed> bleeds = [];
    readonly List<Poison> poisons = [];
    double bleedFraction, poisonFraction, bleedTakenFraction, poisonTakenFraction;
    double bleedProtectedUntil = double.NegativeInfinity, poisonProtectedUntil = double.NegativeInfinity;
    double last = double.NegativeInfinity;
    double expiryRate = 1, poisonExpiryRate = 1;
    double latestBleedStart = double.NegativeInfinity, latestPoisonStart = double.NegativeInfinity;
    public double LatestStart => LatestDamageStart(poisonCanDamage: true);

    public double LatestDamageStart(bool poisonCanDamage) =>
        poisonCanDamage ? Math.Max(latestBleedStart, latestPoisonStart) : latestBleedStart;
    /// <summary>The mitigated bleed amount passed to the non-chaos resource route in the last Advance. A chaos-converted bleed joins poison.</summary>
    public int LastBleedTaken { get; private set; }
    long bleedRevision, poisonRevision;
    // Per-type resource rounding must survive additional stacks but not a fresh application after a clear.
    public long BleedSeries { get; private set; }
    public long PoisonSeries { get; private set; }

    public bool Bleeding(double now)
    {
        for (int i = 0; i < bleeds.Count; i++)
            if (Active(bleeds[i].From, bleeds[i].Until, now)) return true;
        return false;
    }

    public int PoisonStacks(double now)
    {
        int count = 0;
        for (int i = 0; i < poisons.Count; i++)
            if (Active(poisons[i].From, poisons[i].Until, now)) count++;
        return count;
    }

    public double BleedPerSecond(double now) => StrongestRawBleed(now).PerSecond;

    /// <summary>Whether the active bleed shown by <see cref="BleedPerSecond"/> was reflected. Ties use the
    /// first active application. Source and movement modifiers can make a different bleed deal damage.
    /// Read on the area frame while the bleed is active. Expiry and clearing discard this information.</summary>
    public bool BleedingReflected(double now) => StrongestRawBleed(now).Reflected;

    (double PerSecond, bool Reflected) StrongestRawBleed(double now)
    {
        double best = 0;
        bool reflected = false;
        foreach (var bleed in bleeds)
            if (Active(bleed.From, bleed.Until, now) && bleed.DamagePerSecond > best)
                (best, reflected) = (bleed.DamagePerSecond, bleed.Reflected);
        return (best, reflected);
    }

    public double PoisonPerSecond(double now)
    {
        double sum = 0;
        for (int i = 0; i < poisons.Count; i++)
            if (Active(poisons[i].From, poisons[i].Until, now)) sum += poisons[i].DamagePerSecond;
        return sum;
    }

    /// <summary>How many active stacks in <see cref="PoisonStacks"/> came from the player's own reflected hits.
    /// Read on the area frame. Stacks can expire before the damage callback for their last tick.</summary>
    public int ReflectedPoisonStacks(double now)
    {
        int count = 0;
        for (int i = 0; i < poisons.Count; i++)
            if (poisons[i].Reflected && Active(poisons[i].From, poisons[i].Until, now)) count++;
        return count;
    }

    public double StrongestPoisonPerSecond(double now)
    {
        double best = 0;
        for (int i = 0; i < poisons.Count; i++)
            if (Active(poisons[i].From, poisons[i].Until, now)) best = Math.Max(best, poisons[i].DamagePerSecond);
        return best;
    }

    public double BleedingUntil(double now)
    {
        double until = double.NegativeInfinity;
        for (int i = 0; i < bleeds.Count; i++)
            if (Active(bleeds[i].From, bleeds[i].Until, now)) until = Math.Max(until, bleeds[i].Until);
        return until;
    }

    public double PoisonUntil(double now)
    {
        double until = double.NegativeInfinity;
        for (int i = 0; i < poisons.Count; i++)
            if (Active(poisons[i].From, poisons[i].Until, now)) until = Math.Max(until, poisons[i].Until);
        return until;
    }
    public double RemainingPoisonDamage(double now) =>
        poisons.Where(p => Active(p.From, p.Until, now)).Sum(p => p.DamagePerSecond * (p.Until - now) * poisonExpiryRate);
    public bool Idle => bleeds.Count == 0 && poisons.Count == 0;
    public double OldestUnsettledTime
    {
        get
        {
            if (Idle) return double.PositiveInfinity;
            double earliest = double.PositiveInfinity;
            for (int i = 0; i < bleeds.Count; i++) earliest = Math.Min(earliest, bleeds[i].From);
            for (int i = 0; i < poisons.Count; i++) earliest = Math.Min(earliest, poisons[i].From);
            return Math.Max(last, earliest);
        }
    }

    /// <summary>A bleed or poison was added or removed (the stats and presentation that show them follow).</summary>
    public Action? Changed;

    public void SetExpiryRate(double now, Func<uint, int> victim)
    {
        double rate = RecipientEffectTime.Rate(2, victim);
        double poisonRate = RecipientEffectTime.Rate(2, victim, temporalChains: false,
            additionalPercent: victim(Stat.PoisonTimePassedPlusPct));
        if (rate == expiryRate && poisonRate == poisonExpiryRate) return;

        bool changed = false;
        for (int i = 0; i < bleeds.Count; i++)
        {
            var bleed = bleeds[i];
            if (rate == expiryRate || bleed.Until <= now) continue;
            bleeds[i] = bleed with { Until = RecipientEffectTime.RetimedDeadline(bleed.Until, Math.Max(bleed.From, now), expiryRate, rate) };
            bleedRevision++;
            changed = true;
        }
        for (int i = 0; i < poisons.Count; i++)
        {
            var poison = poisons[i];
            if (poisonRate == poisonExpiryRate || poison.Until <= now) continue;
            poisons[i] = poison with { Until = RecipientEffectTime.RetimedDeadline(poison.Until, Math.Max(poison.From, now), poisonExpiryRate, poisonRate) };
            poisonRevision++;
            changed = true;
        }
        expiryRate = rate;
        poisonExpiryRate = poisonRate;
        if (changed) Changed?.Invoke();
    }

    /// <summary>When a bleed or poison next starts or ends after <paramref name="now"/>; null without one.</summary>
    public double? NextChangeAt(double now)
    {
        double next = double.PositiveInfinity;
        foreach (var b in bleeds) next = Math.Min(next, Next(b.From, b.Until));
        foreach (var p in poisons) next = Math.Min(next, Next(p.From, p.Until));
        return double.IsFinite(next) ? next : null;
        double Next(double from, double until) =>
            from > now + TimeEpsilon ? from : until > now + TimeEpsilon ? until : double.PositiveInfinity;
    }

    public State Snapshot(double now) =>
        new(Bleeding(now), BleedingUntil(now), PoisonStacks(now), PoisonUntil(now), bleedRevision, poisonRevision);

    /// <summary>
    /// Adds an accepted bleed. Weak and equal instances are retained: they are candidates once stronger
    /// instances expire. <paramref name="source"/> names the accepted contact. <paramref name="reflected"/> is
    /// provenance only: removing the source that admitted it does not remove an instance already on the victim.
    /// </summary>
    static readonly string[] s_incomingAilmentEffectiveSecondsInputs = ["seconds", "self_dur", "dur_factor", "reflected"];
    static readonly string[] s_incomingAilmentBleedUntilInputs = ["now", "seconds"];
    static readonly string[] s_incomingAilmentProtectedUntilInputs = ["current_until", "now", "seconds"];
    static readonly string[] s_selfDamagingAilmentDurationFactorInputs = ["increased", "final_pct", "combined_final_pct", "pantheon_final"];

    public bool ApplyBleed(double now, double perSecond, double seconds, uint? source = null, bool reflected = false,
        Func<uint, int>? victim = null, double durationFactor = 1)
    {
        if (now < bleedProtectedUntil || victim is not null && PreventsBleeding(victim)) return false;
        if (!(perSecond > 0) || !(seconds > 0)) return false;
        bool hasOverrides = Quantities.HasOverrides;
        double rawSeconds = seconds;
        double selfDur = reflected ? 1 : SelfDuration(victim, bleed: true);
        seconds = rawSeconds * selfDur * (reflected ? 1 : durationFactor);
        if (hasOverrides)
            seconds = Quantities.OfDouble("incoming_ailment_effective_seconds", seconds, s_incomingAilmentEffectiveSecondsInputs,
                [rawSeconds, selfDur, durationFactor, reflected ? 1 : 0]);
        if (!(seconds > 0)) return false;
        if (victim is not null) SetExpiryRate(now, victim);
        double until = now + seconds / expiryRate;
        if (hasOverrides)
            until = Quantities.OfDouble("incoming_ailment_bleed_until", until, s_incomingAilmentBleedUntilInputs, [now, seconds / expiryRate]);
        if (!Bleeding(now)) BleedSeries++;
        bleeds.Add(new(now, until, perSecond, source, reflected));
        latestBleedStart = now;
        bleedRevision++;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Adds one independently expiring poison stack.</summary>
    public bool ApplyPoison(double now, double perSecond, double seconds, uint? source = null, bool reflected = false,
        Func<uint, int>? victim = null, double durationFactor = 1) =>
        ApplyPoison(now, perSecond, seconds, source, reflected, victim, durationFactor, null);

    /// <summary>Adds one independently expiring poison stack, retaining the inflicting monster category when known.</summary>
    public bool ApplyPoison(double now, double perSecond, double seconds, uint? source, bool reflected,
        Func<uint, int>? victim, double durationFactor, int? sourceCategory)
    {
        if (now < poisonProtectedUntil || victim is not null && PreventsPoison(victim)) return false;
        if (!(perSecond > 0) || !(seconds > 0)) return false;
        if (victim is not null && victim(Stat.CannotBePoisonedIfXPoisonsOnYou) is int poisonCap and > 0
            && PoisonStacks(now) >= poisonCap) return false;
        bool hasOverrides = Quantities.HasOverrides;
        double rawSeconds = seconds;
        double selfDur = reflected ? 1 : SelfDuration(victim, bleed: false);
        seconds = rawSeconds * selfDur * (reflected ? 1 : durationFactor);
        if (hasOverrides)
            seconds = Quantities.OfDouble("incoming_ailment_effective_seconds", seconds, s_incomingAilmentEffectiveSecondsInputs,
                [rawSeconds, selfDur, durationFactor, reflected ? 1 : 0]);
        if (!(seconds > 0)) return false;
        if (victim is not null) SetExpiryRate(now, victim);
        double until = now + seconds / poisonExpiryRate;
        if (hasOverrides)
            until = Quantities.OfDouble("incoming_ailment_bleed_until", until, s_incomingAilmentBleedUntilInputs, [now, seconds / poisonExpiryRate]);
        if (PoisonStacks(now) == 0) PoisonSeries++;
        poisons.Add(new(now, until, perSecond, source, reflected, sourceCategory));
        latestPoisonStart = now;
        poisonRevision++;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Removes states rejected by current immunity without changing the order of accepted instances. Reflection
    /// grants do not own admitted ailments: losing the jewel stops future reflection, not an existing bleed or poison.
    /// Returns whether any instance was removed.
    /// </summary>
    public bool Reconcile(Func<uint, int> get)
    {
        int before = bleeds.Count + poisons.Count;
        if (PreventsBleeding(get))
        {
            RemoveBleeds(_ => true);
            bleedTakenFraction = 0;
        }
        if (PreventsPoison(get))
        {
            RemovePoisons(_ => true);
            poisonTakenFraction = 0;
        }
        return bleeds.Count + poisons.Count != before;
    }

    /// <summary>
    /// A paid recovery flask's conditional bleed suffix: when used while bleeding, remove the accepted bleed and
    /// protect against new bleeding for its extracted duration. With no current bleed the suffix does nothing.
    /// </summary>
    public bool RemoveOrProtectBleeding(double now, double seconds)
    {
        if (!Bleeding(now)) return false;
        for (int i = 0; i < bleeds.Count; i++)
            if (Active(bleeds[i].From, bleeds[i].Until, now))
                EndBleed(i, now);
        bleedRevision++;
        if (seconds > 0)
        {
            double nextUntil = Math.Max(bleedProtectedUntil, now + seconds);
            bleedProtectedUntil = !Quantities.HasOverrides ? nextUntil
                : Quantities.OfDouble("incoming_ailment_protected_until", nextUntil, s_incomingAilmentProtectedUntilInputs,
                    [bleedProtectedUntil, now, seconds]);
        }
        Changed?.Invoke();
        return true;
    }

    void EndBleed(int index, double now)
    {
        var bleed = bleeds[index];
        bleeds[index] = bleed with { NaturalUntil = bleed.NaturalUntil ?? bleed.Until, Until = now };
    }

    public int ActiveDamagingAilments(double now) =>
        bleeds.Count(b => Active(b.From, b.Until, now)) + PoisonStacks(now);

    // Keep the settled part of the effect so the recovery owner can still account for damage before the cleanse.
    public void EndDamagingAilment(double now, int index)
    {
        for (int i = 0; i < bleeds.Count; i++)
        {
            var bleed = bleeds[i];
            if (!Active(bleed.From, bleed.Until, now) || index-- != 0) continue;
            EndBleed(i, now);
            bleedRevision++;
            Changed?.Invoke();
            return;
        }
        for (int i = 0; i < poisons.Count; i++)
        {
            var poison = poisons[i];
            if (!Active(poison.From, poison.Until, now) || index-- != 0) continue;
            poisons[i] = poison with { Until = now };
            poisonRevision++;
            Changed?.Invoke();
            return;
        }
    }

    /// <summary>The poison counterpart of <see cref="RemoveOrProtectBleeding"/>.</summary>
    public bool RemoveOrProtectPoison(double now, double seconds)
    {
        if (PoisonStacks(now) == 0) return false;
        for (int i = 0; i < poisons.Count; i++)
            if (Active(poisons[i].From, poisons[i].Until, now))
                poisons[i] = poisons[i] with { Until = now };
        poisonRevision++;
        if (seconds > 0)
        {
            double nextUntil = Math.Max(poisonProtectedUntil, now + seconds);
            poisonProtectedUntil = !Quantities.HasOverrides ? nextUntil
                : Quantities.OfDouble("incoming_ailment_protected_until", nextUntil, s_incomingAilmentProtectedUntilInputs,
                    [poisonProtectedUntil, now, seconds]);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Advances both ailments over the exact unused game-time interval. Every instance start and expiry
    /// partitions the interval; the strongest bleed active on each partition contributes, while every active
    /// poison contributes. Expiry and carry are settled even when the victim is immune or unaffected. No Ward
    /// is involved: bleeding uses physical ES routing and poison is Chaos damage.
    /// </summary>
    // Keep the 18- and 21-argument signatures for binary compatibility with precompiled mods.
    public int Advance(double from, double until, CharacterStats.Pools pools, EnergyShield shield,
        Func<uint, int> get, int bleedResistance, int bleedMaxResistance, int poisonResistance,
        int poisonMaxResistance, bool immune, bool physicalImmune, bool chaosImmune,
        Func<double, double, double> movingSeconds,
        ref double nonChaosBypassCarry, ref double chaosBypassCarry, double dotTakenFactor,
        Func<int, double, int>? damageChaos, bool inCausticCloud) =>
        Advance(from, until, pools, shield, get, bleedResistance, bleedMaxResistance, poisonResistance, poisonMaxResistance,
            immune, physicalImmune, chaosImmune, movingSeconds, ref nonChaosBypassCarry, ref chaosBypassCarry,
            default, dotTakenFactor, damageChaos, inCausticCloud, null, 1, null);

    public int Advance(double from, double until, CharacterStats.Pools pools, EnergyShield shield,
        Func<uint, int> get, int bleedResistance, int bleedMaxResistance, int poisonResistance,
        int poisonMaxResistance, bool immune, bool physicalImmune, bool chaosImmune,
        Func<double, double, double> movingSeconds,
        ref double nonChaosBypassCarry, ref double chaosBypassCarry, double dotTakenFactor = 1,
        Func<int, double, int>? damageChaos = null, bool inCausticCloud = false,
        Func<int, double, int>? damageBleed = null) =>
        Advance(from, until, pools, shield, get, bleedResistance, bleedMaxResistance, poisonResistance, poisonMaxResistance,
            immune, physicalImmune, chaosImmune, movingSeconds, ref nonChaosBypassCarry, ref chaosBypassCarry,
            default, dotTakenFactor, damageChaos, inCausticCloud, null, 1, damageBleed);

    public int Advance(double from, double until, CharacterStats.Pools pools, EnergyShield shield,
        Func<uint, int> get, int bleedResistance, int bleedMaxResistance, int poisonResistance,
        int poisonMaxResistance, bool immune, bool physicalImmune, bool chaosImmune,
        Func<double, double, double> movingSeconds, ref double nonChaosBypassCarry, ref double chaosBypassCarry,
        DamageTakenWindow physicalDamageTime, double dotTakenFactor,
        Func<int, double, int>? damageChaos, bool inCausticCloud,
        Action<int, double>? observeBleed, double physicalTakenFactor) =>
        Advance(from, until, pools, shield, get, bleedResistance, bleedMaxResistance, poisonResistance, poisonMaxResistance,
            immune, physicalImmune, chaosImmune, movingSeconds, ref nonChaosBypassCarry, ref chaosBypassCarry,
            physicalDamageTime, dotTakenFactor, damageChaos, inCausticCloud, observeBleed, physicalTakenFactor, null);

    public int Advance(double from, double until, CharacterStats.Pools pools, EnergyShield shield,
        Func<uint, int> get, int bleedResistance, int bleedMaxResistance, int poisonResistance,
        int poisonMaxResistance, bool immune, bool physicalImmune, bool chaosImmune,
        Func<double, double, double> movingSeconds, ref double nonChaosBypassCarry, ref double chaosBypassCarry,
        DamageTakenWindow physicalDamageTime, double dotTakenFactor = 1,
        Func<int, double, int>? damageChaos = null, bool inCausticCloud = false,
        Action<int, double>? observeBleed = null, double physicalTakenFactor = 1,
        Func<int, double, int>? damageBleed = null) =>
        Advance(from, until, pools, shield, get, bleedResistance, bleedMaxResistance, poisonResistance, poisonMaxResistance,
            immune, physicalImmune, chaosImmune, movingSeconds, ref nonChaosBypassCarry, ref chaosBypassCarry,
            physicalDamageTime, dotTakenFactor, damageChaos, inCausticCloud, observeBleed, physicalTakenFactor,
            damageBleed, null, null);

    public int Advance(double from, double until, CharacterStats.Pools pools, EnergyShield shield,
        Func<uint, int> get, int bleedResistance, int bleedMaxResistance, int poisonResistance,
        int poisonMaxResistance, bool immune, bool physicalImmune, bool chaosImmune,
        Func<double, double, double> movingSeconds, ref double nonChaosBypassCarry, ref double chaosBypassCarry,
        DamageTakenWindow physicalDamageTime, double dotTakenFactor,
        Func<int, double, int>? damageChaos, bool inCausticCloud,
        Action<int, double>? observeBleed, double physicalTakenFactor,
        Func<int, double, int>? damageBleed,
        Func<uint, double, double>? sourceFactor,
        Func<uint, double, double, IEnumerable<double>>? sourceBoundaries,
        Func<uint, double, int>? sourceIncreased = null) =>
        Advance(from, until, pools, shield, get, bleedResistance, bleedMaxResistance, poisonResistance, poisonMaxResistance,
            immune, physicalImmune, chaosImmune, movingSeconds, ref nonChaosBypassCarry, ref chaosBypassCarry,
            physicalDamageTime, dotTakenFactor, damageChaos, inCausticCloud, observeBleed, physicalTakenFactor,
            damageBleed, sourceFactor, sourceBoundaries, sourceIncreased, null, null);

    public int Advance(double from, double until, CharacterStats.Pools pools, EnergyShield shield,
        Func<uint, int> get, int bleedResistance, int bleedMaxResistance, int poisonResistance,
        int poisonMaxResistance, bool immune, bool physicalImmune, bool chaosImmune,
        Func<double, double, double> movingSeconds, ref double nonChaosBypassCarry, ref double chaosBypassCarry,
        DamageTakenWindow physicalDamageTime, double dotTakenFactor,
        Func<int, double, int>? damageChaos, bool inCausticCloud,
        Action<int, double>? observeBleed, double physicalTakenFactor,
        Func<int, double, int>? damageBleed,
        Func<uint, double, double>? sourceFactor,
        Func<uint, double, double, IEnumerable<double>>? sourceBoundaries,
        Func<uint, double, int>? sourceIncreased,
        ShiftedDamage? shiftedPhysical, ShiftedDamage? shiftedChaos) =>
        Advance(from, until, pools, shield, get, bleedResistance, bleedMaxResistance, poisonResistance, poisonMaxResistance,
            immune, physicalImmune, chaosImmune, movingSeconds, ref nonChaosBypassCarry, ref chaosBypassCarry,
            physicalDamageTime, dotTakenFactor, damageChaos, inCausticCloud, observeBleed, physicalTakenFactor,
            damageBleed, sourceFactor, sourceBoundaries, sourceIncreased, shiftedPhysical, shiftedChaos, null);

    public int Advance(double from, double until, CharacterStats.Pools pools, EnergyShield shield,
        Func<uint, int> get, int bleedResistance, int bleedMaxResistance, int poisonResistance,
        int poisonMaxResistance, bool immune, bool physicalImmune, bool chaosImmune,
        Func<double, double, double> movingSeconds, ref double nonChaosBypassCarry, ref double chaosBypassCarry,
        DamageTakenWindow physicalDamageTime, double dotTakenFactor,
        Func<int, double, int>? damageChaos, bool inCausticCloud,
        Action<int, double>? observeBleed, double physicalTakenFactor,
        Func<int, double, int>? damageBleed,
        Func<uint, double, double>? sourceFactor,
        Func<uint, double, double, IEnumerable<double>>? sourceBoundaries,
        Func<uint, double, int>? sourceIncreased,
        ShiftedDamage? shiftedPhysical, ShiftedDamage? shiftedChaos, Func<int?, double>? poisonSourceFactor)
    {
        LastBleedTaken = 0;
        Reconcile(get);
        from = Math.Max(from, last);
        Prune(from);
        if (!(until > from))
        {
            if (until > last) last = until;
            return 0;
        }

        if (bleeds.Count > 0 && get(Stat.BleedingOnSelfExpireSpeedPlusPctWhileMoving) is int expireWhileMoving and not 0)
            AdjustBleedExpiry(from, until, Math.Max(-1d, expireWhileMoving / 100d), movingSeconds);

        bool chaosBleed = get(Stat.BleedingDamageOnSelfConvertedToChaos) != 0;
        int chaosTaken = IncomingResourceDefences.ChaosOverTimeIncreasedPct(get, inCausticCloud);
        var shiftedBleed = chaosBleed ? shiftedChaos : shiftedPhysical;
        int bleedTaken = chaosBleed ? chaosTaken : ActorScale.Saturate((long)get(Stat.PhysicalDamageTakenPlusPct)
            + get(Stat.BasePhysicalDamageOverTimeTakenPlusPct) + get(Stat.PhysicalDamageOverTimeTakenPlusPct));
        int movingTaken = bleedTaken + (chaosBleed ? 0 : get(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving));
        long common = (long)get(Stat.BaseDamageTakenPlusPct) + get(Stat.DegenEffectPlusPct)
            + IncomingResourceDefences.IncreasedWhileLeeching(get);
        double movingBleed = 0;
        bool unaffectedBleed = get(Stat.VirtualUnaffectedByBleeding) != 0
            || get(Stat.BaseUnaffectedByBleeding) != 0;
        bool unaffectedPoison = get(Stat.VirtualUnaffectedByPoison) != 0
            || get(Stat.BaseUnaffectedByPoison) != 0;
        Span<double> stationaryParts = stackalloc double[5], movingParts = stackalloc double[5];
        if (!immune)
        {
            // The wall-to-wall partitions make mid-interval applications and expiries explicit.
            var cuts = new List<double> { from, until };
            foreach (var b in bleeds)
            {
                if (b.From > from && b.From < until) cuts.Add(b.From);
                if (b.Until > from && b.Until < until) cuts.Add(b.Until);
            }
            foreach (var p in poisons)
            {
                if (p.From > from && p.From < until) cuts.Add(p.From);
                if (p.Until > from && p.Until < until) cuts.Add(p.Until);
            }
            if (sourceBoundaries is not null)
                foreach (uint source in bleeds.Select(b => b.Source).Concat(poisons.Select(p => p.Source)).OfType<uint>().Distinct())
                    cuts.AddRange(sourceBoundaries(source, from, until).Where(at => at > from && at < until));
            cuts.Sort();
            for (int i = 0; i + 1 < cuts.Count; i++)
            {
                double start = cuts[i], end = cuts[i + 1];
                if (!(end > start)) continue;
                double seconds = end - start;
                double strongest = 0, strongestMoving = 0;
                foreach (var bleed in bleeds)
                    if (Active(bleed.From, bleed.Until, start))
                    {
                        double dps = bleed.DamagePerSecond * SourceFactor(bleed.Source, start);
                        int extra = Extra(bleed.Source, start);
                        if (shiftedBleed is not null)
                        {
                            strongest = shiftedBleed.Sample(dps, extra, start, end, false, movingSeconds, stationaryParts, strongest);
                            strongestMoving = shiftedBleed.Sample(dps, extra, start, end, true, movingSeconds, movingParts, strongestMoving);
                        }
                        else
                        {
                            strongest = Math.Max(strongest, dps * Increased(extra, bleedTaken));
                            strongestMoving = Math.Max(strongestMoving, dps * Increased(extra, movingTaken));
                        }
                    }
                if (!unaffectedBleed && (strongest > 0 || strongestMoving > 0))
                {
                    int movingFactor = get(Stat.NoExtraBleedDamageWhileMoving) == 0 ? 3 : 1;
                    if (shiftedBleed is not null)
                    {
                        bleedFraction += strongest + strongestMoving * movingFactor;
                        for (int slot = 0; slot < shiftedBleed.Shares.Length; slot++)
                            shiftedBleed.Shares[slot] += (strongest > 0 ? stationaryParts[slot] : 0)
                                + (strongestMoving > 0 ? movingParts[slot] * movingFactor : 0);
                    }
                    else
                    {
                        var window = chaosBleed ? default : physicalDamageTime;
                        double moved = window.MovingSeconds(start, end, movingSeconds);
                        bleedFraction += strongest * Math.Max(0, window.Seconds(start, end) - moved);
                        movingBleed += strongestMoving * moved * movingFactor;
                    }
                }
                foreach (var p in poisons)
                    if (!unaffectedPoison && Active(p.From, p.Until, start))
                    {
                        double dps = p.DamagePerSecond * SourceFactor(p.Source, start)
                            * (poisonSourceFactor?.Invoke(p.SourceCategory) ?? 1);
                        int extra = Extra(p.Source, start);
                        if (shiftedChaos is null)
                            poisonFraction += dps * Increased(extra, chaosTaken) * seconds;
                        else
                        {
                            poisonFraction += shiftedChaos.Sample(dps, extra, start, end, false, movingSeconds, shiftedChaos.Shares);
                            poisonFraction += shiftedChaos.Sample(dps, extra, start, end, true, movingSeconds, shiftedChaos.Shares);
                        }
                    }
            }
        }
        else
        {
            // God/grace immunity neither damages nor leaves a fraction to charge the next state owner.
            bleedFraction = poisonFraction = bleedTakenFraction = poisonTakenFraction = 0;
        }

        // Resistance and typed damage taken keep their fractions across update partitions. Round only after the
        // whole interval has reached this owner.
        bool bleedImmune = chaosBleed ? chaosImmune : physicalImmune;
        int bleedRes = chaosBleed ? poisonResistance : bleedResistance;
        int bleedMax = chaosBleed ? poisonMaxResistance : bleedMaxResistance;
        double bleedMitigated = unaffectedBleed || bleedImmune ? 0
            : shiftedBleed is not null ? bleedFraction : DamageModel.Mitigate(bleedFraction, bleedRes, bleedMax);
        double poisonMitigated = unaffectedPoison || chaosImmune ? 0
            : shiftedChaos is not null ? poisonFraction : DamageModel.Mitigate(poisonFraction, poisonResistance, poisonMaxResistance);
        // Shifted portions already include each destination's resistance, increased and final modifiers.
        double chaosFactor = shiftedChaos is not null ? 1 : Math.Max(0, 1 + get(Stat.ChaosDamageTakenOverTimePlusPctFinal) / 100d);
        double bleedTakenFactor = dotTakenFactor * (chaosBleed ? chaosFactor : shiftedBleed is not null ? 1
            : physicalTakenFactor * Math.Max(0, 1 + get(Stat.PhysicalDamageTakenOverTimePlusPctFinal) / 100d));
        bleedMitigated *= bleedTakenFactor;
        poisonMitigated *= dotTakenFactor * chaosFactor;
        bleedFraction = poisonFraction = 0;
        if (unaffectedBleed || bleedImmune)
        {
            bleedTakenFraction = 0;
        }
        if (unaffectedPoison || chaosImmune)
        {
            poisonTakenFraction = 0;
        }

        int less = IncomingResourceDefences.LessTakenPct(pools, get);
        int bleedReduction = chaosBleed || shiftedBleed is not null ? 0 : ChargeEffects.Reduction(get).Physical;
        int bleedRaw = IncomingResourceDefences.TakenOverTime(bleedMitigated, get, ref bleedTakenFraction, less,
            increasedApplied: sourceIncreased is not null || shiftedBleed is not null, typedIncreasedPct: bleedTaken,
            reductionPct: bleedReduction,
            finalTakenPct: shiftedBleed is not null ? 0 : get(IncomingResourceDefences.UnhingedSaneDamageFinal));
        if (movingBleed > 0 && !unaffectedBleed && !bleedImmune)
        {
            double movingMitigated = (shiftedBleed is not null ? movingBleed : DamageModel.Mitigate(movingBleed, bleedRes, bleedMax)) * bleedTakenFactor;
            int movingRaw = IncomingResourceDefences.TakenOverTime(movingMitigated, get, ref bleedTakenFraction, less,
                increasedApplied: sourceIncreased is not null || shiftedBleed is not null, typedIncreasedPct: movingTaken,
                reductionPct: bleedReduction,
                finalTakenPct: shiftedBleed is not null ? 0 : get(IncomingResourceDefences.UnhingedSaneDamageFinal));
            bleedRaw = (int)Math.Min(int.MaxValue, (long)bleedRaw + movingRaw);
        }
        int poisonRaw = IncomingResourceDefences.TakenOverTime(poisonMitigated, get, ref poisonTakenFraction, less,
            increasedApplied: sourceIncreased is not null || shiftedChaos is not null, typedIncreasedPct: chaosTaken,
            finalTakenPct: shiftedChaos is not null ? 0 : get(IncomingResourceDefences.UnhingedSaneDamageFinal));

        Prune(until);
        last = until;
        if (bleeds.Count == 0) bleedFraction = 0;
        if (poisons.Count == 0) poisonFraction = 0;

        long life = 0;
        if (chaosBleed)
        {
            poisonRaw = (int)Math.Min(int.MaxValue, (long)poisonRaw + bleedRaw);
            bleedRaw = 0;
        }
        LastBleedTaken = Math.Max(0, bleedRaw);
        if (bleedRaw > 0)
        {
            observeBleed?.Invoke(bleedRaw, until);
            if (damageBleed is not null)
                life += damageBleed(bleedRaw, until);
            else
            {
                bool divineFlesh = get(Stat.KeystoneDivineFlesh) != 0;
                bool protectsMana = !divineFlesh
                    && (get(Stat.VirtualEnergyShieldProtectsMana) != 0 || get(Stat.KeystoneEldritchBattery) != 0);
                shield.ProtectsMana = protectsMana;
                int bleedBypass = divineFlesh || protectsMana
                    ? 100
                    : ActorScale.Saturate((long)get(IncomingResourceDefences.BypassStat)
                        + get(Stat.PctPhysicalDamageBypassesEnergyShield));
                int bleedLife = IncomingResourceDefences.DamageOverTime(shield, bleedRaw,
                    bleedBypass, until, ref nonChaosBypassCarry);
                if (!protectsMana && bleedLife > 0) shield.Interrupt(until);
                life += bleedLife;
            }
        }
        if (poisonRaw > 0)
        {
            if (damageChaos is not null)
                life += damageChaos(poisonRaw, until);
            else
            {
                bool divineFlesh = get(Stat.KeystoneDivineFlesh) != 0;
                bool protectsMana = !divineFlesh
                    && (get(Stat.VirtualEnergyShieldProtectsMana) != 0 || get(Stat.KeystoneEldritchBattery) != 0);
                shield.ProtectsMana = protectsMana;
                int poisonBypass = divineFlesh || protectsMana
                    ? 100
                    : get(Stat.ChaosDamageDoesNotBypassEnergyShield) != 0 ? 0 : 100;
                int poisonLife = IncomingResourceDefences.DamageOverTime(shield, poisonRaw,
                    poisonBypass, until, ref chaosBypassCarry);
                if (!protectsMana && poisonLife > 0) shield.Interrupt(until);
                life += poisonLife;
            }
        }
        return (int)Math.Min(int.MaxValue, life);

        int Extra(uint? source, double at) =>
            sourceIncreased is not null && source is uint id ? sourceIncreased(id, at) : 0;

        double Increased(int extra, int typed) =>
            sourceIncreased is null ? 1 : Math.Max(0, 1 + (common + typed + extra) / 100d);

        double SourceFactor(uint? source, double at) =>
            source is uint monster && sourceFactor is not null ? sourceFactor(monster, at) : 1;
    }

    // Per-advance destination rates. The winner of a bleed comparison keeps its own mix,
    // whereas all poison stacks contribute. Both use the actual guard and movement overlap.
    public sealed class ShiftedDamage(Func<int, bool, double[]> rates, Func<DamageType, DamageTakenWindow> window)
    {
        public double[] Shares { get; } = new double[5];

        internal double Sample(double dps, int extra, double start, double end, bool moving,
            Func<double, double, double> movement, Span<double> target, double? best = null)
        {
            var parts = rates(extra, moving);
            Span<double> sample = stackalloc double[5];
            double total = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] <= 0) { sample[i] = 0; continue; }
                var guard = window((DamageType)i);
                double duration = guard.MovingSeconds(start, end, movement);
                if (!moving) duration = Math.Max(0, guard.Seconds(start, end) - duration);
                total += sample[i] = dps * parts[i] * duration;
            }
            if (best is double previous)
            {
                if (total <= previous) return previous;
                sample.CopyTo(target);
            }
            else
                for (int i = 0; i < parts.Length; i++) target[i] += sample[i];
            return total;
        }
    }

    void AdjustBleedExpiry(double from, double until, double speedOffset, Func<double, double, double> movingSeconds)
    {
        for (int i = 0; i < bleeds.Count; i++)
        {
            var bleed = bleeds[i];
            double start = Math.Max(from, bleed.From);
            if (until <= start || bleed.Until <= start) continue;
            double moved = Math.Clamp(movingSeconds(start, until), 0, until - start);
            if (moved == 0) continue;
            double remaining = (bleed.NaturalUntil ?? bleed.Until) - start;
            double spent = until - start + speedOffset * moved;
            if (spent < remaining)
            {
                double deadline = until + remaining - spent;
                bleeds[i] = bleed.NaturalUntil.HasValue
                    ? bleed with { NaturalUntil = deadline, Until = Math.Min(bleed.Until, deadline) }
                    : bleed with { Until = deadline };
                continue;
            }

            // Resolve the exact side of the movement boundary before using the deadline to partition damage.
            double low = start, high = until;
            for (int step = 0; step < 24 && high - low > TimeEpsilon; step++)
            {
                double at = (low + high) * .5;
                double paid = at - start + speedOffset * Math.Clamp(movingSeconds(start, at), 0, at - start);
                if (paid < remaining) low = at;
                else high = at;
            }
            bleeds[i] = bleed with { Until = bleed.NaturalUntil.HasValue ? Math.Min(bleed.Until, high) : high };
        }
    }

    /// <summary>Clears all stacks and fractional carry for death, resurrection and real area teardown.</summary>
    public void Clear()
    {
        RemoveBleeds(_ => true);
        RemovePoisons(_ => true);
        bleedFraction = poisonFraction = bleedTakenFraction = poisonTakenFraction = 0;
        bleedProtectedUntil = poisonProtectedUntil = double.NegativeInfinity;
        last = double.NegativeInfinity;
        expiryRate = poisonExpiryRate = 1;
        latestBleedStart = latestPoisonStart = double.NegativeInfinity;
        // Keep revisions monotonic so a presentation snapshot from before a lifecycle clear can never compare
        // equal to a fresh empty state.
        bleedRevision++;
        poisonRevision++;
        Changed?.Invoke();
    }

    const double TimeEpsilon = 1e-9;
    static bool Active(double from, double until, double now) =>
        from <= now + TimeEpsilon && now + TimeEpsilon < until;

    void Prune(double at)
    {
        bleeds.RemoveAll(b => b.Until <= at);
        poisons.RemoveAll(p => p.Until <= at);
        if (bleeds.Count == 0) bleedFraction = bleedTakenFraction = 0;
        if (poisons.Count == 0) poisonFraction = poisonTakenFraction = 0;
    }

    void RemoveBleeds(Predicate<Bleed> match)
    {
        int removed = bleeds.RemoveAll(match);
        if (removed > 0) { bleedRevision++; Changed?.Invoke(); }
        if (bleeds.Count == 0) bleedFraction = bleedTakenFraction = 0;
    }

    void RemovePoisons(Predicate<Poison> match)
    {
        int removed = poisons.RemoveAll(match);
        if (removed > 0) { poisonRevision++; Changed?.Invoke(); }
        if (poisons.Count == 0) poisonFraction = poisonTakenFraction = 0;
    }

    static bool PreventsBleeding(Func<uint, int> get) =>
        get(Stat.CannotGainBleeding) != 0 || get(Stat.BaseCannotGainBleeding) != 0
        || get(Stat.VirtualImmuneToBleeding) != 0 || get(Stat.ImmuneToBleeding) != 0;

    static bool PreventsPoison(Func<uint, int> get) =>
        get(Stat.CannotBePoisoned) != 0 || get(Stat.VirtualCannotBePoisoned) != 0
        || get(Stat.ImmuneToPoison) != 0 || get(Stat.VirtualImmuneToPoison) != 0;

    public static double SelfDuration(Func<uint, int>? get, bool bleed)
    {
        if (get is null) return 1;
        uint combined = bleed ? Stat.CombinedBleedingDurationOnSelfPlusPct : Stat.CombinedPoisonDurationOnSelfPlusPct;
        uint plain = bleed ? Stat.SelfBleedDurationPlusPct : Stat.SelfPoisonDurationPlusPct;
        uint final = bleed ? Stat.SelfBleedDurationPlusPctFinal : Stat.SelfPoisonDurationPlusPctFinal;
        uint combinedFinal = bleed ? Stat.CombinedSelfBleedDurationPlusPctFinal : Stat.Of("combined_self_poison_duration_+%_final");
        double increased = get(combined);
        if (increased == 0) increased = get(plain);
        increased += get(Stat.BaseAllAilmentDurationOnSelfPlusPct);
        uint shakari = bleed ? Stat.Of("pantheon_shakari_self_bleed_duration_+%_final")
            : Stat.PantheonShakariSelfPoisonDurationPlusPctFinal;
        int finalPct = get(final), combinedFinalPct = get(combinedFinal), pantheonFinal = get(shakari);
        double code = Math.Max(0, 1 + increased / 100.0)
            * Math.Max(0, 1 + finalPct / 100.0)
            * Math.Max(0, 1 + combinedFinalPct / 100.0)
            * Math.Max(0, 1 + pantheonFinal / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("self_damaging_ailment_duration_factor", code, s_selfDamagingAilmentDurationFactorInputs,
                [increased, finalPct, combinedFinalPct, pantheonFinal]);
    }

}
