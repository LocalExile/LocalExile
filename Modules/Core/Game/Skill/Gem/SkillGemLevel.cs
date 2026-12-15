

/// <summary>Effective active-gem level; stored experience and intrinsic requirements are independent.</summary>
public static class SkillGemLevel
{
    public static readonly uint[] FamilyStats =
        [Stat.HeraldSkillGemLevelPlus, Stat.VaalSkillGemLevelPlus, Stat.LinkSkillGemLevelPlus,
            Stat.RaiseZombieGemLevelPlus, Stat.RaiseSpectreGemLevelPlus, Stat.SummonSkeletonGemLevelPlus,
            Stat.CurseSkillGemLevelPlus];

    public static readonly (uint Stat, string Tag)[] TaggedActiveLevelStats =
    [
        (Stat.PhysicalSkillGemLevelPlus, "physical"), (Stat.FireSkillGemLevelPlus, "fire"),
        (Stat.ColdSkillGemLevelPlus, "cold"), (Stat.LightningSkillGemLevelPlus, "lightning"),
        (Stat.ChaosSkillGemLevelPlus, "chaos"), (Stat.SpellSkillGemLevelPlus, "spell"),
        (Stat.MinionSkillGemLevelPlus, "minion"), (Stat.MeleeSkillGemLevelPlus, "melee"),
        (Stat.AuraSkillGemLevelPlus, "aura"), (Stat.TotemSkillGemLevelPlus, "totem"),
    ];

    public static readonly (uint Stat, string Tag, string RequiredTag)[] DualTaggedActiveLevelStats =
    [
        (Stat.PhysicalSpellSkillGemLevelPlus, "physical", "spell"),
        (Stat.FireSpellSkillGemLevelPlus, "fire", "spell"),
        (Stat.ColdSpellSkillGemLevelPlus, "cold", "spell"),
        (Stat.LightningSpellSkillGemLevelPlus, "lightning", "spell"),
        (Stat.ChaosSpellSkillGemLevelPlus, "chaos", "spell"),
    ];

    // "All Skill Gems" means active skill gems (PoB keyword grants_active_skill); supports have their own stat.
    public const uint AllSkillGems = Stat.AllSkillGemLevelPlus;
    public const uint NonExceptionalSupports = Stat.NonExceptionalSupportGemLevelPlus;
    public const uint ElementalSkillGems = Stat.BaseElementalSkillGemLevelPlusIf6UniqueInfluenceAmoungEquippedNonAmuletItems;
    public const uint ElementalSupportGems = Stat.BaseElementalSupportGemLevelPlusIf6UniqueInfluenceAmoungEquippedNonAmuletItems;
    public static readonly string[] ElementalTags = ["fire", "cold", "lightning"];
    public static bool HasElementalTag(SkillCatalog skills, int gemRow, int variant)
    {
        foreach (string tag in ElementalTags)
            if (skills.GemHasTag(gemRow, variant, tag)) return true;
        return false;
    }

    /// <summary>Maximum effective gem level (Path of Exile hard cap).</summary>
    public const int MaxEffectiveLevel = 40;

    public const uint AllSkillGemQuality = Stat.AllSkillGemQualityPlus;

    public static int Resolve(int intrinsic, int supportedBonus, IEnumerable<int> familyBonuses) =>
        (int)Math.Clamp(intrinsic + (long)supportedBonus + familyBonuses.Sum(value => (long)value), 1, MaxEffectiveLevel);

    /// <summary>"+1 to Level of all Strength/Dexterity/Intelligence Skill Gems" (the Honoured Warlord, Hunter and Wise
    /// tattoos): a gem's SkillGems GemColour names the attribute it belongs to - 1 red strength, 2 green dexterity,
    /// 3 blue intelligence; a white (4) gem has none.</summary>
    public static uint? AttributeStat(int colour) => colour switch
    {
        1 => Stat.StrengthSkillGemLevelPlus,
        2 => Stat.DexteritySkillGemLevelPlus,
        3 => Stat.IntelligenceSkillGemLevelPlus,
        _ => null,
    };
}
