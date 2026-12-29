using GameServer.Modding;
using GameServer.Core.World;

/// <summary>
/// The player's poisons on one monster. Multiple poisons can stack indefinitely; each deals chaos damage concurrently
/// and maintains its own duration (default 2 s). Owned by the area's frame.
/// </summary>
public sealed class MonsterPoisons
{
    static readonly string[] RateInputs = ["rate"],
        ChanceInputs = ["chance", "chaos_chance"],
        EffectiveSecondsInputs = ["base_seconds", "faster", "duration_mult", "active_skill_final"],
        BaseSecondsInputs = ["base_seconds", "base_inc", "poison_inc", "all_inc", "extra_inc"],
        FasterInputs = ["faster_poison", "faster_ailments"],
        EffectiveUntilInputs = ["now", "seconds", "expiry_rate"],
        SegmentMitigatedInputs = ["sum_dps", "factor"],
        RemainingDamageInputs = ["dps", "until", "at", "expiry_rate"],
        DpsFromPerMinuteInputs = ["per_minute", "faster"];

    double expiryRate = 1;
    public void SetExpiryRate(double now, double rate)
    {
        double clamped = Math.Max(.25, rate);
        if (Quantities.HasOverrides)
            clamped = Math.Max(.25, Quantities.OfDouble("poison_set_expiry_rate", clamped, RateInputs, [rate]));
        for (int i = 0; i < active.Count; i++)
        {
            var stack = active[i];
            if (stack.Until <= now) continue;
            double until = RecipientEffectTime.RetimedDeadline(stack.Until, Math.Max(now, stack.From), expiryRate, clamped);
            active[i] = stack with { Until = until, Expiry = stack.Expiry.Change(stack.From, now, until, clamped) };
        }
        // Each qualifying stack keeps its own deadline even after damage has advanced past it.
        if (lifeRegenerationBlocks is { } blocks)
            for (int i = 0; i < blocks.Count; i++)
                if (blocks[i].Until > now)
                    blocks[i] = (blocks[i].From, RecipientEffectTime.RetimedDeadline(blocks[i].Until, Math.Max(now, blocks[i].From), expiryRate, clamped));
        expiryRate = clamped;
    }
    /// <param name="WeaponChance">The attacking weapon's own local_poison_on_hit_% ("X% chance to Poison on Hit" on
    /// it), which the panel's chance counts for that hand's attacks.</param>
    /// <param name="ProjectileChance">The qualified Yriel projectile-attack poison chance frozen at release. It is
    /// additive to the contact's live generic attack chance and is not read again at contact.</param>
    public readonly record struct Settings(int Chance, double Min, double Max, double CriticalMin, double CriticalMax,
        double Seconds, int WeaponChance = 0, int ProjectileChance = 0, bool Secondary = false,
        // Elemental Overload: "Ailments never count as being from Critical Strikes".
        bool NeverFromCrit = false,
        // Perfect Agony: "Non-Critical Strikes cannot inflict Ailments".
        bool OnlyFromCrit = false)
    {
        public bool MeleeAttack { get; init; }
        public static readonly Settings None = new(0, 0, 0, 0, 0, 0);

        public bool AllDamageWithWeapon { get; init; }
        public ContactPoisonRanges?[]? TargetConditions { get; init; }
        public bool TargetConditionsApplied { get; init; }

        public ContactPoisonRanges RangesFor(int conditions) =>
            TargetConditions?[conditions] ?? new(new(Min, Max, CriticalMin, CriticalMax), AllDamageAgainstVines);

        public Settings ForTarget(bool fresh, bool bleeding)
        {
            if (TargetConditions is null) return this;
            var ranges = RangesFor((fresh ? FreshTarget : 0) | (bleeding ? BleedingTarget : 0));
            return this with
            {
                Min = ranges.Regular.Min, Max = ranges.Regular.Max,
                CriticalMin = ranges.Regular.CriticalMin, CriticalMax = ranges.Regular.CriticalMax,
                AllDamageAgainstVines = ranges.AgainstVines,
                TargetConditions = null,
                TargetConditionsApplied = true,
            };
        }
        public int WeaponCriticalChance { get; init; }
        public int WeaponDoubleDamageChance { get; init; }
        public int WeaponQuadrupleDamageChance { get; init; }
        public bool AllDamageWithTriggeredSpell { get; init; }
        public bool TriggeredSpellPoisonsOnHit { get; init; }
        public int AdditionalWithWeapon { get; init; }
        public int PlacedChance { get; init; }
        public DurationInputs? RecentDuration { get; init; }
        public MonsterIgnites.DamageRanges? AllDamageAgainstVines { get; init; }

        public Settings ScaleDamage(double more) => ScaleDamage(more, more);

        public Settings ScaleDamage(double nonCritical, double critical) => this with
        {
            Min = Min * nonCritical, Max = Max * nonCritical,
            CriticalMin = CriticalMin * critical, CriticalMax = CriticalMax * critical,
            AllDamageAgainstVines = AllDamageAgainstVines is { } vines
                ? new(vines.Min * nonCritical, vines.Max * nonCritical, vines.CriticalMin * critical, vines.CriticalMax * critical)
                : null,
            TargetConditions = TargetConditions is null ? null : Array.ConvertAll(TargetConditions,
                ranges => ranges?.Scale(nonCritical, critical)),
        };

        /// <summary><paramref name="local"/>: the attacking weapon's local stats (none for a spell).</summary>
        public static Settings From(IEnumerable<(uint Stat, int Value)> rows, string hand, Func<uint, int> get,
            IReadOnlyDictionary<uint, int>? local = null, bool projectileAttack = false, int additionalDurationPct = 0)
        {
            if (Prohibited(get)) return None;
            var r = rows.ToDictionary(x => x.Stat, x => x.Value);
            double faster = Faster(get);
            if (faster <= 0) return None;
            bool hasOverrides = Quantities.HasOverrides;
            double DpsFromPerMinute(int perMinute)
            {
                double code = perMinute / 60.0 * faster;
                return !hasOverrides ? code
                    : Quantities.OfDouble("poison_dps_from_per_minute", code, DpsFromPerMinuteInputs, [perMinute, faster]);
            }
            double Row(string bound, string kind) =>
                DpsFromPerMinute(r.GetValueOrDefault(Stat.Of($"{bound}_poison_damage_to_deal_per_minute_from_{kind}_{hand}_damage")));
            MonsterIgnites.DamageRanges ReadRanges(int conditions, bool vines)
            {
                double Bound(bool maximum, bool critical) => DpsFromPerMinute(r.GetValueOrDefault(conditions == 0
                    ? VinePoisonDamageRow(hand, maximum, critical)
                    : ContactPoisonDamageRow(hand, conditions, vines, maximum, critical)));
                return new(Bound(false, false), Bound(true, false), Bound(false, true), Bound(true, true));
            }
            bool againstVines = get(Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines) > 0;
            ContactPoisonRanges?[]? targetConditions = null;
            if (get(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct) != 0
                || get(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) != 0 || get(Stat.PoisonDamagePlusPctVsBleedingEnemies) != 0)
            {
                for (int condition = 1; condition <= (FreshTarget | BleedingTarget); condition++)
                {
                    if (!r.ContainsKey(ContactPoisonDamageRow(hand, condition, false, false, false))) continue;
                    targetConditions ??= new ContactPoisonRanges?[4];
                    targetConditions[condition] = new(ReadRanges(condition, false), againstVines ? ReadRanges(condition, true) : null);
                }
                if (targetConditions is not null)
                    targetConditions[FreshTarget | BleedingTarget] ??= targetConditions[FreshTarget] ?? targetConditions[BleedingTarget];
            }
            int rawChance = get(Stat.BaseChanceToPoisonOnHitPct), chaosChance = get(Stat.ChaosDamageChanceToPoisonPct);
            int chance = (int)Math.Clamp((long)rawChance + chaosChance, 0, 100);
            if (hasOverrides)
                chance = (int)Math.Clamp(Quantities.Of("poison_chance_clamped", chance, ChanceInputs, [rawChance, chaosChance]), 0, 100);
            int projectileChance = projectileAttack
                ? Math.Clamp(get(Stat.ProjectileAttacksChanceToPoisonOnHitPctIfYouHaveBeastMinion), 0, 100) : 0;
            var duration = new DurationInputs(get(Stat.BasePoisonDurationPlusPct), PoisonDurationIncrease(get),
                get(Stat.BaseAllAilmentDurationPlusPct), additionalDurationPct, faster, MonsterIgnites.DurationMultiplier(get),
                get(Stat.ActiveSkillPoisonDurationPlusPctFinal), get(Stat.PoisonDurationPlusPctPerPoisonAppliedRecently));
            double seconds = duration.Seconds();
            return new(chance, Row("minimum", "non_critical"), Row("maximum", "non_critical"),
                Row("minimum", "critical"), Row("maximum", "critical"), seconds,
                local?.GetValueOrDefault(Stat.LocalPoisonOnHitPct) ?? 0, projectileChance, Secondary: hand == "secondary",
                NeverFromCrit: get(Stat.KeystoneElementalOverload) != 0,
                OnlyFromCrit: get(Stat.KeystoneAilmentCrit) != 0)
            {
                AllDamageWithWeapon = local?.GetValueOrDefault(Stat.LocalAllDamageCanPoison) is not (null or 0),
                WeaponCriticalChance = local?.GetValueOrDefault(Stat.LocalPoisonOnCriticalStrikeChancePct) ?? 0,
                WeaponQuadrupleDamageChance = local?.GetValueOrDefault(Stat.LocalChanceForPoisonDamagePlus300PctFinalInflictedWithWeapon) ?? 0,
                AdditionalWithWeapon = local?.GetValueOrDefault(Stat.LocalNumAdditionalPoisonsToInflictWhenInflictingPoison) ?? 0,
                RecentDuration = duration.PerPoison == 0 ? null : duration,
                AllDamageAgainstVines = againstVines ? ReadRanges(0, true) : null,
                TargetConditions = targetConditions,
            };
        }
    }

