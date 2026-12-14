using GameServer.Core.World;

public static partial class Game
{
    // The Herald's Damnation: for each Element you've been hit by Damage of Recently (4 s),
    // take 25% reduced Damage of that Element (additive *_damage_taken_+%).
    const double ElementalAdaptationSeconds = 4;
    static readonly (DamageType Type, uint Taken)[] ElementalAdaptations =
    [
        (DamageType.Fire, Stat.FireDamageTakenPlusPct),
        (DamageType.Cold, Stat.ColdDamageTakenPlusPct),
        (DamageType.Lightning, Stat.LightningDamageTakenPlusPct),
    ];
    // Area time: a window belongs to the area it was opened in.
    sealed record ElementalAdaptationWindows(GameArea Area, double[] Until);
    static readonly RuleTable<Player, ElementalAdaptationWindows> ElementalAdaptation = new();

    static void ElementalAdaptationOnHitLocked(Player player, DamagePacket taken, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0
            || stats.GetValueOrDefault(Stat.DamageTakenPlusPctToAnElementFor4SecondsWhenHitByDamageFromAnElement) == 0)
            return;
        var area = player.Frames.Area ?? player.Area;
        int mask = 0;
        for (int i = 0; i < ElementalAdaptations.Length; i++)
            if (taken[ElementalAdaptations[i].Type].Min > 0) mask |= 1 << i;
        if (mask == 0) return;
        if (!ElementalAdaptation.TryGetValue(player, out var windows) || !ReferenceEquals(windows.Area, area))
            ElementalAdaptation.AddOrUpdate(player, windows = new(area, new double[ElementalAdaptations.Length]));
        var until = windows.Until;
        double expires = now + ElementalAdaptationSeconds;
        for (int i = 0; i < ElementalAdaptations.Length; i++)
            if ((mask & (1 << i)) != 0) until[i] = expires;
        InvalidatePlayerStatSources(player);
    }

    static void ClearElementalAdaptation(Player player)
    {
        if (!ElementalAdaptation.TryGetValue(player, out _)) return;
        ElementalAdaptation.Remove(player);
        InvalidatePlayerStatSources(player);
    }

    static Dictionary<uint, int> WithElementalAdaptationStats(Player player, Dictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0) return stats;
        int taken = stats.GetValueOrDefault(Stat.DamageTakenPlusPctToAnElementFor4SecondsWhenHitByDamageFromAnElement);
        if (taken == 0 || !ElementalAdaptation.TryGetValue(player, out var windows)
            || !ReferenceEquals(windows.Area, player.Frames.Area ?? player.Area)) return stats;
        double now = AreaTime(player);
        double nextExpiry = double.PositiveInfinity;
        int activeMask = 0;
        for (int i = 0; i < ElementalAdaptations.Length; i++)
        {
            double until = windows.Until[i];
            if (now < until)
            {
                activeMask |= 1 << i;
                if (until < nextExpiry) nextExpiry = until;
            }
        }
        if (activeMask == 0) return stats;
        StatsChangeAt(nextExpiry, () => AreaTime(player));
        var result = new Dictionary<uint, int>(stats);
        for (int i = 0; i < ElementalAdaptations.Length; i++)
            if ((activeMask & (1 << i)) != 0)
                result[ElementalAdaptations[i].Taken] = ActorScale.Saturate(
                    (long)result.GetValueOrDefault(ElementalAdaptations[i].Taken) + taken);
        return result;
    }
}
