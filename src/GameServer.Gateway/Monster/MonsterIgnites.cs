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
    /// <summary>Whether ticks record which skills' ignites dealt them (<see cref="TakeShares"/>); set by a caller with
    /// a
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
    readonly record struct Ignite(double From, EffectDeadline Expiry, double DamagePerSecond, bool Aggravated = false, int Spread = 0,
        bool Proliferated = false, int DamageTakenPct = 0, ulong? Source = null, int ConcurrentLimit = 1, long Id = 0,
        KillLootSupport Loot = default, Player? SpreadOwner = null)
    {
        public bool Malediction { get; init; }
        public int PhysicalConversion { get; init; }
        public double BaseSeconds { get; init; }
        public double Until => Expiry.Until;
        public double SettledThrough { get; init; } = double.NegativeInfinity;
        public bool TakenAsChaos { get; init; }
        public bool KillCreditOnly { get; init; }
        public bool OwnAilment { get; init; }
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
        public bool OwnAilment { get; init; }
        public bool PreventsWitherExpiry { get; init; }
        public string? Skill { get; init; }
        public double ExpiryRate { get; init; } = 1;
        /// <summary>The ignites it is one of, for the copies of it that spread on.</summary>
        public MonsterIgnites? Holder { get; init; }
    }

    public bool HasMalediction(double now)
    {
        foreach (var ignite in active)
            if (ignite.Malediction && ignite.From <= now && now < ignite.Until) return true;
        if (now < latestEnd && elapsed is not null)
            foreach (var ignite in elapsed)
                if (ignite.Malediction && ignite.From <= now && now < ignite.Until) return true;
        return false;
    }

    readonly List<Ignite> active = [];
    // Other effects can still be settling an earlier interval. Keep the values they sample,
    // without retaining a player, a proliferation holder or the expired effect itself.
    readonly record struct PastIgnite(double From, double Until, uint? Source, bool Own,
        bool Malediction, int DamageTakenPct, KillLootSupport Loot, double DamagePerSecond, bool TakenAsChaos, long Id,
        EffectDeadline Expiry);
    List<PastIgnite>? elapsed;
    double latestEnd = double.NegativeInfinity;

    void RememberElapsed(Ignite effect, double now)
    {
        double end = Math.Min(effect.Until, now);
        if (end <= effect.From || end <= now - 10) return;
        latestEnd = Math.Max(latestEnd, end);
        (elapsed ??= []).Add(new(effect.From, end, effect.KillCreditOnly ? null : effect.SpreadOwner?.Id,
            effect.OwnAilment, effect.Malediction, effect.DamageTakenPct, effect.Loot,
            effect.DamagePerSecond, effect.TakenAsChaos, effect.Id, effect.Expiry));
    }

    public bool InflictedBy(uint source, double at, bool own = false)
    {
        foreach (var effect in active)
            if (!effect.KillCreditOnly && effect.SpreadOwner?.Id == source && (!own || effect.OwnAilment)
                && effect.From <= at && at < effect.Until) return true;
        if (at < latestEnd && elapsed is not null)
            foreach (var effect in elapsed)
                if (effect.Source == source && (!own || effect.Own) && effect.From <= at && at < effect.Until) return true;
        return false;
    }

    /// <summary>Latest deadline of a direct application by this source that can be refreshed.</summary>
    public double AppliedUntil(uint source, double now, bool own)
    {
        double until = now;
        foreach (var effect in active)
            if (effect.BaseSeconds > 0 && !effect.KillCreditOnly && effect.SpreadOwner?.Id == source
                && (!own || effect.OwnAilment) && effect.From <= now)
                until = Math.Max(until, effect.Until);
        return until;
    }

    /// <summary>Distinct inflicters, including effects removed after the sampled instant.
    /// A proxy that only grants its owner kill credit contributes no inflicter.</summary>
    public IReadOnlyList<uint> InflictersAt(double at)
    {
        List<uint>? sources = null;
        foreach (var effect in active)
            if (!effect.KillCreditOnly && effect.From <= at && at < effect.Until) Include(effect.SpreadOwner?.Id);
        if (at < latestEnd && elapsed is not null)
            foreach (var effect in elapsed)
                if (effect.From <= at && at < effect.Until) Include(effect.Source);
        return sources ?? (IReadOnlyList<uint>)Array.Empty<uint>();

        void Include(uint? source)
        {
            if (source is uint id && !(sources ??= []).Contains(id)) sources.Add(id);
        }
    }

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
            active[i] = ChangeExpiry(ig, now, now + ig.BaseSeconds / expiryRate, expiryRate);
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

    static double EffectiveRate(Ignite effect, double extra, double primary, double secondary)
    {
        double dps = effect.DamagePerSecond;
        if (effect.Aggravated && extra > 0) dps *= 1 + extra;
        return dps * (effect.TakenAsChaos ? secondary : primary);
    }

    void DealingSplit(List<Ignite> live, double nonChaosFactor, double chaosFactor, double aggravatedExtra,
        out double nonChaosRate, out double chaosRate, out Player? primaryOwner, out Player? secondaryOwner)
    {
        nonChaosRate = 0;
        chaosRate = 0;
        primaryOwner = secondaryOwner = null;
        if (live.Count == 0) return;
        int limit = DealingLimit(live);
        double extra = Math.Max(0, aggravatedExtra);
        double Mitigated(Ignite i) => EffectiveRate(i, extra, nonChaosFactor, chaosFactor);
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
                if (strongestChaos) secondaryOwner = ignite.SpreadOwner;
                else primaryOwner = ignite.SpreadOwner;
            }
            if (strongestChaos) chaosRate = strongest;
            else nonChaosRate = strongest;
            return;
        }
        foreach (var ignite in live.OrderByDescending(Mitigated).Take(limit))
        {
            double dps = Mitigated(ignite);
            if (ignite.TakenAsChaos)
            {
                if (chaosRate == 0) secondaryOwner = ignite.SpreadOwner;
                chaosRate += dps;
            }
            else
            {
                if (nonChaosRate == 0) primaryOwner = ignite.SpreadOwner;
                nonChaosRate += dps;
            }
        }
    }

    // Records who dealt an integrated interval: the same strongest ignites, at the same mitigated rates, that
    // DealingSplit
    // picks (null live: the only effect, active[0]), each skill's raw damage over the seconds.
    void AddShares(List<Ignite>? live, double extra, double primary, double secondary, double seconds)
    {
        var record = shares ??= new();
        if (live is null)
        {
            var only = active[0];
            record.Add(only.SpreadOwner, only.Skill, EffectiveRate(only, extra, primary, secondary) * seconds);
            return;
        }
        int limit = DealingLimit(live);
        if (limit == 1)
        {
            Ignite? strongest = null;
            double best = 0;
            foreach (var ignite in live)
            {
                double dps = EffectiveRate(ignite, extra, primary, secondary);
                if (dps > best) (best, strongest) = (dps, ignite);
            }
            if (strongest is { } s) record.Add(s.SpreadOwner, s.Skill, best * seconds);
            return;
        }
        foreach (var ignite in live.OrderByDescending(i => EffectiveRate(i, extra, primary, secondary)).Take(limit))
            record.Add(ignite.SpreadOwner, ignite.Skill, EffectiveRate(ignite, extra, primary, secondary) * seconds);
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
    double last;
    // Amounts in a carry have not been paid. In particular, a transfer merges raw fractions, not
    // independently rounded points. A slightly negative remainder repays a previous rounding credit.
    readonly record struct Remainder(double Amount, Player? Owner, DegenLootSource? Loot, double Weight)
    {
        public Remainder Merge(Remainder other)
        {
            var strongest = other.Weight > Weight || other.Weight == Weight && other.Owner?.Id < Owner?.Id ? other : this;
            return strongest with { Amount = Amount + other.Amount, Loot = DegenLootSource.Earliest(Loot, other.Loot) };
        }
    }
    Remainder carry, chaosCarry;
    List<(double At, Remainder Primary, Remainder Secondary)>? incoming;

    // Each interval is the only record of its whole points and their provenance. A partial commit
    // advances Paid, so a transfer across unequal clocks cannot duplicate a point or its owner.
    readonly record struct Interval(double From, double Until, double Initial, double Rate, int Whole,
        bool Secondary, Player? Owner, DegenLootSource? Loot, int Paid = 0)
    {
        public int At(double time, bool snap = true)
        {
            if (time < From) return 0;
            if (time >= Until) return Whole;
            double amount = Math.FusedMultiplyAdd(Rate, time - From, Initial);
            return snap ? Math.Min(Whole, WholePoints(amount)) : (int)Math.Clamp(amount, 0, Whole);
        }

        public double Crossing(int point) => Rate > 0
            ? Math.Clamp(From + (point - Initial) / Rate, From, Until) : Until;
    }
    List<Interval>? pending;

    /// <summary>Whether any active, accrued or carried ignite damage is taken as chaos damage.</summary>
    public bool HasTakenAsChaos => hasTakenAsChaos || chaosCarry.Amount != 0
        || pending?.Exists(static part => part.Secondary) == true
        || incoming?.Exists(static item => item.Secondary.Amount != 0) == true;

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

    static int WholePoints(double value)
    {
        double nearest = Math.Round(value);
        if (nearest > value && nearest - value <= 1e-10) value = nearest;
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    void Earn(ref Remainder bank, bool secondary, double from, double until, double rate, Player? owner,
        DegenLootSource? loot)
    {
        double amount = Math.FusedMultiplyAdd(rate, until - from, bank.Amount);
        // Do not snap an open interval independently. Another holder may contribute at this
        // very cutoff. FoldAt rounds the combined balance only when committing or moving past it.
        int whole = rate == 0 ? WholePoints(amount) : (int)Math.Clamp(amount, 0, int.MaxValue);
        if (whole > 0)
            (pending ??= []).Add(new(from, until, bank.Amount, rate, whole, secondary, owner, loot));
        double rest = amount - whole;
        bank = rest == 0 || amount >= int.MaxValue ? default : new(rest, owner, loot, Math.Abs(rest));
    }

    bool HasDeferredBalance => incoming is { Count: > 0 } || WholePoints(carry.Amount) > 0 || WholePoints(chaosCarry.Amount) > 0;

    void StartIfIdle(double now)
    {
        if (active.Count != 0) return;
        // A late transfer may have brought a balance due before this new effect starts.
        if (HasDeferredBalance) last = Math.Min(last, now);
        else { last = now; carry = chaosCarry = default; shares?.DiscardFraction(); }
    }

    void MergeDueAt(double time)
    {
        if (incoming is { Count: > 0 })
            for (int i = incoming.Count - 1; i >= 0; i--)
            {
                var item = incoming[i];
                if (item.At > time) continue;
                carry = carry.Merge(item.Primary);
                chaosCarry = chaosCarry.Merge(item.Secondary);
                incoming.RemoveAt(i);
            }
    }

    void FoldAt(double time)
    {
        MergeDueAt(time);
        if (WholePoints(carry.Amount) > 0) Earn(ref carry, false, time, time, 0, carry.Owner, carry.Loot);
        if (WholePoints(chaosCarry.Amount) > 0) Earn(ref chaosCarry, true, time, time, 0, chaosCarry.Owner, chaosCarry.Loot);
    }

    public DegenLootSource? EarliestLootAt(double now)
    {
        DegenLootSource? earliest = null;
        foreach (var effect in active)
            earliest = DegenLootSource.Include(earliest, effect.From, effect.Until, now, effect.Loot);
        if (now < latestEnd && elapsed is not null)
            foreach (var effect in elapsed)
                earliest = DegenLootSource.Include(earliest, effect.From, effect.Until, now, effect.Loot);
        return earliest;
    }

    /// <summary>Settle damage before an effect changes, retaining it for the normal damage-commit tick.</summary>
    public void Accrue(double until, double factor, double aggravatedExtra = 0) =>
        Integrate(until, factor, factor, aggravatedExtra);

    /// <summary>Settle damage when active ignites may be split between non-chaos and chaos damage taken.</summary>
    public void Accrue(double until, double nonChaosFactor, double chaosFactor, double aggravatedExtra = 0)
        => Integrate(until, nonChaosFactor, chaosFactor, aggravatedExtra);

    double expiryRate = 1;
    public double ExpiryRate => expiryRate;

    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        if (rate == expiryRate) return;
        for (int i = 0; i < active.Count; i++)
        {
            var effect = active[i];
            if (effect.Proliferated || effect.Until <= now) continue;
            double end = RecipientEffectTime.RetimedDeadline(effect.Until, Math.Max(effect.From, now), effect.Expiry.Rate, rate);
            active[i] = ChangeExpiry(effect, now, end, rate);
        }
        expiryRate = rate;
    }
    public double RemainingBase(double now) => Math.Max(0, Until - now) * expiryRate;

    /// <summary>Discards uncommitted damage without removing or extending the timed instances.</summary>
    public void DiscardDamageCarry()
    {
        carry = chaosCarry = default;
        pending?.Clear();
        incoming?.Clear();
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
        if (active.Count == 0 && pending is not { Count: > 0 } && !HasDeferredBalance) return;
        bool empty = target.active.Count == 0;
        double start = empty && !target.HasDeferredBalance ? last
            : active.Count == 0 && !HasDeferredBalance ? target.last : Math.Min(last, target.last);
        // Preserve application times for loot. Only the integration cursors move.
        void TransferCursor(MonsterIgnites holder)
        {
            if (holder.last <= start) return;
            for (int i = 0; i < holder.active.Count; i++)
            {
                var effect = holder.active[i];
                holder.active[i] = effect with { SettledThrough = Math.Max(effect.SettledThrough, holder.last) };
            }
            if (holder.carry.Amount != 0 || holder.chaosCarry.Amount != 0)
                (target.incoming ??= []).Add((holder.last, holder.carry, holder.chaosCarry));
            holder.carry = holder.chaosCarry = default;
        }
        TransferCursor(target);
        TransferCursor(this);
        if (incoming is { Count: > 0 }) (target.incoming ??= []).AddRange(incoming);
        if (pending is { Count: > 0 }) (target.pending ??= []).AddRange(pending);
        target.carry = target.carry.Merge(carry);
        target.chaosCarry = target.chaosCarry.Merge(chaosCarry);
        target.last = start;
        target.active.AddRange(active);
        if (elapsed is not null) (target.elapsed ??= []).AddRange(elapsed);
        target.latestEnd = Math.Max(target.latestEnd, latestEnd);
        elapsed = null;
        latestEnd = double.NegativeInfinity;
        target.carried ??= carried;
        carried = null;
        target.nextId = Math.Max(target.nextId, nextId);
        target.hasConcurrentIgnites |= hasConcurrentIgnites;
        target.hasTakenAsChaos |= hasTakenAsChaos;
        if (empty)
        {
            target.DamageLoot = DamageLoot;
            target.DamageLootAt = DamageLootAt;
            target.expiryRate = expiryRate;
            target.DiedBurning = DiedBurning;
            target.BuffSource = BuffSource;
        }
        target.Stacks = empty ? Stacks : Math.Max(Stacks, target.Stacks);
        target.LastApplied = Math.Max(target.LastApplied, LastApplied);
        target.Buff = null;
        if (shares is not null) shares.MoveTo(target.shares ??= new());
        target.BuffAura = 0;
        target.BuffUntil = 0;
        target.BuffVisual = null;

        active.Clear();
        last = 0;
        DiscardDamageCarry();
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

    public void SetLastOwnAilment(bool own)
    {
        if (active.Count > 0) active[^1] = active[^1] with { OwnAilment = own };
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
    public bool Idle => active.Count == 0 && Buff is null && pending is not { Count: > 0 } && !HasDeferredBalance;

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

    /// <summary>The strongest damage-taken modifier in effect at the sampled time.</summary>
    public int DamageTaken(double now)
    {
        int value = 0;
        foreach (var ignite in active)
            if (ignite.From <= now && now < ignite.Until) value = Math.Max(value, ignite.DamageTakenPct);
        if (now < latestEnd && elapsed is not null)
            foreach (var ignite in elapsed)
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
        if (now < latestEnd && elapsed is not null)
            foreach (var effect in elapsed)
                if (effect.From <= now && now < effect.Until) return true;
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

    public void CollectChanges(double from, double until, ref List<double>? cuts)
    {
        foreach (var effect in active) Collect(effect.From, effect.Until, ref cuts);
        if (from < latestEnd && elapsed is not null)
            foreach (var effect in elapsed) Collect(effect.From, effect.Until, ref cuts);

        void Collect(double start, double end, ref List<double>? result)
        {
            if (from < start && start < until) (result ??= []).Add(start);
            if (from < end && end < until) (result ??= []).Add(end);
        }
    }

    /// <summary>The next start or expiry of an ignite after this time.</summary>
    public double NextChangeAt(double now)
    {
        double next = double.PositiveInfinity;
        if (now < latestEnd && elapsed is not null)
            foreach (var effect in elapsed)
                if (effect.From > now) next = Math.Min(next, effect.From);
                else if (effect.Until > now) next = Math.Min(next, effect.Until);
        foreach (var ignite in active)
            if (ignite.From > now) next = Math.Min(next, ignite.From);
            else if (ignite.Until > now) next = Math.Min(next, ignite.Until);
        return next;
    }

    /// <summary>The strongest ignite's damage per second at <paramref name="now"/> (0 when none burns; the
    /// <see cref="Stacks"/> strongest together).</summary>
    public double PerSecond(double now) => Dealing(active.Where(i => i.From <= now && now < i.Until).ToList(), 0, out _);

    /// <summary>All properties of the same strongest application, including one that ended before payment.</summary>
    public (double DamagePerSecond, double Until, bool TakenAsChaos) StrongestIgniteAt(double at) =>
        StrongestIgniteAt(at, out _);

    public (double DamagePerSecond, double Until, bool TakenAsChaos) StrongestIgniteAt(double at, out double rate) =>
        StrongestIgniteAt(at, at, out rate);

    // Death samples the last damaging interval but can only spread a burn with time left at the crossing.
    public (double DamagePerSecond, double Until, bool TakenAsChaos) StrongestIgniteAt(double at, double remainingAt, out double rate)
    {
        (double DamagePerSecond, double Until, bool TakenAsChaos) best = default;
        long first = long.MaxValue;
        double clock = expiryRate;
        foreach (var effect in active)
            if (effect.From <= at && at < effect.Until)
                Consider(effect.DamagePerSecond, effect.Expiry, effect.TakenAsChaos, effect.Id);
        if (at < latestEnd && elapsed is not null)
            foreach (var effect in elapsed)
                if (effect.From <= at && at < effect.Until)
                    Consider(effect.DamagePerSecond, effect.Expiry, effect.TakenAsChaos, effect.Id);
        rate = clock;
        return best;

        void Consider(double dps, EffectDeadline expiry, bool chaos, long id)
        {
            if (dps < best.DamagePerSecond || dps == best.DamagePerSecond && id >= first) return;
            var (until, currentRate) = expiry.At(at);
            if (until <= remainingAt) return;
            best = (dps, until, chaos);
            clock = currentRate;
            first = id;
        }
    }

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

    public bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct,
        bool malediction, Player? spreadOwner) =>
        Add(now, perSecond, seconds, aggravated, spread, damageTakenPct, 1, default, spreadOwner, malediction);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot) =>
        Add(now, perSecond, seconds, loot, spreadOwner: null);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot, Player? spreadOwner) =>
        Add(now, perSecond, seconds, false, 0, 0, 1, loot, spreadOwner, malediction: false);

    bool Add(double now, double perSecond, double seconds, bool aggravated, int spread, int damageTakenPct, int concurrentLimit,
        KillLootSupport loot = default, Player? spreadOwner = null, bool malediction = false, bool killCreditOnly = false)
    {
        if (!(perSecond > 0) || !(seconds > 0)) return false;
        StartIfIdle(now);
        int radius = Math.Max(0, spread);
        if (radius > 0) Interlocked.Increment(ref spreadsAdded);
        active.Add(new(now, new(now + seconds / expiryRate, expiryRate), perSecond, aggravated, radius,
            DamageTakenPct: Math.Max(0, damageTakenPct), ConcurrentLimit: concurrentLimit, Id: ++nextId, Loot: loot,
            SpreadOwner: spreadOwner)
            {
                Malediction = malediction, BaseSeconds = seconds, KillCreditOnly = killCreditOnly,
                Skill = DamageSourceScope.Current?.Skill,
            });
        hasConcurrentIgnites |= concurrentLimit > 1;
        LastApplied = now;
        return true;
    }

    // Ground effects renew continuously and never spread on death.
    static Ignite ChangeExpiry(Ignite effect, double now, double until, double rate) => effect with
    {
        Expiry = effect.Source.HasValue ? new(until, rate) : effect.Expiry.Change(effect.From, now, until, rate)
    };

    // Equal DPS is resolved in application order. A support change splits the loot
    // interval in place so it cannot move this effect behind a competing burn.
    void RefreshSupport(int index, double now, double until, KillLootSupport loot)
    {
        var current = active[index];
        if (current.Loot != loot)
        {
            if (current.From < now)
            {
                active.Insert(index, ChangeExpiry(current, now, now, current.Expiry.Rate));
                index++;
            }
            current = current with { From = now, Loot = loot };
        }
        active[index] = current with { Expiry = new(until, current.Expiry.Rate) };
    }

    /// <summary>Renews a strongest-only damage effect while its source still reaches this actor.</summary>
    public void Renew(double now, double perSecond, double seconds, ulong source) =>
        Renew(now, perSecond, seconds, source, default);

    public void Renew(double now, double perSecond, double seconds, ulong source, KillLootSupport loot) =>
        Renew(now, perSecond, seconds, source, loot, null);

    public void Renew(double now, double perSecond, double seconds, ulong source, KillLootSupport loot, Player? owner)
    {
        if (!(perSecond > 0) || !(seconds > 0)) return;
        double end = now + seconds / expiryRate;
        int index = active.FindIndex(effect => effect.Source == source && effect.Until > now);
        if (index >= 0)
        {
            var current = active[index];
            if (current.DamagePerSecond == perSecond && ReferenceEquals(current.SpreadOwner, owner))
            {
                RefreshSupport(index, now, end, loot);
                return;
            }
            active[index] = ChangeExpiry(current, now, now, current.Expiry.Rate);
        }
        StartIfIdle(now);
        active.Add(new(now, new(end, expiryRate), perSecond, Source: source, Id: ++nextId, Loot: loot,
            SpreadOwner: owner)
            { Skill = DamageSourceScope.Current?.Skill });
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
        Advance(until, factor, factor, aggravatedExtra, out _, out lastDamageAt, new Projection(damageToKill, 0, 0, 0));

    /// <summary>Applies independent whole-percent deductions to the two damage streams before a shared pool.</summary>
    public readonly record struct Projection(double Life, double Shield, int PrimaryBypass, int SecondaryBypass,
        bool IgnoreSecondary = false)
    {
        public double ToLife(long primary, long secondary)
        {
            secondary = IgnoreSecondary ? 0 : Math.Min(int.MaxValue, secondary);
            primary = Math.Min(int.MaxValue - secondary, primary);
            long bypass = primary * PrimaryBypass / 100 + secondary * SecondaryBypass / 100;
            return Math.Max(bypass, primary + secondary - Math.Max(0, Math.Floor(Shield)));
        }
    }

    public int Advance(double until, double nonChaosFactor, double chaosFactor, double aggravatedExtra,
        out int chaosDamage, out double? lastDamageAt,
        double lifeToKill = double.PositiveInfinity, double shieldToKill = 0, bool chaosBypassesShield = true) =>
        Advance(until, nonChaosFactor, chaosFactor, aggravatedExtra, out chaosDamage, out lastDamageAt,
            new Projection(lifeToKill, shieldToKill, 0, chaosBypassesShield ? 100 : 0));

    public int Advance(double until, double nonChaosFactor, double chaosFactor, double aggravatedExtra,
        out int chaosDamage, out double? lastDamageAt, Projection projection)
    {
        lastDamageAt = Integrate(until, nonChaosFactor, projection.IgnoreSecondary ? 0 : chaosFactor, aggravatedExtra);
        if (until >= last)
        {
            FoldAt(last);
            if (active.Count == 0) carry = chaosCarry = default;
        }
        DamageSpreadOwner = null;
        DamageLoot = null;
        DamageLootAt = 0;
        chaosDamage = 0;
        if (pending is not { Count: > 0 }) { DiscardSharesIfSpent(); return 0; }
        var (primary, secondary) = Totals(until, projection.IgnoreSecondary);
        chaosDamage = (int)Math.Min(int.MaxValue, secondary);
        int total = (int)Math.Min(int.MaxValue, primary + secondary);
        if (total > 0) SelectSource(until, projection, primary, secondary);
        shares?.Owe(total);
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var part = pending[i];
            int paid = part.At(until);
            if (paid >= part.Whole) pending.RemoveAt(i);
            else if (paid > part.Paid) pending[i] = part with { Paid = paid };
        }
        DiscardSharesIfSpent();
        return total;
    }

    // Nothing burns and nothing is still due: the skill weights recorded for the dropped fraction go with it
    // (DamageShares.DiscardFraction keeps them while returned damage waits to be split).
    void DiscardSharesIfSpent()
    {
        if (shares is not null && active.Count == 0 && pending is not { Count: > 0 } && !HasDeferredBalance)
            shares.DiscardFraction();
    }

    (long Primary, long Secondary) Totals(double at, bool ignoreSecondary, bool snap = true)
    {
        long primary = 0, secondary = 0;
        foreach (var part in pending!)
        {
            int count = Math.Max(0, part.At(at, snap) - part.Paid);
            if (!part.Secondary) primary += count;
            else if (!ignoreSecondary) secondary += count;
        }
        return (primary, secondary);
    }

    void SelectSource(double until, Projection projection, long primary, long secondary)
    {
        bool lethal = projection.ToLife(primary, secondary) >= projection.Life;
        double end = until;
        // Intervals can overlap after transfer. Search their monotonic sum, without expanding
        // a high DPS interval into individual points. Most advances do not need this search.
        if (lethal && pending!.Count > 1)
        {
            double lo = pending.Min(static part => part.From);
            for (int i = 0; i < 64 && lo < end; i++)
            {
                double mid = lo + (end - lo) * .5;
                if (mid <= lo || mid >= end) break;
                var (a, b) = Totals(mid, projection.IgnoreSecondary, snap: false);
                if (projection.ToLife(a, b) >= projection.Life) end = mid;
                else lo = mid;
            }
            (primary, secondary) = Totals(end, projection.IgnoreSecondary, snap: end == until);
        }
        // A single stream needs only the first lethal integer, even if a long tick overshot it.
        int singlePoint = 0;
        if (lethal && pending!.Count == 1)
        {
            var only = pending[0];
            int lo = 1, hi = only.At(end) - only.Paid;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if ((only.Secondary ? projection.ToLife(0, mid) : projection.ToLife(mid, 0)) >= projection.Life) hi = mid;
                else lo = mid + 1;
            }
            singlePoint = only.Paid + lo;
        }
        double latest = double.NegativeInfinity, bestRate = -1;
        bool decisive = false;
        foreach (var part in pending!)
        {
            if (part.Secondary && projection.IgnoreSecondary) continue;
            int count = singlePoint > 0 ? singlePoint : part.At(end, snap: end == until);
            if (count <= part.Paid) continue;
            double crossing = part.Crossing(count);
            bool needed = lethal && (part.Secondary ? projection.ToLife(primary, secondary - 1)
                : projection.ToLife(primary - 1, secondary)) < projection.Life;
            if (crossing < latest) continue;
            if (crossing == latest && (decisive != needed ? decisive : part.Rate <= bestRate)) continue;
            latest = crossing;
            decisive = needed;
            bestRate = part.Rate;
            DamageSpreadOwner = part.Owner;
            DamageLoot = part.Loot;
            DamageLootAt = crossing;
        }
    }

    double? Integrate(double until, double primaryFactor, double secondaryFactor, double extra)
    {
        if (!(until > last)) return null;
        double? lastDamageAt = null;
        if (active.Count == 0 && !HasDeferredBalance) return null;
        primaryFactor = Math.Max(0, primaryFactor);
        secondaryFactor = Math.Max(0, secondaryFactor);
        // A walk can change several times between payments. A single effect needs
        // neither a list of competitors nor a sort to find its owner and rate.
        var live = active.Count > 1 ? new List<Ignite>(active.Count) : null;
        while (last < until)
        {
            FoldAt(last);
            double end = until;
            if (incoming is not null)
                foreach (var item in incoming) end = Math.Min(end, item.At);
            live?.Clear();
            bool fire = false, chaos = false;
            foreach (var effect in active)
            {
                double start = Math.Max(effect.From, effect.SettledThrough);
                if (start > last) { end = Math.Min(end, start); continue; }
                if (effect.Until <= last) continue;
                end = Math.Min(end, effect.Until);
                live?.Add(effect);
                if (effect.TakenAsChaos) chaos = true;
                else fire = true;
            }
            if (!fire) carry = default;
            if (!chaos) chaosCarry = default;
            double a = 0, b = 0;
            Player? primaryOwner = null, secondaryOwner = null;
            if (live is not null)
                DealingSplit(live, primaryFactor, secondaryFactor, extra, out a, out b,
                    out primaryOwner, out secondaryOwner);
            else if (fire || chaos)
            {
                var effect = active[0];
                double rate = EffectiveRate(effect, extra, primaryFactor, secondaryFactor);
                if (chaos) (b, secondaryOwner) = (rate, effect.SpreadOwner);
                else (a, primaryOwner) = (rate, effect.SpreadOwner);
            }
            if (a > 0 || b > 0)
            {
                lastDamageAt = end;
                if (TrackSkills) AddShares(live, extra, primaryFactor, secondaryFactor, end - last);
                var loot = EarliestLootAt(last);
                if (a > 0) Earn(ref carry, false, last, end, a, primaryOwner, loot);
                if (b > 0) Earn(ref chaosCarry, true, last, end, b, secondaryOwner, loot);
            }
            last = end;
        }
        if (elapsed is not null)
            for (int i = elapsed.Count - 1; i >= 0; i--)
                if (elapsed[i].Until <= until - 10) elapsed.RemoveAt(i);
        int keep = 0;
        for (int i = 0; i < active.Count; i++)
        {
            var effect = active[i];
            if (effect.Until <= until) RememberElapsed(effect, until);
            else
            {
                if (keep != i) active[keep] = effect;
                keep++;
            }
        }
        if (keep < active.Count) active.RemoveRange(keep, active.Count - keep);
        // A transfer due at this exact expiry shares the ending stream's fraction. Keep the
        // combined balance unsnapped until payment, just as for an interval ending mid-effect.
        MergeDueAt(until);
        hasTakenAsChaos = active.Exists(static i => i.TakenAsChaos);
        if (!hasTakenAsChaos && WholePoints(chaosCarry.Amount) == 0) chaosCarry = default;
        if (!active.Exists(static i => !i.TakenAsChaos) && WholePoints(carry.Amount) == 0) carry = default;
        return lastDamageAt;
    }

    /// <summary>After settlement, remove a living target's effects without discarding earned damage.</summary>
    public void RemoveActive(double now)
    {
        FoldAt(now);
        foreach (var effect in active) RememberElapsed(effect, now);
        active.Clear();
        carried = null;
        hasTakenAsChaos = hasConcurrentIgnites = false;
        carry = chaosCarry = default;
        // Later incoming balances were earned on another clock. They remain due at their own cutoffs.
    }

    /// <summary>Ends a dead monster's ignites. <paramref name="burnt"/>: its ignite killed it, so it died ignited even if
    /// that ignite ran out in the same advance.</summary>
    public void Clear(bool burnt = false)
    {
        elapsed?.Clear();
        latestEnd = double.NegativeInfinity;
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
                    Holder = this, ExpiryRate = i.Expiry.Rate, KillCreditOnly = i.KillCreditOnly,
                        OwnAilment = i.OwnAilment,
                    Skill = i.Skill };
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
                && same.ExpiryRate == current.Expiry.Rate && same.DamageTakenPct == current.DamageTakenPct && same.Owner == current.SpreadOwner
                && same.KillCreditOnly == current.KillCreditOnly && same.OwnAilment == current.OwnAilment
                && same.Malediction == current.Malediction && physicalConversion == current.PhysicalConversion
                && same.TakenAsChaos == current.TakenAsChaos && same.PreventsWitherExpiry == current.PreventsWitherExpiry
                && same.Skill == current.Skill
                && (radius <= 0 || ReferenceEquals(same.Holder, current.Holder)))
            {
                if (same.Loot != current.Loot) RefreshSupport(at, now, same.Until, same.Loot);
                return false;
            }
            active[at] = ChangeExpiry(current, now, now, current.Expiry.Rate);
        }
        carried = null;
        if (source is not { } s || !(s.DamagePerSecond > 0) || !(s.Until > now)) return false;
        StartIfIdle(now);
        active.Add(new(now, new(s.Until, s.ExpiryRate), s.DamagePerSecond, Spread: radius, Proliferated: true,
            Id: ++nextId, Loot: s.Loot, DamageTakenPct: s.DamageTakenPct, SpreadOwner: s.Owner)
            { Holder = s.Holder, Malediction = s.Malediction, PhysicalConversion = physicalConversion, TakenAsChaos = s.TakenAsChaos,
                PreventsWitherExpiry = s.PreventsWitherExpiry, KillCreditOnly = s.KillCreditOnly,
                    OwnAilment = s.OwnAilment,
                Skill = s.Skill });
        if (radius > 0) carried = active[^1];
        hasTakenAsChaos |= s.TakenAsChaos;
        return true;
    }

    /// <summary>It was ignited when it died (its ignites were cleared): the kill was of an ignited enemy.</summary>
    public bool DiedBurning { get; private set; }
}
