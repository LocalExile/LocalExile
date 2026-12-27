/// <summary>
/// The player's Contagion on a monster (BuffDefinitions row 504 <c>contagion</c>): one chaos damage over time. Contagion does
/// not stack: each application keeps its own duration and only the strongest active one deals damage, so a weaker cast
/// never lengthens a stronger one and takes over when it ends. Each spread event uses the strongest application eligible
/// for that event with the time it had left. Transference spreads on a hit and the other variants spread on death.
/// </summary>
public sealed class MonsterContagion
{
    /// <summary>What a cast put on the monster: its damage per second before the monster's mitigation, its duration, the
    /// radius it spreads in, the damage a spread keeps (Contagion of Subsiding: three quarters each time) and the caster's
    /// skill id: the contagion buff (BuffDefinitions __col7 8, as siphon_damage) names it as its source skill. SpreadAo is
    /// the caster's Contagion skin art drawn at each spread (null: the default). Caster owns it, also through spreads: a
    /// kill by its damage and its owner-only gains are that player's, never the connection running the world.</summary>
    public sealed record Cast(double DamagePerSecond, double Seconds, int Radius, double SpreadMore = 1, ushort SkillId = 0,
        string? SpreadAo = null, Player? Caster = null)
    {
        public int SpreadOnHitChance { get; init; }
        public IReadOnlyDictionary<uint, int>? ChillStats { get; init; }
        public bool Proxy { get; init; }
        public KillLootSupport Loot { get; init; }
        public int HinderSlowPct { get; init; }
        public int HinderRegenPct { get; init; }
        public int HinderChaosTakenPct { get; init; }
    }

    // Replacement can cut the paid interval short. A death before that replacement
    // still spreads the time the original application would have had left.
    readonly record struct Application(Cast Cast, double Start, EffectDeadline Expiry)
    {
        public double Until => Expiry.Until;
    }
    readonly List<Application> instances = [];
    // A delayed kill from another effect can precede several nonlethal advances.
    readonly List<Application> ended = [];
    double previous, last, carry;
    double expiryRate = 1;
    // What spreads on death: the cast with its remaining base duration already set as Seconds.
    Cast? diedWith;

    /// <summary>The strongest application affecting the monster at the last advance; null when none is.</summary>
    public Cast? Active => Strongest(instances, last)?.Cast;

    public double AccruedThrough => last;

    // Idle targets leave the damage pass. The area also advances this window as it observes the roster.
    double earliestEnd = double.PositiveInfinity;
    public void PruneHistory(double now)
    {
        double cutoff = now - 10;
        if (earliestEnd > cutoff) return;
        earliestEnd = double.PositiveInfinity;
        int kept = 0;
        for (int i = 0; i < ended.Count; i++)
        {
            var effect = ended[i];
            if (effect.Until <= cutoff) continue;
            earliestEnd = Math.Min(earliestEnd, effect.Until);
            ended[kept++] = effect;
        }
        ended.RemoveRange(kept, ended.Count - kept);
    }

    public DegenLootSource? EarliestLootAt(double now)
    {
        DegenLootSource? earliest = null;
        foreach (var effect in instances)
            earliest = DegenLootSource.Include(earliest, effect.Start, effect.Until, now, effect.Cast.Loot);
        foreach (var effect in ended)
            earliest = DegenLootSource.Include(earliest, effect.Start, effect.Until, now, effect.Cast.Loot);
        return earliest;
    }

    public (Cast Cast, double Until)? ApplicationAt(double now) => Strongest(instances, now) is { } active
        ? (active.Cast, active.Until) : null;

