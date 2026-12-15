/// <summary>Signed ordinary flat pool sources. Attribute terms use complete groups of final attributes,
/// before pool increases (pinned PoB ModParser.lua1471-1472 and ModStore.lua501,525).</summary>
public static class LifeManaPoolSources
{
    public const uint LifePerLevel = Stat.LifePerLevel;
    public const uint ManaPerLevel = Stat.ManaPerLevel;
    public const uint ManaPerTwoIntelligence = Stat.MaximumManaPlusPer2Intelligence;
    public const uint LifePerTenDexterity = Stat.MaximumLifePer10Dexterity;
    public const uint LifePerTenIntelligence = Stat.MaximumLifePer10Intelligence;
    public const uint LifePerFourDexterity = Stat.XLifePer4Dexterity;
    public const uint LifePerTwoIntelligence = Stat.XToMaximumLifePer2Intelligence;

    static readonly string[] AddLifeInputs = ["level", "per_level", "dex", "per_10_dex", "intel", "per_10_int", "per_4_dex", "per_2_int"];
    static readonly string[] AddManaInputs = ["level", "per_level", "intel", "per_2_int"];

    // CharacterStats.For supplies its clamped level and completed nonnegative attributes. Coefficients stay signed:
    // native life_per_level penalties of -12/-6/-3 subtract from the inherent 12 per level, rather than disappearing.
    public static long AdditionalLife(int level, int finalDexterity, int finalIntelligence, CharacterStats.Bonus bonus)
    {
        long code = (long)level * bonus.LifePerLevel
            + Math.Max(0, finalDexterity) / 10 * (long)bonus.LifePerTenDexterity
            + Math.Max(0, finalIntelligence) / 10 * (long)bonus.LifePerTenIntelligence
            + Math.Max(0, finalDexterity) / 4 * (long)bonus.LifePerFourDexterity
            + Math.Max(0, finalIntelligence) / 2 * (long)bonus.LifePerTwoIntelligence;
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("character_additional_life_sources", code, AddLifeInputs,
                [level, bonus.LifePerLevel, finalDexterity, bonus.LifePerTenDexterity, finalIntelligence, bonus.LifePerTenIntelligence, bonus.LifePerFourDexterity, bonus.LifePerTwoIntelligence]), long.MinValue, long.MaxValue);
    }

    public static long AdditionalMana(int level, int finalIntelligence, CharacterStats.Bonus bonus)
    {
        long code = (long)level * bonus.ManaPerLevel + Math.Max(0, finalIntelligence) / 2 * (long)bonus.ManaPerTwoIntelligence;
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("character_additional_mana_sources", code, AddManaInputs, [level, bonus.ManaPerLevel, finalIntelligence, bonus.ManaPerTwoIntelligence]), long.MinValue, long.MaxValue);
    }

    public static bool IsLifeInput(uint name) => name is LifePerLevel or LifePerTenDexterity
        or LifePerTenIntelligence or LifePerFourDexterity or LifePerTwoIntelligence;

    public static bool IsManaInput(uint name) => name is ManaPerLevel or ManaPerTwoIntelligence;

    public static bool IsInput(uint name) => IsLifeInput(name) || IsManaInput(name);
}
