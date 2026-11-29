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
    const int CannibalPartnerRadius = 60;

    static bool SpectreShoulderMortar(int effect) => effect is 9992 or 9994;

    static bool SpectreUtilityAction(int effect) => effect is NavalCannonFire or SpectreFireOffering or SpectreChaosOffering
        or AstralMineCast or PustuleCast or AstralProjectileCast
        or SecretPoliceDaggersCast or EyrieArcherTrickshot;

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
        return ability.Effect is not (SerpentShroud or NavalCannonImpact
            or AstralProjectileImpact or AstralMineImpact or PustuleImpact
            or SecretPoliceDagger1 or SecretPoliceDagger2 or SecretPoliceDagger3
            or EyrieArcherSpawnCrystal or EyrieArcherCrystalImpact);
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
