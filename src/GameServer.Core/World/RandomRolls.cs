namespace GameServer.Core.World;

/// <summary>Signed extra rolls: positive keeps the highest damage roll, negative the lowest. A chance roll has the
/// opposite preference because a lower random number succeeds. Opposing luck sources cancel before calling this.</summary>
public static class RandomRolls
{
    public static int LuckRolls(int combinedLuck, bool extreme) => Math.Sign(combinedLuck) * (extreme ? 2 : 1);

    public static int ChanceRoll(Random random, int scale, int extraRolls)
    {
        int result = random.Next(scale);
        for (int i = 0; i < Math.Abs(Math.Clamp(extraRolls, -2, 2)); i++)
        {
            int next = random.Next(scale);
            result = extraRolls > 0 ? Math.Min(result, next) : Math.Max(result, next);
        }
        return result;
    }

    public static double EffectiveChance(double chance, int extraRolls) => extraRolls switch
    {
        1 => 1 - (1 - chance) * (1 - chance),
        -1 => chance * chance,
        2 => 1 - (1 - chance) * (1 - chance) * (1 - chance),
        -2 => chance * chance * chance,
        _ => chance,
    };

    public static int Next(Random random, int minInclusive, int maxExclusive, int extraRolls = 0)
    {
        int result = random.Next(minInclusive, maxExclusive);
        for (int i = 0, count = Math.Abs(Math.Clamp(extraRolls, -2, 2)); i < count; i++)
        {
            int next = random.Next(minInclusive, maxExclusive);
            result = extraRolls > 0 ? Math.Max(result, next) : Math.Min(result, next);
        }
        return result;
    }

    /// <summary>Roll a chance in percent (scale 100) or permyriad (scale 10000). Lucky chance means that any of its
    /// rolls can succeed; unlucky means that all of them must succeed.</summary>
    public static bool Chance(int chance, int scale, Random random, int extraRolls = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        if (chance <= 0) return false;
        if (chance >= scale) return true;
        bool result = random.Next(0, scale) < chance;
        for (long i = 0, count = Math.Abs((long)Math.Clamp(extraRolls, -1, 1)); i < count; i++)
        {
            bool next = random.Next(0, scale) < chance;
            result = extraRolls > 0 ? result || next : result && next;
        }
        return result;
    }
}
