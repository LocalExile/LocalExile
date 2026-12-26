using GameServer.Modding;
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
    /// <summary>Whether ticks record which skills' ignites dealt them (<see cref="TakeShares"/>); set by a caller with a
    /// damage-over-time subscriber, so an unobserved set pays nothing.</summary>
    public bool TrackSkills
    {
        get => trackSkills;
        // Turning it off forgets what was recorded, so a later observed tick never reports a stale share.
        set { if (!value) shares?.Clear(); trackSkills = value; }
    }
    bool trackSkills;
    // Allocated the first time an observed tick records a share: a monster nobody watches never pays for it.
    DamageShares? shares;

    /// <summary>Splits <paramref name="total"/>, the damage the advances since the last take returned, among the skills
    /// whose ignites dealt it.</summary>
    public void TakeShares(int total, List<(string? Skill, int Damage)> parts)
    {
        if (shares is null) { parts.Clear(); if (total > 0) parts.Add((null, total)); return; }
        shares.Take(total, parts);
    }

    /// <summary>The same split, each part keeping the owner of the ignite that dealt it (its spread owner; null for the
    /// set's own, credited to the set's owner).</summary>
    public void TakeShares(int total, List<(Player? Owner, string? Skill, int Damage)> parts)
    {
        if (shares is null) { parts.Clear(); if (total > 0) parts.Add((null, null, total)); return; }
        shares.Take(total, parts);
    }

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
        public int RuptureTimePassedPercent { get; init; } = MonsterRuptures.DefaultTimePassedPercent;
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
        /// <summary>Its target takes the ignite's damage as chaos damage (Blackflame). It is still worked out as fire damage.</summary>
        public bool TakenAsChaos { get; init; }
        public bool KillCreditOnly { get; init; }
        public bool CriticalNeedsIgniteChance { get; init; }
        public DamageRanges? ChilledTarget { get; init; }
        public ControlledBlazeProfile? ControlledBlaze { get; init; }
        public KillLootSupport Loot { get; init; }
        public int DoubleDamageChance { get; init; }
        /// <summary>The spread radius (cells) of the weapon that hits; <see cref="Spread"/> takes the largest source.</summary>
        public int WeaponSpread { get; init; }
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
            if (MonsterElementalAilments.CannotInflict("ignite", get) || get(Stat.NeverAnyAilment) != 0
                || get(Stat.NeverDamagingAilments) != 0 || get(Stat.DealNoIgniteDamageOverTime) != 0
                || DamageStats.ProhibitedOverTime(DamageType.Fire, get)) return None;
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
                FireCannotIgnite = !FireIgniteAllowed(get),
                DoubleDamageChance = Math.Clamp(get(Stat.IgniteDamagePlus100PctFinalChance), 0, 100),
                ColdCanIgnite = ColdIgniteAllowed(get),
                LightningCanIgnite = LightningIgniteAllowed(get),
                PhysicalCanIgnite = get(Stat.BasePhysicalDamageCanIgnite) != 0,
                ChaosCanIgnite = get(Stat.ChaosDamageCanIgniteChillAndShock) != 0 || get(Stat.BaseChaosDamageCanIgnite) != 0,
                CriticalNeedsIgniteChance = get(Stat.CriticalStrikesDoNotAlwaysIgnite) != 0 || get(Stat.CannotFreezeShockIgniteOnCritical) != 0,
            };
        }
    }

    public static bool FireIgniteAllowed(Func<uint, int> get) =>
        get(Stat.UniqueFireDamageShocks) == 0 && get(Stat.FireDamageCannotIgnite) == 0
        && get(Stat.VirtualFireDamageCannotIgnite) == 0;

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

    internal static double Faster(Func<uint, int> get, bool attack)
    {
        double faster = (double)get(Stat.FasterBurnPct)
            + get(Stat.DamagingAilmentsDealDamagePlusPctFaster)
            + (attack ? get(Stat.FasterBurnFromAttacksPct) : 0);
        double rate = Math.Max(0, 1 + faster / 100.0);
        if (Quantities.HasOverrides)
            rate = Quantities.OfDouble("ignite_faster_multiplier", rate, FasterInputs, [faster]);
        // Client 3.29 (0x1425e40a0 / 0x142802480): slower burn divides DPS and multiplies duration by (1 + slower / 100).
        double slower = 1 + get(Stat.IgniteSlowerBurnPct) / 100.0;
        return slower > 0 ? rate / slower : 0;
    }

    /// <summary>The target's ignite, elemental and all-ailment duration modifiers.</summary>
    public static double SelfDuration(Func<uint, int> target)
    {
        int selfMinus = MonsterElementalAilments.DurationReduction(target, Stat.BaseSelfIgniteDurationMinusPct);
        double code = Math.Max(0, 1 - selfMinus / 100.0);
        if (Quantities.HasOverrides)
            code = Quantities.OfDouble("ignite_self_duration_multiplier", code, SelfMinusInputs, [selfMinus]);
        return code * Math.Max(0, 1 + target(Stat.SelfIgniteDurationPlusPctFinal) / 100d);
    }

    /// <summary>Sadism's "Supported Skills have 70% less Duration" (support_faster_ailments_ailment_duration_+%_final)
    /// and Swift Affliction's "Supported Skills have 25% less Duration"
    /// (support_swift_affliction_skill_effect_and_damaging_ailment_duration_+%_final) on their damaging ailments.</summary>
    public static double DurationMultiplier(Func<uint, int> get)
    {
        int moreDur = get(Stat.SupportFasterAilmentsAilmentDurationPlusPctFinal);
        double code = Math.Max(0, 1 + moreDur / 100.0);
        if (Quantities.HasOverrides)
            code = Quantities.OfDouble("ailment_faster_duration_multiplier", code, MoreDurInputs, [moreDur]);
        int swiftDur = get(Stat.SupportSwiftAfflictionSkillEffectAndDamagingAilmentDurationPlusPctFinal);
        return swiftDur == 0 ? code : code * Math.Max(0, 1 + swiftDur / 100.0);
    }

    // Spread: its proliferation radius in cells (0: it does not spread). Proliferated: the copy another monster's
    // spreading ignite puts on this one, set again every AI tick (<see cref="Proliferated"/>).
    readonly record struct Ignite(double From, double Until, double DamagePerSecond, bool Aggravated = false, int Spread = 0,
        bool Proliferated = false, int DamageTakenPct = 0, ulong? Source = null, int ConcurrentLimit = 1, long Id = 0,
        KillLootSupport Loot = default, Player? SpreadOwner = null)
    {
        public bool Malediction { get; init; }
        public int PhysicalConversion { get; init; }
        public double BaseSeconds { get; init; }
        public bool TakenAsChaos { get; init; }
        public bool KillCreditOnly { get; init; }
        public bool PreventsWitherExpiry { get; init; }
        /// <summary>The skill that applied it (the ambient damage source's), for damage reports.</summary>
        public string? Skill { get; init; }
        // Whose ignite a proliferated copy comes from, over every monster it passed.
        public MonsterIgnites? Holder { get; init; }
        public uint ActorSource { get; init; }
    }
    public readonly record struct SpreadingIgnite(double DamagePerSecond, double Until, int Radius, KillLootSupport Loot,
        int DamageTakenPct, Player? Owner)
    {
        public bool Malediction { get; init; }
        public bool TakenAsChaos { get; init; }
        public bool KillCreditOnly { get; init; }
        public bool PreventsWitherExpiry { get; init; }
        public string? Skill { get; init; }
        /// <summary>The ignites it is one of, for the copies of it that spread on.</summary>
        public MonsterIgnites? Holder { get; init; }
    }

    public bool HasMalediction(double now)
    {
        foreach (var ignite in active)
            if (ignite.Malediction && ignite.From <= now && now < ignite.Until) return true;
        return false;
    }
    readonly List<Ignite> active = [];
    long nextId;
    // The spreading ignites it had when it died: a corpse goes on spreading them until they end (wiki Ignite
    // Proliferation Support: the aura continues through death on intact corpses). They deal no damage.
    List<Ignite> corpse = [];

    // The copy that spreads on from here, while it is alive (ProliferatedCopiesSpread). Kept when that ignite runs out, until
    // the next proliferation has asked its holder for another one.
    Ignite? carried;
    double corpseIgnitedUntil = double.NegativeInfinity;

    /// <summary>When an ignite was last applied (Controlled Blaze's "Enemy Ignited Recently" window).</summary>
    public double LastApplied { get; private set; } = double.NegativeInfinity;

    /// <summary>Monotonic id of the latest applied instance (0 when none has been applied).</summary>
    public long LatestAppliedId => nextId;

    /// <summary>How many of the strongest deal damage at once: 1, or Crimson Dance's 8 for bleeds.</summary>
    public int Stacks { get; set; } = 1;

    public int StackLimitAt(double now)
    {
        int limit = Math.Max(1, Stacks);
        if (hasConcurrentIgnites)
            foreach (var effect in active)
                if (effect.From <= now && now < effect.Until) limit = Math.Max(limit, effect.ConcurrentLimit);
        return limit;
    }

    /// <summary>The earliest start or expiry strictly after <paramref name="after"/> of an instance raising the stack limit.</summary>
    public double NextStackLimitChangeAt(double after)
    {
        double next = double.PositiveInfinity;
        if (!hasConcurrentIgnites) return next;
        foreach (var effect in active)
        {
            if (effect.ConcurrentLimit <= 1) continue;
            if (effect.From > after) next = Math.Min(next, effect.From);
            else if (effect.Until > after) next = Math.Min(next, effect.Until);
        }
        return next;
    }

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
            // Proliferation and renewed ground effects follow their source's clock.
            if (ig.From > now || ig.Until <= now || ig.BaseSeconds <= 0) continue;
            active[i] = ig with { Until = now + ig.BaseSeconds / expiryRate };
            refreshed = true;
        }
        return refreshed;
    }

    // The damage per second of the live instances: the Stacks strongest by effective DPS, where an aggravated bleed
    // scales by (1 + aggravatedExtra) and competes as one instance rather than adding on top of a stronger unaggravated one.
    double Dealing(List<Ignite> live, double aggravatedExtra, out Player? spreadOwner)
    {
        spreadOwner = null;
        if (live.Count == 0) return 0;
        int limit = DealingLimit(live);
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
                spreadOwner = ignite.SpreadOwner;
            }
            return strongest;
        }
        double total = 0;
        foreach (var ignite in live.OrderByDescending(Effective).Take(limit))
        {
            if (total == 0) spreadOwner = ignite.SpreadOwner;
            total += Effective(ignite);
        }
        return total;
    }

    void DealingSplit(List<Ignite> live, double nonChaosFactor, double chaosFactor, double aggravatedExtra,
        out double nonChaosRate, out double chaosRate, out Player? spreadOwner)
    {
        nonChaosRate = 0;
        chaosRate = 0;
        spreadOwner = null;
        if (live.Count == 0) return;
        int limit = DealingLimit(live);
        double extra = Math.Max(0, aggravatedExtra);
        double Mitigated(Ignite i)
        {
            double dps = i.Aggravated && extra > 0 ? i.DamagePerSecond * (1 + extra) : i.DamagePerSecond;
            return dps * (i.TakenAsChaos ? chaosFactor : nonChaosFactor);
        }
        if (limit == 1)
        {
            double strongest = 0;
            bool strongestChaos = false;
            foreach (var ignite in live)
            {
                double dps = Mitigated(ignite);
                if (dps <= strongest) continue;
                strongest = dps;
                strongestChaos = ignite.TakenAsChaos;
                spreadOwner = ignite.SpreadOwner;
            }
            if (strongestChaos) chaosRate = strongest;
            else nonChaosRate = strongest;
            return;
        }
        bool first = true;
        foreach (var ignite in live.OrderByDescending(Mitigated).Take(limit))
        {
            double dps = Mitigated(ignite);
            if (first && dps > 0)
            {
                spreadOwner = ignite.SpreadOwner;
                first = false;
            }
            if (ignite.TakenAsChaos) chaosRate += dps;
            else nonChaosRate += dps;
        }
    }

    // Records who dealt a cut: the same Stacks strongest by mitigated rate that Dealing and DealingSplit pick, each skill's
    // share of the seconds. Unsplit, one factor serves every ignite (as in Dealing).
    void AddShares(List<Ignite> live, double aggravatedExtra, double factor, double chaosFactor, bool split, double seconds)
    {
        double extra = Math.Max(0, aggravatedExtra);
        double Rate(Ignite i)
        {
            double dps = i.Aggravated && extra > 0 ? i.DamagePerSecond * (1 + extra) : i.DamagePerSecond;
            return dps * (split && i.TakenAsChaos ? chaosFactor : factor);
        }
        int limit = DealingLimit(live);
        foreach (var ignite in live.OrderByDescending(Rate).Take(limit))
            (shares ??= new()).Add(ignite.SpreadOwner, ignite.Skill, Rate(ignite) * seconds);
    }

    int DealingLimit(List<Ignite> live)
    {
        int limit = Math.Max(1, Stacks);
        if (hasConcurrentIgnites)
            foreach (var ignite in live) limit = Math.Max(limit, ignite.ConcurrentLimit);
        return limit;
    }

    bool hasConcurrentIgnites;
    bool hasTakenAsChaos;
    double last, carry, chaosCarry;
    int accrued, accruedChaos;
    List<(double Fire, double Chaos, Player? Owner)>? accruedSources;

    /// <summary>Whether any active, accrued or carried ignite damage is taken as chaos damage.</summary>
    public bool HasTakenAsChaos => hasTakenAsChaos || accruedChaos > 0 || chaosCarry > 0;

    public double AccruedThrough => last;
    public DegenLootSource? DamageLoot { get; private set; }
    public double DamageLootAt { get; private set; }
    public Player? DamageSpreadOwner { get; private set; }

    /// <summary>Consume the committed tick's source, so an expired ignite does not retain its player.</summary>
    public Player? TakeDamageSpreadOwner()
    {
        var owner = DamageSpreadOwner;
        DamageSpreadOwner = null;
        return owner;
    }

    // Repair only roundoff below an integer. The next source, early settlement and the
    // final tick must all see the same whole points, independently for each damage type.
    static double SnapDamage(double value)
    {
        double nearest = Math.Round(value);
        return nearest > value && nearest - value <= 1e-10 ? nearest : value;
    }

    // A refresh can cross several sources before the damage commits. Life and shield are
    // only known at commit, so keep cumulative whole damage at each change of owner.
    void RememberSource(double fire, double chaos, Player? owner)
    {
        // Match the committed int total and its separately capped chaos component,
        // including when MoveTo appends a second set of already accrued damage.
        chaos = Math.Min(int.MaxValue, chaos);
        fire = Math.Min(int.MaxValue - chaos, fire);
        if (fire + chaos <= 0) return;
        if (accruedSources is { Count: > 0 })
        {
            var previous = accruedSources[^1];
            if (previous.Fire == fire && previous.Chaos == chaos) return;
            if (ReferenceEquals(previous.Owner, owner))
            {
                accruedSources[^1] = (fire, chaos, owner);
                return;
            }
        }
        (accruedSources ??= []).Add((fire, chaos, owner));
    }

    static double ToLife(double fire, double chaos, double shield, bool bypass) =>
        bypass ? chaos + Math.Max(0, fire - shield) : Math.Max(0, fire + chaos - shield);

    void ResolveAccruedSource(double life, double shield, bool bypass)
    {
        if (accruedSources is null) return;
        foreach (var part in accruedSources)
            if (ToLife(part.Fire, part.Chaos, shield, bypass) >= life)
            {
                DamageSpreadOwner = part.Owner;
                break;
            }
        accruedSources = null;
    }

    public DegenLootSource? EarliestLootAt(double now)
    {
        DegenLootSource? earliest = null;
        foreach (var effect in active)
            earliest = DegenLootSource.Include(earliest, effect.From, effect.Until, now, effect.Loot);
        return earliest;
    }

    /// <summary>Settle damage before an effect changes, retaining it for the normal damage-commit tick.</summary>
    public void Accrue(double until, double factor, double aggravatedExtra = 0) =>
        accrued = AdvanceSingle(until, factor, aggravatedExtra, out _, double.PositiveInfinity, accruing: true);

    /// <summary>Settle damage when active ignites may be split between non-chaos and chaos damage taken.</summary>
    public void Accrue(double until, double nonChaosFactor, double chaosFactor, double aggravatedExtra = 0)
    {
        accrued = AdvanceSplit(until, nonChaosFactor, chaosFactor, aggravatedExtra, out int chaos, out _,
            double.PositiveInfinity, 0, true, accruing: true);
        accruedChaos = chaos;
    }

    double expiryRate = 1;
    public double ExpiryRate => expiryRate;

    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        for (int i = 0; i < active.Count; i++)
            if (!active[i].Proliferated)
                active[i] = active[i] with { Until = RecipientEffectTime.RetimedDeadline(active[i].Until,
                    Math.Max(active[i].From, now), expiryRate, rate) };
        expiryRate = rate;
    }
    public double RemainingBase(double now) => Math.Max(0, Until - now) * expiryRate;

    /// <summary>Discards uncommitted damage without removing or extending the timed instances.</summary>
    public void DiscardDamageCarry()
    {
        carry = chaosCarry = 0;
        accrued = accruedChaos = 0;
        accruedSources = null;
        shares?.Clear();
        DamageSpreadOwner = null;
    }

    /// <summary>The native <c>ignited</c> buff instance on the monster while it burns (BuffDefinitions row 0).</summary>
    /// <summary>The row of the buff that shows the set (its source: BuffSource), null while none (Game.ShowDot).</summary>
    public ushort? Buff;

    /// <summary>The attacking object shown as the buff source (0 for generic self-created ailments).</summary>
    public uint BuffSource;

    /// <summary>The proliferation radius the shown buff went with (0: an ordinary buff, not an aura source).</summary>
    public int BuffAura;

    /// <summary>When the shown buff's timer runs out, on the area's clock.</summary>
    public double BuffUntil;

    /// <summary>The <see cref="ExpiryRate"/> the shown buff went with (the client counts at the current one).</summary>
    public double BuffRate = 1;

    /// <summary>The BuffVisuals row the shown buff went with, kept so a radius-only refresh keeps its art.</summary>
    public ushort? BuffVisual;

    /// <summary>Moves the active instances and integration state to a fresh owner without restarting either.</summary>
    public void MoveTo(MonsterIgnites target)
    {
        if (ReferenceEquals(this, target)) return;
        target.active.AddRange(active);
        target.carried = carried;
        carried = null;
        target.nextId = Math.Max(target.nextId, nextId);
        target.last = last;
        target.carry = carry;
        target.chaosCarry = chaosCarry;
        bool empty = target.accrued == 0 && target.accruedChaos == 0;
        if (empty)
            target.accruedSources = accruedSources;
        else if (accrued > 0)
        {
            int fire = target.accrued - target.accruedChaos;
            target.RememberSource(fire, target.accruedChaos, target.DamageSpreadOwner);
            if (accruedSources is not null)
                foreach (var part in accruedSources)
                    target.RememberSource(fire + part.Fire, target.accruedChaos + part.Chaos, part.Owner);
        }
        accruedSources = null;
        if (accrued > 0 || empty) target.DamageSpreadOwner = DamageSpreadOwner;
        target.accrued = (int)Math.Min(int.MaxValue, (long)target.accrued + accrued);
        target.accruedChaos = (int)Math.Min(int.MaxValue, (long)target.accruedChaos + accruedChaos);
        target.hasConcurrentIgnites |= hasConcurrentIgnites;
        target.hasTakenAsChaos |= hasTakenAsChaos;
        target.DamageLoot = DamageLoot;
        target.DamageLootAt = DamageLootAt;
        target.expiryRate = expiryRate;
        target.Stacks = Stacks;
        target.LastApplied = LastApplied;
        target.DiedBurning = DiedBurning;
        target.BuffSource = BuffSource;
        target.Buff = null;
        if (shares is not null) shares.MoveTo(target.shares ??= new());
        target.BuffAura = 0;
        target.BuffUntil = 0;
        target.BuffVisual = null;

        active.Clear();
        last = 0;
        carry = 0;
        chaosCarry = 0;
        accrued = 0;
        accruedChaos = 0;
        hasConcurrentIgnites = false;
        hasTakenAsChaos = false;
        DamageLoot = null;
        DamageLootAt = 0;
        DamageSpreadOwner = null;
        expiryRate = 1;
        Stacks = 1;
        LastApplied = double.NegativeInfinity;
        DiedBurning = false;
        BuffSource = 0;
        Buff = null;
        BuffAura = 0;
        BuffUntil = 0;
        BuffVisual = null;
    }

    public bool Burning => active.Count > 0;
    public bool BurningAt(double now)
    {
        for (int i = 0; i < active.Count; i++)
            if (active[i].From <= now && now < active[i].Until) return true;
        return false;
    }

    public void SetLastPhysicalConversion(int percent)
    {
        if (percent > 0 && active.Count > 0)
            active[^1] = active[^1] with { PhysicalConversion = percent };
    }

    /// <summary>The ignite just added is taken as chaos damage.</summary>
    public void SetLastTakenAsChaos()
    {
        if (active.Count == 0) return;
        active[^1] = active[^1] with { TakenAsChaos = true };
        hasTakenAsChaos = true;
    }

    /// <summary>The ignite just added prevents Withered from expiring on its target.</summary>
    public void SetLastPreventsWitherExpiry()
    {
        if (active.Count > 0) active[^1] = active[^1] with { PreventsWitherExpiry = true };
    }

    /// <summary>Records the attacking entity id on the ignite just added so buff attribution follows expiry.</summary>
    public void SetLastActorSource(uint actor)
    {
        if (actor != 0 && active.Count > 0)
            active[^1] = active[^1] with { ActorSource = actor };
    }

    /// <summary>Whether the strongest ignite live at <paramref name="now"/> is taken as chaos damage.</summary>
    public bool TakenAsChaosAt(double now)
    {
        double strongest = 0;
        bool chaos = false;
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until && ignite.DamagePerSecond > strongest)
                (strongest, chaos) = (ignite.DamagePerSecond, ignite.TakenAsChaos);
        return chaos;
    }

    public int ActivePhysicalConversion(double now)
    {
        int percent = 0;
        foreach (var ignite in active)
        {
            int conversion = ignite.PhysicalConversion;
            if (conversion > percent && ignite.From <= now && now < ignite.Until)
                percent = conversion;
        }
        return percent;
    }

    /// <summary>Nothing burns and no buff is shown.</summary>
    public bool Idle => active.Count == 0 && Buff is null && accrued == 0 && accruedChaos == 0;

    /// <summary>Runs out the active ignites without dealing damage (a broken-out Legion shell): no expiry damage
    /// while the monster is out of target selection.</summary>
    public void ExpireWithoutDamage(double until)
    {
        Advance(until, 0);
        DamageSpreadOwner = null;
    }

    /// <summary>When the last of its ignites ends.</summary>
    public double Until
    {
        get
        {
            double until = active.Count == 0 ? 0 : double.MinValue;
            foreach (var ignite in active) until = Math.Max(until, ignite.Until);
            return until;
        }
    }

    /// <summary>The strongest damage-taken modifier retained by a currently live ignite.</summary>
    public int DamageTaken(double now)
    {
        int value = 0;
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until) value = Math.Max(value, ignite.DamageTakenPct);
        return value;
    }

    // Count overlapping ignites once, clipping partial ticks before Advance removes expired effects.
    public double IgnitedSeconds(double from, double until)
    {
        if (from >= until || active.Count == 0) return 0;
        if (active.Count == 1)
        {
            var only = active[0];
            return Math.Max(0, Math.Min(until, only.Until) - Math.Max(from, only.From));
        }
        bool ordered = true;
        for (int i = 1; i < active.Count; i++)
            if (active[i].From < active[i - 1].From) { ordered = false; break; }
        double seconds = 0;
        if (ordered)
        {
            for (int i = 0; i < active.Count; i++)
            {
                var ignite = active[i];
                seconds += Math.Max(0, Math.Min(until, ignite.Until) - Math.Max(from, ignite.From));
                from = Math.Max(from, ignite.Until);
                if (from >= until) break;
            }
            return seconds;
        }
        foreach (var ignite in active.OrderBy(i => i.From))
        {
            seconds += Math.Max(0, Math.Min(until, ignite.Until) - Math.Max(from, ignite.From));
            from = Math.Max(from, ignite.Until);
            if (from >= until) break;
        }
        return seconds;
    }

    /// <summary>Whether this monster or its intact corpse still has an unexpired ignite.</summary>
    public bool IgnitedAt(double now)
    {
        if (active.Count == 0)
        {
            if (now < corpseIgnitedUntil) return true;
            // A copy that spreads on lasts while the monster it comes from has an ignite that spreads, and only while they
            // do spread on.
            if (!ProliferatedCopiesSpread) return false;
            if (carried is { Holder: { } first } && first.SpreadsAt(now)) return true;
            foreach (var ignite in corpse) // no lambda: every hit asks this
                if (ignite.Proliferated && ignite.Holder is { } holder && holder.SpreadsAt(now)) return true;
            return false;
        }
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until) return true;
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
    public double PerSecond(double now) => Dealing(active.Where(i => i.From <= now && now < i.Until).ToList(), 0, out _);

    public double StrongestDamagePerSecond(double now)
    {
        double strongest = 0;
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until) strongest = Math.Max(strongest, ignite.DamagePerSecond);
        return strongest;
    }

    public bool TryGetStrongestActorSource(double now, out uint source)
    {
        double strongest = -1;
        source = 0;
        bool found = false;
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until && ignite.DamagePerSecond > strongest)
            {
                strongest = ignite.DamagePerSecond;
                source = ignite.ActorSource;
                found = true;
            }
        return found;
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
        if (!Ignites(settings, critical, avoid, immune, random)) return false;
        var (min, max) = critical ? (settings.CriticalMin, settings.CriticalMax) : (settings.Min, settings.Max);
        perSecond = min + (Math.Max(min, max) - min) * random.NextDouble();
        if (settings.DoubleDamageChance > 0 && RandomRolls.Chance(settings.DoubleDamageChance, 100, random))
            perSecond *= 2;
        // The area tick can run on a different party member. The original ignite and its copies
        // both need the source player when the winning damage is credited.
        bool added = Add(now, perSecond, settings.Seconds, settings.Aggravated, settings.Spread, damageTakenPct,
            settings.Stacks, settings.Loot, spreadOwner, malediction, settings.KillCreditOnly);
        if (added && settings.TakenAsChaos) SetLastTakenAsChaos();
        if (added && settings.PreventsWitherExpiry) SetLastPreventsWitherExpiry();
        return added;
    }

    static bool Ignites(Settings settings, bool critical, int avoid, bool immune, Random random) =>
        (critical || !settings.OnlyFromCrit) && !immune && settings.Seconds > 0
        && (critical && !settings.CriticalNeedsIgniteChance || RandomRolls.Chance(settings.Chance, 100, random))
        && !(avoid > 0 && RandomRolls.Chance(avoid, 100, random));

    /// <summary>A killing hit that shattered it: when it would have ignited, the monster died ignited
    /// (<see cref="DiedBurning"/>), with nothing left to burn. <paramref name="settings"/> as <see cref="TryApply(Settings, bool, double, int, bool, Random)"/> takes them.</summary>
    public bool KilledBy(Settings settings, bool critical, int avoid, bool immune, Random random)
    {
        if (settings.NeverFromCrit) critical = false;
        if (!((critical ? Math.Max(settings.CriticalMin, settings.CriticalMax) : Math.Max(settings.Min, settings.Max)) > 0)
            || !Ignites(settings, critical, avoid, immune, random)) return false;
        return DiedBurning = true;
    }

    /// <summary>An ignite already worked out (its chance rolled, its damage and duration final). True when added.</summary>
    public bool Add(double now, double perSecond, double seconds, bool aggravated = false, int spread = 0) =>
        Add(now, perSecond, seconds, aggravated, spread, 0);

    static long spreadsAdded;
    /// <summary>True once any ignite with a proliferation radius has been added anywhere in the process.</summary>
    public static bool AnySpreadAdded => Volatile.Read(ref spreadsAdded) > 0;

    /// <summary>True when this monster has any active or corpse-retained ignite that might spread.</summary>
    public bool MaySpread => active.Count > 0 || corpse.Count > 0 || carried is not null && ProliferatedCopiesSpread;

    public bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct) =>
        Add(now, perSecond, seconds, aggravated, spread, damageTakenPct, malediction: false);

    public bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct, bool malediction) =>
        Add(now, perSecond, seconds, aggravated, spread, damageTakenPct, 1, default, spreadOwner: null, malediction: malediction);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot) =>
        Add(now, perSecond, seconds, loot, spreadOwner: null);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot, Player? spreadOwner) =>
        Add(now, perSecond, seconds, false, 0, 0, 1, loot, spreadOwner, malediction: false);

    bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct, int concurrentLimit,
        KillLootSupport loot = default, Player? spreadOwner = null, bool malediction = false, bool killCreditOnly = false)
    {
        if (!(perSecond > 0) || !(seconds > 0)) return false;
        if (active.Count == 0) { last = now; carry = 0; chaosCarry = 0; shares?.DiscardFraction(); }
        int radius = Math.Max(0, spread);
        if (radius > 0) Interlocked.Increment(ref spreadsAdded);
        active.Add(new(now, now + seconds / expiryRate, perSecond, aggravated, radius,
            DamageTakenPct: Math.Max(0, damageTakenPct), ConcurrentLimit: concurrentLimit, Id: ++nextId, Loot: loot,
            SpreadOwner: spreadOwner) { Malediction = malediction, BaseSeconds = seconds, KillCreditOnly = killCreditOnly, Skill = DamageSourceScope.Current?.Skill });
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
                return;
            }
            active[index] = current with { Until = now };
        }
        if (active.Count == 0) { last = now; carry = 0; chaosCarry = 0; shares?.DiscardFraction(); }
        active.Add(new(now, end, perSecond, Source: source, Id: ++nextId, Loot: loot) { Skill = DamageSourceScope.Current?.Skill });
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

    public int Advance(double until, double factor, double aggravatedExtra, out double? lastDamageAt, double damageToKill) =>
        AdvanceSingle(until, factor, aggravatedExtra, out lastDamageAt, damageToKill, accruing: false);

    int AdvanceSingle(double until, double factor, double aggravatedExtra, out double? lastDamageAt, double damageToKill, bool accruing)
    {
        if (!accruing) ResolveAccruedSource(damageToKill, 0, false);
        lastDamageAt = null;
        int pending = accrued;
        accrued = 0;
        accruedChaos = 0;
        if (active.Count == 0 || !(until > last)) return pending;
        var cuts = active.SelectMany(i => new[] { i.From, i.Until }).Where(t => last < t && t < until)
            .Append(last).Append(until).Distinct().Order().ToArray();
        double damage = carry;
        for (int k = 1; k < cuts.Length; k++)
        {
            double mid = (cuts[k - 1] + cuts[k]) / 2;
            double seconds = cuts[k] - cuts[k - 1];
            var live = active.Where(i => i.From <= mid && mid < i.Until).ToList();
            double mitigated = Dealing(live, aggravatedExtra, out var spreadOwner) * Math.Max(0, factor);
            if (mitigated > 0 && seconds > 0)
            {
                lastDamageAt = cuts[k];
                if (TrackSkills) AddShares(live, aggravatedExtra, Math.Max(0, factor), 0, split: false, seconds);
                if (pending + damage < damageToKill)
                {
                    DamageLoot = EarliestLootAt(mid);
                    if (accruing && !ReferenceEquals(DamageSpreadOwner, spreadOwner))
                        RememberSource(pending + Math.Floor(damage), 0, DamageSpreadOwner);
                    DamageSpreadOwner = spreadOwner;
                    DamageLootAt = cuts[k - 1] + Math.Min(seconds, (damageToKill - pending - damage) / mitigated);
                }
            }
            damage = SnapDamage(damage + mitigated * seconds);
        }
        last = until;
        active.RemoveAll(i => i.Until <= until);
        int whole = (int)Math.Min(int.MaxValue, Math.Floor(Math.Max(0, damage)));
        if (active.Count == 0 && pending == 0 && whole == 0) DiscardDamageCarry();
        carry = active.Count == 0 ? 0 : damage - whole;
        int dealt = (int)Math.Min(int.MaxValue, (long)pending + whole);
        if (shares is not null)
        {
            shares.Owe(dealt);
            if (active.Count == 0) shares.DiscardFraction();
        }
        return dealt;
    }

    /// <summary>Advances active ignites when some may be taken as chaos damage (Blackflame) and others as their base type:
    /// each subinterval ranks live ignites by effective mitigated DPS and accumulates non-chaos and chaos damage separately.</summary>
    public int Advance(double until, double nonChaosFactor, double chaosFactor, double aggravatedExtra,
        out int chaosDamage, out double? lastDamageAt,
        double lifeToKill = double.PositiveInfinity, double shieldToKill = 0, bool chaosBypassesShield = true) =>
        AdvanceSplit(until, nonChaosFactor, chaosFactor, aggravatedExtra, out chaosDamage, out lastDamageAt,
            lifeToKill, shieldToKill, chaosBypassesShield, accruing: false);

    int AdvanceSplit(double until, double nonChaosFactor, double chaosFactor, double aggravatedExtra,
        out int chaosDamage, out double? lastDamageAt, double lifeToKill, double shieldToKill,
        bool chaosBypassesShield, bool accruing)
    {
        if (!HasTakenAsChaos)
        {
            chaosDamage = 0;
            return AdvanceSingle(until, nonChaosFactor, aggravatedExtra, out lastDamageAt,
                lifeToKill + Math.Max(0, shieldToKill), accruing);
        }
        double shield = Math.Floor(Math.Max(0, shieldToKill));
        if (!accruing) ResolveAccruedSource(lifeToKill, shield, chaosBypassesShield);
        lastDamageAt = null;
        int pending = accrued, pendingChaos = accruedChaos;
        accrued = 0;
        accruedChaos = 0;
        if (active.Count == 0 || !(until > last))
        {
            chaosDamage = pendingChaos;
            return pending;
        }
        var cuts = active.SelectMany(i => new[] { i.From, i.Until }).Where(t => last < t && t < until)
            .Append(last).Append(until).Distinct().Order().ToArray();
        double nonChaosF = Math.Max(0, nonChaosFactor);
        double chaosF = Math.Max(0, chaosFactor);
        double nonChaosAcc = carry, chaosAcc = chaosCarry;
        double shieldLeft = Math.Max(0, shieldToKill);
        double lifeLeft = Math.Max(0, lifeToKill);
        if (double.IsFinite(lifeLeft))
        {
            double pendingNonChaos = Math.Max(0, pending - pendingChaos);
            double absorbed = Math.Min(shieldLeft, pendingNonChaos);
            shieldLeft -= absorbed;
            double pendingToLife = pendingNonChaos - absorbed;
            if (chaosBypassesShield) pendingToLife += pendingChaos;
            else
            {
                double chaosAbsorbed = Math.Min(shieldLeft, pendingChaos);
                shieldLeft -= chaosAbsorbed;
                pendingToLife += pendingChaos - chaosAbsorbed;
            }
            lifeLeft = Math.Max(0, lifeLeft - pendingToLife);
        }
        for (int k = 1; k < cuts.Length; k++)
        {
            double mid = (cuts[k - 1] + cuts[k]) / 2;
            double seconds = cuts[k] - cuts[k - 1];
            var live = active.Where(i => i.From <= mid && mid < i.Until).ToList();
            DealingSplit(live, nonChaosF, chaosF, aggravatedExtra, out double fireRate, out double chaosRate, out var spreadOwner);
            double totalRate = fireRate + chaosRate;
            if (totalRate > 0 && seconds > 0)
            {
                lastDamageAt = cuts[k];
                if (TrackSkills) AddShares(live, aggravatedExtra, nonChaosF, chaosF, split: true, seconds);
                // Credit the interval that reaches lethal whole damage. Fire and chaos carry
                // separate fractions from the previous tick, unlike the continuous loot clock.
                double fire = pending - pendingChaos + Math.Floor(nonChaosAcc);
                double chaos = pendingChaos + Math.Floor(chaosAcc);
                if (accruing && !ReferenceEquals(DamageSpreadOwner, spreadOwner))
                    RememberSource(fire, chaos, DamageSpreadOwner);
                if (ToLife(fire, chaos, shield, chaosBypassesShield) < lifeToKill) DamageSpreadOwner = spreadOwner;
                if (lifeLeft > 0)
                {
                    DamageLoot = EarliestLootAt(mid);
                    double timeToKill;
                    if (!double.IsFinite(lifeLeft))
                        timeToKill = seconds;
                    else if (!chaosBypassesShield)
                    {
                        timeToKill = Math.Min(seconds, (shieldLeft + lifeLeft) / totalRate);
                        double dealt = totalRate * seconds;
                        double absorbed = Math.Min(shieldLeft, dealt);
                        shieldLeft -= absorbed;
                        lifeLeft = Math.Max(0, lifeLeft - (dealt - absorbed));
                    }
                    else
                    {
                        double shieldClearTime = fireRate > 0 ? shieldLeft / fireRate : double.PositiveInfinity;
                        if (shieldClearTime >= seconds)
                        {
                            timeToKill = chaosRate > 0 ? Math.Min(seconds, lifeLeft / chaosRate) : seconds;
                            shieldLeft = Math.Max(0, shieldLeft - fireRate * seconds);
                            lifeLeft = Math.Max(0, lifeLeft - chaosRate * seconds);
                        }
                        else
                        {
                            double lifeLostBeforeBreak = chaosRate * shieldClearTime;
                            if (lifeLostBeforeBreak >= lifeLeft)
                                timeToKill = chaosRate > 0 ? lifeLeft / chaosRate : shieldClearTime;
                            else
                                timeToKill = Math.Min(seconds, shieldClearTime + (lifeLeft - lifeLostBeforeBreak) / totalRate);
                            shieldLeft = 0;
                            lifeLeft = Math.Max(0, lifeLeft - lifeLostBeforeBreak - totalRate * (seconds - shieldClearTime));
                        }
                    }
                    DamageLootAt = cuts[k - 1] + timeToKill;
                }
                nonChaosAcc = SnapDamage(nonChaosAcc + fireRate * seconds);
                chaosAcc = SnapDamage(chaosAcc + chaosRate * seconds);
            }
        }
        last = until;
        active.RemoveAll(i => i.Until <= until);
        bool anyChaos = false, anyNonChaos = false;
        foreach (var i in active)
        {
            if (i.TakenAsChaos) anyChaos = true;
            else anyNonChaos = true;
        }
        hasTakenAsChaos = anyChaos;
        int fireWhole = (int)Math.Min(int.MaxValue, Math.Floor(Math.Max(0, nonChaosAcc)));
        int chaosWhole = (int)Math.Min(int.MaxValue, Math.Floor(Math.Max(0, chaosAcc)));
        if (active.Count == 0 && pending == 0 && fireWhole == 0 && chaosWhole == 0) DiscardDamageCarry();
        carry = anyNonChaos ? nonChaosAcc - fireWhole : 0;
        chaosCarry = anyChaos ? chaosAcc - chaosWhole : 0;
        chaosDamage = (int)Math.Min(int.MaxValue, (long)pendingChaos + chaosWhole);
        int dealtTotal = (int)Math.Min(int.MaxValue, (long)pending + fireWhole + chaosWhole);
        if (shares is not null)
        {
            shares.Owe(dealtTotal);
            if (active.Count == 0) shares.DiscardFraction();
        }
        return dealtTotal;
    }

    /// <summary>Ends a dead monster's ignites. <paramref name="burnt"/>: its ignite killed it, so it died ignited even if
    /// that ignite ran out in the same advance.</summary>
    public void Clear(bool burnt = false)
    {
        DiedBurning |= burnt || Burning;
        if (active.Count > 0 || carried is not null)
        {
            // A copy that spreads on (it alone has a radius) lasts with the monster it comes from, not to a time known now.
            foreach (var i in active)
                if (!i.Proliferated || i.Spread <= 0) corpseIgnitedUntil = Math.Max(corpseIgnitedUntil, i.Until);
            corpse = active.Where(i => i.Spread > 0 && !i.Proliferated).ToList();
            if (carried is { } copy) corpse.Add(copy);
        }
        active.Clear();
        carried = null;
        DiscardDamageCarry();
        hasTakenAsChaos = false;
    }

    /// <summary>Drops a corpse's retained spreading ignites (shattered or consumed: nothing left to spread from).</summary>
    public void RetireCorpse()
    {
        corpse = [];
        carried = null;
        corpseIgnitedUntil = double.NegativeInfinity;
    }

    /// <summary>Its own live ignites that spread (a corpse's included): each an aura of its own radius in cells.</summary>
    public IEnumerable<(double DamagePerSecond, double Until, int Radius)> Spreads(double now) =>
        LootSpreads(now).Select(i => (i.DamagePerSecond, i.Until, i.Radius));

    /// <summary>The widest radius in cells of its live ignites that spread now, copies that spread on included (0: none does; a corpse's not counted):
    /// the ignited buff's aura radius, which draws the Elemental Proliferation art.</summary>
    public int AuraRadius(double now)
    {
        int radius = 0;
        foreach (var i in active)
            if (CanSpread(i, now) || ProliferatedCopiesSpread && i.Proliferated && i.From <= now && now < i.Until) radius = Math.Max(radius, i.Spread);
        return radius;
    }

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

    bool SpreadsAt(double now)
    {
        foreach (var i in active.Count > 0 ? active : corpse)
            if (CanSpread(i, now)) return true;
        return false;
    }

    static bool CanSpread(Ignite ignite, double now) =>
        ignite.Spread > 0 && !ignite.Proliferated && ignite.From <= now && now < ignite.Until;

    /// <summary>When true, a proliferated copy keeps its source's radius and spreads on in turn (enemy 1 to 2, then 2 to
    /// 3...); it still ends with the first monster's ignites. False is the game's: a copy does not spread again.</summary>
    public static bool ProliferatedCopiesSpread { get; set; }

    /// <summary>Whose ignite the copy that spreads on from here, alive or a corpse, comes from, how strong it is
    /// and its radius (<see cref="ProliferatedCopiesSpread"/>); null when none does. The caller spreads that monster's
    /// own ignites, not the copy: copies next to each other would keep themselves alive otherwise. When the ignite it
    /// copied has ended, that is another one still burning there, or none (<see cref="EndSpreadingCopy"/>).</summary>
    public (MonsterIgnites Holder, double DamagePerSecond, int Radius)? SpreadingCopy(double now)
    {
        if (!ProliferatedCopiesSpread) return null;
        if (carried is { Holder: { } from } copy && copy.From <= now) return (from, copy.DamagePerSecond, copy.Spread);
        if (active.Count > 0) return null;
        foreach (var i in corpse)
            if (i.Proliferated && i.Holder is { } holder) return (holder, i.DamagePerSecond, i.Spread);
        return null;
    }

    /// <summary>Stops the copy spreading on from here, alive or a corpse: the monster it comes from has no ignite left that
    /// spreads, copies do not spread on any more, or it was taken off.</summary>
    public void EndSpreadingCopy()
    {
        carried = null;
        if (corpse.Count > 0) corpse.RemoveAll(i => i.Proliferated);
    }

    public IEnumerable<(double DamagePerSecond, double Until, int Radius, KillLootSupport Loot)> LootSpreads(double now) =>
        SpreadingIgnites(now).Select(i => (i.DamagePerSecond, i.Until, i.Radius, i.Loot));

    public IEnumerable<SpreadingIgnite> SpreadingIgnites(double now)
    {
        foreach (var i in active.Count > 0 ? active : corpse)
            if (CanSpread(i, now))
                yield return new(i.DamagePerSecond, i.Until, i.Spread, i.Loot, i.DamageTakenPct, i.SpreadOwner)
                { Malediction = i.Malediction, TakenAsChaos = i.TakenAsChaos, PreventsWitherExpiry = i.PreventsWitherExpiry,
                    Holder = this, KillCreditOnly = i.KillCreditOnly, Skill = i.Skill };
    }

    /// <summary>Ignite proliferation (wiki Elemental proliferation): the strongest spreading ignite that reaches this
    /// monster burns it at the same damage per second until that one ends, like an aura, competing with its own ignites
    /// (only the strongest deals damage). The copy does not spread and is not a new ignite (LastApplied stays). Null takes
    /// it off: the old copy ends at <paramref name="now"/>, so the next advance still counts it up to then. True when a
    /// new copy started.</summary>
    public bool Proliferated((double DamagePerSecond, double Until)? source, double now) => Proliferated(source, now, default);

    public bool Proliferated((double DamagePerSecond, double Until)? source, double now, KillLootSupport loot)
        => ApplySpread(source is { } s ? new SpreadingIgnite(s.DamagePerSecond, s.Until, 0, loot, 0, null) : null, now);

    public bool ApplySpread(SpreadingIgnite? source, double now) => ApplySpreadWithPhysicalConversion(source, 0, now);

    public bool ApplySpreadWithPhysicalConversion(SpreadingIgnite? source, int physicalConversion, double now)
    {
        int radius = source is { } spreading && ProliferatedCopiesSpread ? spreading.Radius : 0;
        int at = active.FindIndex(i => i.Proliferated && i.Until > now);
        if (at >= 0)
        {
            var current = active[at];
            if (source is { } same && radius == current.Spread && same.DamagePerSecond == current.DamagePerSecond && same.Until == current.Until
                && same.Loot == current.Loot && same.DamageTakenPct == current.DamageTakenPct && same.Owner == current.SpreadOwner
                && same.KillCreditOnly == current.KillCreditOnly
                && same.Malediction == current.Malediction && physicalConversion == current.PhysicalConversion
                && same.TakenAsChaos == current.TakenAsChaos && same.PreventsWitherExpiry == current.PreventsWitherExpiry
                && same.Skill == current.Skill
                && (radius <= 0 || ReferenceEquals(same.Holder, current.Holder)))
                return false;
            active[at] = current with { Until = now };
        }
        carried = null;
        if (source is not { } s || !(s.DamagePerSecond > 0) || !(s.Until > now)) return false;
        if (active.Count == 0) { last = now; carry = 0; chaosCarry = 0; shares?.DiscardFraction(); }
        active.Add(new(now, s.Until, s.DamagePerSecond, Spread: radius, Proliferated: true,
            Id: ++nextId, Loot: s.Loot, DamageTakenPct: s.DamageTakenPct, SpreadOwner: s.Owner)
            { Holder = s.Holder, Malediction = s.Malediction, PhysicalConversion = physicalConversion, TakenAsChaos = s.TakenAsChaos,
                PreventsWitherExpiry = s.PreventsWitherExpiry, KillCreditOnly = s.KillCreditOnly, Skill = s.Skill });
        if (radius > 0) carried = active[^1];
        hasTakenAsChaos |= s.TakenAsChaos;
        return true;
    }

    /// <summary>It was ignited when it died (its ignites were cleared): the kill was of an ignited enemy.</summary>
    public bool DiedBurning { get; private set; }
}
