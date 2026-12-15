/// <summary>Flat maximum mana from complete groups of final Strength, before ordinary mana increases.</summary>
public static class StrengthMana
{
    // 3.29.3b Stats.dat row 4992, client key 4993; Mental Conditioning graph node 38080 grants 8.
    public const uint PerFourStrength = Stat.XManaPer4Strength;

    static readonly string[] FlatInputs = ["str", "per_4_str"];
    static readonly string[] MaximumInputs = ["flat_mana", "str", "per_4_str", "inc_pct"];

    public static long Flat(int finalStrength, int perFourStrength)
    {
        long code = Math.Max(0, finalStrength) / 4 * (long)perFourStrength;
        return !Quantities.HasOverrides ? code : (long)Math.Clamp(Quantities.Of("strength_mana_flat", code, FlatInputs, [finalStrength, perFourStrength]), long.MinValue, long.MaxValue);
    }

    public static uint Maximum(long ordinaryFlatMana, int finalStrength, int perFourStrength, int increasedManaPct) =>
        Maximum(ordinaryFlatMana, finalStrength, perFourStrength, increasedManaPct, 1m);

    internal static uint Maximum(long ordinaryFlatMana, int finalStrength, int perFourStrength, int increasedManaPct,
        decimal moreFactor)
    {
        // Keep signed cancellation before clamping; a negative flat total and a negative multiplier cannot
        // resurrect mana. Decimal avoids overflow in the increase, and truncation keeps the existing mana rounding.
        // Native maximum_mana and the existing reservation/damage consumers use signed int values.
        decimal flat = Math.Max(0m, ordinaryFlatMana + (decimal)Flat(finalStrength, perFourStrength));
        uint code = (uint)Math.Clamp(flat * Math.Max(0m, 100m + increasedManaPct) / 100m * moreFactor, 0m, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (uint)Math.Clamp(Quantities.Of("strength_mana_maximum", code, MaximumInputs, [ordinaryFlatMana, finalStrength, perFourStrength, increasedManaPct]), 0m, int.MaxValue);
    }
}
