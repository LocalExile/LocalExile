using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>The native LeapSlam action's landing geometry and animation phases.</summary>
public static class LeapSlam
{
    public const ushort Action = 0x9779;

    public readonly record struct Phases(string Animation, double Leave, double Land, double End);
    public sealed record Use((int X, int Y) From, (int X, int Y) Landing, double At, Phases Timing,
        int ActionToken, int InterruptionGeneration)
    {
        internal double NextLeapAt { get; init; }
    }

    // 0x1412fafd0: behaviour 2 has the shorter range; 0x1419fe630 rounds each scaled component.
    public static (int X, int Y) Target((int X, int Y) from, (int X, int Y) aim, int behaviour)
    {
        float dx = (float)aim.X - from.X, dy = (float)aim.Y - from.Y;
        float distance = Math.Max(0, MathF.Sqrt(dx * dx + dy * dy) - 1);
        float range = behaviour == 2 ? 30 : 60;
        if (distance <= range) return aim;
        float scale = range / distance;
        return (from.X + (int)MathF.Floor(dx * scale + .5f), from.Y + (int)MathF.Floor(dy * scale + .5f));
    }

    public static (int X, int Y) Landing(AreaLayout layout, IReadOnlySet<(int X, int Y)> barriers,
        (int X, int Y) from, (int X, int Y) aim, int behaviour) =>
        Landing(layout, barriers, barriers, from, aim, behaviour);

    public static (int X, int Y) Landing(AreaLayout layout, IReadOnlySet<(int X, int Y)> walkBarriers,
        IReadOnlySet<(int X, int Y)> sightBarriers, (int X, int Y) from, (int X, int Y) aim, int behaviour,
        int actorRadius = LivingCollision.PlayerSize)
    {
        var target = Target(from, aim, behaviour);
        foreach (var cell in ClientPathfinder.Line(target, from))
        {
            if (cell.X < 0 || cell.Y < 0 || cell.X >= layout.GridW || cell.Y >= layout.GridH
                || !layout.WalkableFor(cell.X, cell.Y, actorRadius)
                || walkBarriers.Contains(cell) || sightBarriers.Contains(cell)) continue;
            if (layout.Sight is { } sight)
            {
                if (ClientPathfinder.LineBelow(from, cell, sight, actorRadius + 1)) continue;
            }
            else if (ClientPathfinder.Line(from, cell).Any(c => !layout.WalkableFor(c.X, c.Y, actorRadius)))
            {
                continue;
            }
            if (sightBarriers.Count > 0 && ClientPathfinder.Line(from, cell).Any(sightBarriers.Contains)) continue;
            return cell;
        }
        return from;
    }

    // 0x141944380 seeks to leave_ground minus 0.01 animation seconds, before playback-rate scaling.
    public static Phases Timing(string animation, int lengthMs, int leaveMs, int hitMs, double seconds, bool skipStartup)
    {
        if (lengthMs <= 0 || leaveMs < 0 || hitMs < leaveMs || hitMs > lengthMs)
            throw new ArgumentOutOfRangeException(nameof(hitMs), "Leap animation events must be ordered within the clip.");
        double seek = skipStartup ? Math.Max(0, leaveMs - 10) : 0;
        return new(animation, (leaveMs - seek) / lengthMs * seconds,
            (hitMs - seek) / lengthMs * seconds, (lengthMs - seek) / lengthMs * seconds);
    }
}

public static partial class Game
{
    public static bool IsLeapSlam(Player player, int effect) => SkillsFor(player).ActionHash(effect) == LeapSlam.Action;

    sealed class LeapSlamRecovery
    {
        public double LandAt, NextLeapAt, EndSeconds, LastRejectResyncAt;
        public ushort LastRejectSeq;
        public bool HasRejectSeq, OwnsNextAttackAt;
    }

    static readonly Store<Player, LeapSlamRecovery> LeapRecoveries = new();

    static void ClearLeapRecovery(Player player, double? resetNextAttackAt = null)
    {
        if (!LeapRecoveries.TryGetValue(player, out var recovery)) return;
        if (resetNextAttackAt is double now && recovery.OwnsNextAttackAt && recovery.LandAt > now
            && player.NextAttackAt == recovery.LandAt)
            player.NextAttackAt = now;
        LeapRecoveries.Remove(player);
    }