    public const int FreshTarget = 1, BleedingTarget = 2;

    public readonly record struct ContactPoisonRanges(MonsterIgnites.DamageRanges Regular,
        MonsterIgnites.DamageRanges? AgainstVines)
    {
        public ContactPoisonRanges Scale(double nonCritical, double critical)
        {
            MonsterIgnites.DamageRanges ScaleOne(MonsterIgnites.DamageRanges value) =>
                new(value.Min * nonCritical, value.Max * nonCritical, value.CriticalMin * critical, value.CriticalMax * critical);
            return new(ScaleOne(Regular), AgainstVines is { } vines ? ScaleOne(vines) : null);
        }
    }

    public static uint ContactPoisonDamageRow(string hand, int conditions, bool vines, bool maximum, bool critical) =>
        Stat.Of($"server_poison_contact_{hand}_{conditions}_{vines}_{maximum}_{critical}");

    public static uint VinePoisonDamageRow(string hand, bool maximum, bool critical) =>
        Stat.Of($"server_poison_against_grasping_vines_{hand}_{(maximum ? "maximum" : "minimum")}_{(critical ? "critical" : "non_critical")}");

    // Restrictions on the hit's source types also apply to "all damage can poison".
    // They do not prohibit the resulting chaos damage over time.
    public readonly record struct SourceLimits(bool PhysicalBlocked, bool ChaosBlocked, bool OnlyChaos)
    {
        public static SourceLimits Read(Func<uint, int> get) => new(
            get(Stat.PhysicalDamageCannotPoison) != 0 || get(Stat.VirtualPhysicalDamageCannotPoison) != 0,
            get(Stat.ChaosDamageCannotPoison) != 0 || get(Stat.VirtualChaosDamageCannotPoison) != 0,
            get(Stat.NonChaosDamageCannotPoison) != 0);

        public bool Allows(DamageType type) => type == DamageType.Chaos ? !ChaosBlocked
            : !OnlyChaos && (type != DamageType.Physical || !PhysicalBlocked);

        public DamageType[] Filter(DamageType[] types) => this == default ? types : [.. types.Where(Allows)];
    }

