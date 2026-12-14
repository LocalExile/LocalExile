using GameServer.Core.World;

public static partial class Game
{
    // The Herald's Damnation: after being hit by an element's damage, take less of that element for 4 seconds.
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

    static void ElementalAdaptationOnHitLocked(Player player, IReadOnlyList<DamageType> hitBy, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (hitBy.Count == 0 || player.Frames.Area is not { } area
            || stats.GetValueOrDefault(Stat.DamageTakenPlusPctToAnElementFor4SecondsWhenHitByDamageFromAnElement) == 0)
            return;
        if (!ElementalAdaptation.TryGetValue(player, out var windows) || !ReferenceEquals(windows.Area, area))
            ElementalAdaptation.AddOrUpdate(player, windows = new(area, new double[ElementalAdaptations.Length]));
        var until = windows.Until;
        for (int i = 0; i < ElementalAdaptations.Length; i++)
            if (hitBy.Contains(ElementalAdaptations[i].Type)) until[i] = now + ElementalAdaptationSeconds;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        AfterSeconds(player, ElementalAdaptationSeconds, () => MarkPlayerStats(player, PlayerStatStep.Sources));
    }

    static Dictionary<uint, int> WithElementalAdaptationStats(Player player, Dictionary<uint, int> stats)
    {
        int taken = stats.GetValueOrDefault(Stat.DamageTakenPlusPctToAnElementFor4SecondsWhenHitByDamageFromAnElement);
        if (taken == 0 || !ElementalAdaptation.TryGetValue(player, out var windows)
            || !ReferenceEquals(windows.Area, player.Frames.Area)) return stats;
        double now = AreaTime(player);
        var result = new Dictionary<uint, int>(stats);
        for (int i = 0; i < ElementalAdaptations.Length; i++)
            if (now < windows.Until[i])
                result[ElementalAdaptations[i].Taken] = result.GetValueOrDefault(ElementalAdaptations[i].Taken) + taken;
        return result;
    }
}
