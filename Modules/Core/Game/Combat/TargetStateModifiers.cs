using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>Context flags for evaluating target-state modifiers on a single hit or ailment source.</summary>
public readonly record struct TargetStateContext(
    bool Spell = false,
    bool Secondary = false,
    bool Melee = false,
    bool Projectile = false,
    bool Bow = false,
    bool HasWeapon = false,
    bool PiercingTarget = false,
    bool ChainedFromTarget = false,
    string? EffectId = null)
{
    public bool Attack => !Spell && !Secondary;
    public bool UsesShield { get; init; }
}

/// <summary>Zero-allocation snapshot of a target monster's live states at hit contact.</summary>
public readonly record struct TargetStateSnapshot(
    bool Ignited,
    bool Burning,
    bool Chilled,
    bool Frozen,
    bool Shocked,
    bool Bleeding,
    int PoisonStacks,
    bool Scorched,
    bool Brittle,
    bool Sapped,
    bool Blinded,
    bool Cursed,
    bool Marked,
    bool Hindered,
    bool Maimed,
    bool Intimidated,
    bool Unnerved,
    bool Taunted,
    bool Impaled,
    bool CoveredInAsh,
    bool Withered,
    bool Stunned,
    bool Excommunicated,
    bool HasLightningExposure,
    bool HasEnergyShield,
    bool LowLife,
    bool FullLife,
    bool Rare,
    bool Unique,
    bool NoEvasion,
    bool OnConsecratedGround,
    bool Nearby,
    int PresenceSeconds,
    int CurseCount = 0)
{
    internal bool Abyssal { get; init; }
    public bool AttackerHasLowerLifePercentage { get; init; }
    internal LeagueRuntime? League { get; init; }
    public int ImpaleStacks { get; init; }
    internal int MaimCriticalChanceMorePct { get; init; }
    public double ShockMagnitude { get; init; }
    public bool Poisoned => PoisonStacks > 0;
    public bool RareOrUnique => Rare || Unique;

    public int ElementalAilmentCount =>
        (Ignited ? 1 : 0) + (Chilled ? 1 : 0) + (Frozen ? 1 : 0) + (Shocked ? 1 : 0)
        + (Scorched ? 1 : 0) + (Brittle ? 1 : 0) + (Sapped ? 1 : 0);

    // Compiled mods call this signature: new inputs go into the internal overload below.
    public static TargetStateSnapshot From(SpawnedMonster target, double now, uint playerId = 0,
        bool blinded = false, bool burning = false, bool nearby = false, bool onConsecratedGround = false,
        bool marked = false, int presenceSeconds = 0) =>
        From(target, now, attacker: null, playerId, blinded, burning, nearby, onConsecratedGround, marked, presenceSeconds);

    /// <param name="attacker">The player whose own recent hits lower the target's evasion; null for minions and allies.</param>
    internal static TargetStateSnapshot From(SpawnedMonster target, double now, Player? attacker, uint playerId = 0,
        bool blinded = false, bool burning = false, bool nearby = false, bool onConsecratedGround = false,
        bool marked = false, int presenceSeconds = 0)
    {
        bool ignited = target.Ignites.IgnitedAt(now);
        bool chilled = target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0;
        bool frozen = target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0;
        double shockMagnitude = target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now);
        bool bleeding = target.Bleeds.IgnitedAt(now);
        int poisonStacks = target.Poisons.Stacks(now);
        bool scorched = target.RuleAilments.Magnitude((int)Game.AlternateKind.Scorch, now) > 0;
        bool brittle = target.RuleAilments.Magnitude((int)Game.AlternateKind.Brittle, now) > 0;
        bool sapped = target.RuleAilments.Magnitude((int)Game.AlternateKind.Sap, now) > 0;
        int curseCount = CountActiveCurses(target, now);
        bool cursed = curseCount > 0;
        bool isMarked = marked || (target.HasCurses
            && (playerId != 0 ? target.Curses.HasMark(playerId, now) : target.Curses.HasMark(now)));
        bool hindered = target.HinderedUntil > now || target.TotemHinderedUntil > now || target.AbyssalHinderedUntil > now
            || target.Effects[Stat.IsHindered] != 0
            || (target.WitherHinders is { Count: > 0 } wh && HasActiveWitherHinder(wh, now))
            || Game.CurseHinder(target, now).Pct > 0;
        bool intimidated = target.IntimidatedUntil > now || HasPlayerAura(target, Game.IntimidatedBuffRow);
        bool taunted = Game.IsTauntedForHit(target, now);
        bool coveredInAsh = target.CoveredInAshUntil > now || Game.HasNearbyAsh(target);
        bool withered = HasActiveWither(target, now);
        bool lightningExposure = Game.MonsterExposure(target, DamageType.Lightning, now) < 0;
        bool hasEs = Game.MonsterEnergyShieldOf(target).Current > 0;
        bool lowLife = Game.MonsterOnLowLife(target);
        bool fullLife = Game.MonsterOnFullLife(target);
        bool noEvasion = Game.HasNoEvasion(target, now, attacker);
        int presence = presenceSeconds > 0 ? presenceSeconds : target.PresenceSecondsAt(playerId, now);

        return new(
            Ignited: ignited,
            Burning: burning || ignited,
            Chilled: chilled,
            Frozen: frozen,
            Shocked: shockMagnitude > 0,
            Bleeding: bleeding,
            PoisonStacks: poisonStacks,
            Scorched: scorched,
            Brittle: brittle,
            Sapped: sapped,
            Blinded: blinded,
            Cursed: cursed,
            Marked: isMarked,
            Hindered: hindered,
            Maimed: target.MaimedUntil > now,
            Intimidated: intimidated,
            Unnerved: target.UnnervedUntil > now
                || (target.HasCurses && target.Curses.UnnerveUntil(now) > now)
                || HasPlayerAura(target, Game.UnnervedBuffRow),
            Taunted: taunted,
            Impaled: target.Impale.Stacks > 0,
            CoveredInAsh: coveredInAsh,
            Withered: withered,
            Stunned: target.FlinchUntil > now,
            Excommunicated: target.ExcommunicatedUntil > now,
            HasLightningExposure: lightningExposure,
            HasEnergyShield: hasEs,
            LowLife: lowLife,
            FullLife: fullLife,
            Rare: target.Rarity == MonsterRarity.Rare,
            Unique: target.Rarity == MonsterRarity.Unique,
            NoEvasion: noEvasion,
            OnConsecratedGround: onConsecratedGround,
            Nearby: nearby,
            PresenceSeconds: presence,
            CurseCount: curseCount)
        {
            Abyssal = Game.IsAbyssalMonster(target),
            ImpaleStacks = target.Impale.LiveStacks(now),
            MaimCriticalChanceMorePct = Game.MaimCriticalChanceMore(target, now),
            ShockMagnitude = shockMagnitude,
        };
    }

    internal static int CountActiveCurses(SpawnedMonster target, double now) =>
        target.HasCurses ? target.Curses.CountActive(now) : 0;

    static bool HasActiveWitherHinder(List<(double Until, int Pct)> hinders, double now)
    {
        foreach (var (until, _) in hinders)
            if (until > now) return true;
        return false;
    }

    internal static bool HasPlayerAura(SpawnedMonster target, ushort definition)
    {
        if (target.PlayerAuras.Count == 0) return false;
        foreach (var entry in target.PlayerAuras)
            if (entry.Key.Definition == definition) return true;
        return false;
    }

    static bool HasActiveWither(SpawnedMonster target, double now)
    {
        foreach (var (until, _, _) in target.Withered)
            if (until > now) return true;
        return false;
    }
}