    /// <summary>Whether the attacker cannot poison: poison deals chaos damage, so a chaos prohibition stops it even from
    /// physical damage (PoB CalcOffence gates poison on <c>canDeal.Chaos</c>). There is no attacker-side
    /// "cannot_poison_enemies" row in the client Stats table, so only the real prohibitions are read:
    /// global ailment prohibitions and restrictions on chaos damage over time.</summary>
    public static bool Prohibited(Func<uint, int> get) =>
        get(Stat.NeverAnyAilment) != 0 || get(Stat.NeverDamagingAilments) != 0
        || get(Stat.DealNoPoisonDamageOverTime) != 0
        || DamageStats.ProhibitedOverTime(DamageType.Chaos, get);

    public readonly record struct DurationInputs(int BaseIncreased, int PoisonIncreased, int AllAilmentsIncreased,
        int AdditionalIncreased, double Faster, double Multiplier, int SkillFinal, int PerPoison, double VolkuurFactor = 1)
    {
        public double Seconds(int recentIncreased = 0)
        {
            double baseSeconds = BaseSeconds(BaseIncreased, PoisonIncreased, AllAilmentsIncreased,
                ActorScale.Saturate((long)AdditionalIncreased + recentIncreased));
            double seconds = baseSeconds / Faster * Multiplier * Math.Max(0, 1 + SkillFinal / 100d);
            if (Quantities.HasOverrides)
                seconds = Math.Max(0, Quantities.OfDouble("poison_effective_seconds", seconds, EffectiveSecondsInputs,
                    [baseSeconds, Faster, Multiplier, SkillFinal]));
            return seconds * VolkuurFactor;
        }
    }

