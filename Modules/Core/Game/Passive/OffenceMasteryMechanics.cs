using GameServer.Core.World;

public static partial class Game
{
    public const int ChargeBlockNearbyRadius = Slayer.NearbyRadius;

    /// <summary>Whether any living nearby player in <paramref name="area"/> has
    /// <see cref="Stat.GuardianNearbyEnemiesCannotGainCharges"/> (<c>Charges6</c> mastery) at <paramref name="monsterPos"/>.</summary>
    public static bool NearbyEnemyBlocksChargeGain(GameArea? area, (int X, int Y) monsterPos, double now)
    {
        if (area is null || InGame.IsEmpty) return false;
        foreach (var (player, _) in InGame)
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || player.PlayerLife == 0 || !ReferenceEquals(player.Area, area))
                continue;
            if (Dist(player.Walk.Position(now), monsterPos) > ChargeBlockNearbyRadius)
                continue;
            if (player.StatSourcesCache?.Sources is { } cached
                && cached.GetValueOrDefault(Stat.GuardianNearbyEnemiesCannotGainCharges) == 0)
                continue;
            if (CharacterPlayerStats(player).GetValueOrDefault(Stat.GuardianNearbyEnemiesCannotGainCharges) != 0)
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
