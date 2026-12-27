/// <summary>
/// The player's Essence Drain debuff on a monster (BuffDefinitions row 503 <c>siphon_damage</c>): chaos damage over time
/// put on by the projectile's hit. Instances do not stack: each hit adds one with its own expiry and only the strongest
/// active one deals damage, so a weaker hit never shortens or weakens a stronger debuff and takes over when it ends.
/// Contagion spreads it (ActiveSkills essence_drain: "The debuff is spread by Contagion"): see <see cref="TakeSpread"/>.
/// </summary>
public sealed class MonsterEssenceDrain
{
    /// <summary>What one hit put on the monster: damage per second before the monster's mitigation, duration, the share of
    /// the damage dealt that the caster leeches as life (siphon_life_leech_from_damage_permyriad), the caster's skill id and
    /// the caster: only that player leeches, also from a Contagion spread of it.</summary>
    public sealed record Cast(double DamagePerSecond, double Seconds, int LeechPermyriad = 0, ushort SkillId = 0,
        Player? Caster = null)
    {
        public int LossPermyriad { get; init; }
        public TotemState.Totem? CastingTotem { get; init; }
        public uint SourceId { get; init; }
        public Action<double>? RecoverLife { get; init; }
        public bool FromProxy { get; init; }
        public double PlayerRegenerationPerSecond => FromProxy || RecoverLife is not null ? 0 : DamagePerSecond * LeechPermyriad / 10000;
        public bool CanSpread { get; init; } = true;
        public KillLootSupport Loot { get; init; }
    }

    // Each hit's instance counts from Start (when it landed) to Until.
    // A delayed death can compare equal-strength hits across live and retired lists.
    long sequence;
    readonly record struct Application(Cast Cast, double Start, EffectDeadline Expiry, long Order)
    {
        public double Until => Expiry.Until;
    }
    readonly List<Application> instances = [];
    double last, carry, expiryRate = 1;
    // The strongest instance it had when it died (Clear), with its expiry, for Contagion's spread on death.
    Application? diedWith;
    double? deathAt;
    // Other effects can still be paying for time before these applications expired.
    List<Application>? ended;

    /// <summary>The strongest instance affecting the monster at the last advance; null when none is.</summary>
    public Cast? Active => ActiveAt(last);
    public double AccruedThrough => last;
    public Cast? ActiveAt(double now) => Strongest(now)?.Cast;
    public DegenLootSource? DamageLoot { get; private set; }
    public double DamageLootAt { get; private set; }

    // Idle targets leave the damage pass. The area also advances this window as it observes the roster.
    double earliestEnd = double.PositiveInfinity;
    public void PruneHistory(double now)
    {
        double cutoff = now - 10;
        if (earliestEnd > cutoff || ended is null) return;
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
        if (ended is not null)
            foreach (var effect in ended)
                earliest = DegenLootSource.Include(earliest, effect.Start, effect.Until, now, effect.Cast.Loot);
        return earliest;
    }

    public Cast? ForHitSpread(double now) => Strongest(now, spreadOnly: true) is { } active
        ? active.Cast with { Seconds = active.Expiry.Remaining(now, now) } : null;

    public void ApplySpread(double now, Cast cast)
    {
        double until = now + cast.Seconds / expiryRate;
        if (!instances.Any(active => active.Start <= now && active.Until >= until
            && active.Cast == (cast with { Seconds = active.Cast.Seconds })))
            Apply(now, cast);
    }

    public bool Idle => instances.Count == 0;

    /// <summary>The debuff shown on the monster: its buff row, source object and the expiry it was shown with.</summary>
    public ushort? Buff;
    public uint BuffSource;
    public double BuffUntil;

    /// <summary>When the last instance ends.</summary>
    public double Until => instances.Count == 0 ? 0 : instances.Max(i => i.Until);

    static long applied;
    /// <summary>True once any Essence Drain has been applied anywhere in the process.</summary>
    public static bool AnyApplied => Volatile.Read(ref applied) > 0;