/// <summary>Evaluated target-state offensive modifiers for a single target contact (value type, zero allocation).</summary>
public readonly record struct TargetStateEffects(
    long HitIncreased,
    long AilmentIncreased,
    int PhysicalIncreased,
    int ElementalIncreased,
    int ChaosMorePct,
    int GeneralMorePct,
    int ColdAsExtraFirePct,
    int LightningAsExtraColdPct,
    DamageRange AddedBasePhysical,
    DamageRange AddedBaseFire,
    DamageRange AddedBaseCold,
    DamageRange AddedBaseLightning,
    DamageRange AddedBaseChaos,
    DamageRange AddedHitFire,
    DamageRange AddedHitLightning,
    long CritChanceIncreased,
    long BaseCritPermyriad,
    double CritChanceMoreFactor,
    int CritMultiplierPlus,
    int FirePenetration,
    bool CannotBeEvaded,
    int AccuracyMorePct,
    int DoubleDamageChance,
    int OverwhelmPhysicalPct,
    bool CannotBeBlockedOrSuppressed,
    int EnergyShieldLeechFromSpellPermyriad = 0,
    int BleedIncreased = 0,
    int BleedMorePct = 0,
    int BleedDotMultiplierPlus = 0,
    int IgniteIncreased = 0)
{
    public bool HasAddedBase => !AddedBasePhysical.IsZero || !AddedBaseFire.IsZero
        || !AddedBaseCold.IsZero || !AddedBaseLightning.IsZero || !AddedBaseChaos.IsZero;

    public bool HasAddedHitOnly => !AddedHitFire.IsZero || !AddedHitLightning.IsZero;

    public int PhysicalToFirePct { get; init; }
    public bool HasConversionGain => ColdAsExtraFirePct > 0 || LightningAsExtraColdPct > 0 || PhysicalToFirePct > 0;

    public double GeneralMoreFactor => GeneralMorePct == 0 ? 1.0 : Math.Max(0, 1 + GeneralMorePct / 100.0);

    public bool HasDamageModifiers => HitIncreased != 0 || AilmentIncreased != 0
        || PhysicalIncreased != 0 || ElementalIncreased != 0
        || ChaosMorePct != 0 || GeneralMorePct != 0
        || BleedIncreased != 0 || BleedMorePct != 0 || BleedDotMultiplierPlus != 0 || IgniteIncreased != 0
        || HasConversionGain || HasAddedBase || HasAddedHitOnly;

    public DamagePacket AddBaseTo(DamagePacket raw, double effectiveness) => AddBaseTo(raw, effectiveness, retype: null);

    public DamagePacket AddBaseTo(DamagePacket raw, double effectiveness, DamageType? retype)
    {
        if (!HasAddedBase) return raw;
        if (!AddedBasePhysical.IsZero) raw = raw.Add(retype ?? DamageType.Physical, AddedBasePhysical.Scale(effectiveness));
        if (!AddedBaseFire.IsZero) raw = raw.Add(retype ?? DamageType.Fire, AddedBaseFire.Scale(effectiveness));
        if (!AddedBaseCold.IsZero) raw = raw.Add(retype ?? DamageType.Cold, AddedBaseCold.Scale(effectiveness));
        if (!AddedBaseLightning.IsZero) raw = raw.Add(retype ?? DamageType.Lightning, AddedBaseLightning.Scale(effectiveness));
        if (!AddedBaseChaos.IsZero) raw = raw.Add(retype ?? DamageType.Chaos, AddedBaseChaos.Scale(effectiveness));
        return raw;
    }

    public DamagePacket AddHitOnlyTo(DamagePacket raw, double effectiveness) => AddHitOnlyTo(raw, effectiveness, retype: null);

    public DamagePacket AddHitOnlyTo(DamagePacket raw, double effectiveness, DamageType? retype)
    {
        if (!HasAddedHitOnly) return raw;
        if (!AddedHitFire.IsZero) raw = raw.Add(retype ?? DamageType.Fire, AddedHitFire.Scale(effectiveness));
        if (!AddedHitLightning.IsZero) raw = raw.Add(retype ?? DamageType.Lightning, AddedHitLightning.Scale(effectiveness));
        return raw;
    }

    public DamageConversion ApplyConversionGain(DamageConversion conversion)
    {
        if (!HasConversionGain) return conversion;
        var clone = conversion.Clone();
        if (PhysicalToFirePct > 0) clone.AddGlobal(DamageType.Physical, DamageType.Fire, PhysicalToFirePct);
        if (ColdAsExtraFirePct > 0) clone.AddGain(DamageType.Cold, DamageType.Fire, ColdAsExtraFirePct);
        if (LightningAsExtraColdPct > 0) clone.AddGain(DamageType.Lightning, DamageType.Cold, LightningAsExtraColdPct);
        return clone;
    }

    public HitIncreases CombineIncreases(HitIncreases existing) => existing with
    {
        Physical = ActorScale.Saturate((long)existing.Physical + PhysicalIncreased),
        Elemental = ActorScale.Saturate((long)existing.Elemental + ElementalIncreased),
        ChaosMorePct = ActorScale.Saturate((long)existing.ChaosMorePct + ChaosMorePct),
    };

    public HitIncreases AilmentIncreases => new(Physical: 0, Elemental: ElementalIncreased)
    {
        ChaosMorePct = ChaosMorePct,
    };
}

