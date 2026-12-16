using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    [Flags]
    enum GearCondition : ulong
    {
        None = 0, Bleeding = 1, Poisoned = 2, Ignited = 4, Chilled = 8, Frozen = 16, Shocked = 32, Cursed = 64,
        Hit = 128, Critical = 256, Killed = 512, KilledCursed = 1024,
        BeenHit = 2048, Blocked = 4096, BlockedSpell = 8192, BlockedAttack = 16384,
        TakenSavageHit = 32768, TakenSpellDamage = 65536, TakenDamage = 131072,
        Phasing = 262144, MaximumFortification = 1UL << 34,
        Fortified = 524288, LifeLeech = 1048576, ShieldLeech = 2097152, Moving = 4194304,
        PowerGain = 8388608, FrenzyGain = 16777216,
        LowLife = 33554432, FullLife = 67108864,
        Leech = LifeLeech | ShieldLeech,
        Critical8Seconds = 134217728,
        StunnedEnemy = 1 << 28, FrozeEnemy = 1 << 29, IgnitedEnemy = 1 << 30,
        BeenFrozen = 1UL << 31, BeenShocked = 1UL << 32, BeenIgnited = 1UL << 33,
        Received = BeenFrozen | BeenShocked | BeenIgnited,
        Inflicted = StunnedEnemy | FrozeEnemy | IgnitedEnemy,
        Offence = Hit | Critical | Critical8Seconds, Kill = Killed | KilledCursed,
        Defence = BeenHit | Blocked | BlockedSpell | BlockedAttack | TakenSavageHit | TakenSpellDamage | TakenDamage,
    }

    readonly record struct GearEffect(GearCondition When, uint Source, uint Target, bool Absent = false);
    static readonly GearEffect[] ConditionalGearEffects =
    [
        new(GearCondition.BeenFrozen, Stat.DamageTakenPlusPctIfHaveBeenFrozenRecently, Stat.BaseDamageTakenPlusPct),
        new(GearCondition.BeenShocked, Stat.CriticalStrikeChancePlusPctIfHaveBeenShockedRecently, Stat.CriticalStrikeChancePlusPct),
        new(GearCondition.BeenIgnited, Stat.DamagePlusPctIfHaveBeenIgnitedRecently, Stat.DamagePlusPct),
        new(GearCondition.StunnedEnemy, Stat.ChanceToDealDoubleDamagePctIfHaveStunnedAnEnemyRecently, Stat.ChanceToDealDoubleDamagePct),
        new(GearCondition.StunnedEnemy, Stat.AreaOfEffectPlusPctIfHaveStunnedAnEnemyRecently, Stat.BaseSkillAreaOfEffectPlusPct),
        new(GearCondition.FrozeEnemy, Stat.DamagePlusPctIfYouHaveFrozenEnemyRecently, Stat.DamagePlusPct),
        new(GearCondition.IgnitedEnemy, Stat.BurningDamagePlusPctIfIgnitedAnEnemyRecently, Stat.BurnDamagePlusPct),
        new(GearCondition.LowLife, Stat.MinimumEnduranceChargesWhileOnLowLifePlus, Stat.BaseMinimumEnduranceCharges),
        new(GearCondition.LowLife, Stat.MinimumPowerChargesWhileOnLowLifePlus, Stat.BaseMinimumPowerCharges),
        new(GearCondition.FullLife, Stat.MeleeDamagePlusPctWhenOnFullLife, Stat.MeleeDamagePlusPct),
        new(GearCondition.Poisoned, Stat.MovementSpeedPlusPctWhilePoisoned, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Bleeding, Stat.ImmuneToElementalAilmentsWhileBleeding, Stat.ImmuneToElementalAilments),
        new(GearCondition.Ignited, Stat.PhysicalDamagePctToAddAsRandomElementWhileIgnited, Stat.PhysicalDamagePctToAddAsRandomElement),
        new(GearCondition.Killed, Stat.SkillAreaOfEffectPlusPctIfEnemyKilledRecently, Stat.BaseSkillAreaOfEffectPlusPct),
        new(GearCondition.Critical, Stat.GainCrimsonDanceIfHaveDealtCriticalStrikeRecently, Stat.KeystoneCrimsonDance),
        new(GearCondition.BeenHit, Stat.YouHaveZealotsOathIfYouHaventBeenHitRecently, Stat.KeystoneZealotsOath, Absent: true),
        new(GearCondition.Fortified, Stat.ArmourAndEvasionRatingPlusWhileFortified, Stat.BaseEvasionRating),
        new(GearCondition.Fortified, Stat.ArmourAndEvasionRatingPlusWhileFortified, Stat.BasePhysicalDamageReductionRating),
        new(GearCondition.Fortified, Stat.ArmourPlusWhileYouHaveFortify, Stat.BasePhysicalDamageReductionRating),
        new(GearCondition.Fortified, Stat.GainOnslaughtWhileYouHaveFortify, Stat.BaseShouldHaveOnslaughtFromStat),
        new(GearCondition.MaximumFortification, Stat.AttackAndCastSpeedPlusPctWhileYouHaveFortify, Stat.AttackAndCastSpeedPlusPct),
        new(GearCondition.Fortified, Stat.AttackSpeedWhileFortifiedPlusPct, Stat.AttackSpeedPlusPct),
        new(GearCondition.Fortified, Stat.AreaOfEffectPlusPctWhileFortified, Stat.BaseSkillAreaOfEffectPlusPct),
        new(GearCondition.Fortified, Stat.MeleeWeaponRangePlusWhileFortified, Stat.MeleeWeaponRangePlus),
        new(GearCondition.Fortified, Stat.MovementSpeedPlusPctWhileFortified, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Leech, Stat.DamagePlusPctWhileLeeching, Stat.DamagePlusPct),
        new(GearCondition.LifeLeech, Stat.DamagePlusPctWhileLifeLeeching, Stat.DamagePlusPct),
        new(GearCondition.Leech, Stat.EvasionRatingPlusPctWhileLeeching, Stat.EvasionRatingPlusPct),
        new(GearCondition.Moving, Stat.GlobalEvasionRatingPlusWhileMoving, Stat.BaseEvasionRating),
        new(GearCondition.Moving, Stat.SpellSuppressionChancePctWhileMoving, Stat.BaseSpellSuppressionChancePct),
        new(GearCondition.Moving, Stat.PhysicalDamageTakenPlusPctWhileMoving, Stat.PhysicalDamageTakenPlusPct),
        new(GearCondition.PowerGain, Stat.CriticalStrikeMultiplierPlusIfGainedPowerChargeRecently, Stat.BaseCriticalStrikeMultiplierPlus),
        new(GearCondition.PowerGain, Stat.CriticalStrikeChancePlusPctIfNotGainedPowerChargeRecently, Stat.CriticalStrikeChancePlusPct, Absent: true),
        new(GearCondition.FrenzyGain, Stat.AttackSpeedPlusPctIfNotGainedFrenzyChargeRecently, Stat.AttackSpeedPlusPct, Absent: true),
        new(GearCondition.Bleeding, Stat.AdditionalPhysicalDamageReductionPctWhileBleeding, Stat.BaseAdditionalPhysicalDamageReductionPct),
        new(GearCondition.Bleeding, Stat.ArmourPlusPctWhileBleeding, Stat.PhysicalDamageReductionRatingPlusPct),
        new(GearCondition.Poisoned, Stat.AdditionalMaximumAllResistancesPctWhilePoisoned, Stat.AdditionalMaximumAllResistancesPct),
        new(GearCondition.Ignited, Stat.DamagePlusPctWhileIgnited, Stat.DamagePlusPct),
        new(GearCondition.Ignited, Stat.AttackSpeedPlusPctWhileIgnited, Stat.AttackSpeedPlusPct),
        new(GearCondition.Ignited, Stat.CastSpeedPlusPctWhileIgnited, Stat.CastSpeedPlusPct),
        new(GearCondition.Ignited, Stat.MovementVelocityPlusPctWhileIgnited, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Chilled, Stat.ElementalPenetrationPctWhileChilled, Stat.BasePenetrateElementalResistancesPct),
        new(GearCondition.Chilled, Stat.MovementVelocityPlusPctWhileChilled, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Chilled, Stat.AttackSpeedPlusPctWhileChilled, Stat.AttackSpeedPlusPct),
        new(GearCondition.Chilled, Stat.CastSpeedPlusPctWhileChilled, Stat.CastSpeedPlusPct),
        new(GearCondition.Chilled | GearCondition.Frozen, Stat.PhysicalDamageReductionRatingPlusPctWhileChilledOrFrozen, Stat.PhysicalDamageReductionRatingPlusPct),
        new(GearCondition.Ignited | GearCondition.Frozen | GearCondition.Shocked, Stat.PhysicalDamageReductionRatingPlusPctWhileNotIgnitedFrozenShocked, Stat.PhysicalDamageReductionRatingPlusPct, Absent: true),
        new(GearCondition.Shocked, Stat.SpellDamagePlusPctWhileShocked, Stat.SpellDamagePlusPct),
        new(GearCondition.Shocked, Stat.EnergyShieldRegenerationPctPerMinuteWhileShocked, Stat.BaseEnergyShieldRegenerationRatePerMinutePct),
        new(GearCondition.Shocked, Stat.DamagePlusPctPerShock, Stat.DamagePlusPct),
        new(GearCondition.Shocked, Stat.MovementVelocityPlusPctPerShock, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Frozen, Stat.PhysicalDamageReductionRatingWhileFrozen, Stat.BasePhysicalDamageReductionRating),
        new(GearCondition.Frozen, Stat.PhysicalDamagePlusPctWhileFrozen, Stat.PhysicalDamagePlusPct),
        new(GearCondition.Cursed, Stat.MovementVelocityPlusPctWhileCursed, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Cursed, Stat.AdditionalSpellBlockPctWhileCursed, Stat.BaseSpellBlockPct),
        new(GearCondition.Cursed, Stat.AdditionalBlockPctWhileNotCursed, Stat.MonsterBaseBlockPct, Absent: true),
        new(GearCondition.Killed, Stat.MovementSpeedPlusPctIfEnemyKilledRecently, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Critical, Stat.SpellDamagePlusPctIfHaveCritRecently, Stat.SpellDamagePlusPct),
        new(GearCondition.Critical, Stat.MinimumAddedPhysicalDamageIfHaveCritRecently, Stat.GlobalMinimumAddedPhysicalDamage),
        new(GearCondition.Critical, Stat.MaximumAddedPhysicalDamageIfHaveCritRecently, Stat.GlobalMaximumAddedPhysicalDamage),
        new(GearCondition.Critical, Stat.EnchantmentCriticalStrikeChancePlusPctIfYouHaventCritFor4Seconds, Stat.CriticalStrikeChancePlusPct, Absent: true),
        new(GearCondition.Critical8Seconds, Stat.SpellDamagePlusPctIfHaveCritInPast8Seconds, Stat.SpellDamagePlusPct),
        new(GearCondition.Critical8Seconds, Stat.DotMultiplierPlusIfCritInPast8Seconds, Stat.DotMultiplierPlus),
        new(GearCondition.Killed, Stat.AttackSpeedPlusPctIfEnemyKilledRecently, Stat.AttackSpeedPlusPct),
        new(GearCondition.Killed, Stat.CriticalStrikeChancePlusPctIfEnemyKilledRecently, Stat.CriticalStrikeChancePlusPct),
        new(GearCondition.Critical, Stat.CriticalStrikeMultiplierPlusIfHaveNotDealtCriticalStrikeRecently, Stat.BaseCriticalStrikeMultiplierPlus, Absent: true),
        new(GearCondition.Killed, Stat.CastSpeedPlusPctIfEnemyKilledRecently, Stat.CastSpeedPlusPct),
        new(GearCondition.Critical, Stat.CriticalStrikeChancePlusPctIfHaveNotCritRecently, Stat.CriticalStrikeChancePlusPct, Absent: true),
        new(GearCondition.Killed, Stat.MeleeWeaponRangePlusIfYouHaveKilledRecently, Stat.MeleeWeaponRangePlus),
        new(GearCondition.Critical, Stat.GainVaalPactIfYouHaveCritRecently, Stat.KeystoneVaalPact),
        new(GearCondition.Hit, Stat.EvasionRatingPlusPctIfYouHaveHitAnEnemyRecently, Stat.EvasionRatingPlusPct),
        new(GearCondition.Critical, Stat.AdditionalBlockPctIfYouHaveCritRecently, Stat.MonsterBaseBlockPct),
        new(GearCondition.KilledCursed, Stat.ElementalDamagePlusPctIfCursedEnemyKilledRecently, Stat.ElementalDamagePlusPct),
        new(GearCondition.Critical, Stat.AttackSpeedPlusPctIfHaveCritRecently, Stat.AttackSpeedPlusPct),
        new(GearCondition.Critical, Stat.CastSpeedPlusPctIfHaveCritRecently, Stat.CastSpeedPlusPct),
        new(GearCondition.Killed, Stat.CriticalStrikeChancePlusPctForSpellsIfYouHaveKilledRecently, Stat.SpellCriticalStrikeChancePlusPct),
        new(GearCondition.Killed, Stat.CriticalStrikeMultiplierPlusForSpellsIfYouHaventKilledRecently, Stat.SpellCriticalStrikeMultiplierPlus, Absent: true),
        new(GearCondition.Critical, Stat.MinimumAddedFireDamageIfHaveCritRecently, Stat.GlobalMinimumAddedFireDamage),
        new(GearCondition.Critical, Stat.MaximumAddedFireDamageIfHaveCritRecently, Stat.GlobalMaximumAddedFireDamage),
        new(GearCondition.Critical, Stat.MinimumAddedColdDamageIfHaveCritRecently, Stat.GlobalMinimumAddedColdDamage),
        new(GearCondition.Critical, Stat.MaximumAddedColdDamageIfHaveCritRecently, Stat.GlobalMaximumAddedColdDamage),
        new(GearCondition.Critical, Stat.MinimumAddedLightningDamageIfHaveCritRecently, Stat.AttackMinimumAddedLightningDamage),
        new(GearCondition.Critical, Stat.MinimumAddedLightningDamageIfHaveCritRecently, Stat.SpellMinimumAddedLightningDamage),
        new(GearCondition.Critical, Stat.MaximumAddedLightningDamageIfHaveCritRecently, Stat.AttackMaximumAddedLightningDamage),
        new(GearCondition.Critical, Stat.MaximumAddedLightningDamageIfHaveCritRecently, Stat.SpellMaximumAddedLightningDamage),
        new(GearCondition.Killed, Stat.CriticalStrikeMultiplierPlusIfEnemyKilledRecently, Stat.BaseCriticalStrikeMultiplierPlus),
        new(GearCondition.Hit, Stat.MovementSpeedPlusPctIfEnemyHitRecently, Stat.BaseMovementVelocityPlusPct),
        new(GearCondition.Critical, Stat.GainPerfectAgonyIfYouHaveCritRecently, Stat.KeystoneAilmentCrit),
        new(GearCondition.Critical, Stat.ElementalDamagePlusPctIfHaveCritRecently, Stat.ElementalDamagePlusPct),
        new(GearCondition.Killed, Stat.LifeRecoveryRatePlusPctIfHaventKilledRecently, Stat.LifeRecoveryRatePlusPct, Absent: true),
        new(GearCondition.Killed, Stat.EnergyShieldRecoveryRatePlusPctIfHaventKilledRecently, Stat.EnergyShieldRecoveryRatePlusPct, Absent: true),
        new(GearCondition.TakenSpellDamage, Stat.SpellSuppressionChancePctIfTakenSpellDamageRecently, Stat.BaseSpellSuppressionChancePct),
        new(GearCondition.BeenHit, Stat.EvasionPlusPctIfHitRecently, Stat.EvasionRatingPlusPct),
        new(GearCondition.TakenSavageHit, Stat.DamageTakenPlusPctIfYouHaveTakenASavageHitRecently, Stat.BaseDamageTakenPlusPct),
        new(GearCondition.Blocked, Stat.CriticalStrikeMultiplierPlusIfYouHaveBlockedRecently, Stat.BaseCriticalStrikeMultiplierPlus),
        new(GearCondition.Blocked, Stat.AttackSpeedPlusPctIfHaveBlockedRecently, Stat.AttackSpeedPlusPct),
        new(GearCondition.Blocked, Stat.AreaOfEffectPlusPctIfYouHaveBlockedRecently, Stat.BaseSkillAreaOfEffectPlusPct),
        new(GearCondition.BeenHit, Stat.NumberOfAdditionalProjectilesIfYouHaveBeenHitRecently, Stat.NumberOfAdditionalProjectiles),
        new(GearCondition.BlockedSpell, Stat.SpellBlockPctIfBlockedASpellRecently, Stat.BaseSpellBlockPct),
        new(GearCondition.BlockedAttack, Stat.BlockPctIfBlockedAnAttackRecently, Stat.MonsterBaseBlockPct),
        new(GearCondition.BeenHit, Stat.AttackSpeedPlusPctIfHaveBeenHitRecently, Stat.AttackSpeedPlusPct),
        new(GearCondition.BeenHit, Stat.AttackAndCastSpeedPlusPctIfHaventBeenHitRecently, Stat.AttackAndCastSpeedPlusPct, Absent: true),
        new(GearCondition.BeenHit, Stat.AttackDamagePlusPctIfHitRecently, Stat.AttackDamagePlusPct),
        new(GearCondition.TakenDamage, Stat.BlockChanceOnDamageTakenPct, Stat.MonsterBaseBlockPct),
        new(GearCondition.TakenDamage, Stat.ChanceToBlockSpellsPctIfDamagedByAHitRecently, Stat.BaseSpellBlockPct),
        new(GearCondition.TakenSavageHit, Stat.GainAttackSpeedPlusPctFor4SecondsIfTakenSavageHit, Stat.AttackSpeedPlusPct),
    ];

    // Each window refreshes independently. Keep the elapsed part of an old window when a
    // second hit arrives between AI steps, including when the first window already expired.
    sealed class MinionRegenerationWindows
    {
        public TimedLifeRecovery? Hit, Critical, Struck, Savage, Block, Armour;
        public RecoupRecovery? LifeRecoup, ShieldRecoup;
        public double LeechFilledAt = double.NegativeInfinity;
    }
    static readonly RuleTable<GolemState.Golem, MinionRegenerationWindows> MinionRegeneration = new();

    // A blocked hit still counts as contact. A savage hit requires life loss after shield absorption.
    static void RecordMinionItemDefence(GolemState.Golem fighter, double now, bool spell, bool blocked,
        bool damaged, uint lostLife)
    {
        var effects = fighter.Monster.Effects;
        bool savage = lostLife > 0 && lostLife * 100L >= 15L * fighter.Monster.MaxLife;
        if (effects[Stat.LifeRegenerationRatePerMinutePctIfHaveBeenHitRecently] > 0)
            (MinionRegeneration.GetOrCreateValue(fighter).Struck ??= new()).Begin(now, RecentEvents.WindowSeconds, 1);
        if (savage && effects[Stat.GainLifeRegenerationPctPerSecondFor1SecondIfTakenSavageHit] > 0)
            (MinionRegeneration.GetOrCreateValue(fighter).Savage ??= new()).Begin(now, 1, 1);
        if (blocked && (effects[Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently] > 0
            || MinionRegeneration.TryGetValue(fighter, out var active) && active.Block is not null))
            (MinionRegeneration.GetOrCreateValue(fighter).Block ??= new()).Begin(now, RecentEvents.WindowSeconds, 1);
        if (!WatchesItemEvent(fighter, GearCondition.Defence)) return;
        var events = MinionItemEvents.GetOrCreateValue(fighter);
        events.Record(StatConditions.BeenHit, now);
        if (blocked)
        {
            events.Record(StatConditions.Blocked, now);
            events.Record(spell ? StatConditions.BlockedSpell : StatConditions.BlockedAttack, now);
        }
        if (!damaged) return;
        events.Record(StatConditions.TakenDamage, now);
        if (spell) events.Record(StatConditions.TakenSpellDamage, now);
        if (savage)
            events.Record(StatConditions.TakenSavageHit, now);
    }

    static readonly RuleTable<GolemState.Golem, RecentEvents> MinionItemEvents = new();

    static void RecordMinionItemHit(GolemState.Golem fighter, double now, bool critical)
    {
        var effects = fighter.Monster.Effects;
        if (effects[Stat.EnergyShieldRegenerationRatePerMinutePctIfYouHaveHitAnEnemyRecently] > 0)
            (MinionRegeneration.GetOrCreateValue(fighter).Hit ??= new()).Begin(now, RecentEvents.WindowSeconds, 1);
        if (critical && effects[Stat.LifeRegenerationRatePerMinutePctIfCritInPast8Seconds] > 0)
            (MinionRegeneration.GetOrCreateValue(fighter).Critical ??= new()).Begin(now, 8, 1);
        if (WatchesItemEvent(fighter, GearCondition.Offence))
            MinionItemEvents.GetOrCreateValue(fighter).RecordHit(now, critical);
    }

    static void RecordMinionItemKill(GolemState.Golem fighter, double now, bool cursed)
    {
        if (!WatchesItemEvent(fighter, GearCondition.Kill)) return;
        var events = MinionItemEvents.GetOrCreateValue(fighter);
        events.Record(StatConditions.KilledEnemy, now);
        if (cursed) events.Record(StatConditions.KilledCursedEnemy, now);
    }

    // The mercenary and animated guardian consume the same combat modifiers during phasing.
    static readonly (uint Source, uint Target)[] PhasingEffects =
    [
        (Stat.MovementVelocityPlusPctWhilePhasing, Stat.BaseMovementVelocityPlusPct),
        (Stat.EvasionRatingPlusPctWhilePhasing, Stat.EvasionRatingPlusPct),
        (Stat.ProjectilesPierceWhilePhasing, Stat.AlwaysPierce),
        (Stat.ProjectilesPierceXAdditionalTargetsWhileYouHavePhasing, Stat.ProjectileBaseNumberOfTargetsToPierce),
        (Stat.EvasionRatingPlusWhilePhasing, Stat.BaseEvasionRating),
        (Stat.DamageTakenPlusPctWhilePhasing, Stat.BaseDamageTakenPlusPct),
        (Stat.NumberOfAdditionalChainsForProjectilesWhilePhasing, Stat.NumberOfChains),
        (Stat.AvoidPhysicalDamagePctWhilePhasing, Stat.AvoidPhysicalDamagePct),
        (Stat.AttackSpeedPlusPctWhilePhasing, Stat.AttackSpeedPlusPct),
        (Stat.AvoidElementalAilmentsPctWhilePhasing, Stat.AvoidAllElementalStatusPct),
        (Stat.AvoidElementalDamageWhilePhasingPct, Stat.AvoidFireDamagePct),
        (Stat.AvoidProjectilesWhilePhasingPctChance, Stat.BaseAvoidProjectilesPctChance),
        (Stat.AvoidElementalDamageWhilePhasingPct, Stat.AvoidColdDamagePct),
        (Stat.AvoidElementalDamageWhilePhasingPct, Stat.AvoidLightningDamagePct),
    ];
    public static ReadOnlySpan<(uint Source, uint Target)> PhasingEquipment => PhasingEffects;

    // Equipment refresh replaces the dictionary. Cache its dependencies, never the wearer's current state.
    sealed class MinionGearConditions
    {
        public readonly GearEffect[] Effects;
        readonly GearCondition watch;
        readonly GearCondition phasingTriggers;
        readonly bool phaseOnLowLife;
        readonly bool hasPhasingEffects;

        public bool HasPhasingSource => phaseOnLowLife || phasingTriggers != GearCondition.None;

        public MinionGearConditions(IReadOnlyDictionary<uint, int> gear)
        {
            List<GearEffect>? relevant = null;
            foreach (var effect in ConditionalGearEffects)
            {
                if (gear.GetValueOrDefault(effect.Source) == 0) continue;
                (relevant ??= []).Add(effect);
                watch |= effect.When;
            }
            if (gear.GetValueOrDefault(Stat.DamageTakenPlusPctIfNotHitRecentlyFinal) != 0)
                watch |= GearCondition.BeenHit;
            if (gear.GetValueOrDefault(Stat.GainPhasingIfEnemyKilledRecently) > 0) phasingTriggers |= GearCondition.Killed;
            if (gear.GetValueOrDefault(Stat.PhasingIfBlockedRecently) > 0) phasingTriggers |= GearCondition.Blocked;
            phaseOnLowLife = gear.GetValueOrDefault(Stat.GainPhasingWhileYouHaveLowLife) > 0;
            foreach (var (source, target) in PhasingEffects)
            {
                if (gear.GetValueOrDefault(source) == 0) continue;
                (relevant ??= []).Add(new(GearCondition.Phasing, source, target));
                hasPhasingEffects = true;
            }
            if (hasPhasingEffects && HasPhasingSource)
                watch |= GearCondition.Phasing | phasingTriggers;
            Effects = relevant?.ToArray() ?? [];
        }

        GearCondition EffectiveWatch(MinionGearConditions? other) =>
            hasPhasingEffects && other is { HasPhasingSource: true }
                ? watch | GearCondition.Phasing | other.phasingTriggers
                : watch;

        public bool Needs(GearCondition kind, MinionGearConditions? other = null) =>
            (EffectiveWatch(other) & kind) != 0;

        // Hash the two halves separately so simultaneous changes in bits n and n+32 cannot cancel.
        public void AddToHash(ref HashCode hash, Player player, GolemState.Golem fighter, double now,
            MinionGearConditions? other = null)
        {
            ulong bits = (ulong)Read(player, fighter, now, other);
            hash.Add(unchecked((uint)bits));
            hash.Add((uint)(bits >> 32));
        }

        public GearCondition Read(Player player, GolemState.Golem fighter, double now, MinionGearConditions? other = null)
        {
            var m = fighter.Monster;
            var state = GearCondition.None;
            var effectiveWatch = EffectiveWatch(other);
            bool NeedsWatch(GearCondition kind) => (effectiveWatch & kind) != 0;
            if (NeedsWatch(GearCondition.Fortified) && GuardianFortified(player, fighter, now)) state |= GearCondition.Fortified;
            if (NeedsWatch(GearCondition.MaximumFortification) && m is not null)
            {
                int added = MonsterAddedMaxFortification(m);
                int maximum = FortificationState.Maximum(added);
                if (maximum > 0)
                {
                    var pos = m.Walk.Position(now);
                    var ally = MinionAllyFortificationLocked(player, fighter, pos, now);
                    int shared = MinionFortificationStacksLocked(player, fighter, pos, now);
                    int own = MinionFortification.TryGetValue(fighter, out var fort)
                        ? fort.Read(now, added, ally.KingmakerFortify, ally.ChampionFortification).Current : 0;
                    if (own >= maximum || shared >= maximum)
                        state |= GearCondition.MaximumFortification;
                }
            }
            if (NeedsWatch(GearCondition.LifeLeech) && MinionLifeLeeches.TryGetValue(fighter, out var leech) && leech.Timed.Active(now))
                state |= GearCondition.LifeLeech;
            if (NeedsWatch(GearCondition.ShieldLeech) && MinionShieldLeeching(fighter, now)) state |= GearCondition.ShieldLeech;
            if (m is not null)
            {
                if (NeedsWatch(GearCondition.LowLife) && MonsterOnLowLife(m)) state |= GearCondition.LowLife;
                if (NeedsWatch(GearCondition.FullLife) && MonsterOnFullLife(m)) state |= GearCondition.FullLife;
                if (NeedsWatch(GearCondition.Moving) && m.Walk.Moving(now)) state |= GearCondition.Moving;
                if (NeedsWatch(GearCondition.Bleeding) && m.Bleeds.BurningAt(now)) state |= GearCondition.Bleeding;
                if (NeedsWatch(GearCondition.Poisoned) && m.Poisons.Stacks(now) > 0) state |= GearCondition.Poisoned;
                if (NeedsWatch(GearCondition.Ignited) && m.Ignites.IgnitedAt(now)) state |= GearCondition.Ignited;
                if (NeedsWatch(GearCondition.Chilled) && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0) state |= GearCondition.Chilled;
                if (NeedsWatch(GearCondition.Frozen) && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0) state |= GearCondition.Frozen;
                if (NeedsWatch(GearCondition.Shocked) && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0) state |= GearCondition.Shocked;
                if (NeedsWatch(GearCondition.Cursed) && m.HasCurses && m.Curses.HasActive(now)) state |= GearCondition.Cursed;
            }
            if (NeedsWatch(GearCondition.Received | GearCondition.Inflicted | GearCondition.Offence | GearCondition.Kill
                    | GearCondition.Defence | GearCondition.PowerGain | GearCondition.FrenzyGain)
                && MinionItemEvents.TryGetValue(fighter, out var events))
            {
                void Check(GearCondition kind, string key)
                {
                    if (NeedsWatch(kind) && events.Happened(key, now)) state |= kind;
                }
                Check(GearCondition.PowerGain, StatConditions.GainedPowerCharge);
                Check(GearCondition.FrenzyGain, StatConditions.GainedFrenzyCharge);
                Check(GearCondition.BeenFrozen, StatConditions.BeenFrozen);
                Check(GearCondition.BeenShocked, StatConditions.BeenShocked);
                Check(GearCondition.BeenIgnited, StatConditions.BeenIgnited);
                Check(GearCondition.StunnedEnemy, StatConditions.StunnedEnemy);
                Check(GearCondition.FrozeEnemy, StatConditions.FrozeEnemy);
                Check(GearCondition.IgnitedEnemy, StatConditions.IgnitedEnemy);
                Check(GearCondition.Hit, StatConditions.HitEnemy);
                Check(GearCondition.Critical, StatConditions.Crit);
                Check(GearCondition.Critical8Seconds, StatConditions.Crit8Seconds);
                Check(GearCondition.Killed, StatConditions.KilledEnemy);
                Check(GearCondition.KilledCursed, StatConditions.KilledCursedEnemy);
                Check(GearCondition.BeenHit, StatConditions.BeenHit);
                Check(GearCondition.Blocked, StatConditions.Blocked);
                Check(GearCondition.BlockedSpell, StatConditions.BlockedSpell);
                Check(GearCondition.BlockedAttack, StatConditions.BlockedAttack);
                Check(GearCondition.TakenSavageHit, StatConditions.TakenSavageHit);
                Check(GearCondition.TakenSpellDamage, StatConditions.TakenSpellDamage);
                Check(GearCondition.TakenDamage, StatConditions.TakenDamage);
            }
            if (NeedsWatch(GearCondition.Phasing))
            {
                var triggers = phasingTriggers | (other?.phasingTriggers ?? GearCondition.None);
                bool lowLifePhasing = phaseOnLowLife || other?.phaseOnLowLife == true;
                if ((state & triggers) != 0 || lowLifePhasing && m is not null && MonsterOnLowLife(m))
                    state |= GearCondition.Phasing;
            }
            return state & effectiveWatch;
        }
    }

    static readonly RuleTable<IReadOnlyDictionary<uint, int>, MinionGearConditions> MinionGearDependencies = new();

    static MinionGearConditions? GearConditions(GolemState.Golem fighter) =>
        GearConditions(fighter.Gear);

    static MinionGearConditions? GearConditions(IReadOnlyDictionary<uint, int>? source) =>
        source is { Count: > 0 } ? MinionGearDependencies.GetValue(source, static gear => new(gear)) : null;

    static bool WatchesItemEvent(GolemState.Golem fighter, GearCondition kind)
    {
        var gear = GearConditions(fighter);
        var shield = GolemStat(fighter.Player, Stat.MinionsGetShieldStatsInsteadOfYou) != 0
            ? GearConditions(fighter.Monster?.Effects.Stats) : null;
        return gear?.Needs(kind, shield) == true || shield?.Needs(kind, gear) == true;
    }
}
