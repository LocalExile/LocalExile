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
}
