using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string FrozenCannibal = "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/Hailrake/";
    const string FieryCannibal = "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/Firefury/";
    const int CannibalGlacialHammer = 1016, CannibalGlacialCascade = 3342, CannibalIceCrash = 4823, CannibalIceNova = 7601;
    const string CannibalMoltenChunk = "Metadata/Projectiles/MoltenStrikeChunk";
    const int CannibalMoltenStrike = 3756, CannibalCremation = 8817;
    const string SerpentWarrior = "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/Basalisk";
    const int SerpentSword = 417, SerpentShroud = 6863, ConjurorCausticGround = 5778;
    const int NavalGeyserCast = 11591, NavalGeyserSpawn = 11601, NavalGeyserImpact = 11605;
    const int NavalCannonFire = 10349, NavalCannonImpact = 7603, SlashingHorrorEnrage = 3361;
    const int SpectreMoltenShell = 1587;
    const int TentacleSnipe = 8069, TentacleSnipeAhead = 8070, SpectreTemporalChains = 1144, SpectreBlight = 5858;
    static bool TentacleSnipeParent(int effect) => effect is TentacleSnipe or TentacleSnipeAhead;
    const int ZarokhNova = 10579, ZarokhNovaCentre = 7690, ZarokhNovaRing = 7691;
    const int ZarokhCentreRadius = 15, ZarokhRingInner = 20, ZarokhRingOuter = 40;
    const int NavalTidalWave = 11593, NavalTidalImpact = 11595;
    const int SecretPoliceDaggersCast = 8003,
        SecretPoliceDagger1 = 6525, SecretPoliceDagger2 = 6526, SecretPoliceDagger3 = 6527;
    const int EyrieArcherTrickshot = 8124, EyrieArcherScatter = 1858,
        EyrieArcherSpawnCrystal = 9855, EyrieArcherCrystalImpact = 7063;
    const int DemonHarpyScreechCast = 8243, DemonHarpyScreechImpact = 7329,
        RhexScreechCast = 8157, RhexScreechImpact = 7102;
    const int SpectreUnrighteousFire = 720, SpectreThicketSlam = 182, SpectreBladeVortex = 5348, SpectreSlaveNet = 5220;
    const int WarlordImmortalCall = 311;
    const ushort ImmortalCallBuff = 108;
    static readonly Dictionary<uint, int> WarlordImmortalCallStats = new() { [Stat.PhysicalImmunity] = 1 };
    const int ThunderbirdScreechCast = 11290, ThunderbirdScreechImpact = 11241, ThunderbirdScreechExposureImpact = 11242,
        ThunderbirdDashCast = 11292, ThunderbirdDashGt1 = 11235, ThunderbirdDashGt2 = 11237, ThunderbirdDashZap = 7123;
    const int ArenaMasterEnrage = 9689, PaleSeraphimStabWeb = 7334, PaleSeraphimSkyStab = 7355,
        HulkingPhysAsExtraLightning = 6866;
    const int CannibalPartnerRadius = 60;

    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(int VarietyRow, int Effect), bool>> SpectrePlayableCache = new();

    static bool SpectreShoulderMortar(int effect) => effect is 9992 or 9994;

    static bool SpectreUtilityAction(int effect) => effect is NavalCannonFire or NavalTidalWave or NavalGeyserCast or SpectreFireOffering or SpectreChaosOffering
        or AstralMineCast or PustuleCast or AstralProjectileCast or DruidicFlaskCast or ConjurorCausticGround or SlashingHorrorEnrage
        or DemonHarpyScreechCast or RhexScreechCast or MonsterSkills.ProximityShieldEffect or SpectreUnrighteousFire
        or EldritchEyeChannel or ZarokhNova or ThunderbirdScreechCast or ThunderbirdDashCast
        or SecretPoliceDaggersCast or EyrieArcherTrickshot or TentacleSnipe or TentacleSnipeAhead or SpectreSlaveNet or SpectreTemporalChains or SpectreBlight or SpectreMoltenShell or SpectreTarMortar
        or ArenaMasterEnrage or PaleSeraphimStabWeb or PaleSeraphimSkyStab or HulkingPhysAsExtraLightning;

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

    static bool IsSpectreBasicMelee(int effect) => effect is 406 or 407 or 414 or 420 or 519 or 521 or 585;

    static bool ReplacedBySpectreTwin(GolemState.Golem fighter, int effect)
    {
        int twin = effect switch
        {
            2723 => SpectreDelayedBlast,
            5347 => SpectreBladeVortex,
            4375 => 4377,
            716 or 718 or 721 => SpectreUnrighteousFire,
            _ => -1,
        };
        return twin >= 0 && fighter.Abilities.Any(other => other.Effect == twin);
    }

    internal static bool SpectreActionAllowed(Player player, GolemState.Golem fighter, GolemState.Ability ability, bool defensive,
        bool pairedCannibal, double distance)
    {
        if (ReplacedBySpectreTwin(fighter, ability.Effect)) return false;
        if (ability.Effect is CannibalIceCrash or CannibalIceNova && SpectreVarietyStartsWith(fighter, FrozenCannibal)) return false;
        if (ability.Effect is CannibalMoltenStrike or CannibalCremation && SpectreVarietyStartsWith(fighter, FieryCannibal))
            return pairedCannibal;
        if (SpectreVarietyStartsWith(fighter, SerpentWarrior))
            return defensive ? SpectreShoulderMortar(ability.Effect)
                && distance >= GolemStat(ability.Stats, Stat.ProjectileMinimumRange) : ability.Effect == SerpentSword;
        if (SpectreVarietyStartsWith(fighter, "Metadata/Monsters/LeagueBetrayal/BetrayalSecretPolice2"))
            return ability.Effect == SecretPoliceDaggersCast;
        if (ability.Effect is SerpentShroud or NavalCannonImpact or NavalTidalImpact or ZarokhNovaCentre or ZarokhNovaRing or NavalGeyserSpawn or NavalGeyserImpact
            or AstralProjectileImpact or AstralMineImpact or PustuleImpact or DruidicFlaskImpact
            or DemonHarpyScreechImpact or RhexScreechImpact or EldritchEyeBeam
            or ThunderbirdScreechImpact or ThunderbirdScreechExposureImpact
            or ThunderbirdDashGt1 or ThunderbirdDashGt2 or ThunderbirdDashZap
            or SecretPoliceDagger1 or SecretPoliceDagger2 or SecretPoliceDagger3 or 1840 or 1841 or 1842 or 1843
            or EyrieArcherSpawnCrystal or EyrieArcherCrystalImpact)
            return false;
        if (ability.Effect == ThunderbirdScreechCast)
            return distance <= 32;
        if (ability.Effect == ThunderbirdDashCast)
            return distance <= 45;
        if (ability.Effect == SpectreUnrighteousFire)
            return !fighter.Hazards.Any(hazard => hazard.Effect == SpectreUnrighteousFire);
        if (ability.Effect == SpectreBladeVortex)
        {
            int cap = Math.Clamp(GolemStat(ability.Stats, Stat.MaximumNumberOfSpinningBlades), 0, 256);
            if (cap <= 0 || player.ProjectileRuntime is ProjectileSession session && session.BladeVortexAtCap(fighter.Id, cap))
                return false;
        }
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
            || MonsterCandidateCues.IsHarvestHellionDeathGround(variety, effect)
            || BossKits.IsUnsafeGenericTarget(effect)
            || MonsterSkills.WaitsForCorpseConsume(catalog, effect)
            || (catalog.IsAura(effect) && !catalog.IsAttack(effect))
            || (variety is not null && BossKits.IsMissingContactAnimationPool(catalog, variety, effect))
            || (variety is not null && BossKits.IsMissingTransitionable(variety, effect))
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

    const int SpectreTarMortar = 5211;

    const int SpectrePhaseRun = 1099;
    static readonly object SpectrePhaseRunSource = new();

    internal static bool ReleaseSpectreRoleLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        if (SpectreVarietyStartsWith(fighter, SerpentWarrior) && (action.Ability.Effect == SerpentSword || SpectreShoulderMortar(action.Ability.Effect)))
        {
            var source = SupportedSkill(player, fighter.Source);
            var (_, defensive) = MinionStance(source.Stats, fighter.Player, false, MinionBlockRecent(fighter.BlockedAt, now));
            if (!source.RequirementsMet || (defensive && !HearsWhispers(fighter, now)) != SpectreShoulderMortar(action.Ability.Effect)) return true;
        }
        if (action.Ability.Effect == EldritchEyeChannel) return true;
        if (!TryPaySpectreLifeLocked(player, fighter, action.Ability, now)) return true;
        if (action.Ability.Effect == SpectrePhaseRun)
        {
            int Own(uint key) => GolemStat(action.Ability.Stats, key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                key => fighter.Monster.Effects[key], Own);
            AddMinionStatBuff(player, fighter, SpectrePhaseRunSource, PhaseRunBuffRow, fighter.Id,
                new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = Own(Stat.BaseMovementVelocityPlusPct) }, seconds);
            return true;
        }
        if (action.Ability.Effect == MonsterSkills.ProximityShieldEffect)
        {
            double duration = SkillDurationModifiers.Seconds(GolemStat(action.Ability.Stats, Stat.BaseSkillEffectDuration),
                key => fighter.Monster.Effects[key], key => GolemStat(action.Ability.Stats, key));
            StartMonsterCastProximityShieldLocked(player.Area, fighter.Id, fighter.Monster, now, duration, friendly: true);
            return true;
        }
        if (action.Ability.Effect == SpectreDischarge)
        {
            ReleaseSpectreDischargeLocked(player, fighter, now);
            return true;
        }
        if (action.Ability.Effect == SpectreUnrighteousFire)
        {
            var ability = action.Ability;
            var (dps, basis, increase) = GolemHazardDamage(player, fighter, now,
                GolemStat(ability.Stats, Stat.BaseFireDamageToDealPerMinute) / 60d, area: true);
            if (dps > 0 && ability.Radius > 0 && !fighter.Hazards.Any(hazard => hazard.Effect == ability.Effect))
                fighter.Hazards.Add(new(ability.Effect, fighter.Monster.Walk.Position(now), double.PositiveInfinity,
                    ability.Radius, dps, DamageType.Fire, Follows: true, UnitDamagePerSecond: basis,
                    NormalDamageIncrease: increase) { LastAt = now });
            return true;
        }
        if (action.Ability.Effect == SpectreMoltenShell)
        {
            StartSpectreMoltenShell(player, fighter, action.Ability, now);
            return true;
        }
        if (action.Ability.Effect == SpectreBlight)
        {
            PulseSpectreBlight(player, fighter, action, now);
            if (GolemActionClocks.TryGetValue(fighter, out var channel) && channel.Generation == action.Generation)
                channel.Blight = action;
            return true;
        }
        if (action.Ability.Effect == SpectreTemporalChains)
        {
            var curse = action.Ability;
            foreach (var (_, enemy) in player.Area.MonstersNear(action.Aim, curse.Radius))
                if (Dist(enemy.Walk.Position(now), action.Aim) <= curse.Radius)
                    ApplyCurseDataLocked(player, enemy, curse.Skill, "TemporalChains", curse.Stats, now, aura: false,
                        sources: fighter.Monster.Effects.Stats, casterId: fighter.Id);
            return true;
        }
        if (action.Ability.Effect == SpectreBladeVortex)
        {
            ProjectilesFor(player).ReleaseSpectreBladeVortex(fighter, action.Ability, now);
            return true;
        }
        if (action.Ability.Effect == SpectreInfernomageBuff)
        {
            ReleaseSpectreInfernomageBuffLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect == SpectreThicketSlam)
        {
            ProjectilesFor(player).ReleaseSpectreThicketSlam(fighter, action, now);
            return true;
        }
        if (TentacleSnipeParent(action.Ability.Effect))
        {
            ProjectilesFor(player).ReleaseTentacleSnipe(fighter, action, now);
            return true;
        }
        if (ReleaseSpectreTimedPayloadLocked(player, fighter, action, now)) return true;
        if (action.Ability is { Effect: ConjurorCausticGround } ground)
        {
            double duration = GolemStat(ground.Stats, Stat.BaseSkillEffectDuration) / 1000d;
            var (dps, basis, increase) = GolemHazardDamage(player, fighter, now,
                GolemStat(ground.Stats, Stat.BaseChaosDamageToDealPerMinute) / 60d, area: true);
            if (duration > 0 && dps > 0)
                fighter.Hazards.Add(new(ground.Effect, action.Aim, now + duration, ground.Radius, dps, DamageType.Chaos,
                    UnitDamagePerSecond: basis, NormalDamageIncrease: increase) { LastAt = now });
            return true;
        }
        if (action.Ability is { Effect: SlashingHorrorEnrage } enrage)
        {
            var stats = new Dictionary<uint, int>
            {
                [Stat.AttackSpeedPlusPct] = GolemStat(enrage.Stats, Stat.AttackSpeedPlusPct),
                [Stat.BaseMovementVelocityPlusPct] = GolemStat(enrage.Stats, Stat.BaseMovementVelocityPlusPct),
            };
            if (GolemStat(enrage.Stats, Stat.PhysicalDamagePctToAddAsFire) is int extraFire and not 0)
                stats[Stat.PhysicalDamagePctToAddAsFire] = extraFire;
            AddMinionStatBuff(player, fighter, fighter, 303, fighter.Id, stats,
                GolemStat(enrage.Stats, Stat.BaseSkillEffectDuration) / 1000d);
            return true;
        }
        if (action.Ability.Effect is SpectreFireOffering or SpectreChaosOffering)
        {
            ReleaseSpectreOfferingLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect == CannibalMoltenStrike && SpectreVarietyStartsWith(fighter, FieryCannibal))
            return !CannibalEmpowered(player, fighter, now);
        if (action.Ability.Effect == TurtleBoon)
        {
            GrantTurtleBoonLocked(player, fighter, action.Ability, now);
            return true;
        }
        if (action.Ability is { Effect: WarlordImmortalCall } immortalCall)
        {
            ReleaseWarlordImmortalCallLocked(player, fighter, immortalCall, now);
            return true;
        }
        if (action.Ability.Effect == ThunderbirdScreechCast)
        {
            ReleaseThunderbirdScreechLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect == ThunderbirdDashCast)
        {
            ReleaseThunderbirdDashLocked(player, fighter, action, now);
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
                var hit = MinionEchoImpact(fighter, action, screech);
                double radius = Math.Max(screech.Radius, 28);
                if (screech.Radius > 0) radius *= hit.Radius / screech.Radius;
                var at = fighter.Monster.Walk.Position(now);
                foreach (var (enemyId, enemy) in player.Area.MonstersNear(at, radius + 8).ToArray())
                    if (enemy is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                        && Dist(enemy.Walk.Position(now), at) <= radius + LivingCollision.Size(enemy))
                        GolemHitLocked(player, fighter, hit, enemyId, enemy, now);
            }
            return true;
        }
        if (action.Ability.Effect is PaleSeraphimStabWeb or PaleSeraphimSkyStab)
        {
            ReleasePaleSeraphimScourgeLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect == ZarokhNova)
        {
            ReleaseZarokhNovaLocked(player, fighter, action, now);
            return true;
        }
        if (action.Ability.Effect == NavalTidalWave)
        {
            if (fighter.Abilities.FirstOrDefault(a => a.Effect == NavalTidalImpact) is { } wave)
                ProjectilesFor(player).ReleaseSpectreTidalWave(fighter, wave, action.Aim, now);
            return true;
        }
        if (action.Ability.Effect != NavalCannonFire) return false;
        if (fighter.Abilities.FirstOrDefault(a => a.Effect == NavalCannonImpact) is { } impact)
            ProjectilesFor(player).ReleaseSpectreCannonBarrage(fighter, MinionEchoImpact(fighter, action, impact), action.Aim, now);
        return true;
    }

    static void ReleaseZarokhNovaLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        var start = fighter.Monster.Walk.Position(now);
        if (MonsterSkills.Landing(player, fighter.Monster, start, action.Aim) is not { } landing
            || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(start, landing, sight, 1)
            || ClientPathfinder.Line(start, landing).Any(player.Barrier.Contains)) return;
        if (start != landing)
        {
            fighter.Monster.Walk.Teleport(landing.X, landing.Y, now);
            player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(fighter.Id, fighter.Monster, landing, groundZ: 0));
        }
        foreach (var hit in fighter.Abilities.Where(a => a.Effect is ZarokhNovaCentre or ZarokhNovaRing))
        {
            double inner = hit.Effect == ZarokhNovaRing ? hit.Radius * ZarokhRingInner / ZarokhRingOuter : 0;
            foreach (var (id, target) in player.Area.MonstersNear(landing, hit.Radius + 8).ToArray())
            {
                double distance = Dist(target.Walk.Position(now), landing);
                int size = LivingCollision.Size(target);
                if (distance - size <= hit.Radius && distance + size >= inner)
                    GolemHitLocked(player, fighter, hit, id, target, now);
            }
        }
    }

    static bool TryReserveWarlordImmortalCallLocked(Player player, GolemState.Golem spectre, (int X, int Y) here, double now)
    {
        if (spectre.Monster.Effects[Stat.PhysicalImmunity] != 0
            || spectre.Abilities.FirstOrDefault(a => a.Effect == WarlordImmortalCall && GolemReady(spectre, a, now)) is not { } ic)
            return false;
        bool hasRemovableEndurance = !spectre.ChargesFollowOwner
            && spectre.CombatCharges is { } charges
            && charges.Held(ChargeType.Endurance) is > 0 and var held
            && held > Charges.LimitsOf(ChargeType.Endurance, key => spectre.Monster.Effects[key], held,
                PlayerStat(player, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0
                    ? ChargeMaxima.Of(ChargeType.Endurance, key => PlayerStat(player, key)) : null).Minimum;
        if (!hasRemovableEndurance && spectre.Monster.Life >= spectre.Monster.MaxLife) return false;
        GolemReserveLocked(player, spectre, ic, 0, null, here, now);
        return true;
    }

    static void ReleaseWarlordImmortalCallLocked(Player player, GolemState.Golem fighter, GolemState.Ability ic, double now)
    {
        if (!GolemCurrent(player, fighter) || fighter.Monster.Dead || fighter.Monster.Life == 0) return;
        ExpireMinionChargesLocked(player, fighter, now);
        int consumed = 0;
        if (!fighter.ChargesFollowOwner && fighter.CombatCharges is { } charges
            && charges.Held(ChargeType.Endurance) is > 0 and var held)
        {
            int? maximum = PlayerStat(player, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0
                ? ChargeMaxima.Of(ChargeType.Endurance, key => PlayerStat(player, key)) : null;
            var limits = Charges.LimitsOf(ChargeType.Endurance, name => fighter.Monster.Effects[name], held, maximum);
            var (before, after) = charges.Lose(ChargeType.Endurance, held, limits);
            consumed = Math.Max(0, before - after);
            if (after != before)
            {
                PublishMinionChargeLocked(player, fighter, ChargeType.Endurance, after,
                    after <= limits.Minimum ? double.PositiveInfinity : charges.ExpiresAt(ChargeType.Endurance), now);
                MinionChargeLossLocked(player, fighter, ChargeType.Endurance, consumed, now);
                if (after == 0 && charges.Held(ChargeType.Endurance) == 0 && charges.Held(ChargeType.Frenzy) == 0
                    && charges.Held(ChargeType.Power) == 0
                    && charges.Presented[0].Buff == 0 && charges.Presented[1].Buff == 0 && charges.Presented[2].Buff == 0)
                    fighter.CombatCharges = null;
            }
        }
        long baseMs = GolemStat(ic.Stats, Stat.BaseSkillEffectDuration)
            + (long)consumed * GolemStat(ic.Stats, Stat.BaseBuffDurationMsPlusPerRemovableEnduranceCharge);
        if (baseMs <= 0) return;
        double seconds = SkillDurationModifiers.Seconds((int)Math.Clamp(baseMs, 0, int.MaxValue), _ => 0,
            key => GolemStat(ic.Stats, key) + GolemStat(fighter.Own, key), DurationKinds(player, ic.Effect));
        if (seconds <= 0) return;
        AddMinionStatBuff(player, fighter, fighter, ImmortalCallBuff, fighter.Id, WarlordImmortalCallStats, seconds);
    }

    static void ReleaseThunderbirdScreechLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        if (!GolemCurrent(player, fighter) || fighter.Monster.Dead || fighter.Monster.Life == 0) return;
        var screech = fighter.Abilities.FirstOrDefault(a => a.Effect == ThunderbirdScreechExposureImpact)
            ?? fighter.Abilities.FirstOrDefault(a => a.Effect == ThunderbirdScreechImpact);
        if (screech is null) return;
        var hit = MinionEchoImpact(fighter, action, screech);
        double radius = Math.Max(screech.Radius, 28);
        if (screech.Radius > 0) radius *= hit.Radius / screech.Radius;
        var at = fighter.Monster.Walk.Position(now);
        foreach (var (enemyId, enemy) in player.Area.MonstersNear(at, radius + 8).ToArray())
            if (enemy is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                && Dist(enemy.Walk.Position(now), at) <= radius + LivingCollision.Size(enemy))
                GolemHitLocked(player, fighter, hit, enemyId, enemy, now);
    }

    static void ReleaseThunderbirdDashLocked(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        if (!GolemCurrent(player, fighter) || fighter.Monster.Dead || fighter.Monster.Life == 0) return;
        var start = fighter.Monster.Walk.Position(now);
        var end = start;
        double dx = action.Aim.X - start.X, dy = action.Aim.Y - start.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist > 1)
        {
            double maxDash = Math.Min(dist, 30);
            var candidate = (start.X + (int)Math.Round(dx / dist * maxDash), start.Y + (int)Math.Round(dy / dist * maxDash));
            if (GolemDashPath(player, fighter.Monster, start, candidate))
            {
                end = candidate;
                fighter.Monster.Walk = player.NewMonsterWalk(fighter.Id, end.X, end.Y,
                    fighter.Monster.Walk.Speed, LivingCollision.Size(fighter.Monster), false);
                player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(fighter.Id, fighter.Monster, end));
            }
        }
        if (fighter.Abilities.FirstOrDefault(a => a.Effect == ThunderbirdDashZap) is not { } zap) return;
        var hit = MinionEchoImpact(fighter, action, zap);
        double radius = Math.Max(zap.Radius, 20);
        if (zap.Radius > 0) radius *= hit.Radius / zap.Radius;
        foreach (var (enemyId, enemy) in player.Area.MonstersNear(end, radius + 8).ToArray())
            if (enemy is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                && Dist(enemy.Walk.Position(now), end) <= radius + LivingCollision.Size(enemy))
                GolemHitLocked(player, fighter, hit, enemyId, enemy, now);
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
        if (hit.Effect == AstralMineImpact) AddMonsterAstralChainLocked(victim, now);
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
        if (hit.Attack.Spell && !SpectreShoulderMortar(hit.Effect) || victim.Poisons.Stacks(now) == 0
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
