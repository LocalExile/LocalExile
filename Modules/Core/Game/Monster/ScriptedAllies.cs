using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static StunHit AllyStunModifiers(StunHit hit, MonsterModEffects effects, IReadOnlyDictionary<uint, int>? skill,
        bool fullLife, bool critical)
    {
        int Get(uint key) => ActorScale.Saturate((long)effects[key] + (skill?.GetValueOrDefault(key) ?? 0));
        if (Get(Stat.CannotStun) != 0) return hit with { Damage = 0 };
        long duration = (long)Get(Stat.BaseStunDurationPlusPct)
            + (fullLife ? Get(Stat.StunDurationPlusPctVsEnemiesThatAreOnFullLife) : 0)
            + (critical ? Get(Stat.StunDurationOnCriticalStrikePlusPct) : 0);
        return hit with
        {
            ThresholdReductionPct = Get(Stat.BaseStunThresholdReductionPlusPct),
            DurationPct = ActorScale.Saturate(duration),
            DoubleDurationChance = Get(Stat.ChanceToDoubleStunDurationPct),
            Guaranteed = hit.Damage > 0 && (Get(Stat.AlwaysStun) > 0 || fullLife && Get(Stat.AlwaysStunEnemiesThatAreOnFullLife) > 0),
            LifeGainedOnStun = Get(Stat.GainXLifeOnStun),
        };
    }

    static void RecoverCompanionOnStun(Player player, uint id, SpawnedMonster body, int gain, double now)
    {
        if (player.Companion is not { } active || !ReferenceEquals(active.Monster, body) || body.Dead || body.Life == 0
            || LifeRecovery.NonLeechBlocked(key => body.Effects[key])) return;
        uint cap = MonsterRecoveryCeiling(body, body.Life, body.MaxLife);
        if (body.Life >= cap) return;
        body.Life = (uint)Math.Min(cap, (long)body.Life + gain);
        if (body.Life == body.MaxLife && CompanionDefences.TryGetValue(active, out var defence))
            defence.Recovery.PoolsChanged(body, defence.Shield, now);
        player.Area.Life.Set(id, AreaLife.LifePool, body.Life);
    }

    public static TargetStateSnapshot AllyTargetSnapshot(Player player, SpawnedMonster? source,
        SpawnedMonster target, double now, bool projectile) =>
        TargetStateSnapshot.From(target, now, source?.ObjectId ?? 0,
            blinded: Blinded(player, target.ObjectId, now), burning: BurningTarget(player, target, now),
            nearby: projectile && source is not null
                && Dist(source.Walk.Position(now), target.Walk.Position(now)) <= TargetStateModifiers.NearbyProjectileCells) with
        {
            League = LeagueFor(player),
            AttackerHasLowerLifePercentage = source is { Life: > 0, MaxLife: > 0 } && target.MaxLife > 0
                && (ulong)source.Life * target.MaxLife < (ulong)target.Life * source.MaxLife,
        };

    /// <summary>A scripted ally's own hit, without owner skill, item, or minion scaling and on-hit triggers.</summary>
    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile = false) =>
        ScriptedAllyHitLocked(player, sourceId, source, targetId, target, attack, now, random, projectile,
            baseCritPermyriad: -1, penetration: default, out _);

    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile, out bool blocked) =>
        ScriptedAllyHitLocked(player, sourceId, source, targetId, target, attack, now, random, projectile,
            baseCritPermyriad: -1, penetration: default, out _, out blocked);

    /// <summary>Extended scripted ally hit supporting weapon/skill base critical strike chance, elemental/chaos
    /// penetration, Resolute Technique (unavoidable/non-crit), physical reduction bypass, and ailment suppression.
    /// <paramref name="hitCode"/> is the hit's largest damage component, for its hit packet's particles.</summary>
    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile,
        int baseCritPermyriad, Penetration.PerType penetration, out byte hitCode, bool cannotCrit = false,
        bool ignoreEvasion = false, bool ignorePhysicalReduction = false, bool cannotInflictAilments = false) =>
        ScriptedAllyHitLocked(player, sourceId, source, targetId, target, attack, now, random, projectile,
            baseCritPermyriad, penetration, out hitCode, out _, cannotCrit, ignoreEvasion, ignorePhysicalReduction, cannotInflictAilments);

    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile,
        int baseCritPermyriad, Penetration.PerType penetration, out byte hitCode, out bool blocked, bool cannotCrit = false,
        bool ignoreEvasion = false, bool ignorePhysicalReduction = false, bool cannotInflictAilments = false,
        MonsterIgnites.Settings ignite = default, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        MonsterIgnites.Settings bleed = default, MonsterPoisons.Settings poison = default,
        Action<DamagePacket, int>? onAttackHit = null, Action? onKill = null, int powerChargeOnRareHit = 0) =>
        ScriptedAllyHitLocked(player, sourceId, source, targetId, target, attack, now, random, projectile,
            baseCritPermyriad, penetration, out hitCode, out blocked, null, cannotCrit, ignoreEvasion,
            ignorePhysicalReduction, cannotInflictAilments, ignite, weaponLocal, bleed, poison, onAttackHit, onKill, powerChargeOnRareHit);

    // The frame snapshot remains shared. Only this contact and its callbacks see the skill's extra stats.
    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile,
        int baseCritPermyriad, Penetration.PerType penetration, out byte hitCode, out bool blocked, MonsterModEffects? hitEffects,
        bool cannotCrit = false,
        bool ignoreEvasion = false, bool ignorePhysicalReduction = false, bool cannotInflictAilments = false,
        MonsterIgnites.Settings ignite = default, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        MonsterIgnites.Settings bleed = default, MonsterPoisons.Settings poison = default,
        Action<DamagePacket, int>? onAttackHit = null, Action? onKill = null, int powerChargeOnRareHit = 0,
        IReadOnlyDictionary<uint, int>? skillStats = null, bool offHand = false) =>
        ScriptedAllyHitLocked(player, sourceId, source, targetId, target, attack, now, random, projectile,
            baseCritPermyriad, penetration, out hitCode, out blocked, hitEffects, null, null, onDamage: null, cannotCrit, ignoreEvasion,
            ignorePhysicalReduction, cannotInflictAilments, ignite, weaponLocal, bleed, poison, onAttackHit, onKill,
            powerChargeOnRareHit, skillStats, offHand);

    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile,
        int baseCritPermyriad, Penetration.PerType penetration, out byte hitCode, out bool blocked, MonsterModEffects? hitEffects,
        Action? onNewChill, Action? onCriticalHit,
        bool cannotCrit = false,
        bool ignoreEvasion = false, bool ignorePhysicalReduction = false, bool cannotInflictAilments = false,
        MonsterIgnites.Settings ignite = default, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        MonsterIgnites.Settings bleed = default, MonsterPoisons.Settings poison = default,
        Action<DamagePacket, int>? onAttackHit = null, Action? onKill = null, int powerChargeOnRareHit = 0,
        IReadOnlyDictionary<uint, int>? skillStats = null, bool offHand = false) =>
        ScriptedAllyHitLocked(player, sourceId, source, targetId, target, attack, now, random, projectile,
            baseCritPermyriad, penetration, out hitCode, out blocked, hitEffects, onNewChill, onCriticalHit, onDamage: null,
            cannotCrit, ignoreEvasion, ignorePhysicalReduction, cannotInflictAilments, ignite, weaponLocal, bleed, poison,
            onAttackHit, onKill, powerChargeOnRareHit, skillStats, offHand);

    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile,
        int baseCritPermyriad, Penetration.PerType penetration, out byte hitCode, out bool blocked, MonsterModEffects? hitEffects,
        Action? onNewChill, Action? onCriticalHit, Action<DamagePacket, int, bool>? onDamage,
        bool cannotCrit = false,
        bool ignoreEvasion = false, bool ignorePhysicalReduction = false, bool cannotInflictAilments = false,
        MonsterIgnites.Settings ignite = default, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        MonsterIgnites.Settings bleed = default, MonsterPoisons.Settings poison = default,
        Action<DamagePacket, int>? onAttackHit = null, Action? onKill = null, int powerChargeOnRareHit = 0,
        IReadOnlyDictionary<uint, int>? skillStats = null, bool offHand = false, double ailmentScale = 1) =>
        ScriptedAllyHitLocked(player, sourceId, source, targetId, target, attack, now, random, projectile,
            baseCritPermyriad, penetration, false, out hitCode, out blocked, hitEffects, onNewChill, onCriticalHit, onDamage,
            cannotCrit, ignoreEvasion, ignorePhysicalReduction, cannotInflictAilments,
            ignite, weaponLocal, bleed, poison, onAttackHit, onKill, powerChargeOnRareHit, skillStats, offHand, ailmentScale);

    public static bool ScriptedAllyHitLocked(Player player, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, MonsterAttack attack, double now, Random random, bool projectile,
        int baseCritPermyriad, Penetration.PerType penetration, bool overrideBaseCritAsFinal, out byte hitCode, out bool blocked, MonsterModEffects? hitEffects,
        Action? onNewChill, Action? onCriticalHit, Action<DamagePacket, int, bool>? onDamage,
        bool cannotCrit = false,
        bool ignoreEvasion = false, bool ignorePhysicalReduction = false, bool cannotInflictAilments = false,
        MonsterIgnites.Settings ignite = default, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        MonsterIgnites.Settings bleed = default, MonsterPoisons.Settings poison = default,
        Action<DamagePacket, int>? onAttackHit = null, Action? onKill = null, int powerChargeOnRareHit = 0,
        IReadOnlyDictionary<uint, int>? skillStats = null, bool offHand = false, double ailmentScale = 1)
    {
        hitCode = 0;
        blocked = false;
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || source.Dead || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(sourceId), source)
            || !MinionMayTarget(target)
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(targetId), target)) return false;
        bool melee = MonsterAttackIsMelee(attack);
        if (melee && !projectile && !MonsterFlight.IsMeleeReachable(target)) return false;
        var effects = hitEffects ?? source.Effects;
        if (projectile && MonsterAvoidsProjectile(target, random)) return false;
        bool attackHit = !attack.Spell && !attack.Secondary;
        if (attackHit && target.Effects[Stat.AttacksNeverHitYou] != 0) return false;
        if (attackHit && !ignoreEvasion && !TargetCannotEvade(target.Effects.Stats)
            && !AttackAccuracyProfile.AlwaysHits(effects.Stats, skillStats, weaponLocal))
        {
            int accuracy = effects.Accuracy(Monsters.BaseAccuracy(source.Level) ?? 0);
            if (hitEffects is not null)
            {
                // Contact can be later than release. Use this ally's position and mark,
                // never the summoner's location or the target chosen at release.
                ignoreEvasion = weaponLocal?.GetValueOrDefault(Stat.LocalAlwaysHitBurningEnemies) is > 0 && BurningTarget(player, target, now)
                    || effects[Stat.HitsCannotBeEvadedVsBlindedEnemies] != 0 && Blinded(player, targetId, now);
                int close = effects[Stat.AccuracyRatingPlusPctFinalVsEnemiesInCloseRangeFromMastery];
                int unique = effects[Stat.AccuracyRatingPlusPctFinalVsUniqueEnemiesFromMastery];
                int marked = TargetStateModifiers.MarkedAccuracyMorePct(effects.Stats, skillStats);
                if (!ignoreEvasion && (close != 0 || unique != 0 || marked != 0))
                    accuracy = TargetAccuracy.AgainstTarget(accuracy, unique, close, target.Rarity == MonsterRarity.Unique,
                        close != 0 && TargetAccuracy.InCloseRange(Dist(source.Walk.Position(now), target.Walk.Position(now))),
                        marked != 0 && target.HasCurses && target.Curses.HasMark(sourceId, now) ? marked : 0);
            }
            if (!ignoreEvasion && !DamageModel.Hits(MonsterAdditionalEvasion(target, DamageModel.AccuracyHitChance(
                UnderBlind(player, targetId, EnemyEvasionAt(target, target.Effects, Monsters.BaseEvasion(target.Level) ?? 0, now)),
                accuracy)), random.Next(100))) return false;
        }
        bool cannotBlockOrSuppress = attack.CannotBeBlockedDodgedOrSuppressed
            || TargetStateModifiers.CannotBeBlockedOrSuppressed(target, now, sourceId, effects.Stats, skillStats);
        blocked = !attack.Secondary && !cannotBlockOrSuppress
            && MonsterBlocks(target, random, attack.Spell, now, skillStats, effects.Stats, projectile, sourceId);
        bool noDamageNotLowLife = player.Companion?.EntityId == sourceId
            && effects[Stat.DealNoDamageWhenNotOnLowLife] != 0 && !MonsterOnLowLife(source);
        if (noDamageNotLowLife)
        {
            if (blocked) return false;
            return true;
        }
        int crit = baseCritPermyriad >= 0 ? baseCritPermyriad
            : attack.Effect is int effect && attack.Spell ? SkillsFor(player).SpellCritChance(effect, source.Level) ?? 0
            : MonsterBaseCritChancePermyriad;
        int increasedCrit = 0, extraMultiplier = 0, additionalCritical = 0;
        double moreCrit = 1;
        bool forceCritical = false;
        if (hitEffects is not null && !cannotCrit && !target.Effects.CannotBeCrit)
        {
            var stats = effects.Stats;
            bool HasCritStat(uint key) => effects[key] != 0 || (skillStats?.GetValueOrDefault(key) ?? 0) != 0;
            additionalCritical = ActorScale.Saturate((long)BrittleCriticalChance(target, now)
                + HitCurseStat(target, Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf, now));
            extraMultiplier = HitCurseStat(target, Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf, now);
            if (!attack.Spell && !attack.Secondary
                && weaponLocal?.GetValueOrDefault(Stat.HitsHaveCriticalStrikeMultiplerPlusPerMonsterPower) is int perPower and not 0)
                extraMultiplier = ActorScale.Saturate((long)extraMultiplier + (long)perPower * WarcryPower(target.Rarity));
            long targetCritInc = IcicleMineCriticalChance(target, now);
            int vsBlinded = ActorScale.Saturate((long)effects[VsBlindedCriticalStat] + (skillStats?.GetValueOrDefault(VsBlindedCriticalStat) ?? 0));
            if (vsBlinded != 0 && Blinded(player, targetId, now)) targetCritInc += vsBlinded;
            int vsPoisoned = ActorScale.Saturate((long)effects[Stat.CriticalStrikeChancePlusPctVsPoisonedEnemies]
                + (skillStats?.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctVsPoisonedEnemies) ?? 0));
            if (vsPoisoned != 0 && target.Poisons.Stacks(now) > 0) targetCritInc += vsPoisoned;
            forceCritical = AlwaysCritShockedTarget(target, stats, skillStats, now);
            // MonsterModHitAgainstTarget applies the ordinary full-life increase once.
            if (TargetStateModifiers.HasAnyCriticalModifier(stats, skillStats, attack.Spell, melee, includeFullLifeIncrease: false)
                || HasCritStat(Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies)
                || HasCritStat(Stat.CriticalStrikeMultiplierPlusVsBurningEnemies)
                || HasCritStat(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesOnLowLife)
                || HasCritStat(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesNotOnLowLife)
                || MaimCriticalChanceMore(target, now) != 0)
            {
                var state = TargetStateSnapshot.From(target, now, sourceId,
                    burning: HasCritStat(Stat.CriticalStrikeMultiplierPlusVsBurningEnemies) && BurningTarget(player, target, now),
                    onConsecratedGround: EnemyOnConsecratedGround(player, targetId)) with { League = LeagueFor(player) };
                var bonus = TargetStateModifiers.Evaluate(in state,
                    new TargetStateContext(Spell: attack.Spell, Secondary: attack.Secondary, Melee: melee),
                    stats, skillStats, weaponLocal, includeFullLifeCritIncrease: false);
                crit = ActorScale.Saturate(Math.Max(0L, crit + bonus.BaseCritPermyriad));
                targetCritInc += bonus.CritChanceIncreased;
                extraMultiplier = ActorScale.Saturate((long)extraMultiplier + bonus.CritMultiplierPlus);
                moreCrit = bonus.CritChanceMoreFactor;
            }
            increasedCrit = ActorScale.Saturate(targetCritInc);
        }
        var baseHit = FriendlyHitAgainst(source, attack, target, now);
        HitRollModifiers rolls = default;
        HitRollModifiers.PreCriticalLightningRoll lightningLuck = default;
        long criticalDouble = 0;
        DamagePacket rolledBase;
        if (hitEffects is not null)
        {
            // Support stats are already in this contact's snapshot. Pass skill-only values
            // to ForSkill without re-adding stats HitRollModifiers.From already read from effects.
            int SkillOnly(uint key) => key is Stat.ChanceToDealDoubleDamagePctPer10Intelligence
                or Stat.AlwaysDealDoubleDamage
                ? ActorScale.Saturate((long)effects[key] + (skillStats?.GetValueOrDefault(key) ?? 0))
                : skillStats?.GetValueOrDefault(key) ?? 0;
            int skill = attack.Effect ?? -1;
            rolls = (HitRollModifiers.From(key => effects[key]) with { EnfeebleDamageMorePct = 0, DebilitateDamagePct = 0 })
                .ForSkill(SkillOnly, attack.Spell, intelligence: effects[Stat.Intelligence],
                    elementalSkill: IsElementalSkill(player, skill), effectId: SkillsFor(player).EffectId(skill),
                    area: attack.AreaRadius > 0 || skill >= 0 && SkillsFor(player).IsArea(skill))
                .ForWeapon(weaponLocal).Against(target, now);
            rolls = WithAilmentDoubleDamage(rolls, sourceId, target, now, effects.Stats);
            rolls = WithIntimidatingCryExert(rolls, attack.IntimidatingExert);
            criticalDouble = HitRollModifiers.CriticalDoubleDamageOf(effects.Stats, skillStats);
            rolledBase = rolls.RollBeforeCritical(baseHit, random, criticalDouble, out lightningLuck);
        }
        else
        {
            int extraRolls = effects[Stat.BaseExtraDamageRolls];
            int lightningExtraRolls = effects[Stat.ExtraDamageRollsWithLightningDamage];
            rolledBase = extraRolls != 0 || lightningExtraRolls != 0
                ? new HitRollModifiers { DamageExtraRolls = extraRolls, LightningExtraRolls = lightningExtraRolls }.RollBeforeDamageMultiplier(baseHit, random)
                : baseHit.Roll(random);
        }
        var rolled = MonsterModHitAgainstTarget(source, rolledBase, target.Life, target.MaxLife, random, out bool critical,
            () => effects[Stat.NoCriticalStrikeMultiplier] != 0
                || effects[Stat.CriticalStrikeMultiplierIs100] != 0
                || effects[Stat.VirtualCriticalStrikesDealNoExtraDamage] != 0
                || target.Effects.NoExtraCriticalDamage
                ? 100 : target.Effects[Stat.BaseSelfCriticalStrikeMultiplierMinusPct],
            now: now, cannotCrit: cannotCrit || target.Effects.CannotBeCrit, additionalCritical: additionalCritical,
            extraCriticalMultiplier: extraMultiplier == 0 ? null : () => extraMultiplier,
            baseCritPermyriad: crit, increasedCriticalAgainstTarget: increasedCrit, damageSuppressed: MonsterDamageSuppressed(source, now),
            forceCritical: forceCritical, hitEffects: effects, criticalMore: moreCrit,
            overrideBaseCritAsFinal: overrideBaseCritAsFinal);
        if (hitEffects is not null)
        {
            rolled = rolls.CompleteCriticalMultiplier(rolled, random, critical, criticalDouble, lightningLuck);
            rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, effects.Stats);
        }
        else
            rolled = default(HitRollModifiers).ForWeapon(weaponLocal).Against(target, now).ApplyDamageMultiplier(rolled, random);
        var flame = source.IsAlliedCompanion && !attack.Spell && !attack.Secondary
            ? AddHallowingFlameDamageLocked(player, target, ref rolled, now, isMinion: true) : null;
        if (player.Companion?.EntityId == sourceId) rolled = rolled.Scale(MinionNecromancerCorpseDamage(effects));
        rolled = LimitMonsterHitTypes(rolled, attack, effects, skillStats, hitEffects is null ? null : offHand);
        DamagePacket mitigated;
        int damage;
        HitTakenRules taken;
        if (hitEffects is not null)
        {
            var mods = HitResistMods(effects.Stats, skillStats, weaponLocal);
            if (ignorePhysicalReduction) mods = mods with { IgnorePhysicalReduction = true };
            bool invertElemental = (attackHit && offHand && OffHandInvertsElementalResistance(AttackHand.Off, effects.Stats))
                || rolls.InvertsResistance(random);
            (damage, _, mitigated, taken) = ResolveMonsterHit(target, rolled, critical, attackHit, now, mods,
                penetration, invertElemental, random, spell: attack.Spell, trapOrMine: attack.IsPlacedDeviceHit,
                overwhelmPhysicalReduction: TargetStateModifiers.OverwhelmPhysicalPct(effects.Stats, skillStats, weaponLocal, attackHit),
                cannotSuppress: cannotBlockOrSuppress || effects[Stat.YourSpellsCannotBeSuppressed] != 0
                    || (skillStats?.GetValueOrDefault(Stat.YourSpellsCannotBeSuppressed) ?? 0) != 0);
        }
        else
        {
            mitigated = MitigateMonsterHit(target, rolled, now, penetration);
            damage = MonsterTakesMitigatedCore(target, mitigated, attack.Spell, now, 0, ignorePhysicalReduction, random,
                cannotSuppress: cannotBlockOrSuppress || effects[Stat.YourSpellsCannotBeSuppressed] != 0
                    || (skillStats?.GetValueOrDefault(Stat.YourSpellsCannotBeSuppressed) ?? 0) != 0);
            taken = new(0, 0, ignorePhysicalReduction);
        }
        hitCode = HitCode(mitigated);
        double physShare = rolled[DamageType.Physical].Min / Math.Max(1, rolled.MinTotal);
        double stunning = attack.Secondary || attack.CannotStun || effects[Stat.CannotStun] != 0
            || critical && mitigated[DamageType.Cold].Min > 0
            ? 0 : HitReaction.StunningDamage(damage, physShare, melee);
        int threshold = effects[Stat.BaseStunThresholdReductionPlusPct];
        bool companionHit = player.Companion?.EntityId == sourceId && ReferenceEquals(player.Companion.Monster, source);
        if (!companionHit && source.IsAlliedCompanion && !attack.Spell && !attack.Secondary)
            threshold = ActorScale.Saturate((long)threshold + (skillStats?.GetValueOrDefault(Stat.BaseStunThresholdReductionPlusPct) ?? 0));
        var stun = new StunHit(stunning, threshold,
            effects[Stat.BaseStunDurationPlusPct], Melee: melee)
        {
            MonsterAttacker = true,
            HasEnergyShield = MonsterEnergyShieldOf(target).Current > 0,
        };
        if (companionHit)
            stun = AllyStunModifiers(stun, effects, skillStats, MonsterLifeIsFull(target, target.Life), critical);
        stun = stun with { ThresholdReductionPct =
            ActorScale.Saturate((long)stun.ThresholdReductionPct + attack.StunThresholdReductionPct) };
        if (blocked)
        {
            TryBlockedMonsterFlinchLocked(player, targetId, target, stun, now, random);
            if (MonsterBlockedDamagePct(target) is > 0 and var pct)
                ApplyMonsterBlockedDamageLocked(player, target, pct, damage,
                    MonsterHitChaosDamage(target, mitigated, attack.Spell, now, damage, taken),
                    now, allyAt: source.Walk.Position(now), byMinion: true,
                    onAccepted: flame is null ? null : () => ConsumeHallowingFlameLocked(player, target, flame, now));
            return false;
        }
        var cull = player.Companion?.EntityId == sourceId
            ? Cull.Of(effects.Stats, skillStats, critical, attack.Spell, weaponHit: !attack.Spell && !attack.Secondary)
            : default;
        bool cannotKillUnfrozen = effects[Stat.HitsCanOnlyKillFrozenEnemies] != 0
            && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) <= 0;
        if (cannotKillUnfrozen) cull = cull with { CannotKill = true };
        int chaosDamage = MonsterHitChaosDamage(target, mitigated, attack.Spell, now, damage, taken);
        ImpaleContact? impale = player.Companion?.EntityId == sourceId && target.Impale.Stacks > 0
            ? new(0, now, default, random) : null;
        if (source.IsAlliedCompanion && attack.Effect == 12226
            && source.BuffStats?.GetValueOrDefault(Stat.VaalCleaveExecutionerDamageAgainstEnemiesOnLowLifePlusPct) is > 0)
            cull = cull with { Threshold = Math.Max(cull.Threshold, 10) };
        // Equipment and supports are already in hit effects. Native skill stats are separate.
        int Raw(uint key) => ActorScale.Saturate((long)effects[key] + (skillStats?.GetValueOrDefault(key) ?? 0));
        bool fullLifeBeforeHit = MonsterLifeIsFull(target, target.Life);
        bool cursedBeforeHit = target.HasCurses && target.Curses.HasActive(now);
        var conditions = MinionAilmentConditions(player, target, now, !attack.Spell && !attack.Secondary,
            attack.Spell && !attack.Secondary, critical, fullLifeBeforeHit, chaosDamage, Raw, weaponLocal);
        // The hit's own bleed must not enable the poison's bleeding-target modifiers.
        if (poison.TargetConditions is not null)
            poison = poison.ForTarget(target.Poisons.Stacks(now) == 0, target.Bleeds.IgnitedAt(now));
        if (ApplyMonsterHitCoreLocked(player, target, damage, rampageSource: null, playerStats: null,
            allyAt: source.Walk.Position(now), cull: cull, cullPlayer: null, chaosDamage: chaosDamage,
            impale: impale) is not { } hit) return false;
        if (flame is not null) ConsumeHallowingFlameLocked(player, target, flame, now);
        if (damage > 0) onDamage?.Invoke(mitigated, damage, critical);
        if (player.Companion?.EntityId == sourceId)
        {
            if (companionHit && stun.Damage > 0 && !source.Dead && source.Life > 0)
            {
                int gain = stun.LifeGainedOnStun;
                stun = stun with { OnStun = () =>
                {
                    if (CompanionEvents.TryGetValue(source, out var recent)) recent.Record(StatConditions.StunnedEnemy, now);
                    CompanionCharges.Stunned(player, sourceId, source, effects, skillStats, melee && !projectile, random, now);
                    if (gain > 0) RecoverCompanionOnStun(player, sourceId, source, gain, now);
                } };
            }
            if (!attack.Spell && !attack.Secondary)
                StealMonsterChargesOnHitLocked(player, target, now,
                    effects[Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct], random, ally: source);
            var at = source.Walk.Position(now);
            AllyGrantsNearbyChargesLocked(player, sourceId, effects, at, now, random, kill: false, mercenary: true);
            if (hit.Life == 0)
                AllyGrantsNearbyChargesLocked(player, sourceId, effects, at, now, random, kill: true, mercenary: true);
        }
        if (critical) onCriticalHit?.Invoke();
        if (damage > 0 && !attack.Spell && !attack.Secondary)
        {
            onAttackHit?.Invoke(mitigated, damage);
            if (source.IsAlliedCompanion)
                EnemyFortifyOnHitLocked(player, sourceId, source, attack, rolled, AilmentThresholdOf(target), target.Rarity, now);
            if (powerChargeOnRareHit > 0 && hit.Life > 0 && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                && RandomRolls.Chance(powerChargeOnRareHit, 100, random))
                GrantMonsterChargeLocked(player.Area, sourceId, source, ChargeType.Power, now, count: 1, allowFriendly: true);
        }
        if (damage > 0 && hit.Life > 0)
        {
            int Contact(uint key) => conditions.Adjust(key,
                ActorScale.Saturate((long)Raw(key) + (weaponLocal?.GetValueOrDefault(key) ?? 0)));
            ExposureOnHitLocked(target, Contact, mitigated, now, random, null, recordPlayerEvent: false);
            AllyHitDebuffsLocked(player, targetId, target, attack, critical, fullLifeBeforeHit, now, Contact, random, sourceId);
        }
        if (damage > 0 && hit.Life > 0 && source.IsAlliedCompanion && attack.CorruptedBlood is { } blood && CanInflictAreaCorruptedBlood(target)
            && !RandomRolls.Chance(target.Effects[Stat.AvoidCorruptedBloodPctChance], 100, random))
        {
            double dps = blood.PhysicalPerMinute / 60d
                + rolled.AverageTotal * blood.AverageHitPercentPerMinute / 6000d;
            if (dps > 0)
                ApplyMonsterCorruptedBloodLocked(player, targetId, target, attack.SkillId, blood.Stacks,
                    dps, blood.Seconds, now, default, sourceId);
        }
        if (damage > 0 && player.Companion is { } companion && companion.EntityId == sourceId)
            CompanionMapThornsOnHitLocked(player, companion, targetId, target, rolled, critical, now);
        if (hit.StageStarts)
        {
            CommitBossStage(player, targetId, target, now);
            hit = hit with { StageStarts = false };
        }
        if (hit.Life > 0 && target.Hostile && player.Companion?.EntityId == sourceId)
            ItemHexesOnHitLocked(player, target, effects.Stats, now, casterId: sourceId);
        if (damage > 0 && !cannotInflictAilments && source.IsAlliedCompanion && attack.Effect is int pestilent
            && skillStats?.GetValueOrDefault(Stat.MambaStrikeDealPctOfAllPoisonTotalDamagePerMinute) is > 0)
            MarkPestilentStrike(player, targetId, target, pestilent, skillStats, effects.Stats, now, sourceId);
        if (hit.Life == 0 && target.Hostile)
        {
            onKill?.Invoke();
            if (player.Companion?.EntityId == sourceId && effects[Stat.ShockXNearbyEnemiesFor2SOnKillingShockedEnemy] != 0)
                SpreadShockOnKillLocked(player, target, now, ownAilment: false);
        }
        bool destroyCorpse = hit.Life == 0 && player.Companion?.EntityId == sourceId
            && effects[Stat.IgnitedEnemiesExplodeOnKill] != 0 && target.Ignites.IgnitedAt(now);
        CommitMinionHitLocked(player, targetId, target, hit, damage, now, source.Label, stun: stun, source: source,
            slayer: sourceId, destroyCorpse: destroyCorpse);
        if (hit.Life == 0 && target.Hostile && player.Companion?.EntityId == sourceId
            && RandomRolls.Chance(effects[Stat.ExplodeEnemiesFor25PctLifeAsChaosOnKillChancePct], 100, random))
            ResolveOwnedKillExplosionLocked(player, targetId, target, source, now, DamageType.Chaos, 25,
                ChaosExplosionAo, "mercenary chaos kill explosion", KillExplosionRadius);
        if (!target.Dead && damage > 0 && !cannotInflictAilments)
        {
            if (conditions.ElementalChance != 0)
                ignite = ignite with { Chance = ActorScale.Saturate((long)ignite.Chance + conditions.ElementalChance) };
            if (ignite.Seconds > 0 && ignite.CanIgnite(rolled)
                && IgniteOnHitLocked(player, targetId, target, ignite with { KillCreditOnly = true }, critical, now,
                    default, out _, playerIgnite: false, ailmentOwned: false) is not null
                && player.Companion?.EntityId == sourceId)
            {
                if (CompanionEvents.TryGetValue(source, out var recent)) recent.Record(StatConditions.IgnitedEnemy, now);
                ApplyPolaricAshOnIgniteLocked(target, now,
                    effects[Stat.LocalLeftRingSlotCoverInAshForXSecondsWhenIgnitingEnemy]);
            }
            if (bleed.Seconds > 0 && rolled[DamageType.Physical].Min > 0)
            {
                var hitBleed = (conditions.BleedChance == 0 ? bleed : bleed with
                {
                    Chance = ActorScale.Saturate((long)bleed.Chance + conditions.BleedChance),
                    CriticalChance = ActorScale.Saturate((long)bleed.CriticalChance + conditions.BleedChance),
                }) with { KillCreditOnly = true };
                BleedOnHitLocked(player, targetId, target, hitBleed, critical, now, reflect: false,
                    playerOwned: false, physicalHit: true, attackHit: true, spreadOwner: player);
            }
            if (poison.Seconds > 0)
                TryPoisonOnHitLocked(player, target, rolled, attack.Spell && !attack.Secondary, critical,
                    effects.Stats, skillStats, poison, now, random, default, out _, out _, playerOwned: false,
                    cursedBeforeHit: cursedBeforeHit, elementalSkillChance: 0, ownHit: false, scriptedAlly: true, targetId: targetId);
            bool mayNotify = onNewChill is not null && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) <= 0;
            var ailmentDamage = ailmentScale == 1 ? mitigated : mitigated.Scale(ailmentScale);
            int AilmentStat(uint key) => conditions.Adjust(key, PanelStats.Of(key, Raw));
            var elementalAilments = target.Ailments.Inflict(ailmentDamage, critical, AilmentThresholdOf(target), now,
                AilmentStat, name => target.Effects[name], random);
            AlternateAilmentsOnHitLocked(target, ailmentDamage, critical, now, AilmentStat, random,
                attack: !attack.Spell && !attack.Secondary, source: sourceId);
            if (elementalAilments.Count > 0 && CompanionEvents.TryGetValue(source, out var events))
                foreach (var ailment in elementalAilments)
                {
                    if (ailment.Kind == MonsterElementalAilments.Kind.Freeze) events.Record(StatConditions.FrozeEnemy, now);
                    if (ailment.Kind == MonsterElementalAilments.Kind.Shock) events.Record(StatConditions.ShockedEnemy, now);
                }
            if (mayNotify && elementalAilments.Any(effect => effect.Kind == MonsterElementalAilments.Kind.Chill)) onNewChill!();
            if (effects[Stat.EnemiesShockedByYourHitsAreDebilitated] != 0)
                foreach (var ailment in elementalAilments)
                    if (ailment.Kind == MonsterElementalAilments.Kind.Shock)
                        ApplyDebilitateLocked(player, targetId, target, now, ailment.Until - now, sourceId);
            if (player.Companion?.EntityId == sourceId
                && elementalAilments.Any(effect => effect.Kind == MonsterElementalAilments.Kind.Freeze))
                ApplyPolaricFrostOnFreezeLocked(target, now,
                    effects[Stat.LocalRightRingSlotCoverInFrostForXSecondsWhenFreezingEnemy]);
        }
        return true;
    }

    static void AllyHitDebuffsLocked(Player player, uint id, SpawnedMonster target, MonsterAttack attack, bool critical,
        bool wasFull, double now, Func<uint, int> get, Random random, uint sourceId)
    {
        // Secondary hits can trigger global modifiers, but are neither attacks nor spells.
        int Contact(uint key) => attack.Secondary && key is Stat.AttacksIntimidateOnHitPct or Stat.LocalChanceToIntimidateOnHitPct
            or Stat.AttacksInflictUnnerveOnCrit or Stat.LocalMaimOnHit or Stat.CauseMaimOnCriticalStrikeAttack
            or Stat.LocalMaimOnHitPct or Stat.MaimOnCritPctWithAttacks or Stat.MaimOnHitPctVsPoisonedEnemies
            or Stat.AttacksChanceToBlindOnHitPct or Stat.LocalChanceToBlindOnHitPct or Stat.AttackChanceToBlindOnHitPctVsBleedingEnemies
            ? 0 : get(key);
        bool spell = attack.Spell && !attack.Secondary;
        HitDebuffsOnHitLocked(target, Contact, spell, critical, now, random, wasFull);
        WitherOnHitLocked(target, key => wasFull && key == Stat.CanOnlyInflictWitherAgainstFullLifeEnemies ? 0 : get(key),
            now, random, sourceId);
        var blind = BlindHitInput.Capture(Contact);
        int chilled = get(Stat.BlindChilledEnemiesOnHitPct);
        if (chilled != 0 && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
            blind = blind with { GlobalChance = blind.GlobalChance + chilled };
        blind = blind with { AttackChance = blind.AttackChance + Contact(Stat.LocalChanceToBlindOnHitPct) };
        InflictMonsterBlind(player, id, target, now, blind, spell, critical, random, ownerStats: null);
    }

    /// <summary>Applies a scripted ally's hex or mark onto a hostile monster using the standard curse pipeline.</summary>
    public static bool ScriptedAllyApplyCurseLocked(Player player, uint casterId, SpawnedMonster target, ushort skillId,
        string curseEffect, IReadOnlyDictionary<uint, int> curseStats, double now,
        IReadOnlyDictionary<uint, int> casterStats, bool aura = false) =>
        ApplyCurseDataLocked(player, target, skillId, curseEffect, curseStats, now, aura, casterStats, casterId: casterId);

    /// <summary>Removes a scripted ally's aura hex from a hostile monster when it leaves range or the ally ends.</summary>
    public static void ScriptedAllyRemoveCurseLocked(Player player, uint casterId, SpawnedMonster target,
        string curseEffect, double now)
    {
        if (!target.HasCurses || !target.Curses.All.ContainsKey((casterId, curseEffect))) return;
        target.Curses.Remove(casterId, curseEffect, now);
        bool activeTarget = ReferenceEquals(player.Area.Monsters.GetValueOrDefault(target.ObjectId), target);
        if (target.Curses.Presented.Remove((casterId, curseEffect), out var old) && activeTarget)
            player.Area.Buffs.Clear(target.ObjectId, old.Row, old.BuffCaster, tag: old.Buff);
        if (!activeTarget) return;
        target.PresentationChanged?.Invoke();
        ReleaseEndedDoomBlastsLocked(player, target, now);
    }

    /// <summary>Shared hostile contacts include the player's ordinary hit defences and owned fighters.</summary>
    public static Task ScriptedEnemyContact(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, Func<bool> current, double minionFactor = 1) =>
        ArenaHazards.Hit(player, id, source, attack, inside, current, minionFactor);
}
