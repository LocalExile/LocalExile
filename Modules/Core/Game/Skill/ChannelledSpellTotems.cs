using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    sealed class TotemChannelProgress
    {
        public (int X, int Y) LastAim;
        public StormBurstChannel? StormBurst;
    }

    static readonly RuleTable<TotemState.Totem, TotemChannelProgress> TotemChannelStates = new();

    static bool IsChannelledSpellTotemEffect(Player player, int effect)
    {
        string? id = SkillsFor(player).EffectId(effect);
        return IsLightningTendrils(id) || IsBlightChannel(id) || IsScorchingRay(id) || IsIncinerate(id) || IsStormBurst(id)
            || IsFlameblastGem(id) || IsDivineIre(player, effect);
    }

    static void EndStormBurstTotem(Player player, TotemState.Totem totem, double at)
    {
        if (!TotemChannelStates.TryGetValue(totem, out var progress) || progress.StormBurst is not { } burst) return;
        progress.StormBurst = null;
        burst.ReleasedAt = ProjectileRuntime.Time(at);
        if (player.ProjectileRuntime is not { Active: true } session) return;
        session.ScheduleContact(burst.ReleasedAt.Value, () => true, () =>
        {
            bool valid = player.PlayerLife > 0 && !player.LeavingArea
                && SpellTotemSourceCurrent(player, totem, requireLivingTotem: false)
                && GemSourceLifetimeCurrentLocked(player, totem.SkillId, burst.Effect, burst.Source)
                && GemSkillInstanceDisabled(player, burst.Effect, totem.SkillId) is null;
            ProjectileSession.DetonateStormBurst(burst, valid, (orb, radius, scale, phase) =>
                StormBurstTotemHit(player, session, totem, burst.Sequence, orb, radius, scale, phase));
        });
    }

    static void StormBurstTotemHit(Player player, ProjectileSession session, TotemState.Totem totem, ushort sequence,
        StormBurstOrb orb, int radius, double scale, string phase)
    {
        var at = orb.Position;
        if (GameServer.Core.Diagnostics.ServerTrace.Projectiles)
            Console.WriteLine($"[gateway] {player.Connection.Remote} Storm Burst totem orb {orb.Number} {phase} at {at}");
        TotemNovaLocked(player, session, totem, at, radius, sequence, damageMore: orb.More * scale,
            ailmentDamageMore: orb.More * scale, sharedCritical: orb.Critical, decayMore: scale,
            targetFilter: (_, cell) => player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(at, cell, sight, 1));
    }

    static void ReleaseChannelledSpellTotemTickLocked(Player player, ProjectileSession session, TotemState.Totem totem,
        int effect, string effectId, (int X, int Y) aim, ushort sequence, double now)
    {
        var skill = SupportedSkill(player, totem.SkillId);
        var own = skill.Stats;
        var caster = TotemCasterStats(CharacterPlayerStats(player));
        var progress = TotemChannelStates.GetOrCreateValue(totem);
        progress.LastAim = aim;

        if (IsBlightChannel(effectId))
        {
            PulseTotemBlightLocked(player, totem, effect, effectId, own, caster, aim, now);
            return;
        }
        if (IsScorchingRay(effectId))
        {
            PulseTotemScorchingRayLocked(player, totem.Id, totem.At, own, caster, aim, now, sourceDamageMore: 1, totem: totem);
            return;
        }
        if (IsStormBurst(effectId))
        {
            if (progress.StormBurst is not { } burst)
            {
                if (BeginStormBurst(player, totem.SkillId, sequence, skill, player.ActionCount) is not { } started) return;
                progress.StormBurst = burst = started;
                session.ScheduleContact(ProjectileRuntime.Time(totem.Until),
                    () => ReferenceEquals(progress.StormBurst, started), () => EndStormBurstTotem(player, totem, totem.Until));
            }
            session.AddStormBurstOrbs(burst, totem.At, () => progress.LastAim, Current,
                () => CaptureSkillCriticalRoll(player, totem.SkillId),
                (orb, radius, scale, phase) => StormBurstTotemHit(player, session, totem, sequence, orb, radius, scale, phase),
                more: 1);
            return;

            bool Current() => SpellTotemCurrent(player, totem)
                && GemSourceLifetimeCurrentLocked(player, totem.SkillId, effect, burst.Source);
        }
    }

    static void PulseTotemBlightLocked(Player player, TotemState.Totem totem, int effect, string effectId,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, (int X, int Y) aim, double now)
    {
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => caster.GetValueOrDefault(k);
        int Get(uint k) => Own(k) + Player(k);
        int baseRadius = effectId == "BlightAltX" ? 28 : 26;
        int radius = SkillRadius(player, baseRadius, own, spell: true, effect, caster);
        int maximum = Own(Stat.DisplayMaxBlightStacks);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own);
        double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Player, Own);
        if (maximum <= 0 || seconds <= 0 || radius <= 0) return;

        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.ChaosDamagePlusPct) + Get(Stat.AreaDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        double more = Math.Max(0, 1 + Own(Stat.SupportTotemDamagePlusPctFinal) / 100d);
        if (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
        {
            increased += DamageStats.SpellIncrease(Get);
            more *= PlayerHitDamage.SpellDamageMore(caster.GetValueOrDefault, DamageTypeHistory.Chaos);
            if (caster.GetValueOrDefault(Stat.HasArcaneSurge) != 0)
                more *= Math.Max(0, 1 + Own(Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge) / 100d);
        }
        double multiplier = 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d;
        more *= Math.Max(0, 1 + Own(Stat.SupportAdditionalTotemDamagePlusPctFinal) / 100d);
        foreach (uint stat in ChaosAreaDotSupportMore)
            more *= Math.Max(0, 1 + Own(stat) / 100d);
        double dps = DamageStats.ProhibitedOverTime(DamageType.Chaos, Get) ? 0
            : Own(Stat.BaseChaosDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100d) * Math.Max(0, multiplier) * more
                * Game.SupportedDotMore(DamageType.Chaos, Get);
        dps = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Chaos, dps, seconds)).DamagePerSecond;
        var cast = new BlightCast(player, dps, maximum, effectId == "BlightAltX", ShieldedEnemyChaosMore(Get));
        int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
        int regeneration = Get(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct);
        var origin = totem.At;
        var direction = (X: aim.X - origin.X, Y: aim.Y - origin.Y);
        if (direction == (0, 0)) direction = (1, 0);

        foreach (var (id, monster) in player.Area.MonstersNear(origin, radius))
        {
            if (monster is not { Hostile: true, Dead: false, Invulnerable: false, Life: > 0, OwnerId: null, WorldHidden: false }
                || ArenaHazards.Untargetable(player, monster)) continue;
            var at = monster.Walk.Position(now);
            if (!AimedPulseChannel.InFront(origin, direction, at) || Dist(origin, at) > radius) continue;
            var state = BlightOn(player.Area, id, monster, now);
            state.Accrue(monster, now);
            double rate = Math.Max(.25, monster.RecipientDebuffRate);
            if (state.Layers.Count == 0 && state.HinderUntil <= now)
                ApplyBlightHinderLocked(monster, state, slow, hinder / rate, regeneration, Get(Stat.HinderEnemyChaosDamageTakenPlusPct), now);
            state.Add(new(cast, now + seconds / rate), monster);
            PresentBlight(player.Area, id, state);
        }
    }

    static double TotemScorchingRayDps(Player player, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> stats, double duration, double sourceDamageMore, double now)
    {
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.FireDamagePlusPct) + Get(Stat.ElementalDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.BurnDamagePlusPct)
            + Get(Stat.FireBeamDamagePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        double more = DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal))
            * Math.Max(0, 1 + own.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d)
            * FireDotInspirationFactor(player, now, own);
        if (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
        {
            increased += DamageStats.SpellIncrease(Get);
            more *= PlayerHitDamage.SpellDamageMore(caster.GetValueOrDefault, DamageTypeHistory.Fire);
            if (caster.GetValueOrDefault(Stat.HasArcaneSurge) != 0)
                more *= Math.Max(0, 1 + own.GetValueOrDefault(Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge) / 100d);
        }
        foreach (uint key in SearingBondDamageMore)
            more *= Math.Max(0, 1 + own.GetValueOrDefault(key) / 100d);
        double multiplier = Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d);
        double dps = own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute) / 60d
            * Math.Max(0, 1 + increased / 100d) * more * multiplier
            * Game.SupportedDotMore(DamageType.Fire, Get) * sourceDamageMore;
        return new SkillDamageContext(SkillHitKind.Spell, stats).OverTime(new(DamageType.Fire, dps, duration)).DamagePerSecond;
    }

    public static void PulseTotemScorchingRayLocked(Player player, uint sourceId, (int X, int Y) origin,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, (int X, int Y) aim, double now,
        double sourceDamageMore = 1) =>
        PulseTotemScorchingRayLocked(player, sourceId, origin, own, caster, aim, now, sourceDamageMore, totem: null);

    public static void PulseTotemScorchingRayLocked(Player player, uint sourceId, (int X, int Y) origin,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, (int X, int Y) aim, double now,
        double sourceDamageMore, TotemState.Totem? totem)
    {
        var stats = MergeSkillStats(caster, own);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, own.GetValueOrDefault);
        double dps = TotemScorchingRayDps(player, own, caster, stats, duration, sourceDamageMore, now);
        double length = RayBaseLength * Math.Max(0, 1 + Get(Stat.FireBeamLengthPlusPct) / 100d);
        int rawExposure = own.GetValueOrDefault(Stat.BaseFireDamageResistancePct);
        int exposure = rawExposure < 0 ? InflictedExposure(Get, DamageType.Fire, rawExposure) : 0;
        if (length <= 0 || duration <= 0 || (dps <= 0 && exposure >= 0)) return;

        int maximum = Math.Max(1, own.GetValueOrDefault(Stat.DisplayMaxFireBeamStacks));
        double extraStage = Math.Max(0, 1 + own.GetValueOrDefault(Stat.FireBeamAdditionalStackDamagePlusPctFinal) / 100d);
        double angle = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        var area = ScorchingRayAreas.GetOrCreateValue(player.Area);
        if (totem is null || !area.TotemBeams.TryGetValue(totem, out var beam))
        {
            beam = new(player, angle);
            if (totem is not null) area.TotemBeams[totem] = beam;
        }
        beam.CastInterruption = totem?.CastInterruption ?? 0;
        beam.Angle = angle;
        beam.Pulse++;
        beam.Length = length;
        beam.Dps = dps;
        beam.Duration = duration;
        beam.Maximum = maximum;
        beam.ExtraStage = extraStage;
        beam.Exposure = exposure;
        AdvanceRayContacts(area, beam, new(player, sourceId), origin, now, paidPulse: true);
    }

    static void TickFlameblastTotem(Player player, TotemState.Totem totem, double range, double now, WorldRecordBuilder bytes)
    {
        if (TotemCastSeconds(player, totem, now) is not double interval) return;
        var spell = SupportedSkill(player, totem.SkillId);
        var stats = spell.Stats;
        var target = PickSpellTotemTarget(player, totem, range, now, preferSight: true);
        bool held = TotemChannels.TryGetValue(totem, out var active) && active.Active;
        if (target.Monster is null)
        {
            if (held)
            {
                StopTotemChannel(player, totem, bytes);
                Explode(active!);
            }
            return;
        }

        // Flameblast keeps its circle anchored while charging a burst. After a Flameblast of Celerity auto-burst
        // (ReaimNext with Pulses == 0), restart the channel if the target moved so both server and client circles move.
        if (held && active!.ReaimNext && active.Pulses == 0)
        {
            if (active.Aim != target.Pos)
            {
                StopTotemChannel(player, totem, bytes);
                held = false;
            }
            else active.ReaimNext = false;
        }

        var aim = held && (!active!.ReaimNext || active.Pulses > 0) ? active.Aim : target.Pos;
        if (!AdvanceAimedTotemChannel(player, totem, bytes, now, interval, aim, out var channel))
        {
            var caster = TotemCasterStats(CharacterPlayerStats(player));
            channel.StartingStages = Math.Max(0, stats.GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages)
                + caster.GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages));
            return;
        }
        int maximum = Math.Max(1, stats.GetValueOrDefault(Stat.FlameblastMaximumStages));
        channel.Pulses = Math.Min(maximum, channel.Pulses + 1 + channel.StartingStages);
        channel.StartingStages = 0;
        if (channel.Pulses < maximum) return;
        bool autoBurst = SkillsFor(player).EffectId(spell.Effect) == "FlameblastAltX";
        if (!autoBurst) StopTotemChannel(player, totem, bytes);
        Explode(channel);
        channel.Pulses = 0;
        if (autoBurst) channel.ReaimNext = true;

        void Explode(TotemChannel state)
        {
            int pulses = state.Pulses;
            if (pulses == 0 || !SpellTotemCurrent(player, totem)) return;
            var explodeAim = state.Aim;
            ushort sequence = state.Sequence;
            double startedAt = state.StartedAt;
            var (baseRadius, hitMore, ailmentMore) = FlameblastRelease(stats, pulses);
            var area = SkillAreaStats(player, stats, spell.Effect, TotemCasterStats(CharacterPlayerStats(player)));
            int radius = SkillArea.Radius(baseRadius, area.GetValueOrDefault, spell: true);
            double focus = FocusedChannelMore(now - startedAt,
                stats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));
            var session = ProjectilesFor(player);
            var lifetime = CombatLifetime;
            long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
            session.ScheduleContact(due,
                () => ReferenceEquals(lifetime, CombatLifetime) && SpellTotemCurrent(player, totem),
                () => TotemNovaLocked(player, session, totem, explodeAim, radius, sequence,
                    damageMore: focus * hitMore, ailmentDamageMore: focus * ailmentMore,
                    targetFilter: (id, _) => player.Area.Monsters.TryGetValue(id, out var m)
                        && SpellTotemTargetable(player, id, m)));
        }
    }
}
