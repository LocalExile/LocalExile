using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    // Freeze and shock read the skill's panel inputs at contact. Ignite takes its chance at release.
    // Keep projectile-only bonuses off the cached gem, which a melee stage can also use.
    static IReadOnlyDictionary<uint, int> ProjectileAilmentStats(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int> own)
    {
        Dictionary<uint, int>? projected = null;
        Add(Stat.ProjectileIgniteChancePct, Stat.BaseChanceToIgnitePct);
        Add(Stat.ProjectileFreezeChancePct, Stat.BaseChanceToFreezePct);
        Add(Stat.ProjectileShockChancePct, Stat.BaseChanceToShockPct);
        return projected ?? own;

        void Add(uint source, uint target)
        {
            long bonus = (long)player.GetValueOrDefault(source) + own.GetValueOrDefault(source);
            if (bonus == 0) return;
            projected ??= new(own);
            projected[target] = ActorScale.Saturate(own.GetValueOrDefault(target) + bonus);
        }
    }

    /// <summary>ItemClasses row 13 is Bow. A gem skill fires arrows only while the active main hand is a bow; its
    /// additional-arrow stats use the native arrow alias rather than the generic projectile count alone.</summary>
    public const int BowClassRow = 13;

    public static bool ArrowsFor(Player player, int effect) =>
        ActiveMainHand(player)?.Type?.Class == "Bow" && SkillsFor(player).IsAttack(effect)
            && SkillsFor(player).EffectStats(effect, 1).Any(s => s.Item1 == Stat.SkillCanFireArrows && s.Item2 != 0);

    // The resolved snapshot already contains the qualified active hand and the supported skill's flags.
    static bool FiresArrows(int effect, int mainHandType, int capability) =>
        mainHandType == WeaponTypeStats.Bow && capability != 0 && Skills.IsAttack(effect);

    public static bool ArrowsForSkill(int effect) =>
        Skills.IsAttack(effect) && Skills.WeaponRestrictions(effect).Contains(BowClassRow);

    /// <summary>Tornado Shot's primary arrow travels only to the targeted location, then releases its child group;
    /// it must not keep flying to the generic projectile range. Arrow Nova's payload arrow lands at the aim before its
    /// volley, so it stops there too. Other projectiles keep their full range.</summary>
    public static double PrimaryRange(string? effect, double range, double targetDistance, bool toTarget = false) =>
        // Caustic Arrow stops and bursts at the aimed point, where the client draws its impact (live 2026-11-17).
        toTarget || IsCreepingFrost(effect) || effect is "TornadoShot" or "TornadoShotAltX" or "TornadoShotAltY"
            || effect?.StartsWith("CausticArrow", StringComparison.Ordinal) == true
            ? Math.Min(range, Math.Max(.001, targetDistance)) : range;

    /// <summary>The shared client fan for a multi-arrow use. Attack gems and ordinary bow shots otherwise used the
    /// fixed 30-degree server spread, which could send an arrow past the point where the client's own arrow burst.</summary>
    public static ProjectileProfile NativeVolley(ProjectileProfile profile, Func<uint, int> get)
    {
        int points = get(Stat.SupportParallelProjectileNumberOfPointsPerSide);
        if (points > 0 && !profile.Lobbed && profile.NativeVolley?.Angles is null)
        {
            int gap = Math.Max(get(Stat.VirtualAdditionalProjectilesFireParallelXDist),
                Math.Max(get(Stat.VolleyAdditionalProjectilesFireParallelXDist), get(Stat.GreaterVolleyAdditionalProjectilesFireParallelXDist)));
            double lateral = gap * Math.Max(0, 1 + get(Stat.ParallelProjectileFiringPointXDistPlusPct) / 100d);
            bool arrows = get(Stat.MainHandWeaponType) == WeaponTypeStats.Bow && get(Stat.SkillCanFireArrows) != 0;
            return profile with
            {
                NativeVolley = null,
                ParallelOrigins = new(points, lateral / WorldUnits.PerCell, get(Stat.AdditionalProjectilesFireParallelYDist) / WorldUnits.PerCell)
                {
                    PierceFirst = arrows && get(Stat.ArrowsFromFirstFiringPointAlwaysPierce) != 0,
                    ForkSecond = arrows && get(Stat.ArrowsFromSecondFiringPointFork) != 0,
                    ReturnThird = arrows && get(Stat.ArrowsFromThirdFiringPointReturn) != 0,
                    ChainFourth = arrows ? get(Stat.ArrowsFromFourthFiringPointAdditionalChains) : 0,
                },
            };
        }
        if (points > 0) return profile;
        return profile with
        {
            NativeVolley = new()
            {
                Width = get(Stat.TotalProjectileSpreadAngleOverride) is > 0 and var width
                    ? width / 10.869565 : 60 / 10.869565,
                FixedDegrees = get(Stat.ProjectileRemoveDefaultSpread) != 0 ? -1
                    : get(Stat.FixedProjectileSpread) is int spread and not 0 ? spread
                    : profile.NativeVolley?.FixedDegrees == -1 ? -1 : 0,
                SpreadPercent = get(Stat.MultipleProjectilesProjectileSpreadPlusPct),
                Nova = profile.NativeVolley?.Nova == true || get(Stat.ProjectilesNova) != 0
            }
        };
    }

    /// <summary>Applies <c>random_projectile_direction</c> (e.g. Nimis) using the client's seeded draw before falling
    /// back to the native fan, so non-<c>ClientPredicted</c> skills also randomize instead of firing a tight fan.</summary>
    public static ProjectileProfile NativeVolley(ProjectileProfile profile, Func<uint, int> get,
        ushort sequence, ProjectileVector aim, uint emitter, uint repeatsLeft = 0)
    {
        if (get(Stat.SupportParallelProjectileNumberOfPointsPerSide) == 0 && get(Stat.RandomProjectileDirection) != 0)
            return profile with { NativeVolley = new() { Angles = RandomVolleyAngles(sequence, profile.Count, emitter, aim, repeatsLeft) } };
        return NativeVolley(profile, get);
    }

    /// <summary>
    /// 3.29.3c client spawn forward offset (<c>0x141ba7840</c> → <c>0x141ba7c30</c>):
    /// only skills with <c>projectile_uses_contact_position</c> use the animation contact offset;
    /// all other skills offset 30 world units (~2.76 cells, or <c>projectile_firing_forward_distance_override</c>)
    /// along the aim direction unless <c>is_trap_object</c>, <c>is_remote_mine</c>, or <c>projectiles_not_offset</c> is set.
    /// </summary>
    public static double NativeProjectileForwardCells(Func<uint, int> get, ContactPoint? release, bool lightningStrike = false)
    {
        if (lightningStrike) return 3;
        if (get(Stat.ProjectileUsesContactPosition) != 0 && release is { ForwardCells: > 0 } contact)
            return contact.ForwardCells;
        if (get(Stat.IsTrapObject) != 0 || get(Stat.IsRemoteMine) != 0 || get(Stat.ProjectilesNotOffset) != 0)
            return 0;
        int overrideUnits = get(Stat.ProjectileFiringForwardDistanceOverride);
        return Math.Max(0, (overrideUnits != 0 ? overrideUnits : 30.0) / WorldUnits.PerCell);
    }

    public static bool UsesProjectileRuntime(int effect) => Skills.IsProjectile(effect)
        || ProjectileDefinition(Skills.EffectId(effect) ?? "") is not null;

    // Presentation only: these skills emit their own primary projectiles locally in 3.29.3c (verified live for
    // Burning Arrow, Caustic Arrow and Ice Shot). Keep their simulation geometry separate from ClientPredicted,
    // which also selects native range/contact/volley specialization.
    public static bool ClientDrawsPrimaryProjectile(bool predicted, string? effect) =>
        predicted || ActionDrawsPrimaryProjectile(effect, playerAction: true);

    internal const string VaalSplitArrowEffect = "VaalSplitArrow";

    static bool ActionDrawsPrimaryProjectile(string? effect, bool playerAction) => effect switch
    {
        // Vigour's bow animation draws the arrow. An automatic release has no such animation.
        "BurningArrowAltX" => playerAction,
        "BurningArrow" or "CausticArrow" or "CausticArrowAltX" or "CausticArrowAltY" or "VaalCausticArrow"
            or "IceShot" or "IceShotAltX" or "IceShotAltY" or "IceShotRoyale" or "VaalIceShot" => true,
        _ => false,
    };

    // Validate adopted paths before accepting an action, spending mana or reserving a cooldown.
    // Release still resolves again: equipment/stats may change during the ordinary cancellable windup.
    public static bool ProjectilePathAvailable(Player player, ushort skillId, int effect)
    {
        if (!TotemPathAvailable(player, skillId, effect)) return false;
        if (CremationEffect(SkillsFor(player).EffectId(effect))) return true;
        if (!UsesProjectileRuntime(effect)) return true;
        try
        {
            var definition = ResolveProjectileDefinition(effect)
                ?? throw new InvalidOperationException("no available projectile recipe/metadata");
            var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
            if (gem.Name is null || !SkillHitPlan.ForSkill(SkillsFor(player), effect, gem.Level, gem.Quality).CanHit)
                throw new InvalidOperationException("no supported projectile damage plan");
            var resolved = MergeSkillStats(CharacterPlayerStats(player), SupportedSkill(player, skillId).Stats);
            int Get(uint key) => resolved.GetValueOrDefault(key);
            _ = definition.Parameters.Resolve(Get, 1, FiresArrows(effect, Get(Stat.MainHandWeaponType), Get(Stat.SkillCanFireArrows)));
            var at = player.Walk.Position(AreaTime(player));
            if (definition.RequiresTerrain && ProjectileGrid.Blocks(player.Layout.Id, player.Seed, at.X, at.Y) is null)
                throw new InvalidOperationException("Projectile recipe requires a projectile terrain mask");
            return true;
        }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {SkillsFor(player).EffectId(effect)} unavailable: {ex.Message}");
            return false;
        }
    }

    public static Task ScheduleGemProjectile(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, int action, int recoveryGeneration, CooldownUseTicket? ticket, SkillCriticalRoll criticalRoll,
        ushort sequence = 0, double? swingAt = null, bool cryExerted = false, int seals = 0, double reoccurrenceMore = 1,
        int? rallyingDamage = null) =>
        ScheduleGemProjectile(player, skillId, gem, aim, action, recoveryGeneration, ticket, criticalRoll,
            sequence, swingAt, cryExerted, seals, reoccurrenceMore, rallyingDamage, 0);

    public static Task ScheduleGemProjectile(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, int action, int recoveryGeneration, CooldownUseTicket? ticket, SkillCriticalRoll criticalRoll,
        ushort sequence, double? swingAt, bool cryExerted, int seals, double reoccurrenceMore,
        int? rallyingDamage, int reoccurrenceBonusPerStep)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        bool attack = SkillsFor(player).IsAttack(gem.Effect);
        var effect = SkillsFor(player).EffectId(gem.Effect);
        bool nativeBarrage = IsBarrageGem(effect);
        // Vaal Lightning Arrow uses the native barrage stat for its own redirecting volley.
        // A Barrage fits its whole volley in the attack time, so its count is settled here: arrows gained later wait.
        int minionArrows = attack ? MinionArrowsFor(player, gem.Effect) : 0;
        var (bowArrows, arrowGains) = attack ? BowVolleyFor(player, gem.Effect) : default;
        int barrageArrows = bowArrows + minionArrows;
        int barrageCount = attack && !nativeBarrage && effect != VaalLightningArrowEffect
            ? BarrageSupportCount(player, skillId, gem.Effect, barrageArrows) : 0;
        // On a lockstep client every action the server starts is one the client runs: a Move started before the release
        // (the early cancel it allows, LockstepPlayerFree) ended the client's attack there, so it ends this release too.
        bool cancelOnNewAction = !attack || player.Connection.LockstepClient || barrageCount > 1
            || ResolveProjectileDefinition(gem.Effect)?.CancelWindupOnNewAction == true;
        int? cast = attack ? 0 : CastMs(player, gem.Effect, skillId);
        if (cast is null) return Task.CompletedTask;
        // From the swing's start when it began before now (a lockstep walk-up's goal frame, CastGemSkill's swingAt).
        double acceptedAt = swingAt ?? AreaTime(player);
        // A Spectral Throw's own weapon leaves on the client's swing (SpectralThrowRelease), without the server-object lead.
        var shieldWeapon = attack ? ShieldWeapon(player, skillId) : null;
        double attackSeconds = !attack ? 0
            : shieldWeapon is not null ? SupportedOffHandAttackSeconds(player, skillId, shieldWeapon)
            : SupportedAttackSeconds(player, skillId, sequence);
        double? thrown = attack && (GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(effect) || IsSpectralHelix(effect))
            ? SpectralThrowRelease.Delay(player, PlayerAnimatedObject(player), AnimationWeaponProfileFor(player),
                attackSeconds)
            : null;
        double? shieldContact = null;
        if (shieldWeapon is not null
            && LockstepActionClip(player, SkillsFor(player), PlayerAnimatedObject(player),
                AnimationWeaponProfileFor(player), gem.Effect, sequence: 0, attackSeconds)
                is { ContactMs: int contactMs and >= 0, LengthMs: > 0 } shieldClip
            && (shieldClip.BudgetSeconds is not double budget || (double.IsFinite(budget) && budget > 0)))
        {
            double played = DefaultAttackClip.PlayedAt(
                contactMs, shieldClip.LengthMs, shieldClip.BudgetSeconds, attackSeconds);
            if (double.IsFinite(played) && played >= 0)
                shieldContact = Math.Min(played, attackSeconds);
        }
        double delay = thrown is { } swing ? swing
            : attack ? AttackReleaseDelay(shieldContact ?? AttackContactDelay(player, attackSeconds, false))
            : cast.Value / 1000d * Animations.SpellRelease(VisualClassFor(player).AnimatedObject);
        int epoch = player.ProjectileEpoch;
        VaalUseReservation? payment = null;
        if (SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is not null)
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect
                || paid.Action != action || paid.Epoch != epoch || paid.RecoveryGeneration != recoveryGeneration
                || !VaalAdmissionCurrent(player, paid)) return Task.CompletedTask;
            payment = paid;
        }
        bool PaymentCurrent() => payment is null || VaalAdmissionCurrent(player, payment);
        var sacrifice = new SacrificeUse(player, skillId, gem.Effect, gem.Gem);
        // Paid attacks survive Move unless their recipe opts into cancellable windup (e.g. release-time costs).
        // Spells and cooldown tickets retain action cancellation.
        // Epoch, death and hit recovery still cancel unreleased attacks.
        bool Valid() => sacrifice.Current && player.ProjectileActive(epoch) && player.ActionInterruptionGeneration == recoveryGeneration
            && (ticket?.Current(player) ?? (cancelOnNewAction
            ? PlayerActionCurrent(player, action)
            : player.PlayerLife > 0 && player.ElementalAilments.ActionFactor(AreaTime(player)) > 0 && !player.HitRecovery.Active(AreaTime(player))))
            && GemSkillInstanceDisabled(player, gem.Effect, skillId) is null;
        if (nativeBarrage)
        {
            var completedAttack = SchedulePoetsPen(player, session, skillId, sequence, action, acceptedAt + attackSeconds, aim);
            ScheduleBarrage(player, session, skillId, gem.Effect, acceptedAt, attackSeconds,
                sequence, Valid, firstRelease => CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll,
                    weaponHand: null, sequence, releaseDelay: firstRelease, cryExerted: cryExerted, sacrifice: sacrifice,
                    additionalArrows: TakeBarrageArrows(player, barrageArrows, arrowGains, minionArrows)), completedAttack, barrageArrows);
            return Task.CompletedTask;
        }
        if (barrageCount > 1)
        {
            var (first, interval) = BarrageReleaseTiming(player, attackSeconds, barrageCount);
            var completedAttack = SchedulePoetsPen(player, session, skillId, sequence, action, acceptedAt + attackSeconds, aim);
            session.Schedule(ProjectileRuntime.Time(acceptedAt + first),
                () => Valid() && PaymentCurrent(), () =>
            {
                if (effect == VaalIceShotEffect) session.SummonSharpshooters(skillId, aim);
                else if (TriggersSharpshooters(effect)) session.SharpshootersFire(aim);
                var use = ClientDrawnVolley(player, session, skillId, gem,
                    CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null, sequence,
                        repeatsLeft: 0, releaseDelay: first, cryExerted: cryExerted, sacrifice: sacrifice,
                        reoccurrenceMore: payment?.PactDamageMore ?? 1, rallyingDamage: rallyingDamage,
                        playerAction: true, additionalArrows: TakeBarrageArrows(player, barrageArrows, arrowGains, minionArrows)),
                    sequence, 0);
                if (effect == VaalPowerSiphonEffect)
                {
                    if (AimVaalPowerSiphon(player, use) is not { } aimed) return null;
                    use = aimed;
                }
                if (use.Profile is not { CountConsumer: ProjectileCountConsumer.Primary, Count: > 1 }) return use;
                var profile = use.Profile;
                if (profile.ParallelOrigins is null && profile.NativeVolley is not { Nova: true } and not { Angles: not null })
                {
                    var stats = MergeSkillStats(CharacterPlayerStats(player), SupportedSkill(player, skillId).Stats);
                    float spread = stats.GetValueOrDefault(Stat.NoBarrageProjectileSpread) != 0 ? 0
                        : MathF.PI / 72 * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.BarrageSupportProjectileSpreadPlusPct) / 100f);
                    var angles = new double[profile.Count];
                    for (int i = 0; i < angles.Length; i++)
                    {
                        var random = new AnimationVariantSelector.NativeRandom([sequence, use.Emitter.Id, (uint)i]);
                        angles[i] = random.Range(-spread, spread);
                    }
                    profile = profile with { NativeVolley = new() { Angles = angles } };
                }
                return use with
                {
                    CanEmit = () => Valid() && PaymentCurrent(),
                    Profile = profile with { SequentialDelay = Math.Max(1, ProjectileRuntime.Time(interval)), ShareSequentialHits = false },
                };
            }, completedAttack);
            return Task.CompletedTask;
        }
        // A spell's repeats (SpellRepeats) release again a cast time apart, with the use's critical roll; a new action
        // cancels the rest, as it ends the client's.
        // shortcut: a repeat keeps the cast's aim point; check live whether the client re-aims at a moving target.
        if (SkillsFor(player).EffectId(gem.Effect) == "VaalSpark")
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect)
                return Task.CompletedTask;
            int sparkRepeats = SpellRepeats(player, skillId, gem.Effect);
            for (int index = 0; index <= sparkRepeats; index++)
            {
                int ordinal = index;
                uint left = (uint)(sparkRepeats - index);
                double releaseAt = acceptedAt + delay + ordinal * cast.Value / 1000d;
                session.Schedule(ProjectileRuntime.Time(releaseAt), () => Valid() && VaalAdmissionCurrent(player, paid), () =>
                {
                    var use = CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, sequence,
                        repeatsLeft: left, repeat: ordinal, sacrifice: sacrifice, reoccurrenceMore: paid.PactDamageMore);
                    var own = SupportedSkill(player, skillId).Stats;
                    // The default profile substitutes one shot for a missing base count. Vaal Spark
                    // already supplies that base as its hundred-shot stream; quality adds to the stream.
                    int extra = use.Profile.Count - (GolemStat(own, Stat.BaseNumberOfProjectiles) > 0 ? 0 : 1);
                    int count = Math.Clamp(GolemStat(own, Stat.BaseNumberOfProjectilesInSpiralNova) + extra, 1, 256);
                    long interval = ProjectileRuntime.Time(GolemStat(own, Stat.ProjectileSpiralNovaTimeMs) / (1000d * count));
                    var profile = use.Profile with { Count = count, SequentialDelay = interval, ShareSequentialHits = true };
                    use = ClientDrawnVolley(player, session, skillId, gem, use with { Profile = profile }, sequence, left);
                    var angles = RandomVolleyAngles(sequence, count, use.Emitter.Id, use.Aim - use.Origin, left);
                    return use with { CanEmit = () => session.Active && player.PlayerLife > 0 && player.ProjectileActive(epoch),
                        Profile = use.Profile with { NativeVolley = new() { Angles = angles } } };
                });
            }
            return Task.CompletedTask;
        }
        if (SkillsFor(player).EffectId(gem.Effect) == "VaalFireball")
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect)
                return Task.CompletedTask;
            var own = SupportedSkill(player, skillId).Stats;
            int count = Math.Min(256, GolemStat(own, Stat.BaseNumberOfProjectilesInSpiralNova));
            int span = GolemStat(own, Stat.ProjectileSpiralNovaTimeMs);
            int degrees = GolemStat(own, Stat.ProjectileSpiralNovaAngle);
            // Capture once at the cast contact. Walking after release cannot interrupt a paid spiral.
            ProjectileUse? captured = null;
            bool convertedToSplit = false;
            bool SpiralCurrent() => !convertedToSplit && session.Active && player.PlayerLife > 0
                && (captured is null ? Valid() && VaalAdmissionCurrent(player, paid)
                    : RetainedVaalPaymentCurrent(player, paid, skillId, gem.Effect));
            void Release(int index)
            {
                double turn = index / (double)count;
                session.Schedule(ProjectileRuntime.Time(acceptedAt + delay + turn * span / 1000d), SpiralCurrent, () =>
                    {
                        if (captured is null)
                        {
                            convertedToSplit = (long)PlayerStat(player, Stat.ModifiersToNumberOfProjectilesInsteadApplyToSplitting)
                                + GolemStat(own, Stat.ModifiersToNumberOfProjectilesInsteadApplyToSplitting) != 0;
                            captured = CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, sequence,
                                sacrifice: sacrifice, reoccurrenceMore: paid.PactDamageMore);
                            // Added projectiles lengthen the spiral at the same pace; each release stays a single one.
                            int total = Math.Min(256, count + Math.Max(0, captured.Profile.Count - 1));
                            captured = captured with { Profile = captured.Profile with
                            {
                                Count = 1,
                                ContactCells = SkillsFor(player).ProjectileContactCells(captured.Profile.Id) ?? 3,
                            }};
                            for (int extra = count; extra < total; extra++) Release(extra);
                        }
                        var direction = (captured.Aim - captured.Origin).Unit.Rotate(turn * degrees * Math.PI / 180);
                        return captured with { Aim = captured.Origin + direction * captured.Profile.Range };
                    });
            }
            for (int i = 0; i < count; i++) Release(i);
            return Task.CompletedTask;
        }
        if (effect == VaalSplitArrowEffect)
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect)
                return Task.CompletedTask;
            session.Schedule(ProjectileRuntime.Time(acceptedAt + delay), () => Valid() && VaalAdmissionCurrent(player, paid),
                () => CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null,
                    sequence: sequence, releaseDelay: delay, sacrifice: sacrifice, hitAndAilmentMore: paid.PactDamageMore,
                    playerAction: true, additionalArrows: TakeBowArrows(player, gem.Effect)));
            return Task.CompletedTask;
        }
        if (effect == VaalSpectralThrowEffect)
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect)
                return Task.CompletedTask;
            bool ReleasedCurrent() => session.Active && player.PlayerLife > 0 && player.ProjectileActive(epoch);
            session.ScheduleContact(ProjectileRuntime.Time(acceptedAt + delay), () => Valid() && VaalAdmissionCurrent(player, paid), () =>
            {
                var source = SupportedSkill(player, skillId);
                var use = ClientDrawnVolley(player, session, skillId, gem, CaptureGemProjectile(player, session, skillId,
                    gem, aim, criticalRoll, weaponHand: null, sequence: sequence, releaseDelay: delay, sacrifice: sacrifice,
                    capturedSkill: source, hitAndAilmentMore: paid.PactDamageMore, playerAction: true), sequence, 0);
                ReleaseVaalSpectralThrow(session, use, source.Stats, ReleasedCurrent);
            });
            return Task.CompletedTask;
        }
        if (effect == VaalPowerSiphonEffect)
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect)
                return Task.CompletedTask;
            var attackCompleted = SchedulePoetsPen(player, session, skillId, sequence, action, acceptedAt + attackSeconds, aim);
            session.ScheduleContact(ProjectileRuntime.Time(acceptedAt + delay), () => Valid() && VaalAdmissionCurrent(player, paid),
                () =>
                {
                    var use = CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null,
                        sequence: sequence, releaseDelay: delay, sacrifice: sacrifice,
                        hitAndAilmentMore: paid.PactDamageMore, playerAction: true);
                    if (AimVaalPowerSiphon(player, use) is { } volley) session.ReleaseNow(volley);
                    attackCompleted?.Invoke();
                });
            return Task.CompletedTask;
        }
        if (effect == VaalLightningArrowEffect)
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect)
                return Task.CompletedTask;
            session.Schedule(ProjectileRuntime.Time(acceptedAt + delay), () => Valid() && VaalAdmissionCurrent(player, paid),
                () =>
                {
                    var use = CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null,
                        sequence: sequence, releaseDelay: delay, cryExerted: cryExerted, sacrifice: sacrifice,
                        hitAndAilmentMore: paid.PactDamageMore, playerAction: true, additionalArrows: TakeBowArrows(player, gem.Effect));
                    return PrepareVaalLightningArrow(use, attackSeconds,
                        SupportedSkill(player, skillId).Stats.GetValueOrDefault(Stat.ProjectileRandomAngleBasedOnDistanceToTargetLocationPct))
                        with { CanEmit = Valid };
                }, SchedulePoetsPen(player, session, skillId, sequence, action, acceptedAt + attackSeconds, aim));
            return Task.CompletedTask;
        }
        if (effect == VaalVenomGyreEffect)
        {
            if (player.VaalUse is not { Executed: true } paid || paid.Skill != skillId || paid.Effect != gem.Effect)
                return Task.CompletedTask;
            session.ScheduleContact(ProjectileRuntime.Time(acceptedAt + delay),
                () => Valid() && VaalAdmissionCurrent(player, paid), () =>
                {
                    var use = CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, sequence,
                        sacrifice: sacrifice, reoccurrenceMore: paid.PactDamageMore);
                    session.StartVaalVenomGyre(use);
                });
            return Task.CompletedTask;
        }
        // A ranged attack's repeats (RangedAttackRepeats, Fatal Flourish) restart the paid action a full attack time
        // apart, each releasing at its contact with the use's critical roll; the last takes the final-repeat more.
        int repeats = attack ? RangedAttackRepeats(player, skillId) : SpellRepeats(player, skillId, gem.Effect);
        double repeatSeconds = attack ? attackSeconds : cast.Value / 1000d;
        var intensity = CastingIntensity(player, skillId);
        var ghorr = CastingGhorrSpell(player, skillId);
        var beidat = CastingBeidatSpell(player, skillId);
        Action? completed = intensity is null ? null : intensity.Complete;
        bool gluttony = !attack && SupportedSkill(player, skillId).Stats.GetValueOrDefault(Stat.GainXWildshardStacksOnCast) > 0;
        // The first release completes the cast. Echoes and Unleash reoccurrences do not grant stacks.
        Action? firstCompleted = gluttony ? () =>
        {
            completed?.Invoke();
            GainGluttonyOnCast(player, skillId);
        } : completed;
        if (attack)
            firstCompleted += SchedulePoetsPen(player, session, skillId, sequence, action, acceptedAt + attackSeconds, aim);
        // Repeats and seals share the cast's art, even when release-time combat stats change.
        int art = SentSkillStat(player, skillId, Stat.SkillArtVariation, gem.Effect)
            ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem),
                SupportedStats(player, skillId).GetValueOrDefault(Stat.SkillArtVariation));
        for (int release = 0; release <= repeats + seals; release++)
        {
            bool firstRelease = release == 0;
            int ordinal = Math.Max(0, release - seals);
            int left = repeats - ordinal;
            double more = UnleashReoccurrenceMore(reoccurrenceMore, release, seals, reoccurrenceBonusPerStep)
                * (payment?.PactDamageMore ?? 1);
            double releaseMore = (beidat?.More ?? 1) * (attack ? RangedRepeatDamageMore(player, ordinal, repeats) : 1);
            double castOffset = ordinal + Math.Min(release, seals) * .1;
            // A new action ends remaining attack repeats. The paid first release can survive a Move.
            bool Current() => Valid() && PaymentCurrent() && (!attack || ordinal == 0 || PlayerActionCurrent(player, action));
            session.Schedule(ProjectileRuntime.Time(acceptedAt + castOffset * repeatSeconds + delay), Current,
                () =>
                {
                    using var scope = intensity is null ? null : new IntensityScope(intensity);
                    using var pact = ghorr is null ? null : new GhorrCastScope(ghorr);
                    using var beidatScope = beidat is null ? null : new BeidatCastScope(beidat);
                    // Vaal Ice Shot's paid release summons its Mirage Sharpshooters; the player's Ice Shot makes them fire.
                    if (firstRelease && effect == VaalIceShotEffect) session.SummonSharpshooters(skillId, aim);
                    else if (firstRelease && TriggersSharpshooters(effect)) session.SharpshootersFire(aim);
                    var use = ClientDrawnVolley(player, session, skillId, gem,
                        CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null, sequence, (uint)left, delay,
                            cryExerted: cryExerted, sacrifice: sacrifice, repeat: ordinal, reoccurrenceMore: more,
                            hitAndAilmentMore: releaseMore, rallyingDamage: rallyingDamage, allowDisgorge: gluttony, playerAction: true,
                            additionalArrows: firstRelease ? TakeBowArrows(player, gem.Effect) : 0,
                            capturedArtVariation: art),
                        sequence, (uint)left);
                    if (firstRelease && !attack) session.SuspendProjectileSpell(use, aim);
                    return use;
                }, firstRelease ? firstCompleted : completed);
        }
        return Task.CompletedTask;
    }

    static int BarrageSupportCount(Player player, ushort skill, int effect, int additionalArrows)
    {
        var own = SupportedSkill(player, skill).Stats;
        if (own.GetValueOrDefault(Stat.ProjectilesBarrage) == 0 || ResolveProjectileDefinition(effect) is not { } definition)
            return 0;
        var stats = MergeSkillStats(CharacterPlayerStats(player), own);
        var profile = definition.Parameters.Resolve(key => ActorScale.Saturate((long)stats.GetValueOrDefault(key)
                + (key == Stat.NumberOfAdditionalArrows ? additionalArrows : 0)), 1,
            FiresArrows(effect, stats.GetValueOrDefault(Stat.MainHandWeaponType), stats.GetValueOrDefault(Stat.SkillCanFireArrows)));
        return profile.CountConsumer == ProjectileCountConsumer.Primary ? profile.Count : 0;
    }

    // A spell's projectiles are the client's own (ClientPredicted): the server spreads them as the client's volley
    // does, and flies Spark's sparks on the client's seeded wander from the caster's cell (SparkLegs), so a hit lands
    // where a projectile is drawn.
    static ProjectileUse ClientDrawnVolley(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, ProjectileUse use, ushort sequence,
        uint repeatsLeft)
    {
        if (use.Payload is not ProjectileOffense initialOffense) return use;
        var effect = SkillsFor(player).EffectId(gem.Effect);
        bool spectralTrap = GatewayProjectileSkillProfiles.IsSpectralThrowTrap(effect);
        // The trap's weapon needs the same flight rules even though the server draws it.
        if (!initialOffense.ClientPredicted && !spectralTrap) return use;
        var playerStats = CharacterPlayerStats(player);
        var own = SupportedSkill(player, skillId).Stats;
        int Player(uint k) => playerStats.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Get(uint key) => Player(key) + Own(key);
        use = use with { Profile = ClientDrawnProfile(player, use.Profile, Get, sequence, use.Aim - use.Origin, repeatsLeft, use.Emitter.Id) };
        if (initialOffense.GroundBlade is not null)
            use = use with { Profile = use.Profile with { ReturnOvershoot = 0 } };
        if (CastingBeidatSpell(player, skillId) is { Projectiles: > 0 } && use.Profile.NativeVolley?.Angles is null)
            use = use with { Profile = use.Profile with { NativeVolley = new() { Nova = true } } };
        else if (GatewayProjectileSkillProfiles.IsBlazingSalvo(effect)
            && use.Profile.NativeVolley is { Angles: null, Nova: false })
            use = use with { Profile = use.Profile with { NativeVolley = null } };
        // A totem's action plays its cast but spawns no projectile on the client (live 2026-11-19: a totem's Fireball
        // cast and hit with nothing flying), so the server draws a totem's shots, with the rig's flight and impact clips.
        if (use.Emitter.Id != player.Id && use.Payload is ProjectileOffense totemShot)
            use = use with { Payload = totemShot with { ClientPredicted = false,
                Presentation = WithProjectileClips(totemShot.Presentation, SkillsFor(player).Clips(use.Profile.Id),
                    use.Profile.Range / Math.Max(1, use.Profile.Speed)) } };
        bool selfThrown = GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(effect);
        if (selfThrown || spectralTrap)
        {
            bool materialising = effect == "SpectralThrowAltX";
            double thrown = use.Profile.Speed;
            float deceleration = selfThrown ? Math.Max(0, SpectralThrowDeceleration(Get)) : 0;
            double trapDeceleration = spectralTrap ? Math.Max(.01, 1 + Get(Stat.SpectralThrowProjectileDecelerationPlusPct) / 100d) : 1;
            int variation = selfThrown ? Get(Stat.ProjectileSpeedVariationPlusPctFinalWithMeleeWeaponAttacks) : 0;
            int nominal = variation != 0 ? SpectralThrowSpeedPercent(Player, Own) : 0;
            IProjectileLegs Weapon(int index)
            {
                int varied = SpectralThrowVariedSpeed(nominal, variation, sequence, (uint)index + 2, use.Emitter.Id, repeatsLeft);
                double factor = (1 + .01f * varied) / (1 + .01f * nominal);
                return new SelfThrownWeapon(thrown, factor, deceleration, materialising);
            }
            return use with
            {
                // Its hits showed no blood or particles without the 0x1af the ordinary arrow sends (live 2026-11-02).
                Payload = selfThrown ? (ProjectileOffense)use.Payload! with { HitPacket = true, ActionSequence = sequence } : use.Payload,
                Profile = use.Profile with
                {
                    Legs = selfThrown ? Weapon : _ => new SpectralThrowLegs(thrown, trapDeceleration),
                    LegLeash = selfThrown ? 0 : SpectralThrowLegs.Leash(thrown, trapDeceleration), ReturnOvershoot = 0,
                    ReturnSpeedMultiplier = use.Profile.ReturnSpeedMultiplier * SpectralThrowLegs.ReturnSpeedMultiplier
                }
            };
        }
        if (GatewayProjectileSkillProfiles.IsKineticBolt(SkillsFor(player).EffectId(gem.Effect) ?? ""))
        {
            return use with
            {
                Payload = (ProjectileOffense)use.Payload! with { HitPacket = true, ActionSequence = sequence },
                Profile = GatewayProjectileSkillProfiles.WithKineticBoltLegs(use.Profile, sequence)
            };
        }
        if (GatewayProjectileSkillProfiles.IsMoltenStrike(SkillsFor(player).EffectId(gem.Effect)))
            return use;
        if (SkillsFor(player).EffectId(gem.Effect) is not ("Spark" or "SparkAltX" or "SparkAltY" or "VaalSpark" or "Twister")) return use;
        // The client's life is the skill record's skill_effect_duration, in whole milliseconds.
        var lifeKinds = SkillsFor(player).EffectId(gem.Effect) == "VaalSpark"
            ? SkillDurationModifiers.Kinds.Vaal : SkillDurationModifiers.Kinds.None;
        double life = Math.Round(1000 * SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own, lifeKinds)) / 1000;
        int randomDuration = Get(Stat.SparkRandomDurationPct);
        var sparkOrigin = use.Emitter.Id == player.Id
            ? ProjectileSession.Vector(player.Walk.Position(session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond))
            : use.Origin;
        bool unpredictable = SkillsFor(player).EffectId(gem.Effect) == "SparkAltY";
        var shot = (ProjectileOffense)use.Payload!;
        // The proxy's Actor action does not draw Spark. Give its simulated legs a flight object and the art's own clip.
        if (use.Emitter.Id != player.Id)
            shot = shot with
            {
                ClientPredicted = false,
                Presentation = MonsterProjectilePresentation(SkillsFor(player).Clips(use.Profile.Id), life)
            };
        return use with
        {
            Origin = sparkOrigin,
            Payload = shot,
            Profile = SparkFlight(use.Profile, sequence, use.Emitter.Id, life, randomDuration, repeatsLeft, unpredictable,
                leash: SkillsFor(player).EffectId(gem.Effect) != TwisterEffect)
        };
    }

    public static ProjectileProfile SparkFlight(ProjectileProfile profile, ushort sequence, uint owner, double life,
        int randomDuration, uint repeatsLeft = 0, bool unpredictable = false, bool leash = true) =>
        profile with
        {
            Legs = i => new SparkLegs(sequence, i, owner, life, randomDuration, profile.Speed, repeatsLeft, unpredictable),
            // 0x141b38c00: a spark ends 150 cells from where it started.
            LegLeash = leash ? 150 : 0,
        };

    static double ClientDrawnRange(Func<uint, int> get) =>
        get(Stat.ProjectileMaximumRangeOverride) is > 0 and var maximum ? maximum
            : get(Stat.ReclaimedMalevolenceNotableAbyssSearching) != 0 ? 50 : 150;

    // What a projectile the client draws itself takes from the client's own rules, so a hit lands where it is drawn:
    // its range (slot 0x600, 0x141ba8d60: projectile_maximum_range_override, else 50 with the Reclaimed Malevolence
    // notable, else 150 cells; a return, 0x141bb5570, flies back to the caster's cell and that range on), its object
    // contact from the row's radii and the target's size instead of the server's 4-cell stand-in, its return rolls, and
    // its volley: 0x141bb3e30 picks parallel (0x141bbb460) and random directions (0x141bbbd10) before nova and fan.
    public static ProjectileProfile ClientDrawnProfile(Player player, ProjectileProfile profile, Func<uint, int> get,
        ushort sequence, ProjectileVector aim, uint repeatsLeft = 0, uint? emitter = null)
    {
        double range = ClientDrawnRange(get);
        profile = profile with
        {
            Range = range,
            ReturnOvershoot = profile.Lobbed || profile.ReturnOvershoot == 0 ? 0 : range,
            ContactCells = SkillsFor(player).ProjectileContactCells(profile.Id)
        };
        if (profile.ReturnChancePercent is > 0 and < 100)
            profile = profile with { ReturnRolls = ReturnRolls(sequence, profile.Count, player.Id, repeatsLeft) };
        // Keep a release recipe's explicit spiral angles after applying client range, contact and return rules.
        if (profile.NativeVolley?.Angles is not null) return profile;
        if (get(Stat.SupportParallelProjectileNumberOfPointsPerSide) == 0 && get(Stat.RandomProjectileDirection) != 0)
            return profile with { NativeVolley = new() { Angles = RandomVolleyAngles(sequence, profile.Count, emitter ?? player.Id, aim, repeatsLeft) } };
        // 0x141bb5e80: the profile carries any nova already admitted by the release recipe.
        return NativeVolley(profile, get);
    }

    // random_projectile_direction (static RE 2026-10-31). A volley (0x141bb39b0 → 0x141bbbd10) seeds 0x141bbcb00 from
    // [sequence, action +0x11c (0), +0x2d0, +0x458 (0), owner, slot 0x540 (0), 0] and turns each projectile's aim
    // by a 0–2π draw. A single projectile (0x141bb3e30) seeds 0x141a0f3e0 from its detached copy, [sequence, 2, +0x458
    // (0), +0x2d0, owner], and flies along (sin a, cos a) whatever the aim. +0x2d0 is the cast's repeats left
    // (SpellRepeats), which the copy (0x1419e5750) keeps.
    public static double[] RandomVolleyAngles(ushort sequence, int count, uint owner, ProjectileVector aim, uint repeatsLeft = 0)
    {
        const float Tau = 6.2831855f;
        if (count == 1)
        {
            float a = new AnimationVariantSelector.NativeRandom([sequence, 2, 0, repeatsLeft, owner]).Range(0, Tau);
            return [Math.Atan2(MathF.Cos(a), MathF.Sin(a)) - Math.Atan2(aim.Y, aim.X)];
        }
        var random = new AnimationVariantSelector.NativeRandom([sequence, 0, repeatsLeft, 0, owner, 0, 0]);
        var angles = new double[count];
        for (int i = 0; i < count; i++) angles[i] = random.Range(0, Tau);
        return angles;
    }

    // projectile_return_%_chance (0x141bb2f80, static RE 2026-10-31): each projectile's own action copy rolls 0–99
    // (0x1404d0990) from a generator seeded (0x1419c73c0) with [sequence, +0x11c (2 + its index, as Spark's), owner,
    // +0x2d0 (the repeats left), byte +0x2b8, 0, 0, 0] and returns when the roll is under the chance.
    // shortcut: +0x2b8 is taken as 0 (only its decrement, 0x141ba70b0, was found); check it live with a return chance.
    public static int[] ReturnRolls(ushort sequence, int count, uint owner, uint repeatsLeft = 0)
    {
        var rolls = new int[count];
        for (int i = 0; i < count; i++)
            rolls[i] = new AnimationVariantSelector.NativeRandom([sequence, (uint)(i + 2), owner, repeatsLeft, 0, 0, 0, 0]).Uniform(0, 99);
        return rolls;
    }

    static int OffHandProjectiles(AttackHand hand, IReadOnlyDictionary<uint, int>? local) =>
        hand != AttackHand.Off || local is null ? 0 : ActorScale.Saturate(
            (long)local.GetValueOrDefault(Stat.AttacksNumberOfAdditionalProjectilesWhenInOffHand)
            + local.GetValueOrDefault(Stat.UniqueAttacksFireXAdditionalProjectilesWhileInOffHand));

    public static ProjectileUse CaptureGemProjectile(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
        SkillCriticalRoll criticalRoll, ushort sequence = 0, uint repeatsLeft = 0, double releaseDelay = 0,
        TotemState.Totem? totem = null, bool cryExerted = false, int repeat = 0, SacrificeUse? sacrifice = null, double reoccurrenceMore = 1,
        (int X, int Y)? from = null, SupportedGem? capturedSkill = null, int otherWarcryExertions = 0,
        int? rallyingDamage = null, bool fromMirage = false) =>
        CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null, sequence, repeatsLeft,
            releaseDelay, totem, cryExerted, repeat, sacrifice, reoccurrenceMore, from, capturedSkill, otherWarcryExertions: otherWarcryExertions,
            rallyingDamage: rallyingDamage, fromMirage: fromMirage);

    internal static ProjectileUse CaptureGemProjectile(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
        SkillCriticalRoll criticalRoll, AttackHand? weaponHand, ushort sequence = 0, uint repeatsLeft = 0, double releaseDelay = 0,
        TotemState.Totem? totem = null, bool cryExerted = false, int repeat = 0, SacrificeUse? sacrifice = null, double reoccurrenceMore = 1,
        (int X, int Y)? from = null, SupportedGem? capturedSkill = null, double hitAndAilmentMore = 1, int otherWarcryExertions = 0,
        int? rallyingDamage = null, bool fromMirage = false, bool seismicExerted = false, bool ancestralExerted = false,
        bool allowDisgorge = false, bool playerAction = false, bool? placedMine = null, int additionalArrows = 0,
        int? capturedArtVariation = null)
    {
        // additionalArrows: those this release alone fires (TakeBowArrows).
        // from: where a placed trap or mine stands, when it and not the player releases the skill.
        // A delayed release reads current combat state once, independently of the input handler's earlier snapshot.
        // Its damage, crit, ailments and secondary stages resolve the same supported gem rather than repeating the
        // equipment/requirements/support walk for every field while holding the combat lock.
        using var snapshot = new PlayerStatScope(player, fresh: true);
        var playerStats = CharacterPlayerStats(player);
        var actualCaster = totem is not null ? TotemCasterStats(playerStats)
            : placedMine.HasValue ? PlacedCasterStats(playerStats) : null;
        var admittedGem = capturedSkill ?? SupportedSkill(player, skillId);
        bool projectileDamage = admittedGem.WildStrikeFollowupElement is null or DamageType.Cold;
        var own = projectileDamage ? ProjectileAilmentStats(playerStats, admittedGem.Stats) : admittedGem.Stats;
        if (!ReferenceEquals(own, admittedGem.Stats)) admittedGem = admittedGem with { Stats = own };
        var merged = MergeSkillStats(playerStats, own);
        if (SkillsFor(player).EffectId(gem.Effect) is "Fireball" or "FireballAltX" or "FireballAltY")
        {
            bool cannotIgnite = merged.GetValueOrDefault(Stat.FireballCannotIgnite) != 0;
            int scorch = merged.GetValueOrDefault(Stat.FireballChanceToScorchPct);
            if (cannotIgnite || scorch != 0)
            {
                var projected = new Dictionary<uint, int>(own);
                if (cannotIgnite) projected[Stat.NeverIgnite] = 1;
                if (scorch != 0) projected[Stat.ChanceToScorchPct] =
                    ActorScale.Add(Stat.ChanceToScorchPct, projected.GetValueOrDefault(Stat.ChanceToScorchPct), scorch);
                own = projected;
                admittedGem = admittedGem with { Stats = own };
                merged = MergeSkillStats(playerStats, own);
            }
        }
        int extraBeidatProjectiles = CastingBeidatSpell(player, skillId)?.Projectiles ?? 0;
        int disgorgeProjectiles = allowDisgorge ? DisgorgeProjectiles(player, own) : 0;
        var placed = from is not null ? PlacedKind(admittedGem) : default;
        bool spell = !SkillsFor(player).IsAttack(gem.Effect);
        // Resolve the actual swinging hand before applying weapon-local projectile modifiers. Totems use the main hand.
        var swingHand = spell || totem is not null ? AttackHand.Main : weaponHand ?? AttackHandFor(player, skillId, sequence);
        var shield = spell ? null : ShieldWeapon(player, skillId);
        var attackSource = spell || shield is not null ? null : HandWeapon(player, swingHand);
        var local = attackSource?.LocalSources;
        int extraMainHandChains = swingHand == AttackHand.Main
            ? local?.GetValueOrDefault(Stat.AttacksNumOfAdditionalChainsWhenInMainHand) ?? 0 : 0;
        int extraPlacedChains = placed.Trap || placed.Mine ? merged.GetValueOrDefault(Stat.TrapMineSkillNumOfAdditionalChains) : 0;
        int offHandProjectiles = OffHandProjectiles(swingHand, local);
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        bool offHandVariation = swingHand == AttackHand.Off
            && (IsSpectralHelix(effect) || effect == "SpectralHelixAltX"
                || GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(effect)
                || GatewayProjectileSkillProfiles.IsSpectralThrowTrap(effect));
        int beamChains = admittedGem.WildStrikeFollowupElement == DamageType.Lightning
            ? own.GetValueOrDefault(Stat.AdditionalBeamOnlyChains) : 0;
        int Get(uint k) => k switch
        {
            Stat.ActiveSkillProjectileSpeedPlusPctVariationFinal when offHandVariation =>
                merged.GetValueOrDefault(Stat.ActiveSkillProjectileSpeedPlusPctVariationFinalFromOffHand),
            Stat.AttacksNumberOfAdditionalProjectiles => ActorScale.Saturate((long)merged.GetValueOrDefault(k) + offHandProjectiles),
            Stat.NumberOfAdditionalProjectiles => merged.GetValueOrDefault(k) + extraBeidatProjectiles + disgorgeProjectiles,
            Stat.NumberOfAdditionalArrows => ActorScale.Saturate((long)merged.GetValueOrDefault(k) + additionalArrows),
            Stat.NumberOfAdditionalChainsForProjectiles => ActorScale.Saturate(
                (long)merged.GetValueOrDefault(k) + extraPlacedChains + extraMainHandChains + beamChains),
            _ => merged.GetValueOrDefault(k),
        };
        int Player(uint k) => playerStats.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        var definition = ResolveProjectileDefinition(gem.Effect)
            ?? (ArrowRain(effect) || effect == VaalRainOfArrowsEffect ? GroundArrow : null)
            ?? throw new InvalidOperationException("No projectile definition at release.");
        int baseSpeed = IsSpectralHelix(effect) ? 1500 : SkillsFor(player).Projectile(definition.Metadata)?.Speed ?? 1000;
        string? speedOverride = Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED");
        int frostBladesSpeed = IsFrostBlades(gem.Effect) ? Get(Stat.FrostBladesProjectileSpeedPlusPct) : 0;
        int ProjectileSkillSpeed(uint key) => key == Stat.BaseProjectileSpeedPlusPct
            ? ActorScale.Saturate((long)Own(key) + frostBladesSpeed) : Own(key);
        bool firesArrows = FiresArrows(gem.Effect, Get(Stat.MainHandWeaponType), Get(Stat.SkillCanFireArrows));
        double speed = effect == "BallLightningAltX"
            ? ProjectileSpeed.SpeedOverride(speedOverride)
                ?? baseSpeed * .092f * (1 + .01f * OrbitingBallLightningSpeedPercent(Player, Own))
            : GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(effect)
            ? ProjectileSpeed.SpeedOverride(speedOverride)
                ?? baseSpeed * .092f * (1 + .01f * SpectralThrowSpeedPercent(Player, Own))
            : ProjectileSpeed.CellsPerSecond(baseSpeed, Player, ProjectileSkillSpeed, speedOverride, firesArrows);
        bool forbiddenRite = GatewayProjectileSkillProfiles.IsForbiddenRite(SkillsFor(player).EffectId(gem.Effect));
        if (forbiddenRite) speed *= Math.Max(.01, 1 + Get(Stat.ForbiddenRiteProjectileSpeedPlusPct) / 100d);
        bool frostbolt = effect is "FrostBolt" or "FrostBoltAltX" or "FrostBoltAltY" or "FrostBoltRoyale";
        int frostboltSpeedFinal = frostbolt ? Get(Stat.FrostboltProjectileSpeedPlusPctFinal) : 0;
        if (frostboltSpeedFinal != 0 && ProjectileSpeed.SpeedOverride(speedOverride) is null)
            speed *= ProjectileSpeed.FrostboltFinalMultiplier(frostboltSpeedFinal);
        if (!double.IsFinite(speed) || speed <= 0)
            throw new InvalidOperationException("Projectile release requires a finite positive speed.");
        var profile = definition.Parameters.Resolve(Get, speed, firesArrows);
        var concoction = IsConcoction(effect) && totem is null && from is null && !fromMirage
            ? SpendConcoctionFlasks(session, effect!, profile.Count, Get)
            : default;
        if (concoction.Modifiers is { } paidStats)
        {
            var withFlasks = new Dictionary<uint, int>(own);
            foreach (var (key, value) in paidStats)
                withFlasks[key] = ActorScale.Add(key, withFlasks.GetValueOrDefault(key), value);
            own = withFlasks;
            admittedGem = admittedGem with { Stats = own };
            merged = MergeSkillStats(playerStats, own);
        }
        var at = totem?.At ?? from ?? player.Walk.Position(session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
        var origin = ProjectileSession.Vector(at);
        if (definition.RequiresTerrain && ProjectileGrid.Blocks(player.Layout.Id, player.Seed, at.X, at.Y) is null)
            throw new InvalidOperationException("Projectile recipe requires a projectile terrain mask");
        var target = ProjectileSession.Vector(aim);
        var direction = (target - origin).Unit;

        bool projectileAttack = projectileDamage && !spell && SkillsFor(player).IsProjectile(gem.Effect);
        // Arrow Nova fires one payload arrow to the aim, then the skill's arrows in a circle from there.
        bool rain = SkillsFor(player).IsAttack(gem.Effect)
            && (Get(Stat.ProjectilesRain) != 0 || Get(Stat.SkillIsRainSkill) != 0);
        // An attack gem leaves from its weapon's contact keyframe, as the default attack's shot does: puncture_bow (Burning
        // Arrow's clip) has attack1_bow's contact and position. Released at the feet 1.5 cells ahead, the arrow showed up
        // inside the body at the ground instead of at the bow.
        var release = spell ? null : Animations.AttackContactPoint(
            PlayerAnimatedObject(player),
            AnimationWeaponProfileFor(player));
        // 3.29.3c client spawn forward offset (0x141ba7840 -> 0x141ba7c30): 30 world units (~2.76 cells) unless
        // projectile_uses_contact_position, projectile_firing_forward_distance_override, or projectiles_not_offset applies.
        double ahead = NativeProjectileForwardCells(Get, release, IsLightningStrike(gem.Effect));
        bool disgorgeNova = disgorgeProjectiles > 0 && Get(Stat.SupportParallelProjectileNumberOfPointsPerSide) == 0
            && Get(Stat.RandomProjectileDirection) == 0;
        bool radialRelease = extraBeidatProjectiles > 0 || disgorgeNova
            || effect == "SoulrendAltY" && profile.SequentialDelay > 0;
        // A point closer than the muzzle must not end up behind the released projectile.
        if (!radialRelease && totem is null && from is null && ahead > 0)
            origin += direction * Math.Min(ahead, (target - origin).Length / 2);
        profile = profile with { Range = PrimaryRange(SkillsFor(player).EffectId(gem.Effect), profile.Range,
            (target - origin).Length, toTarget: rain) };
        // Arrow Nova's payload takes the rig's fixed timeline, not the arrow's speed: the official landing rig came
        // 415 ms after the use at 40 cells (Frida 2026-11-04), so the flight is what is left after the release delay.
        if (rain)
        {
            double flight = (target - origin).Length;
            double untilLanding = effect == "TornadoShotAltX"
                ? Math.Max(.4f, .6f * Math.Clamp(1 / (1 + Math.Max(-99, Get(Stat.ArrowRainFallSpeedPlusPct)) / 100f), 0, 2.4f))
                : Math.Max(0.05, 0.415 - releaseDelay);
            profile = profile with { Speed = Math.Max(0.001, flight / untilLanding) };
        }
        if (!spell) profile = NativeVolley(profile, Get, sequence, target - origin, totem?.Id ?? player.Id, repeatsLeft);
        else if ((extraBeidatProjectiles > 0 || disgorgeNova) && profile.NativeVolley?.Angles is null)
            profile = profile with { NativeVolley = new() { Nova = true } };
        // the art the client draws for the cast (Ice Spear: own 3 + Void Emperor's 5 = 8 VoidEmperor, not 5)
        int variation = capturedArtVariation
            ?? SentSkillStat(player, skillId, Stat.SkillArtVariation, gem.Effect)
            ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem), Get(Stat.SkillArtVariation));
        // Bow Barrage and ordinary shots share DefaultArrow, but their cosmetic families differ.
        if (variation != 0)
        {
            string artProjectile = IsBarrageGem(effect) && profile.Id == OrdinaryRangedAttack.Arrow
                ? Art.BowBarrageProjectile(variation) ?? profile.Id
                : Art.Projectile(profile.Id, variation);
            profile = profile with { Id = artProjectile };
        }

        var handWeapon = shield ?? OffHandSwing(player, swingHand);
        int? handCritical = SwingWeaponCritical(player, swingHand, playerStats);

        int addedChaos = totem is not null && spell
            ? SacrificeTotemLifeLocked(session, totem, own)
            : sacrifice?.AddedChaos() ?? 0;
        string hand = spell ? "spell" : "main_hand";
        var hitInputs = SupportedHitInputsFor(player, skillId, area: false, weapon: handWeapon, capturedGem: admittedGem,
            projectile: true, addedChaos: addedChaos, totem: totem is not null, projectileTotemLife: totem?.MaxLife);
        bool somaticExplosion = effect == SomaticShellEffect;
        const int somaticExplosionStatSet = 0;
        var areaHitInputs = SupportedHitInputsFor(player, skillId, area: true, weapon: handWeapon, capturedGem: admittedGem,
            projectile: !somaticExplosion, addedChaos: addedChaos, totem: totem is not null, projectileTotemLife: totem?.MaxLife,
            charges: null, nonProjectileStatSet: somaticExplosion ? somaticExplosionStatSet : -1);
        double areaAddedEffectiveness = somaticExplosion
            ? SkillsFor(player).DamageCoefficients(gem.Effect, gem.Level, somaticExplosionStatSet).Added / 10000d
            : AddedEffectiveness(player, gem.Effect, gem.Level);
        string poisonHand = hitInputs?.Secondary == true ? "secondary" : hand;
        if (!spell) otherWarcryExertions += MeleeWarcryTriggersFor(criticalRoll)?.Count ?? 0;
        int totalExertWarcries = spell ? 0 : (cryExerted ? 1 : 0) + otherWarcryExertions + (rallyingDamage.HasValue ? 1 : 0);
        long exertedIncreased = spell ? 0 : ExertedAttackIncreasedDamage(playerStats, own,
            criticalRoll.MirageWarcryExerted ? Math.Max(1, totalExertWarcries) : totalExertWarcries, seismicExerted, ancestralExerted);
        int exertedBaseCrit = spell ? 0 : ActorScale.Saturate((long)ExertedAttackBonusCritPermyriad(totalExertWarcries, playerStats, own)
            + criticalRoll.AmbushBaseCrit);
        long exertedAccuracyIncrease = spell ? 0 : ExertedAttackAccuracyIncrease(totalExertWarcries, playerStats, own);
        var ailmentRows = hitInputs is null ? [] : SupportedAilmentRowsFrom(hitInputs, hand, exertedIncreased, capturePoisonAgainstVines: true);
        long additionalBlindedIncreased = (long)Player(PlayerHitDamage.VsBlindedDamageStat)
            + Own(PlayerHitDamage.VsBlindedDamageStat);
        var blindedRows = hitInputs is null || additionalBlindedIncreased == 0 ? null
            : SupportedAilmentRowsFrom(hitInputs, hand, exertedIncreased + additionalBlindedIncreased, capturePoisonAgainstVines: true);
        var ignite = hitInputs is null ? IgniteSettingsFrom(ailmentRows, hand, Get, player)
            : IgniteWithTargetCondition(ailmentRows, hitInputs, hand, Get, exertedIncreased, player);
        bool weaponAttack = !spell && local is not null && SkillsFor(player).IsAttack(gem.Effect) && !SkillsFor(player).RequiresShield(gem.Effect);
        AttackAccuracyProfile? accuracy = spell ? null : SupportedAccuracy(player, skillId, swingHand, exertedAccuracyIncrease);
        int rating = shield is not null && accuracy is { } shieldAccuracy ? shieldAccuracy.Rating
            : handWeapon is null
                ? (exertedAccuracyIncrease == 0 ? PlayerAccuracy(player, playerStats)
                    : WeaponAccuracyFor(player, null, playerStats, own, gem.Effect, exertedAccuracyIncrease))
                : HandAccuracy(player, swingHand, playerStats, exertedAccuracyIncrease);
        int damagePerChain = Get(Stat.ProjectileDamagePlusPctPerChain);
        int damagePerPierce = Get(Stat.ProjectileDamagePlusPctPerPiercedEnemy);
        int damagePerRemainingChain = Get(Stat.ProjectileDamagePlusPctPerRemainingChain);
        int damagePerPreviousHit = SkillsFor(player).EffectId(gem.Effect) is "SpectralThrow" or "SpectralThrowAltX" or "SpectralThrowAltY"
            ? Get(Stat.SpectralThrowDamageForEachEnemyHitWithSpectralWeaponPlusPct) : 0;
        var distanceDamage = projectileDamage
            ? ProjectileDistanceDamage.Capture(Get, firesArrows
                && hitInputs is { WieldingBow: true, Attack: true, Secondary: false })
            : default;
        bool trackTrajectoryDamage = damagePerChain != 0 || damagePerPierce != 0 || damagePerRemainingChain != 0
            || damagePerPreviousHit != 0 || distanceDamage.HasIncrease;
        int criticalMultiplier = SupportedCriticalMultiplier(player, skillId, handWeapon, hand: swingHand);
        bool finalSpellRepeat = spell && repeat > 0 && repeatsLeft == 0;
        long repeatCrit = finalSpellRepeat ? CriticalStrikePolicy.FinalRepeatIncrease(playerStats, own) : 0;
        if (finalSpellRepeat)
            criticalMultiplier = CriticalStrikePolicy.FinalRepeatMultiplier(criticalMultiplier, playerStats, own);
        if (!spell && criticalRoll.AmbushExerted)
            criticalMultiplier = ActorScale.Add(Stat.BaseCriticalStrikeMultiplier, criticalMultiplier, criticalRoll.AmbushCritMultiplier);
        if (concoction.CriticalMultiplier != 0)
            criticalMultiplier = ActorScale.Add(Stat.BaseCriticalStrikeMultiplier, criticalMultiplier, concoction.CriticalMultiplier);
        var impale = WeaponImpaleRules(playerStats, Stats, !spell, own, attackSource);
        var criticalImpale = spell && (Player(Stat.SpellImpaleOnCritPctChance) != 0 || Own(Stat.SpellImpaleOnCritPctChance) != 0)
            ? WeaponImpaleSettings(playerStats, Stats, attack: false, own, attackSource, critical: true)
            : impale.Base;
        int arrowDistanceCrit = projectileAttack && firesArrows
            ? Get(Stat.ArrowCriticalStrikeChancePlusPctMaxAsDistanceTravelledIncreases) : 0;
        ArrowDistanceCritical? distanceCritical = null;
        int chance = arrowDistanceCrit <= 0
            ? SupportedCriticalChanceFor(player, skillId, release: true, extraIncrease: repeatCrit,
                weaponCritical: handCritical, extraBaseCrit: exertedBaseCrit, projectileContact: true)
            : SupportedCriticalChanceFor(player, SupportedSkill(player, skillId), release: true, extraIncrease: 0,
                weaponCritical: handCritical, extraBaseCrit: exertedBaseCrit, caster: null, projectileContact: true,
                captureAttackChance: roll => distanceCritical = CaptureArrowDistanceCritical(player, arrowDistanceCrit,
                    player.Pools.VsBlindedCriticalPct, roll));
        var shot = new ProjectileOffense(
            hitInputs is null ? DamagePacket.Empty : SupportedHitFrom(hitInputs, suppress: false, additionalIncreased: exertedIncreased),
            spell, rating, chance, criticalMultiplier, gem.Name)
        {
            DistanceCritical = distanceCritical,
            // A totem's, trap's or mine's shot keeps its device as the source of its hits (the damage report's kind).
            Source = SkillDamageSource(player, skillId,
                totem is not null ? "totem" : placedMine == true ? "mine" : placedMine == false ? "trap" : "hit"),
            WeaponAttack = weaponAttack,
            CloseArrowHitMorePct = projectileAttack && firesArrows
                && hitInputs is { WieldingBow: true, Secondary: false }
                ? Get(Stat.UniqueChinSolCloseRangeBowDamagePlusPctFinal) : 0,
            FarArrowHitMorePct = projectileAttack && firesArrows
                && hitInputs is { WieldingBow: true, Secondary: false }
                ? Get(Stat.UniqueFoulbornChinSolNotCloseRangeBowDamagePlusPctFinal) : 0,
            FinalSpellRepeat = finalSpellRepeat,
            DirectAttackContact = hitInputs is { Attack: true, Secondary: false },
            Secondary = hitInputs?.Secondary == true,
            FreezingBowTrigger = weaponAttack && totem is null && swingHand == AttackHand.Main && attackSource?.Bow == true
                ? CaptureFreezingBowTrigger(player, skillId, Player(Stat.MainHandTriggerSocketedSpellOnFreezingHit)) : null,
            OffHandWeapon = swingHand == AttackHand.Off,
            TargetCritical = TargetCriticalBonuses.From(playerStats, own),
            SkeletonWeaponContactSource = weaponAttack && totem is null ? SkeletonWeaponContactSource(player, swingHand, local) : null,
            ProjectileAttack = projectileAttack,
            SkillResistanceInversionChance = !spell && OffHandInvertsElementalResistance(swingHand, playerStats) ? 100 : 0,
            TinctureKill = weaponAttack && totem is null ? TinctureKillBonusFor(player, playerStats, swingHand) : null,
            NoExtraCriticalDamage = CriticalHitsDealNoExtraDamage(playerStats, own, local),
            // Child stages and release specialization can introduce areas after this root is resolved.
            AreaHit = areaHitInputs is null ? DamagePacket.Empty : SupportedHitFrom(areaHitInputs, suppress: false, additionalIncreased: exertedIncreased),
            VsBlindedCriticalChance = SupportedCriticalChanceVsBlinded(player, skillId, release: true, handCritical, extraIncrease: repeatCrit, extraBaseCrit: exertedBaseCrit, projectileContact: true),
            VsGroundCriticalChance = SupportedCriticalChanceVsGround(player, skillId, release: true, handCritical, extraIncrease: repeatCrit, extraBaseCrit: exertedBaseCrit, stats: playerStats, projectileContact: true),
            ActualCaster = actualCaster,
            FromTotem = totem is not null, FromTrapOrMine = placedMine.HasValue, FromMine = placedMine == true,
            Effect = gem.Effect, Level = gem.Level, Quality = gem.Quality, SourceSkill = skillId, Gem = gem.Gem,
            HitPacket = true, ActionSequence = sequence, PlayerAction = playerAction,
            VoidstormDriver = Own(VoidstormTrigger) > 0 && !spell && totem is null && from is null && !fromMirage
                && sacrifice?.Triggered != true && !SkillsFor(player).HasType(gem.Effect, "InbuiltTrigger") ? admittedGem : null,
            SkillStats = new Dictionary<uint, int>(own), ArtVariation = variation, FirstHit = new(),
            FreezingPulseFalloff = SkillsFor(player).EffectId(gem.Effect) is
                "FreezingPulse" or "FreezingPulseAltX" or "FreezingPulseAltY" or "FreezingPulseRoyale",
            RemainingChainDamagePercent = Own(Stat.CobraLashHitAndAilmentDamagePlusPctFinalForEachRemainingChain),
            CompletedChainDamagePercent = Own(Stat.SkillDamagePlusPctFinalPerChainFromSkillSpecificStat),
            DistanceDamage = distanceDamage,
            DamageIncreasePerChain = damagePerChain,
            DamageIncreasePerRemainingChain = damagePerRemainingChain,
            DamageIncreasePerPreviousHit = damagePerPreviousHit,
            DamageIncreasePerPierce = damagePerPierce,
            DamageMoreAfterPierce = Get(Stat.ProjectileDamagePlusPctFinalIfPiercedEnemy),
            DamageMorePerElementalAilment = effect == SpectrumHitEffect
                ? Get(Stat.ElementalHitDamagePlusPctFinalPerEnemyElementalAilment) : 0,
            Spider = hitInputs is null ? null : CaptureSpiderDamage(player, hitInputs,
                AddedEffectiveness(player, gem.Effect, gem.Level), context: false, local: local,
                bow: !spell && WeaponProfileFor(player, activeSet: true).Bow, offHand: swingHand == AttackHand.Off,
                required: trackTrajectoryDamage, extraIncreased: exertedIncreased, forMarkedTarget: true),
            SpiderArea = areaHitInputs is null ? null : CaptureSpiderDamage(player, areaHitInputs,
                areaAddedEffectiveness, context: false, local: local,
                bow: !spell && WeaponProfileFor(player, activeSet: true).Bow, offHand: swingHand == AttackHand.Off,
                required: trackTrajectoryDamage, extraIncreased: exertedIncreased, forMarkedTarget: true),
            MirageSource = totem is null && Own(Stat.SupportMirageArcherBaseDuration) > 0 ? SupportedSkill(player, skillId) : null,
            CriticalTrigger = spell ? null : CaptureCriticalTriggerSource(player, skillId),
            WeaponHitTriggers = weaponAttack && hitInputs is { Attack: true, Secondary: false }
                && attackSource is not null && totem is null && !fromMirage
                ? CaptureWeaponHitTriggers(player, skillId, swingHand, attackSource,
                    swingHand == AttackHand.Both ? OffhandWeaponFor(player) : null, allowUnarmedCritical: false, meleeHit: false) : null,
            BowKillTrigger = weaponAttack && hitInputs is { Attack: true, Secondary: false }
                && totem is null && from is null && !fromMirage
                ? CaptureBowKillTrigger(player, attackSource, playerStats) : null,
            KineticFluxDriver = !spell && totem is null && from is null && sacrifice?.Triggered != true
                && (Own(Stat.SupportKineticInstabilityChanceToCreateInstabilityOnCriticalStrikePct) > 0
                    || Own(Stat.SupportKineticInstabilityChanceToCreateInstabilityOnKillPct) > 0) ? admittedGem : null,
            Penetration = Penetration.Of(playerStats, Stats, !spell, own, local), ResistanceMods = HitResistMods(playerStats, own, local),
            ImpaleSettings = impale.Base, CriticalImpaleSettings = criticalImpale, ImpaleMasteries = new(impale),
            AccuracyProfile = accuracy, CriticalRoll = criticalRoll,
            Leech = Game.WithExertedAttackLeech(
                HitLeechSources(playerStats, !spell, own, weaponAttack ? local : null, secondary: hitInputs?.Secondary == true),
                totalExertWarcries, playerStats, own, ambush: criticalRoll.AmbushExerted), WeaponLocal = local,
            ImpaleChance = spell ? 0 : Get(Stat.ImpaleOnHitPctChance),
            // Burning Arrow's 25% base_chance_to_ignite_% and the caster's sources, with the panel's ignite range.
            Ignite = WithOverheat(player, skillId, NotedIgnite(player, skillId,
                WithIgniteSpread(ignite, playerStats, own, spell, hand))),
            Poison = WithOverheat(player, skillId, PoisonSettingsFrom(ailmentRows, poisonHand, Get, local,
                projectileAttack: projectileDamage && !spell,
                applyTriggeredSpellPoison: hitInputs?.ApplyTriggeredSpellPoison == true, player: player)),
            PoisonSkill = hitInputs is null ? default : SkillPoisonStats.Of(hitInputs.ActiveSkill, Get),
            EssenceDrain = EssenceDrainCast(player, skillId, gem.Effect, admittedGem, actualCaster ?? playerStats, placedMine,
                castingTotem: totem),
            GhorrDotMore = GhorrDotMore(player, skillId),
            Bleed = spell ? MonsterIgnites.Settings.None : WithOverheat(player, skillId, BleedSettings(ailmentRows, "main_hand", Get, local, melee: false,
                bow: WeaponProfileFor(player, activeSet: true).Bow, projectileAttack: projectileAttack, player: player)),
            VsBlinded = blindedRows is null || hitInputs is null ? null : new(
                SupportedHitFrom(hitInputs, suppress: false, additionalIncreased: exertedIncreased + additionalBlindedIncreased),
                areaHitInputs is null ? DamagePacket.Empty
                    : SupportedHitFrom(areaHitInputs, suppress: false,
                        additionalIncreased: exertedIncreased + additionalBlindedIncreased),
                WithOverheat(player, skillId, NotedIgnite(player, skillId, WithIgniteSpread(
                    IgniteWithTargetCondition(blindedRows, hitInputs, hand, Get, exertedIncreased + additionalBlindedIncreased, player),
                    playerStats, own, spell, hand))),
                spell ? MonsterIgnites.Settings.None
                    : WithOverheat(player, skillId, BleedSettings(blindedRows, "main_hand", Get, local, melee: false,
                        bow: WeaponProfileFor(player, activeSet: true).Bow, projectileAttack: projectileAttack, player: player)),
                WithOverheat(player, skillId, PoisonSettingsFrom(blindedRows, poisonHand, Get, local,
                    projectileAttack: projectileDamage && !spell,
                    applyTriggeredSpellPoison: hitInputs.ApplyTriggeredSpellPoison, player: player))),
            MaimChance = spell ? 0 : ActorScale.Saturate((long)Get(Stat.ProjectileAttacksChanceToMaimOnHitPctIfYouHaveBeastMinion)
                + (projectileDamage && Get(Stat.KeystoneBarbedTips) != 0 ? 100 : 0)),
            AccuracyMoreUnique = player.Pools.AccuracyMoreVsUniquePct,
            LocalStunThresholdReduction = spell ? 0 : local?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0,
            WeaponClass = spell ? null : (handWeapon ?? WeaponFor(player)).ItemClass ?? "",
            AccuracyMoreClose = player.Pools.AccuracyMoreInCloseRangePct,
            AlwaysHits = AttackAccuracyProfile.AlwaysHits(playerStats, own, spell ? null : local), FarShot = projectileDamage && Get(Stat.PlayerFarShot) != 0,
            PointBlank = projectileDamage && Get(Stat.KeystonePointBlank) != 0,
            ReturnMultiplier = ProjectileReturn.DamageMore(Get), Blind = BlindHitInput.Capture(playerStats, own, local),
            // A spell's action spawns its projectiles itself, every one of a volley, from where it stands (Frida
            // 2026-10-29, 0x141ec47e0 from the action at 0x141e9a160): a server object for them was a second fireball.
            // The older packet-driven Burning Arrow control missed local input prediction: real mouse input creates
            // a client projectile too. ClientDrawsPrimaryProjectile handles its visual without changing simulation.
            // Spectral Throw's action draws its own weapon too (Frida 2026-11-02): a server object was a second one.
            // Arrow Nova's volley is drawn by the client (the 18 SplitArrowDefault children were client objects), but
            // its payload arrow is not, so the server still sends that one object.
            // Kinetic Bolt's ZigZagProjectile action creates and zig-zags both primary and secondary projectiles locally.
            // Molten Strike's action spawns its local chunks on melee hit (0x141a6a4b0 -> 0x141ba7c30); server objects would duplicate them.
            // Splitting Steel's ImpactingSteel action predicts and spawns both the primary bolt and split shards locally.
            ClientPredicted = totem is not null || spell
                || GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(SkillsFor(player).EffectId(gem.Effect))
                || effect == SpectralHelixEffect && from is null
                || SkillsFor(player).EffectId(gem.Effect) is "KineticBolt" or "KineticBoltAltX" or "KineticBoltAltY" || IsLightningStrike(gem.Effect)
                || GatewayProjectileSkillProfiles.IsMoltenStrike(SkillsFor(player).EffectId(gem.Effect))
                || GatewayProjectileSkillProfiles.IsSplittingSteel(SkillsFor(player).EffectId(gem.Effect)) && from is null && !fromMirage,
            // Only where the skill's recipe draws nothing of its own (PresentationFor prefers this one).
            Presentation = rain
                // Arrow Nova's payload is the support's rain rig: the official server sends no payload object, only
                // this effect at the release and again where the volley leaves the ground (Frida 2026-11-04).
                ? new()
                {
                    LaunchHeight = release is { } bow ? bow.HeightSteps : null,
                    EventEffect = static e => e.Projectile.ParentId == 0
                        && e.Kind is ProjectileEventKind.Spawn or ProjectileEventKind.End
                        ? "Metadata/Effects/Spells/supports/arrow_rain/rain_rig.ao" : null,
                    // The official server attaches the skill's own arrow art to the rig's projectile bone, which is
                    // what draws the arrow leaving the bow (the rain rig alone is only the caster's animation).
                    AttachEffect = SkillsFor(player).ProjectileAo(profile.Id) is { } arrowAo
                        ? (arrowAo, "aux_projectile_attach") : null,
                    // The native rain rig's player-side Positioned uses flags0 0x04 with the Animation.dat row (22,
                    // SpellAreaOfEffect) and its -172.0 value; the landing effect keeps the plain layout.
                    EffectAnimatedFlags = 9,
                    // The official rain rig's Animated bit3 word: 6 at the caster (the up-cast), 0 at the target
                    // (the landing); sending 0 on both made the player side play the landing backwards.
                    SpawnAnimatedId = 6,
                    SpawnAtCaster = true,
                    SpawnFlags0 = 4,
                    SpawnAnimationWord = 22,
                    SpawnAnimationValue = -172f,
                    EffectLifetime = ProjectileRuntime.Time(1)
                }
                : definition.Presentation is null
                    ? release is { } launch
                        ? WithArrowTerrainAttachment(new() { LaunchHeight = launch.HeightSteps }, player, profile.Id, Get)
                        : ArrowTerrainAttachmentChancePercent(player, profile.Id, Get) is not null
                            ? WithArrowTerrainAttachment(new(), player, profile.Id, Get)
                            : null
                    : null,
        };
        shot = shot with { IntimidatingCryExerted = cryExerted, OtherWarcryExertions = otherWarcryExertions, RallyingDamage = rallyingDamage };
        if (SkillsFor(player).EffectId(gem.Effect) == "LightningArrowAltX")
            shot = shot with { Electrocution = CaptureElectrocution(Get) };
        if ((somaticExplosion || GatewayProjectileSkillProfiles.IsIceShot(SkillsFor(player).EffectId(gem.Effect)))
            && areaHitInputs is { } coneInputs)
        {
            shot = shot with
            {
                ConeAilments = CaptureConeAilments(0),
                BlindedConeAilments = additionalBlindedIncreased == 0 ? null : CaptureConeAilments(additionalBlindedIncreased),
            };

            ProjectileOffense.AreaAilments CaptureConeAilments(long additionalIncreased)
            {
                var rows = SupportedAilmentRowsFrom(coneInputs, hand, additionalIncreased, capturePoisonAgainstVines: true);
                var ignite = IgniteWithTargetCondition(rows, coneInputs, hand, Get, additionalIncreased, player);
                return new(WithOverheat(player, skillId, WithIgniteSpread(ignite, playerStats, own, spell, hand)),
                    WithOverheat(player, skillId, BleedSettings(rows, hand, Get, local, melee: false, bow: WeaponProfileFor(player, activeSet: true).Bow,
                        projectileAttack: !somaticExplosion, player: player)),
                    WithOverheat(player, skillId, PoisonSettingsFrom(rows, hand, Get, local, projectileAttack: !somaticExplosion, player: player)));
            }
        }
        if (forbiddenRite)
            shot = shot with { ForbiddenRite = CaptureForbiddenRite(player, admittedGem, totem, Get, variation) };
        if (spell && repeat > 0)
        {
            double more = GreaterEchoHitMore(repeat, Own);
            shot = shot with { Hit = shot.Hit.Scale(more), AreaHit = shot.AreaHit?.Scale(more), HitProfileMore = more };
        }
        if (reoccurrenceMore != 1)
            shot = shot.ScaleDamage(reoccurrenceMore);
        if (totem is not null)
        {
            double totemDotMore = Math.Max(0, 1 + Get(Stat.SupportTotemDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Get(Stat.SupportAdditionalTotemDamagePlusPctFinal) / 100d);
            shot = shot with
            {
                DotProfileMore = shot.DotProfileMore * totemDotMore,
                Soulrend = shot.Soulrend is { } sr ? sr with { DamagePerSecond = sr.DamagePerSecond * totemDotMore } : null,
            };
        }
        if (hitAndAilmentMore != 1) shot = shot.ScaleHitAndAilmentDamage(hitAndAilmentMore);
        if (frostbolt && Get(Stat.FrostboltProjectileAcceleration) is > 0 and var acceleration)
            profile = profile with
            {
                Acceleration = ProjectileSpeed.AccelerationCellsPerSecondSquared(baseSpeed, acceleration,
                    Player, ProjectileSkillSpeed, frostboltSpeedFinal),
            };
        if (VenomGyreEffect(effect) && totem is null && from is null && !fromMirage
            && sacrifice is { Triggered: false })
        {
            shot = shot with { VenomGyre = CaptureVenomGyre(player, gem.Effect, Get, Player, Own, variation, sacrifice) };
        }
        uint emitter = totem?.Id ?? player.Id;
        int epoch = player.ProjectileEpoch;
        var use = new ProjectileUse(profile, new(emitter, epoch), new(emitter, epoch), 1, origin, target)
        {
            Payload = shot, ReturnAnchor = new(emitter, epoch), Sequence = sequence, RepeatsLeft = repeatsLeft,
            IgnoreForceWall = Get(Stat.ProjectilesIgnoreWallOfForce) != 0,
            EnemyContactsFrom = Get(Stat.CloseRangeEnemiesAvoidYourProjectiles) != 0 ? TargetAccuracy.CloseRangeCells : 0,
            RadialLaunchOffset = radialRelease && totem is null && from is null ? ahead : 0,
        };
        bool ownerAttack = !spell && totem is null && from is null && !fromMirage
            && !SkillsFor(player).HasType(gem.Effect, "InbuiltTrigger");
        int steelCost = ownerAttack ? Own(Stat.SteelAmmoConsumedPerUse)
            : totem is not null ? Own(Stat.SteelAmmoConsumedPerUseByTotem) : 0;
        int extraSteelCost = ownerAttack && Get(Stat.ProjectilesAreNotFired) == 0
            ? Player(Stat.SteelAmmoConsumedPerUseWithAttacksThatFireProjectiles) : 0;
        int spent = SpendProjectileSteelShards(player, session, steelCost, extraSteelCost,
            Player(Stat.SkillsFireXAdditionalProjectilesFor4SecondsAfterConsuming8SteelAmmo),
            Get(Stat.SteelSkillPctChanceToNotConsumeAmmo));
        int singleArrowArea = firesArrows && profile.Count == 1
            && profile.CountConsumer == ProjectileCountConsumer.Primary && SkillsFor(player).EffectId(gem.Effect) != "GalvanicArrowAltX"
            ? Get(Stat.AreaOfEffectPlusPctFinalForBowAttacksFiringSingleProjectile) : 0;
        var context = new ProjectileReleaseContext(player, session, skillId, gem, variation, Get, Player, Own)
        {
            NotHandCast = totem is not null || from is not null || sacrifice?.Triggered == true,
            SteelShardsSpent = spent,
            SingleBowProjectileAreaMultiplier = Math.Max(0, 1 + singleArrowArea / 100d),
            RepeatAreaIncrease = spell ? RepeatSpellAreaIncrease(key => Player(key) + Own(key), repeat, repeat > 0 && repeatsLeft == 0) : 0,
            CapturedStats = capturedSkill is null ? null : own,
        };
        if (IsExplosiveArrow(SkillsFor(player).EffectId(gem.Effect)) && areaHitInputs is not null)
            use = use with { Payload = shot with { ExplosiveFuse = CaptureExplosiveFuse(context, areaHitInputs, playerStats, own, hand, local) } };
        use = definition.SpecializeRelease?.Invoke(context, use) ?? use;
        if (ownerAttack && (!rain || IsKineticRain(SkillsFor(player).EffectId(gem.Effect)))
            && sacrifice?.Triggered != true && attackSource?.WieldingWand == true
            && Get(Stat.SkillCanFireWandProjectiles) != 0 && Get(Stat.ProjectilesAreNotFired) == 0
            && use.Payload is ProjectileOffense wandShot)
            use = use with { Payload = wandShot with { FiresWandProjectiles = true } };
        if (ownerAttack && projectileDamage && sacrifice?.Triggered != true && use.Payload is ProjectileOffense ownerShot)
            use = use with { Payload = ownerShot with { OwnerAttackProjectile = true } };
        if (use.Profile.SequentialDelay > 0 && use.CanEmit is null)
            use = use with
            {
                CanEmit = () => session.Active && player.PlayerLife > 0 && player.ProjectileActive(epoch)
                    && (totem is null || SpellTotemCurrent(player, totem)),
            };
        return use;
    }
}
