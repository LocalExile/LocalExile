/// <summary>
/// An aura skill's radius in cells (Agents/docs/protocol/11-skills.md §13): its native base radius, usually 40
/// (<see cref="AuraCatalog.BaseRadius"/>), plus the gem's active_skill_base_radius_+, scaled by the square root of its
/// area modifier as <see cref="SkillArea.Radius"/> does. The player's base_aura_area_of_effect_+% joins the gem's own
/// area (quality) as the base form of increased area.
/// </summary>
public static class AuraRadius
{
    public static int Of(AuraCatalog.Aura aura, int auraAreaPct, SkillCatalog skills, StatCatalog stats)
    {
        var own = (aura.SkillStats ?? skills.EffectStats(aura.Effect, aura.Level, aura.Quality))
            .ToDictionary(kv => kv.Item1, kv => kv.Item2);
        int Get(uint key) => own.GetValueOrDefault(key) + (key == SkillArea.BaseIncreased ? auraAreaPct : 0);
        int basis = aura.EffectId switch
        {
            "Smite" => Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius),
            "FleshAndStone" when Get(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var nativeRadius => nativeRadius,
            _ => AuraCatalog.BaseRadius,
        };
        return SkillArea.Radius(basis, Get, spell: false);
    }
}
