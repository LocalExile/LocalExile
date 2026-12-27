using System.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

// Where serving lockstep differs from GGG's server, each on purpose and each with its reason. Lockstep.cs holds what
// follows GGG; 07 §6 lists these.
public static partial class Game
{
    // The server frames themselves (their pacing on the clock, and 0x2b8), where they differ from GGG's, are the
    // framework's: Program.RunWorldFrames. What the rules do at each frame end is here.
    public static async Task LockstepFrameEnded(Player player, double nextFrameStart)
    {
        FinishTravelFlinches(player);
        SendLockstepDefaultAttack(player);
        await StartLockstepActions(player, nextFrameStart);
        await ProbeLockstepLatency(player);
    }

    // Differs from GGG: it keys a Move from its tick by the player (u16 0x9001, 3 286 of 3 492 Moves). Keys must reach the
    // client sorted or the rest of the frame waits for its end (0x14218aff0). The frame queue now enforces that order;
    // this producer retains key 0, applied before object ticks. Moving it into the player tick needs a separate
    // action-timing trace, since the server currently starts the walk at the frame start.
    static byte[] LockstepActionStart(Player player, (int X, int Y) from, (int X, int Y) target, ushort sequence) =>
        InstanceProtocol.ActionStarted(player.Id, from.X, from.Y, target.X, target.Y, player.LockstepHold.Skill, sequence, player.LockstepHold.Flags);

    // Differs from GGG: a monster out of its wake zone stands on its server as on the client, so nothing needs placing when
    // it comes back. Ours walks on out there, and a lockstep client skips 0x128 (case 0x50 of 0x142150ae0), so a returner
    // would stay on its old cell until its next action. 0x1b7 is not gated by the network mode.
    static byte[] LockstepPlace(List<(uint Id, int X, int Y)> back) =>
        [.. back.SelectMany(m => InstanceProtocol.Teleport(m.Id, m.X, m.Y, worldZ: InstanceProtocol.FollowTerrainZ))];

    // Differs from GGG: it reports the object's cell as the target. The client replaces the target with the object's own
    // position when it starts the action (0x14219aa10), and this path has no cell for every kind of object.
    static byte[] LockstepObjectStart(uint id, (int X, int Y) from, InstanceTransfer.UseSkillOnObject use, ushort sequence) =>
        InstanceProtocol.ActionStarted(id, from.X, from.Y, from.X, from.Y, use.SkillId, sequence, use.Flags, targetObjectId: use.TargetId);

