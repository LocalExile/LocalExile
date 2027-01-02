using GameServer.Core.World;


/// <summary>Per-event roll policies read from actual passive stats. These do not change the character's ordinary
/// resistance caps or turn a random chance into an average bonus. The caller rolls them once for each hit.</summary>
public readonly record struct HitRollModifiers(int DamageExtraRolls = 0, int EnemyDamageExtraRolls = 0,
    int TripleDamageChance = 0, int DamageMorePct = 0, int InvertElementalResistanceChance = 0, int EnemyHitsNinetyResistanceChance = 0,
    int DoubleDamageChance = 0, int SpellDoubleDamageChance = 0, bool ElementalTripleDamage = false)
{
    public int EnemyPhysicalExtraRolls { get; init; }
    bool DamageLuckBecomesUnexciting { get; init; }
    public int NecromancerAuraMorePct { get; init; }
    bool AlwaysDoubleDamage { get; init; }
    public bool DoubleDamageToChilled { get; init; }
    public bool ZeroChaosResistance { get; init; }
    public bool IgnoreLightningResistance { get; init; }
    public int DoubleDamageVsBleedingChance { get; init; }
    int DoubleStrikeDoubleDamageVsBleedingChance { get; init; }
    public int MoreAreaDamageChance { get; init; }
    public bool AreaHit { get; init; }
    public int ExtraChaos25Chance { get; init; }
    public int ExtraChaos50Chance { get; init; }
    public int ExtraChaos100Chance { get; init; }
    public int ElementalExtraRolls { get; init; }
    public bool NonCritLightningLucky { get; init; }

    public static HitRollModifiers From(Func<uint, int> get) => From(null, get);

    // The player's ordinary snapshot is a dictionary. Read it directly for per-hit rolls, keeping the same stat
    // list for skill and minion callers that supply a lookup function.
    internal static HitRollModifiers From(Dictionary<uint, int> stats) => From(stats, null);

    static HitRollModifiers From(Dictionary<uint, int>? stats, Func<uint, int>? get)
    {
        int Raw(uint key) => stats is null ? get!(key) : stats.TryGetValue(key, out int value) ? value : 0;
        int Read(uint key) =>
            key == Stat.BaseChanceToDealTripleDamagePct && Raw(Stat.Strength) >= 400
                ? ActorScale.Saturate((long)Raw(key) + Raw(Stat.ChanceToDealTripleDamagePctWhileAtLeast400Strength))
                : key == Stat.ChanceToDealDoubleDamagePct && Raw(Stat.Strength) >= 200
                    ? ActorScale.Saturate((long)Raw(key) + Raw(Stat.ChanceToDealDoubleDamagePctWhileAtLeast200Strength))
                    : Raw(key);
        return new(
            Read(Stat.BaseExtraDamageRolls), ActorScale.Saturate((long)Read(Stat.BaseEnemyExtraDamageRolls)
                + (Read(Stat.CursedByVulnerability) != 0 || Read(Stat.YouAreCursedWithVulnerability) != 0
                    ? Read(Stat.EnemyExtraDamageRollsWhileAffectedByVulnerability) : 0)),
            Read(Stat.BaseChanceToDealTripleDamagePct), Read(Stat.MarauderHiddenAscendancyDamagePlusPctFinal),
            Read(Stat.TreatEnemyResistancesAsNegatedOnElementalDamageHitPctChance),
            Read(Stat.EnemyHitsPctChanceToTreatElementalResistancesAs90Pct),
            Read(Stat.ChanceToDealDoubleDamagePct), Read(Stat.SpellChanceToDealDoubleDamagePct),
            Read(Stat.ElementalSkillsDealTripleDamage) != 0)
        {
            EnemyPhysicalExtraRolls = Read(Stat.EnemiesExtraDamageRollsWithPhysicalDamage),
            DebilitateDamagePct = Read(Stat.DebilitateDamagePlusPctFinal),
            SappedDamagePct = Read(Stat.SappedDamagePlusPctFinal),
            ZeroChaosResistance = Read(Stat.ZeroChaosResistance) != 0,
            IgnoreLightningResistance = Read(Stat.LightningResistanceDoesNotApplyToLightingDamage) != 0,
            DoubleDamageVsBleedingChance = Read(Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies),
            EnfeebleDamageMorePct = Read(Stat.EnfeebleDamagePlusPctFinal),
            CoveredInSpidersDamageMorePct = Read(Stat.CoveredInSpidersDamagePlusPctFinal),
            DoubleStrikeDoubleDamageVsBleedingChance = Read(Stat.DoubleStrikeChanceToDealDoubleDamagePctVsBleedingEnemies),
            MoreAreaDamageChance = Read(Stat.PctChanceToDeal150PctAreaDamagePlusPctFinal),
            ExtraChaos25Chance = Read(Stat.PctChanceToGain25PctNonChaosDamageToAddAsChaosDamage),
            ExtraChaos50Chance = Read(Stat.PctChanceToGain50PctNonChaosDamageToAddAsChaosDamage),
            ExtraChaos100Chance = Read(Stat.PctChanceToGain100PctNonChaosDamageToAddAsChaosDamage),
        DamageLuckBecomesUnexciting = Read(Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting) != 0,
            FireExtraRolls = Read(Stat.ExtraDamageRollsWithFireDamageIfHaveBlockedAttackRecently),
            ColdExtraRolls = Read(Stat.ExtraDamageRollsWithColdDamageIfHaveSuppressedSpellDamageRecently),
            LightningExtraRolls = Math.Max(Read(Stat.ExtraDamageRollsWithLightningDamage),
                Read(Stat.ExtraDamageRollsWithLightningDamageIfHaveBlockedSpellRecently)),
            ElementalExtraRolls = Read(Stat.ElementalDamageAdditionalRollsLuckyShocked) != 0 && Read(Stat.IsShocked) != 0 ? 1 : 0,
            NonCritLightningLucky = Read(Stat.ExtraDamageRollsWithLightningDamageOnNonCriticalHits) != 0,
        };
    }

    public int FireExtraRolls { get; init; }
    public int ColdExtraRolls { get; init; }
    public int LightningExtraRolls { get; init; }
    public int DebilitateDamagePct { get; init; }
    public int SappedDamagePct { get; init; }

    static readonly string[] DoubleDamageInputs = ["base_chance", "skill_chance", "int_val", "per_10_int", "spell_chance", "echo_chance"],
        SkillLuckInputs = ["current_rolls", "extra_rolls"];

    /// <summary>One skill's hit: the skill's own chance to deal double damage (Heavy Strike's gem) adds to the player's,
    /// a spell adds spell_chance_to_deal_double_damage_%, and the final repeat of a spell adds Awakened Spell Echo's
    /// spell_echo_plus_chance_double_damage_%_final. A skill's guarantee, including the socketed trigger support,
    /// is independent of chance modifiers. Attribute-scaled skill stats use complete groups of ten.</summary>
    public HitRollModifiers ForSkill(Func<uint, int> skill, bool spell, bool finalRepeat = false, int intelligence = 0,
        bool elementalSkill = false, string? effectId = null, bool area = false)
    {
        int skillChance = skill(Stat.ChanceToDealDoubleDamagePct),
            per10Int = skill(Stat.ChanceToDealDoubleDamagePctPer10Intelligence),
            spellChance = spell ? SpellDoubleDamageChance : 0,
            echoChance = spell && finalRepeat ? skill(Stat.SpellEchoPlusChanceDoubleDamagePctFinal) : 0;
        int doubleDamageChance = ActorScale.Saturate((long)DoubleDamageChance + skillChance
            + (long)(Math.Max(0, intelligence) / 10) * per10Int + spellChance + echoChance);
        if (Quantities.HasOverrides)
            doubleDamageChance = (int)Math.Clamp(Quantities.Of("hit_roll_double_damage_chance", doubleDamageChance,
                DoubleDamageInputs, [DoubleDamageChance, skillChance, intelligence, per10Int, spellChance, echoChance]), int.MinValue, int.MaxValue);
        return this with
        {
            AreaHit = AreaHit || area,
            DamageExtraRolls = ActorScale.Saturate((long)DamageExtraRolls + skill(Stat.BaseExtraDamageRolls)),
            DoubleDamageChance = doubleDamageChance,
            AlwaysDoubleDamage = AlwaysDoubleDamage || skill(Stat.AlwaysDealDoubleDamage) != 0,
            DoubleDamageVsBleedingChance = ActorScale.Saturate((long)DoubleDamageVsBleedingChance
                + skill(Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies)
                + (TargetStateModifiers.IsDoubleStrikeEffect(effectId)
                    ? (long)DoubleStrikeDoubleDamageVsBleedingChance
                        + skill(Stat.DoubleStrikeChanceToDealDoubleDamagePctVsBleedingEnemies)
                    : 0)),
            TripleDamageChance = ElementalTripleDamage && elementalSkill ? 100 : TripleDamageChance,
            InvertElementalResistanceChance = ActorScale.Saturate((long)InvertElementalResistanceChance
                + skill(Stat.TreatEnemyResistancesAsNegatedOnElementalDamageHitPctChance)),
            NonCritLightningLucky = NonCritLightningLucky || skill(Stat.ExtraDamageRollsWithLightningDamageOnNonCriticalHits) != 0,
        };
    }

    internal HitRollModifiers WithSkillLuck(int extraRolls)
    {
        if (extraRolls <= 0) return this;
        int code = DamageExtraRolls < 0 ? 0 : Math.Max(DamageExtraRolls, extraRolls);
        int rolls = !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("hit_roll_luck_with_skill", code, SkillLuckInputs, [DamageExtraRolls, extraRolls]), int.MinValue, int.MaxValue);
        return this with { DamageExtraRolls = rolls };
    }

    /// <summary>Weapon-local double-damage modifiers ("Attacks with this Weapon deal Double Damage" / "...to Chilled Enemies"):
    /// <paramref name="weaponLocal"/> holds the local stats of the hand that made the hit (null for a spell or a shield's
    /// swing), so the other hand's weapon never doubles it.</summary>
    public HitRollModifiers ForWeapon(IReadOnlyDictionary<uint, int>? weaponLocal)
    {
        if (weaponLocal is null) return this;
        bool always = weaponLocal.GetValueOrDefault(Stat.LocalDoubleDamageWithAttacks) > 0;
        bool chilled = weaponLocal.GetValueOrDefault(Stat.LocalDoubleDamageToChilledEnemies) > 0;
        bool invertElemental = weaponLocal.GetValueOrDefault(Stat.LocalTreatEnemyResistancesAsNegatedOnElementalDamageHit) > 0;
        int chance = weaponLocal.GetValueOrDefault(Stat.LocalDoubleDamageWithAttacksChancePct);
        if (!always && !chilled && !invertElemental && chance == 0) return this;
        return this with
        {
            DoubleDamageChance = always ? 100 : ActorScale.Saturate((long)DoubleDamageChance + chance),
            DoubleDamageToChilled = DoubleDamageToChilled || chilled,
            InvertElementalResistanceChance = invertElemental ? 100 : InvertElementalResistanceChance,
        };
    }

    /// <summary>Growing Accumulator's less damage applies to hits and damage over time; triple damage only to hits.</summary>
    public bool InvertsResistance(Random random) => RandomRolls.Chance(InvertElementalResistanceChance, 100, random);
    public bool InvertsResistance(Random random, int skillChance) =>
        RandomRolls.Chance(ActorScale.Saturate((long)InvertElementalResistanceChance + skillChance), 100, random);
    public bool UsesNinetyResistance(Random random) => RandomRolls.Chance(EnemyHitsNinetyResistanceChance, 100, random);

    public int EnfeebleDamageMorePct { get; init; }
    public int CoveredInSpidersDamageMorePct { get; init; }

    public double DamageFactor => DamageFactorWithEnfeeble(EnfeebleDamageMorePct);

    // PlayerHitDamage.Resolve already applied Enfeeble to these hits.
    internal double ResolvedHitDamageFactor => DamageFactorWithEnfeeble(0);

    double DamageFactorWithEnfeeble(int enfeeblePct) => Math.Max(0, (100.0 + DamageMorePct) / 100.0)
        * Math.Max(0, 1 + enfeeblePct / 100d)
        * Math.Max(0, 1 + DebilitateDamagePct / 100d)
        * Math.Max(0, 1 + SappedDamagePct / 100d)
        * Math.Max(0, 1 + CoveredInSpidersDamageMorePct / 100d)
        * Math.Max(0, (100.0 + NecromancerAuraMorePct) / 100.0);

    internal HitRollModifiers WithoutDamageScaling() => this with
    {
        DamageMorePct = 0,
        EnfeebleDamageMorePct = 0, DebilitateDamagePct = 0, SappedDamagePct = 0, NecromancerAuraMorePct = 0,
        CoveredInSpidersDamageMorePct = 0,
    };

    internal HitRollModifiers Against(SpawnedMonster target, double now)
    {
        long extra = Game.HighImpactDoubleDamage(target, now);
        if (DoubleDamageToChilled && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
            extra += 100;
        if (DoubleDamageVsBleedingChance > 0 && target.Bleeds.IgnitedAt(now))
            extra += DoubleDamageVsBleedingChance;
        return extra > 0 ? WithExtraDoubleDamage(extra) : this;
    }

    internal HitRollModifiers ForCriticalStrike(bool critical, IReadOnlyDictionary<uint, int> caster,
        IReadOnlyDictionary<uint, int>? skill) => critical ? WithExtraDoubleDamage(CriticalDoubleDamageOf(caster, skill)) : this;

    internal static long CriticalDoubleDamageOf(IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int>? skill) =>
        (long)caster.GetValueOrDefault(Stat.CriticalStrikePctChanceToDealDoubleDamage)
            + (skill?.GetValueOrDefault(Stat.CriticalStrikePctChanceToDealDoubleDamage) ?? 0);

    HitRollModifiers WithExtraDoubleDamage(long chance) => this with
    {
        DoubleDamageChance = ActorScale.Saturate(DoubleDamageChance + chance),
    };

    /// <summary>Lucky or unlucky rolls per damage type. Elemental luck while shocked does not stack with global luck
    /// (the larger count wins, or it cancels one unlucky roll); the per-element luck after a recent block or suppress
    /// adds on top of the elemental count, and each count is absolute (0 is neither lucky nor unlucky).</summary>
    internal DamagePacket RollHitPacket(DamagePacket packet, Random random)
    {
        int nonElemental = DamageExtraRolls;
        int elemental = ElementalExtraRolls == 0 ? nonElemental
            : nonElemental < 0 ? nonElemental + ElementalExtraRolls
            : Math.Max(nonElemental, ElementalExtraRolls);
        if (!DamageLuckBecomesUnexciting && FireExtraRolls == 0 && ColdExtraRolls == 0 && LightningExtraRolls == 0)
            return elemental == nonElemental ? packet.Roll(random, nonElemental)
                : packet.RollElemental(random, nonElemental, elemental);
        return packet.RollPerType(random, nonElemental,
            ActorScale.Saturate((long)elemental + LightningExtraRolls),
            ActorScale.Saturate((long)elemental + ColdExtraRolls),
            ActorScale.Saturate((long)elemental + FireExtraRolls),
            nonElemental, DamageLuckBecomesUnexciting);
    }

    internal readonly record struct PreCriticalLightningRoll(double Multiplier, int ZeroReplacement, bool Rescale = false);

    bool NeedsNonCritLightningLuck =>
        NonCritLightningLucky && DamageExtraRolls == 0 && ElementalExtraRolls == 0 && LightningExtraRolls == 0;

    // Ordinary hits keep their existing draw order. A critical-only chance or non-crit lightning luck defers the
    // multiplier roll until the hit has confirmed whether it was a critical strike.
    internal DamagePacket RollBeforeCritical(DamagePacket hit, Random random, long criticalDoubleDamage) =>
        RollBeforeCritical(hit, random, criticalDoubleDamage, out _);

    internal DamagePacket RollBeforeCritical(DamagePacket hit, Random random, long criticalDoubleDamage,
        out PreCriticalLightningRoll lightningLuck) =>
        RollBeforeCritical(hit, random, criticalDoubleDamage, out lightningLuck, out _);

    internal DamagePacket RollBeforeCritical(DamagePacket hit, Random random, long criticalDoubleDamage,
        out PreCriticalLightningRoll lightningLuck, out DamagePacket rolledRange, bool deferPairedRoll = false)
    {
        lightningLuck = default;
        if (deferPairedRoll) return rolledRange = DamagePacket.Empty;
        bool nonCritLucky = NeedsNonCritLightningLuck;
        if (criticalDoubleDamage == 0 && !nonCritLucky) return RollOutgoingHit(hit, random, out rolledRange);
        double factor = DamageFactor * RollAreaMoreFactor(random);
        hit = WithRolledChaosGain(hit, random);
        var scaled = factor == 1 ? hit : hit.Scale(factor);
        rolledRange = scaled;
        var rolled = RollHitPacket(scaled, random);
        if (nonCritLucky)
        {
            var range = scaled[DamageType.Lightning];
            if (!range.IsZero && range.Max > range.Min)
            {
                int extra = range.Roll(random);
                double first = rolled[DamageType.Lightning].Min;
                int chosen = DamageLuckBecomesUnexciting
                    ? RandomRolls.Median((int)first, extra, range.Roll(random))
                    : Math.Max((int)first, extra);
                if (chosen != first)
                    lightningLuck = first > 0 ? new(chosen / first, 0, Rescale: true) : new(1, chosen);
            }
        }
        return rolled;
    }

    // The hit still counts as a critical strike even when its damage is suppressed.
    internal static DamagePacket ApplyStrikeDamage(DamagePacket rolled, bool critical,
        IReadOnlyDictionary<uint, int> stats)
    {
        double factor = StrikeDamageFactor(critical, stats);
        return factor == 1 ? rolled : rolled.Scale(factor);
    }

    internal static double StrikeDamageFactor(bool critical, IReadOnlyDictionary<uint, int> stats)
    {
        if (critical) return stats.GetValueOrDefault(Stat.CriticalStrikesDealNoDamage) == 0 ? 1 : 0;
        if (stats.GetValueOrDefault(Stat.NonCriticalStrikesDealNoDamage) != 0) return 0;
        return Math.Max(0, 100d + stats.GetValueOrDefault(Stat.NonCriticalDamageMultiplierPlusPct)) / 100d;
    }

    internal DamagePacket CompleteCriticalMultiplier(DamagePacket rolled, Random random, bool critical, long criticalDoubleDamage,
        PreCriticalLightningRoll lightningLuck = default)
    {
        if (!critical)
        {
            if (lightningLuck.Rescale) rolled = RescaleLightning(rolled, lightningLuck.Multiplier);
            else if (lightningLuck.ZeroReplacement > 0 && rolled[DamageType.Lightning].IsZero)
                rolled = ReplaceZeroLightning(rolled, lightningLuck.ZeroReplacement);
        }
        if (criticalDoubleDamage == 0 && !NeedsNonCritLightningLuck) return rolled;
        return (critical ? WithExtraDoubleDamage(criticalDoubleDamage) : this).ApplyDamageMultiplier(rolled, random);
    }

    static DamagePacket RescaleLightning(DamagePacket rolled, double multiplier) =>
        rolled.Select((type, range) =>
        {
            if (type != DamageType.Lightning || range.IsZero) return range;
            int scaled = (int)Math.Clamp(Math.Round(range.Min * multiplier), 0, int.MaxValue);
            return new DamageRange(scaled, scaled);
        });

    static DamagePacket ReplaceZeroLightning(DamagePacket rolled, int replacement) =>
        rolled.Select((type, range) =>
            type == DamageType.Lightning ? new DamageRange(replacement, replacement) : range);

    internal DamagePacket ApplyDamageMultiplier(DamagePacket rolled, Random random)
    {
        int multiplier = RollDamageMultiplier(random);
        return multiplier == 1 ? rolled : rolled.Scale(factor: multiplier);
    }

    /// <summary>Apply the less damage and roll the triple-damage chance, then the double-damage one, then roll each damage
    /// type independently. Critical strike multiplication and target mitigation still belong to the caller.</summary>
    public DamagePacket RollOutgoingHit(DamagePacket hit, Random random) => RollOutgoingHit(hit, random, out _);

    DamagePacket RollOutgoingHit(DamagePacket hit, Random random, out DamagePacket range)
    {
        double factor = DamageFactor * RollDamageMultiplier(random) * RollAreaMoreFactor(random);
        hit = WithRolledChaosGain(hit, random);
        range = factor == 1 ? hit : hit.Scale(factor);
        return RollHitPacket(range, random);
    }

    internal (DamagePacket Main, DamagePacket Off) RollPairedHit(DamagePacket main, DamagePacket off, Random random,
        int mainCriticalMultiplier, int offCriticalMultiplier, bool mainCritical, bool offCritical, long criticalDoubleDamage)
    {
        double factor = DamageFactor * RollAreaMoreFactor(random);
        int extraChaos = RollChaosGain(main.Add(off), random);
        int triple = RandomRolls.Chance(TripleDamageChance, 100, random) ? 3 : 1;
        int doubleRoll = triple != 3 && !AlwaysDoubleDamage
            && (DoubleDamageChance > 0 || criticalDoubleDamage > 0) ? random.Next(100) : 100;
        var rules = this;
        DamagePacket Roll(DamagePacket packet, int criticalMultiplier, bool critical)
        {
            if (packet.IsZero) return packet;
            long doubleChance = rules.DoubleDamageChance + (critical ? criticalDoubleDamage : 0);
            int multiple = triple == 3 ? 3 : rules.AlwaysDoubleDamage || doubleRoll < doubleChance ? 2 : 1;
            var roll = !critical && rules.NeedsNonCritLightningLuck ? rules with { LightningExtraRolls = 1 } : rules;
            return roll.RollHitPacket(packet.WithPendingChaosGained(extraChaos).Scale(factor * multiple), random)
                .Scale(criticalMultiplier / 100d);
        }
        return (Roll(main, mainCriticalMultiplier, mainCritical), Roll(off, offCriticalMultiplier, offCritical));
    }

    /// <summary>A hit rolled without the double/triple damage multiplier: Brands and their placed area hits, reservation
    /// skill hits and placed/Arc skills (with their own luck through <see cref="WithSkillLuck"/>) apply it once their
    /// critical strike is known; item triggers do not apply it yet. The per-hit chances that change the packet itself
    /// still apply here, and each type is rolled with its own lucky count.</summary>
    internal DamagePacket RollBeforeDamageMultiplier(DamagePacket hit, Random random) =>
        RollHitPacket(WithPerHitChances(hit, random), random);

    /// <summary>A hit rolled with a fixed extra-roll count for every type (0 for hits that are never lucky).</summary>
    internal DamagePacket RollWithExtraRolls(DamagePacket hit, Random random, int extraRolls) =>
        WithPerHitChances(hit, random).Roll(random, extraRolls);

    /// <summary>The per-hit chances that change the packet itself, Bomb Specialist's 50% more area damage and Harness the
    /// Void's rolled chaos, for a path that rolls the packet with its own extra rolls (placed area skills, spell totems).</summary>
    internal DamagePacket WithPerHitChances(DamagePacket hit, Random random)
    {
        double areaMore = RollAreaMoreFactor(random);
        hit = WithRolledChaosGain(hit, random);
        return areaMore == 1 ? hit : hit.Scale(areaMore);
    }

    double RollAreaMoreFactor(Random random) =>
        AreaHit && MoreAreaDamageChance > 0 && RandomRolls.Chance(MoreAreaDamageChance, 100, random) ? 1.5 : 1.0;

    // Harness the Void: each chance rolls on its own and the hit gains the sum of the rolled percentages, before the
    // damage roll. PlayerHitDamage.Resolve put the modified chaos of a 100% gain on the packet (zero when prohibited).
    DamagePacket WithRolledChaosGain(DamagePacket hit, Random random) =>
        ExtraChaos25Chance <= 0 && ExtraChaos50Chance <= 0 && ExtraChaos100Chance <= 0
            ? hit
            : hit.WithPendingChaosGained(RollChaosGain(hit, random));

    int RollChaosGain(DamagePacket hit, Random random)
    {
        if (ExtraChaos25Chance <= 0 && ExtraChaos50Chance <= 0 && ExtraChaos100Chance <= 0 || hit.PendingChaosGain.IsZero)
            return 0;
        int extraPct = 0;
        if (ExtraChaos25Chance > 0 && RandomRolls.Chance(ExtraChaos25Chance, 100, random)) extraPct += 25;
        if (ExtraChaos50Chance > 0 && RandomRolls.Chance(ExtraChaos50Chance, 100, random)) extraPct += 50;
        if (ExtraChaos100Chance > 0 && RandomRolls.Chance(ExtraChaos100Chance, 100, random)) extraPct += 100;
        return extraPct;
    }

    // Triple damage overrides double, so double only rolls when triple misses.
    int RollDamageMultiplier(Random random) => RandomRolls.Chance(TripleDamageChance, 100, random) ? 3
            : AlwaysDoubleDamage || RandomRolls.Chance(DoubleDamageChance, 100, random) ? 2 : 1;

    /// <summary>Overly Confident changes enemy HIT damage rolls, never damage-over-time ticks.</summary>
    public DamagePacket RollIncomingHit(DamagePacket hit, Random random) => hit.Roll(random, EnemyDamageExtraRolls,
        ActorScale.Saturate((long)EnemyDamageExtraRolls + EnemyPhysicalExtraRolls));

    /// <summary>The inversion is a single outcome for this hit. Cap the actual resistance first, then invert it;
    /// recapping the inverted value would incorrectly help targets with negative resistance.</summary>
    public DamagePacket MitigateOutgoingHit(DamagePacket hit, Func<DamageType, DamageModel.ResistanceValue> resistance, Random random)
    {
        bool invert = RandomRolls.Chance(InvertElementalResistanceChance, 100, random);
        return hit.Select((type, range) =>
        {
            if (type == DamageType.Physical) return range;
            var r = resistance(type);
            int effective = DamageModel.Capped(r.Value, r.Maximum);
            if (invert && DamageTypes.IsElemental(type)) effective = -effective;
            effective -= r.Penetration;
            return new(DamageModel.MitigateBy(range.Min, effective), DamageModel.MitigateBy(range.Max, effective));
        });
    }

    /// <summary>Risky Exploit overrides elemental resistance to exactly 90% for this enemy hit, even if the ordinary
    /// maximum is 75%. Chaos/physical damage and damage over time retain their usual rules.</summary>
    public DamagePacket MitigateIncomingHit(DamagePacket hit, Func<DamageType, DamageModel.ResistanceValue> resistance, Random random) =>
        MitigateIncomingHit(hit, resistance, random, out _);

    /// <summary><paramref name="ninety"/> is the hit's one roll, for a caller that reports each part's resistance.</summary>
    public DamagePacket MitigateIncomingHit(DamagePacket hit, Func<DamageType, DamageModel.ResistanceValue> resistance, Random random,
        out bool ninety)
    {
        bool chosen = RandomRolls.Chance(EnemyHitsNinetyResistanceChance, 100, random);
        bool ignoreLightning = IgnoreLightningResistance;
        bool zeroChaos = ZeroChaosResistance;
        ninety = chosen;
        return hit.Select((type, range) =>
        {
            if (type == DamageType.Physical) return range; // physical armour/reduction is a separate caller stage
            if (type == DamageType.Lightning && ignoreLightning) return range;
            var r = resistance(type);
            if (chosen && DamageTypes.IsElemental(type)) r = new DamageModel.ResistanceValue(90, 90, r.Penetration);
            if (type == DamageType.Chaos && zeroChaos) r = new DamageModel.ResistanceValue(0, r.Maximum, r.Penetration);
            int effective = DamageModel.Capped(r.Value, r.Maximum) - r.Penetration;
            return new(DamageModel.MitigateBy(range.Min, effective), DamageModel.MitigateBy(range.Max, effective));
        });
    }
}
