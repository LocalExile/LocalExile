public static partial class Game
{
    sealed record BloodsoakedCycle(GameArea Area, int Epoch, double Started);
    static readonly RuleTable<Player, BloodsoakedCycle> BloodsoakedCycles = new();

    static void ReconcileBloodsoakedMedallion(Player player, IReadOnlyDictionary<uint, int> sources)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || sources.GetValueOrDefault(Stat.UniqueRecoverPctMaximumLifeOnXAltenator) == 0)
        {
            BloodsoakedCycles.Remove(player);
            return;
        }
        if (!BloodsoakedCycles.TryGetValue(player, out var active) || active.Epoch != player.ProjectileEpoch
            || !ReferenceEquals(active.Area, player.Area))
            BloodsoakedCycles.AddOrUpdate(player, new(player.Area, player.ProjectileEpoch, ResourceEffectsTime(player)));
    }

    static int BloodsoakedRecoveryPct(Player player, bool attackHit)
    {
        if (!BloodsoakedCycles.TryGetValue(player, out var active) || active.Epoch != player.ProjectileEpoch
            || !ReferenceEquals(active.Area, player.Area)) return 0;
        double withinCycle = Math.Max(0, ResourceEffectsTime(player) - active.Started) % 10;
        // BuffTemplates[531] specifies 2% on attack hits and 5% on kills, alternating every five seconds.
        return attackHit ? withinCycle < 5 ? 2 : 0 : withinCycle >= 5 ? 5 : 0;
    }
}
