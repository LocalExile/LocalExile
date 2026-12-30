using GameServer.Core.World;
using GameServer.Modding;
using static Game;

/// <summary>The Eater's Drowning orbs and the map ambush share their appearance and movement cadence.
/// Only the boss encounter uses facing and a lethal exposure timer.</summary>
internal static class DrownOrbs
{
    public const double ChaseStep = 4.5, ChaseInterval = 0.6, TouchRadius = 7;
    public const float Scale = 1.1f;

    // BuffTemplates TangleDrowning (458): radius 8, generic aura 17 with action_speed_-% 75.
    const int Radius = 8, Slow = 75;
    const double RetreatDistance = 2 * Radius, DrownAfter = 3;

    public static bool CanTarget(Player peer) => !peer.Closed && !peer.LeavingArea && !peer.Paused
        && peer.PlayerLife > 0 && !InGracePeriod(peer);

    public static bool InReach((int X, int Y) player, (int X, int Y) orb) =>
        ArenaHazards.Distance(player, orb) <= Radius;

    /// <summary>An orb behind the player closes in. Looking at it pushes it back to a fixed separation.</summary>
    public static (int X, int Y) Stalk(Player target, (int X, int Y) at, double now)
    {
        var here = target.Walk.Position(now);
        var offset = (X: at.X - here.X, Y: at.Y - here.Y);
        var destination = here;
        if (target.Walk.KnownFacing(now) is { } facing && facing.X * offset.X + facing.Y * offset.Y > 0)
        {
            if (ArenaHazards.Distance(here, at) >= RetreatDistance) return at;
            destination = ArenaHazards.DodgeCell(here, offset, 2, RetreatDistance);
        }
        var to = ArenaHazards.Toward(at, destination, ChaseStep);
        // Keep a direction even after closing in, so the player can still turn to repel this orb.
        if (to == here) to = ArenaHazards.DodgeCell(here, offset, 2, 1);
        return ClipPath(target, at, to);
    }

    public static (int X, int Y) ClipPath(Player target, (int X, int Y) at, (int X, int Y) to)
    {
        var end = at;
        foreach (var cell in ClientPathfinder.Line(at, to).Skip(1))
        {
            if (!target.Layout.WalkableFor(cell.X, cell.Y, 0) || target.Barrier.Contains(cell)) break;
            end = cell;
        }
        return end;
    }

    /// <summary>One deadline per player in this fight. Overlapping orbs neither stack nor reset it.</summary>
    internal sealed class Exposure
    {
        readonly Dictionary<Player, double> deadlines = [];

        // AtlasEncounters.Leaving clears the player's stat and buff after unbinding the viewer.
        public void Forget(Player peer)
        {
            lock (deadlines) deadlines.Remove(peer);
        }

        public Task Clear(uint source)
        {
            Player[] peers;
            lock (deadlines) peers = [.. deadlines.Keys];
            return Task.WhenAll(peers.Select(peer => End(peer, source)));
        }

        async Task End(Player peer, uint source)
        {
            lock (deadlines)
            {
                if (!deadlines.Remove(peer)) return;
                AtlasBosses.EffectsOf(peer).EaterDrowningSlow = 0;
                peer.Area.Buffs.Clear(peer.Id, AtlasBosses.EaterDrowningRow, source);
            }
            await Refresh(peer);
        }

        public async Task Step(Player peer, uint source, double now, bool touching)
        {
            if (!touching || !CanTarget(peer) || peer.Immune)
            {
                await End(peer, source);
                return;
            }
            // Forget runs off the area tick. Decide the transition under the same
            // lock, then release it before refreshing stats or sending packets.
            int? lethalEpoch = null;
            lock (deadlines)
            {
                if (!CanTarget(peer) || peer.Immune) return;
                if (!deadlines.TryGetValue(peer, out double due))
                {
                    deadlines.Add(peer, now + DrownAfter);
                    AtlasBosses.EffectsOf(peer).EaterDrowningSlow = Slow;
                    peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.EaterDrowningRow, source,
                        Values: [Slow], U68: Buff.Seconds(DrownAfter)));
                }
                else
                {
                    if (now < due) return;
                    lethalEpoch = peer.IncomingHitEpoch;
                    peer.PlayerLife = 0;
                    peer.EnergyShield.Empty();
                }
            }
            if (lethalEpoch is not int epoch)
            {
                await Refresh(peer);
                return;
            }

            try
            {
                await End(peer, source);
                await SendWorldRecord(peer, peer.Id, PlayerLifeUpdate(peer),
                    "player life 0 (Eater of Worlds Drowning)");
                await SendPlayerEnergyShield(peer);
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(peer, ex)) { }
            finally
            {
                // Death itself sends to this peer. A failed death screen must not skip the next player.
                try { await PlayerDiedAtEpoch(peer, "drowned by the Eater of Worlds", epoch, DeathCause.Drowned); }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(peer, ex)) { }
            }
        }
    }

    /// <summary>The orb's next position: one chase step toward the target, or where it is when that cell is not walkable.
    /// (Layout.Near is not used: it never returns the given cell, so each step would drift away from the target.)</summary>
    public static (int X, int Y) Chase(Player player, (int X, int Y) at, (int X, int Y) target)
    {
        var to = ArenaHazards.Toward(at, target, ChaseStep);
        return player.Layout.WalkableFor(to.X, to.Y, 0) ? to : at;
    }

    public static bool Touches((int X, int Y) player, (int X, int Y) orb) => Math.Sqrt(Math.Pow(player.X - orb.X, 2) + Math.Pow(player.Y - orb.Y, 2)) <= TouchRadius;

    /// <summary>Applies Drowning on the first contact (buff plus movement slow); later contacts change nothing.</summary>
    public static async Task Touch(Player peer, uint source)
    {
        var state = AtlasBosses.EffectsOf(peer);
        if (state.EaterDrowning) return;
        state.EaterDrowning = true;
        peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.EaterDrowningRow, source, U68: Buff.Seconds(3)));
        await Refresh(peer);
    }

    /// <summary>Ends Drowning when the player left every orb; a no-op when it was not applied.</summary>
    public static async Task Release(Player peer)
    {
        var state = AtlasBosses.EffectsOf(peer);
        if (!state.EaterDrowning) return;
        state.EaterDrowning = false;
        peer.Area.Buffs.ClearRow(peer.Id, AtlasBosses.EaterDrowningRow); // Touch set it with a source; Clear(id, row) only matches source 0.
        await Refresh(peer);
    }

    // The same refresh the boss fights run after changing a player's effect state.
    static async Task Refresh(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        if (Program.OutputEnded(player)) return;
        try { await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex)) { }
    }
}
