/// <summary>
/// The skill_art_variation a player's skill sends: the skill's own (GrantedEffects <c>__col23</c>,
/// <see cref="SkillCatalog.ArtVariation"/>) plus the worn effect's value. The client takes the sent value as it is
/// (network stats do not add the skill's own), and the effects' values count from the skill's: Arc's own is 10
/// (SkillArtVariations <c>arc</c>: WithCurve), and Celestial Arc Effect's -2 lands on Celestial (8); sent alone it
/// crashed the client ("failed trying to access data from index 0 of skill art data (arc:-2, )"). Holy Sweep's own is
/// 2 (Holy); its hammers (<c>sweep_hammer_fall</c>) have rows only at 2-5, and at 0 the client crashed
/// ("index 3 of skill art data (sweep:0, )").
/// </summary>
public static class SkillArtBase
{
    /// <summary>Legacy Id-only lookup for callers without a catalog (Holy Sweep only).</summary>
    public static int Variation(string? effectId, int worn)
    {
        if (effectId is not ("Sweep" or "SweepAltX" or "SweepAltY")) return worn;
        long art = 2L + worn;
        return art is >= 2 and < 6 ? (int)art : 2;
    }

    /// <summary>A worn effect takes precedence over a contributed skill stat. Without a worn effect, a nonzero stat
    /// keeps its original meaning as a final index, except Holy Sweep where it remains an offset.
    /// Arc validates that index against its known range; Ground Slam and Sunder reject known missing art.
    /// Zero bases retain the supplied value:
    /// the named variant lists are not bounds on existing cosmetic and stat mappings. For positive bases,
    /// invalid offsets normally keep the skill's own art. An authored base outside its known range falls back to zero.
    /// Xoph Molten Shell and Tul Tornado retain their authored animated art with no offset and otherwise use the offset directly.</summary>
    public static int Variation(SkillCatalog skills, int effectRow, int? worn, int stat = 0) =>
        Resolve(skills, effectRow, worn ?? stat, contributed: worn is null && stat != 0)!.Value;

    /// <summary>The worn-only call that mods built against the earlier signature bind to.</summary>
    public static int Variation(SkillCatalog catalog, int effect, int worn) => Variation(catalog, effect, (int?)worn);

    static bool IsSunder(string? id) => id is "Sunder" or "SunderAltX" or "SunderAltY" or "SunderRoyale";

    // Blood lacks Ground Slam's ancestral impact and cluster rows. Sunder names 2–4 UNUSED.
    static bool Reserved(string? id, long art) => id switch
    {
        "GroundSlam" or "GroundSlamAltX" or "GroundSlamAltY" or "VaalGroundSlam" => art == 1,
        _ when IsSunder(id) => art is >= 2 and <= 4,
        _ => false,
    };

    static int? Resolve(SkillCatalog skills, int effectRow, int offset, bool proxy = false, bool contributed = false)
    {
        string? id = skills.EffectId(effectRow);
        bool sweep = id is "Sweep" or "SweepAltX" or "SweepAltY";
        bool arc = id is "Arc" or "ArcAltX" or "ArcAltY" or "VaalArc";
        bool sunder = IsSunder(id);
        bool firestorm = id is "Firestorm" or "VaalFirestorm" or "FirestormAltX" or "FirestormAltY" or "FirestormRoyale";
        bool iceSpear = id is "IceSpear" or "IceSpearAltX" or "IceSpearAltY" or "IceSpearRoyale" or "IceSpearGemling";
        int own = skills.AuthoredArtVariation(effectRow) ?? id switch
        {
            _ when iceSpear => 3,
            "IceNova" or "IceNovaAltX" or "IceNovaAltY" or "IceNovaTriggered" or "IceNovaRoyale" or "VaalIceNova" => 4,
            "Stormbind" or "StormbindAltX" or "StormbindAltY" or "RuneBlast" or "RuneBlastAltX" => 1,
            _ when sunder => 5,
            _ when firestorm => 30,
            _ => 0,
        };
        // The animated slots contain these authored variants even though the names lists omit them.
        if (id == "GraftSkillXophMoltenShell" && own == 8 || id == "GraftSkillTulTornado" && own == 2)
            return proxy ? null : offset == 0 ? own : offset;
        int? count = skills.ArtVariantCount(effectRow);
        if (Reserved(id, own)) own = sunder && (count is null or > 5) ? 5 : 0;
        // The shipped ice_spear list has ten slots, with the player base at 3.
        if (iceSpear && count is null && own >= 10) own = 3;
        // Keep the shipped safe ranges if the local index is cut short or the base is missing.
        if (sweep)
        {
            count = 6;
            if (own < 2 || own >= count) own = 2;
        }
        else if (arc)
        {
            if (count is null or < 14) count = 14;
            if (own <= 0 || own >= count) own = 10;
            if (contributed) return offset >= 0 && offset < count ? offset : own;
        }
        else if (id is "SolartwineBlindingNova" or "BitingBraidNova")
        {
            // simple_nova_spell names only Default; its animated slot actually supplies 0–2.
            return own is 1 or 2 ? own : id == "BitingBraidNova" ? 2 : 1;
        }
        else if (own == 30 && count <= 30 && firestorm)
            count = null;
        if (count is null)
        {
            // These actions have no SkillArtVariations row. Only the shipped bases and skin offsets are known.
            return id switch
            {
                "IceNova" or "IceNovaAltX" or "IceNovaAltY" or "IceNovaTriggered" or "IceNovaRoyale" or "VaalIceNova" =>
                    contributed ? (offset is 1 or 2 or 4 or 5 or 6 ? offset : 4)
                        : (own == 4 && offset is -3 or -2 or 1 or 2 ? 4 + offset : 4),
                "Stormbind" or "StormbindAltX" or "StormbindAltY" or "RuneBlast" or "RuneBlastAltX" =>
                    contributed ? (offset is 1 or 2 ? offset : 1)
                        : (own == 1 && offset == 1 ? 2 : 1),
                _ when firestorm && own > 0 => proxy ? null : 30,
                _ => proxy ? null : own == 0 ? (Reserved(id, offset) ? 0 : offset) : own,
            };
        }
        if (own == 0) return proxy ? null : Reserved(id, offset) ? 0 : offset;
        if (contributed && !sweep)
        {
            // A final index outside a positive-base skill's named range has no art on the client.
            if (own >= count) return 0;
            if (offset < 0 || offset >= count) return own;
            return Reserved(id, offset) ? own : offset;
        }
        if (own >= count) return proxy ? null : 0;
        long art = (long)own + offset;
        if (art < 0 || art >= count) return own;
        if (sweep && art < 2) return own;
        return Reserved(id, art) ? own : (int)art;
    }

    /// <summary>Carry resolved art to a separate actor only where the positive base gives it a known range.
    /// Else keep the actor's original stat unless it selects a known missing slot. In particular, zero-base player cosmetics may be sparse or signed.</summary>
    public static int ProxyVariation(SkillCatalog skills, int effectRow, int resolved, int original)
    {
        if (Resolve(skills, effectRow, 0, proxy: true) is not int own || own <= 0)
            return Reserved(skills.EffectId(effectRow), original) ? 0 : original;
        // Check the candidate through the same range and sparse-slot rules used for a worn offset.
        return resolved >= 0 && Resolve(skills, effectRow, resolved - own, proxy: true) == resolved ? resolved : own;
    }
}
