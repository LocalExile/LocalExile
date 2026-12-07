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

    public static Func<int, int, int, int, int, int, int, int, long, long>? AdditionalLifeFormula;
    public static Func<int, int, int, int, long, long>? AdditionalManaFormula;

    public static long ComputeAdditionalLife(int level, int perLevel, int finalDexterity, int per10Dex,
        int finalIntelligence, int per10Int, int per4Dex, int per2Int)
    {
        long code = (long)level * perLevel
            + Math.Max(0, finalDexterity) / 10 * (long)per10Dex
            + Math.Max(0, finalIntelligence) / 10 * (long)per10Int
            + Math.Max(0, finalDexterity) / 4 * (long)per4Dex
            + Math.Max(0, finalIntelligence) / 2 * (long)per2Int;
        return AdditionalLifeFormula is { } f
            ? f(level, perLevel, finalDexterity, per10Dex, finalIntelligence, per10Int, per4Dex, per2Int, code) : code;
    }

    public static long ComputeAdditionalMana(int level, int perLevel, int finalIntelligence, int per2Int)
    {
        long code = (long)level * perLevel + Math.Max(0, finalIntelligence) / 2 * (long)per2Int;
        return AdditionalManaFormula is { } f ? f(level, perLevel, finalIntelligence, per2Int, code) : code;
    }

    // CharacterStats.For supplies its clamped level and completed nonnegative attributes. Coefficients stay signed:
    // native life_per_level penalties of -12/-6/-3 subtract from the inherent 12 per level, rather than disappearing.
    public static long AdditionalLife(int level, int finalDexterity, int finalIntelligence, CharacterStats.Bonus bonus) =>
        ComputeAdditionalLife(level, bonus.LifePerLevel, finalDexterity, bonus.LifePerTenDexterity,
            finalIntelligence, bonus.LifePerTenIntelligence, bonus.LifePerFourDexterity, bonus.LifePerTwoIntelligence);

    public static long AdditionalMana(int level, int finalIntelligence, CharacterStats.Bonus bonus) =>
        ComputeAdditionalMana(level, bonus.ManaPerLevel, finalIntelligence, bonus.ManaPerTwoIntelligence);

    public static bool IsLifeInput(uint name) => name is LifePerLevel or LifePerTenDexterity
        or LifePerTenIntelligence or LifePerFourDexterity or LifePerTwoIntelligence;

    public static bool IsManaInput(uint name) => name is ManaPerLevel or ManaPerTwoIntelligence;

    public static bool IsInput(uint name) => IsLifeInput(name) || IsManaInput(name);
}
