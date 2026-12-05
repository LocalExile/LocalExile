using GameServer.Core.World;

/// <summary>Pure perception queries for monster AI. The first slice is radius plus line of sight; hearing and last-known
/// position move here when a boss needs them.</summary>
static class MonsterPerception
{
    /// <summary>Whether the observer can see a candidate now. It checks liveness, the same instance, the reach, and the
    /// layout's sight line. It never mutates the monster or the player.</summary>
    public static bool CanSee(Player observer, Player candidate, (int X, int Y) at, double now, double reach)
    {
        if (candidate.Closed || candidate.LeavingArea || candidate.PlayerLife == 0) return false;
        if (!ReferenceEquals(candidate.Instance, observer.Instance)) return false;
        var there = candidate.Walk.Position(now);
        if (Game.Dist(at, there) > reach) return false;
        if (observer.Layout.Sight is { } sight && ClientPathfinder.LineBelow(at, there, sight, 1)) return false;
        return true;
    }

    /// <summary>The visible candidates, in the order given. Kept as a list so the caller can score them without
    /// re-querying the area.</summary>
    public static List<Player> Visible(Player observer, IEnumerable<Player> candidates, (int X, int Y) at, double now,
        double reach)
    {
        List<Player> visible = [];
        foreach (var candidate in candidates)
            if (CanSee(observer, candidate, at, now, reach)) visible.Add(candidate);
        return visible;
    }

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