    static async Task ReconcileRejectedPredictiveLeap(Player player, int effect, ushort sequence,
        AttackUseStart before)
    {
        bool Fresh() => !player.Connection.LockstepClient && PlayerStateAllowsAction(player)
            && Volatile.Read(ref player.ActionCount) == before.Action && player.ProjectileActive(before.Epoch)
            && player.ActionInterruptionGeneration == before.Interruption && player.Walk.TeleportCount == before.Teleports
            && !player.Walk.ChargesThrough && player.ChannelMovement.Skill == 0
            && (!player.Walk.Slides || player.Walk.SettledSince(before.At));
        if (!Fresh() || !PredictsMovementAction(player, SkillsFor(player).EffectId(effect), sequence)) return;
        double now = ProjectileWorldTime(player);
        var state = LeapRecoveries.GetValue(player, static _ => new());
        lock (state)
        {
            if (state.HasRejectSeq && state.LastRejectSeq == sequence && now - state.LastRejectResyncAt < 0.15)
                return;
            state.HasRejectSeq = true;
            state.LastRejectSeq = sequence;
            state.LastRejectResyncAt = now;
        }
        try
        {
            await Private(player, () => SendWorldRecords(player, player.Id, () =>
            {
                using var gate = ProjectileMutation(player, phase: "send");
                if (!Fresh()) return null;
                // The correction clears the client's walk. Stop the same order here and tell observers
                // only about the stop, since they never started the refused leap.
                double worldAt = ProjectileWorldTime(player);
                double at = Math.Max(before.At, worldAt);
                var here = player.Walk.Position(at);
                var stop = InstanceProtocol.Teleport(player.Id, here.X, here.Y, worldZ: InstanceProtocol.FollowTerrainZ);
                if (!player.Walk.SettledSince(worldAt))
                {
                    player.Walk.Place(here.X, here.Y, at);
                    SendPredictiveMovementToPeers(player, stop, Fresh);
                }
                return [InstanceProtocol.ActionEnded(player.Id), stop];
            }, "0x01ac/0x01b7 rejected predictive Leap Slam", still: Fresh));
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
    }

    // Predictive attack packets may arrive up to a quarter-swing early. That allowance applies to recovery
    // between swings, but cannot move a different attack ahead of the previous leap's hit_ground.
    static bool AttackReadyAt(Player player, double at, double deadline, double seconds) =>
        at >= deadline || AttackTiming.Ready(at, deadline, seconds)
            && (player.Connection.LockstepClient || !LeapRecoveries.TryGetValue(player, out var recovery) || at >= recovery.LandAt);

    static double LockstepLeapRepeatAt(Player player, int? effect, double frameStart) =>
        effect is int row && LeapRecoveries.TryGetValue(player, out var recovery) && recovery.NextLeapAt > frameStart
            && IsLeapSlam(player, row) && !IsTotemSkill(player, player.LockstepSkill.Skill) ? recovery.NextLeapAt : 0;

    public static LeapSlam.Phases LeapSlamTiming(Player player, ushort skillId, int effect, double seconds, bool delayed = false)
    {
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject;
        var weapon = AnimationWeaponProfileFor(player);
        var leave = Animations.SkillAnimationEventBounds(ao, weapon, "leapslam", "leave_ground");
        var hit = Animations.SkillAnimationEventBounds(ao, weapon, "leapslam", "hit_ground");
        if (leave is null || hit is null || leave.Value.Name != hit.Value.Name)
            throw new InvalidOperationException($"LeapSlam animation events are missing for {ao}.");
        // Character.ot enables animation skipping; instant_movement_skill_delay from another use turns it off
        // (MovementSkillDelay.cs).
        return LeapSlam.Timing(leave.Value.Name, leave.Value.LengthMs, leave.Value.EarliestMs,
            hit.Value.EarliestMs, seconds, skipStartup: SkillsFor(player).BehaviourVariation(effect) != 2 && !delayed);
    }

    public static LeapSlam.Use? PlanLeapSlam(Player player, ushort skillId, int effect, (int X, int Y) aim, double at,
        ushort sequence = 0)
    {
        double seconds = SupportedAttackSeconds(player, skillId, sequence);
        bool lockstep = player.Connection.LockstepClient;
        double previous = LeapRecoveries.TryGetValue(player, out var recovery) ? recovery.NextLeapAt : 0;
        double cadence = !lockstep && recovery is { EndSeconds: > 0 } ? recovery.EndSeconds : seconds;
        // The first Predictive use can skip startup. Its repeat window follows the shortened clip,
        // while hit_ground still gates moves and other attacks.
        if (!AttackTiming.Ready(at, previous, cadence)) return null;
        double planAt = lockstep && player.Connection.LockstepFrame is { } frame ? frame.Start : at;
        if (lockstep) StepWalkers(player, planAt);
        var from = player.Walk.Position(planAt);
        // Reject landing on any walk barrier and reject leaping through any sight barrier (closed doors, walls).
        var landing = LeapSlam.Landing(player.Layout, player.Barrier, player.SightBarrier, from, aim, SkillsFor(player).BehaviourVariation(effect));
        int nextToken = player.ActionCount + 1;
        LeapSlam.Phases timing;
        try
        {
            timing = LeapSlamTiming(player, skillId, effect, seconds,
                MovementSkillDelayed(player, at, sequence, nextToken));
        }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine($"[gateway] Leap Slam unavailable: {ex.Message}");
            return null;
        }
        double baseStart = Math.Max(previous, MeleeRepeatAttackDeadline(player, at));
        double nextAt = AttackTiming.After(LockstepScheduledAt(player, at), baseStart, lockstep ? seconds : timing.End);
        return new(from, landing, planAt, timing, nextToken, player.ActionInterruptionGeneration)
        {
            NextLeapAt = nextAt
        };
    }

