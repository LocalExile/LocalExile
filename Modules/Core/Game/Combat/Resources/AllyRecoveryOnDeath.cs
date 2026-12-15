public static partial class Game
{
    static void RecoverAlliesOnPlayerDeath(Player player)
    {
        int permyriad = SourceStat(player, Stat.UniqueNearbyAlliesRecoverPermyriadMaxLifeOnDeath);
        if (permyriad <= 0 || InTown(player)) return;
        double now = AreaTime(player);
        RecoverAlliesOnDeath(player, player.Walk.Position(now), now,
            player.PlayerMaxLife * (double)permyriad / 10000, includeOwner: false);
    }

    static void RecoverAlliesOnDeath(Player player, (int X, int Y) at, double now, double recovery, bool includeOwner)
    {
        var peers = player.Instance.PlayersExcept(player.Id);
        foreach (var ally in includeOwner ? peers.Prepend(player) : peers)
        {
            if (ally.Closed || ally.LeavingArea || ally.PlayerLife == 0
                || Dist(at, ally.Walk.Position(now)) > AuraCatalog.BaseRadius) continue;
            var stats = PlayerStatValues(ally);
            int Get(uint key) => stats.GetValueOrDefault(key);
            if (LifeRecovery.NonLeechBlocked(Get)) continue;
            var leech = LeechOf(ally);
            uint before = ally.PlayerLife;
            ally.PlayerLife = PetrifiedBlood.RecoverLife(ally, before, recovery, ref leech.LifeInstantCarry,
                minimum: 1, ceilingPct: PetrifiedBlood.RecoveryCeilingPct(Get));
            leech.InstantLifeChanged |= ally.PlayerLife != before;
        }
        foreach (var monster in player.Area.Monsters.Values)
            if (!monster.Hostile && !monster.Dead && monster.Life > 0 && monster.Life < monster.MaxLife
                && monster.Effects[Stat.CannotRecoverLife] == 0
                && Dist(at, monster.Walk.Position(now)) <= AuraCatalog.BaseRadius)
                monster.Life = (uint)Math.Min(monster.MaxLife, monster.Life + recovery);
    }
}
