using GameServer.Core.World;

public static partial class Game
{
    const double MaliciousIntentSeconds = 4;

    static void UnholyMightOnMeleeKill(Player player, SpawnedMonster killed, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnMeleeKillPct);
        if (chance <= 0 || !killed.Hostile || player.PlayerLife == 0 || !RandomRolls.Chance(chance, 100, AreaRng(player)))
            return;
        GrantTimedUnholyMightLocked(player, AreaTime(player), MaliciousIntentSeconds);
    }
}
