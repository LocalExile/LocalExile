using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    const ushort IncinerateStagesBuff = 228;
    const int IncinerateBaseLength = 25;
    const double IncinerateBaseHalfAngle = 15;
    const double IncinerateFirstStageFraction = .5825;
    internal const int TempleScholarIncinerate = 2510;
    internal const int TempleIncinerateStageCount = 4;

    static void ScheduleTempleIncinerate(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, (int X, int Y) aim, ushort sequence, double started, double duration)
    {
        var session = ProjectilesFor(player);
        if (!session.Active || duration <= 0) return;
        double interval = duration / TempleIncinerateStageCount;
        var skills = SkillsFor(player);
        var stats = NativeMonsterSkillStats(skills, TempleScholarIncinerate, monster.Level);
        int stageMore = NativeMonsterStat(stats, Stat.FlamethrowerDamagePlusPctPerStageFinal);
        var facing = ProjectileSession.Vector(aim) - ProjectileSession.Vector(monster.Walk.Position(started));
        for (int stage = 0; stage < TempleIncinerateStageCount; stage++)
        {
            string metadata = $"Metadata/Projectiles/Flamethrower{stage + 1}";
            if (skills.Projectile(metadata) is not { } art) continue;
            var flame = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, false, skills.ProjectileContactCells(art.Id) ?? 1);
            double reach = attack.Range * (.7 + stage * .1);
            var payload = attack with { Damage = attack.Damage.Scale(Math.Max(0, 1 + stageMore * stage / 100d)) };
            long at = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(started + (stage + .5) * interval));
            session.Schedule(at, () => session.Active && MonsterActionCurrent(player, id, monster, action), () =>
            {
                var from = monster.Walk.Position(AreaTime(player));
                var direction = facing.Length > 0 ? facing.Unit : new ProjectileVector(0, -1);
                var target = ProjectileSession.Vector(from) + direction * reach;
                var use = MonsterProjectileUse(session, id, monster, payload with { Projectile = flame }, flame, action,
                    orderedAim: ((int)Math.Round(target.X), (int)Math.Round(target.Y)), sequence: sequence);
                return use with { Profile = use.Profile with { Range = reach, Pierce = -1 } };
            });
        }
    }

    internal sealed class IncinerateChannel(SupportedGem source, int action, int epoch, int interruption, int maximum,
        int initialStages, double started)
    {
        public readonly SupportedGem Source = source;
        public readonly int Action = action, Epoch = epoch, Interruption = interruption, Maximum = maximum;
        public readonly int InitialStages = initialStages;
        public readonly double Started = started;
        public int Stages, Pulses;
    }

    readonly record struct IncinerateWave(double Speed, double IgniteMore, bool AlwaysIgnites);

    static (double HitMore, IncinerateWave Wave, double LengthScale)? IncinerateReleaseProfile(
        string? effect, IReadOnlyDictionary<uint, int> stats)
    {
        bool ignites = stats.GetValueOrDefault(Stat.ExpandingFireConeFinalWaveAlwaysIgnite) != 0;
        int hitMore = stats.GetValueOrDefault(Stat.ExpandingFireConeReleaseHitDamagePlusPctFinal);
        int igniteMore = stats.GetValueOrDefault(Stat.ExpandingFireConeReleaseIgniteDamagePlusPctFinal,
            stats.GetValueOrDefault(Stat.GrantExpandingFireConeReleaseIgniteDamagePlusPctFinal));
        if (!ignites && hitMore == 0 && igniteMore == 0) return null;
        bool expanse = effect == "IncinerateAltX";
        return (Math.Max(0, 1 + hitMore / 100d), new(expanse ? 60 : 220, Math.Max(0, 1 + igniteMore / 100d), ignites),
            expanse ? 2 : 1.4);
    }

    static bool IsIncinerate(string? effect) => effect is "Incinerate" or "IncinerateAltX" or "IncinerateAltY" or "IncinerateRoyale";

    static IncinerateChannel BeginIncinerate(Player player, SupportedGem source, int action)
    {
        var stats = CharacterPlayerStats(player);
        var (maximum, extra) = IncinerateStages(source.Stats, stats);
        return new(source, action, player.ProjectileEpoch, player.ActionInterruptionGeneration,
            maximum, extra, AreaTime(player));
    }

    static (int Maximum, int Extra) IncinerateStages(IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster)
    {
        int Get(uint key) => own.GetValueOrDefault(key) + caster.GetValueOrDefault(key);
        int maximum = Get(Stat.ExpandingFireConeMaximumNumberOfStages) + Get(Stat.ExpandingFireConeAdditionalMaximumNumberOfStages);
        int extra = Get(Stat.IncinerateStartsWithXAdditionalStages);
        return (Math.Clamp(maximum, 1, 255), Math.Clamp(extra, 0, 254));
    }

    static void PresentIncinerateStages(Player player, ushort skill, int stages)
    {
        if (player.Closed || player.LeavingArea) return;
        if (stages == 0) player.Area.Buffs.Clear(player.Id, IncinerateStagesBuff, player.Id);
        else player.Area.Buffs.Set(player.Id, new(IncinerateStagesBuff, player.Id, skill, Stacks: (ushort)stages, KeepInstance: true));
    }

    static void RetireIncinerateLocked(Player player, int generation)
    {
        if (!AimedPulseChannels.TryGetValue(player, out var channel) || channel.Generation != generation
            || channel.Incinerate is not { } cast) return;
        AimedPulseChannels.Remove(player);
        if (cast.Stages != 0) PresentIncinerateStages(player, channel.Skill, 0);
    }

    static int IncinerateLength(Player player, SupportedGem source, int stage, double factor = 1,
        IReadOnlyDictionary<uint, int>? caster = null)
    {
        var stats = SkillAreaStats(player, source.Stats, source.Effect, caster);
        int Get(uint key) => stats.GetValueOrDefault(key);
        int added = Math.Min(stage * Get(Stat.ExpandingFireConeRadiusPlusPerStage), Get(Stat.ExpandingFireConeRadiusLimit));
        return SkillArea.Radius((int)Math.Round((IncinerateBaseLength + added) * factor), Get, spell: true);
    }

    static bool IncinerateContact(Player player, (int X, int Y) origin, (double X, double Y) direction,
        uint id, (int X, int Y) at, double halfAngle, int length) =>
        GroundSlamWave.Covers(direction, origin, at, halfAngle, length)
        && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(origin, at, sight, 1))
        && player.Area.Monsters.TryGetValue(id, out var monster) && !monster.WorldHidden;

    static double IncinerateMore(IReadOnlyDictionary<uint, int> stats, int stage, double elapsed)
    {
        double focus = FocusedChannelMore(elapsed,
            stats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));
        return focus * Math.Max(0, 1 + stage * stats.GetValueOrDefault(Stat.FlamethrowerDamagePlusPctPerStageFinal) / 100d);
    }

    static Task PulseIncinerate(Player player, AimedPulseChannel channel, IncinerateChannel cast,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, double pact)
    {
        (int X, int Y) origin;
        (double X, double Y) direction;
        int stage;
        double now;
        lock (LevelUpdatesFor(player).Gate)
        {
            now = AreaTime(player);
            if (!ChannelCurrent(player, channel.Skill, cast.Action, channel.Generation, now)
                || cast.Interruption != player.ActionInterruptionGeneration || PlayerActionBlocked(player, now, now))
                return Task.CompletedTask;
            stage = Math.Min(cast.Maximum, cast.InitialStages + ++cast.Pulses / 2);
            if (cast.Stages != stage)
            {
                cast.Stages = stage;
                PresentIncinerateStages(player, channel.Skill, stage);
            }
            origin = player.Walk.Position(now);
            direction = NormalizedIncinerateDirection(channel, origin);
        }

        int length = IncinerateLength(player, cast.Source, stage);
        var own = cast.Source.Stats;
        double halfAngle = IncinerateBaseHalfAngle
            * (1 + Math.Clamp(stage * own.GetValueOrDefault(Stat.ExpandingFireConeAnglePlusPctPerStage), 0, 300) / 100d);
        return AreaSkillHitForUse(null, player, channel.Skill, gem, origin, origin, immediate: true,
            sequence: player.ChannelSkillSequence, actionToken: cast.Action, channelGeneration: channel.Generation,
            radiusOverride: length, hitAndAilmentMore: pact * IncinerateMore(own, stage, now - cast.Started), nearbyOnly: true,
            targetFilter: (id, at) => IncinerateContact(player, origin, direction, id, at, halfAngle, length),
            extraDamageIncreased: (long)stage * own.GetValueOrDefault(Stat.IncinerateDamagePlusPctPerStage));
    }

    static (double X, double Y) NormalizedIncinerateDirection(AimedPulseChannel channel, (int X, int Y) origin)
    {
        var direction = channel.DirectionFrom(origin);
        double length = Math.Sqrt((double)direction.X * direction.X + (double)direction.Y * direction.Y);
        return (direction.X / length, direction.Y / length);
    }

    static void ReleaseIncinerateLocked(Player player, double now, LyciaChannel? lycia)
    {
        if (ActiveAimedPulseChannel(player) is not { Incinerate: { } cast } channel || cast.Pulses == 0) return;
        int stage = cast.Stages;
        cast.Stages = 0;
        PresentIncinerateStages(player, channel.Skill, 0);
        if (cast.Action != player.ActionCount || cast.Interruption != player.ActionInterruptionGeneration
            || PlayerActionBlocked(player, now, now)) return;
        if (cast.Epoch != player.ProjectileEpoch) return;
        if (IncinerateReleaseProfile(SkillsFor(player).EffectId(cast.Source.Effect), cast.Source.Stats)
            is not { } release) return;

        var origin = player.Walk.Position(now);
        var direction = NormalizedIncinerateDirection(channel, origin);
        ushort sequence = player.ChannelSkillSequence;
        double pact = lycia?.Generation == channel.Generation ? lycia.Pact.DamageMore : 1;
        _ = SendIncinerateWave(player, channel.Skill, cast, stage, origin, direction, sequence, now, pact, release);
    }

    static async Task SendIncinerateWave(Player player, ushort skill, IncinerateChannel cast, int stage,
        (int X, int Y) origin, (double X, double Y) direction, ushort sequence, double now, double pact,
        (double HitMore, IncinerateWave Wave, double LengthScale) release)
    {
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && player.ProjectileEpoch == cast.Epoch;
        try
        {
            await AreaDelay(player, .001);
            if (!Current()) return;
            var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skill);
            if (gem.Name is null || gem.Effect != cast.Source.Effect
                || GemSkillInstanceDisabled(player, gem.Effect, skill) is not null
                || !SameTriggerSource(cast.Source, SupportedSkill(player, skill))) return;
            int length = IncinerateLength(player, cast.Source, stage, release.LengthScale);

            await AreaSkillHitForUse(null, player, skill, gem, origin, origin, immediate: true, sequence: sequence,
                triggeredCurrent: Current, radiusOverride: length, nearbyOnly: true,
                hitAndAilmentMore: pact * IncinerateMore(cast.Source.Stats, stage, now - cast.Started), spellMore: release.HitMore,
                targetFilter: (id, at) => IncinerateContact(player, origin, direction, id, at, 90, length),
                incinerateWave: release.Wave,
                extraDamageIncreased: (long)stage * cast.Source.Stats.GetValueOrDefault(Stat.IncinerateDamagePlusPctPerStage));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    static void TickIncinerateTotem(Player player, TotemState.Totem totem, double range, double now, WorldRecordBuilder bytes)
    {
        if (TotemChannels.TryGetValue(totem, out var existing) && existing.PendingRelease) return;
        if (TotemCastSeconds(player, totem, now) is not double interval) return;
        var spell = SupportedSkill(player, totem.SkillId);
        var own = spell.Stats;
        var caster = TotemCasterStats(CharacterPlayerStats(player));
        var (maximum, initial) = IncinerateStages(own, caster);
        var origin = totem.At;
        int length = IncinerateLength(player, spell, maximum, caster: caster);
        var target = PickSpellTotemTarget(player, totem, Math.Min(range, length), now, preferSight: true);
        var wave = IncinerateReleaseProfile(SkillsFor(player).EffectId(spell.Effect), own);
        if (target.Monster is null || existing is { Active: true, IncinerateTarget: { } retained }
            && (retained.Dead || retained.Life == 0
                || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(retained.ObjectId), retained)))
        {
            if (existing is { Active: true })
            {
                bool started = existing.IncineratePulses > 0;
                int pulses = existing.Pulses;
                var releaseAim = existing.Aim;
                ushort releaseSequence = existing.Sequence;
                double releaseStartedAt = existing.StartedAt;
                StopTotemChannel(player, totem, bytes);
                if (!started) return;
                var earlySession = ProjectilesFor(player);
                ScheduleWave(earlySession, pulses, releaseAim, releaseSequence, releaseStartedAt,
                    Math.Max(earlySession.Runtime.Now, ProjectileRuntime.Time(now)), now);
            }
            return;
        }
        var aim = NonZeroTotemAim(origin, target.Pos);
        if (!AdvanceAimedTotemChannel(player, totem, bytes, now, interval, aim, out var channel)) return;
        channel.IncinerateTarget = target.Monster;
        int stage = Math.Min(maximum, initial + ++channel.IncineratePulses / 2);
        if (channel.Pulses != stage)
        {
            channel.Pulses = stage;
            channel.StageBuff = IncinerateStagesBuff;
            player.Area.Buffs.Set(totem.Id, new(IncinerateStagesBuff, totem.Id, 0x4000, Stacks: (ushort)stage, KeepInstance: true));
        }
        int reach = IncinerateLength(player, spell, stage, caster: caster);
        double halfAngle = IncinerateBaseHalfAngle
            * (1 + Math.Clamp(stage * own.GetValueOrDefault(Stat.ExpandingFireConeAnglePlusPctPerStage), 0, 300) / 100d);
        var direction = GroundSlamWave.Direction(origin, aim);
        double more = IncinerateMore(own, stage, now - channel.StartedAt);
        ushort sequence = channel.Sequence;
        var session = ProjectilesFor(player);
        var lifetime = CombatLifetime;
        long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
        session.ScheduleContact(due,
            () => ReferenceEquals(lifetime, CombatLifetime) && SpellTotemCurrent(player, totem),
            () => TotemNovaLocked(player, session, totem, origin, reach, sequence,
                damageMore: more, ailmentDamageMore: more,
                targetFilter: (id, at) => IncinerateContact(player, origin, direction, id, at, halfAngle, reach),
                extraDamageIncreased: (long)stage * own.GetValueOrDefault(Stat.IncinerateDamagePlusPctPerStage)));
        if (wave is not null && stage == maximum)
        {
            // Delay clearing the max-stage buff and ending the channel by 1 quantum so Area.Buffs.Publish()
            // publishes the final stage stack on the next frame before the release clears it.
            channel.PendingRelease = true;
            var releaseAim = channel.Aim;
            double releaseStartedAt = channel.StartedAt;
            session.ScheduleContact(due + 1,
                () => ReferenceEquals(lifetime, CombatLifetime) && SpellTotemCurrent(player, totem),
                () =>
                {
                    if (!channel.Active || !channel.PendingRelease || channel.Sequence != sequence) return;
                    channel.PendingRelease = false;
                    channel.Active = false;
                    session.World(totem.Id, InstanceProtocol.ChannelFinished(totem.Id, sequence),
                        "Incinerate totem channel finished");
                    player.Area.Buffs.Clear(totem.Id, IncinerateStagesBuff, totem.Id);
                    ScheduleWave(session, stage, releaseAim, sequence, releaseStartedAt,
                        session.Runtime.Now, session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                });
        }

        void ScheduleWave(ProjectileSession activeSession, int pulses, (int X, int Y) releaseAim, ushort releaseSequence,
            double releaseStartedAt, long baseDue, double atTime)
        {
            if (wave is not { } release || !SpellTotemCurrent(player, totem)) return;
            int waveLength = IncinerateLength(player, spell, pulses, release.LengthScale, caster);
            var facing = GroundSlamWave.Direction(origin, releaseAim);
            double waveMore = IncinerateMore(own, pulses, atTime - releaseStartedAt);
            var waveLifetime = CombatLifetime;
            var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
            bool Current() => ReferenceEquals(waveLifetime, CombatLifetime) && SpellTotemCurrent(player, totem);
            foreach (var enemy in player.Area.MonstersNear(origin, waveLength))
            {
                var at = enemy.Value.Walk.Position(atTime);
                if (!SpellTotemTargetable(player, enemy.Key, enemy.Value)
                    || !IncinerateContact(player, origin, facing, enemy.Key, at, 90, waveLength)) continue;
                long contactDue = baseDue + ProjectileRuntime.Time(Dist(origin, at) / release.Wave.Speed);
                activeSession.ScheduleContact(contactDue, Current, () =>
                {
                    if (player.Area.Monsters.GetValueOrDefault(enemy.Key) != enemy.Value) return;
                    TotemNovaLocked(player, activeSession, totem, origin, waveLength, releaseSequence, sharedCritical: critical,
                        damageMore: waveMore * release.HitMore, ailmentDamageMore: waveMore, incinerateWave: release.Wave,
                        selected: [enemy], targetFilter: (id, position) => IncinerateContact(player, origin, facing, id, position, 90, waveLength),
                        extraDamageIncreased: (long)pulses * own.GetValueOrDefault(Stat.IncinerateDamagePlusPctPerStage));
                });
            }
        }
    }
}
