using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static bool TriggerChaosDebuff(string? effect) => IsBaneEffect(effect) || IsContagionEffect(effect);

    static bool TriggerBrandSpell(Player player, int effect) => IsBrandSkill(player, effect)
        && BrandFamilyOf(SkillsFor(player).EffectId(effect)) is not BrandFamily.Trigger;

    static bool TriggeredArrowRain(string? effect) => effect != ThunderstormEffect && ArrowRain(effect);

    static bool PlacedUtilityPayload(string? effect) =>
        effect is "FleshOffering" or "BoneOffering" or "SpiritOffering" or BloodOfferingEffect
        || IsContagionEffect(effect) || CurseCatalog.All.ContainsKey(effect ?? "");

    // Legacy availability wrapper used by the public capability profile (no skill instance): resolve through the gem's
    // inferred trigger family and the same source validation as the release path, never a permissive route scan.
    public static bool TriggerPayloadAvailable(Player player, SupportedGem gem) =>
        !SkillsFor(player).IsRetaliation(gem.Effect) && TriggerPayloadExecutableForGem(player, 0, gem);

    // Prepare without payment or a player action. The caller commits the primary cast's cost before release.
    internal static Action? PrepareTriggeredPayload(Player player, ProjectileSession session, ushort id,
        (int X, int Y) aim, Func<bool> current, (int X, int Y)? brandOrigin = null, SpawnedMonster? brandedTarget = null,
        uint triggerTarget = 0, bool allowDead = false, bool damageTaken = false, bool triggerbotsMayReplaceOrigin = false,
        TriggerSourceFamily family = TriggerSourceFamily.Spell)
    {
        // damageTaken is retained for out-of-tree caller compatibility; CDWT self-buffs now resolve through the
        // SelfBuff/RighteousFire routes and their family validation rather than a separate early branch.
        var gem = SupportedSkill(player, id);
        var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == id);
        if (skill.Name is null) return null;
        var resolution = ResolveTriggerPayload(player, id, gem, family);
        if (!resolution.Available || resolution.Route?.Prepare is null) return null;
        if (resolution.Route.WrapTriggerbots && (brandOrigin is null || triggerbotsMayReplaceOrigin)
            && TryWrapTriggerbotsPayload(player, session, id, aim, current, brandedTarget, triggerTarget,
                out var botRelease, allowDead, family))
            return botRelease;
        var context = new TriggerPayloadContext
        {
            Player = player,
            Session = session,
            SkillId = id,
            Skill = skill,
            Gem = gem,
            Aim = aim,
            Current = current,
            Family = family,
            BrandOrigin = brandOrigin,
            BrandedTarget = brandedTarget,
            PreferredTarget = triggerTarget != 0 ? triggerTarget : brandedTarget?.ObjectId ?? 0,
            AllowDead = allowDead,
            TriggerbotsMayReplaceOrigin = triggerbotsMayReplaceOrigin,
        };
        return resolution.Route.Prepare(context);
    }

    static Action? PrepareJunBloodRageRoute(TriggerPayloadContext ctx) =>
        () => ctx.Session.Enqueue(async () =>
        {
            if (ctx.Current()) await StartBloodRage(ctx.Player, ctx.SkillId);
        });

    static Action? PrepareWintryBlastRoute(TriggerPayloadContext ctx)
    {
        if (ctx.AllowDead || CharacterPlayerStats(ctx.Player).GetValueOrDefault(Stat.YourMovementSkillsAreDisabled) != 0)
            return null;
        return PrepareTriggeredWintryBlast(ctx.Player, ctx.Session, ctx.SkillId, ctx.Skill,
            ctx.PreferredTarget, ctx.Aim, ctx.Current, ctx.BrandedTarget);
    }

    static Action? PrepareFrostblinkRoute(TriggerPayloadContext ctx)
    {
        var player = ctx.Player;
        var gem = ctx.Gem;
        if (ctx.AllowDead) return null;
        var playerStats = CharacterPlayerStats(player);
        if (playerStats.GetValueOrDefault(Stat.YourMovementSkillsAreDisabled) != 0) return null;
        double now = ProjectileWorldTime(player);
        var origin = player.Walk.Position(now);
        var targetAim = ctx.Aim;
        if (ctx.PreferredTarget != 0 && player.Area.Monsters.TryGetValue(ctx.PreferredTarget, out var target)
            && target is { Hostile: true, Dead: false, Life: > 0 })
            targetAim = target.Walk.Position(now);
        else if (ctx.BrandedTarget is { } branded)
            targetAim = branded.Walk.Position(now);
        int travelPct = ActorScale.Saturate((long)gem.Stats.GetValueOrDefault(Stat.SkillMaximumTravelDistancePlusPct)
            + playerStats.GetValueOrDefault(Stat.SkillMaximumTravelDistancePlusPct));
        var landing = ctx.Family == TriggerSourceFamily.Automation
            ? ResolveAutomatedFrostblinkLanding(player, origin, gem, playerStats, now)
            : InstantLocationSkill.TryResolveLanding(player, origin, targetAim, travelPct,
                allowTerrainFallback: true, out var resolved) ? resolved : origin;
        return () =>
        {
            if (!ctx.Current() || player.PlayerLife == 0 || InTown(player)) return;
            double at = AreaTime(player);
            if (landing != origin)
            {
                player.Walk.TeleportForSkill(landing.X, landing.Y, at);
                ctx.Session.World(player.Id, InstanceProtocol.Teleport(player.Id, landing.X, landing.Y,
                    worldZ: InstanceProtocol.FollowTerrainZ), "triggered Frostblink landing");
            }
            RecordAcceptedGemUse(player, gem.Effect, landing, manualSkill: ctx.SkillId, triggered: true);
            if (SkillsFor(player).IsTravel(gem.Effect))
            {
                QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel);
                LoyaltyTravelSkillTriggered(player);
            }
            ctx.Session.Enqueue(async () =>
            {
                if (ctx.Current())
                    await FrostblinkAreas(player, ctx.Skill, origin, landing, null, triggeredCurrent: ctx.Current);
            });
        };
    }

    static Action? PrepareFlameDashRoute(TriggerPayloadContext ctx)
    {
        var player = ctx.Player;
        var gem = ctx.Gem;
        if (ctx.AllowDead || CharacterPlayerStats(player).GetValueOrDefault(Stat.YourMovementSkillsAreDisabled) != 0)
            return null;
        double now = ProjectileWorldTime(player);
        var origin = player.Walk.Position(now);
        var targetAim = ctx.Aim;
        if (ctx.PreferredTarget != 0 && player.Area.Monsters.TryGetValue(ctx.PreferredTarget, out var target)
            && target is { Hostile: true, Dead: false, Life: > 0 })
            targetAim = target.Walk.Position(now);
        else if (ctx.BrandedTarget is { } branded)
            targetAim = branded.Walk.Position(now);
        var landing = FlameDashLanding(player, origin, targetAim, ctx.SkillId, minRange: 25);
        if (landing == origin) return null;
        var critical = CaptureSkillCriticalRoll(player, ctx.SkillId);
        var sacrifice = new SacrificeUse(player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        return () => ctx.Session.Enqueue(async () =>
        {
            if (!ctx.Current() || player.PlayerLife == 0 || InTown(player)) return;
            var at = ProjectileWorldTime(player);
            var departure = player.Walk.Position(at);
            var to = FlameDashLanding(player, departure, targetAim, ctx.SkillId, minRange: 25);
            if (to == departure) return;
            if (await CommitTravelLanding(player, to, ctx.Current) is not { } from) return;
            player.Walk.Face(from, to);
            PlaceFlameDashGround(player, from, to, ctx.SkillId, gem.Effect, ProjectileWorldTime(player));
            await AreaSkillHit(player, ctx.SkillId, ctx.Skill, from, to, immediate: true,
                criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: ctx.Current);
        });
    }

    static Action? PrepareAmbushRoute(TriggerPayloadContext ctx) =>
        PrepareTriggeredAmbush(ctx.Player, ctx.Session, ctx.Gem, ctx.SkillId, ctx.PreferredTarget, ctx.Aim, ctx.Current);

    static Action? PrepareLightningWarpRoute(TriggerPayloadContext ctx)
    {
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () => ScheduleLightningWarp(ctx.Player, ctx.Skill, ctx.Aim, ctx.Current, critical, triggered: true);
    }

    static Action? PrepareBodyswapRoute(TriggerPayloadContext ctx)
    {
        var point = ctx.Player.Area.Monsters.GetValueOrDefault(ctx.PreferredTarget)
            ?.Walk.Position(ProjectileWorldTime(ctx.Player)) ?? ctx.Aim;
        return PrepareTriggeredCorpseBodyswap(ctx.Player, ctx.Session, ctx.Skill, ctx.Gem, point, ctx.Current);
    }

    static Action? PrepareBodyswapSacrificeRoute(TriggerPayloadContext ctx) =>
        PrepareTriggeredBodyswap(ctx.Player, ctx.Session, ctx.Skill, ctx.Gem, ctx.Aim, ctx.PreferredTarget, ctx.Current);

    static Action? PrepareCrucibleCloneArrowRoute(TriggerPayloadContext ctx) =>
        PrepareCrucibleCloneArrow(ctx.Player, ctx.Session, ctx.SkillId, ctx.Gem, ctx.Aim, ctx.Current,
            blink: SkillsFor(ctx.Player).EffectId(ctx.Gem.Effect) == BlinkArrowTriggeredEffect);

    static Action? PrepareCrucibleStanceSwapRoute(TriggerPayloadContext ctx) =>
        PrepareCrucibleStanceSwap(ctx.Player, ctx.Session, ctx.Current);

    static Action? PrepareCrucibleBoneCorpsesRoute(TriggerPayloadContext ctx) =>
        PrepareCrucibleBoneCorpses(ctx.Player, ctx.Session, ctx.Gem, ctx.Aim, ctx.Current);

    static Action? PrepareArrowRainRoute(TriggerPayloadContext ctx)
    {
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () =>
        {
            if (ctx.Current()) ReleaseArrowRain(ctx.Session, ctx.SkillId, ctx.Skill, ctx.Aim, critical, 0);
        };
    }

    static Action? PrepareZoneSpellRoute(TriggerPayloadContext ctx)
    {
        if (ctx.AllowDead) return null;
        string effectId = SkillsFor(ctx.Player).EffectId(ctx.Gem.Effect)!;
        return () => CastZoneSpell(ctx.Player, effectId, ctx.SkillId, ctx.Aim, ctx.Current);
    }

    static Action? PrepareSelfBuffRoute(TriggerPayloadContext ctx)
    {
        var player = ctx.Player;
        var gem = ctx.Gem;
        if (ctx.AllowDead) return null;
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        double now = AreaTime(player);
        if (effect == PlagueBearerEffect)
        {
            if (!CanUsePlagueBearerReadOnly(player, automated: true)) return null;
            return () => { if (ctx.Current()) TogglePlagueBearerLocked(player, ctx.SkillId, AreaTime(player), automated: true); };
        }
        if (effect == WitheringStepEffect)
        {
            double checkAt = Math.Max(now, ResourceEffectsTime(player));
            if (CharacterPlayerStats(player).GetValueOrDefault(Stat.YourMovementSkillsAreDisabled) != 0
                || !CanUseWitheringStepAt(player, checkAt)) return null;
            if (ctx.Family == TriggerSourceFamily.Automation)
                return () =>
                {
                    if (!ctx.Current()) return;
                    double at = AreaTime(player);
                    if (player.ProjectileRuntime is { Active: true } wsRuntime)
                        wsRuntime.AdvanceTo(Math.Max(wsRuntime.Runtime.Now,
                            GameServer.Core.Projectiles.ProjectileRuntime.Time(at)));
                    if (!CanUseWitheringStepLocked(player, at)) return;
                    StartWitheringStepLocked(player, ctx.SkillId, at);
                };
            return () => ctx.Session.Enqueue(async () =>
            {
                if (ctx.Current()) await CastSelfBuff(player, ctx.SkillId, gem.Effect);
            });
        }
        if (effect == BerserkEffect)
        {
            if (!CanStartBerserkReadOnly(player, ctx.SkillId, gem.Effect)) return null;
            if (ctx.Family == TriggerSourceFamily.Automation)
                return () => { if (ctx.Current()) StartBerserkLocked(player, ctx.SkillId, AreaTime(player)); };
            return () => ctx.Session.Enqueue(async () =>
            {
                if (ctx.Current()) await CastSelfBuff(player, ctx.SkillId, gem.Effect);
            });
        }
        if (effect == CorruptingFeverEffect)
        {
            if (ctx.Family == TriggerSourceFamily.Automation)
                return () => { if (ctx.Current()) StartCorruptingFeverLocked(player, ctx.SkillId, AreaTime(player)); };
            return () => ctx.Session.Enqueue(async () =>
            {
                if (ctx.Current()) await CastSelfBuff(player, ctx.SkillId, gem.Effect);
            });
        }
        if (SelfBuffRefused(player, gem.Effect, ctx.SkillId, triggered: true) is not null) return null;
        return () => ctx.Session.Enqueue(async () =>
        {
            if (ctx.Current()) await CastSelfBuff(player, ctx.SkillId, gem.Effect);
        });
    }

    static Action? PrepareRighteousFireRoute(TriggerPayloadContext ctx)
    {
        if (ctx.AllowDead || ctx.Player.RighteousFire is not null) return null;
        return () => ctx.Session.Enqueue(async () =>
        {
            if (ctx.Current())
                await ActivateRighteousFire(ctx.Player, ctx.SkillId, ctx.Gem.Effect, ctx.Gem.Level, ctx.Gem.Quality,
                    ctx.Gem.SourceGem?.TypeHash ?? 0);
        });
    }

    static Action? PrepareGuardRoute(TriggerPayloadContext ctx)
    {
        if (ctx.Family == TriggerSourceFamily.Automation
            && SelfBuffRefused(ctx.Player, ctx.Gem.Effect, ctx.SkillId, triggered: true) is not null) return null;
        return GuardAvailableForTrigger(ctx.Player, AreaTime(ctx.Player))
            ? () => StartTriggeredGuard(ctx.Player, ctx.Session, ctx.SkillId, AreaTime(ctx.Player)) : null;
    }

    static Action? PrepareMineDetonationRoute(TriggerPayloadContext ctx)
    {
        if (!CanDetonateMineForTrigger(ctx.Player, ctx.Aim, AreaTime(ctx.Player))) return null;
        return () => { if (ctx.Current()) DetonateMinesLocked(ctx.Player, AreaTime(ctx.Player), ctx.Aim); };
    }

    static Action? PrepareBrandRecallRoute(TriggerPayloadContext ctx)
    {
        if (ctx.Family == TriggerSourceFamily.Automation
            && (!BrandStates.TryGetValue(ctx.Player, out var brands) || !brands.Brands.Any(b => !b.CannotBeRecalled)))
            return null;
        return () => ctx.Session.Enqueue(async () =>
        {
            if (ctx.Current()) await CastBrandRecallFrom(ctx.Player, ctx.SkillId, ctx.Current, ctx.BrandOrigin);
        });
    }

    static Action? PrepareWarcryRoute(TriggerPayloadContext ctx) =>
        () => { if (ctx.Current()) UseWarcry(ctx.Player, ctx.Gem.Effect, ctx.Gem.Stats, ctx.SkillId, triggered: true); };

    static Action? PrepareBannerRoute(TriggerPayloadContext ctx)
    {
        if (!CanUseBanner(ctx.Player, ctx.SkillId)) return null;
        return () => ctx.Session.Enqueue(async () =>
        {
            if (ctx.Current()) await ToggleBanner(ctx.Player, ctx.SkillId, ctx.Current);
        });
    }

    static Action? PrepareBladefallRoute(TriggerPayloadContext ctx) =>
        () => { if (ctx.Current()) TryActivateBladefall(ctx.Player, ctx.SkillId, out _); };

    static Action? PrepareBrandRoute(TriggerPayloadContext ctx) => PrepareUtilityReleaseRoute(ctx);

    static Action? PrepareChaosDebuffRoute(TriggerPayloadContext ctx) => PrepareUtilityReleaseRoute(ctx);

    static Action? PrepareCurseRoute(TriggerPayloadContext ctx) => PrepareUtilityReleaseRoute(ctx);

    static Action? PrepareSummonRoute(TriggerPayloadContext ctx) =>
        () => ctx.Session.Enqueue(() => ReleaseTriggeredSummon(ctx.Player, ctx.Session, ctx.SkillId, ctx.Aim, ctx.Current,
            allowDead: ctx.AllowDead));

    static Action? PrepareMinionUtilityRoute(TriggerPayloadContext ctx)
    {
        string? effect = SkillsFor(ctx.Player).EffectId(ctx.Gem.Effect);
        if (IsOfferingEffect(effect)
            && !CanTriggerOfferingLocked(ctx.Player, ctx.Gem, ctx.Aim, ctx.PreferredTarget, AreaTime(ctx.Player)))
            return null;
        return PrepareUtilityReleaseRoute(ctx);
    }

    static Action PrepareUtilityReleaseRoute(TriggerPayloadContext ctx) =>
        () => ctx.Session.Enqueue(() => ReleaseTriggeredNonProjectile(ctx.Player, ctx.Session, ctx.SkillId, ctx.Aim,
            ctx.Current, ctx.PreferredTarget, ctx.AllowDead));

    static Action? PreparePortalRoute(TriggerPayloadContext ctx)
    {
        var portalOrigin = ctx.BrandOrigin ?? ctx.Player.Walk.Position(AreaTime(ctx.Player));
        string reason = ctx.AllowDead ? "Cast on Death Portal" : "triggered Portal";
        return () => ctx.Session.Enqueue(() => ctx.Current()
            ? GameEvents.RequestPortal(ctx.Player, portalOrigin.X, portalOrigin.Y, reason)
            : Task.CompletedTask);
    }

    static Action? PrepareConsecrateRoute(TriggerPayloadContext ctx) =>
        () => { if (ctx.Current()) ReleaseConsecrateLocked(ctx.Player, ctx.Session, ctx.Gem, ctx.BrandOrigin ?? ctx.Aim); };

    static Action? PrepareTimedAreaRoute(TriggerPayloadContext ctx)
    {
        var player = ctx.Player;
        var sacrifice = new SacrificeUse(player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(player, ctx.SkillId);
        return () =>
        {
            var origin = ctx.BrandOrigin ?? player.Walk.Position(AreaTime(player));
            ctx.Session.ScheduleTimedAreaSpell(ctx.Skill, ctx.Aim, 0, 0, 0xffff, ctx.Current, critical,
                sacrifice, 1, 0, origin, ctx.AllowDead);
            foreach (var area in SpellCascadeAreas(player, ctx.Skill.Effect, ctx.Gem.Stats, origin, ctx.Aim))
                ctx.Session.ScheduleTimedAreaSpell(ctx.Skill, area, 0, 0, 0xffff, ctx.Current, critical,
                    sacrifice, 1, 0, origin, ctx.AllowDead);
        };
    }

    static Action? PreparePlacedArcRoute(TriggerPayloadContext ctx) =>
        () => ScheduleTriggeredArc(ctx.Player, ctx.Session, ctx.Skill, ctx.Aim, ctx.BrandOrigin, ctx.Current,
            ctx.PreferredTarget, ctx.BrandedTarget);

    static Action? PrepareStormCallRoute(TriggerPayloadContext ctx)
    {
        var sacrifice = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () => ctx.Session.Enqueue(() => TriggerStormCall(ctx.Player, ctx.SkillId, ctx.Skill, ctx.Aim,
            ctx.BrandOrigin, critical, sacrifice, ctx.Current, ctx.AllowDead, ctx.BrandedTarget));
    }

    static Action? PrepareFallingStormRoute(TriggerPayloadContext ctx)
    {
        var use = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () =>
        {
            Schedule(ctx.Aim);
            var origin = ctx.BrandOrigin ?? ctx.Player.Walk.Position(AreaTime(ctx.Player));
            foreach (var area in SpellCascadeAreas(ctx.Player, ctx.Skill.Effect, ctx.Gem.Stats, origin, ctx.Aim))
                Schedule(area);

            void Schedule((int X, int Y) at) =>
                ctx.Session.ScheduleFallingStorm(ctx.Skill, at, 0, ctx.Current, use, critical,
                    brandedTarget: ctx.BrandedTarget, triggered: true, allowDead: ctx.AllowDead);
        };
    }

    static Action? PrepareProjectileRoute(TriggerPayloadContext ctx)
    {
        var sacrifice = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () => ctx.Session.Schedule(ctx.Session.Runtime.Now, () => ctx.Current() && sacrifice.Current, () =>
        {
            var use = CaptureGemProjectile(ctx.Player, ctx.Session, ctx.SkillId, ctx.Skill, ctx.Aim, critical,
                from: ctx.BrandOrigin, sacrifice: sacrifice);
            use = ClientDrawnVolley(ctx.Player, ctx.Session, ctx.SkillId, ctx.Skill, use, 0, 0);
            if (ctx.AllowDead && use.CanEmit is not null)
                use = use with { CanEmit = () => ctx.Current() && sacrifice.Current };
            return use with
            {
                Payload = ((ProjectileOffense)use.Payload!) with
                {
                    ClientPredicted = false,
                    BrandedTarget = ctx.BrandedTarget,
                }
            };
        });
    }

    static Action? PrepareSpatialRoute(TriggerPayloadContext ctx)
    {
        var sacrifice = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () => ctx.Session.ScheduleSpatialSpell(ctx.Skill,
            ctx.BrandOrigin ?? ctx.Player.Walk.Position(AreaTime(ctx.Player)), ctx.Aim, 0,
            ctx.Current, sacrifice, critical, brandedTarget: ctx.BrandedTarget, targetId: ctx.PreferredTarget,
            allowDead: ctx.AllowDead);
    }

    static Action? PrepareDarkBargainRoute(TriggerPayloadContext ctx)
    {
        if (ctx.AllowDead) return null;
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        var sacrifice = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        return () =>
        {
            if (ctx.Current())
                ctx.Session.Enqueue(() => DarkBargainTriggeredCast(ctx.Player, ctx.Session, ctx.SkillId, ctx.Skill,
                    ctx.Aim, ctx.Current, sacrifice, critical, ctx.BrandOrigin));
        };
    }

    static Action? PrepareAfflictionRoute(TriggerPayloadContext ctx) =>
        () =>
        {
            if (ctx.Current())
                ctx.Session.Enqueue(() =>
                {
                    if (ctx.Current()) ReleaseAffliction(ctx.Player, ctx.Gem, ctx.Aim, ctx.Current);
                    return Task.CompletedTask;
                });
        };

    static Action? PrepareHitSpellRoute(TriggerPayloadContext ctx)
    {
        var player = ctx.Player;
        var session = ctx.Session;
        string? effect = SkillsFor(player).EffectId(ctx.Gem.Effect);
        if (ctx.BrandOrigin is { } origin)
            return () => session.Enqueue(() => ctx.Current() && ctx.Skill.Name is not null
                ? AreaSkillHitForUse(null, player, ctx.SkillId, ctx.Skill,
                    origin, ctx.Aim, immediate: true,
                    targetId: IsBloodTendrils(effect) ? ctx.PreferredTarget : 0,
                    triggeredCurrent: ctx.Current, brandedTarget: ctx.BrandedTarget)
                : Task.CompletedTask);
        return () => session.Enqueue(() => ctx.Current() && ctx.Skill.Name is not null
            ? AreaSkillHit(player, ctx.SkillId, ctx.Skill,
                player.Walk.Position(AreaTime(player)), ctx.Aim, immediate: true,
                targetId: IsBloodTendrils(effect) ? ctx.PreferredTarget : 0,
                triggeredCurrent: ctx.Current)
            : Task.CompletedTask);
    }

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