/// <summary>
/// Data-driven, zero-allocation target-state evaluation engine for Batch 6 (<c>_vs_*</c> / <c>_against_*</c>
/// stats and The Taming).
/// </summary>
public static class TargetStateModifiers
{
    /// <summary>Eye to Eye ("Projectiles deal X% increased Damage with Hits against nearby Enemies"): 25 cells (2.5 m).</summary>
    public const double NearbyProjectileCells = 25.0;

    public static bool IsFlameSurgeEffect(string? effectId) =>
        effectId is "FlameSurge" or "FlameSurgeAltX" or "FlameSurgeAltY";

    public static bool IsLacerateEffect(string? effectId) =>
        Game.LacerateEffect(effectId)
        || (effectId is not null && effectId.StartsWith("DoubleSlash", StringComparison.Ordinal));

    public static bool IsDoubleStrikeEffect(string? effectId) =>
        effectId is "DoubleStrike" or "DoubleStrikeAltX" or "DoubleStrikeAltY" or "VaalDoubleStrike";

    public static bool HasAnyHitModifier(Func<uint, int> get, IReadOnlyDictionary<uint, int>? weaponLocal = null) =>
        get(Stat.ElementalDamagePlusPctPerDifferentEnemyElementalAilment) != 0
        || get(Stat.BleedDotMultiplierPlusPerImpaleOnEnemy) != 0
        || get(Stat.AttackDamagePlusPctWhenLowerPercentageLifeThanTarget) != 0
        || get(Stat.AttackDamageVsBleedingEnemiesPlusPct) != 0
        || get(Stat.MeleeDamageVsBleedingEnemiesPlusPct) != 0
        || get(Stat.UnarmedDamagePlusPctVsBleedingEnemies) != 0
        || get(Stat.MeleeDamagePlusPctVsFrozenEnemies) != 0
        || get(Stat.MeleeDamagePlusPctVsShockedEnemies) != 0
        || get(Stat.MeleeDamagePlusPctVsBurningEnemies) != 0
        || get(Stat.DamagePlusPctVsTauntedEnemies) != 0
        || get(Stat.DamageVsEnemiesOnFullLifePerPowerChargePlusPct) != 0
        || get(Stat.DamageVsEnemiesOnLowLifePerPowerChargePlusPct) != 0
        || get(Stat.ArrowDamagePlusPctVsPiercedTargets) != 0
        || get(Stat.PhysicalDamageAsFireDamageVsIgnitedEnemiesPct) != 0
        || get(Stat.MeleePhysicalDamagePlusPctVsIgnitedEnemies) != 0
        || get(Stat.HitAndAilmentDamagePlusPctVsChilledEnemies) != 0
        || get(Stat.HitAndAilmentDamagePlusPctVsUniqueEnemies) != 0
        || get(Game.RadiantDamage) != 0
        || get(Stat.DamageVsEnemiesOnFullLifePlusPct) != 0
        || get(Stat.FlameSurgeDamagePlusPctVsBurningEnemies) != 0
        || get(Stat.ArrowDamagePlus50PctVsPiercedTargets) != 0
        || get(Stat.ProjectileDamagePlusPctVsNearbyEnemies) != 0
        || get(Stat.ProjectileDamagePlusPctVsChainedEnemy) != 0
        || get(Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct) != 0
        || get(Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPer2SecondsInYourPresenceUpTo50Pct) != 0
        || get(Stat.LightningDamagePctToAddAsColdVsChilledEnemies) != 0
        || get(Stat.LightningDamagePctToAddAsColdPer2PctShockEffectOnEnemy) != 0
        || get(Stat.MinimumAddedColdDamageVsChilledEnemies) != 0
        || get(Stat.MaximumAddedColdDamageVsChilledEnemies) != 0
        || get(Stat.MinimumAddedFireDamageVsIgnitedEnemies) != 0
        || get(Stat.MaximumAddedFireDamageVsIgnitedEnemies) != 0
        || get(Stat.GlobalMinimumAddedLightningDamageVsIgnitedEnemies) != 0
        || get(Stat.GlobalMaximumAddedLightningDamageVsIgnitedEnemies) != 0
        || get(Stat.MinimumAddedPhysicalDamageVsBleedingEnemies) != 0
        || get(Stat.MaximumAddedPhysicalDamageVsBleedingEnemies) != 0
        || get(Stat.MinimumAddedPhysicalDamageVsFrozenEnemies) != 0
        || get(Stat.MinimumUnarmedAddedChaosDamageForEachPoisonOnTarget) != 0
        || get(Stat.MaximumUnarmedAddedChaosDamageForEachPoisonOnTarget) != 0
        || get(Stat.MaximumAddedPhysicalDamageVsFrozenEnemies) != 0
        || get(Stat.MinimumAddedPhysicalDamageVsPoisonedEnemies) != 0
        || get(Stat.MaximumAddedPhysicalDamageVsPoisonedEnemies) != 0
        || get(Stat.DoubleSlashMinimumAddedPhysicalDamageVsBleedingEnemies) != 0
        || get(Stat.DoubleSlashMaximumAddedPhysicalDamageVsBleedingEnemies) != 0
        || get(Stat.BleedingDamagePlusPctVsMaimedEnemies) != 0
        || get(Stat.BleedingDamagePlusPctVsPoisonedEnemies) != 0
        || get(Stat.BleedDamagePlusPctVsMaimedEnemiesFinal) != 0
        || get(Stat.BleedingDotMultiplierPlusVsPoisonedEnemies) != 0
        || get(Stat.IgniteDamageAgainstCursedEnemiesPlusPct) != 0
        || get(Stat.DamageVsCursedEnemiesPerEnemyCursePlusPct) != 0
        || get(Stat.DamagePlusPctVsAbyssalMonsters) != 0
        || (weaponLocal is not null && (
            weaponLocal.GetValueOrDefault(Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons) != 0
            || weaponLocal.GetValueOrDefault(Stat.LocalMinimumAddedPhysicalDamageVsIgnitedEnemies) != 0
            || weaponLocal.GetValueOrDefault(Stat.LocalMaximumAddedPhysicalDamageVsIgnitedEnemies) != 0
            || weaponLocal.GetValueOrDefault(Stat.LocalMinimumAddedFireDamageVsBleedingEnemies) != 0
            || weaponLocal.GetValueOrDefault(Stat.LocalMaximumAddedFireDamageVsBleedingEnemies) != 0
            || weaponLocal.GetValueOrDefault(Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons) != 0
            || weaponLocal.GetValueOrDefault(Stat.MinimumAddedFireDamageToHitsVsBlindedEnemies) != 0
            || weaponLocal.GetValueOrDefault(Stat.MaximumAddedFireDamageToHitsVsBlindedEnemies) != 0));

