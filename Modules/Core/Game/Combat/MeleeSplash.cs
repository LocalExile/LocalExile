/// <summary>
/// Melee Splash: a melee strike's hit splashes onto the enemies around its target, with any support or inherent splash
/// damage multiplier. The splash base radius is 14 units (poewiki "Melee Splash Support": "The area of effect created
/// by Melee Splash has a base radius of 14 units"), grown by the skill's increased area (including
/// melee_splash_area_of_effect_+%) and more area multipliers (including melee_splash_area_of_effect_+%_final).
/// </summary>
public static class MeleeSplash
{
    static readonly string[] InRangeInputs = ["radius", "distance", "body_size"],
        RadiusInputs = ["base_radius", "area_modifier", "splash_more_area"],
        DamageMoreInputs = ["support_more", "slayer_more", "inherent_more"];

    public const int BaseRadius = 14;

    /// <summary>Whether a monster at <paramref name="distance"/> with collision <paramref name="bodySize"/> is
    /// covered by a splash of <paramref name="radius"/>.</summary>
    public static bool InRange(int radius, double distance, int bodySize)
    {
        bool code = radius > 0 && distance <= radius + Math.Max(0, bodySize);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("melee_splash_in_range", code ? 1 : 0, InRangeInputs, [radius, distance, bodySize]) != 0;
    }

    /// <summary>The splash radius and damage multiplier when a passive, item, support or tincture grants splash.</summary>
    public static (int Radius, double More)? Settings(Func<uint, int> get) => Settings(get, null);

    internal static (int Radius, double More)? Settings(Func<uint, int> get, int? inherentDamagePct)
    {
        int damage = get(Stat.SupportMeleeSplashDamagePlusPctFinalForSplash);
        int slayerDamage = get(Stat.SlayerAscendancyMeleeSplashDamagePlusPctFinalForSplash);
        bool tinctureApplied = get(Stat.TinctureApplied) != 0;
        bool tinctureSplash = tinctureApplied && get(Stat.MeleeSplashWithTincturedWeapons) != 0;
        if (get(Stat.MeleeSplash) == 0 && damage == 0 && slayerDamage == 0 && !tinctureSplash && inherentDamagePct is null)
            return null;
        int splashIncrease = get(Stat.MeleeSplashAreaOfEffectPlusPct)
            + (tinctureApplied ? get(Stat.WeaponMeleeSplashAreaOfEffectPlusPct) : 0);
        int AreaStat(uint key) => key == SkillArea.Increase
            ? ActorScale.Saturate((long)get(key) + splashIncrease) : get(key);
        int splashMoreArea = get(Stat.MeleeSplashAreaOfEffectPlusPctFinal);
        double area = Math.Max(0, 1 + splashMoreArea / 100.0);
        double areaModifier = SkillArea.Modifier(AreaStat, spell: false);
        int radius = (int)Math.Floor(BaseRadius * Math.Sqrt(areaModifier * area));
        if (Quantities.HasOverrides)
            radius = (int)Math.Clamp(Quantities.OfDouble("melee_splash_radius", radius, RadiusInputs, [BaseRadius, areaModifier, splashMoreArea]), 0, int.MaxValue);
        int inh = inherentDamagePct ?? 0;
        double more = Math.Max(0, 1 + damage / 100d)
            * Math.Max(0, 1 + slayerDamage / 100d)
            * Math.Max(0, 1 + inh / 100d);
        if (Quantities.HasOverrides)
            more = Math.Max(0, Quantities.OfDouble("melee_splash_damage_more", more, DamageMoreInputs, [damage, slayerDamage, inh]));
        return (radius, more);
    }
}
