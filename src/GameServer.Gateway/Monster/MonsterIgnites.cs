using GameServer.Core.World;

/// <summary>
/// The player's ignites on one monster. Several can be on it at once; only the strongest deals damage, and each keeps its
/// own expiry, so a weaker, longer one resumes when the strongest ends (PoE 3.x ignite). Guarded by the connection's
/// Monsters lock; times are projectile-world seconds (<c>ProjectileWorldTime</c>), so pause freezes them. Every source
/// adds here: a hit's chance (<see cref="TryApply"/>) or an ignite a granted skill worked out itself (<see cref="Add"/>,
/// Abberath's Fury).
/// </summary>
public sealed class MonsterIgnites
{
    public sealed record ControlledBlazeProfile(ushort SkillId, int Effect,
        int IgnitePer, int IgniteCap, int DamagePer, int DamageFloor);

    public readonly record struct DamageRanges(double Min, double Max, double CriticalMin, double CriticalMax)
    {
        public DamageRanges Scale(double factor) => new(Min * factor, Max * factor, CriticalMin * factor, CriticalMax * factor);
    }

    /// <summary>What a hit can ignite with, captured at release: the chance, the ignite's fire damage per second for a
    /// non-critical and a critical hit (the panel's ignite rows, <see cref="AilmentPanelStats"/>, already scaled by the
    /// damage-over-time buckets), and the duration in seconds.</summary>
    /// <param name="CriticalChance">The chance on a critical strike, for an ailment that rolls it there too (bleed);
    /// a critical strike always ignites.</param>
    /// <param name="Stacks">How many of the strongest instances may deal damage together.</param>
    /// <param name="Aggravate">Bleed only: the chance a hit (<paramref name="CriticalAggravate"/>: a critical strike)
    /// aggravates the bleeds already on its target; <paramref name="Aggravated"/>: its own bleed is aggravated too.</param>
    public readonly record struct Settings(int Chance, double Min, double Max, double CriticalMin, double CriticalMax,
        double Seconds, int CriticalChance = 0, int Stacks = 1, int Aggravate = 0, int CriticalAggravate = 0,
        bool Aggravated = false, int RupturePercent = 0, int FireExposure = 0, int Spread = 0, bool AllDamage = false,
        // Elemental Overload: "Ailments never count as being from Critical Strikes" — a critical strike rolls the hit's
        // chance and deals the non-critical damage, as a non-critical hit does.
        bool NeverFromCrit = false,
        // Perfect Agony: "Non-Critical Strikes cannot inflict Ailments". With Elemental Overload (NeverFromCrit) every
        // hit counts as non-critical for ailments, so the two together stop hits applying ailments at all.
        bool OnlyFromCrit = false)
    {
        public int AggravateOlderThanMs { get; init; }
        public static readonly Settings None = new(0, 0, 0, 0, 0, 0);

        /// <summary>Whether a hit of <paramref name="hit"/> (rolled, before mitigation) can ignite: its fire damage, or any
        /// damage with "All Damage can Ignite" (<see cref="AllDamage"/>, Shaper of Flames).</summary>
        public bool CanIgnite(DamagePacket hit)
        {
            if (!AllDamage)
                return (!FireCannotIgnite && hit[DamageType.Fire].Max > 0)
                    || (ColdCanIgnite && hit[DamageType.Cold].Max > 0)
                    || (LightningCanIgnite && hit[DamageType.Lightning].Max > 0)
                    || (PhysicalCanIgnite && hit[DamageType.Physical].Max > 0)
                    || (ChaosCanIgnite && hit[DamageType.Chaos].Max > 0);
            foreach (var type in DamageTypes.ConversionOrder)
                if ((type != DamageType.Fire || !FireCannotIgnite) && hit[type].Max > 0) return true;
            return false;
        }

        public bool FireCannotIgnite { get; init; }
        public bool ColdCanIgnite { get; init; }
        public bool PhysicalCanIgnite { get; init; }
        public bool ChaosCanIgnite { get; init; }
        public bool LightningCanIgnite { get; init; }
        public bool PreventsWitherExpiry { get; init; }
        public bool CriticalNeedsIgniteChance { get; init; }
        public DamageRanges? ChilledTarget { get; init; }
        public ControlledBlazeProfile? ControlledBlaze { get; init; }
        public KillLootSupport Loot { get; init; }
        public int DoubleDamageChance { get; init; }
        public DamageRanges Ranges => new(Min, Max, CriticalMin, CriticalMax);

        public Settings WithRanges(DamageRanges range) => this with
        {
            Min = range.Min, Max = range.Max, CriticalMin = range.CriticalMin, CriticalMax = range.CriticalMax,
        };

        public Settings ScaleDamage(double factor) =>
            WithRanges(Ranges.Scale(factor)) with { ChilledTarget = ChilledTarget?.Scale(factor) };

        /// <summary><paramref name="rows"/>: a context's ailment rows (per minute); <paramref name="get"/>: the merged
        /// caster and skill stats. Base duration 4 s (<see cref="Ailments.IgniteDurationSeconds"/>); the ignite
        /// prohibitions (<see cref="MonsterElementalAilments.CannotInflict"/>) and never_damaging_ailments stop it. faster_burn_% and damaging_ailments_deal_damage_+%_faster multiply the damage
        /// per second and divide the duration (wiki Ignite; PoB IgniteBurnFaster).</summary>
        public static Settings From(IEnumerable<(uint Stat, int Value)> rows, string hand, Func<uint, int> get) =>
            From(rows, hand, get, 0);

        static readonly string[] DpsFromMinInputs = ["per_minute", "faster"];
        static readonly string[] ChanceInputs = ["raw_chance"];
        static readonly string[] BaseDurInputs = ["base_seconds", "increased"];
        static readonly string[] EffSecInputs = ["base_sec", "faster", "dur_mult"];
        static readonly string[] StacksInputs = ["extra"];

        public static Settings From(IEnumerable<(uint Stat, int Value)> rows, string hand, Func<uint, int> get,
            int additionalDurationPct)
        {
            if (MonsterElementalAilments.CannotInflict("ignite", get) || get(Stat.NeverDamagingAilments) != 0) return None;
            var r = rows.ToDictionary(x => x.Stat, x => x.Value);
            bool attackHand = hand is "main_hand" or "off_hand";
            double faster = Faster(get, attackHand);
            if (faster <= 0) return None;
            double Row(string bound, string kind)
            {
                int perMin = r.GetValueOrDefault(Stat.Of($"{bound}_ignite_damage_to_deal_per_minute_from_{kind}_{hand}_damage"));
                double code = perMin / 60.0 * faster;
                return !Quantities.HasOverrides ? code : Quantities.OfDouble("ignite_dps_from_per_minute", code, DpsFromMinInputs, [perMin, faster]);
            }
            // Shaper of Flames: "Hits always Ignite" (always_ignite). Attack and weapon tincture ignite stats apply to weapon hands only.
            bool tinctureWeapon = attackHand && get(Stat.TinctureApplied) != 0;
            long rawChance = (long)get(Stat.BaseChanceToIgnitePct) + get(Stat.ChanceToFreezeShockIgnitePct)
                + (attackHand ? get(Stat.AttackIgniteChancePct) : 0)
                + (tinctureWeapon ? get(Stat.ChanceToIgnitePctWithTincturedWeapons) : 0)
                + (get(Stat.AlwaysIgnite) != 0 || attackHand && get(Stat.LocalHitsAlwaysInflictElementalAilments) != 0 ? 100 : 0);
            int chance = (int)Math.Clamp(rawChance, 0, 100);
            double durInc = (double)get(Stat.IgniteDurationPlusPct) + get(Stat.BaseAllAilmentDurationPlusPct) + additionalDurationPct
                + (tinctureWeapon ? get(Stat.ElementalAilmentDurationPlusPctWithTincturedWeapons) : 0);
            double baseSec = Ailments.IgniteDurationSeconds * Math.Max(0, 1 + durInc / 100);
            double durMult = DurationMultiplier(get);
            double seconds = baseSec / faster * durMult;
            int extraStacks = get(Stat.NumberOfAdditionalIgnitesAllowed);
            int stacks = (int)Math.Clamp(1L + extraStacks, 1, int.MaxValue);
            if (Quantities.HasOverrides)
            {
                chance = (int)Math.Clamp(Quantities.Of("ignite_chance_clamped", chance, ChanceInputs, [rawChance]), 0, 100);
                baseSec = Quantities.OfDouble("ignite_base_duration_seconds", baseSec, BaseDurInputs, [Ailments.IgniteDurationSeconds, durInc]);
                seconds = Quantities.OfDouble("ignite_effective_seconds", baseSec / faster * durMult, EffSecInputs, [baseSec, faster, durMult]);
                stacks = (int)Math.Clamp(Quantities.Of("ignite_stacks_allowed", stacks, StacksInputs, [extraStacks]), 1, int.MaxValue);
            }
            return new(chance, Row("minimum", "non_critical"), Row("maximum", "non_critical"),
                Row("minimum", "critical"), Row("maximum", "critical"), seconds,
                Stacks: stacks,
                FireExposure: get(Stat.IgnitesApplyFireResistancePlus),
                AllDamage: MonsterElementalAilments.AllDamageCan("ignite", get) || tinctureWeapon && get(Stat.AllDamageWithTincturedWeaponsCanIgnite) != 0,
                NeverFromCrit: get(Stat.KeystoneElementalOverload) != 0,
                OnlyFromCrit: get(Stat.KeystoneAilmentCrit) != 0)
            {
                FireCannotIgnite = get(Stat.UniqueFireDamageShocks) != 0,
                ColdCanIgnite = ColdIgniteAllowed(get),
                LightningCanIgnite = LightningIgniteAllowed(get),
                PhysicalCanIgnite = get(Stat.BasePhysicalDamageCanIgnite) != 0,
                ChaosCanIgnite = get(Stat.ChaosDamageCanIgniteChillAndShock) != 0 || get(Stat.BaseChaosDamageCanIgnite) != 0,
                CriticalNeedsIgniteChance = get(Stat.CriticalStrikesDoNotAlwaysIgnite) != 0,
            };
        }
    }