    public static bool HasAnyCriticalModifier(IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, bool spell, bool melee, bool includeFullLifeIncrease)
    {
        bool Has(uint key) => playerStats.GetValueOrDefault(key) != 0
            || (skillStats is not null && skillStats.GetValueOrDefault(key) != 0);
        return Has(Stat.GlobalCriticalStrikeChancePlusPctVsChilledEnemies)
            || Has(Stat.CriticalStrikeChancePlusPctVsShockedEnemies)
            || Has(Stat.CriticalStrikeChancePlusPctVsEnemiesWithLightningExposure)
            || Has(Stat.CriticalStrikeChancePlusPctVsTauntedEnemies)
            || Has(Stat.CriticalStrikeChanceAgainstCursedEnemiesPlusPct)
            || Has(Stat.CriticalStrikeChanceAgainstEnemiesOnConsecratedGroundPct)
            || Has(Stat.CriticalStrikeChancePlusPctAgainstEnemiesOnConsecratedGroundWhileAffectedByZealotry)
            || (spell && Has(Stat.EnemiesYouUnnerveHaveEnemySpellCriticalStrikeChancePlusPctAgainstSelf))
            || (includeFullLifeIncrease && Has(Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct))
            || (!spell && melee && Has(Stat.MeleeAttackCriticalStrikeChanceAgainstEnemiesThatAreExcommunicatedPct))
            || Has(Stat.AmbushPassiveCriticalStrikeChanceVsEnemiesOnFullLifePlusPctFinal)
            || Has(Stat.AssassinatePassiveCriticalStrikeChanceVsEnemiesOnLowLifePlusPctFinal)
            || Has(Stat.AssassinCriticalStrikeChancePlusPctFinalVsEnemiesNotOnLowLife);
    }
    public static TargetStateEffects Evaluate(in TargetStateSnapshot state, TargetStateContext context,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats = null,
        IReadOnlyDictionary<uint, int>? weaponLocal = null, bool includeFullLifeCritIncrease = true)
    {
        int Sum(uint key) => ActorScale.Saturate((long)playerStats.GetValueOrDefault(key) + (skillStats?.GetValueOrDefault(key) ?? 0));
        bool isAttack = context.Attack;
        int Local(uint key) => isAttack && weaponLocal is not null ? weaponLocal.GetValueOrDefault(key) : 0;

        static DamageRange RangeOf(int min, int max) => min <= 0 && max <= 0 ? default : new(Math.Max(0, min), Math.Max(min, max));

        // 1. Increased & More Damage
        long hitIncreased = 0;
        long ailmentIncreased = 0;
        int physicalIncreased = 0;
        int elementalIncreased = 0;
        int generalMorePct = Sum(Game.RadiantDamage);

        if (context.Attack && state.AttackerHasLowerLifePercentage)
            hitIncreased += Sum(Stat.AttackDamagePlusPctWhenLowerPercentageLifeThanTarget);

        // The Taming: elemental_damage_+%_per_different_enemy_elemental_ailment
        int perElementalAilment = Sum(Stat.ElementalDamagePlusPctPerDifferentEnemyElementalAilment);
        if (perElementalAilment != 0 && state.ElementalAilmentCount > 0)
            elementalIncreased = ActorScale.Saturate((long)elementalIncreased + (long)perElementalAilment * state.ElementalAilmentCount);

        if (state.Abyssal)
        {
            int abyssal = Sum(Stat.DamagePlusPctVsAbyssalMonsters);
            hitIncreased += abyssal;
            ailmentIncreased += abyssal;
        }

        if (state.Bleeding)
        {
            if (context.Attack) hitIncreased += Sum(Stat.AttackDamageVsBleedingEnemiesPlusPct);
            if (context.Attack && !context.HasWeapon && !context.UsesShield) hitIncreased += Sum(Stat.UnarmedDamagePlusPctVsBleedingEnemies);
            if (context.Melee) hitIncreased += Sum(Stat.MeleeDamageVsBleedingEnemiesPlusPct);
        }

        if (context.Melee)
        {
            if (state.Frozen) hitIncreased += Sum(Stat.MeleeDamagePlusPctVsFrozenEnemies);
            if (state.Shocked) hitIncreased += Sum(Stat.MeleeDamagePlusPctVsShockedEnemies);
            // The legacy "burning" key describes ignited enemies specifically.
            if (state.Ignited)
            {
                hitIncreased += Sum(Stat.MeleeDamagePlusPctVsBurningEnemies);
                physicalIncreased = ActorScale.Saturate((long)physicalIncreased + Sum(Stat.MeleePhysicalDamagePlusPctVsIgnitedEnemies));
            }
        }
        if (state.Taunted)
        {
            int taunted = Sum(Stat.DamagePlusPctVsTauntedEnemies);
            hitIncreased += taunted;
            ailmentIncreased += taunted;
        }

        if (state.FullLife)
        {
            int full = Sum(Stat.DamageVsEnemiesOnFullLifePlusPct);
            hitIncreased += full;
            hitIncreased += (long)Sum(Stat.DamageVsEnemiesOnFullLifePerPowerChargePlusPct) * Sum(Stat.CurrentPowerCharges);
            ailmentIncreased += full;
        }
        if (state.LowLife)
            hitIncreased += (long)Sum(Stat.DamageVsEnemiesOnLowLifePerPowerChargePlusPct) * Sum(Stat.CurrentPowerCharges);

        if (state.Chilled)
        {
            int chilled = Sum(Stat.HitAndAilmentDamagePlusPctVsChilledEnemies);
            hitIncreased += chilled;
            ailmentIncreased += chilled;
        }

        if (state.Unique)
        {
            int unique = Sum(Stat.HitAndAilmentDamagePlusPctVsUniqueEnemies);
            hitIncreased += unique;
            ailmentIncreased += unique;
        }

        if (state.Burning && IsFlameSurgeEffect(context.EffectId))
        {
            int flameSurge = Sum(Stat.FlameSurgeDamagePlusPctVsBurningEnemies);
            hitIncreased += flameSurge;
            ailmentIncreased += flameSurge;
        }

        if (context.Attack && context.Bow && context.PiercingTarget)
        {
            long pierced = Sum(Stat.ArrowDamagePlusPctVsPiercedTargets)
                + (Sum(Stat.ArrowDamagePlus50PctVsPiercedTargets) != 0 ? 50L : 0);
            hitIncreased += pierced;
            ailmentIncreased += pierced;
        }

        if (context.Projectile && state.Nearby)
            hitIncreased += Sum(Stat.ProjectileDamagePlusPctVsNearbyEnemies);

        if (context.Projectile && context.ChainedFromTarget)
        {
            int chained = Sum(Stat.ProjectileDamagePlusPctVsChainedEnemy);
            hitIncreased += chained;
            ailmentIncreased += chained;
        }

        if (state.RareOrUnique && state.PresenceSeconds > 0)
        {
            int per1s = Sum(Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct);
            if (per1s > 0)
                generalMorePct = ActorScale.Saturate((long)generalMorePct + Math.Min(100L, (long)per1s * state.PresenceSeconds));
            int per2s = Sum(Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPer2SecondsInYourPresenceUpTo50Pct);
            if (per2s > 0)
                generalMorePct = ActorScale.Saturate((long)generalMorePct + Math.Min(50L, (long)per2s * (state.PresenceSeconds / 2)));
        }

        // 2. Conditional Gain-as-Extra (ColdAsExtraFire is handled by TargetDamage.ContactDamage)
        long lightningAsExtraCold = state.Chilled ? Math.Max(0, Sum(Stat.LightningDamagePctToAddAsColdVsChilledEnemies)) : 0;
        if (state.ShockMagnitude >= 2)
            lightningAsExtraCold += (long)(state.ShockMagnitude / 2) * Sum(Stat.LightningDamagePctToAddAsColdPer2PctShockEffectOnEnemy);

        // 3. Conditional Flat Added Damage (Global vs Ignited/Cold/Lightning/Curse handled by TargetDamage.AilmentTargetFlatDamage)
        DamageRange addedBasePhys = default, addedBaseFire = default, addedBaseCold = default, addedBaseChaos = default;
        DamageRange addedHitFire = default, addedHitLightning = default;

        if (state.Frozen && isAttack)
            addedBasePhys = addedBasePhys.Add(RangeOf(Sum(Stat.MinimumAddedPhysicalDamageVsFrozenEnemies),
                Sum(Stat.MaximumAddedPhysicalDamageVsFrozenEnemies)));
        if (state.Poisoned)
            addedBasePhys = addedBasePhys.Add(RangeOf(Sum(Stat.MinimumAddedPhysicalDamageVsPoisonedEnemies),
                Sum(Stat.MaximumAddedPhysicalDamageVsPoisonedEnemies)));
        if (state.Chilled)
            addedBaseCold = addedBaseCold.Add(RangeOf(Sum(Stat.MinimumAddedColdDamageVsChilledEnemies), Sum(Stat.MaximumAddedColdDamageVsChilledEnemies)));
        if (state.Ignited)
        {
            addedBasePhys = addedBasePhys.Add(RangeOf(Local(Stat.LocalMinimumAddedPhysicalDamageVsIgnitedEnemies),
                Local(Stat.LocalMaximumAddedPhysicalDamageVsIgnitedEnemies)));
            if (context.Attack)
                addedBaseFire = addedBaseFire.Add(RangeOf(Sum(Stat.MinimumAddedFireDamageVsIgnitedEnemies), Sum(Stat.MaximumAddedFireDamageVsIgnitedEnemies)));
            addedHitLightning = addedHitLightning.Add(RangeOf(Sum(Stat.GlobalMinimumAddedLightningDamageVsIgnitedEnemies), Sum(Stat.GlobalMaximumAddedLightningDamageVsIgnitedEnemies)));
        }
        if (state.Bleeding)
        {
            addedBaseFire = addedBaseFire.Add(RangeOf(Local(Stat.LocalMinimumAddedFireDamageVsBleedingEnemies),
                Local(Stat.LocalMaximumAddedFireDamageVsBleedingEnemies)));
            addedBasePhys = addedBasePhys
                .Add(RangeOf(Sum(Stat.MinimumAddedPhysicalDamageVsBleedingEnemies), Sum(Stat.MaximumAddedPhysicalDamageVsBleedingEnemies)));
            if (IsLacerateEffect(context.EffectId))
                addedBasePhys = addedBasePhys
                    .Add(RangeOf(Sum(Stat.DoubleSlashMinimumAddedPhysicalDamageVsBleedingEnemies), Sum(Stat.DoubleSlashMaximumAddedPhysicalDamageVsBleedingEnemies)));
        }
        if (context.Attack && !context.HasWeapon && !context.UsesShield && state.PoisonStacks > 0)
            addedBaseChaos = addedBaseChaos.Add(RangeOf(
                ActorScale.Saturate((long)state.PoisonStacks * Sum(Stat.MinimumUnarmedAddedChaosDamageForEachPoisonOnTarget)),
                ActorScale.Saturate((long)state.PoisonStacks * Sum(Stat.MaximumUnarmedAddedChaosDamageForEachPoisonOnTarget))));
        if (context.Attack && state.PoisonStacks >= 5)
            addedBaseChaos = addedBaseChaos.Add(RangeOf(Local(Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons), Local(Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons)));
        if (context.Attack && state.Blinded)
            addedHitFire = addedHitFire.Add(RangeOf(Local(Stat.MinimumAddedFireDamageToHitsVsBlindedEnemies), Local(Stat.MaximumAddedFireDamageToHitsVsBlindedEnemies)));
        int curses = state.CurseCount > 0 ? state.CurseCount : (state.Cursed ? 1 : 0);
        if (curses > 0 && Sum(Stat.DamageVsCursedEnemiesPerEnemyCursePlusPct) is int perCurse and not 0)
        {
            int bonus = Game.ComputeDamageVsCursedPerCurse(perCurse, curses, state.League);
            hitIncreased += bonus;
            ailmentIncreased += bonus;
        }

        // 4. Critical Strike Chance & Multiplier (VsPoisoned crit is handled by Blind.GroundCriticalWith)
        long critIncreased = 0;
        long baseCritPermyriad = 0;
        double critMoreFactor = 1.0;
        int critMultiplier = 0;

        if (state.Chilled) critIncreased += Sum(Stat.GlobalCriticalStrikeChancePlusPctVsChilledEnemies); // Cospri's Malice
        if (state.Shocked) critIncreased += Sum(Stat.CriticalStrikeChancePlusPctVsShockedEnemies);
        if (state.HasLightningExposure) critIncreased += Sum(Stat.CriticalStrikeChancePlusPctVsEnemiesWithLightningExposure);
        if (state.Taunted) critIncreased += Sum(Stat.CriticalStrikeChancePlusPctVsTauntedEnemies);
        if (state.Cursed) critIncreased += Sum(Stat.CriticalStrikeChanceAgainstCursedEnemiesPlusPct);
        if (state.OnConsecratedGround)
        {
            critIncreased += Sum(Stat.CriticalStrikeChancePlusPctAgainstEnemiesOnConsecratedGroundWhileAffectedByZealotry);
            baseCritPermyriad += Sum(Stat.CriticalStrikeChanceAgainstEnemiesOnConsecratedGroundPct);
        }
        if (context.Spell && state.Unnerved) critIncreased += Sum(Stat.EnemiesYouUnnerveHaveEnemySpellCriticalStrikeChancePlusPctAgainstSelf);
        if (includeFullLifeCritIncrease && state.FullLife) critIncreased += Sum(Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct);

        if (context.Melee && state.Excommunicated)
            baseCritPermyriad += Sum(Stat.MeleeAttackCriticalStrikeChanceAgainstEnemiesThatAreExcommunicatedPct);

        static double ScaleMore(double factor, int pct) => pct == 0 ? factor : factor * Math.Max(0, 1 + pct / 100.0);
        if (state.FullLife)
            critMoreFactor = ScaleMore(critMoreFactor, Sum(Stat.AmbushPassiveCriticalStrikeChanceVsEnemiesOnFullLifePlusPctFinal));
        if (state.MaimCriticalChanceMorePct != 0)
            critMoreFactor = ScaleMore(critMoreFactor, state.MaimCriticalChanceMorePct);
        critMoreFactor = ScaleMore(critMoreFactor, state.LowLife
            ? Sum(Stat.AssassinatePassiveCriticalStrikeChanceVsEnemiesOnLowLifePlusPctFinal)
            : Sum(Stat.AssassinCriticalStrikeChancePlusPctFinalVsEnemiesNotOnLowLife));

        if (state.Stunned) critMultiplier = ActorScale.Saturate((long)critMultiplier + Sum(Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies));
        if (state.Burning) critMultiplier = ActorScale.Saturate((long)critMultiplier + Sum(Stat.CriticalStrikeMultiplierPlusVsBurningEnemies));
        critMultiplier = ActorScale.Saturate((long)critMultiplier + (state.LowLife
            ? Sum(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesOnLowLife)
            : Sum(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesNotOnLowLife)));

        // 5. Penetration / Accuracy / Double Damage / Physical Overwhelm / Block-Suppress Bypass
        bool elementalBlocked = playerStats.GetValueOrDefault(Penetration.ElementalProhibition) != 0
            || (skillStats?.GetValueOrDefault(Penetration.ElementalProhibition) ?? 0) != 0;
        int firePen = !elementalBlocked && state.Blinded ? Sum(Stat.ReduceEnemyFireResistancePctVsBlindedEnemies) : 0;
        bool cannotBeEvaded = state.Blinded && Sum(Stat.HitsCannotBeEvadedVsBlindedEnemies) != 0;
        int accuracyMore = state.Marked
            ? ActorScale.Saturate((long)Sum(Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromMastery)
                + Sum(Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromCrucibleTree))
            : 0;
        int doubleDamage = state.Bleeding
            ? ActorScale.Saturate((long)Sum(Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies)
                + (IsDoubleStrikeEffect(context.EffectId) ? Sum(Stat.DoubleStrikeChanceToDealDoubleDamagePctVsBleedingEnemies) : 0))
            : 0;
        int overwhelmPhys = Math.Clamp(Sum(Stat.EnemyPhysReductionPctPenaltyVsHit) + Local(Stat.EnemyPhysReductionPctPenaltyVsHit), 0, 100);
        bool cannotBlockSuppress = state.Marked && Sum(Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed) != 0;
        int esLeechSpell = context.Spell && curses > 0
            ? ActorScale.Saturate((long)Sum(Stat.EnergyShieldLeechFromSpellDamagePermyriadPerCurseOnEnemy) * curses) : 0;

        // 6. Ailment-specific target-state damage modifiers (pre-hit snapshot, full player + skill stats)
        int bleedIncreased = 0;
        int bleedMorePct = 0;
        int bleedDotMulti = 0;
        if (state.Maimed)
        {
            bleedIncreased = ActorScale.Saturate((long)bleedIncreased + Sum(Stat.BleedingDamagePlusPctVsMaimedEnemies));
            bleedMorePct = ActorScale.Saturate((long)bleedMorePct + Sum(Stat.BleedDamagePlusPctVsMaimedEnemiesFinal));
        }
        if (state.Poisoned)
        {
            bleedIncreased = ActorScale.Saturate((long)bleedIncreased + Sum(Stat.BleedingDamagePlusPctVsPoisonedEnemies));
            bleedDotMulti = ActorScale.Saturate((long)bleedDotMulti + Sum(Stat.BleedingDotMultiplierPlusVsPoisonedEnemies));
        }
        if (state.ImpaleStacks > 0)
            bleedDotMulti = ActorScale.Saturate((long)bleedDotMulti
                + Game.MasteryMechanics.BleedDotMultiplierPerImpale(state.ImpaleStacks, playerStats, skillStats));
        int igniteIncreased = state.Cursed ? Sum(Stat.IgniteDamageAgainstCursedEnemiesPlusPct) : 0;
        return new(
            HitIncreased: hitIncreased,
            AilmentIncreased: ailmentIncreased,
            PhysicalIncreased: physicalIncreased,
            ElementalIncreased: elementalIncreased,
            ChaosMorePct: 0,
            GeneralMorePct: generalMorePct,
            ColdAsExtraFirePct: 0,
            LightningAsExtraColdPct: Math.Max(0, ActorScale.Saturate(lightningAsExtraCold)),
            AddedBasePhysical: addedBasePhys,
            AddedBaseFire: addedBaseFire,
            AddedBaseCold: addedBaseCold,
            AddedBaseLightning: default,
            AddedBaseChaos: addedBaseChaos,
            AddedHitFire: addedHitFire,
            AddedHitLightning: addedHitLightning,
            CritChanceIncreased: critIncreased,
            BaseCritPermyriad: baseCritPermyriad,
            CritChanceMoreFactor: critMoreFactor,
            CritMultiplierPlus: critMultiplier,
            FirePenetration: firePen,
            CannotBeEvaded: cannotBeEvaded,
            AccuracyMorePct: accuracyMore,
            DoubleDamageChance: doubleDamage,
            OverwhelmPhysicalPct: overwhelmPhys,
            CannotBeBlockedOrSuppressed: cannotBlockSuppress,
            EnergyShieldLeechFromSpellPermyriad: esLeechSpell,
            BleedIncreased: bleedIncreased,
            BleedMorePct: bleedMorePct,
            BleedDotMultiplierPlus: bleedDotMulti,
            IgniteIncreased: igniteIncreased)
        {
            PhysicalToFirePct = state.Ignited ? Math.Max(0, Sum(Stat.PhysicalDamageAsFireDamageVsIgnitedEnemiesPct)) : 0,
        };
    }