    // Differs from GGG: it starts a held skill from the player's tick, keyed by the player (u16 0x5001). Ours goes through
    // the handlers a predictive client's request reaches, with the server's sequence in place of the client's, so their
    // echo starts the action, in key 0 as every other send here is. Those handlers hold the skills' rules; a second copy
    // for lockstep would drift from them. Beside the frames, which must not wait for a cast.
    static void StartLockstepSkill(Player player, ushort sequence, double at,
        int actionBefore = -1, double busyBefore = 0, double busySet = 0,
        double startedBefore = 0, double scheduledBefore = 0, double totemHoldBefore = 0)
    {
        void ReleaseIfRejected()
        {
            if (actionBefore >= 0 && player.ActionCount == actionBefore && player.LockstepBusyUntil == busySet)
            {
                player.LockstepBusyUntil = busyBefore;
                player.LockstepActionStartedAt = startedBefore;
                player.LockstepActionScheduledAt = scheduledBefore;
                player.LockstepTotemHoldUntil = totemHoldBefore;
                player.LockstepCastWindow = null;
            }
        }
        var request = player.LockstepSkill;
        var target = request.Target;
        var skill = request.Skill;
        var flags = request.Flags;
        var aim = request.Aim;
        if (target is { } objectTarget)
        {
            _ = AreaFrames.Start(async () =>
            {
                using var skillStats = new PlayerStatScope(player);
                try { await OnUseObject(player, new(objectTarget, skill, sequence, flags), at); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                finally { ReleaseIfRejected(); }
            });
            return;
        }
        if (LockstepGroundAttack(player, skill, flags))
        {
            _ = RunGroundAttack();
            return;
            async Task RunGroundAttack()
            {
                using var skillStats = new PlayerStatScope(player);
                try { await StartLockstepGroundAttack(player, aim, skill, sequence, flags); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                finally { ReleaseIfRejected(); }
            }
        }
        if (LockstepSpellWalksUp(player, skill, flags, aim, at) is { } up)
        {
            _ = RunGroundSpell();
            return;
            async Task RunGroundSpell()
            {
                using var skillStats = new PlayerStatScope(player);
                try { await StartGroundSpellWalkUp(player, aim, skill, sequence, flags, up); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                finally { ReleaseIfRejected(); }
            }
        }
        byte[] use = new LoginWriter().U16(InstanceProtocol.UseSkillAtLocationId).U32((uint)aim.X).U32((uint)aim.Y)
            .U16(skill).U16(sequence).U16(flags).ToArray();
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                await OnClientMessages([(InstanceProtocol.UseSkillAtLocationId, use)], [], player);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            finally { ReleaseIfRejected(); }
        });
    }

    static void RecordLockstepTrail(Player player, double frameStart)
    {
        if (player.Connection.LockstepTrailTeleportCount != player.Walk.TeleportCount)
        {
            player.Connection.LockstepTrail.Clear();
            player.Connection.LockstepTrailTeleportCount = player.Walk.TeleportCount;
        }
        player.Connection.LockstepTrail.Enqueue((frameStart, player.Walk.Position(frameStart)));
        if (player.Connection.LockstepTrail.Count > 150) player.Connection.LockstepTrail.Dequeue();
    }

    // Differs from GGG: its server steps by frames and so can know the frame the client was on; a lockstep request carries
    // no frame here, so this estimates it. The client runs a round trip and about two frames behind the server (160 to
    // 220 ms at 100 ms, 66 to 100 ms on loopback), and its offsets are from the cell it had then. Called under conn.Monsters.
    public static (int X, int Y) LockstepClientCell(Player player, double now)
    {
        if (player.Connection.LockstepTrailTeleportCount != player.Walk.TeleportCount)
        {
            player.Connection.LockstepTrail.Clear();
            player.Connection.LockstepTrailTeleportCount = player.Walk.TeleportCount;
            return player.Walk.Position(now);
        }
        double lowest = player.Connection.LockstepLatency.Lowest;
        double when = now - ((double.IsNaN(lowest) ? 0 : lowest / 1000) + 2d * FrameMs / 1000);
        (int X, int Y)? cell = null;
        double best = double.PositiveInfinity;
        foreach (var (at, past) in player.Connection.LockstepTrail)
        {
            double diff = Math.Abs(at - when);
            if (diff <= best) (best, cell) = (diff, past);
            else if (at > when) break;
        }
        return cell ?? player.Walk.Position(now);
    }

    // Differs from GGG: 0x194 was in none of its sessions here, and the handler reads as an idle timeout (the client runs
    // /afk with its default text); here it times the client. 0x194 is the one message found that the client answers by
    // itself, so here it measures the real round trip (LockstepLatency) for LockstepClientCell, only to a client that has
    // shown it is in lockstep. The probe rides the next frame's WritePackets in frame order (it does not take the wire
    // alone, unlike 0x1c), so a send gate held by game state cannot hold the probe ahead of later frames. The steps are
    // random so that a probe does not keep landing at the same point of a slow client's update.
    static async Task ProbeLockstepLatency(Player player)
    {
        double now = AreaTime(player);
        if (!player.Connection.LockstepConfirmed || now < player.Connection.LockstepNextProbeAt) return;
        player.Connection.LockstepNextProbeAt = now + (player.Connection.LockstepLatency.Settled ? 2 : .07)
            + AreaRng(player).NextDouble() * .05;
        long state = Volatile.Read(ref player.Connection.LockstepProbeSentAt);
        long stamp = Stopwatch.GetTimestamp();
        if (state != 0)
        {
            long pending = state > 0 ? state : -state;
            if (Stopwatch.GetElapsedTime(pending, stamp).TotalMilliseconds < LockstepLatency.Lost) return;
            if (Interlocked.CompareExchange(ref player.Connection.LockstepProbeSentAt, -stamp, state) != state) return;
            // Only a probe that reached a frame write is a lost round trip; a probe replaced while still queued never
            // went out, so it is not counted as Lost.
            if (state > 0)
            {
                player.Connection.LockstepLatency.Add(LockstepLatency.Lost);
                player.Connection.Performance.LockstepProbe(null);
            }
        }
        else if (Interlocked.CompareExchange(ref player.Connection.LockstepProbeSentAt, -stamp, 0) != 0) return;
        await SendPong(player, InstanceProtocol.AfkRequest());
    }

    // The client's answer to 0x194: readAt is when its bytes reached the socket, so handlers running late do not count.
    // LockstepProbeSentAt is positive once a frame has taken the probe into its WritePackets call (negative while a probe
    // is claimed/queued; the stamp is written before awaiting socket-write completion), so a late answer to an older
    // timed-out probe cannot match a new probe before it goes out.
    public static void AnswerLockstepProbe(Player player, long readAt)
    {
        long sent = Volatile.Read(ref player.Connection.LockstepProbeSentAt);
        if (sent <= 0 || readAt < sent || Interlocked.CompareExchange(ref player.Connection.LockstepProbeSentAt, 0, sent) != sent) return;
        double ms = Stopwatch.GetElapsedTime(sent, readAt).TotalMilliseconds;
        player.Connection.LockstepLatency.Add(ms);
        player.Connection.Performance.LockstepProbe(ms);
    }

    // Differs from GGG: a monster that gives up its pursuit (PlanMonsterAi, "gives up") gets no order and goes on with its
    // last one as the client's monster does, a chase's walk-up after the player (NextPlannedAction): the Gateway has no
    // idle AI. GGG sends nothing at that moment either, but idle orders follow: of 131 pursuits it ended with the player
    // 60+ cells off, 65 got a Move of 3+ cells, 30 a self-aimed Wait (the variety's granted Wait skill, flags 0x80), 9 a
    // flight and 15 an aimed order again after 3 s or more.

    // Not traced: a frozen monster (PlanMonsterAi, MonsterActionFactor 0) gets no stop on a lockstep client and walks on,
    // its estimate too, a chase's walk-up with its goal test (NextPlannedAction). The client takes no Move onto the
    // walker's own cell and does not stop the player for is_frozen (07 §5); what GGG sends to stop a frozen monster, if
    // anything, is not known.

    // Differs from GGG: a monster whose chase walk-up starts its swing (StepWalkUp, TakeLockstepChase) gets no 0x1ac
    // (MonsterSwing's begunAt path). GGG sends one when its own copy starts the swing; a lockstep client does nothing with
    // a 0x1ac (0x1416502e0), and its swing starts by its own goal test either way.
}
