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
        RemainingDamageInputs = ["dps", "until", "at", "expiry_rate"];

    double expiryRate = 1;
    public void SetExpiryRate(double now, double rate)
    {
        double clamped = Math.Max(.25, rate);
        if (Quantities.HasOverrides)
            clamped = Math.Max(.25, Quantities.OfDouble("poison_set_expiry_rate", clamped, RateInputs, [rate]));
        for (int i = 0; i < active.Count; i++)
            active[i] = active[i] with { Until = RecipientEffectTime.RetimedDeadline(active[i].Until, now, expiryRate, clamped) };
        // Each qualifying stack keeps its own deadline even after damage has advanced past it.
        if (lifeRegenerationBlocks is { } blocks)
            for (int i = 0; i < blocks.Count; i++)
                if (blocks[i].Until > now)
                    blocks[i] = (blocks[i].From, RecipientEffectTime.RetimedDeadline(blocks[i].Until, now, expiryRate, clamped));
        expiryRate = clamped;
        RecomputeBounds();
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
            double Row(string bound, string kind) =>
                r.GetValueOrDefault(Stat.Of($"{bound}_poison_damage_to_deal_per_minute_from_{kind}_{hand}_damage")) / 60.0 * faster;
            MonsterIgnites.DamageRanges ReadRanges(int conditions, bool vines)
            {
                double Bound(bool maximum, bool critical) => r.GetValueOrDefault(conditions == 0
                    ? VinePoisonDamageRow(hand, maximum, critical)
                    : ContactPoisonDamageRow(hand, conditions, vines, maximum, critical)) / 60.0 * faster;
                return new(Bound(false, false), Bound(true, false), Bound(false, true), Bound(true, true));
            }
            bool againstVines = get(Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines) > 0;
            ContactPoisonRanges?[]? targetConditions = null;
            if (get(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct) != 0
                || get(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) != 0)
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
            if (Quantities.HasOverrides)
                chance = (int)Math.Clamp(Quantities.Of("poison_chance_clamped", chance, ChanceInputs, [rawChance, chaosChance]), 0, 100);
            int projectileChance = projectileAttack
                ? Math.Clamp(get(Stat.ProjectileAttacksChanceToPoisonOnHitPctIfYouHaveBeastMinion), 0, 100) : 0;
            var duration = new DurationInputs(get(Stat.BasePoisonDurationPlusPct), get(Stat.PoisonDurationPlusPct),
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

    /// <summary>Whether the attacker cannot poison: poison deals chaos damage, so a chaos prohibition stops it even from
    /// physical damage (PoB CalcOffence gates poison on <c>canDeal.Chaos</c>). There is no attacker-side
    /// "cannot_poison_enemies" row in the client Stats table, so only the real prohibitions are read:
    /// <c>never_damaging_ailments</c> and the chaos prohibition.</summary>
    public static bool Prohibited(Func<uint, int> get) =>
        get(Stat.NeverDamagingAilments) != 0 || DamageStats.Prohibited(DamageType.Chaos, get);

    public static bool Prohibited(IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill) =>
        (playerStats.GetValueOrDefault(Stat.NeverDamagingAilments) + (skill is not null ? skill.GetValueOrDefault(Stat.NeverDamagingAilments) : 0)) != 0
        || DamageStats.Prohibited(DamageType.Chaos, playerStats, skill);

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

    public static double BaseSeconds(Func<uint, int> get, int additionalDurationPct = 0) =>
        BaseSeconds(get(Stat.BasePoisonDurationPlusPct), get(Stat.PoisonDurationPlusPct),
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

    public static double SelfDuration(MonsterModEffects target) =>
        IncomingDamagingAilments.SelfDuration(target, bleed: false);

    readonly record struct Poison(double From, double Until, double DamagePerSecond, KillLootSupport Loot, Player? Owner, bool SourceIsPlayer = true);
    readonly List<Poison> active = [];
    List<(double From, double Until)>? lifeRegenerationBlocks;
    double last, carry;
    double activeMaxFrom = double.NegativeInfinity;
    double activeMinUntil = double.PositiveInfinity;
    double activeMaxUntil;

    void RecomputeBounds()
    {
        int n = active.Count;
        if (n == 0)
        {
            activeMaxFrom = double.NegativeInfinity;
            activeMinUntil = double.PositiveInfinity;
            activeMaxUntil = 0;
            return;
        }
        double maxF = active[0].From, minU = active[0].Until, maxU = minU;
        for (int i = 1; i < n; i++)
        {
            var p = active[i];
            if (p.From > maxF) maxF = p.From;
            if (p.Until < minU) minU = p.Until;
            if (p.Until > maxU) maxU = p.Until;
        }
        activeMaxFrom = maxF;
        activeMinUntil = minU;
        activeMaxUntil = maxU;
    }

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
        target.RecomputeBounds();
        target.lifeRegenerationBlocks = lifeRegenerationBlocks;
        lifeRegenerationBlocks = null;
        target.last = last;
        target.carry = carry;
        target.expiryRate = expiryRate;
        target.DiedPoisoned = DiedPoisoned;
        target.BuffSource = BuffSource;
        target.Buff = null;

        active.Clear();
        RecomputeBounds();
        last = 0;
        carry = 0;
        expiryRate = 1;
        DiedPoisoned = false;
        BuffSource = 0;
        Buff = null;
    }

    public bool Poisoned => active.Count > 0;

    public bool Idle => active.Count == 0 && Buff is null;

    public double Until => active.Count == 0 ? 0 : activeMaxUntil;

    public int Stacks(double now)
    {
        int n = active.Count;
        if (n == 0) return 0;
        if (now >= activeMaxFrom && now < activeMinUntil) return n;
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            var p = active[i];
            if (p.From <= now && now < p.Until) count++;
        }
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
        bool preventsLifeRegeneration, bool sourceIsPlayer)
    {
        if (!(perSecond > 0) || !(seconds > 0)) return false;
        double until = now + seconds / expiryRate;
        if (Quantities.HasOverrides)
            until = Quantities.OfDouble("poison_effective_until", until, EffectiveUntilInputs, [now, seconds, expiryRate]);
        if (!double.IsFinite(until) || until <= now) return false;
        cleared = advancedDeath = null; DiedPoisoned = false;
        if (active.Count == 0)
        {
            last = now; carry = 0;
            activeMaxFrom = now;
            activeMinUntil = until;
            activeMaxUntil = until;
        }
        else
        {
            if (now > activeMaxFrom) activeMaxFrom = now;
            if (until < activeMinUntil) activeMinUntil = until;
            if (until > activeMaxUntil) activeMaxUntil = until;
        }
        active.Add(new(now, until, perSecond, loot, owner, sourceIsPlayer));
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
        => Advance(until, factor, out lastDamageAt, lifeAtStart, null, null);

    public double AccruedThrough => last;

    public int Advance(double until, IEnumerable<double> boundaries, Func<double, double> factorAt, uint? lifeAtStart) =>
        Advance(until, 0, out _, lifeAtStart, boundaries, factorAt);

    int Advance(double until, double factor, out double? lastDamageAt, uint? lifeAtStart,
        IEnumerable<double>? boundaries, Func<double, double>? factorAt)
    {
        lastDamageAt = null;
        int n = active.Count;
        if (n == 0 || !(until > last)) return 0;
        advancedDeath = null;
        double damage = carry;
        // Fast path (99%+ of ticks): no external boundaries/factor callback and no stack starts or ends strictly inside (last, until).
        if (boundaries is null && factorAt is null && activeMaxFrom <= last && activeMinUntil >= until)
        {
            double mid = (last + until) * 0.5;
            double sumDps = 0;
            for (int i = 0; i < n; i++) sumDps += active[i].DamagePerSecond;
            double seconds = until - last;
            double segFactor = Math.Max(0, factor);
            double mitigated = sumDps * segFactor;
            if (Quantities.HasOverrides && sumDps > 0)
                mitigated = Math.Max(0, Quantities.OfDouble("poison_segment_mitigated", mitigated, SegmentMitigatedInputs,
                    [sumDps, segFactor]));
            if (mitigated > 0 && seconds > 0) lastDamageAt = until;
            double stepDamage = mitigated * seconds;
            if (lifeAtStart is > 0 && mitigated > 0 && damage + stepDamage >= lifeAtStart.Value)
            {
                double at = last + Math.Clamp((lifeAtStart.Value - damage) / mitigated, 0, seconds);
                advancedDeath = CaptureDeath(at, mid);
            }
            damage += stepDamage;
        }
        else
        {
            var deadlines = active.SelectMany(p => new[] { p.From, p.Until });
            if (boundaries is not null) deadlines = deadlines.Concat(boundaries);
            var cuts = deadlines.Where(t => last < t && t < until).Append(last).Append(until).Distinct().Order().ToArray();
            for (int k = 1; k < cuts.Length; k++)
            {
                double mid = (cuts[k - 1] + cuts[k]) / 2;
                double sumDps = 0;
                for (int i = 0; i < n; i++)
                {
                    var p = active[i];
                    if (p.From <= mid && mid < p.Until) sumDps += p.DamagePerSecond;
                }
                double seconds = cuts[k] - cuts[k - 1];
                double segFactor = Math.Max(0, factorAt?.Invoke(mid) ?? factor);
                double mitigated = sumDps * segFactor;
                if (Quantities.HasOverrides && sumDps > 0)
                    mitigated = Math.Max(0, Quantities.OfDouble("poison_segment_mitigated", mitigated, SegmentMitigatedInputs,
                        [sumDps, segFactor]));
                if (mitigated > 0 && seconds > 0) lastDamageAt = cuts[k];

                double stepDamage = mitigated * seconds;
                // Preserve the stacks at the lethal contact, even when this advance also expires them. Death callbacks
                // run after the step and cannot recover that state from the live list.
                if (advancedDeath is null && lifeAtStart is > 0 && mitigated > 0 && damage + stepDamage >= lifeAtStart.Value)
                {
                    double at = cuts[k - 1] + Math.Clamp((lifeAtStart.Value - damage) / mitigated, 0, seconds);
                    advancedDeath = CaptureDeath(at, mid);
                }
                damage += stepDamage;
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
        return whole;
    }

    public void Clear()
    {
        active.Clear(); RecomputeBounds(); lifeRegenerationBlocks = null; carry = 0;
        cleared = advancedDeath = null; DiedPoisoned = false;
    }

    public void ClearAtDeath(double now, bool poisonDeath = false)
    {
        cleared = (poisonDeath ? advancedDeath : null) ?? cleared
            ?? CaptureDeath(now, now);
        DiedPoisoned = cleared is not null; active.Clear(); RecomputeBounds(); lifeRegenerationBlocks = null; carry = 0;
    }

    /// <summary>Freeze the poison on an accepted death before asynchronous kill presentation can outlive it.</summary>
    public void RememberDeath(double now) => RememberDeath(now, poisonDeath: false);

    public void RememberDeath(double now, bool poisonDeath)
    {
        cleared = (poisonDeath ? advancedDeath : null) ?? CaptureDeath(now, now);
        DiedPoisoned = cleared is not null;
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
        return earliest;
    }

    /// <summary>The death's timestamp and remaining poison damage before target mitigation. A deferred death callback
    /// retains that snapshot even after the poison ticker drops the live stacks.</summary>
    public (double At, double Remaining)? RemainingAtDeath(double now)
    {
        var death = cleared ?? CaptureDeath(now, now);
        return death is { } value ? (value.At, value.Remaining) : null;
    }

    public int StacksAtDeath(double now) => cleared?.Stacks ?? Stacks(now);

    DeathPoison? CaptureDeath(double at, double sample)
    {
        Poison? strongest = null;
        double remaining = 0;
        int count = 0;
        Poison? first = null;
        foreach (var poison in active)
        {
            if (poison.From <= at && at < poison.Until)
            {
                double rem = poison.DamagePerSecond * (poison.Until - at) * expiryRate;
                if (Quantities.HasOverrides)
                    rem = Quantities.OfDouble("poison_remaining_damage", rem, RemainingDamageInputs, [poison.DamagePerSecond, poison.Until, at, expiryRate]);
                remaining += Math.Max(0, rem);
            }
            if (!(poison.From <= sample && sample < poison.Until)) continue;
            if (first is null || poison.From < first.Value.From) first = poison;
            count++;
            if (strongest is not { } old || poison.DamagePerSecond > old.DamagePerSecond
                || poison.DamagePerSecond == old.DamagePerSecond && poison.Until > old.Until)
                strongest = poison;
        }
        return strongest is { } best && first is { } source
            ? new(at, remaining, (best.DamagePerSecond, best.Until), count, new(source.From, source.Loot), source.Owner) : null;
    }

    /// <summary>The highest damage stack still running at <paramref name="now"/>, or the one the death that cleared the
    /// poisons ended (<see cref="ClearAtDeath"/>): a deferred kill callback keeps the state of that death.</summary>
    public (double DamagePerSecond, double Until)? Strongest(double now) =>
        cleared?.Strongest ?? StrongestOf(active.Where(p => p.From <= now && now < p.Until));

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