    /// <summary>Zero-allocation scaling of a base critical strike chance (in permyriad 0..10000) by target-state modifiers.</summary>
    public static int CriticalChance(int chance, long baseIncreasedSum, in TargetStateEffects effects,
        bool criticalProhibited = false)
    {
        if (criticalProhibited) return 0;
        if (chance <= 0 && effects.BaseCritPermyriad <= 0) return chance;
        double scaled = chance;
        long totalInc = 100L + baseIncreasedSum;
        if (effects.CritChanceIncreased != 0 && totalInc > 0)
            scaled *= Math.Max(0, (totalInc + effects.CritChanceIncreased) / (double)totalInc);
        if (effects.BaseCritPermyriad != 0)
            scaled += effects.BaseCritPermyriad * Math.Max(0, (totalInc + effects.CritChanceIncreased) / 100.0);
        if (effects.CritChanceMoreFactor != 1.0)
            scaled *= effects.CritChanceMoreFactor;
        return (int)Math.Clamp(Math.Round(scaled), 0, 10_000);
    }

    public static int OverwhelmPhysicalPct(IReadOnlyDictionary<uint, int>? playerStats,
        IReadOnlyDictionary<uint, int>? skillStats = null, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        bool attack = true) =>
        Math.Clamp(
            (playerStats?.GetValueOrDefault(Stat.EnemyPhysReductionPctPenaltyVsHit) ?? 0)
            + (skillStats?.GetValueOrDefault(Stat.EnemyPhysReductionPctPenaltyVsHit) ?? 0)
            + (attack ? weaponLocal?.GetValueOrDefault(Stat.EnemyPhysReductionPctPenaltyVsHit) ?? 0 : 0),
            0, 100);