    public static bool ColdIgniteAllowed(Func<uint, int> get) =>
        get(Stat.ColdDamageCanIgnite) != 0 || get(Stat.VirtualColdDamageCanIgnite) != 0
        || get(Stat.UniqueColdDamageIgnites) != 0 || get(Stat.UniqueColdDamageCanAlsoIgnite) != 0;

    public static bool LightningIgniteAllowed(Func<uint, int> get) =>
        get(Stat.LightningDamageCanIgnite) != 0 || get(Stat.VirtualLightningDamageCanIgnite) != 0;

    static readonly string[] FasterInputs = ["faster"];
    static readonly string[] SelfMinusInputs = ["self_minus"];
    static readonly string[] MoreDurInputs = ["more_duration"];

    /// <summary>The "deal damage faster" factor of the attacker's ignites (1 without one).</summary>
    public static double Faster(Func<uint, int> get) => Faster(get, attack: false);

    static double Faster(Func<uint, int> get, bool attack)
    {
        double faster = (double)get(Stat.FasterBurnPct) + get(Stat.DamagingAilmentsDealDamagePlusPctFaster)
            + (attack ? get(Stat.FasterBurnFromAttacksPct) : 0);
        double code = Math.Max(0, 1 + faster / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ignite_faster_multiplier", code, FasterInputs, [faster]);
    }

    /// <summary>The target's base_self_ignite_duration_-% (Fire and Ignite Resistant) on an ignite's duration.</summary>
    public static double SelfDuration(Func<uint, int> target)
    {
        int selfMinus = target(Stat.BaseSelfIgniteDurationMinusPct);
        double code = Math.Max(0, 1 - selfMinus / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ignite_self_duration_multiplier", code, SelfMinusInputs, [selfMinus]);
    }

    /// <summary>Zero-closure overload for monster mod effects on the per-hit hot path.</summary>
    public static double SelfDuration(MonsterModEffects effects)
    {
        int selfMinus = effects[Stat.BaseSelfIgniteDurationMinusPct];
        double code = Math.Max(0, 1 - selfMinus / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ignite_self_duration_multiplier", code, SelfMinusInputs, [selfMinus]);
    }

    /// <summary>Sadism's "Supported Skills have 70% less Duration" on their damaging ailments
    /// (support_faster_ailments_ailment_duration_+%_final). Its "deal damage faster" stat alone shortens the duration
    /// proportionally and raises the damage per second, so without this the ailment's total damage would not fall.</summary>
    public static double DurationMultiplier(Func<uint, int> get)
    {
        int moreDur = get(Stat.SupportFasterAilmentsAilmentDurationPlusPctFinal);
        double code = Math.Max(0, 1 + moreDur / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ailment_faster_duration_multiplier", code, MoreDurInputs, [moreDur]);
    }

    // Spread: its proliferation radius in cells (0: it does not spread). Proliferated: the copy another monster's
    // spreading ignite puts on this one, set again every AI tick (<see cref="Proliferated"/>).
    readonly record struct Ignite(double From, double Until, double DamagePerSecond, bool Aggravated = false, int Spread = 0,
        bool Proliferated = false, int DamageTakenPct = 0, ulong? Source = null, int ConcurrentLimit = 1, long Id = 0,
        KillLootSupport Loot = default, Player? SpreadOwner = null)
    {
        public bool Malediction { get; init; }
        public int PhysicalConversion { get; init; }
    }
    public readonly record struct SpreadingIgnite(double DamagePerSecond, double Until, int Radius, KillLootSupport Loot,
        int DamageTakenPct, Player? Owner)
    {
        public bool Malediction { get; init; }
    }

    public bool HasMalediction(double now)
    {
        if (maledictionCount == 0) return false;
        for (int i = 0; i < active.Count; i++)
        {
            var ignite = active[i];
            if (ignite.Malediction && ignite.From <= now && now < ignite.Until) return true;
        }
        return false;
    }
    readonly List<Ignite> active = [];
    long nextId;
    // The spreading ignites it had when it died: a corpse goes on spreading them until they end (wiki Ignite
    // Proliferation Support: the aura continues through death on intact corpses). They deal no damage.
    List<Ignite> corpse = [];
    double corpseIgnitedUntil = double.NegativeInfinity;

    /// <summary>When an ignite was last applied (Controlled Blaze's "Enemy Ignited Recently" window).</summary>
    public double LastApplied { get; private set; }

    /// <summary>Monotonic id of the latest applied instance (0 when none has been applied).</summary>
    public long LatestAppliedId => nextId;

    /// <summary>How many of the strongest deal damage at once: 1, or Crimson Dance's 8 for bleeds.</summary>
    public int Stacks { get; set; } = 1;

    /// <summary>Whether any active instance was applied at or before <paramref name="maxId"/> (or any active instance when null).</summary>
    public bool HasActiveUpTo(long? maxId)
    {
        if (active.Count == 0) return false;
        if (maxId is not long limit) return true;
        foreach (var ignite in active)
            if (ignite.Id <= limit) return true;
        return false;
    }

    /// <summary>Aggravates every bleed on the monster for its remaining duration (wiki Bleeding).</summary>
    public void Aggravate() => Aggravate(null);

    /// <summary>Aggravates active bleeds applied at or before <paramref name="maxId"/> (or all active bleeds when null).</summary>
    public void Aggravate(long? maxId)
    {
        for (int i = 0; i < active.Count; i++)
            if (maxId is not long limit || active[i].Id <= limit)
                active[i] = active[i] with { Aggravated = true };
    }

    /// <summary>Whether any active bleed at <paramref name="now"/> is at least <paramref name="minAgeSeconds"/> old.</summary>
    public bool HasActiveOlderThan(double now, double minAgeSeconds)
    {
        if (minAgeSeconds <= 0) return false;
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until && now - ignite.From >= minAgeSeconds)
                return true;
        return false;
    }

    /// <summary>Aggravates active bleeds whose elapsed age at <paramref name="now"/> is at least <paramref name="minAgeSeconds"/>.</summary>
    public int AggravateOlderThan(double now, double minAgeSeconds)
    {
        if (minAgeSeconds <= 0) return 0;
        int count = 0;
        for (int i = 0; i < active.Count; i++)
        {
            var ignite = active[i];
            if (ignite.From <= now && now < ignite.Until && !ignite.Aggravated && now - ignite.From >= minAgeSeconds)
            {
                active[i] = ignite with { Aggravated = true };
                count++;
            }
        }
        return count;
    }

    /// <summary>Refreshes every live ignite's remaining duration to its full duration from <paramref name="now"/>
    /// (Wildfire Phloem). Returns true when at least one ignite was refreshed.</summary>
    public bool Refresh(double now)
    {
        bool refreshed = false;
        for (int i = 0; i < active.Count; i++)
        {
            var ig = active[i];
            if (ig.Until <= now) continue;
            double duration = Math.Max(0, ig.Until - ig.From);
            if (duration <= 0) continue;
            active[i] = ig with { From = now, Until = now + duration };
            refreshed = true;
        }
        if (refreshed) RecomputeBounds();
        return refreshed;
    }

    double DealingAt(double at, double aggravatedExtra, out Player? spreadOwner)
    {
        spreadOwner = null;
        int n = active.Count;
        if (n == 0) return 0;
        int limit = Math.Max(1, Stacks);
        if (hasConcurrentIgnites)
        {
            for (int i = 0; i < n; i++)
            {
                var ignite = active[i];
                if (ignite.From <= at && at < ignite.Until && ignite.ConcurrentLimit > limit)
                    limit = ignite.ConcurrentLimit;
            }
        }
        double extra = Math.Max(0, aggravatedExtra);
        double scale = 1 + extra;
        if (limit == 1)
        {
            double strongest = 0;
            for (int i = 0; i < n; i++)
            {
                var ignite = active[i];
                if (ignite.From > at || at >= ignite.Until) continue;
                double dps = ignite.Aggravated && extra > 0 ? ignite.DamagePerSecond * scale : ignite.DamagePerSecond;
                if (dps <= strongest) continue;
                strongest = dps;
                spreadOwner = ignite.Proliferated || ignite.Spread == 0 ? ignite.SpreadOwner : null;
            }
            return strongest;
        }
        var live = new List<Ignite>(n);
        for (int i = 0; i < n; i++)
        {
            var ignite = active[i];
            if (ignite.From <= at && at < ignite.Until) live.Add(ignite);
        }
        return Dealing(live, aggravatedExtra, out spreadOwner);
    }

    // The damage per second of the live instances: the Stacks strongest by effective DPS, where an aggravated bleed
    // scales by (1 + aggravatedExtra) and competes as one instance rather than adding on top of a stronger unaggravated one.
    double Dealing(List<Ignite> live, double aggravatedExtra, out Player? spreadOwner)
    {
        spreadOwner = null;
        if (live.Count == 0) return 0;
        int limit = Math.Max(1, Stacks);
        if (hasConcurrentIgnites)
            foreach (var ignite in live) limit = Math.Max(limit, ignite.ConcurrentLimit);
        double extra = Math.Max(0, aggravatedExtra);
        double Effective(Ignite i) => i.Aggravated && extra > 0 ? i.DamagePerSecond * (1 + extra) : i.DamagePerSecond;
        if (limit == 1)
        {
            double strongest = 0;
            foreach (var ignite in live)
            {
                double dps = Effective(ignite);
                if (dps <= strongest) continue;
                strongest = dps;
                spreadOwner = ignite.Proliferated || ignite.Spread == 0 ? ignite.SpreadOwner : null;
            }
            return strongest;
        }
        double total = 0;
        foreach (var ignite in live.OrderByDescending(Effective).Take(limit))
        {
            if (total == 0 && (ignite.Proliferated || ignite.Spread == 0)) spreadOwner = ignite.SpreadOwner;
            total += Effective(ignite);
        }
        return total;
    }

    bool hasConcurrentIgnites;
    double last, carry;
    int accrued;

    public double AccruedThrough => last;
    public DegenLootSource? DamageLoot { get; private set; }
    public double DamageLootAt { get; private set; }
    public Player? DamageSpreadOwner { get; private set; }

    public DegenLootSource? EarliestLootAt(double now)
    {
        DegenLootSource? earliest = null;
        foreach (var effect in active)
            earliest = DegenLootSource.Include(earliest, effect.From, effect.Until, now, effect.Loot);
        return earliest;
    }

    /// <summary>Settle damage before an effect changes, retaining it for the normal damage-commit tick.</summary>
    public void Accrue(double until, double factor, double aggravatedExtra = 0) =>
        accrued = Advance(until, factor, aggravatedExtra);

    double expiryRate = 1;
    public double ExpiryRate => expiryRate;

    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        for (int i = 0; i < active.Count; i++)
            active[i] = active[i] with { Until = RecipientEffectTime.RetimedDeadline(active[i].Until, now, expiryRate, rate) };
        expiryRate = rate;
        RecomputeBounds();
    }
    public double RemainingBase(double now) => Math.Max(0, Until - now) * expiryRate;

    /// <summary>Discards uncommitted damage without removing or extending the timed instances.</summary>
    public void DiscardDamageCarry() { carry = 0; accrued = 0; }

    /// <summary>The native <c>ignited</c> buff instance on the monster while it burns (BuffDefinitions row 0).</summary>
    /// <summary>The row of the buff that shows the set (its source: BuffSource), null while none (Game.ShowDot).</summary>
    public ushort? Buff;

    /// <summary>The attacking object shown as the buff source (0 for generic self-created ailments).</summary>
    public uint BuffSource;

    /// <summary>Moves the active instances and integration state to a fresh owner without restarting either.</summary>
    public void MoveTo(MonsterIgnites target)
    {
        if (ReferenceEquals(this, target)) return;
        target.active.AddRange(active);
        target.RecomputeBounds();
        target.nextId = Math.Max(target.nextId, nextId);
        target.last = last;
        target.carry = carry;
        target.expiryRate = expiryRate;
        target.Stacks = Stacks;
        target.LastApplied = LastApplied;
        target.DiedBurning = DiedBurning;
        target.BuffSource = BuffSource;
        target.Buff = null;

        active.Clear();
        RecomputeBounds();
        last = 0;
        carry = 0;
        expiryRate = 1;
        Stacks = 1;
        LastApplied = 0;
        DiedBurning = false;
        BuffSource = 0;
        Buff = null;
    }

    public bool Burning => active.Count > 0;
    public bool BurningAt(double now)
    {
        for (int i = 0; i < active.Count; i++)
        {
            var ignite = active[i];
            if (ignite.From <= now && now < ignite.Until) return true;
        }
        return false;
    }

    int spreadPhysicalConversion;

    public void SetLastPhysicalConversion(int percent)
    {
        if (percent > 0 && active.Count > 0)
            active[^1] = active[^1] with { PhysicalConversion = percent };
    }

    public int ActivePhysicalConversion(double now)
    {
        int percent = 0;
        foreach (var ignite in active)
        {
            int conversion = ignite.Proliferated ? spreadPhysicalConversion : ignite.PhysicalConversion;
            if (conversion > percent && ignite.From <= now && now < ignite.Until)
                percent = conversion;
        }
        return percent;
    }

    /// <summary>Nothing burns and no buff is shown.</summary>
    public bool Idle => active.Count == 0 && Buff is null && accrued == 0;

    double activeMaxFrom = double.NegativeInfinity;
    double activeMinUntil = double.PositiveInfinity;
    double activeMaxUntil;
    int damageTakenCount;
    int maledictionCount;

    void RecomputeBounds()
    {
        int n = active.Count;
        if (n == 0)
        {
            activeMaxFrom = double.NegativeInfinity;
            activeMinUntil = double.PositiveInfinity;
            activeMaxUntil = 0;
            damageTakenCount = 0;
            maledictionCount = 0;
            return;
        }
        double maxF = active[0].From, minU = active[0].Until, maxU = minU;
        int dtc = active[0].DamageTakenPct > 0 ? 1 : 0;
        int mc = active[0].Malediction ? 1 : 0;
        for (int i = 1; i < n; i++)
        {
            var ig = active[i];
            if (ig.From > maxF) maxF = ig.From;
            if (ig.Until < minU) minU = ig.Until;
            if (ig.Until > maxU) maxU = ig.Until;
            if (ig.DamageTakenPct > 0) dtc++;
            if (ig.Malediction) mc++;
        }
        activeMaxFrom = maxF;
        activeMinUntil = minU;
        activeMaxUntil = maxU;
        damageTakenCount = dtc;
        maledictionCount = mc;
    }

    /// <summary>When the last of its ignites ends.</summary>
    public double Until => active.Count == 0 ? 0 : activeMaxUntil;

    /// <summary>The strongest damage-taken modifier retained by a currently live ignite.</summary>
    public int DamageTaken(double now)
    {
        if (damageTakenCount == 0) return 0;
        int value = 0;
        for (int i = 0; i < active.Count; i++)
        {
            var ignite = active[i];
            if (ignite.DamageTakenPct > value && ignite.From <= now && now < ignite.Until)
                value = ignite.DamageTakenPct;
        }
        return value;
    }

    /// <summary>Whether this monster or its intact corpse still has an unexpired ignite.</summary>
    public bool IgnitedAt(double now)
    {
        int n = active.Count;
        if (n == 0) return now < corpseIgnitedUntil;
        if (now >= activeMaxFrom && now < activeMinUntil) return true;
        for (int i = 0; i < n; i++)
            if (active[i].From <= now && now < active[i].Until) return true;
        return false;
    }

    /// <summary>The next start or expiry of an ignite after this time.</summary>
    public double NextChangeAt(double now)
    {
        double next = double.PositiveInfinity;
        foreach (var ignite in active)
            if (ignite.From > now) next = Math.Min(next, ignite.From);
            else if (ignite.Until > now) next = Math.Min(next, ignite.Until);
        return next;
    }

    /// <summary>The strongest ignite's damage per second at <paramref name="now"/> (0 when none burns; the
    /// <see cref="Stacks"/> strongest together).</summary>
    public double PerSecond(double now) => DealingAt(now, 0, out _);

    public double StrongestDamagePerSecond(double now)
    {
        double strongest = 0;
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until) strongest = Math.Max(strongest, ignite.DamagePerSecond);
        return strongest;
    }

    /// <summary>A hit that dealt fire damage tries to ignite. Critical hits always do; otherwise the chance rolls, then the
    /// target's avoidance. The damage per second is an independent roll in the context's range, as the incoming
    /// ailments roll theirs (<c>ApplyPlayerAilmentsLocked</c>). True when an ignite was added.</summary>
    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random)
        => TryApply(settings, critical, now, avoid, immune, random, 0, out _);

    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random,
        out double perSecond) => TryApply(settings, critical, now, avoid, immune, random, 0, out perSecond);

    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random,
        int damageTakenPct) => TryApply(settings, critical, now, avoid, immune, random, damageTakenPct, out _);

    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random,
        int damageTakenPct, out double perSecond) =>
        TryApply(settings, critical, now, avoid, immune, random, damageTakenPct, out perSecond, spreadOwner: null, malediction: false);

    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random,
        int damageTakenPct, out double perSecond, Player? spreadOwner) =>
        TryApply(settings, critical, now, avoid, immune, random, damageTakenPct, out perSecond, spreadOwner, malediction: false);

    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random,
        int damageTakenPct, out double perSecond, bool malediction) =>
        TryApply(settings, critical, now, avoid, immune, random, damageTakenPct, out perSecond, spreadOwner: null, malediction: malediction);

    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random,
        int damageTakenPct, out double perSecond, Player? spreadOwner, bool malediction)
    {
        perSecond = 0;
        if (settings.NeverFromCrit) critical = false;
        if (settings.OnlyFromCrit && !critical) return false;
        if (immune || settings.Seconds <= 0
            || (!critical || settings.CriticalNeedsIgniteChance) && !RandomRolls.Chance(settings.Chance, 100, random)
            || avoid > 0 && RandomRolls.Chance(avoid, 100, random)) return false;
        var (min, max) = critical ? (settings.CriticalMin, settings.CriticalMax) : (settings.Min, settings.Max);
        perSecond = min + (Math.Max(min, max) - min) * random.NextDouble();
        return Add(now, perSecond, settings.Seconds, settings.Aggravated, settings.Spread, damageTakenPct,
            settings.Stacks, settings.Loot, settings.Spread > 0 ? spreadOwner : null, malediction);
    }

    /// <summary>An ignite already worked out (its chance rolled, its damage and duration final). True when added.</summary>
    public bool Add(double now, double perSecond, double seconds, bool aggravated = false, int spread = 0) =>
        Add(now, perSecond, seconds, aggravated, spread, 0);

    static long spreadsAdded;
    /// <summary>True once any ignite with a proliferation radius has been added anywhere in the process.</summary>
    public static bool AnySpreadAdded => Volatile.Read(ref spreadsAdded) > 0;

    /// <summary>True when this monster has any active or corpse-retained ignite that might spread.</summary>
    public bool MaySpread => active.Count > 0 || corpse.Count > 0;

    public bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct) =>
        Add(now, perSecond, seconds, aggravated, spread, damageTakenPct, malediction: false);

    public bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct, bool malediction) =>
        Add(now, perSecond, seconds, aggravated, spread, damageTakenPct, 1, default, spreadOwner: null, malediction: malediction);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot) =>
        Add(now, perSecond, seconds, loot, spreadOwner: null);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot, Player? spreadOwner) =>
        Add(now, perSecond, seconds, false, 0, 0, 1, loot, spreadOwner, malediction: false);

    bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct, int concurrentLimit,
        KillLootSupport loot = default, Player? spreadOwner = null, bool malediction = false)
    {
        if (!(perSecond > 0) || !(seconds > 0)) return false;
        double until = now + seconds / expiryRate;
        int radius = Math.Max(0, spread);
        int dtPct = Math.Max(0, damageTakenPct);
        if (radius > 0) Interlocked.Increment(ref spreadsAdded);
        if (active.Count == 0) { last = now; carry = 0; }
        else if (!hasConcurrentIgnites && concurrentLimit <= 1 && Stacks <= 1 && !aggravated && radius == 0 && dtPct == 0 && !malediction && loot == default && spreadOwner is null)
        {
            // Prune strictly-dominated plain old ignites (weaker AND shorter, already past last advance) so active.Count stays O(1) under rapid hits.
            bool pruned = false;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var old = active[i];
                if (old.From <= last && old.Until <= until && old.DamagePerSecond <= perSecond
                    && !old.Aggravated && old.Spread == 0 && old.DamageTakenPct == 0 && !old.Malediction
                    && old.Source is null && old.Loot == default && old.SpreadOwner is null
                    && old.PhysicalConversion == 0 && !old.Proliferated)
                {
                    active.RemoveAt(i);
                    pruned = true;
                }
            }
            if (pruned) RecomputeBounds();
        }
        bool wasEmpty = active.Count == 0;
        active.Add(new(now, until, perSecond, aggravated, radius,
            DamageTakenPct: dtPct, ConcurrentLimit: concurrentLimit, Id: ++nextId, Loot: loot,
            SpreadOwner: spreadOwner) { Malediction = malediction });
        if (wasEmpty)
        {
            activeMaxFrom = now;
            activeMinUntil = until;
            activeMaxUntil = until;
            damageTakenCount = dtPct > 0 ? 1 : 0;
            maledictionCount = malediction ? 1 : 0;
        }
        else
        {
            if (now > activeMaxFrom) activeMaxFrom = now;
            if (until < activeMinUntil) activeMinUntil = until;
            if (until > activeMaxUntil) activeMaxUntil = until;
            if (dtPct > 0) damageTakenCount++;
            if (malediction) maledictionCount++;
        }
        hasConcurrentIgnites |= concurrentLimit > 1;
        LastApplied = now;
        return true;
    }

    /// <summary>Renews a strongest-only damage effect while its source still reaches this actor.</summary>
    public void Renew(double now, double perSecond, double seconds, ulong source) =>
        Renew(now, perSecond, seconds, source, default);

    public void Renew(double now, double perSecond, double seconds, ulong source, KillLootSupport loot)
    {
        if (!(perSecond > 0) || !(seconds > 0)) return;
        double end = now + seconds / expiryRate;
        int index = active.FindIndex(effect => effect.Source == source && effect.Until > now);
        if (index >= 0)
        {
            var current = active[index];
            if (current.DamagePerSecond == perSecond && current.Loot == loot)
            {
                active[index] = current with { Until = end };
                RecomputeBounds();
                return;
            }
            active[index] = current with { Until = now };
        }
        if (active.Count == 0) { last = now; carry = 0; }
        active.Add(new(now, end, perSecond, Source: source, Id: ++nextId, Loot: loot));
        RecomputeBounds();
    }

    /// <summary>The whole damage the strongest ignites deal (<see cref="Dealing"/>) from the last advance to
    /// <paramref name="until"/>, through every start and end in between, times the target's mitigation
    /// <paramref name="factor"/>; the fraction carries to the next advance. Ended ignites are dropped.</summary>
    public int Advance(double until, double factor, double aggravatedExtra = 0) =>
        Advance(until, factor, aggravatedExtra, out _);

    /// <summary>The same advance, also reporting the end of the last cut where the active set dealt positive damage:
    /// not the frame time, and null when no positive mitigated subinterval existed.</summary>
    public int Advance(double until, double factor, double aggravatedExtra, out double? lastDamageAt) =>
        Advance(until, factor, aggravatedExtra, out lastDamageAt, double.PositiveInfinity);

    public int Advance(double until, double factor, double aggravatedExtra, out double? lastDamageAt, double damageToKill)
    {
        lastDamageAt = null;
        int pending = accrued;
        accrued = 0;
        int n = active.Count;
        if (n == 0 || !(until > last)) return pending;
        double safeFactor = Math.Max(0, factor);
        double damage = carry;
        // Fast path (99%+ of frames): no ignite starts or ends strictly inside (last, until) -> single interval, zero alloc.
        bool hasInteriorCut = false;
        for (int i = 0; i < n; i++)
        {
            var ig = active[i];
            if ((last < ig.From && ig.From < until) || (last < ig.Until && ig.Until < until))
            {
                hasInteriorCut = true;
                break;
            }
        }
        if (!hasInteriorCut)
        {
            double mid = (last + until) * 0.5;
            double seconds = until - last;
            double mitigated = DealingAt(mid, aggravatedExtra, out var spreadOwner) * safeFactor;
            if (mitigated > 0 && seconds > 0)
            {
                lastDamageAt = until;
                if (pending + damage < damageToKill)
                {
                    DamageLoot = EarliestLootAt(mid);
                    DamageSpreadOwner = spreadOwner;
                    DamageLootAt = last + Math.Min(seconds, (damageToKill - pending - damage) / mitigated);
                }
            }
            damage += mitigated * seconds;
        }
        else
        {
            var cuts = new List<double>(n * 2 + 2) { last, until };
            for (int i = 0; i < n; i++)
            {
                var ig = active[i];
                if (last < ig.From && ig.From < until) cuts.Add(ig.From);
                if (last < ig.Until && ig.Until < until) cuts.Add(ig.Until);
            }
            cuts.Sort();
            double prev = cuts[0];
            for (int k = 1; k < cuts.Count; k++)
            {
                double cur = cuts[k];
                if (cur <= prev) continue;
                double mid = (prev + cur) * 0.5;
                double seconds = cur - prev;
                double mitigated = DealingAt(mid, aggravatedExtra, out var spreadOwner) * safeFactor;
                if (mitigated > 0 && seconds > 0)
                {
                    lastDamageAt = cur;
                    if (pending + damage < damageToKill)
                    {
                        DamageLoot = EarliestLootAt(mid);
                        DamageSpreadOwner = spreadOwner;
                        DamageLootAt = prev + Math.Min(seconds, (damageToKill - pending - damage) / mitigated);
                    }
                }
                damage += mitigated * seconds;
                prev = cur;
            }
        }
        last = until;
        if (activeMinUntil <= until)
        {
            for (int i = active.Count - 1; i >= 0; i--)
                if (active[i].Until <= until) active.RemoveAt(i);
            RecomputeBounds();
        }
        int whole = (int)Math.Min(int.MaxValue, Math.Floor(Math.Max(0, damage)));
        carry = active.Count == 0 ? 0 : damage - whole;
        return (int)Math.Min(int.MaxValue, (long)pending + whole);
    }

    /// <summary>Ends a dead monster's ignites. <paramref name="burnt"/>: its ignite killed it, so it died ignited even if
    /// that ignite ran out in the same advance.</summary>
    public void Clear(bool burnt = false)
    {
        DiedBurning |= burnt || Burning;
        if (active.Count > 0)
        {
            corpseIgnitedUntil = Math.Max(corpseIgnitedUntil, activeMaxUntil);
            corpse = active.Where(i => i.Spread > 0 && !i.Proliferated).ToList();
        }
        active.Clear();
        RecomputeBounds();
        carry = 0;
        accrued = 0;
        DamageSpreadOwner = null;
    }

    /// <summary>Drops a corpse's retained spreading ignites (shattered or consumed: nothing left to spread from).</summary>
    public void RetireCorpse()
    {
        corpse = [];
        corpseIgnitedUntil = double.NegativeInfinity;
    }

    /// <summary>Its own live ignites that spread (a corpse's included): each an aura of its own radius in cells.</summary>
    public IEnumerable<(double DamagePerSecond, double Until, int Radius)> Spreads(double now) =>
        LootSpreads(now).Select(i => (i.DamagePerSecond, i.Until, i.Radius));

    /// <summary>The widest radius of its own ignites (0: none spreads), for the log.</summary>
    public int SpreadRadius => active.Where(i => !i.Proliferated).Select(i => i.Spread).DefaultIfEmpty().Max();

    public IEnumerable<(SpreadingIgnite Spread, int PhysicalConversion)> SpreadingIgnitesWithPhysicalConversion(double now)
    {
        // Pair conversion with the original projection, which also carries the spread owner's existing modifiers.
        using var spreads = SpreadingIgnites(now).GetEnumerator();
        foreach (var ignite in active.Count > 0 ? active : corpse)
            if (CanSpread(ignite, now) && spreads.MoveNext())
                yield return (spreads.Current, ignite.PhysicalConversion);
    }

    static bool CanSpread(Ignite ignite, double now) =>
        ignite.Spread > 0 && !ignite.Proliferated && ignite.From <= now && now < ignite.Until;

    public bool ApplySpreadWithPhysicalConversion(SpreadingIgnite? source, int physicalConversion, double now)
    {
        bool applied = ApplySpread(source, now);
        spreadPhysicalConversion = source is not null ? physicalConversion : 0;
        return applied;
    }

    public IEnumerable<(double DamagePerSecond, double Until, int Radius, KillLootSupport Loot)> LootSpreads(double now) =>
        SpreadingIgnites(now).Select(i => (i.DamagePerSecond, i.Until, i.Radius, i.Loot));

    public IEnumerable<SpreadingIgnite> SpreadingIgnites(double now)
    {
        foreach (var i in active.Count > 0 ? active : corpse)
            if (i.Spread > 0 && !i.Proliferated && i.From <= now && now < i.Until)
                yield return new(i.DamagePerSecond, i.Until, i.Spread, i.Loot, i.DamageTakenPct, i.SpreadOwner) { Malediction = i.Malediction };
    }

    /// <summary>Ignite proliferation (wiki Elemental proliferation): the strongest spreading ignite that reaches this
    /// monster burns it at the same damage per second until that one ends, like an aura, competing with its own ignites
    /// (only the strongest deals damage). The copy does not spread and is not a new ignite (LastApplied stays). Null takes
    /// it off: the old copy ends at <paramref name="now"/>, so the next advance still counts it up to then. True when a
    /// new copy started.</summary>
    public bool Proliferated((double DamagePerSecond, double Until)? source, double now) => Proliferated(source, now, default);

    public bool Proliferated((double DamagePerSecond, double Until)? source, double now, KillLootSupport loot)
        => ApplySpread(source is { } s ? new SpreadingIgnite(s.DamagePerSecond, s.Until, 0, loot, 0, null) : null, now);

    public bool ApplySpread(SpreadingIgnite? source, double now)
    {
        int at = active.FindIndex(i => i.Proliferated && i.Until > now);
        if (at >= 0)
        {
            var current = active[at];
            if (source is { } same && same.DamagePerSecond == current.DamagePerSecond && same.Until == current.Until
                && same.Loot == current.Loot && same.DamageTakenPct == current.DamageTakenPct && same.Owner == current.SpreadOwner
                && same.Malediction == current.Malediction)
                return false;
            active[at] = current with { Until = now };
            RecomputeBounds();
        }
        if (source is not { } s || !(s.DamagePerSecond > 0) || !(s.Until > now)) return false;
        if (active.Count == 0) { last = now; carry = 0; }
        active.Add(new(now, s.Until, s.DamagePerSecond, Proliferated: true, Id: ++nextId, Loot: s.Loot,
            DamageTakenPct: s.DamageTakenPct, SpreadOwner: s.Owner) { Malediction = s.Malediction });
        RecomputeBounds();
        return true;
    }

    /// <summary>It was ignited when it died (its ignites were cleared): the kill was of an ignited enemy.</summary>
    public bool DiedBurning { get; private set; }
}
