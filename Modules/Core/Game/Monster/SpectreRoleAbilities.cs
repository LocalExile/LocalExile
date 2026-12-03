using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    const string FrozenCannibal = "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/Hailrake/";
    const string FieryCannibal = "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/Firefury/";
    const int CannibalGlacialHammer = 1016, CannibalGlacialCascade = 3342, CannibalIceCrash = 4823, CannibalIceNova = 7601;
    const int CannibalMoltenStrike = 3756, CannibalCremation = 8817;
    const string SerpentWarrior = "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/Basalisk";
    const int SerpentSword = 417, SerpentShroud = 6863;
    const int NavalCannonFire = 10349, NavalCannonImpact = 7603;
    const int SecretPoliceDaggersCast = 8003,
        SecretPoliceDagger1 = 6525, SecretPoliceDagger2 = 6526, SecretPoliceDagger3 = 6527;
    const int EyrieArcherTrickshot = 8124, EyrieArcherScatter = 1858,
        EyrieArcherSpawnCrystal = 9855, EyrieArcherCrystalImpact = 7063;
    const int DemonHarpyScreechCast = 8243, DemonHarpyScreechImpact = 7329,
        RhexScreechCast = 8157, RhexScreechImpact = 7102;
    const int BlasphemerSmite = 9639, ArenaMasterEnrage = 9688, ArenaMasterEnrageSpectre = 9689,
        HellionRallyingCry = 4832, TulSnowCloak = 6350, TulSnowCloakSpectre = 6352;
    const int CannibalPartnerRadius = 60;

    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(int VarietyRow, int Effect), bool>> SpectrePlayableCache = new();

    static bool SpectreShoulderMortar(int effect) => effect is 9992 or 9994;

    internal static bool SpectreNeedsTempAura(GolemState.Golem fighter, int effect, double now) =>
        effect == BlasphemerSmite && !HasSpectreTempAura(fighter, now + 1.0);

    static bool SpectreUtilityAction(int effect) => effect is NavalCannonFire or SpectreFireOffering or SpectreChaosOffering
        or AstralMineCast or PustuleCast or AstralProjectileCast or DruidicFlaskCast
        or DemonHarpyScreechCast or RhexScreechCast
        or SecretPoliceDaggersCast or EyrieArcherTrickshot
        or BlasphemerSmite or ArenaMasterEnrage or ArenaMasterEnrageSpectre
        or HellionRallyingCry or TulSnowCloak or TulSnowCloakSpectre;

    static bool SpectreVarietyStartsWith(GolemState.Golem fighter, string family) =>
        fighter.Monster.Variety?.Id.StartsWith(family, StringComparison.Ordinal) == true;

    static bool CannibalEmpowered(Player player, GolemState.Golem fighter, double now)
    {
        string? partner = SpectreVarietyStartsWith(fighter, FrozenCannibal) ? FieryCannibal
            : SpectreVarietyStartsWith(fighter, FieryCannibal) ? FrozenCannibal : null;
        if (partner is null) return false;
        var at = fighter.Monster.Walk.Position(now);
        return HasPartner(player) || player.Instance.PlayersExcept(player.Id).Any(
            ally => ReferenceEquals(player.Area, ally.Area) && HasPartner(ally));

        bool HasPartner(Player owner) => owner.PlayerLife > 0 && owner.Summons.Fighters.Values.Any(other =>
            other.Definition.Kind == "Spectre" && SpectreVarietyStartsWith(other, partner)
            && !other.Monster.Dead && other.Monster.Life > 0 && GolemCurrent(owner, other)
            && Dist(other.Monster.Walk.Position(now), at) <= CannibalPartnerRadius);
    }

    internal static bool SpectreActionAllowed(GolemState.Golem fighter, GolemState.Ability ability, bool defensive,
        bool pairedCannibal, double distance)
    {
        if (ability.Effect is CannibalIceCrash or CannibalIceNova && SpectreVarietyStartsWith(fighter, FrozenCannibal)) return false;
        if (ability.Effect is CannibalMoltenStrike or CannibalCremation && SpectreVarietyStartsWith(fighter, FieryCannibal))
            return pairedCannibal;
        if (SpectreVarietyStartsWith(fighter, SerpentWarrior))
            return defensive ? SpectreShoulderMortar(ability.Effect)
                && distance >= GolemStat(ability.Stats, Stat.ProjectileMinimumRange) : ability.Effect == SerpentSword;
        if (SpectreVarietyStartsWith(fighter, "Metadata/Monsters/LeagueBetrayal/BetrayalSecretPolice2"))
            return ability.Effect == SecretPoliceDaggersCast;
        if (ability.Effect is SerpentShroud or NavalCannonImpact
            or AstralProjectileImpact or AstralMineImpact or PustuleImpact or DruidicFlaskImpact
            or DemonHarpyScreechImpact or RhexScreechImpact
            or SecretPoliceDagger1 or SecretPoliceDagger2 or SecretPoliceDagger3
            or EyrieArcherSpawnCrystal or EyrieArcherCrystalImpact)
            return false;
        if (SpectreUtilityAction(ability.Effect)) return true;
        if (!HasPositiveDamage(ability.Attack.Damage)) return false;
        return Program.Skills is not { } catalog || IsSpectreEffectPlayable(catalog, fighter.Monster.Variety, ability.Effect);
    }

    static bool HasPositiveDamage(DamagePacket packet)
    {
        var order = DamageTypes.ConversionOrder;
        for (int i = 0; i < order.Length; i++)
            if (packet[order[i]].Max > 0) return true;
        return false;
    }

    static bool IsSpectreEffectPlayable(SkillCatalog catalog, MonsterCatalog.Variety? variety, int effect)
    {
        if (effect < 0) return false;
        if (!SpectrePlayableCache.TryGetValue(catalog, out var map))
            map = SpectrePlayableCache.GetValue(catalog, static _ => new ConcurrentDictionary<(int, int), bool>());
        var key = (variety?.Row ?? -1, effect);
        if (map.TryGetValue(key, out bool allowed)) return allowed;
        allowed = ComputeSpectreEffectPlayable(catalog, variety, effect);
        map.TryAdd(key, allowed);
        return allowed;
    }

    static bool ComputeSpectreEffectPlayable(SkillCatalog catalog, MonsterCatalog.Variety? variety, int effect)
    {
        if (catalog.CastsOnDeath(effect) || BossKits.IsDamageTakenTrigger(catalog, effect)
            || BossKits.IsUnsafeGenericTarget(effect)
            || (catalog.IsAura(effect) && !catalog.IsAttack(effect))
            || (variety is not null && BossKits.IsMissingContactAnimationPool(catalog, variety, effect))
            || catalog.HasType(effect, "Triggered") || catalog.HasType(effect, "RemoteMined"))
            return false;
        foreach (var stat in catalog.EffectStats(effect, 1))
            if (stat.Item1 == Stat.SkillUnusable && stat.Item2 != 0)
                return false;
        string? id = catalog.EffectId(effect);
        if (string.IsNullOrEmpty(id)
            || id is "DoLiterallyNothing" or "SuicideExplosion"
            || id.Contains("WalkEmerge", StringComparison.Ordinal)
            || id.Contains("ChangeToStance", StringComparison.Ordinal))
            return false;
        string? actionType = SkillCatalog.ActionTypeId(effect);
        if (actionType is "DoNothing" or "WalkEmerge" or "Taunt" or "IzaroTaunt" or "Wait"
            or "Flee" or "Hide" or "MonsterDodge" or "RootSpiderBurrow" or "RootSpiderEmerge"
            or "ChangeToStance" or "ChangeToStance1" or "ChangeToStance2")
            return false;
        if (SkillCatalog.EffectAnimationName(effect) is null
            && actionType is "GeometryAttack" or "GeometrySpell" or "GeometryTrigger"
                or "TriggerBeam" or "MultiTriggerBeam" or "ExecuteGEAL")
            return false;
        return true;
    }

    internal static bool ReleaseSpectreRoleLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        if (SpectreVarietyStartsWith(fighter, SerpentWarrior) && (action.Ability.Effect == SerpentSword || SpectreShoulderMortar(action.Ability.Effect)))
        {
            var source = SupportedSkill(player, fighter.Source);
            var (_, defensive) = MinionStance(source.Stats, fighter.Player, false, now - fighter.BlockedAt is >= 0 and <= 4);
            if (!source.RequirementsMet || (defensive && !HearsWhispers(fighter, now)) != SpectreShoulderMortar(action.Ability.Effect)) return true;
        }
        if (!TryPaySpectreLifeLocked(player, fighter, action.Ability, now)) return true;
        if (ReleaseSpectreTimedPayloadLocked(player, fighter, action, now)) return true;
        if (action.Ability.Effect is SpectreFireOffering or SpectreChaosOffering)
        {
            ReleaseSpectreOfferingLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect is CannibalMoltenStrike or CannibalCremation && SpectreVarietyStartsWith(fighter, FieryCannibal))
            return !CannibalEmpowered(player, fighter, now);
        if (action.Ability.Effect == BlasphemerSmite)
        {
            AnimatedGuardianSmiteLocked(player, fighter, action, now);
            int min = GolemStat(action.Ability.Stats, Stat.MinimumAddedLightningDamageFromSkill);
            int max = GolemStat(action.Ability.Stats, Stat.MaximumAddedLightningDamageFromSkill);
            double seconds = Math.Max(4.0, GolemStat(action.Ability.Stats, Stat.BaseSkillEffectDuration) / 1000d);
            int radius = Math.Max(60, GolemStat(action.Ability.Stats, Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius));
            if (min > 0 || max > 0)
                GrantSpectreTempAuraLocked(player, fighter, NativeMinionAura("Smite", 1171, radius,
                    [(Stat.GlobalMinimumAddedLightningDamage, min),
                     (Stat.GlobalMaximumAddedLightningDamage, max),
                     (Stat.BaseChanceToShockPct, 10)]), seconds, now);
            return true;
        }
        if (action.Ability.Effect is ArenaMasterEnrage or ArenaMasterEnrageSpectre)
        {
            GrantSpectreTempAuraLocked(player, fighter, NativeMinionAura("ArenaMasterEnrage", 1645, 60,
                [(Stat.DamagePlusPct, 40), (Stat.AttackAndCastSpeedPlusPct, 20), (Stat.BaseMovementVelocityPlusPct, 20)]), 4.0, now);
            return true;
        }
        if (action.Ability.Effect == HellionRallyingCry)
        {
            int dmg = Math.Max(8, GolemStat(action.Ability.Stats, Stat.DamagePlusPct));
            double seconds = Math.Max(8.0, GolemStat(action.Ability.Stats, Stat.BaseSkillEffectDuration) / 1000d);
            GrantSpectreTempAuraLocked(player, fighter, NativeMinionAura("HellionRallyingCry", 221, 60,
                [(Stat.DamagePlusPct, dmg)]), seconds, now);
            return true;
        }
        if (action.Ability.Effect is TulSnowCloak or TulSnowCloakSpectre)
        {
            double seconds = Math.Max(10.0, GolemStat(action.Ability.Stats, Stat.BaseSkillEffectDuration) / 1000d);
            GrantSpectreTempAuraLocked(player, fighter, NativeMinionAura("TulSnowCloak", 2493, 60,
                [(Stat.BaseDamageTakenPlusPct, -15)]), seconds, now);
            return true;
        }
        if (action.Ability.Effect == TurtleBoon)
        {
            GrantTurtleBoonLocked(player, fighter, action.Ability, now);
            return true;
        }
        if (action.Ability.Effect == SecretPoliceDaggersCast)
        {
            ReleaseSecretPoliceDaggersLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect == EyrieArcherTrickshot)
        {
            ReleaseEyrieTrickshotLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect is DemonHarpyScreechCast or RhexScreechCast)
        {
            int impactEffect = action.Ability.Effect == DemonHarpyScreechCast ? DemonHarpyScreechImpact : RhexScreechImpact;
            if (fighter.Abilities.FirstOrDefault(a => a.Effect == impactEffect) is { } screech)
            {
                double radius = Math.Max(screech.Radius, 28);
                var at = fighter.Monster.Walk.Position(now);
                foreach (var (enemyId, enemy) in player.Area.MonstersNear(at, radius + 8).ToArray())
                    if (enemy is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                        && Dist(enemy.Walk.Position(now), at) <= radius + LivingCollision.Size(enemy))
                        GolemHitLocked(player, fighter, screech, enemyId, enemy, now);
            }
            return true;
        }
        if (action.Ability.Effect != NavalCannonFire) return false;
        if (fighter.Abilities.FirstOrDefault(a => a.Effect == NavalCannonImpact) is { } impact
            && NamedProjectile(SkillsFor(player), "Metadata/Projectiles/GhostCannonball", lobbed: true) is { } payload)
            GolemLaunch(player, fighter, impact with { Projectile = payload }, action.Aim, now);
        return true;
    }

    static void ReleaseSecretPoliceDaggersLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        if (NamedProjectile(SkillsFor(player), "Metadata/Projectiles/BetrayalSecretPoliceDagger") is not { } payload) return;
        var origin = fighter.Monster.Walk.Position(now);
        double dx = action.Aim.X - origin.X, dy = action.Aim.Y - origin.Y;
        double baseAngle = dx == 0 && dy == 0 ? 0 : Math.Atan2(dy, dx);
        double reach = Math.Max(40, Math.Sqrt(dx * dx + dy * dy));
        foreach (int effect in (ReadOnlySpan<int>)[SecretPoliceDagger1, SecretPoliceDagger2, SecretPoliceDagger3])
        {
            if (fighter.Abilities.FirstOrDefault(a => a.Effect == effect) is not { } wave) continue;
            double angle = baseAngle + GolemStat(wave.Stats, Stat.LunarisGlaiveAngle) * (Math.PI / 180.0);
            var aim = (origin.X + (int)Math.Round(Math.Cos(angle) * reach),
                origin.Y + (int)Math.Round(Math.Sin(angle) * reach));
            GolemLaunch(player, fighter, wave with { Projectile = payload }, aim, now);
        }
    }

    static void ReleaseEyrieTrickshotLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        var catalog = SkillsFor(player);
        if (NamedProjectile(catalog, "Metadata/Projectiles/AtlasEyrieArcherSnipeTrickshot") is { } trickshot)
        {
            var impact = fighter.Abilities.FirstOrDefault(a => a.Effect == EyrieArcherCrystalImpact) ?? action.Ability;
            GolemLaunch(player, fighter, impact with { Projectile = trickshot }, action.Aim, now);
        }
        if (fighter.Abilities.FirstOrDefault(a => a.Effect == EyrieArcherScatter) is { } scatter
            && NamedProjectile(catalog, "Metadata/Projectiles/AtlasEyrieArcherShatterProjectile") is { } shatter)
        {
            GolemLaunch(player, fighter,
                scatter with { Projectile = shatter with { Count = 4, SpreadRadians = Math.PI * 2 / 3 } },
                action.Aim, now);
        }
    }

    static void SpectreRoleOnHitLocked(Player player, GolemState.Golem fighter, GolemState.Ability hit, uint id,
        SpawnedMonster victim, double now)
    {
        var at = victim.Walk.Position(now);
        if (hit.Effect is CannibalGlacialHammer or CannibalGlacialCascade && SpectreVarietyStartsWith(fighter, FrozenCannibal)
            && CannibalEmpowered(player, fighter, now)
            && fighter.Abilities.FirstOrDefault(a => a.Effect == (hit.Effect == CannibalGlacialHammer ? CannibalIceCrash : CannibalIceNova)) is { } burst)
        {
            foreach (var (enemyId, enemy) in player.Area.MonstersNear(at, burst.Radius + 8).ToArray())
                if (Dist(enemy.Walk.Position(now), at) <= burst.Radius + LivingCollision.Size(enemy))
                    GolemHitLocked(player, fighter, burst, enemyId, enemy, now);
            if (!victim.Dead && Dist(victim.Walk.Position(now), at) <= burst.Radius && !player.Area.MonstersNear(at, burst.Radius + 8)
                .Any(e => e.Key == id)) GolemHitLocked(player, fighter, burst, id, victim, now);
        }
        if (hit.Attack.Spell || victim.Poisons.Stacks(now) == 0
            || fighter.Abilities.FirstOrDefault(a => a.Effect == SerpentShroud) is not { } shroud
            || !GolemReady(fighter, shroud, now) || fighter.Hazards.Any(h => h.Effect == SerpentShroud && h.Until > now)) return;
        double duration = GolemStat(shroud.Stats, Stat.BaseSkillEffectDuration) / 1000d;
        var (dps, basis, increase) = GolemHazardDamage(player, fighter, now,
            GolemStat(shroud.Stats, Stat.BaseChaosDamageTakenPerMinute) / 60d, area: true);
        if (duration <= 0 || dps <= 0) return;
        GolemStartCooldown(fighter, shroud, now);
        fighter.Hazards.Add(new(SerpentShroud, fighter.Monster.Walk.Position(now), now + duration, shroud.Radius, dps,
            DamageType.Chaos, Follows: true, UnitDamagePerSecond: basis, NormalDamageIncrease: increase) { LastAt = now });
    }
}
