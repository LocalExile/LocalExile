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
    /// now selects a final index for named skills with a positive base. Holy Sweep still takes an offset.
    /// Arc validates that index against its known range; Ground Slam and Sunder reject known missing art.
    /// Zero bases respect named ranges except for signed or sparse values linked to the gem's cosmetics.
    /// Without a known bound they retain nonnegative values and verified signed cosmetics. For positive bases,
    /// invalid offsets normally keep the skill's own art. An authored base outside its known range falls back to zero.
    /// Xoph Molten Shell and Tul Tornado use only supported positive indices, defaulting to their authored art.</summary>
    public static int Variation(SkillCatalog skills, int effectRow, int? worn, int stat = 0) =>
        Resolve(skills, effectRow, worn ?? stat, contributed: worn is null && stat != 0)!.Value;

    /// <summary>The worn-only call that mods built against the earlier signature bind to.</summary>
    public static int Variation(SkillCatalog catalog, int effect, int worn) => Variation(catalog, effect, (int?)worn);

    static bool IsSunder(string? id) => id is "Sunder" or "SunderAltX" or "SunderAltY" or "SunderRoyale";

    static bool IsFireball(string? id) => id is
        "Fireball" or "FireballAltX" or "FireballAltY" or "FireballRoyale" or "VaalFireball"
            or "FireballMercenary" or "FireballMercenaryEncounter" or "FireballAltMercenary" or "FireballAltMercenaryEncounter";

    static bool IsFirestorm(string? id) => id is "Firestorm" or "VaalFirestorm" or "FirestormAltX" or "FirestormAltY" or "FirestormRoyale";

    // Blood (1) uses spikes instead of clusters. Only Vaal Ground Slam labels slot 8 UNUSED.
    static bool Reserved(string? id, long art) => id switch
    {
        "VaalGroundSlam" => art == 8,
        _ when IsSunder(id) => art is >= 2 and <= 4,
        _ => false,
    };

    // A longer local names list cannot add slots to the shipped client. Firestorm also uses its lite list.
    static (int Base, int Count) ShippedArt(string? id) => id switch
    {
        _ when IsFireball(id) => (0, 28),
        "GroundSlam" or "GroundSlamAltX" or "GroundSlamAltY" or "VaalGroundSlam" => (0, 11),
        "IceSpear" or "IceSpearAltX" or "IceSpearAltY" or "IceSpearRoyale" or "IceSpearGemling" => (3, 10),
        _ when IsFirestorm(id) => (30, 41),
        "LeapSlam" or "LeapSlamAltX" or "LeapSlamAltY" or "LeapSlamHardMode" or "LeapSlamRoyale" => (19, 40),
        _ when IsSunder(id) => (5, 7),
        _ => default,
    };

    // Stock zero-base cosmetics outside the common names list. A local link alone cannot prove a slot exists.
    static bool KnownCosmetic(string? id, int value)
    {
        if (IsFireball(id)) return value is 2 or 22 or 24 or 25 or 26 or 27;
        if (id is null) return false;
        if (id.EndsWith("AltX", StringComparison.Ordinal) || id.EndsWith("AltY", StringComparison.Ordinal)) id = id[..^4];
        return id switch
        {
            // Global aura skins share -1 through -70. Some auras also have one exclusive slot.
            "Haste" or "VaalHaste" or "Anger" or "Hatred" or "Wrath" or "SupportBlasphemy" or "SupportAwakenedBlasphemy"
                or "SupportEldritchBlasphemy" or "GluttonyOfElements" or "Envy" or "DeathAura" or "BlindingAura"
                or "WarBanner" or "DreadBanner" or "DefianceBanner" or "Zealotry" or "Malevolence" or "Pride" => value is >= -70 and <= -1,
            "Grace" or "GraceHardMode" or "VaalGrace" => value is >= -71 and <= -1,
            "Determination" or "DeterminationHardMode" => value is -72 or >= -70 and <= -1,
            "Discipline" or "VaalDiscipline" => value is -73 or >= -70 and <= -1,
            "Clarity" or "VaalClarity" => value is -74 or >= -70 and <= -1,
            "Vitality" => value is -75 or >= -70 and <= -1,
            "Precision" => value is -76 or >= -70 and <= -1,
            "PurityOfIce" or "VaalImpurityOfIce" => value is -77 or >= -70 and <= -1,
            "PurityOfFire" or "VaalImpurityOfFire" => value is -78 or >= -70 and <= -1,
            "PurityOfLightning" or "VaalImpurityOfLightning" => value is -79 or >= -70 and <= -1,
            "PurityOfElements" => value is -80 or >= -70 and <= -1,
            "SummonChaosGolem" or "SummonIceGolem" or "SummonFlameGolem" or "SummonStoneGolem" or "SummonLightningGolem" => value is >= -4 and <= -1,
            "FlickerStrike" or "VaalFlickerStrike" => value is 4 or 8,
            "WarlordsMark" or "AssassinsMark" or "SnipersMark" or "PoachersMark" or "KineticRainKineticInstability" or "ForbiddenRite" => value == 1,
            "LightningStrike" or "VaalLightningStrike" => value == 5,
            "LightningArrow" or "ToxicRain" => value == 7,
            "CreepingFrost" or "ScourgeArrow" or "BladeBlast" or "Hexblast" => value == 3,
            "ArcticArmour" or "TornadoShot" or "HolyStrike" or "VaalArcticArmour" => value == 4,
            "Cyclone" or "VaalCyclone" => value == 18,
            "GlacialCascade" => value is 12 or 13,
            "Earthquake" => value == 13,
            "Vortex" => value == 6,
            "PlagueBearer" or "EyeOfWinter" or "GalvanicField" or "VaalReap" => value == 2,
            "VaalCausticArrow" => value is 1 or 2 or 4,
            "VaalLightningArrow" => value is 6 or 7,
            _ => false,
        };
    }

    // The last animated slot is authored but omitted from each names list.
    static int GraftBase(string? id) => id switch
    {
        "GraftSkillXophMoltenShell" => 8,
        "GraftSkillTulTornado" => 2,
        _ => 0,
    };

    // Spark keeps its shipped ceiling when names disappear, but shorter lists still bound the authored base.
    static (int? Count, bool Failed) ArtLimit(SkillCatalog skills, int effectRow)
    {
        var (bound, failed) = skills.ArtVariantLimit(effectRow);
        if (skills.EffectId(effectRow) is "Spark" or "SparkAltX" or "SparkAltY" or "VaalSpark"
            or "SparkMercenary" or "SparkMercenaryEncounter")
            bound = Math.Min(bound ?? 20, 20);
        if (skills.EffectId(effectRow) == "Anger") bound = Math.Min(bound ?? 4, 4);
        return (bound, failed);
    }

    static int Fallback(SkillCatalog skills, int effectRow, int value, int? count)
    {
        string? id = skills.EffectId(effectRow);
        int graft = GraftBase(id);
        if (graft > 0) return value >= 0 && value <= graft ? value : 0;
        int limit = ShippedArt(id).Count;
        if ((limit == 0 || IsFireball(id) || id is "GroundSlam" or "GroundSlamAltX" or "GroundSlamAltY" or "VaalGroundSlam")
            && (value < 0 || value >= count) && !(KnownCosmetic(id, value) && skills.HasGemArt(effectRow, value))) return 0;
        return Reserved(id, value) || limit > 0 && (value < 0 || value >= limit) ? 0 : value;
    }

    static int? Resolve(SkillCatalog skills, int effectRow, int offset, bool proxy = false, bool contributed = false)
    {
        string? id = skills.EffectId(effectRow);
        bool sweep = id is "Sweep" or "SweepAltX" or "SweepAltY";
        bool arc = id is "Arc" or "ArcAltX" or "ArcAltY" or "VaalArc";
        bool sunder = IsSunder(id);
        int? authored = skills.AuthoredArtVariation(effectRow);
        // These actions have no shipped names list. Only the known skin offsets are supported.
        if (id is "IceNova" or "IceNovaAltX" or "IceNovaAltY" or "IceNovaTriggered" or "IceNovaRoyale" or "VaalIceNova")
            return contributed ? (offset is 1 or 2 or 4 or 5 or 6 ? offset : 4)
                : (authored is null or 4 && offset is -3 or -2 or 1 or 2 ? 4 + offset : 4);
        if (id is "Stormbind" or "StormbindAltX" or "StormbindAltY" or "RuneBlast" or "RuneBlastAltX")
            return contributed ? (offset is 1 or 2 ? offset : 1)
                : (authored is null or 1 && offset == 1 ? 2 : 1);
        var shipped = ShippedArt(id);
        int own = authored ?? shipped.Base;
        int graft = GraftBase(id);
        if (graft > 0) return proxy ? null : offset > 0 && offset <= graft ? offset : graft;
        var (bound, failed) = ArtLimit(skills, effectRow);
        int? count = failed ? 0 : bound;
        if (Reserved(id, own)) own = sunder && (count is null or 0 or > 5) ? 5 : 0;
        if (shipped.Count > 0)
        {
            if (own == 0) return proxy ? null : Fallback(skills, effectRow, offset, count);
            if (count is null or 0 && IsFirestorm(id))
                return shipped.Base;
            if (own >= shipped.Count) return proxy ? null : shipped.Base;
            if (count is null or 0 || count > shipped.Count) count = shipped.Count;
            if (count <= own) return own;
        }
        // Keep the shipped safe ranges if the local index is cut short or the base is missing.
        if (sweep)
        {
            count = 6;
            if (own < 2 || own >= count) own = 2;
        }
        else if (arc)
        {
            count = 14;
            if (own <= 0 || own >= count) own = 10;
            if (contributed) return offset >= 0 && offset < count ? offset : own;
        }
        else if (id is "SolartwineBlindingNova" or "BitingBraidNova")
        {
            // simple_nova_spell names only Default; its animated slot actually supplies 0–2.
            return own is 1 or 2 ? own : id == "BitingBraidNova" ? 2 : 1;
        }
        if (own == 0) return proxy ? null : Fallback(skills, effectRow, offset, count);
        // Doryani's Touch has a verified player base but no names list to validate arbitrary authored indices.
        if (count is null) return proxy ? null : id == "DoryanisTouch" ? 1 : Fallback(skills, effectRow, offset, count);
        if (count == 0) return own < bound ? own : 0;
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
    /// Else check the actor's original stat against the same bounds and reserved slots. In particular, zero-base player cosmetics may be sparse or signed.</summary>
    public static int ProxyVariation(SkillCatalog skills, int effectRow, int resolved, int original)
    {
        if (Resolve(skills, effectRow, 0, proxy: true) is not int own || own <= 0)
        {
            var (bound, failed) = ArtLimit(skills, effectRow);
            return Fallback(skills, effectRow, original, failed ? 0 : bound);
        }
        // Check the candidate through the same range and sparse-slot rules used for a worn offset.
        return resolved >= 0 && Resolve(skills, effectRow, resolved - own, proxy: true) == resolved ? resolved : own;
    }
}
