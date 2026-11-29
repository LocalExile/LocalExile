
public static partial class Game
{
    public static HitRollModifiers HitRollsFor(IReadOnlyDictionary<uint, int> stats) =>
        HitRollModifiers.From(name => name is var key ? stats.GetValueOrDefault(key) : 0) with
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
