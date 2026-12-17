using GameServer.Core.Protocol.Instance;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    public const int DivineIreMaxStages = 10;
    public const int DivineIreBaseRadius = 38;
    const int DivineIreBeamLength = 110;
    const double DivineIreBaseBeamWidth = 10;

    sealed class DivineIreChannel(ushort skill, ushort sequence, SupportedGem gem, GemSourceLifetimes.SourceLifetime source,
        int generation, int action, int interruption, int epoch, double start, (int X, int Y) aim, bool beamOnly)
    {
        public readonly ushort Skill = skill, Sequence = sequence;
        public readonly SupportedGem Gem = gem;
        public readonly GemSourceLifetimes.SourceLifetime Source = source;
        public readonly int Generation = generation, Action = action, Interruption = interruption, Epoch = epoch;
        public readonly double StartedAt = start;
        public readonly bool BeamOnly = beamOnly;
        public (int X, int Y) Aim = aim;
        public ProjectileVector Direction = new(1, 0);
        public int Stages;
    }

    static readonly RuleTable<Player, DivineIreChannel> DivineIreChannels = new();

    public static bool IsDivineIre(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) is "DivineIre" or "DivineIreAltX" or "DivineIreAltY" or "DivineIreRoyale";

    static void BeginDivineIre(Player player, ushort skill, ushort sequence, SupportedGem gem,
        int generation, int action, (int X, int Y) aim)
    {
        if (CaptureGemSourceLifetimeLocked(player, skill, gem.Effect) is not { } source) return;
        var channel = new DivineIreChannel(skill, sequence, gem, source, generation, action,
            player.ActionInterruptionGeneration, player.ProjectileEpoch, AreaTime(player), aim,
            SkillsFor(player).EffectId(gem.Effect) == "DivineIreAltY");
        DivineIreAimDirection(channel, player.Walk.Position(channel.StartedAt));
        DivineIreChannels.AddOrUpdate(player, channel);
    }

    static DivineIreChannel? CurrentDivineIre(Player player) =>
        DivineIreChannels.TryGetValue(player, out var channel) && channel.Generation == player.ChannelGeneration
            && channel.Skill == player.ChannelSkill && channel.Action == player.ActionCount ? channel : null;

    static bool AimDivineIre(Player player, (int X, int Y) aim)
    {
        if (CurrentDivineIre(player) is not { } channel || aim == channel.Aim) return false;
        channel.Aim = aim;
        DivineIreAimDirection(channel, player.Walk.Position(AreaTime(player)));
        return true;
    }

    static ProjectileVector DivineIreAimDirection(DivineIreChannel channel, (int X, int Y) origin)
    {
        var toward = ProjectileSession.Vector(channel.Aim) - ProjectileSession.Vector(origin);
        if (toward.Length > 0) channel.Direction = toward.Unit;
        return channel.Direction;
    }

    static bool DivineIreLive(Player player, DivineIreChannel channel) => CurrentGameWork
        && player.ProjectileActive(channel.Epoch) && player.PlayerLife > 0 && !player.RageRetired
        && channel.Interruption == player.ActionInterruptionGeneration;

    static bool DivineIreSourceCurrent(Player player, DivineIreChannel channel) => DivineIreLive(player, channel)
        && GemSourceLifetimeCurrentLocked(player, channel.Skill, channel.Gem.Effect, channel.Source)
        && SameTriggerSource(channel.Gem, SupportedSkill(player, channel.Skill))
        && GemSkillInstanceDisabled(player, channel.Gem.Effect, channel.Skill) is null;

    public static bool DivineIreVisible(Player player, (int X, int Y) origin, (int X, int Y) at) =>
        player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(origin, at, sight, 1);

    static bool DivineIreStageOnHit(Player player, SpawnedMonster monster, IReadOnlyDictionary<uint, int> stats) =>
        monster.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            ? stats.GetValueOrDefault(Stat.DivineTempestStageOnHittingRareUnique) != 0
            : RandomRolls.Chance(stats.GetValueOrDefault(Stat.DivineTempestStageOnHittingNormalMagicPctChance), 100, AreaRng(player));

    static void SendDivineIreStages(ProjectileSession session, Player player, int stages)
    {
        var content = InstanceEntities.StatsUpdate(player.Id, [(Stat.DivineTempestCurrentNumberOfStages, stages)]);
        session.Enqueue(() => SendWorldRecord(player, player.Id, content, $"0x01b3 Divine Ire stage {stages}"));
    }

    static void RetireDivineIre(Player player, int generation)
    {
        if (!DivineIreChannels.TryGetValue(player, out var channel) || channel.Generation != generation) return;
        DivineIreChannels.Remove(player);
        if (channel.Stages > 0 && player.ProjectileRuntime is ProjectileSession { Active: true } session)
            SendDivineIreStages(session, player, 0);
    }

    static void PulseDivineIre(Player player, DivineIreChannel channel,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, double pact)
    {
        using var mutation = ProjectileMutation(player);
        double now = AreaTime(player);
        if (!ChannelCurrent(player, channel.Skill, channel.Action, channel.Generation)) return;
        if (PlayerActionBlocked(player, now, now) || !DivineIreSourceCurrent(player, channel))
        {
            AbortStartedChannel(player, channel.Generation);
            return;
        }
        var session = ProjectilesFor(player);
        int next = channel.Stages + 1;
        var stats = channel.Gem.Stats;
        if (!channel.BeamOnly)
        {
            int count = Math.Clamp(stats.GetValueOrDefault(Stat.DivineTempestBaseNumberOfNearbyEnemiesToZap)
                + stats.GetValueOrDefault(Stat.DivineTempestNumberOfAdditionalNearbyEnemiesToZap), 0, 64);
            var origin = player.Walk.Position(now);
            int radius = SkillRadius(player, DivineIreBaseRadius, stats, spell: true, gem.Effect);
            var targets = player.Area.MonstersNear(origin, radius)
                .Where(entry => entry.Value is { Hostile: true, OwnerId: null, Dead: false, Life: > 0, WorldHidden: false })
                .Select(entry => (Id: entry.Key, At: entry.Value.Walk.Position(now)))
                .Where(entry => Dist(origin, entry.At) <= radius && DivineIreVisible(player, origin, entry.At))
                .OrderBy(entry => Dist(origin, entry.At)).ThenBy(entry => entry.Id)
                .Take(count).Select(entry => entry.Id).ToArray();
            if (targets.Length != 0)
            {
                double more = DivineIreFocusedMore(channel, now, pact)
                    * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.DivineTempestDamagePlusPctFinalWhileChannelling) / 100d);
                var hit = AreaSkillHitForUse(null, player, channel.Skill, gem, origin, origin, immediate: true,
                    sequence: channel.Sequence, channelGeneration: channel.Generation, actionToken: channel.Action,
                    scheduledSession: session, radiusOverride: radius, contactTargets: targets, hitAndAilmentMore: more,
                    onDirectHit: GainStageOnContact);
                if (!hit.IsCompleted) throw new InvalidOperationException("Divine Ire zap contact must not yield.");
                hit.GetAwaiter().GetResult();
            }
        }

        if (!ReferenceEquals(channel, CurrentDivineIre(player)) || player.PlayerLife == 0) return;
        int stages = Math.Min(DivineIreMaxStages, next);
        if (stages == channel.Stages) return;
        channel.Stages = stages;
        SendDivineIreStages(session, player, stages);

        void GainStageOnContact(uint id)
        {
            if (next >= DivineIreMaxStages || !player.Area.Monsters.TryGetValue(id, out var monster)) return;
            if (DivineIreStageOnHit(player, monster, stats)) next++;
        }
    }

    static double DivineIreFocusedMore(DivineIreChannel channel, double now, double pact) =>
        pact * FocusedChannelMore(now - channel.StartedAt,
            channel.Gem.Stats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));

    static void ReleaseDivineIreLocked(Player player, double now, LyciaChannel? lycia)
    {
        if (CurrentDivineIre(player) is not { } channel) return;
        RetireDivineIre(player, channel.Generation);
        if (channel.Stages == 0 || PlayerActionBlocked(player, now, now) || !DivineIreSourceCurrent(player, channel)
            || player.ProjectileRuntime is not ProjectileSession { Active: true } session) return;

        var origin = player.Walk.Position(now);
        var direction = DivineIreAimDirection(channel, origin);
        double pact = lycia?.Generation == channel.Generation ? lycia.Pact.DamageMore : 1;
        session.ScheduleContact(ProjectileRuntime.Time(now), () => DivineIreSourceCurrent(player, channel),
            () => DivineIreReleaseContacts(session, player, channel, origin, direction, now, pact));
    }

    static void DivineIreReleaseContacts(ProjectileSession session, Player player, DivineIreChannel channel,
        (int X, int Y) origin, ProjectileVector direction, double now, double pact)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(entry => entry.Id == channel.Skill && entry.Effect == channel.Gem.Effect);
        if (gem.Name is null) return;
        var stats = channel.Gem.Stats;
        var caster = CharacterPlayerStats(player);
        double more = DivineIreFocusedMore(channel, now, pact);
        var critical = CaptureSkillCriticalRoll(player, channel.Skill);
        DivineIreReleaseShape(player, gem.Effect, stats, caster, origin, direction, channel.Stages, channel.BeamOnly,
            (radius, hits, ailments, shape) =>
            {
                var contact = AreaSkillHitForUse(null, player, channel.Skill, gem, origin, origin, immediate: true,
                    sequence: channel.Sequence, criticalRoll: critical, radiusOverride: radius, nearbyOnly: true,
                    scheduledSession: session, triggeredCurrent: () => DivineIreLive(player, channel),
                    hitAndAilmentMore: more, hitMore: hits, ailmentMore: ailments,
                    targetFilter: (id, at) => shape(at) && DivineIreVisible(player, origin, at)
                        && player.Area.Monsters.TryGetValue(id, out var monster) && !monster.WorldHidden);
                if (!contact.IsCompleted) throw new InvalidOperationException("Divine Ire release contact must not yield.");
                contact.GetAwaiter().GetResult();
            });
    }

    public static void DivineIreReleaseShape(Player player, int effect, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int> caster, (int X, int Y) origin, ProjectileVector direction, int stages, bool beamOnly,
        Action<int, double, double, Func<(int X, int Y), bool>> contact, bool playerCaster = true)
    {
        int Get(uint key) => stats.GetValueOrDefault(key) + caster.GetValueOrDefault(key);
        double halfWidth = Math.Max(0, (DivineIreBaseBeamWidth + Get(Stat.DivineTempestBeamWidthPlus))
            * (1 + Get(Stat.DivineTempestBeamWidthPlusPct) / 100d) / 2);
        bool beam = Get(Stat.DivineTempestNoBeam) == 0;
        int extra = stages - 1;
        double hit = Math.Max(0, 1 + extra * Get(Stat.DivineTempestHitDamagePlusPctFinalPerStage) / 100d);
        double ailment = Math.Max(0, 1 + extra * Get(Stat.DivineTempestAilmentDamagePlusPctFinalPerStage) / 100d);
        if (beam) contact(DivineIreBeamLength + (int)Math.Ceiling(halfWidth), hit, ailment, InBeam);
        if (!beamOnly)
        {
            int radius = playerCaster
                ? SkillRadius(player, DivineIreBaseRadius, stats, spell: true, effect, caster)
                : NonPlayerSkillRadius(player, DivineIreBaseRadius, stats, spell: true, effect, caster);
            contact(radius, beam ? 1 : hit, beam ? 1 : ailment, at => !beam || !InBeam(at));
        }

        bool InBeam((int X, int Y) at) => DivineIreBeamContains(origin, direction, halfWidth, at);
    }

    internal static bool DivineIreBeamContains((int X, int Y) origin, ProjectileVector direction, double halfWidth, (int X, int Y) at)
    {
        var offset = ProjectileSession.Vector(at) - ProjectileSession.Vector(origin);
        double along = offset.Dot(direction);
        return along >= 0 && along <= DivineIreBeamLength
            && Math.Abs(offset.X * direction.Y - offset.Y * direction.X) <= halfWidth;
    }

    static void TickDivineIreTotem(Player player, TotemState.Totem totem, double range, double now, WorldRecordBuilder bytes)
    {
        if (TotemCastSeconds(player, totem, now) is not double interval) return;
        var spell = SupportedSkill(player, totem.SkillId);
        var stats = spell.Stats;
        var caster = TotemCasterStats(CharacterPlayerStats(player));
        bool beamOnly = SkillsFor(player).EffectId(spell.Effect) == "DivineIreAltY";
        var origin = totem.At;
        int radius = SkillRadius(player, DivineIreBaseRadius, stats, spell: true, spell.Effect, caster);
        bool beam = stats.GetValueOrDefault(Stat.DivineTempestNoBeam) + caster.GetValueOrDefault(Stat.DivineTempestNoBeam) == 0;
        var target = PickSpellTotemTarget(player, totem, Math.Min(range, beam ? DivineIreBeamLength : radius), now, preferSight: true);
        if (target.Monster is null)
        {
            if (TotemChannels.TryGetValue(totem, out var active) && active.Active)
            {
                int pulses = active.Pulses;
                var releaseAim = active.Aim;
                ushort releaseSequence = active.Sequence;
                double releaseStartedAt = active.StartedAt;
                StopTotemChannel(player, totem, bytes);
                ScheduleRelease(pulses, releaseAim, releaseSequence, releaseStartedAt);
            }
            return;
        }

        var aim = NonZeroTotemAim(origin, target.Pos);
        if (!AdvanceAimedTotemChannel(player, totem, bytes, now, interval, aim, out var channel)) return;
        channel.StageStat = Stat.DivineTempestCurrentNumberOfStages;
        ushort sequence = channel.Sequence;
        var channelAim = channel.Aim;
        double startedAt = channel.StartedAt;
        var session = ProjectilesFor(player);
        var lifetime = CombatLifetime;
        long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
        session.ScheduleContact(due,
            () => ReferenceEquals(lifetime, CombatLifetime) && SpellTotemCurrent(player, totem),
            () =>
            {
                if (!channel.Active || channel.Sequence != sequence) return;
                double atNow = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                int stages = channel.Pulses + 1;
                if (!beamOnly)
                {
                    int count = Math.Clamp(stats.GetValueOrDefault(Stat.DivineTempestBaseNumberOfNearbyEnemiesToZap)
                        + stats.GetValueOrDefault(Stat.DivineTempestNumberOfAdditionalNearbyEnemiesToZap), 0, 64);
                    var targets = PickDivineIreZapTargets(player, origin, radius, count, atNow);
                    if (targets.Count > 0)
                    {
                        double more = Focused(startedAt, atNow)
                            * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.DivineTempestDamagePlusPctFinalWhileChannelling) / 100d);
                        TotemNovaLocked(player, session, totem, origin, radius, sequence,
                            damageMore: more, ailmentDamageMore: more, selected: targets, onHit: id =>
                            {
                                if (stages < DivineIreMaxStages && player.Area.Monsters.TryGetValue(id, out var monster)
                                    && DivineIreStageOnHit(player, monster, stats))
                                    stages++;
                            });
                    }
                }
                if (!SpellTotemCurrent(player, totem) || !channel.Active || channel.Sequence != sequence) return;
                channel.Pulses = Math.Min(DivineIreMaxStages, stages);
                session.World(totem.Id, InstanceEntities.StatsUpdate(totem.Id, [(channel.StageStat, channel.Pulses)]),
                    "Divine Ire totem stages");
                if (channel.Pulses == DivineIreMaxStages)
                {
                    channel.Active = false;
                    session.World(totem.Id, InstanceProtocol.ChannelFinished(totem.Id, sequence),
                        "Divine Ire totem channel finished");
                    session.World(totem.Id, InstanceEntities.StatsUpdate(totem.Id, [(channel.StageStat, 0)]),
                        "Divine Ire totem stages reset");
                    ReleaseNow(session, channel.Pulses, channelAim, sequence, startedAt, atNow);
                }
            });

        double Focused(double beganAt, double atTime) => FocusedChannelMore(atTime - beganAt,
            stats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));

        void ScheduleRelease(int pulses, (int X, int Y) releaseAim, ushort releaseSequence, double releaseStartedAt)
        {
            if (pulses == 0 || !SpellTotemCurrent(player, totem)) return;
            var releaseSession = ProjectilesFor(player);
            var releaseLifetime = CombatLifetime;
            long releaseDue = Math.Max(releaseSession.Runtime.Now, ProjectileRuntime.Time(now));
            releaseSession.ScheduleContact(releaseDue,
                () => ReferenceEquals(releaseLifetime, CombatLifetime) && SpellTotemCurrent(player, totem),
                () => ReleaseNow(releaseSession, pulses, releaseAim, releaseSequence, releaseStartedAt,
                    releaseSession.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond));
        }

        void ReleaseNow(ProjectileSession activeSession, int pulses, (int X, int Y) releaseAim, ushort releaseSequence,
            double releaseStartedAt, double atTime)
        {
            if (pulses == 0 || !SpellTotemCurrent(player, totem)) return;
            var direction = (ProjectileSession.Vector(releaseAim) - ProjectileSession.Vector(origin)).Unit;
            var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
            double focus = Focused(releaseStartedAt, atTime);
            DivineIreReleaseShape(player, spell.Effect, stats, caster, origin, direction, pulses, beamOnly,
                (reach, hits, ailments, covers) => TotemNovaLocked(player, activeSession, totem, origin, reach, releaseSequence,
                    damageMore: focus * hits, ailmentDamageMore: focus * ailments, sharedCritical: critical,
                    targetFilter: (id, at) => covers(at) && DivineIreVisible(player, origin, at)
                        && player.Area.Monsters.TryGetValue(id, out var monster) && SpellTotemTargetable(player, id, monster)));
        }
    }

    static List<KeyValuePair<uint, SpawnedMonster>> PickDivineIreZapTargets(
        Player player, (int X, int Y) origin, int radius, int count, double now)
    {
        if (count <= 0) return [];
        var picked = new List<(KeyValuePair<uint, SpawnedMonster> Pair, double DistSq)>(Math.Min(count, 8));
        double radiusSq = (double)radius * radius;
        foreach (var pair in player.Area.MonstersNear(origin, radius))
        {
            if (!SpellTotemTargetable(player, pair.Key, pair.Value)) continue;
            var at = pair.Value.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            double distSq = dx * dx + dy * dy;
            if (distSq > radiusSq || !DivineIreVisible(player, origin, at)) continue;
            int pos = picked.Count;
            if (pos == count)
            {
                var worst = picked[pos - 1];
                if (distSq > worst.DistSq || distSq == worst.DistSq && pair.Key >= worst.Pair.Key) continue;
                pos--;
            }
            else picked.Add(default);
            while (pos > 0)
            {
                var prev = picked[pos - 1];
                if (distSq > prev.DistSq || distSq == prev.DistSq && pair.Key >= prev.Pair.Key) break;
                picked[pos] = prev;
                pos--;
            }
            picked[pos] = (pair, distSq);
        }
        if (picked.Count == 0) return [];
        var result = new List<KeyValuePair<uint, SpawnedMonster>>(picked.Count);
        for (int i = 0; i < picked.Count; i++) result.Add(picked[i].Pair);
        return result;
    }
}
