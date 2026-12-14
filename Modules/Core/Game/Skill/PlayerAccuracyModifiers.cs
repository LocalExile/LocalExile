using System.Numerics;
using GameServer.Core;

public static class PlayerAccuracyModifiers
{
    public const uint BootsMore = Stat.BootsImplicitAccuracyRatingPlusPctFinal;

    // Keep flat, increased and more inputs unrounded until the final rating is published or used.
    public static int Calculate(long basis, long increased, int morePct, int blindLess = 0, int areaMorePct = 0) =>
        Calculate(basis, increased, morePct, blindLess, areaMorePct, weaponMorePct: 0);

    public static int Calculate(long basis, long increased, int morePct, int blindLess,
        int areaMorePct, int weaponMorePct, int chargeMorePct = 0) =>
        Calculate(basis, increased, morePct, blindLess, areaMorePct, weaponMorePct, chargeMorePct, globalMorePct: 0);

    public static int Calculate(long basis, long increased, int morePct, int blindLess,
        int areaMorePct, int weaponMorePct, int chargeMorePct, int globalMorePct)
    {
        var scaled = BigInteger.Max(0, basis) * BigInteger.Max(0, (BigInteger)100 + increased)
            * Math.Max(0L, 100L + morePct) * Math.Max(0L, 100L - blindLess);
        long denominator = 1_000_000;
        if (areaMorePct != 0)
        {
            scaled *= Math.Max(0L, 100L + areaMorePct);
            denominator *= 100;
        }
        if (weaponMorePct != 0)
        {
            scaled *= Math.Max(0L, 100L + weaponMorePct);
            denominator *= 100;
        }
        if (chargeMorePct != 0)
        {
            scaled *= Math.Max(0L, 100L + chargeMorePct);
            denominator *= 100;
        }
        if (globalMorePct != 0)
        {
            scaled *= Math.Max(0L, 100L + globalMorePct);
            denominator *= 100;
        }
        return (int)BigInteger.Min(int.MaxValue, scaled / denominator);
    }

    public static int Unselected(CharacterStats.Pools pools, int morePct, int blindLess) => blindLess == 0
        ? pools.Accuracy : Calculate(pools.AccuracyBase, pools.AccuracyPct, morePct, blindLess,
            pools.AccuracyAreaMorePct, pools.AccuracyWeaponMorePct, pools.AccuracyChargeMorePct, pools.AccuracyGlobalMorePct);

    public static int Selected(CharacterStats.Pools pools, WeaponProfile weapon, Func<uint, long> own,
        int morePct, long localDifference = 0, int blindLess = 0,
        long weaponFlatDifference = 0, long weaponIncreaseDifference = 0)
    {
        long flat = AccuracyRating.Flat(weapon, own, includeLocal: false) + weaponFlatDifference;
        long increased = AccuracyRating.Increased(weapon, own) + weaponIncreaseDifference;
        return localDifference == 0 && flat == 0 && increased == 0 && blindLess == 0 ? pools.Accuracy
            : Calculate(pools.AccuracyBase + localDifference + flat, pools.AccuracyPct + increased, morePct, blindLess,
                pools.AccuracyAreaMorePct, pools.AccuracyWeaponMorePct, pools.AccuracyChargeMorePct, pools.AccuracyGlobalMorePct);
    }
}

public static partial class Game
{
    static bool UsesShieldAccuracy(SkillCatalog skills, int effect) =>
        effect >= 0 && skills.IsAttack(effect) && skills.RequiresShield(effect);

    // Pools already include main-hand local accuracy. An off-hand attack replaces it with that hand's
    // contribution, which is zero for a shield.
    public static int WeaponAccuracyFor(Player player, SkillCatalog.Unarmed? weapon,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own = null) =>
        WeaponAccuracyFor(player, weapon, playerStats, own, effect: -1);

    static bool IsDualStrike(string? id) => id is "DualStrike" or "DualStrikeAltX" or "DualStrikeAltY" or "DualStrikeRoyale";

    static int WeaponAccuracyFor(Player player, SkillCatalog.Unarmed? weapon,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own, int effect, long extraIncreased = 0,
        bool blind = true)
    {
        var weapons = WeaponProfileFor(player, activeSet: true);
        int jewel = playerStats.GetValueOrDefault(Stat.DualStrikeAccuracyRatingPlusPctWhileWieldingSword);
        if (jewel != 0 && (!weapons.Sword || effect < 0
            || !IsDualStrike(SkillsFor(player).EffectId(effect))))
            jewel = 0;
        long Own(uint key) => (own?.GetValueOrDefault(key) ?? 0L) + (key == Stat.AccuracyRatingPlusPct ? jewel + extraIncreased : 0);
        var local = weapon?.LocalSources;
        long localDifference = 0;
        if (local is not null || UsesShieldAccuracy(SkillsFor(player), effect))
            localDifference = (local?.GetValueOrDefault(Stat.LocalAccuracyRating) ?? 0L)
                - (MainHandLocalSources(player)?.GetValueOrDefault(Stat.LocalAccuracyRating) ?? 0);
        // Sword Mastery: "Off Hand Accuracy is equal to Main Hand Accuracy while wielding a Sword".
        bool offHandMatchesMain = local is not null && weapons.DualWield && weapons.Sword
            && playerStats.GetValueOrDefault(Stat.OffHandAccuracyEqualToMainHandAccuracyWhileWieldingSword) != 0;
        if (offHandMatchesMain)
            localDifference = 0;
        var selected = UsesShieldAccuracy(SkillsFor(player), effect) ? weapons
            : AttackWeaponProfile(weapons, offHandMatchesMain ? WeaponFor(player) : weapon ?? WeaponFor(player));
        long Raw(uint key) => playerStats.GetValueOrDefault(key);
        long flat = selected == weapons ? 0 : AccuracyRating.Flat(selected, Raw, includeLocal: false) - AccuracyRating.Flat(weapons, Raw, includeLocal: false);
        long increased = selected == weapons ? 0 : AccuracyRating.Increased(selected, Raw) - AccuracyRating.Increased(weapons, Raw);
        return PlayerAccuracyModifiers.Selected(player.Pools, selected, Own,
            GolemStat(playerStats, Stat.BootsImplicitAccuracyRatingPlusPctFinal), localDifference,
            blind ? PlayerBlindPenalty(player, playerStats) : 0, flat, increased);
    }

    /// <summary>Undeniable's "{0}% increased Attack Speed per 150 Accuracy Rating" (attack_speed_+%_per_200_accuracy_rating)
    /// with this hand's weapon and this skill's own accuracy (<paramref name="own"/>): the increase beyond what the pools
    /// already counted from the character's accuracy (both without Blind). Zero without the stat: the caller's player
    /// stats are read, so the check costs one lookup.</summary>
    internal static int AccuracyAttackSpeedDelta(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SkillCatalog.Unarmed? weapon, IReadOnlyDictionary<uint, int>? own, int effect)
    {
        if (playerStats.GetValueOrDefault(Stat.AttackSpeedPlusPctPer200AccuracyRating) is not (not 0 and var per150)) return 0;
        int rating = WeaponAccuracyFor(player, weapon, playerStats, own, effect, blind: false);
        return ActorScale.Saturate(((long)rating / 150 - player.Pools.Accuracy / 150) * per150);
    }
}
