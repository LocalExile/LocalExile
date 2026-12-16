using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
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
        Action<DamagePacket, int>? onAttackHit = null, Action? onKill = null, int powerChargeOnRareHit = 0, Action? onNewChill = null, int criticalMultiplierBonus = 0, Action? onCriticalHit = null, int increasedCriticalChance = 0)
    {
        hitCode = 0;
        blocked = false;
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || source.Dead || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(sourceId), source)
            || !MinionMayTarget(target)
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(targetId), target)) return false;
        if (projectile && MonsterAvoidsProjectile(target, random)) return false;
        if (!attack.Spell && !ignoreEvasion && !DamageModel.Hits(MonsterAdditionalEvasion(target, DamageModel.AccuracyHitChance(
            UnderBlind(player, targetId, EnemyEvasionAt(target, target.Effects, Monsters.BaseEvasion(target.Level) ?? 0, now)),
            source.Effects.Accuracy(Monsters.BaseAccuracy(source.Level) ?? 0))), random.Next(100))) return false;
        blocked = !attack.Secondary && MonsterBlocks(target, random, attack.Spell);
        bool noDamageNotLowLife = player.Companion?.EntityId == sourceId
            && source.Effects[Stat.DealNoDamageWhenNotOnLowLife] != 0 && !MonsterOnLowLife(source);
        if (noDamageNotLowLife)
        {
            if (blocked) return false;
            return true;
        }
        int crit = baseCritPermyriad >= 0 ? baseCritPermyriad
            : attack.Effect is int effect && attack.Spell ? SkillsFor(player).SpellCritChance(effect, source.Level) ?? 0
            : MonsterBaseCritChancePermyriad;
        var baseHit = FriendlyHitAgainst(source, attack, target, now);
        int lightningExtraRolls = source.Effects[Stat.ExtraDamageRollsWithLightningDamage];
        var rolledBase = lightningExtraRolls != 0
            ? new HitRollModifiers { LightningExtraRolls = lightningExtraRolls }.RollBeforeDamageMultiplier(baseHit, random)
            : baseHit.Roll(random);
        var rolled = MonsterModHitAgainstTarget(source, rolledBase, target.Life, target.MaxLife, random, out bool critical,
            () => source.Effects[Stat.NoCriticalStrikeMultiplier] != 0
                || source.Effects[Stat.CriticalStrikeMultiplierIs100] != 0
                || source.Effects[Stat.VirtualCriticalStrikesDealNoExtraDamage] != 0
                || target.Effects.NoExtraCriticalDamage
                ? 100 : target.Effects[Stat.BaseSelfCriticalStrikeMultiplierMinusPct],
            now: now, cannotCrit: cannotCrit || target.Effects.CannotBeCrit, baseCritPermyriad: crit,
            extraCriticalMultiplier: criticalMultiplierBonus == 0 ? null : () => criticalMultiplierBonus,
            additionalCritical: 0, increasedCriticalAgainstTarget: increasedCriticalChance,
            damageSuppressed: MonsterDamageSuppressed(source, now));
        if (critical && source.Effects[Stat.CriticalStrikesDealNoDamage] != 0) rolled = DamagePacket.Empty;
        rolled = default(HitRollModifiers).ForWeapon(weaponLocal).Against(target, now).ApplyDamageMultiplier(rolled, random);
        if (player.Companion?.EntityId == sourceId) rolled = rolled.Scale(MinionNecromancerCorpseDamage(source.Effects));
        var mitigated = MitigateMonsterHit(target, rolled, now, penetration);
        hitCode = HitCode(mitigated);
        int damage = MonsterTakesMitigated(target, mitigated, attack.Spell, now, ignorePhysicalReduction: ignorePhysicalReduction, random: random);
        bool melee = !attack.Spell && !attack.Ranged && !attack.Secondary;
        double physShare = rolled[DamageType.Physical].Min / Math.Max(1, rolled.MinTotal);
        double stunning = attack.Secondary || source.Effects[Stat.CannotStun] != 0 || critical && mitigated[DamageType.Cold].Min > 0
            ? 0 : HitReaction.StunningDamage(damage, physShare, melee);
        var stun = new StunHit(stunning, source.Effects[Stat.BaseStunThresholdReductionPlusPct],
            source.Effects[Stat.BaseStunDurationPlusPct], Melee: melee)
        {
            MonsterAttacker = true,
            HasEnergyShield = MonsterEnergyShieldOf(target).Current > 0,
        };
        if (blocked)
        {
            TryBlockedMonsterFlinchLocked(player, targetId, target, stun, now, random);
            if (MonsterBlockedDamagePct(target) is > 0 and var pct)
                ApplyMonsterBlockedDamageLocked(player, target, pct, damage,
                    MonsterHitChaosDamage(target, mitigated, attack.Spell, now, damage, ignorePhysicalReduction: ignorePhysicalReduction),
                    now, allyAt: source.Walk.Position(now), byMinion: true);
            return false;
        }
        var cull = player.Companion?.EntityId == sourceId
            ? Cull.Of(source.Effects.Stats, null, critical, attack.Spell, weaponHit: !attack.Spell && !attack.Secondary)
            : default;
        bool cannotKillUnfrozen = source.Effects[Stat.HitsCanOnlyKillFrozenEnemies] != 0
            && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) <= 0;
        if (cannotKillUnfrozen) cull = cull with { CannotKill = true };
        int chaosDamage = MonsterHitChaosDamage(target, mitigated, attack.Spell, now, damage,
            ignorePhysicalReduction: ignorePhysicalReduction);
        ImpaleContact? impale = player.Companion?.EntityId == sourceId && target.Impale.Stacks > 0
            ? new(0, now, default, random) : null;
        if (ApplyMonsterHitCoreLocked(player, target, damage, rampageSource: null, playerStats: null,
            allyAt: source.Walk.Position(now), cull: cull, cullPlayer: null, chaosDamage: chaosDamage,
            impale: impale) is not { } hit) return false;
        if (player.Companion?.EntityId == sourceId)
        {
            if (!target.Dead && damage > 0)
                ExposureOnHitLocked(target, key => source.Effects[key], mitigated, now, random);
            if (!attack.Spell && !attack.Secondary)
                StealMonsterChargesOnHitLocked(player, target, now,
                    source.Effects[Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct], random, ally: source);
            var at = source.Walk.Position(now);
            if (RandomRolls.Chance(source.Effects[Stat.ChanceToGrantFrenzyChargeToNearbyAlliesOnHitPct], 100, random))
                GrantNearbyChargesLocked(player, at, now, NearbyChargeRadius,
                    new(ChargeType.Frenzy, 1, "mercenary hit"), includeOwner: true, exceptFighter: sourceId);
            if (hit.Life == 0 && RandomRolls.Chance(source.Effects[Stat.ChanceToGrantPowerChargeToNearbyAlliesOnKillPct], 100, random))
                GrantNearbyChargesLocked(player, at, now, NearbyChargeRadius,
                    new(ChargeType.Power, 1, "mercenary kill"), includeOwner: true, exceptFighter: sourceId);
            if (hit.Life == 0 && RandomRolls.Chance(source.Effects[Stat.ExplodeEnemiesFor25PctLifeAsChaosOnKillChancePct], 100, random))
                ResolveOwnedKillExplosionLocked(player, targetId, target, source, now, DamageType.Chaos, 25,
                    ChaosExplosionAo, "mercenary chaos kill explosion", KillExplosionRadius);
        }
        if (critical) onCriticalHit?.Invoke();
        if (damage > 0 && !attack.Spell && !attack.Secondary)
        {
            onAttackHit?.Invoke(mitigated, damage);
            if (powerChargeOnRareHit > 0 && hit.Life > 0 && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                && RandomRolls.Chance(powerChargeOnRareHit, 100, random))
                GrantMonsterChargeLocked(player.Area, sourceId, source, ChargeType.Power, now, count: 1, allowFriendly: true);
        }
        if (damage > 0 && player.Companion is { } companion && companion.EntityId == sourceId)
            CompanionMapThornsOnHitLocked(player, companion, targetId, target, rolled, critical, now);
        if (damage > 0 && hit.Life > 0 && player.Companion?.EntityId == sourceId
            && source.Effects[Stat.BlindChilledEnemiesOnHitPct] is > 0 and var blindChance
            && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
            InflictMonsterBlind(player, targetId, target, now, blindChance, source.Effects[Stat.BlindEffectPlusPct],
                BlindSeconds(key => source.Effects[key]), random);
        if (hit.StageStarts)
        {
            CommitBossStage(player, targetId, target, now);
            hit = hit with { StageStarts = false };
        }
        if (hit.Life > 0 && target.Hostile && player.Companion?.EntityId == sourceId)
            ItemHexesOnHitLocked(player, target, source.Effects.Stats, now, casterId: sourceId);
        if (hit.Life == 0 && target.Hostile)
        {
            onKill?.Invoke();
            if (player.Companion?.EntityId == sourceId && source.Effects[Stat.ShockXNearbyEnemiesFor2SOnKillingShockedEnemy] != 0)
                SpreadShockOnKillLocked(player, target, now);
        }
        bool destroyCorpse = hit.Life == 0 && player.Companion?.EntityId == sourceId
            && source.Effects[Stat.IgnitedEnemiesExplodeOnKill] != 0 && target.Ignites.IgnitedAt(now);
        CommitMinionHitLocked(player, targetId, target, hit, damage, now, source.Label, stun: stun, source: source,
            slayer: sourceId, destroyCorpse: destroyCorpse);
        if (!target.Dead && damage > 0 && !cannotInflictAilments)
        {
            if (ignite.Seconds > 0 && ignite.CanIgnite(rolled))
                IgniteOnHitLocked(player, targetId, target, ignite, critical, now, playerIgnite: false);
            if (bleed.Seconds > 0 && rolled[DamageType.Physical].Min > 0)
                BleedOnHitLocked(player, targetId, target, bleed, critical, now, reflect: false,
                    playerOwned: false, physicalHit: true, attackHit: true);
            if (poison.Seconds > 0
                && (poison.AllDamageWithWeapon || source.Effects[Stat.AllDamageCanPoison] != 0
                    || rolled[DamageType.Physical].Min + rolled[DamageType.Chaos].Min > 0)
                && !CannotBePoisoned(target.Effects)
                && RandomRolls.Chance(ActorScale.Saturate((long)poison.Chance + poison.WeaponChance
                    + (critical ? poison.WeaponCriticalChance : 0)
                    + (rolled[DamageType.Chaos].Min > 0 ? source.Effects[Stat.ChaosDamageChanceToPoisonPct] : 0)), 100, random)
                && !RandomRolls.Chance(AvoidPoisonPct(target.Effects), 100, random))
            {
                var (min, max) = critical ? (poison.CriticalMin, poison.CriticalMax) : (poison.Min, poison.Max);
                double dps = min + (Math.Max(min, max) - min) * random.NextDouble();
                if (ApplyHitPoisonsLocked(target.Poisons, now, dps,
                    poison.Seconds * MonsterPoisons.SelfDuration(name => target.Effects[name]),
                    additional: 0, out _, additionalAlways: poison.AdditionalWithWeapon, owner: player))
                    player.Area.ActivePoisonMonsters.Add(targetId);
            }
            int frozenShockChance = attack.Spell && !attack.Secondary
                && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0
                ? source.Effects[Stat.SpellChanceToShockFrozenEnemiesPct] : 0;
            bool mayNotify = onNewChill is not null && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) <= 0;
            var elementalAilments = target.Ailments.Inflict(mitigated, critical, AilmentThresholdOf(target), now,
                name => name == Stat.ChanceToShockPct
                    ? ActorScale.Saturate((long)MonsterHitAilmentStat(source.Effects, name) + frozenShockChance)
                    : MonsterHitAilmentStat(source.Effects, name),
                name => target.Effects[name], random);
            if (mayNotify && elementalAilments.Any(effect => effect.Kind == MonsterElementalAilments.Kind.Chill)) onNewChill!();
            if (source.Effects[Stat.EnemiesShockedByYourHitsAreDebilitated] != 0)
                foreach (var ailment in elementalAilments)
                    if (ailment.Kind == MonsterElementalAilments.Kind.Shock)
                        ApplyDebilitateLocked(player, targetId, target, now, ailment.Until - now, sourceId);
            if (player.Companion?.EntityId == sourceId
                && elementalAilments.Any(effect => effect.Kind == MonsterElementalAilments.Kind.Freeze))
                ApplyPolaricFrostOnFreezeLocked(target, now,
                    source.Effects[Stat.LocalRightRingSlotCoverInFrostForXSecondsWhenFreezingEnemy]);
        }
        return true;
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
