using GameServer.Core.World;


/// <summary>Per-event roll policies read from actual passive stats. These do not change the character's ordinary
/// resistance caps or turn a random chance into an average bonus. The caller rolls them once for each hit.</summary>
public readonly record struct HitRollModifiers(int DamageExtraRolls = 0, int EnemyDamageExtraRolls = 0,
    int TripleDamageChance = 0, int DamageMorePct = 0, int InvertElementalResistanceChance = 0, int EnemyHitsNinetyResistanceChance = 0,
    int DoubleDamageChance = 0, int SpellDoubleDamageChance = 0, bool ElementalTripleDamage = false)
{
    public int EnemyPhysicalExtraRolls { get; init; }
    public int NecromancerAuraMorePct { get; init; }
    public bool NonCritLightningLucky { get; init; }
    public int ColdExtraRolls { get; init; }
    public int FireExtraRolls { get; init; }
    public bool ShockedElementalLucky { get; init; }
    public bool InvertChaosResistance { get; init; }
    public int Area150MoreChance { get; init; }
    public bool AreaHit { get; init; }
    public int HarnessTheVoid25 { get; init; }
    public int HarnessTheVoid50 { get; init; }
    public int HarnessTheVoid100 { get; init; }
    public int LightningAsColdPer2Shock { get; init; }
    public int TargetShockExtraColdPct { get; init; }
    bool AlwaysDoubleDamage { get; init; }
    public bool DoubleDamageToChilled { get; init; }
    public bool ZeroFireResistance { get; init; }
    public bool ZeroColdResistance { get; init; }
    public bool ZeroLightningResistance { get; init; }
    public bool ZeroChaosResistance { get; init; }
    public bool IgnoreLightningResistance { get; init; }
    public int DoubleDamageVsBleedingChance { get; init; }
    int DoubleStrikeDoubleDamageVsBleedingChance { get; init; }
    public bool NonCritsDealNoDamage { get; init; }
    public int MoreAreaDamageChance { get; init; }
    public int ExtraChaos25Chance { get; init; }
    public int ExtraChaos50Chance { get; init; }
    public int ExtraChaos100Chance { get; init; }
    public int ElementalExtraRolls { get; init; }
    public int Elemental300PhysChance { get; init; }

    public static HitRollModifiers From(Func<uint, int> get) => From(null, get);

    // The player's ordinary snapshot is a dictionary. Read it directly for per-hit rolls, keeping the same stat
    // list for skill and minion callers that supply a lookup function.
    internal static HitRollModifiers From(Dictionary<uint, int> stats) => From(stats, null);

    static HitRollModifiers From(Dictionary<uint, int>? stats, Func<uint, int>? get)
    {
        int Read(uint key) => stats is null ? get!(key) : stats.TryGetValue(key, out int value) ? value : 0;
        return new(
            Read(Stat.BaseExtraDamageRolls), Read(Stat.BaseEnemyExtraDamageRolls),
            Read(Stat.BaseChanceToDealTripleDamagePct), Read(Stat.MarauderHiddenAscendancyDamagePlusPctFinal),
            Read(Stat.TreatEnemyResistancesAsNegatedOnElementalDamageHitPctChance),
            Read(Stat.EnemyHitsPctChanceToTreatElementalResistancesAs90Pct),
            Read(Stat.ChanceToDealDoubleDamagePct), Read(Stat.SpellChanceToDealDoubleDamagePct),
            Read(Stat.ElementalSkillsDealTripleDamage) != 0)
        {
            EnemyPhysicalExtraRolls = Read(Stat.EnemiesExtraDamageRollsWithPhysicalDamage),
            NonCritLightningLucky = Read(Stat.ExtraDamageRollsWithLightningDamageOnNonCriticalHits) != 0,
            ColdExtraRolls = Read(Stat.ExtraDamageRollsWithColdDamageIfHaveSuppressedSpellDamageRecently),
            FireExtraRolls = Read(Stat.ExtraDamageRollsWithFireDamageIfHaveBlockedAttackRecently),
            ShockedElementalLucky = Read(Stat.ElementalDamageAdditionalRollsLuckyShocked) != 0 && Read(Stat.IsShocked) != 0,
            LightningAsColdPer2Shock = Read(Stat.LightningDamagePctToAddAsColdPer2PctShockEffectOnEnemy),
            DebilitateDamagePct = Read(Stat.DebilitateDamagePlusPctFinal),
            SappedDamagePct = Read(Stat.SappedDamagePlusPctFinal),
            ZeroFireResistance = Read(Stat.ZeroFireResistance) != 0,
            ZeroColdResistance = Read(Stat.ZeroColdResistance) != 0,
            ZeroLightningResistance = Read(Stat.ZeroLightningResistance) != 0,
            ZeroChaosResistance = Read(Stat.ZeroChaosResistance) != 0,
            IgnoreLightningResistance = Read(Stat.LightningResistanceDoesNotApplyToLightingDamage) != 0,
            DoubleDamageVsBleedingChance = Read(Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies),
            EnfeebleDamageMorePct = Read(Stat.EnfeebleDamagePlusPctFinal),
            DoubleStrikeDoubleDamageVsBleedingChance = Read(Stat.DoubleStrikeChanceToDealDoubleDamagePctVsBleedingEnemies),
            NonCritsDealNoDamage = Read(Stat.NonCriticalStrikesDealNoDamage) != 0,
            MoreAreaDamageChance = Read(Stat.PctChanceToDeal150PctAreaDamagePlusPctFinal),
            ExtraChaos25Chance = Read(Stat.PctChanceToGain25PctNonChaosDamageToAddAsChaosDamage),
            ExtraChaos50Chance = Read(Stat.PctChanceToGain50PctNonChaosDamageToAddAsChaosDamage),
            ExtraChaos100Chance = Read(Stat.PctChanceToGain100PctNonChaosDamageToAddAsChaosDamage),
            ElementalExtraRolls = Read(Stat.ElementalDamageAdditionalRollsLuckyShocked) != 0 && Read(Stat.IsShocked) != 0 ? 1 : 0,
            Elemental300PhysChance = Read(Stat.Deal300PctOfPhysicalDamageAsRandomAilmentPctChance),
        };
    }

    public int DebilitateDamagePct { get; init; }
    public int SappedDamagePct { get; init; }

    /// <summary>One skill's hit: the skill's own chance to deal double damage (Heavy Strike's gem) adds to the player's,
    /// a spell adds spell_chance_to_deal_double_damage_%, and the final repeat of a spell adds Awakened Spell Echo's
    /// spell_echo_plus_chance_double_damage_%_final. A skill's guarantee, including the socketed trigger support,
    /// is independent of chance modifiers. Attribute-scaled skill stats use complete groups of ten.</summary>
    public HitRollModifiers ForSkill(Func<uint, int> skill, bool spell, bool finalRepeat = false, int intelligence = 0,
        bool elementalSkill = false, string? effectId = null, bool area = false) => this with
    {
        DamageExtraRolls = ActorScale.Saturate((long)DamageExtraRolls + skill(Stat.BaseExtraDamageRolls)),
        AreaHit = AreaHit || area || skill(Stat.IsAreaDamage) != 0,
        DoubleDamageChance = ActorScale.Saturate((long)DoubleDamageChance + skill(Stat.ChanceToDealDoubleDamagePct)
            + (long)(Math.Max(0, intelligence) / 10) * skill(Stat.ChanceToDealDoubleDamagePctPer10Intelligence)
            + (spell ? SpellDoubleDamageChance : 0)
            + (spell && finalRepeat ? skill(Stat.SpellEchoPlusChanceDoubleDamagePctFinal) : 0)),
        AlwaysDoubleDamage = AlwaysDoubleDamage || skill(Stat.AlwaysDealDoubleDamage) != 0,
        DoubleDamageVsBleedingChance = ActorScale.Saturate((long)DoubleDamageVsBleedingChance
            + skill(Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies)
            + (TargetStateModifiers.IsDoubleStrikeEffect(effectId)
                ? (long)DoubleStrikeDoubleDamageVsBleedingChance
                    + skill(Stat.DoubleStrikeChanceToDealDoubleDamagePctVsBleedingEnemies)
                : 0)),
        TripleDamageChance = ElementalTripleDamage && elementalSkill ? 100 : TripleDamageChance,
    };

    internal HitRollModifiers WithSkillLuck(int extraRolls) => extraRolls <= 0 ? this : this with
    {
        DamageExtraRolls = DamageExtraRolls < 0 ? 0 : Math.Max(DamageExtraRolls, extraRolls),
    };

    /// <summary>Weapon-local double-damage modifiers ("Attacks with this Weapon deal Double Damage" / "...to Chilled Enemies"):
    /// <paramref name="weaponLocal"/> holds the local stats of the hand that made the hit (null for a spell or a shield's
    /// swing), so the other hand's weapon never doubles it.</summary>
    public HitRollModifiers ForWeapon(IReadOnlyDictionary<uint, int>? weaponLocal)
    {
        if (weaponLocal is null) return this;
        bool always = weaponLocal.GetValueOrDefault(Stat.LocalDoubleDamageWithAttacks) > 0;
        bool chilled = weaponLocal.GetValueOrDefault(Stat.LocalDoubleDamageToChilledEnemies) > 0;
        bool invertElemental = weaponLocal.GetValueOrDefault(Stat.LocalTreatEnemyResistancesAsNegatedOnElementalDamageHit) > 0;
        bool invertChaos = weaponLocal.GetValueOrDefault(Stat.LocalTreatTreatEnemyChaosResistancesAsNegatedOnHit) > 0;
        if (!always && !chilled && !invertElemental && !invertChaos) return this;
        return this with
        {
            DoubleDamageChance = always ? 100 : DoubleDamageChance,
            DoubleDamageToChilled = DoubleDamageToChilled || chilled,
            InvertElementalResistanceChance = invertElemental ? 100 : InvertElementalResistanceChance,
            InvertChaosResistance = InvertChaosResistance || invertChaos,
        };
    }

    /// <summary>Growing Accumulator's less damage applies to hits and damage over time; triple damage only to hits.</summary>
    public bool InvertsResistance(Random random) => RandomRolls.Chance(InvertElementalResistanceChance, 100, random);
    public bool InvertsResistance(Random random, int skillChance) =>
        RandomRolls.Chance(ActorScale.Saturate((long)InvertElementalResistanceChance + skillChance), 100, random);
    public bool UsesNinetyResistance(Random random) => RandomRolls.Chance(EnemyHitsNinetyResistanceChance, 100, random);

    public int EnfeebleDamageMorePct { get; init; }

    public double DamageFactor => Math.Max(0, (100.0 + DamageMorePct) / 100.0)
        * Math.Max(0, 1 + EnfeebleDamageMorePct / 100d)
        * Math.Max(0, 1 + DebilitateDamagePct / 100d)
        * Math.Max(0, 1 + SappedDamagePct / 100d)
        * Math.Max(0, (100.0 + NecromancerAuraMorePct) / 100.0);

    internal HitRollModifiers WithoutDamageScaling() => this with
    {
        DamageMorePct = 0,
        EnfeebleDamageMorePct = 0, DebilitateDamagePct = 0, SappedDamagePct = 0, NecromancerAuraMorePct = 0,
    };

    internal HitRollModifiers Against(SpawnedMonster target, double now)
    {
        long extra = Game.HighImpactDoubleDamage(target, now);
        if (DoubleDamageToChilled && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
            extra += 100;
        if (DoubleDamageVsBleedingChance > 0 && target.Bleeds.IgnitedAt(now))
            extra += DoubleDamageVsBleedingChance;
        int extraCold = 0;
        if (LightningAsColdPer2Shock > 0 && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) is double shock and >= 2)
            extraCold = ActorScale.Saturate((long)LightningAsColdPer2Shock * ((int)shock / 2));
        var result = extra > 0 ? WithExtraDoubleDamage(extra) : this;
        return extraCold > 0 ? result with { TargetShockExtraColdPct = extraCold } : result;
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

    // Ordinary hits keep their existing draw order. A critical-only chance defers the one multiplier roll
    // until the hit has confirmed its critical strike.
    internal DamagePacket RollBeforeCritical(DamagePacket hit, Random random, long criticalDoubleDamage)
    {
        if (criticalDoubleDamage == 0) return RollOutgoingHit(hit, random);
        double factor = DamageFactor * RollAreaMoreFactor(random);
        hit = WithRolledChaosGain(WithHitExtras(hit), random);
        return RollHitPacket(factor == 1 ? hit : hit.Scale(factor), random);
    }

    DamagePacket WithHitExtras(DamagePacket hit)
    {
        if (TargetShockExtraColdPct > 0)
        {
            var lightning = hit[DamageType.Lightning];
            if (!lightning.IsZero) hit = hit.Add(DamageType.Cold, lightning.Scale(TargetShockExtraColdPct / 100.0));
        }
        return hit;
    }

    /// <summary>Type-specific lucky damage rolls: Supercharge (non-crit lightning), Cold/Fire lucky after recent
    /// suppress/block, and The Fulcrum (elemental lucky while Shocked).</summary>
    public DamagePacket ApplyNonCritLightningLucky(DamagePacket raw, DamagePacket rolled, Random random, bool critical)
    {
        bool lightning = (!critical && NonCritLightningLucky) || ShockedElementalLucky;
        int coldExtra = ColdExtraRolls + (ShockedElementalLucky ? 1 : 0);
        int fireExtra = FireExtraRolls + (ShockedElementalLucky ? 1 : 0);
        if (!lightning && coldExtra == 0 && fireExtra == 0) return rolled;
        double scale = DamageFactor;
        int baseExtra = DamageExtraRolls;
        DamageRange Reroll(DamageType type, DamageRange current, int extra)
        {
            if (extra == 0) return current;
            var baseRange = raw[type];
            if (baseRange.Max <= baseRange.Min) return current;
            var scaledRange = scale == 1 ? baseRange : baseRange.Scale(scale);
            int best = (int)current.Min;
            int count = Math.Abs(extra);
            bool lucky = extra > 0;
            for (int i = 0; i < count; i++)
            {
                int candidate = scaledRange.Roll(random, baseExtra);
                if (lucky ? candidate > best : candidate < best) best = candidate;
            }
            return new DamageRange(best, best);
        }
        return rolled.Select((type, range) => type switch
        {
            DamageType.Lightning when lightning => Reroll(type, range, 1),
            DamageType.Cold when coldExtra != 0 => Reroll(type, range, coldExtra),
            DamageType.Fire when fireExtra != 0 => Reroll(type, range, fireExtra),
            _ => range,
        });
    }

    internal DamagePacket CompleteCriticalMultiplier(DamagePacket rolled, Random random, bool critical, long criticalDoubleDamage)
    {
        if (!critical && NonCritsDealNoDamage) return DamagePacket.Empty;
        return criticalDoubleDamage == 0 ? rolled
            : (critical ? WithExtraDoubleDamage(criticalDoubleDamage) : this).ApplyDamageMultiplier(rolled, random);
    }

    internal DamagePacket ApplyDamageMultiplier(DamagePacket rolled, Random random)
    {
        int multiplier = RollDamageMultiplier(random);
        return multiplier == 1 ? rolled : rolled.Scale(factor: multiplier);
    }

    /// <summary>Apply the less damage and roll the triple-damage chance, then the double-damage one, then roll each damage
    /// type independently. Critical strike multiplication and target mitigation still belong to the caller.</summary>
    public DamagePacket RollOutgoingHit(DamagePacket hit, Random random)
    {
        double factor = DamageFactor * RollDamageMultiplier(random) * RollAreaMoreFactor(random);
        hit = WithRolledChaosGain(WithHitExtras(hit), random);
        return RollHitPacket(factor == 1 ? hit : hit.Scale(factor), random);
    }

    /// <summary>A hit whose double/triple damage multiplier is applied once its critical strike is known (Brands and their
    /// placed area hits, reservation skill hits): the per-hit chances that change the packet itself still apply here,
    /// before each type is rolled.</summary>
    internal DamagePacket RollBeforeDamageMultiplier(DamagePacket hit, Random random) =>
        RollHitPacket(WithPerHitChances(hit, random), random);

    internal DamagePacket RollWithExtraRolls(DamagePacket hit, Random random, int extraRolls) =>
        WithPerHitChances(hit, random).Roll(random, extraRolls);

    /// <summary>The per-hit chances that change the packet itself, Bomb Specialist's 50% more area damage and Harness the
    /// Void's rolled chaos, for a path that rolls the packet with its own extra rolls (placed area skills, spell totems).</summary>
    internal DamagePacket WithPerHitChances(DamagePacket hit, Random random)
    {
        double areaMore = RollAreaMoreFactor(random);
        hit = WithRolledChaosGain(WithHitExtras(hit), random);
        return areaMore == 1 ? hit : hit.Scale(areaMore);
    }

    double RollAreaMoreFactor(Random random) =>
        AreaHit && MoreAreaDamageChance > 0 && RandomRolls.Chance(MoreAreaDamageChance, 100, random) ? 1.5 : 1.0;

    // Harness the Void: each chance rolls on its own and the hit gains the sum of the rolled percentages, before the
    // damage roll. PlayerHitDamage.Resolve put the modified chaos of a 100% gain on the packet (zero when prohibited).
    DamagePacket WithRolledChaosGain(DamagePacket hit, Random random)
    {
        // Elemental6 Mastery: "Hits have 3% chance to deal 300% of Physical Damage as Extra Damage of a random Element".
        if (Elemental300PhysChance > 0 && !hit[DamageType.Physical].IsZero
            && RandomRolls.Chance(Elemental300PhysChance, 100, random))
        {
            var elem = random.Next(3) switch { 0 => DamageType.Fire, 1 => DamageType.Cold, _ => DamageType.Lightning };
            hit = hit.Add(elem, hit[DamageType.Physical].Scale(3.0));
        }
        if (ExtraChaos25Chance <= 0 && ExtraChaos50Chance <= 0 && ExtraChaos100Chance <= 0 || hit.PendingChaosGain.IsZero)
            return hit;
        int extraPct = 0;
        if (ExtraChaos25Chance > 0 && RandomRolls.Chance(ExtraChaos25Chance, 100, random)) extraPct += 25;
        if (ExtraChaos50Chance > 0 && RandomRolls.Chance(ExtraChaos50Chance, 100, random)) extraPct += 50;
        if (ExtraChaos100Chance > 0 && RandomRolls.Chance(ExtraChaos100Chance, 100, random)) extraPct += 100;
        return hit.WithPendingChaosGained(extraPct);
    }

    internal DamagePacket RollHitPacket(DamagePacket packet, Random random)
    {
        if (ElementalExtraRolls == 0) return packet.Roll(random, DamageExtraRolls);
        int nonElemRolls = DamageExtraRolls;
        int elemRolls = nonElemRolls < 0
            ? nonElemRolls + ElementalExtraRolls
            : Math.Max(nonElemRolls, ElementalExtraRolls);
        return packet.RollElemental(random, nonElemRolls, elemRolls);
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
        bool zeroFire = ZeroFireResistance, zeroCold = ZeroColdResistance, zeroLightning = ZeroLightningResistance, zeroChaos = ZeroChaosResistance;
        ninety = chosen;
        return hit.Select((type, range) =>
        {
            if (type == DamageType.Physical) return range; // physical armour/reduction is a separate caller stage
            if (type == DamageType.Lightning && ignoreLightning) return range;
            var r = chosen && DamageTypes.IsElemental(type) ? new DamageModel.ResistanceValue(90, 90) : resistance(type);
            if ((type == DamageType.Fire && zeroFire)
                || (type == DamageType.Cold && zeroCold)
                || (type == DamageType.Lightning && zeroLightning)
                || (type == DamageType.Chaos && zeroChaos))
                r = new DamageModel.ResistanceValue(0, r.Maximum);
            return new(DamageModel.Mitigate(range.Min, r.Value, r.Maximum), DamageModel.Mitigate(range.Max, r.Value, r.Maximum));
        });
    }
}
