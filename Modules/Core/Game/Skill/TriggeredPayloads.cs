using GameServer.Core.Projectiles;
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

    // Legacy availability wrapper used by the capability profile (no skill instance): resolve through the gem's
    // inferred trigger family and the same source validation as the release path.
    // Capability-matrix representatives must carry the gem's actual trigger support/stat (or a synthetic WornGrant
    // for item-grant worn effects); a bare gem with no trigger support/WornGrant intentionally has no ItemGrant route.
    public static bool TriggerPayloadAvailable(Player player, SupportedGem gem) =>
        !SkillsFor(player).IsRetaliation(gem.Effect) && TriggerPayloadExecutableForGem(player, 0, gem);

    // Prepare without payment or a player action. The caller commits the primary cast's cost before release.
    internal static Action? PrepareTriggeredPayload(Player player, ProjectileSession session, ushort id,
        (int X, int Y) aim, Func<bool> current, (int X, int Y)? brandOrigin = null, SpawnedMonster? brandedTarget = null,
        uint triggerTarget = 0, bool allowDead = false, bool damageTaken = false, bool triggerbotsMayReplaceOrigin = false,
        TriggerSourceFamily family = TriggerSourceFamily.Spell, TriggerPayloadOptions? options = null)
    {
        // damageTaken is retained for out-of-tree caller compatibility; CDWT self-buffs now resolve through the
        // SelfBuff/RighteousFire routes and their family validation rather than a separate early branch.
        var gem = SupportedSkill(player, id);
        var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == id);
        if (skill.Name is null) return null;
        var resolution = ResolveTriggerPayload(player, id, gem, family);
        if (!resolution.Available || resolution.Route?.Prepare is null) return null;
        var opts = options ?? DefaultTriggerPayloadOptions;
        if (resolution.Route.WrapTriggerbots && opts.WrapTriggerbots && (brandOrigin is null || triggerbotsMayReplaceOrigin)
            && TryWrapTriggerbotsPayload(player, session, id, aim, current, brandedTarget, triggerTarget,
                out var botRelease, allowDead, family, opts))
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
            Options = opts,
        };
        return resolution.Route.Prepare(context);
    }

    static Action? PrepareJunBloodRageRoute(TriggerPayloadContext ctx) =>
        () => ctx.Session.Enqueue(async () =>
        {
            if (ctx.Current()) await StartBloodRage(ctx.Player, ctx.SkillId);
        });

    // Pacts are Triggerable: a triggered one empowers and burdens as a cast one does, without its cast time. A Pact draws
    // nothing of its own: the client gives it its charges when its action ends, so it needs the action (0x1ce) to
    // empower the next spells it draws (Pact of Beidat's spiral). Triggered, so the client takes it although the skill is
    // skill_unusable by hand (0x141ef22b0). A driver that announces its own action (linked triggers, Focus) binds the token.
    static Action? PreparePactRoute(TriggerPayloadContext ctx)
    {
        if (ctx.AllowDead) return null;
        if (ctx.Options.ActionToken is { HasAction: false } pending) pending.MarkSelfAnnounced();
        return () =>
        {
            var player = ctx.Player;
            if (!ctx.Current())
            {
                if (ctx.Options.ActionToken is { HasAction: false, CooldownTicket: { } cancelled })
                    ReleaseCancelledTriggerCooldown(player, ctx.Session, cancelled);
                return;
            }
            if (ctx.Options.ActionToken is not { HasAction: true })
            {
                bool lockstep = player.Connection.LockstepClient;
                bool lockstepFrame = lockstep && InAreaFrame(player);
                ushort sequence = NextTriggeredActionSequence(player);
                ctx.Options.ActionToken?.Bind(sequence);
                var action = InstanceProtocol.InstantAction(player.Id, ctx.SkillId, ctx.Aim.X, ctx.Aim.Y,
                    sequence: sequence, flags: lockstep ? (ushort)0x101 : (ushort)0, triggered: true);
                var ticket = ctx.Options.ActionToken?.CooldownTicket;
                PublishTriggeredAction(player, ctx.Session, action,
                    $"0x01ce trigger casts Pact 0x{ctx.SkillId:x4} at {ctx.Aim}",
                    afterSend: ticket is null ? null
                        : () => FinishAnnouncedTriggerCooldownAsync(player, ctx.Session, ticket, afterAsyncSend: !lockstepFrame));
            }
            StartPact(ctx.Session, ctx.SkillId, ctx.Gem, ctx.Aim);
        };
    }

    static Action? PrepareWintryBlastRoute(TriggerPayloadContext ctx)
    {
        if (ctx.AllowDead || CharacterPlayerStats(ctx.Player).GetValueOrDefault(Stat.YourMovementSkillsAreDisabled) != 0)
            return null;
        return PrepareTriggeredWintryBlast(ctx.Player, ctx.Session, ctx.SkillId, ctx.Skill,
            ctx.PreferredTarget, ctx.Aim, ctx.Current, ctx.BrandedTarget);
    }

    static (int X, int Y) TriggeredTargetAim(Player player, TriggerPayloadContext ctx, double now)
    {
        if (ctx.PreferredTarget != 0 && player.Area.Monsters.TryGetValue(ctx.PreferredTarget, out var target)
            && target is { Hostile: true, Dead: false, Life: > 0, NonTargetable: false })
            return target.Walk.Position(now);
        if (ctx.BrandedTarget is { } branded) return branded.Walk.Position(now);
        return ctx.Aim;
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
        var targetAim = TriggeredTargetAim(player, ctx, now);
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
            // IceDash's nearby-enemy recovery belongs to the trigger source's cooldown ledger/ticket. It is always
            // invoked (zero included) so ticket/ledger state synchronizes uniformly; triggerbot wrapping gates it once.
            ctx.Options.FrostblinkRecovery?.Invoke(
                FrostblinkRecoveryBonus(player, ctx.SkillId, gem.Effect, origin, landing));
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
        var targetAim = TriggeredTargetAim(player, ctx, now);
        if (!TryResolveFlameDashDestination(player, ctx.SkillId, origin, targetAim, out _)) return null;
        var critical = CaptureSkillCriticalRoll(player, ctx.SkillId);
        var sacrifice = new SacrificeUse(player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        return () => ctx.Session.Enqueue(async () =>
        {
            if (!ctx.Current() || player.PlayerLife == 0 || InTown(player)) return;
            var at = ProjectileWorldTime(player);
            var departure = player.Walk.Position(at);
            if (!TryResolveFlameDashDestination(player, ctx.SkillId, departure, targetAim, out var to)) return;
            if (await CommitTravelLanding(player, to, ctx.Current) is not { } from) return;
            RecordFlameDashTravelUse(player, gem, ctx.SkillId, to, AreaTime(player));
            RegisterFlameDashGround(player, ctx.SkillId, gem, from, to, ProjectileWorldTime(player));
            // 0x02c8 only updates the client's current action: emit it with the driver's 0x01ce sequence, and skip
            // the segment record for trigger sources that announce no matching action record.
            if (ctx.Options.ActionToken is { HasAction: true } action)
                EmitFlameDashGroundSegment(player, ctx.Session, ctx.SkillId, gem, from, to, action.Sequence,
                    $"0x02c8 triggered Flame Dash burning ground ({from.X}, {from.Y}) -> ({to.X}, {to.Y})");
            await AreaSkillHit(player, ctx.SkillId, ctx.Skill, from, to, immediate: true,
                criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: ctx.Current);
        });
    }

    static Action? PrepareAmbushRoute(TriggerPayloadContext ctx) =>
        PrepareTriggeredAmbush(ctx.Player, ctx.Session, ctx.Gem, ctx.SkillId, ctx.PreferredTarget, ctx.Aim, ctx.Current);

    static Action? PrepareLightningWarpRoute(TriggerPayloadContext ctx)
    {
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () => ScheduleLightningWarp(ctx.Player, ctx.Skill, ctx.Aim, ctx.Current, critical, triggered: true, volley: ctx.Options.WarpVolley);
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
        SkillCriticalRoll? captured = ctx.Options.CriticalRollFactory is null
            ? CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId) : null;
        return () =>
        {
            if (!ctx.Current())
            {
                ctx.Options.ReleaseCompleted?.Invoke(false);
                return;
            }
            var critical = ctx.Options.CriticalRollFactory is { } factory ? factory() : captured!;
            ReleaseArrowRain(ctx.Session, ctx.SkillId, ctx.Skill, ctx.Aim, critical, 0,
                transform: ctx.Options.OffenseTransform,
                podDamageFactor: ctx.Options.ArrowRainPodDamageFactor,
                additionalArrows: TakeMinionArrows(ctx.Player, MinionArrowsFor(ctx.Player, ctx.Gem.Effect)));
            ctx.Options.ReleaseCompleted?.Invoke(true);
        };
    }

    static Action? PrepareZoneSpellRoute(TriggerPayloadContext ctx)
    {
        if (ctx.AllowDead) return null;
        string effectId = SkillsFor(ctx.Player).EffectId(ctx.Gem.Effect)!;
        if (effectId == PetrificationStatueEffect)
            return () => _ = CastPetrificationStatue(ctx.Player, ctx.SkillId, ctx.Aim, ctx.Current);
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
        if (ctx.AllowDead || ctx.Player.RighteousFire is not null
            || RighteousFireRequiresMana(ctx.Player, ctx.Gem.Effect)) return null;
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
        return () => { if (ctx.Current()) DetonateMinesLocked(ctx.Player, AreaTime(ctx.Player), ctx.Aim, ctx.SkillId); };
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
        if (!CanUseBanner(ctx.Player, ctx.SkillId, triggered: true)) return null;
        return () => ctx.Session.Enqueue(async () =>
        {
            if (ctx.Current()) await ToggleBanner(ctx.Player, ctx.SkillId, ctx.Current, triggered: true);
        });
    }

    static Action? PrepareBladefallRoute(TriggerPayloadContext ctx) =>
        () => { if (ctx.Current()) TryActivateBladefall(ctx.Player, ctx.SkillId, out _); };

    static Action? PrepareBrandRoute(TriggerPayloadContext ctx) => PrepareUtilityReleaseRoute(ctx);

    static Action? PrepareChaosDebuffRoute(TriggerPayloadContext ctx) => PrepareUtilityReleaseRoute(ctx);

    static Action? PrepareCurseRoute(TriggerPayloadContext ctx)
    {
        var player = ctx.Player;
        string? effect = SkillsFor(player).EffectId(ctx.Gem.Effect);
        if (effect is null || !CurseCatalog.All.ContainsKey(effect)) return null;
        if (ctx.Options.CurseTarget is null && ctx.Options.CurseCascadeFrom is null)
            return PrepareUtilityReleaseRoute(ctx);
        var target = ctx.Options.CurseTarget;
        bool fromPlacement = ctx.Options.CurseFromPlacement;
        var cascadeFrom = ctx.Options.CurseCascadeFrom;
        double? at = ctx.Options.At;
        return () =>
        {
            if (!ctx.Current()) return;
            ReleaseCursePayloadLocked(player, ctx.SkillId, ctx.Gem, effect, ctx.Aim, ctx.PreferredTarget,
                target, at ?? AreaTime(player), fromPlacement, cascadeFrom);
        };
    }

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
                sacrifice, 1, 0, origin, ctx.AllowDead, extraUnnerveOnHit: ctx.Options.UnnerveOnHit);
            foreach (var area in SpellCascadeAreas(player, ctx.Skill.Effect, ctx.Gem.Stats, ctx.Options.CascadeOrigin ?? origin, ctx.Aim))
                ctx.Session.ScheduleTimedAreaSpell(ctx.Skill, area, 0, 0, 0xffff, ctx.Current, critical,
                    sacrifice, 1, 0, origin, ctx.AllowDead, extraUnnerveOnHit: ctx.Options.UnnerveOnHit);
        };
    }

    static Action? PreparePlacedArcRoute(TriggerPayloadContext ctx) =>
        () => ScheduleTriggeredArc(ctx.Player, ctx.Session, ctx.Skill, ctx.Aim, ctx.BrandOrigin, ctx.Current,
            ctx.PreferredTarget, ctx.BrandedTarget, extraUnnerveOnHit: ctx.Options.UnnerveOnHit);

    static Action? PrepareStormCallRoute(TriggerPayloadContext ctx)
    {
        var sacrifice = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () => ctx.Session.Enqueue(() => TriggerStormCall(ctx.Player, ctx.SkillId, ctx.Skill, ctx.Aim,
            ctx.BrandOrigin, critical, sacrifice, ctx.Current, ctx.AllowDead, ctx.BrandedTarget,
            extraUnnerveOnHit: ctx.Options.UnnerveOnHit));
    }

    static Action? PrepareFallingStormRoute(TriggerPayloadContext ctx)
    {
        var use = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () =>
        {
            Schedule(ctx.Aim);
            var origin = ctx.BrandOrigin ?? ctx.Player.Walk.Position(AreaTime(ctx.Player));
            foreach (var area in SpellCascadeAreas(ctx.Player, ctx.Skill.Effect, ctx.Gem.Stats, ctx.Options.CascadeOrigin ?? origin, ctx.Aim))
                Schedule(area);

            void Schedule((int X, int Y) at) =>
                ctx.Session.ScheduleFallingStorm(ctx.Skill, at, 0, ctx.Current, use, critical,
                    brandedTarget: ctx.BrandedTarget, triggered: true, allowDead: ctx.AllowDead,
                    extraUnnerveOnHit: ctx.Options.UnnerveOnHit);
        };
    }

    // Triggered projectile spells whose native action spawns their own projectiles (Frostbolt, Spark, Fireball, etc.)
    // announce 0x01ce (triggered: true) so the client creates and detaches its native projectile action — which Ice Nova
    // of Frostbolts (0x141c02310) and Vortex (0x141bc7db0) require in [Actor + 0x1e8..0x1f0] to expand on triggered bolts.
    // Defer lockstep cooldown reconciliation (0x02bc) past the frame that writes the announced 0x01ce so the client
    // consumes the native skill use first; only schedule the next-frame timer when a refresh is actually dirty.
    static void ScheduleDeferredNativeCooldownRefresh(Player player, CooldownUseTicket ticket)
    {
        if (!player.Connection.LockstepClient || !InAreaFrame(player)) return;
        ticket.DeferNativeRefreshUntil(player.Connection.ServerFrame + 1);
        if (ticket.NeedsNativeRefresh)
            AfterSeconds(player, 0, () =>
            {
                if (player.ProjectileActive(ticket.ProjectileEpoch)) _ = SendNativeCooldownRefresh(player);
            });
    }

    static void PublishTriggeredAction(Player player, ProjectileSession session, byte[] action, string log,
        Func<Task>? afterSend = null)
    {
        if (player.Connection.LockstepClient && InAreaFrame(player))
        {
            _ = SendWorldRecord(player, player.Id, action, log);
            if (afterSend is not null) _ = afterSend();
        }
        else
            session.Enqueue(async () =>
            {
                await SendWorldRecord(player, player.Id, action, log);
                if (afterSend is not null) await afterSend();
            });
    }

    static void AttachSelfAnnouncedCooldown(Player player, ushort skillId, CooldownUseTicket ticket,
        TriggeredActionToken actionToken, bool callerAnnounces = false)
    {
        bool selfAnnounce = actionToken.WillSelfAnnounce;
        bool clientAction = callerAnnounces || selfAnnounce;
        if (selfAnnounce)
        {
            actionToken.AttachCooldown(ticket);
            ticket.HoldNativeRefresh();
        }
        ticket.CommitNativeUse(player, skillId, synchronizeProgress: !clientAction || !player.Connection.LockstepClient);
    }

    static async Task FinishAnnouncedTriggerCooldownAsync(Player player, ProjectileSession session,
        CooldownUseTicket ticket, bool afterAsyncSend)
    {
        bool lockstepFrame = !afterAsyncSend && player.Connection.LockstepClient && InAreaFrame(player);
        ticket.ReleaseNativeRefresh(lockstepFrame ? player.Connection.ServerFrame + 1 : 0);
        if (!ticket.NeedsNativeRefresh) return;
        if (lockstepFrame)
            AfterSeconds(player, 0, () =>
            {
                if (player.ProjectileActive(ticket.ProjectileEpoch)) _ = SendNativeCooldownRefresh(player);
            });
        else if (afterAsyncSend)
            await SendNativeCooldownRefresh(player);
        else
            session.Enqueue(() => SendNativeCooldownRefresh(player));
    }

    static void ReleaseCancelledTriggerCooldown(Player player, ProjectileSession session, CooldownUseTicket ticket)
    {
        ticket.RequestNativeProgress();
        _ = FinishAnnouncedTriggerCooldownAsync(player, session, ticket, afterAsyncSend: false);
    }

    static Action? PrepareProjectileRoute(TriggerPayloadContext ctx)
    {
        var sacrifice = ctx.Options.UseSacrifice
            ? new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true) : null;
        SkillCriticalRoll? captured = ctx.Options.CriticalRollFactory is null
            ? CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId) : null;
        bool Valid() => ctx.Current() && (sacrifice is null || sacrifice.Current);
        bool clientSpell = ctx.Options.ClientDrawnVolley
            && ctx.Options.AllowClientProjectileAction
            && !(ctx.AllowDead && ctx.Player.PlayerLife == 0)
            && SkillsFor(ctx.Player).IsSpell(ctx.Gem.Effect);
        if (clientSpell && ctx.Options.ActionToken is { HasAction: false } pendingToken)
            pendingToken.MarkSelfAnnounced();
        bool cooldownSettled = false;
        void SettleCooldown(bool cancelled)
        {
            if (cooldownSettled || !clientSpell || ctx.Options.ActionToken?.CooldownTicket is not { } ticket) return;
            cooldownSettled = true;
            if (cancelled) ReleaseCancelledTriggerCooldown(ctx.Player, ctx.Session, ticket);
            else _ = FinishAnnouncedTriggerCooldownAsync(ctx.Player, ctx.Session, ticket, afterAsyncSend: false);
        }
        Task SettleCooldownAfterSendAsync(bool lockstepFrame)
        {
            if (cooldownSettled || !clientSpell || ctx.Options.ActionToken?.CooldownTicket is not { } ticket)
                return Task.CompletedTask;
            cooldownSettled = true;
            return FinishAnnouncedTriggerCooldownAsync(ctx.Player, ctx.Session, ticket, afterAsyncSend: !lockstepFrame);
        }
        void EmitAction(ushort sequence)
        {
            var player = ctx.Player;
            bool lockstep = player.Connection.LockstepClient;
            bool lockstepFrame = lockstep && InAreaFrame(player);
            ctx.Options.ActionToken?.Bind(sequence);
            var action = InstanceProtocol.InstantAction(player.Id, ctx.SkillId, ctx.Aim.X, ctx.Aim.Y,
                origin: ctx.BrandOrigin, sequence: sequence, flags: lockstep ? (ushort)0x101 : (ushort)0, triggered: true);
            PublishTriggeredAction(player, ctx.Session, action,
                $"0x01ce trigger casts projectile 0x{ctx.SkillId:x4} at {ctx.Aim}",
                afterSend: () => SettleCooldownAfterSendAsync(lockstepFrame));
        }
        ProjectileUse? Build(out Action? announce)
        {
            announce = null;
            bool willPredict = clientSpell;
            ushort sequence = 0;
            bool emitNewAction = false;
            var critical = ctx.Options.CriticalRollFactory is { } factory ? factory() : captured!;
            var use = CaptureGemProjectile(ctx.Player, ctx.Session, ctx.SkillId, ctx.Skill, ctx.Aim, critical, weaponHand: null,
                from: ctx.BrandOrigin, sacrifice: sacrifice,
                additionalArrows: TakeMinionArrows(ctx.Player, MinionArrowsFor(ctx.Player, ctx.Gem.Effect)));
            if (clientSpell)
            {
                if (ctx.Options.ActionToken is { HasAction: true } existing)
                {
                    if (ctx.BrandOrigin is null) sequence = existing.Sequence;
                    else willPredict = false;
                }
                else if (use.Payload is ProjectileOffense { ClientPredicted: true })
                {
                    sequence = NextTriggeredActionSequence(ctx.Player);
                    emitNewAction = true;
                }
                else willPredict = false;
            }
            if (ctx.Options.ClientDrawnVolley)
                use = ClientDrawnVolley(ctx.Player, ctx.Session, ctx.SkillId, ctx.Skill, use, sequence, 0,
                    customOrigin: ctx.BrandOrigin is not null);
            if (ctx.AllowDead && use.CanEmit is not null)
                use = use with { CanEmit = Valid };
            var offense = (ProjectileOffense)use.Payload!;
            if (ctx.Options.OffenseTransform is { } transform) offense = transform(offense);
            if (ctx.Options.UnnerveOnHit)
            {
                var updated = new Dictionary<uint, int>(offense.SkillStats)
                {
                    [Stat.ChanceToUnnerveOnHitPct] = 100,
                };
                offense = offense with { SkillStats = updated };
            }
            bool predicted = willPredict && offense.ClientPredicted;
            if (predicted && emitNewAction)
            {
                ushort emitSequence = sequence;
                announce = () => EmitAction(emitSequence);
            }
            else if (clientSpell && ctx.Options.ActionToken is { HasAction: false })
            {
                var fallback = ctx.Options.ActionToken.FallbackAnnounce;
                announce = () =>
                {
                    if (fallback is not null)
                    {
                        bool lockstepFrame = ctx.Player.Connection.LockstepClient && InAreaFrame(ctx.Player);
                        fallback(() => SettleCooldownAfterSendAsync(lockstepFrame));
                    }
                    else SettleCooldown(cancelled: true);
                };
            }
            return use with
            {
                Sequence = predicted ? sequence : use.Sequence,
                Payload = offense with
                {
                    ClientPredicted = predicted,
                    ActionSequence = predicted ? sequence : offense.ActionSequence,
                    BrandedTarget = ctx.BrandedTarget,
                }
            };
        }
        if (ctx.Options.ImmediateProjectileRelease)
            return () =>
            {
                if (!ctx.Session.Active || !Valid())
                {
                    SettleCooldown(cancelled: true);
                    ctx.Options.ReleaseCompleted?.Invoke(false);
                    return;
                }
                if (Build(out var announce) is { } use && use.Profile is not { Count: 0, LaunchArea: null })
                {
                    announce?.Invoke();
                    ctx.Session.ReleaseNow(use);
                    ctx.Options.ReleaseCompleted?.Invoke(true);
                }
                else
                {
                    SettleCooldown(cancelled: true);
                    ctx.Options.ReleaseCompleted?.Invoke(false);
                }
            };
        return () =>
        {
            Action? announce = null;
            ctx.Session.Schedule(ctx.Session.Runtime.Now, Valid, () =>
            {
                announce = null;
                return Build(out announce);
            }, released: null, beforeRelease: () => announce?.Invoke(), aborted: () => SettleCooldown(cancelled: true));
        };
    }

    static Action? PrepareSpatialRoute(TriggerPayloadContext ctx)
    {
        var sacrifice = new SacrificeUse(ctx.Player, ctx.SkillId, ctx.Skill.Effect, ctx.Skill.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(ctx.Player, ctx.SkillId);
        return () =>
        {
            var origin = ctx.BrandOrigin ?? ctx.Player.Walk.Position(AreaTime(ctx.Player));
            foreach (var area in SpellCascadeAreas(ctx.Player, ctx.Skill.Effect, ctx.Gem.Stats, ctx.Options.CascadeOrigin ?? origin, ctx.Aim).Prepend(ctx.Aim))
                ctx.Session.ScheduleSpatialSpell(ctx.Skill, origin, area, 0, ctx.Current, sacrifice, critical,
                    brandedTarget: ctx.BrandedTarget, targetId: area == ctx.Aim ? ctx.PreferredTarget : 0,
                    allowDead: ctx.AllowDead, extraUnnerveOnHit: ctx.Options.UnnerveOnHit, triggeredOrigin: ctx.BrandOrigin);
        };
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
                    ctx.Aim, ctx.Current, sacrifice, critical, ctx.BrandOrigin, extraUnnerveOnHit: ctx.Options.UnnerveOnHit));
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
                    triggeredCurrent: ctx.Current, brandedTarget: ctx.BrandedTarget,
                    extraUnnerveOnHit: ctx.Options.UnnerveOnHit)
                : Task.CompletedTask);
        return () => session.Enqueue(() => ctx.Current() && ctx.Skill.Name is not null
            ? AreaSkillHitForUse(null, player, ctx.SkillId, ctx.Skill,
                player.Walk.Position(AreaTime(player)), ctx.Aim, immediate: true,
                targetId: IsBloodTendrils(effect) ? ctx.PreferredTarget : 0,
                triggeredCurrent: ctx.Current, extraUnnerveOnHit: ctx.Options.UnnerveOnHit)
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
        else if (IsBrandsurgeEffect(effect))
            await ReleaseBrandsurge(player, id, gem, aim, current);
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
                var target = nearby.Where(m => m is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, NonTargetable: false }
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
                    if (Dist(monster.Walk.Position(now), aim) <= radius && !monster.NonTargetable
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