    public static void CommitLeapSlam(Player player, LeapSlam.Use use)
    {
        // The generic reservation covers a full swing. Only a Predictive repeat uses the shortened clip end.
        if (!LeapRecoveries.TryGetValue(player, out var recovery))
            recovery = LeapRecoveries.GetValue(player, static _ => new());
        recovery.NextLeapAt = player.Connection.LockstepClient ? Math.Max(player.NextAttackAt, use.NextLeapAt) : use.NextLeapAt;
        recovery.EndSeconds = use.Timing.End;
        recovery.LandAt = use.At + use.Timing.Land;
        player.NextAttackAt = Math.Min(player.NextAttackAt, recovery.LandAt);
        recovery.OwnsNextAttackAt = player.NextAttackAt == recovery.LandAt;
        player.Walk.TeleportForSkill(use.Landing.X, use.Landing.Y, use.At);
        player.LandingUntil = Math.Max(player.LandingUntil, use.At + use.Timing.End);
    }

    public static Task ScheduleLeapSlam(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        LeapSlam.Use use, SkillCriticalRoll criticalRoll, ushort sequence, double damageMore, double radiusMore,
        bool cryExerted = false, bool seismicExerted = false, int? rallyingDamage = null) =>
        ScheduleLeapSlam(player, skillId, gem, use, criticalRoll, sequence, damageMore, radiusMore,
            cryExerted, seismicExerted, rallyingDamage, 0);

    static Task ScheduleLeapSlam(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        LeapSlam.Use use, SkillCriticalRoll criticalRoll, ushort sequence, double damageMore, double radiusMore,
        bool cryExerted, bool seismicExerted, int? rallyingDamage, int fistArea)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        int epoch = player.ProjectileEpoch;
        bool Valid() => session.Active && player.ProjectileActive(epoch) && PlayerStateAllowsAction(player)
            && player.ActionInterruptionGeneration == use.InterruptionGeneration
            && GemSkillInstanceDisabled(player, gem.Effect, skillId) is null;
        session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(use.At + use.Timing.Land)), () =>
        {
            if (!Valid()) return;
            var own = SupportedSkill(player, skillId).Stats;
            LeapSlamDisplaceOccupants(player, use.Landing,
                SkillRadius(player, WithIncreasedSkillArea(own, fistArea), spell: false, effect: gem.Effect) * radiusMore,
                ProjectileWorldTime(player), own, use.From);
            int count = 0;
            var hit = AreaSkillHitForUse(null, player, skillId, gem, use.Landing, use.Landing,
                immediate: true, sequence: sequence, criticalRoll: criticalRoll,
                damageMore: 1, radiusMore: radiusMore, triggeredCurrent: Valid,
                onHit: _ => count++, scheduledSession: session, cryExerted: cryExerted, seismicExerted: seismicExerted,
                rallyingDamage: rallyingDamage, fistArea: fistArea, hitAndAilmentMore: damageMore);
            if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Leap Slam landing must not yield.");
            hit.GetAwaiter().GetResult();
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: landed sequence=0x{sequence:x4} "
                + $"from=({use.From.X}, {use.From.Y}) at=({use.Landing.X}, {use.Landing.Y}), hit={count}, "
                + $"animation={use.Timing.Animation}, land={use.Timing.Land:0.000000}s (t={ProjectileWorldTime(player):0.000000})");
        });
        return Task.CompletedTask;
    }
}
