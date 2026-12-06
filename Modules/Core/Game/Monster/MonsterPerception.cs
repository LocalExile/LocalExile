/// <summary>Pure perception queries for monster AI. The first slice is radius plus line of sight; hearing and last-known
/// position move here when a boss needs them.</summary>
static class MonsterPerception
{
    /// <summary>The nearest live player in reach, without the line-of-sight test: boss controllers use this to pick a
    /// player for an arena action, and the existing rule did not require sight. <paramref name="eligible"/> carries
    /// controller-specific filters such as "this viewer has the boss shown and awake".</summary>
    public static Player? NearestLiving(Player runner, IEnumerable<Player> candidates, (int X, int Y) at, double now,
        double maxRange, Func<Player, bool>? eligible = null)
    {
        Player? best = null;
        double bestDistance = maxRange;
        foreach (var player in candidates)
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || !ReferenceEquals(player.Instance, runner.Instance)) continue;
            if (player.PlayerLife == 0 || player.Paused || Game.InGracePeriod(player)) continue;
            if (eligible is not null && !eligible(player)) continue;
            double distance = Game.Dist(at, player.Walk.Position(now));
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = player;
            }
        }
        return best;
    }
}
