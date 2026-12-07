using GameServer.Core.Protocol.Instance;

namespace GameServer.Core.World;

/// <summary>
/// Character progression rules that need no game files: the experience a kill gives (with Path of Exile's level
/// penalty), the level an amount of experience reaches, and the passive skill points a level gives. The tables
/// (ExperienceLevels.dat, DefaultMonsterStats.dat) are passed in by the caller. Docs: Agents/docs/protocol/15-progression.md.
/// </summary>
public static class Progression
{
    /// <summary>The client's/table's hard ceiling. The configurable <see cref="MaxLevel"/> may lower it.</summary>
    public const int MaxLevelCeiling = 100;

    static int _maxLevel = MaxLevelCeiling;

    /// <summary>The active level cap. The Gateway sets it from the system settings; lowering it clamps new level
    /// calculations and the passive-point budget, while the experience table and client remain at 100.</summary>
    public static int MaxLevel
    {
        get => Volatile.Read(ref _maxLevel);
        set => Volatile.Write(ref _maxLevel, Math.Clamp(value, 1, MaxLevelCeiling));
    }

    static double _experienceMultiplier = 1;

    /// <summary>A global multiplier on monster experience. The Gateway sets it from the system settings; 1 is the
    /// live game's value.</summary>
    public static double ExperienceMultiplier
    {
        get => Volatile.Read(ref _experienceMultiplier);
        set => Volatile.Write(ref _experienceMultiplier, Math.Clamp(value, 0, 1000));
    }

    /// <summary>Optional formula hooks wired by the Gateway's <c>QuantityHooks</c> from <c>fx_quantities</c>.</summary>
    public static Func<int, double, double>? EffectiveMonsterLevelFormula;
    public static Func<int, double, double, double>? LevelPenaltyFormula;
    public static Func<int, double, double>? RarityMultiplierFormula;
    public static Func<int, int, double, double, double, double, uint, uint>? MonsterExperienceFormula;
    public static Func<int, int, int, int, int>? PassivePointsFormula;
    public static Func<int, int, double, double, double>? PartyShareFormula;

    /// <summary>
    /// The monster level the experience penalty uses: above 70 a monster counts as a lower level,
    /// -0.03 * level² + 5.17 * level - 144.9 (the wiki's Experience page; 75 → 74.10, 82 → 77.32). It changes the
    /// penalty only, not the monster's stats, loot or base experience.
    /// </summary>
    public static double EffectiveMonsterLevel(int monsterLevel)
    {
        double code = monsterLevel > 70
            ? -0.03 * monsterLevel * monsterLevel + 5.17 * monsterLevel - 144.9
            : monsterLevel;
        return EffectiveMonsterLevelFormula is { } f ? f(monsterLevel, code) : code;
    }

    /// <summary>
    /// The level penalty (the wiki's Experience page): monsters within a safe zone of 3 + level / 16 levels give full
    /// experience; beyond it the experience is scaled by ((L + 5) / (L + 5 + d^2.5))^1.5, d the levels past the safe
    /// zone (L the player's level), at least 0.01. From level 95 another 1 / (1 + 0.1 * (L - 94)) applies, even in the
    /// safe zone. Monsters above level 70 use <see cref="EffectiveMonsterLevel"/> for d.
    /// </summary>
    public static double LevelPenalty(int playerLevel, int monsterLevel)
    {
        double effectiveMonsterLevel = EffectiveMonsterLevel(monsterLevel);
        int safeZone = 3 + playerLevel / 16;
        double d = Math.Max(Math.Abs(playerLevel - effectiveMonsterLevel) - safeZone, 0);
        double l = playerLevel + 5;
        double penalty = Math.Pow(l / (l + Math.Pow(d, 2.5)), 1.5);
        if (playerLevel >= 95) penalty /= 1 + 0.1 * (playerLevel - 94);
        double code = Math.Max(0.01, penalty);
        return LevelPenaltyFormula is { } f ? f(playerLevel, effectiveMonsterLevel, code) : code;
    }

    /// <summary>
    /// How much more experience a monster of this rarity gives than a normal one, from the hidden rarity mods in the
    /// client's Mods table (<c>monster_slain_experience_+%</c>): magic 250% (×3.5), rare 750% (×8.5), unique 450% (×5.5).
    /// </summary>
    public static double RarityMultiplier(MonsterRarity rarity)
    {
        double code = rarity switch
        {
            MonsterRarity.Magic => 3.5,
            MonsterRarity.Rare => 8.5,
            MonsterRarity.Unique => 5.5,
            _ => 1,
        };
        return RarityMultiplierFormula is { } f ? f((int)rarity, code) : code;
    }