    public static bool CannotSuppressSpell(SpawnedMonster target, double now, uint playerId,
        IReadOnlyDictionary<uint, int>? playerStats, IReadOnlyDictionary<uint, int>? skillStats = null) =>
        (playerStats?.GetValueOrDefault(Stat.YourSpellsCannotBeSuppressed) ?? 0) != 0
        || (skillStats?.GetValueOrDefault(Stat.YourSpellsCannotBeSuppressed) ?? 0) != 0
        || CannotBeBlockedOrSuppressed(target, now, playerId, playerStats, skillStats);

    public static bool CannotBeBlockedOrSuppressed(SpawnedMonster target, double now, uint playerId,
        IReadOnlyDictionary<uint, int>? playerStats, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (!target.HasCurses) return false;
        bool hasStat = (playerStats?.GetValueOrDefault(Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed) ?? 0) != 0
            || (skillStats?.GetValueOrDefault(Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed) ?? 0) != 0;
        if (!hasStat) return false;
        return playerId != 0 ? target.Curses.HasMark(playerId, now) : target.Curses.HasMark(now);
    }

    public static bool HasHitsCannotBeEvadedVsBlinded(IReadOnlyDictionary<uint, int>? playerStats,
        IReadOnlyDictionary<uint, int>? skillStats = null) =>
        (playerStats?.GetValueOrDefault(Stat.HitsCannotBeEvadedVsBlindedEnemies) ?? 0) != 0
        || (skillStats?.GetValueOrDefault(Stat.HitsCannotBeEvadedVsBlindedEnemies) ?? 0) != 0;

