/// <summary>
/// The skill_art_variation a skill draws at with no skill effect worn; a worn effect's own value adds to it.
/// Holy Sweep's art (SkillArtVariations <c>sweep</c>: Default, NoEffect, Holy, Zana, Sirius, Abyssal) keeps the old
/// Sweep's variations at 0 and 1, and its hammers (<c>sweep_hammer_fall</c>) have no row there: the base hammer
/// (HolySweepHammerFall) is Holy (2), and the effects' values (Originator's 1, Awakener's 2, Abyssal 3) are the Zana (3),
/// Sirius (4) and Abyssal (5) hammers above it. Each hit's 0x1af makes the client draw the hammer, and at 0 it crashed
/// ("failed trying to access data from index 3 of skill art data (sweep:0, )": art slot 3 at variation 0).
/// </summary>
public static class SkillArtBase
{
    // GrantedEffects Ids of the player gems: Holy Sweep, Holy Sweep of Hammerfalls and the unused SweepAltY.
    static readonly Dictionary<string, int> Bases = new(StringComparer.Ordinal)
    {
        ["Sweep"] = 2, ["SweepAltX"] = 2, ["SweepAltY"] = 2,
    };

    /// <summary>The skill_art_variation the skill sends: its base plus the worn effects' (0 when none is worn).</summary>
    public static int Variation(string? effectId, int worn) =>
        (effectId is not null && Bases.TryGetValue(effectId, out int b) ? b : 0) + worn;

    /// <summary>The skill_art_variation a player's skill sends, as the client expects it: the effect's own base
    /// (GrantedEffects' art variation column, <see cref="SkillCatalog.ArtVariation"/>) plus the worn effects'. The worn
    /// value counts from that base: Arc's base is 10 (WithCurve) and its effects give -6 (PurpleMTX, 4), -4 (Automaton),
    /// -3 (Sulphite) and -2 (Celestial); Ice Spear's 3, Leap Slam's 19, Firestorm's 30 and Sunder's 5 work the same way.
    /// Sent alone, a negative worn value crashed the client ("failed trying to access data from index 0 of skill art data
    /// (arc:-6, )"). A sum outside the skill's art variants (SkillArtVariations.Variants) falls back to the worn value,
    /// then to 0 (the default art); a skill with no art row keeps a nonnegative legacy variation.</summary>
    public static int Variation(SkillCatalog catalog, int effect, int worn)
    {
        if (catalog.ArtVariantCount(effect) is not int count || count <= 0)
            return Math.Max(0, Variation(catalog.EffectId(effect), worn));
        int own = catalog.ArtVariation(effect);
        if (own == 0 && catalog.EffectId(effect) is { } id && Bases.TryGetValue(id, out int known)) own = known;
        static bool Valid(int v, int n) => v >= 0 && v < n;
        return Valid(own + worn, count) ? own + worn : Valid(worn, count) ? worn : 0;
    }
}