    public void Apply(double now, Cast cast)
    {
        if (!(cast.DamagePerSecond > 0) || !(cast.Seconds > 0)) return;
        Interlocked.Increment(ref applied);
        if (instances.Count == 0)
        {
            last = now;
            carry = 0;
        }
        // A hit timed before the last advance starts counting from that advance (that time is already paid).
        double start = Math.Max(now, last);
        instances.Add(new(cast, start, new(start + cast.Seconds / expiryRate, expiryRate), ++sequence));
    }

    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        if (rate == expiryRate) return;
        for (int i = 0; i < instances.Count; i++)
        {
            var effect = instances[i];
            double pivot = Math.Max(now, effect.Start);
            if (effect.Until <= pivot) continue;
            double end = pivot + (effect.Until - pivot) * expiryRate / rate;
            instances[i] = effect with { Expiry = effect.Expiry.Change(effect.Start, now, end, rate) };
        }
        expiryRate = rate;
    }

    /// <summary>The whole chaos damage dealt from the last advance to <paramref name="now"/> by the strongest instance at
    /// each moment, multiplied by the monster's chaos mitigation <paramref name="factor"/>; the fraction carries to the next
    /// advance. Ended instances are dropped. Also returns the life leeched from that damage, and hands each dealing
    /// instance's cast, the damage it dealt and its leech to <paramref name="dealt"/> in time order (instances may have
    /// different casters: the leech and a kill belong to the one dealing).</summary>
    public (int Damage, double Leech) Advance(double now, double factor, Action<Cast, double, double>? dealt = null) =>
        Advance(now, factor, dealt, null);

    public (int Damage, double Leech) Advance(double now, double factor, Action<Cast, double, double>? dealt,
        Func<double, double, double>? factorBetween) =>
        Advance(now, factor, dealt, factorBetween, double.PositiveInfinity);

    static readonly string[] s_essenceDrainKillTimeInputs = ["t", "next", "damage_to_kill", "damage", "segment"];
    static readonly string[] s_essenceDrainSegmentLeechInputs = ["segment", "leech_pm"];

    public (int Damage, double Leech) Advance(double now, double factor, Action<Cast, double, double>? dealt,
        Func<double, double, double>? factorBetween, double damageToKill) =>
        Advance(now, factor, dealt, factorBetween, damageToKill, null);

    public (int Damage, double Leech) Advance(double now, double factor, Action<Cast, double, double>? dealt,
        Func<double, double, double>? factorBetween, double damageToKill, Action<Cast, double>? regenerate) =>
        Advance(now, factor, dealt, factorBetween, damageToKill, regenerate, null);

    public (int Damage, double Leech) Advance(double now, double factor, Action<Cast, double, double>? dealt,
        Func<double, double, double>? factorBetween, double damageToKill, Action<Cast, double>? regenerate,
        Func<Cast, double>? casterFactor)
        => Advance(now, factor, dealt, factorBetween, damageToKill, regenerate, casterFactor, null);

    public (int Damage, double Leech) Advance(double now, double factor, Action<Cast, double, double>? dealt,
        Func<double, double, double>? factorBetween, double damageToKill, Action<Cast, double>? regenerate,
        Func<Cast, double>? casterFactor, Action<Cast, double>? baseDamage) =>
        Advance(now, factor, dealt, factorBetween, damageToKill, regenerate, casterFactor, baseDamage, null, out _);

    public (int Damage, double Leech) Advance(double now, double factor, Action<Cast, double, double>? dealt,
        Func<double, double, double>? factorBetween, double damageToKill, Action<Cast, double>? regenerate,
        Func<Cast, double>? casterFactor, Action<Cast, double>? baseDamage, IReadOnlyList<double>? changes, out Cast? dealer)
    {
        dealer = null;
        DamageLoot = null;
        PruneHistory(now);
        if (instances.Count == 0 || !(now > last)) return (0, 0);
        bool hasOverrides = Quantities.HasOverrides;
        double damage = carry, leech = 0, t = last;
        int change = 0;
        while (t < now)
        {
            // Up to the next start or expiry of any instance (the strongest can change there) or now; an instance applied
            // after an earlier one expired deals nothing for the gap before it landed.
            while (changes is not null && change < changes.Count && changes[change] <= t) change++;
            double next = changes is not null && change < changes.Count ? Math.Min(now, changes[change]) : now;
            foreach (var i in instances)
            {
                if (i.Until > t) next = Math.Min(next, i.Until);
                if (i.Start > t) next = Math.Min(next, i.Start);
            }
            if (Strongest(t, casterFactor: casterFactor) is { } strongest)
            {
                double dealtBasis = strongest.Cast.DamagePerSecond * (casterFactor?.Invoke(strongest.Cast) ?? 1) * (next - t);
                double segment = dealtBasis * Math.Max(0, factorBetween?.Invoke(t, next) ?? factor);
                bool alive = RecoveryPool.SnapWholePoint(damage) < damageToKill;
                if (segment > 0 && alive)
                {
                    dealer = strongest.Cast;
                    DamageLoot = EarliestLootAt(t);
                    double killAt = t + (next - t) * Math.Min(1, (damageToKill - damage) / segment);
                    DamageLootAt = !hasOverrides ? killAt
                        : Quantities.OfDouble("essence_drain_kill_time", killAt, s_essenceDrainKillTimeInputs,
                            [t, next, damageToKill, damage, segment]);
                }
                if (regenerate is not null && alive && strongest.Cast.PlayerRegenerationPerSecond > 0)
                {
                    double aliveFraction = segment > 0 ? Math.Min(1, (damageToKill - damage) / segment) : 1;
                    regenerate(strongest.Cast, (next - t) * aliveFraction * strongest.Cast.PlayerRegenerationPerSecond);
                }
                double share = segment * strongest.Cast.LeechPermyriad / 10000.0;
                if (hasOverrides)
                    share = Quantities.OfDouble("essence_drain_segment_leech", share, s_essenceDrainSegmentLeechInputs,
                        [segment, strongest.Cast.LeechPermyriad]);
                damage += segment;
                leech += share;
                dealt?.Invoke(strongest.Cast, segment, share);
                if (segment > 0 && strongest.Cast.LossPermyriad > 0)
                    baseDamage?.Invoke(strongest.Cast, dealtBasis);
            }
            t = next;
        }
        last = now;
        foreach (var effect in instances)
        {
            if (effect.Until > now) continue;
            // Only loot needs a non-spreading cast after payment. Release the proxy and its recovery closure.
            var cast = effect.Cast;
            if (!cast.CanSpread) cast = cast with { Caster = null, CastingTotem = null, RecoverLife = null };
            earliestEnd = Math.Min(earliestEnd, effect.Until);
            (ended ??= []).Add(effect with { Cast = cast });
        }
        instances.RemoveAll(i => i.Until <= now);
        int whole = (int)Math.Clamp(RecoveryPool.SnapWholePoint(damage), 0, int.MaxValue);
        carry = instances.Count == 0 ? 0 : damage - whole;
        return (whole, leech);
    }

    public void Clear(double damageEnd)
    {
        deathAt = damageEnd;
        diedWith = Strongest(Math.BitDecrement(damageEnd), spreadOnly: true, remainingAt: damageEnd);
        ended?.Clear();
        instances.Clear();
        carry = 0;
    }

    public void Clear()
    {
        if (Strongest(last, spreadOnly: true) is { } strongest) diedWith = strongest;
        ended?.Clear();
        instances.Clear();
        carry = 0;
    }

    /// <summary>The debuff Contagion spreads from this monster on its death, once: its strongest instance now, else the one
    /// it died with (a tick may clear a dead monster before the kill's spread runs), with what is left of its duration as
    /// Seconds (wiki: the proc spreads "the remaining duration of both effects"); null when none is left.</summary>
    public Cast? TakeSpread(double now)
    {
        var taken = Strongest(now, spreadOnly: true) ?? Strongest(last, spreadOnly: true) ?? diedWith;
        double at = deathAt ?? now;
        double sample = deathAt.HasValue ? Math.BitDecrement(at) : at;
        deathAt = null;
        ended?.Clear();
        diedWith = null;
        instances.Clear();
        carry = 0;
        return taken is { } t && t.Expiry.Remaining(at, sample) is > 0 and var seconds
            ? t.Cast with { Seconds = seconds } : null;
    }

    Application? Strongest(double t, bool spreadOnly = false, Func<Cast, double>? casterFactor = null,
        double? remainingAt = null)
    {
        Application? best = null;
        double bestDps = double.NegativeInfinity;
        Consider(instances);
        if (remainingAt.HasValue && ended is not null) Consider(ended);
        return best;

        void Consider(List<Application> candidates)
        {
            foreach (var i in candidates)
            {
                if (i.Start > t || i.Until <= t || spreadOnly && !i.Cast.CanSpread
                    || remainingAt is double at && i.Expiry.Remaining(at, t) <= 0) continue;
                double dps = i.Cast.DamagePerSecond * (casterFactor?.Invoke(i.Cast) ?? 1);
                if (dps < bestDps || dps == bestDps && best is { } first && first.Order < i.Order) continue;
                best = i;
                bestDps = dps;
            }
        }
    }
}
