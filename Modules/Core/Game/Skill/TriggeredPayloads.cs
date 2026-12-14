using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // These spells can release through the area hit executor, including Hexblast's primary and conditional splash.
    static bool TriggerAreaSpell(Player player, SupportedGem gem)
    {
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        return effect is "IceNova" or "IceNovaAltX" or "IceNovaAltY" or IceNovaTriggeredEffect or "BladeBlastAltY"
            || ConsumesConduitShock(effect) || IsBloodSpell(effect) || IsHexblastEffect(effect) || IsDischarge(effect) || IsAbsolutionHitSpell(player, gem.Effect);
    }

    static bool TriggerChaosDebuff(string? effect) => IsBaneEffect(effect) || IsContagionEffect(effect);

    static bool TriggerBrandSpell(Player player, int effect) => IsBrandSkill(player, effect)
        && BrandFamilyOf(SkillsFor(player).EffectId(effect)) is not BrandFamily.Trigger;

    static bool TriggeredArrowRain(string? effect) => effect != ThunderstormEffect && ArrowRain(effect);

    static bool DamageTakenSelfBuff(string? effect) => effect == "BloodRage" || IsRighteousFireEffect(effect);

    public static bool TriggerPayloadAvailable(Player player, SupportedGem gem)
    {
        if (SkillsFor(player).IsRetaliation(gem.Effect)) return false;
        string? payload = SkillsFor(player).EffectId(gem.Effect);
        if (FocusTriggerSupport(gem) is not null && (CooldownTriggerSelfBuff(payload) || IsRighteousFireEffect(payload)))
            return true;
        if (DamageTakenSelfBuff(payload) && IncomingTriggerSupport(gem, IncomingTriggerKind.DamageTaken) is not null)
            return true;
        if (gem.WornGrant is { EffectId: JunBloodRageEffect })
            return !gem.Supports.Any(s => s.Effect.Added.Any(t => t is 25 or 32 or 35 or 36));
        if (IsDarkBargain(player, gem.Effect) || payload == "DarkPactAltY")
            return SkillHitPlan.ForSkill(SkillsFor(player), gem.Effect, gem.Level, gem.Quality).CanHit;
        if (IsAfflictionEffect(payload)) return true;
        if (gem.WornGrant is { } consecrate && IsConsecrateGrant(consecrate)) return true;
        if (payload is FrostShieldEffect or SigilOfPowerEffect) return gem.Stats.GetValueOrDefault(Stat.IsTotem) == 0;
        if (payload is CorpseBodyswapEffect or BodyswapSacrificeEffect or BodyswapTriggeredEffect or AmbushEffect or "FrostblinkAltX"
            or MirrorArrowTriggeredEffect or BlinkArrowTriggeredEffect or BloodSandTriggeredEffect or BoneCorpsesTriggeredEffect
            || IsRegularLightningWarp(payload) || TriggerChaosDebuff(payload) || TriggeredArrowRain(payload)) return true;
        if (SpatialSpellEffect(payload)) return SkillHitPlan.ForSkill(SkillsFor(player), gem.Effect, gem.Level, gem.Quality).CanHit;
        if (TriggerGuardSpell(player, gem) || TriggerSummonSpell(player, gem)
            || TriggerBrandSpell(player, gem.Effect) || IsBrandRecall(player, gem.Effect) || MinionUtility(payload)) return true;
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        if (TimedAreaSpellEffect(effect) && effect is not ("VaalDetonateDead" or VaalBladeVortexEffect) || PlacedArcPayload(effect)) return true;
        if (effect == "Portal") return true;
        if (CurseCatalog.All.ContainsKey(effect ?? "")) return true;
        return (UsesProjectileRuntime(gem.Effect) && ResolveProjectileDefinition(gem.Effect) is not null
                || TriggerAreaSpell(player, gem) || IsFallingStorm(player, gem.Effect)
                || IsStormCall(SkillsFor(player).EffectId(gem.Effect)))
            && SkillHitPlan.ForSkill(SkillsFor(player), gem.Effect, gem.Level, gem.Quality).CanHit;
    }

    // Prepare without payment or a player action. The caller commits the primary cast's cost before release.
    internal static Action? PrepareTriggeredPayload(Player player, ProjectileSession session, ushort id,
        (int X, int Y) aim, Func<bool> current, (int X, int Y)? brandOrigin = null, SpawnedMonster? brandedTarget = null,
        uint triggerTarget = 0, bool allowDead = false, bool damageTaken = false, bool triggerbotsMayReplaceOrigin = false)
    {
        var gem = SupportedSkill(player, id);
        var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == id);
        if (skill.Name is null || !TriggerPayloadAvailable(player, gem)) return null;
        string? selfBuff = SkillsFor(player).EffectId(gem.Effect);
        // Travel cannot land for a dead caster. Reject before wrapping a triggerbot or paying for the release.
        if (allowDead && selfBuff == "FrostblinkAltX") return null;
        bool focus = FocusTriggerSupport(gem) is not null;
        if (focus || damageTaken && DamageTakenSelfBuff(selfBuff))
        {
            if (focus && selfBuff == PlagueBearerEffect)
                return () => TogglePlagueBearerLocked(player, id, AreaTime(player), automated: true);
            if (CooldownTriggerSelfBuff(selfBuff))
                return () => session.Enqueue(async () =>
                {
                    if (current()) await CastSelfBuff(player, id, gem.Effect);
                });
            if (IsRighteousFireEffect(selfBuff))
                return player.RighteousFire is not null ? null : () => session.Enqueue(async () =>
                {
                    if (current())
                        await ActivateRighteousFire(player, id, gem.Effect, gem.Level, gem.Quality, gem.SourceGem?.TypeHash ?? 0);
                });
        }
        if (gem.WornGrant is { EffectId: JunBloodRageEffect })
            return () => session.Enqueue(async () =>
            {
                if (current()) await StartBloodRage(player, id);
            });
        string? effectId = SkillsFor(player).EffectId(gem.Effect);
        if (effectId is FrostShieldEffect or SigilOfPowerEffect)
        {
            if (allowDead) return null;
            return () => CastZoneSpell(player, effectId, id, aim, current);
        }
        if (TriggeredArrowRain(SkillsFor(player).EffectId(gem.Effect)))
        {
            var critical = CaptureSkillCriticalRoll(player, id);
            return () =>
            {
                if (current()) ReleaseArrowRain(session, id, skill, aim, critical, 0);
            };
        }
        if ((brandOrigin is null || triggerbotsMayReplaceOrigin)
            && TryWrapTriggerbotsPayload(player, session, id, aim, current, brandedTarget, triggerTarget, out var botRelease, allowDead))
            return botRelease;
        if (IsDarkBargain(player, gem.Effect) || effectId == "DarkPactAltY")
        {
            var sacrifice = new SacrificeUse(player, id, skill.Effect, skill.Gem, triggered: true);
            var critical = CaptureSkillCriticalRoll(player, id);
            return () => { if (current()) session.Enqueue(() => DarkBargainTriggeredCast(player, session, id, skill, aim, current, sacrifice, critical, brandOrigin)); };
        }
        if (IsAfflictionEffect(effectId))
            return () => { if (current()) session.Enqueue(() => { if (current()) ReleaseAffliction(player, gem, aim, current); return Task.CompletedTask; }); };
        if (IsBrandRecall(player, gem.Effect))
            return () => session.Enqueue(async () =>
            {
                if (current()) await CastBrandRecallFrom(player, id, current, brandOrigin);
            });
        if (SkillsFor(player).EffectId(gem.Effect) == "Portal")
        {
            var portalOrigin = brandOrigin ?? player.Walk.Position(AreaTime(player));
            string reason = allowDead ? "Cast on Death Portal" : "triggered Portal";
            return () => session.Enqueue(() => current()
                ? GameEvents.RequestPortal(player, portalOrigin.X, portalOrigin.Y, reason)
                : Task.CompletedTask);
        }
        if (gem.WornGrant is { } consecrate && IsConsecrateGrant(consecrate))
            return () =>
            {
                if (current()) ReleaseConsecrateLocked(player, session, gem, brandOrigin ?? aim);
            };
        uint preferredTarget = triggerTarget != 0 ? triggerTarget : brandedTarget?.ObjectId ?? 0;
        if (IsRegularLightningWarp(SkillsFor(player).EffectId(gem.Effect)))
            return () => ScheduleLightningWarp(player, skill, aim, current,
                CaptureSkillCriticalRoll(player, id), triggered: true);
        if (SkillsFor(player).EffectId(gem.Effect) == "FrostblinkAltX")
            return PrepareTriggeredWintryBlast(player, session, id, skill, preferredTarget, aim, current, brandedTarget);
        if (SkillsFor(player).EffectId(gem.Effect) == AmbushEffect)
            return PrepareTriggeredAmbush(player, session, gem, id, preferredTarget, aim, current);
        if (SkillsFor(player).EffectId(gem.Effect) is MirrorArrowTriggeredEffect or BlinkArrowTriggeredEffect)
            return PrepareCrucibleCloneArrow(player, session, id, gem, aim, current,
                blink: SkillsFor(player).EffectId(gem.Effect) == BlinkArrowTriggeredEffect);
        if (SkillsFor(player).EffectId(gem.Effect) == BloodSandTriggeredEffect)
            return PrepareCrucibleStanceSwap(player, session, current);
        if (SkillsFor(player).EffectId(gem.Effect) == BoneCorpsesTriggeredEffect)
            return PrepareCrucibleBoneCorpses(player, session, gem, aim, current);
        if (SkillsFor(player).EffectId(gem.Effect) is CorpseBodyswapEffect or BodyswapTriggeredEffect)
        {
            var point = player.Area.Monsters.GetValueOrDefault(preferredTarget)?.Walk.Position(ProjectileWorldTime(player)) ?? aim;
            return PrepareTriggeredCorpseBodyswap(player, session, skill, gem, point, current);
        }
        if (SkillsFor(player).EffectId(gem.Effect) == BodyswapSacrificeEffect)
            return PrepareTriggeredBodyswap(player, session, skill, gem, aim, preferredTarget, current);
        if (TriggerGuardSpell(player, gem))
            return GuardAvailableForTrigger(player, AreaTime(player))
                ? () => StartTriggeredGuard(player, session, id, AreaTime(player)) : null;
        if (IsOfferingEffect(SkillsFor(player).EffectId(gem.Effect))
            && !CanTriggerOfferingLocked(player, gem, aim, preferredTarget, AreaTime(player)))
            return null;
        if (TriggerSummonSpell(player, gem))
            return () => session.Enqueue(() => ReleaseTriggeredSummon(player, session, id, aim, current, allowDead: allowDead));
        if (TimedAreaSpellEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            var sacrifice = new SacrificeUse(player, id, skill.Effect, skill.Gem, triggered: true);
            var critical = CaptureSkillCriticalRoll(player, id);
            return () =>
            {
                var origin = brandOrigin ?? player.Walk.Position(AreaTime(player));
                session.ScheduleTimedAreaSpell(skill, aim, 0, 0, 0xffff, current, critical, sacrifice, 1, 0, origin, allowDead);
                foreach (var area in SpellCascadeAreas(player, skill.Effect, gem.Stats, origin, aim))
                    session.ScheduleTimedAreaSpell(skill, area, 0, 0, 0xffff, current, critical, sacrifice, 1, 0, origin, allowDead);
            };
        }
        if (PlacedArcPayload(SkillsFor(player).EffectId(gem.Effect)))
            return () => ScheduleTriggeredArc(player, session, skill, aim, brandOrigin, current, preferredTarget, brandedTarget);
        if (IsStormCall(SkillsFor(player).EffectId(gem.Effect)))
        {
            var sacrifice = new SacrificeUse(player, id, skill.Effect, skill.Gem, triggered: true);
            var critical = CaptureSkillCriticalRoll(player, id);
            return () => session.Enqueue(() => TriggerStormCall(player, id, skill, aim, brandOrigin, critical, sacrifice, current, allowDead, brandedTarget));
        }
        if (IsFallingStorm(player, gem.Effect))
        {
            var use = new SacrificeUse(player, id, skill.Effect, skill.Gem, triggered: true);
            var critical = CaptureSkillCriticalRoll(player, id);
            return () =>
            {
                Schedule(aim);
                var origin = brandOrigin ?? player.Walk.Position(AreaTime(player));
                foreach (var area in SpellCascadeAreas(player, skill.Effect, gem.Stats, origin, aim))
                    Schedule(area);

                void Schedule((int X, int Y) at) =>
                    session.ScheduleFallingStorm(skill, at, 0, current, use, critical, brandedTarget: brandedTarget, triggered: true, allowDead: allowDead);
            };
        }
        if (UsesProjectileRuntime(gem.Effect))
        {
            var sacrifice = new SacrificeUse(player, id, skill.Effect, skill.Gem, triggered: true);
            var critical = CaptureSkillCriticalRoll(player, id);
            return () => session.Schedule(session.Runtime.Now, () => current() && sacrifice.Current, () =>
            {
                var use = CaptureGemProjectile(player, session, id, skill, aim, critical, from: brandOrigin, sacrifice: sacrifice);
                use = ClientDrawnVolley(player, session, id, skill, use, 0, 0);
                if (allowDead && use.CanEmit is not null)
                    use = use with { CanEmit = () => current() && sacrifice.Current };
                return use with { Payload = ((ProjectileOffense)use.Payload!) with { ClientPredicted = false, BrandedTarget = brandedTarget } };
            });
        }
        if (SpatialSpellEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            var sacrifice = new SacrificeUse(player, id, skill.Effect, skill.Gem, triggered: true);
            var critical = CaptureSkillCriticalRoll(player, id);
            return () => session.ScheduleSpatialSpell(skill, brandOrigin ?? player.Walk.Position(AreaTime(player)), aim, 0,
                current, sacrifice, critical, brandedTarget: brandedTarget, targetId: preferredTarget, allowDead: allowDead);
        }
        if (brandOrigin is { } origin && TriggerAreaSpell(player, gem))
            return () => session.Enqueue(() => AreaSkillHitForUse(null, player,
                id, skill, origin, aim, immediate: true, targetId: IsBloodTendrils(SkillsFor(player).EffectId(gem.Effect)) ? preferredTarget : 0,
                triggeredCurrent: current, brandedTarget: brandedTarget));
        return () => session.Enqueue(() => ReleaseTriggeredNonProjectile(player, session, id, aim, current, preferredTarget, allowDead));
    }

    static bool PlacedUtilityPayload(string? effect) =>
        effect is "FleshOffering" or "BoneOffering" or "SpiritOffering" or BloodOfferingEffect
        || IsContagionEffect(effect) || CurseCatalog.All.ContainsKey(effect ?? "");

    public static async Task ReleaseTriggeredNonProjectile(Player player, ProjectileSession session, ushort id,
        (int X, int Y) aim, Func<bool> current, uint preferredTarget = 0, bool allowDead = false)
    {
        var gem = SupportedSkill(player, id);
        var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == id);
        if (skill.Name is null || !current()) return;
        string effect = SkillsFor(player).EffectId(gem.Effect) ?? "";
        if (MinionUtility(effect) || CurseCatalog.All.ContainsKey(effect) || TriggerChaosDebuff(effect))
        {
            using (ProjectileMutation(player, advance: false))
            {
                if (!current() || !CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || (!allowDead && player.PlayerLife == 0)) return;
                CommitTriggeredUtilityLocked(player, id, gem, skill.Gem, effect, aim, AreaTime(player), fromPlacement: false, preferredTarget: preferredTarget);
            }
            if (MinionUtility(effect)) await PublishMinionOutcomes(player);
            else await EnemyDebuffsTick(player, AreaTime(player));
        }
        else if (TriggerBrandSpell(player, gem.Effect))
            await ResolveCastBrand(player, id, skill, aim, recoveryGeneration: null, current);
        else if (TriggerAreaSpell(player, gem))
            await AreaSkillHit(player, id, skill,
                player.Walk.Position(AreaTime(player)), aim, immediate: true,
                targetId: IsBloodTendrils(effect) ? preferredTarget : 0, triggeredCurrent: current);
    }

    static void CommitTriggeredUtilityLocked(Player player, ushort id, SupportedGem gem, uint gemObject,
        string effect, (int X, int Y) aim, double now, bool fromPlacement, double damageMore = 1, uint preferredTarget = 0)
    {
        if (MinionUtility(effect))
        {
            if (effect is "ConvocationOld" or "Convocation") RecallMinionsLocked(player, gem, now);
            else if (effect == "SignalPrey") SignalPreyLocked(player, id, gem, aim, preferredTarget, now);
            else StartOfferingLocked(player, id, gem, effect, aim, preferredTarget, now, fromPlacement: fromPlacement);
        }
        else if (CurseCatalog.All.TryGetValue(effect, out var curse))
        {
            var playerStats = CharacterPlayerStats(player);
            if (curse.Mark)
            {
                var nearby = fromPlacement ? player.Area.MonstersNear(aim, 60).Select(p => p.Value) : player.Area.Monsters.Values;
                var target = nearby.Where(m => m is { Hostile: true, Dead: false, Life: > 0, OwnerId: null }
                        && (!fromPlacement || Dist(m.Walk.Position(now), aim) <= 60 && !m.Asleep && !m.Invulnerable))
                    .OrderBy(m => Dist(m.Walk.Position(now), aim)).ThenBy(m => m.ObjectId).FirstOrDefault();
                if (target is not null)
                    ApplyCurseLocked(player, target, id, now, false, gem, playerStats, 0, 1, fromPlacement);
            }
            else
            {
                if (TryPlaceCursedGroundLocked(player, id, gem, aim, now, playerStats)) return;
                int radius = CurseRadius(player, id, false, gem, playerStats);
                var nearby = fromPlacement ? player.Area.MonstersNear(aim, radius).Select(p => p.Value) : player.Area.Monsters.Values;
                foreach (var monster in nearby)
                    if (Dist(monster.Walk.Position(now), aim) <= radius
                        && (!fromPlacement || monster is { OwnerId: null, Asleep: false, Invulnerable: false }))
                        ApplyCurseLocked(player, monster, id, now, false, gem, playerStats, 0, 1, fromPlacement);
            }
        }
        else if (!fromPlacement && IsBaneEffect(effect))
            BaneContactLocked(player, id, gem, aim, 1, ProjectileWorldTime(player));
        else if (ContagionCast(player, id, gem.Effect, gem, fromPlacement) is { } contagion)
            ApplyContagionLocked(player, aim, contagion with
            {
                DamagePerSecond = contagion.DamagePerSecond * damageMore,
                SpreadAo = ContagionSkinAo(player, gemObject),
            });
    }
}
