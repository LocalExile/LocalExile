using GameServer.Core.World;

public static partial class Game
{
    public const int ChargeBlockNearbyRadius = Slayer.NearbyRadius;

    static readonly RuleTable<GameArea, HashSet<Player>> AreaPlayersForChargeBlocking = new();

    /// <summary>Tracks a player entering an area for immediate live lookup by <see cref="NearbyEnemyBlocksChargeGain"/>.</summary>
    internal static void TrackAreaPlayerForChargeBlocking(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        var set = AreaPlayersForChargeBlocking.GetOrCreateValue(player.Area);
        lock (set) set.Add(player);
    }

    /// <summary>Removes a player from area charge-blocking tracking on area exit or disconnect.</summary>
    internal static void UntrackAreaPlayerForChargeBlocking(Player player)
    {
        if (!AreaPlayersForChargeBlocking.TryGetValue(player.Area, out var set)) return;
        lock (set) set.Remove(player);
    }

    /// <summary>Whether any living nearby player in <paramref name="area"/> has
    /// <see cref="Stat.GuardianNearbyEnemiesCannotGainCharges"/> (<c>Charges6</c> mastery) at <paramref name="monsterPos"/>.</summary>
    public static bool NearbyEnemyBlocksChargeGain(GameArea? area, (int X, int Y) monsterPos, double now)
    {
        if (area is null || !AreaPlayersForChargeBlocking.TryGetValue(area, out var set)) return false;
        Player[] snapshot;
        lock (set)
        {
            if (set.Count == 0) return false;
            snapshot = new Player[set.Count];
            set.CopyTo(snapshot);
        }
        for (int i = 0; i < snapshot.Length; i++)
        {
            var player = snapshot[i];
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !ReferenceEquals(player.Area, area))
                continue;
            if (player.StatSourcesCache?.Sources is { } cached
                && cached.GetValueOrDefault(Stat.GuardianNearbyEnemiesCannotGainCharges) == 0)
                continue;
            if (CharacterPlayerStats(player).GetValueOrDefault(Stat.GuardianNearbyEnemiesCannotGainCharges) != 0
                && Dist(player.Walk.Position(now), monsterPos) <= ChargeBlockNearbyRadius)
                return true;
        }
        return false;
    }

    /// <summary>Appends <see cref="Stat.BaseCannotBeDamaged"/> to placed object stats when
    /// <see cref="Stat.MinesInvulnerable"/> (<c>Mine5</c>) or <see cref="Stat.TrapsInvulnerable"/> (<c>Trap6</c>) applies.</summary>
    public static void AddPlacedInvulnerableStats(IReadOnlyDictionary<uint, int> playerStats, bool isMine, List<(uint, int)> objectStats)
    {
        if (playerStats.GetValueOrDefault(isMine ? Stat.MinesInvulnerable : Stat.TrapsInvulnerable) != 0)
            objectStats.Add((Stat.BaseCannotBeDamaged, 1));
    }
}
