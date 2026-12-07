using static Game;

/// <summary>The chasing Drowning orb shared by the Eater of Worlds fight and the Drowning Orbs map ambush: how fast it
/// closes in, how near a player must be to be touched, and the Drowning buff (row 2043, movement slow) a touch applies.
/// Owners keep their own orb lists, effect objects and hit damage.</summary>
internal static class DrownOrbs
{
    public const double ChaseStep = 4.5, ChaseInterval = 0.6, TouchRadius = 7, HitInterval = 0.6;
    public const float Scale = 1.1f;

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
        await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null);
    }
}