    public static int MarkedAccuracyMorePct(IReadOnlyDictionary<uint, int>? playerStats,
        IReadOnlyDictionary<uint, int>? skillStats = null) =>
        ActorScale.Saturate(
            (long)(playerStats?.GetValueOrDefault(Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromMastery) ?? 0)
            + (skillStats?.GetValueOrDefault(Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromMastery) ?? 0)
            + (playerStats?.GetValueOrDefault(Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromCrucibleTree) ?? 0)
            + (skillStats?.GetValueOrDefault(Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromCrucibleTree) ?? 0));

    public static int EnergyShieldLeechFromSpellPermyriad(SpawnedMonster target, double now,
        IReadOnlyDictionary<uint, int>? playerStats, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        int perCurse = ActorScale.Saturate(
            (long)(playerStats?.GetValueOrDefault(Stat.EnergyShieldLeechFromSpellDamagePermyriadPerCurseOnEnemy) ?? 0)
            + (skillStats?.GetValueOrDefault(Stat.EnergyShieldLeechFromSpellDamagePermyriadPerCurseOnEnemy) ?? 0));
        if (perCurse <= 0 || !target.HasCurses) return 0;
        int curses = TargetStateSnapshot.CountActiveCurses(target, now);
        return curses <= 0 ? 0 : ActorScale.Saturate((long)perCurse * curses);
    }
}