    /// <summary>
    /// The party's share for one player (the wiki's Experience page): a monster's experience is multiplied by the
    /// party size and split by (level + 10)^2.71, capped at the player's solo experience, so min{1, N * weight / Σ weights}.
    /// </summary>
    public static double ComputePartyShare(int count, int level, double totalWeight)
    {
        double code = totalWeight <= 0 ? 1 : Math.Min(1, count * Math.Pow(level + 10, 2.71) / totalWeight);
        return PartyShareFormula is { } f ? f(count, level, totalWeight, code) : code;
    }

    public static double PartyMultiplier(IReadOnlyList<int> levels, int index)
    {
        if (levels.Count <= 1) return 1;
        double total = 0;
        foreach (int level in levels) total += Math.Pow(level + 10, 2.71);
        return ComputePartyShare(levels.Count, levels[index], total);
    }

    public static uint ComputeMonsterExperience(int baseExperience, int multiplierPercent, double rarityMultiplier,
        double penalty, double partyMultiplier, double experienceMultiplier)
    {
        uint code = (baseExperience <= 0 || multiplierPercent <= 0 || experienceMultiplier <= 0) ? 0
            : (uint)Math.Max(1, Math.Round(baseExperience * (multiplierPercent / 100.0) * rarityMultiplier
                * penalty * partyMultiplier * experienceMultiplier));
        return MonsterExperienceFormula is { } f
            ? f(baseExperience, multiplierPercent, rarityMultiplier, penalty, partyMultiplier, experienceMultiplier, code) : code;
    }

    public static uint MonsterExperience(int baseExperience, int multiplierPercent, MonsterRarity rarity, int playerLevel,
        int monsterLevel, bool levelPenalty = true, double partyMultiplier = 1) =>
        ComputeMonsterExperience(baseExperience, multiplierPercent, RarityMultiplier(rarity),
            levelPenalty ? LevelPenalty(playerLevel, monsterLevel) : 1, partyMultiplier, ExperienceMultiplier);

    /// <summary>The level an amount of experience reaches: the highest level whose start (<paramref name="levelStarts"/>,
    /// index = level − 1, ExperienceLevels.dat) is at most it.</summary>
    public static int LevelFor(uint experience, IReadOnlyList<uint> levelStarts)
    {
        int level = 1;
        for (int i = 1; i < levelStarts.Count && i < MaxLevel; i++)
            if (levelStarts[i] <= experience) level = i + 1;
            else break;
        return level;
    }

    /// <summary>Adds experience, capped at the start of the last level (no experience is gained at level 100).</summary>
    public static uint AddExperience(uint experience, uint gain, IReadOnlyList<uint> levelStarts)
    {
        uint cap = levelStarts.Count == 0 ? uint.MaxValue : levelStarts[Math.Min(levelStarts.Count, MaxLevel) - 1];
        return (uint)Math.Min(cap, (ulong)experience + gain);
    }

    static int _passivePointsPerLevel = 1;

    /// <summary>Passive skill points granted per level after the first. The Gateway sets it from the system settings;
    /// the default is 1, the live game's value.</summary>
    public static int PassivePointsPerLevel
    {
        get => Volatile.Read(ref _passivePointsPerLevel);
        set => Volatile.Write(ref _passivePointsPerLevel, Math.Clamp(value, 1, 100));
    }

    /// <summary>Passive skill points from the character's level: <see cref="PassivePointsPerLevel"/> per level after the
    /// first (quests are not implemented, so they give none).</summary>
    public static int PassivePoints(int level) => PassivePoints(level, PassivePointsPerLevel);

    /// <summary>The same calculation with an explicit per-level value, for tests and for callers that already resolved
    /// the setting.</summary>
    public static int PassivePoints(int level, int pointsPerLevel)
    {
        int maxLevel = MaxLevel;
        int code = Math.Max(0, Math.Clamp(level, 1, maxLevel) - 1) * Math.Max(0, pointsPerLevel);
        return PassivePointsFormula is { } f ? f(level, maxLevel, pointsPerLevel, code) : code;
    }
}
