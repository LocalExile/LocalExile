
public static partial class Game
{
    public static HitRollModifiers HitRollsFor(IReadOnlyDictionary<uint, int> stats) =>
        (stats is Dictionary<uint, int> values
            ? HitRollModifiers.From(values)
            : HitRollModifiers.From(stats.GetValueOrDefault)) with
        {
            NecromancerAuraMorePct = stats.GetValueOrDefault(Stat.DamagePlusPctFinalFromNecromancerAura),
        };

    internal static HitRollModifiers HitRollsFor(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph
            && ReferenceEquals(stats, graph.Values))
        {
            if (ReferenceEquals(frame.CachedHitRollsFor, stats)) return frame.CachedHitRolls;
            var computed = HitRollsFor(stats);
            frame.CachedHitRolls = computed;
            frame.CachedHitRollsFor = stats;
            return computed;
        }
        return HitRollsFor(stats);
    }

    static bool IsElementalSkill(Player player, int effect)
    {
        if (effect < 0) return false;
        var skills = SkillsFor(player);
        return skills.HasType(effect, "Fire") || skills.HasType(effect, "Cold") || skills.HasType(effect, "Lightning");
    }
}