    static int PoisonDurationIncrease(Func<uint, int> get) =>
        ActorScale.Saturate((long)get(Stat.PoisonDurationPlusPct)
            + (get(Stat.Intelligence) >= 150 ? get(Stat.PoisonDurationPlusPctWithOver150Intelligence) : 0));

    public static double BaseSeconds(Func<uint, int> get, int additionalDurationPct = 0) =>
        BaseSeconds(get(Stat.BasePoisonDurationPlusPct), PoisonDurationIncrease(get),
            get(Stat.BaseAllAilmentDurationPlusPct), additionalDurationPct);

    static double BaseSeconds(int baseInc, int poisonInc, int allInc, int additionalDurationPct)
    {
        double code = Ailments.PoisonDurationSeconds
            * Math.Max(0, 1 + ((double)baseInc + poisonInc + allInc + additionalDurationPct) / 100);
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("poison_base_seconds", code, BaseSecondsInputs, [Ailments.PoisonDurationSeconds, baseInc, poisonInc, allInc, additionalDurationPct]));
    }

    public static double Faster(Func<uint, int> get)
    {
        int fasterPoison = get(Stat.FasterPoisonPct), fasterAilments = get(Stat.DamagingAilmentsDealDamagePlusPctFaster);
        double code = Math.Max(0, 1 + ((double)fasterPoison + fasterAilments) / 100.0);
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("poison_faster_multiplier", code, FasterInputs, [fasterPoison, fasterAilments]));
    }

    /// <summary>The target's poison duration multiplier. There is no <c>base_self_poison_duration_-%</c> row in the
    /// client Stats table. The player side already reads the real ones (<c>self_poison_duration_+%</c> and its
    /// <c>_final</c> form among them), so a monster target uses the same rule.</summary>
    public static double SelfDuration(Func<uint, int> target) =>
        IncomingDamagingAilments.SelfDuration(target, bleed: false);

    // Skill: the skill that applied the stack (the ambient damage source's), for damage reports.
    readonly record struct Poison(double From, EffectDeadline Expiry, double DamagePerSecond, KillLootSupport Loot,
        Player? Owner, bool SourceIsPlayer = true, bool Inflicted = true, string? Skill = null)
    {
        // A cleanse stops accrual without shortening the duration left at an earlier death.
        public double Until { get; init; } = Expiry.Until;
    }
    List<double>? cleanses;
    readonly List<Poison> active = [];

    /// <summary>Whether ticks record which skills' stacks dealt them (<see cref="TakeShares"/>); set by a caller with a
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
    /// whose live stacks dealt it.</summary>
    public void TakeShares(int total, List<(string? Skill, int Damage)> parts)
    {
        if (shares is null) { parts.Clear(); if (total > 0) parts.Add((null, total)); return; }
        shares.Take(total, parts);
    }

    /// <summary>The same split, each part keeping the player whose stacks dealt it (null for a stack with no player
    /// owner):
    /// two players' stacks of a skill with the same name stay apart.</summary>
    public void TakeShares(int total, List<(Player? Owner, string? Skill, int Damage)> parts)
    {
        if (shares is null) { parts.Clear(); if (total > 0) parts.Add((null, null, total)); return; }
        shares.Take(total, parts);
    }

    // A later degeneration pass can sample a cut already retired by the poison pass.
    // Keep the loot modifiers and source ID without retaining the player.
    readonly record struct PastPoison(double From, double Until, uint? Source, KillLootSupport Loot,
        double DamagePerSecond, EffectDeadline Expiry);
    List<PastPoison>? elapsed;
    double latestEnd = double.NegativeInfinity;

    public bool InflictedBy(uint source, double at)
    {
        foreach (var stack in active)
            if (stack.Inflicted && stack.Owner?.Id == source && stack.From <= at && at < stack.Until) return true;
        if (elapsed is not null && at < latestEnd)
            foreach (var stack in elapsed)
                if (stack.Source == source && stack.From <= at && at < stack.Until) return true;
        return false;
    }

    public void CollectChanges(double from, double until, ref List<double>? cuts)
    {
        foreach (var stack in active) Collect(stack.From, stack.Until, ref cuts);
        if (elapsed is not null && from < latestEnd)
            foreach (var stack in elapsed) Collect(stack.From, stack.Until, ref cuts);

        void Collect(double start, double end, ref List<double>? result)
        {
            if (from < start && start < until) (result ??= []).Add(start);
            if (from < end && end < until) (result ??= []).Add(end);
        }
    }

    // Clipping leaves the part before the cleanse payable by the regular poison pass.
    public void EndAt(double now)
    {
        for (int i = active.Count - 1; i >= 0; i--)
            if (active[i].From >= now) active.RemoveAt(i);
            else if (active[i].Until > now) active[i] = active[i] with { Until = now };
        if (active.Count == 0 || now <= last)
        {
            // The carried fraction is dropped, and so are the weights that described it.
            shares?.Truncate(0, carry);
            carry = 0;
        }
        else (cleanses ??= []).Add(now);
        if (active.Count == 0) shares?.DiscardFraction();
        if (lifeRegenerationBlocks is { } blocks)
            for (int i = blocks.Count - 1; i >= 0; i--)
                if (blocks[i].From >= now) blocks.RemoveAt(i);
                else if (blocks[i].Until > now) blocks[i] = (blocks[i].From, now);
    }

    List<(double From, double Until)>? lifeRegenerationBlocks;
    double last, carry;

    /// <summary>The native <c>poison</c> buff instance on the monster (BuffDefinitions row 10).</summary>
    /// <summary>The row of the buff that shows the set (its source: BuffSource), null while none (Game.ShowDot).</summary>
    public ushort? Buff;

    /// <summary>The attacking object shown as the buff source (0 for generic self-created poisons).</summary>
    public uint BuffSource;

    /// <summary>Moves the active stacks and integration state to a fresh owner without restarting either.</summary>
    public void MoveTo(MonsterPoisons target)
    {
        if (ReferenceEquals(this, target)) return;
        target.active.AddRange(active);
        if (elapsed is not null) (target.elapsed ??= []).AddRange(elapsed);
        target.latestEnd = Math.Max(target.latestEnd, latestEnd);
        elapsed = null;
        latestEnd = double.NegativeInfinity;
        target.lifeRegenerationBlocks = lifeRegenerationBlocks;
        lifeRegenerationBlocks = null;
        target.last = last;
        target.carry = carry;
        target.cleanses = cleanses;
        cleanses = null;
        target.expiryRate = expiryRate;
        target.DiedPoisoned = DiedPoisoned;
        target.BuffSource = BuffSource;
        target.Buff = null;
        if (shares is not null) shares.MoveTo(target.shares ??= new());

        active.Clear();
        last = 0;
        carry = 0;
        expiryRate = 1;
        DiedPoisoned = false;
        BuffSource = 0;
        Buff = null;
    }

    public bool Poisoned => active.Count > 0;

    public bool Idle => active.Count == 0 && Buff is null;

    public double Until => active.Count == 0 ? 0 : active.Max(p => p.Until);

    /// <summary>Seconds with any poison and seconds summed over all stacks, before Advance removes expired ones.</summary>
    public (double Poisoned, double Stacked) ActiveSeconds(double from, double until)
    {
        if (from >= until || active.Count == 0) return default;
        // Normally appended in combat order. Delayed hits can arrive with an earlier start.
        List<Poison> ordered = active;
        for (int i = 1; i < active.Count; i++)
            if (active[i].From < active[i - 1].From)
            {
                ordered = [.. active.OrderBy(p => p.From)];
                break;
            }
        double covered = from, poisoned = 0, stacked = 0;
        foreach (var poison in ordered)
        {
            double start = Math.Max(from, poison.From), end = Math.Min(until, poison.Until);
            if (start >= end) continue;
            stacked += end - start;
            poisoned += Math.Max(0, end - Math.Max(covered, start));
            covered = Math.Max(covered, end);
        }
        return (poisoned, stacked);
    }

    public int Stacks(double now)
    {
        int count = 0;
        foreach (var p in active)
            if (p.From <= now && now < p.Until) count++;
        if (elapsed is not null && now < latestEnd)
            foreach (var stack in elapsed)
                if (stack.From <= now && now < stack.Until) count++;
        return count;
    }

    public bool HasPoisonFrom(Player owner, double now)
    {
        foreach (var poison in active)
            if (poison.SourceIsPlayer && ReferenceEquals(poison.Owner, owner) && poison.From <= now && now < poison.Until) return true;
        return false;
    }

    public double TotalDps(double now) =>
        active.Where(p => p.From <= now && now < p.Until).Sum(p => p.DamagePerSecond);

    public bool TryApply(Settings settings, bool critical, double now, int avoid, bool immune, Random random)
    {
        if (settings.NeverFromCrit) critical = false;
        if (settings.OnlyFromCrit && !critical) return false;
        if (immune || settings.Seconds <= 0 || !RandomRolls.Chance(settings.Chance, 100, random)
            || avoid > 0 && RandomRolls.Chance(avoid, 100, random)) return false;
        var (min, max) = critical ? (settings.CriticalMin, settings.CriticalMax) : (settings.Min, settings.Max);
        double dps = min + (Math.Max(min, max) - min) * random.NextDouble();
        return Add(now, dps, settings.Seconds);
    }

    public bool Add(double now, double perSecond, double seconds) => Add(now, perSecond, seconds, default);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot) =>
        Add(now, perSecond, seconds, loot, null);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot, Player? owner) =>
        Add(now, perSecond, seconds, loot, owner, preventsLifeRegeneration: false);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot, Player? owner, bool preventsLifeRegeneration) =>
        Add(now, perSecond, seconds, loot, owner, preventsLifeRegeneration, sourceIsPlayer: true);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot, Player? owner,
        bool preventsLifeRegeneration, bool sourceIsPlayer) =>
        Add(now, perSecond, seconds, loot, owner, preventsLifeRegeneration, sourceIsPlayer, sourceIsPlayer);

    public bool Add(double now, double perSecond, double seconds, KillLootSupport loot, Player? owner,
        bool preventsLifeRegeneration, bool sourceIsPlayer, bool inflicted)
    {
        if (!(perSecond > 0) || !(seconds > 0)) return false;
        double until = now + seconds / expiryRate;
        if (Quantities.HasOverrides)
            until = Quantities.OfDouble("poison_effective_until", until, EffectiveUntilInputs, [now, seconds, expiryRate]);
        if (!double.IsFinite(until) || until <= now) return false;
        cleared = advancedDeath = null; dotDeath = DiedPoisoned = false;
        if (active.Count == 0) { last = now; carry = 0; shares?.DiscardFraction(); }
        active.Add(new(now, new(until, expiryRate), perSecond, loot, owner, sourceIsPlayer, inflicted,
            DamageSourceScope.Current?.Skill));
        if (preventsLifeRegeneration)
            (lifeRegenerationBlocks ??= []).Add((now, until));
        return true;
    }

    public double LifeRegenerationTime(double from, double until, Func<double, double, double> measure)
    {
        if (lifeRegenerationBlocks is not { Count: > 0 } blocks) return measure(from, until);
        double result = 0;
        foreach (var block in blocks)
        {
            if (block.Until <= from) continue;
            if (block.From >= until) break;
            if (from < block.From) result += measure(from, block.From);
            from = Math.Max(from, block.Until);
            if (from >= until) return result;
        }
        return result + measure(from, until);
    }

    public void ForgetLifeRegenerationBlocks(double through) =>
        lifeRegenerationBlocks?.RemoveAll(block => block.Until <= through);

    /// <summary>Sums the concurrent chaos damage of all active poison stacks from last advance to <paramref name="until"/>,
    /// multiplied by the monster's chaos mitigation <paramref name="factor"/>.</summary>
    public int Advance(double until, double factor, uint? lifeAtStart = null) => Advance(until, factor, out _, lifeAtStart);

    /// <summary>The same advance, also reporting the end of the last cut where the active stacks dealt positive damage:
    /// not the frame time, and null when no positive mitigated subinterval existed.</summary>
    public int Advance(double until, double factor, out double? lastDamageAt, uint? lifeAtStart = null)
        => (int)Advance(until, factor, out lastDamageAt, lifeAtStart, null, null, round: true);

    /// <summary>Advances once and leaves rounding to a recipient that routes the raw damage to multiple pools.</summary>
    public double AdvanceUnrounded(double until, out double? lastDamageAt) =>
        Advance(until, 1, out lastDamageAt, null, null, null, round: false);

    public double AccruedThrough => last;

    public int Advance(double until, IEnumerable<double> boundaries, Func<double, double> factorAt, uint? lifeAtStart) =>
        (int)Advance(until, 0, out _, lifeAtStart, boundaries, factorAt, round: true);

    double Advance(double until, double factor, out double? lastDamageAt, uint? lifeAtStart,
        IEnumerable<double>? boundaries, Func<double, double>? factorAt, bool round)
    {
        lastDamageAt = null;
        if (active.Count == 0 || !(until > last)) return 0;
        advancedDeath = null;
        var deadlines = active.SelectMany(p => new[] { p.From, p.Until });
        if (boundaries is not null) deadlines = deadlines.Concat(boundaries);
        if (cleanses is not null) deadlines = deadlines.Concat(cleanses);
        var cuts = deadlines.Where(t => last < t && t < until).Append(last).Append(until).Distinct().Order().ToArray();
        double damage = carry;
        for (int k = 1; k < cuts.Length; k++)
        {
            double mid = (cuts[k - 1] + cuts[k]) / 2;
            double sumDps = active.Where(p => p.From <= mid && mid < p.Until).Sum(p => p.DamagePerSecond);
            double seconds = cuts[k] - cuts[k - 1];
            double segFactor = Math.Max(0, factorAt?.Invoke(mid) ?? factor);
            double mitigated = sumDps * segFactor;
            if (Quantities.HasOverrides && sumDps > 0)
                mitigated = Math.Max(0, Quantities.OfDouble("poison_segment_mitigated", mitigated, SegmentMitigatedInputs,
                    [sumDps, segFactor]));
            if (mitigated > 0 && seconds > 0)
            {
                lastDamageAt = cuts[k];
                if (TrackSkills)
                    foreach (var poison in active)
                        if (poison.From <= mid && mid < poison.Until)
                            (shares ??= new()).Add(poison.Owner, poison.Skill,
                                poison.DamagePerSecond * segFactor * seconds);
            }

            double stepDamage = mitigated * seconds;
            // Preserve the stacks at the lethal contact, even when this advance also expires them. Death callbacks
            // run after the step and cannot recover that state from the live list.
            if (advancedDeath is null && lifeAtStart is > 0 && mitigated > 0 && RecoveryPool.SnapWholePoint(damage + stepDamage) >= lifeAtStart.Value)
            {
                double at = cuts[k - 1] + Math.Clamp((lifeAtStart.Value - damage) / mitigated, 0, seconds);
                advancedDeath = CaptureDeath(at, mid);
            }
            damage += stepDamage;
            // A new set after a cleanse cannot inherit the old set's fractional point.
            // Whole damage and any lethal snapshot still belong to this payment.
            // The weights of the dropped fraction go with it.
            if (round && cleanses?.Contains(cuts[k]) == true)
            {
                double kept = Math.Floor(RecoveryPool.SnapWholePoint(damage));
                shares?.Truncate(kept, damage);
                damage = kept;
            }
        }
        if (cleanses is not null)
        {
            cleanses.RemoveAll(at => at <= until);
            if (cleanses.Count == 0) cleanses = null;
        }
        last = until;
        elapsed?.RemoveAll(stack => stack.Until <= until - 10);
        active.RemoveAll(stack =>
        {
            if (stack.Until > until) return false;
            if (stack.Until > until - 10)
            {
                (elapsed ??= []).Add(new(stack.From, stack.Until, stack.Inflicted ? stack.Owner?.Id : null,
                    stack.Loot, stack.DamagePerSecond, stack.Expiry));
                latestEnd = Math.Max(latestEnd, stack.Until);
            }
            return true;
        });
        if (!round)
        {
            carry = 0;
            return damage;
        }
        int whole = (int)Math.Clamp(RecoveryPool.SnapWholePoint(damage), 0, int.MaxValue);
        carry = active.Count == 0 ? 0 : damage - whole;
        if (shares is not null)
        {
            shares.Owe(whole);
            // The last stack ended: its fraction is dropped with the carry, and so are the weights only it described.
            if (active.Count == 0) shares.DiscardFraction();
        }
        return whole;
    }

    public void Clear()
    {
        elapsed?.Clear();
        latestEnd = double.NegativeInfinity;
        active.Clear(); lifeRegenerationBlocks = null; cleanses = null; carry = 0;
        shares?.Clear();
        cleared = advancedDeath = null; dotDeath = DiedPoisoned = false;
    }

    public void ClearAtDeath(double now, bool poisonDeath = false)
    {
        if (!dotDeath) cleared = (poisonDeath ? advancedDeath : null) ?? cleared ?? CaptureDeath(now, now);
        DiedPoisoned = cleared is not null; active.Clear(); lifeRegenerationBlocks = null; cleanses = null; carry = 0;
        shares?.Clear();
    }

    /// <summary>Freeze the poison on an accepted death before asynchronous kill presentation can outlive it.</summary>
    public void RememberDeath(double now) => RememberDeath(now, poisonDeath: false);

    public void RememberDeath(double now, bool poisonDeath)
    {
        dotDeath = false;
        cleared = (poisonDeath ? advancedDeath : null) ?? CaptureDeath(now, now);
        DiedPoisoned = cleared is not null;
    }

    // An empty snapshot is final too. A poison applied on or after the crossing cannot
    // enter through the deferred callback or through the next poison cleanup.
    bool dotDeath;

    public void RememberDotDeath(double at)
    {
        dotDeath = true;
        cleared = advancedDeath is { } lethal && lethal.At == at ? lethal : CaptureDeath(at, Math.BitDecrement(at));
        DiedPoisoned = cleared.HasValue;
    }

    readonly record struct DeathPoison(double At, double Remaining, (double DamagePerSecond, double Until) Strongest, int Stacks,
        DegenLootSource Loot, Player? Owner);
    DeathPoison? cleared, advancedDeath;
    public Player? LethalPoisonOwner => advancedDeath?.Owner;
    public DegenLootSource? DeathLoot => (cleared ?? advancedDeath)?.Loot;
    public double? DeathLootAt => (cleared ?? advancedDeath)?.At;

    public DegenLootSource? EarliestLootAt(double now)
    {
        DegenLootSource? earliest = null;
        foreach (var poison in active)
            earliest = DegenLootSource.Include(earliest, poison.From, poison.Until, now, poison.Loot);
        if (now < latestEnd && elapsed is not null)
            foreach (var poison in elapsed)
                earliest = DegenLootSource.Include(earliest, poison.From, poison.Until, now, poison.Loot);
        return earliest;
    }

    /// <summary>The death's timestamp and remaining poison damage before target mitigation. A deferred death callback
    /// retains that snapshot even after the poison ticker drops the live stacks.</summary>
    public (double At, double Remaining)? RemainingAtDeath(double now)
    {
        var death = dotDeath ? cleared : cleared ?? CaptureDeath(now, now);
        return death is { } value ? (value.At, value.Remaining) : null;
    }

    public int StacksAtDeath(double now) => cleared?.Stacks ?? (dotDeath ? 0 : Stacks(now));

    DeathPoison? CaptureDeath(double at, double sample)
    {
        (double DamagePerSecond, double Until)? strongest = null;
        double remaining = 0;
        int count = 0;
        DegenLootSource? loot = null;
        Player? owner = null;
        double first = double.PositiveInfinity;
        foreach (var poison in active)
            if (poison.From <= sample && sample < poison.Until)
                Include(poison.From, poison.Expiry, poison.DamagePerSecond, poison.Loot, poison.Owner);
        if (elapsed is not null && sample < latestEnd)
            foreach (var poison in elapsed)
                if (poison.From <= sample && sample < poison.Until)
                    Include(poison.From, poison.Expiry, poison.DamagePerSecond, poison.Loot, null);
        return strongest is { } best && loot is { } source
            ? new(at, remaining, best, count, source, owner) : null;

        void Include(double from, EffectDeadline expiry, double dps, KillLootSupport support, Player? by)
        {
            var (until, rate) = expiry.At(sample == at ? at : Math.BitDecrement(at));
            double rem = dps * Math.Max(0, until - at) * rate;
            if (Quantities.HasOverrides)
                rem = Quantities.OfDouble("poison_remaining_damage", rem, RemainingDamageInputs,
                    [dps, until, at, rate]);
            remaining += Math.Max(0, rem);
            // Simultaneous stacks keep application order for kill credit. Loot has its own tie-break.
            if (from < first) (first, owner) = (from, by);
            loot = DegenLootSource.Earliest(loot, new(from, support));
            count++;
            if (strongest is not { } old || dps > old.DamagePerSecond
                || dps == old.DamagePerSecond && until > old.Until)
                strongest = (dps, until);
        }
    }

    /// <summary>The highest damage stack still running at <paramref name="now"/>, or the one the death that cleared the
    /// poisons ended (<see cref="ClearAtDeath"/>): a deferred kill callback keeps the state of that death.</summary>
    public (double DamagePerSecond, double Until)? Strongest(double now) =>
        cleared?.Strongest ?? (dotDeath ? null : StrongestOf(active.Where(p => p.From <= now && now < p.Until)));

    static (double DamagePerSecond, double Until)? StrongestOf(IEnumerable<Poison> stacks)
    {
        (double, double)? best = null;
        foreach (var p in stacks)
            if (best is not { } b || p.DamagePerSecond > b.Item1 || p.DamagePerSecond == b.Item1 && p.Until > b.Item2)
                best = (p.DamagePerSecond, p.Until);
        return best;
    }

    public bool DiedPoisoned { get; private set; }
}
