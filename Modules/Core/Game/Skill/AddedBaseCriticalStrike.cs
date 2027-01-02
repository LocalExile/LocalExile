

/// <summary>Ordinary added base critical chance, in permyriad. Actor and selected-skill BASE sources join the
/// completed intrinsic base before INC (pinned PoB CalcOffence.lua3102-3107). Published final chances are not inputs.</summary>
public static class AddedBaseCriticalStrike
{
    public const uint Generic = Stat.AdditionalBaseCriticalStrikeChance;
    public const uint Attack = Stat.AttackAdditionalCriticalStrikeChancePermyriad;
    public const uint Spell = Stat.SpellAdditionalCriticalStrikeChancePermyriad;

    public static int Chance(int intrinsic, long increasedPct, bool spell, Func<uint, int> player,
        Func<uint, int>? skill = null) =>
        Chance(intrinsic, increasedPct, spell, player, skill, 0);

    internal static int Chance(int intrinsic, long increasedPct, bool spell, Func<uint, int> player,
        Func<uint, int>? skill, int meleeMore, int extraBaseCrit = 0)
    {
        uint typed = spell ? Spell : Attack;
        long basis = (long)intrinsic + extraBaseCrit + player(Generic) + player(typed)
            + (skill?.Invoke(Generic) ?? 0) + (skill?.Invoke(typed) ?? 0);
        return CriticalChanceFinal.Project(basis, increasedPct, player, skill, spell, meleeMore);
    }

    static readonly string[] LocalWeaponInputs = ["intrinsic", "local_base", "local_inc", "fixed_hundred"];

    /// <summary>PoB Item.lua2325: native weapon base plus local BASE, then local INC, rounded to permyriad.
    /// Actor/skill additions and global INC are applied later. This step has no global critical-chance cap.</summary>
    public static int LocalWeaponChance(int intrinsic, int localBase, int localIncrease, bool fixedAtHundred = false)
    {
        int code = fixedAtHundred ? 10000
            : (int)Math.Clamp(decimal.Round(((long)intrinsic + localBase) * (100m + localIncrease) / 100m,
                0, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("added_base_crit_local_weapon", code, LocalWeaponInputs,
                [intrinsic, localBase, localIncrease, fixedAtHundred ? 1 : 0]), int.MinValue, int.MaxValue);
    }
}
