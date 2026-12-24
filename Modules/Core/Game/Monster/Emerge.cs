using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // Monsters that rise from the ground (MonsterEmerge.cs); loaded with the first monster spawned.
    public static MonsterEmerge Emerges = null!;

    // Starts the connection's emerge watch for a monster just created waiting to rise (SpawnMonster), unless it already
    // runs.
    public static void WatchBuried(Player player)
    {
        bool start;
        start = MonsterEmerge.StartWatch(player);
        if (start) _ = RunEmergeWatch(player);
    }

    // Every 250 ms: the monsters waiting near the player, and lurking ones that were hit, rise (MonsterEmerge.RiseLocked).
    // For each, 0x2bc steps its Transitionable to the transitioned state (on_transition: EnableTargetable), S→C 0x1ab gives
    // it its Emerge basic action in place, and 0x1ac at once lets the action play: the .act's Emerge clip, from the paused
    // first frame. Meanwhile it is busy (RiseLocked: the clip's length), so the AI only chases and attacks after it.
    // Rising does not wait for the AI (/ai off still lets a /spawn_mob emerge monster rise next to the player); it waits
    // while the game is paused or the player is dead. The watch ends with the rules that started it: what still waits is
    // the instance's (Player.EmergeGround), and after a reload the new rules' SyncInstanceMonsters watches it.
    public static async Task RunEmergeWatch(Player player)
    {
        var rules = CombatLifetime;
        var area = player.Area;
        var frames = player.Frames;
        bool watching = true;
        try
        {
            await Watch(due: false);

            async Task Watch(bool due)
            {
                while (watching && !player.Closed && rules is not { IsActive: false } && ReferenceEquals(player.Area, area))
                {
                    if (!due)
                    {
                        double step = MonsterEmerge.HasScheduledEmerge(player) ? 0.15 : 0.25;
                        await (rules is null ? AreaDelay(player, step) : AreaDelay(player, step, rules.Stopping));
                    }
                    due = false;
                    if (player.Closed || rules is { IsActive: false } || !ReferenceEquals(player.Area, area)) return;
                    // Population can start this watch before the driver exists. Its first delay then
                    // resumes on the thread pool. Hand the pending tick and all later ticks to the frame.
                    if (area.Driven && !area.Owned)
                    {
                        await frames.Run(() => Watch(due: true));
                        return;
                    }
                    if (player.Paused) continue;
                    List<(uint Id, SpawnedMonster Monster, (int X, int Y) At, double Seconds)> risen = [];
                    using (ProjectileMutation(player))
                    {
                        double now = ProjectileWorldTime(player);
                        // Near any living player in the instance: whoever comes near wakes them (a dead host does not freeze party emerges).
                        if (player.PlayerLife > 0)
                            risen = Emerges.RiseLocked(player, player, player.Walk.Position(now), now, out watching);
                        foreach (var other in InGame.Keys)
                            if (!ReferenceEquals(other, player) && ReferenceEquals(other.Instance, player.Instance) && !other.Closed
                                && !other.LeavingArea && other.PlayerLife > 0 && watching)
                                risen.AddRange(Emerges.RiseLocked(player, other, other.Walk.Position(now), now, out watching));
                    }
                    foreach (var (id, m, at, seconds) in risen)
                        _ = Emerge(player, id, m, at, seconds);
                    // Emerging moves a living enemy between rosters without changing the remaining count.
                    if (risen.Count > 0) await SendRemainingMonsters(player);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection closed while sending.
        }
        catch (OperationCanceledException) when (rules is { IsActive: false })
        {
            // Its rules unloaded.
        }
        finally
        {
            // Whoever runs the instance next, or the next rules, watches the rest (SyncInstanceMonsters).
            if (watching)
            {
                if (area.Driven && !area.Owned) area.Defer(a => a.EmergeGround.Watching = false);
                else if (ReferenceEquals(player.Area, area)) MonsterEmerge.StopWatch(player);
                else area.EmergeGround.Watching = false;
            }
        }
    }

    // The Emerge action's 0x1ab is being written (its send gate, under conn.Monsters). A lockstep client's Actor counts
    // the action's time down by the frame's length in each tick from the order's own frame on and ends it in the tick
    // that uses it up; an order that comes in that frame waits for that tick, so its walk takes its first step time a
    // frame later than one started at the frame's start. The monster is therefore busy to the end of that frame, and its
    // first order goes out in the next one. Tick trace 2026-11-10: a 3.333 s Emerge ordered in frame n took a chase
    // sent in n + 101 only after its walker's tick, as did a 3.533 s one for n + 107, and one sent in n + 108 at once;
    // a Sand Spitter's 0.99 s attack ended in n + 30 (LockstepCountdownFrames less the order's own frame, each time).
    public static void EmergeStartsLocked(Player player, SpawnedMonster m, double seconds)
    {
        if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame && LockstepCountdownFrames((float)seconds) is { } frames)
            m.BusyUntil = Math.Max(m.BusyUntil, frame.Start + frames * (frame.End - frame.Start));
    }

    public static async Task Emerge(Player player, uint id,
        SpawnedMonster m, (int X, int Y) at, double seconds)
    {
        if (m.Variety is not { } v) return;
        try
        {
            if (m.Kit.FirstOrDefault(entry => DropBearAmbush.Handles(v, entry.Effect)) is { } fall)
            {
                await DropBearAmbush.Fall(player, id, m, fall.Attack, at, seconds);
                return;
            }
            if (Emerges.SkillId is not ushort skill) return;
            int index = v.ComponentsOrBase.ToList().IndexOf("Transitionable");
            byte state = MonsterEmerge.RisenState(v);
            var seq = m.NextSequence();
            byte[] transition = InstanceEntities.TransitionableUpdate(id, (byte)index, state);
            byte[]? blocking = v.PositionedBlocking && !m.NonBlocking
                ? InstanceProtocol.SetBlocking(id, blocking: true, flag2: false,
                    orderKey: InstanceProtocol.WorldOrderKey(id), checkpoint: 0x7000)
                : null;
            byte[] emergeStart = InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, skill, seq, 0x0800, id);
            byte[] emergeEnd = InstanceProtocol.ActionEnded(id);
            // Predictive mode waits for 0x1ac in the pending-action gate (0x141e9afc0); lockstep starts directly.
            // Both modes complete Emerge with its clip, without an additional recovery tail (0x141e99d50).
            bool Still() { return !player.Closed && !m.Dead && player.Area.Monsters.GetValueOrDefault(id) == m; }
            await SendWorldRecords(player, id, () =>
            {
                EmergeStartsLocked(player, m, seconds);
                return blocking is not null
                    ? [transition, blocking, emergeStart, emergeEnd]
                    : [transition, emergeStart, emergeEnd];
            }, $"0x01ab monster 0x{id:x} ({m.Label}) emerges at ({at.X}, {at.Y}): Transitionable → {state}, Emerge action 0x{skill:x4}, {seconds:0.00} s",
            still: Still);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection closed while sending.
        }
    }
}
