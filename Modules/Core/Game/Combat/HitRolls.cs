
public static partial class Game
{
    public static HitRollModifiers HitRollsFor(IReadOnlyDictionary<uint, int> stats) =>
        (stats is Dictionary<uint, int> values
            ? HitRollModifiers.From(values)
            : HitRollModifiers.From(stats.GetValueOrDefault)) with
        {
            NecromancerAuraMorePct = stats.GetValueOrDefault(Stat.DamagePlusPctFinalFromNecromancerAura),
        };

    static bool IsElementalSkill(Player player, int effect)
    {
        if (effect < 0) return false;
        var skills = SkillsFor(player);
        return skills.HasType(effect, "Fire") || skills.HasType(effect, "Cold") || skills.HasType(effect, "Lightning");
    }
}