    public void RetimeExpiry(double now, double oldRate, double rate)
    {
        for (int i = 0; i < instances.Count; i++)
        {
            var effect = instances[i];
            if (effect.Until <= now) continue;
            double end = RecipientEffectTime.RetimedDeadline(effect.Until, Math.Max(now, effect.Start), oldRate, rate);
            instances[i] = effect with { Expiry = effect.Expiry.Change(effect.Start, now, end, rate) };
        }
    }

    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        if (rate == expiryRate) return;
        RetimeExpiry(now, expiryRate, rate);
        expiryRate = rate;
    }

    public Cast? ForHitSpread(double now)
    {
        return Strongest(instances, now, spreadsOnHit: true) is { } hit
            ? hit.Cast with { Seconds = hit.Expiry.Remaining(now, now) } : null;
    }

    /// <summary>The native <c>contagion</c> buff instance on the monster.</summary>
    /// <summary>The row of the buff that shows the debuff (its source: BuffSource), null while none.</summary>
    public ushort? Buff;
    public uint BuffSource;

    public bool Idle => instances.Count == 0 && Buff is null;

    /// <summary>True after a lethal DoT tick captured the dying Contagion until death spread consumes it.</summary>
    public bool HasPendingSpread => diedWith is not null;

    /// <summary>When the last application ends.</summary>
    public double Until => instances.Count == 0 ? 0 : instances.Max(i => i.Until);

    static long applied;
    /// <summary>True once any Contagion has been applied anywhere in the process.</summary>
    public static bool AnyApplied => Volatile.Read(ref applied) > 0;

    public void Apply(double now, Cast cast) => Apply(now, cast, trackContagion: true, durationRate: expiryRate);

    static readonly string[] s_contagionEffectiveUntilInputs = ["start", "seconds", "duration_rate"];
    static readonly string[] s_contagionSegmentDamageInputs = ["dps", "elapsed", "factor"];
    static readonly string[] s_contagionSampleTimeInputs = ["previous", "last", "fraction"];

    // Other strongest-only chaos debuffs can use this integrator without enabling the Contagion/Bane scan.
    public void Apply(double now, Cast cast, bool trackContagion, double durationRate = 1)
    {
        if (!(cast.DamagePerSecond > 0) || !(cast.Seconds > 0)) return;
        if (trackContagion) Interlocked.Increment(ref applied);
        if (instances.Count == 0)
        {
            previous = last = now;
            carry = 0;
        }
        // A cast timed before the last advance counts from that advance (that time is already paid).
        double rate = Math.Max(.25, durationRate);
        double start = Math.Max(now, last), until = start + cast.Seconds / rate;
        if (Quantities.HasOverrides)
            until = Quantities.OfDouble("contagion_effective_until", until, s_contagionEffectiveUntilInputs,
                [start, cast.Seconds, durationRate]);
        for (int i = instances.Count - 1; i >= 0; i--)
        {
            var existing = instances[i];
            if (ReferenceEquals(existing.Cast, cast) && existing.Start <= start && existing.Until >= start)
            {
                if (until > existing.Until)
                    instances[i] = existing with { Expiry = existing.Expiry.Change(existing.Start, start, until, rate) };
                return;
            }
            // A stronger application can replace a weaker one of the same spread type, but it cannot stand in for a
            // different spread event while the weaker debuff is still active.
            bool replaced = (existing.Cast.SpreadOnHitChance > 0) == (cast.SpreadOnHitChance > 0)
                && existing.Until <= until && existing.Cast.DamagePerSecond <= cast.DamagePerSecond;
            if (existing.Until <= last || replaced && existing.Start == start)
                instances.RemoveAt(i);
            else if (replaced && existing.Start < start && existing.Until > start)
                instances[i] = existing with { Expiry = existing.Expiry.Change(existing.Start, start, start, existing.Expiry.Rate) };
        }
        instances.Add(new(cast, start, new(until, rate)));
    }

    /// <summary>The whole chaos damage dealt from the last advance to <paramref name="now"/> by the strongest application at
    /// each moment, multiplied by the monster's chaos mitigation <paramref name="factor"/>; the fraction carries to the next
    /// advance. Ended applications are dropped.</summary>
    public int Advance(double now, double factor) => Advance(now, factor, null);

    public int Advance(double now, Func<double, double, double> factor) => Advance(now, 0, factor);

    int Advance(double now, double factor, Func<double, double, double>? factorBetween) =>
        Advance(now, factor, factorBetween, null, double.PositiveInfinity, out _, out _);

    /// <summary>Returns the dealer and time of the lethal point, or the last damaging segment for a survivor.
    /// Changes are the sorted mitigation boundaries inside this advance.</summary>
    public int Advance(double now, double factor, Func<double, double, double>? factorBetween,
        IReadOnlyList<double>? changes, double damageToKill, out Cast? dealer, out double damageAt)
    {
        dealer = null;
        damageAt = now;
        PruneHistory(now);
        if (instances.Count == 0 || !(now > last)) return 0;
        bool hasOverrides = Quantities.HasOverrides;
        double damage = carry, t = last;
        int change = 0;
        while (t < now)
        {
            // Up to the next start or end of any application (the strongest can change there) or now.
            while (changes is not null && change < changes.Count && changes[change] <= t) change++;
            double next = changes is not null && change < changes.Count ? Math.Min(now, changes[change]) : now;
            foreach (var i in instances)
            {
                if (i.Until > t) next = Math.Min(next, i.Until);
                if (i.Start > t) next = Math.Min(next, i.Start);
            }
            if (Strongest(instances, t) is { } strongest)
            {
                double segFactor = factorBetween?.Invoke(t, next) ?? factor;
                double seg = strongest.Cast.DamagePerSecond * (next - t) * Math.Max(0, segFactor);
                if (hasOverrides)
                    seg = Quantities.OfDouble("contagion_segment_damage", seg, s_contagionSegmentDamageInputs,
                        [strongest.Cast.DamagePerSecond, next - t, segFactor]);
                if (seg > 0 && RecoveryPool.SnapWholePoint(damage) < damageToKill)
                {
                    dealer = strongest.Cast;
                    damageAt = damage + seg >= damageToKill
                        ? Math.Clamp(t + (next - t) * ((damageToKill - damage) / seg), t, next) : next;
                }
                damage += seg;
            }
            t = next;
        }
        previous = last;
        last = now;
        foreach (var effect in instances)
            if (effect.Until <= now)
            {
                earliestEnd = Math.Min(earliestEnd, effect.Until);
                ended.Add(effect);
            }
        instances.RemoveAll(i => i.Until <= now);
        int whole = (int)Math.Clamp(RecoveryPool.SnapWholePoint(damage), 0, int.MaxValue);
        carry = instances.Count == 0 ? 0 : damage - whole;
        return whole;
    }

    /// <summary>Maps a fraction of elapsed time in the last advance to the area clock.</summary>
    public double SampleTime(double fraction)
    {
        double code = previous + Math.Clamp(fraction, 0, 1) * (last - previous);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("contagion_sample_time", code, s_contagionSampleTimeInputs, [previous, last, fraction]);
    }

    public Cast? WinnerAt(double fraction)
    {
        double at = SampleTime(fraction);
        // At an application's very end it is no longer active; the one dealing just before then won.
        var all = instances.Concat(ended);
        return (Strongest(all, at) ?? Strongest(all, Math.BitDecrement(at)))?.Cast;
    }

    /// <summary>Ends the debuff (the monster died or left). What it was affected by at the last advance is kept for the spread
    /// on death, with the time it had left then.</summary>
    public void Clear() => Clear(last, last);

    /// <summary>Retain the death-spreading application at a fraction of the last advance's elapsed time.</summary>
    public void Died(double fraction = 1) => Clear(previous + Math.Clamp(fraction, 0, 1) * (last - previous));

    // A delayed lethal tick belongs to the interval ending at this instant.
    // Its remaining duration is still measured from the exact crossing.
    public void Clear(double at) => Clear(at, Math.BitDecrement(at));

    void Clear(double at, double sample)
    {
        if (instances.Count == 0 && ended.Count == 0) return;
        var strongest = Strongest(instances.Concat(ended), sample, spreadsOnHit: false, remainingAt: at);
        if (strongest is { } s)
        {
            double seconds = s.Expiry.Remaining(at, sample);
            if (seconds > 0) diedWith = s.Cast with { Seconds = seconds };
        }
        instances.Clear();
        ended.Clear();
        carry = 0;
    }

    /// <summary>The cast to spread on death, once, with its remaining duration as Seconds: the strongest eligible application
    /// now or the one it died with.</summary>
    public Cast? TakeSpread(double now)
    {
        var current = Strongest(instances, now, spreadsOnHit: false);
        var cast = current is { } c ? c.Cast with { Seconds = c.Expiry.Remaining(now, now) } : diedWith;
        diedWith = null;
        instances.Clear();
        ended.Clear();
        carry = 0;
        return cast;
    }

    static Application? Strongest(IEnumerable<Application> list,
        double t, bool? spreadsOnHit = null, double? remainingAt = null)
    {
        Application? best = null;
        foreach (var i in list)
            if (i.Start <= t && i.Until > t && (best is null || i.Cast.DamagePerSecond > best.Value.Cast.DamagePerSecond)
                && (spreadsOnHit is null || (i.Cast.SpreadOnHitChance > 0) == spreadsOnHit.Value)
                && (remainingAt is null || i.Expiry.Remaining(remainingAt.Value, t) > 0)) best = i;
        return best;
    }
}
