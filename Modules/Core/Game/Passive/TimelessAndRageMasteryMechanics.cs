using System.Numerics;

/// <summary>
/// Rage Mastery 4 (<see cref="Stat.WarcryGrantXRagePer5Power"/>) and Timeless Jewel keystones
/// Second Sight (<see cref="Stat.KeystoneBlindMonk"/>) and Chainbreaker (<see cref="Stat.KeystoneFocusedRage"/>).
/// Pure, zero-allocation helpers wired into <c>Warcries.cs</c>, <c>KeystoneRecovery.cs</c>,
/// <c>CriticalChanceFinal.cs</c>, <c>GemSupports.Rules.cs</c>, and <c>RageStats.cs</c>.
/// </summary>
public static class TimelessAndRageMasteryMechanics
{
    public const int WarcryMasteryRageCap = 5;
    public const int SecondSightMeleeCritMorePct = 25;

    /// <summary>Rage Mastery 4: "Warcries grant {0} Rage per 5 Enemy Power, up to 5".</summary>
    public static int WarcryMasteryRageGrant(int power, Func<uint, int> get)
    {
        int per5 = get(Stat.WarcryGrantXRagePer5Power);
        if (per5 <= 0 || power < 5) return 0;
        return (int)Math.Min(WarcryMasteryRageCap, (long)(power / 5) * per5);
    }

    public static bool IsSecondSightCritInput(uint stat) =>
        stat is Stat.KeystoneBlindMonk or Stat.KeystoneBlindMonkMeleeCriticalStrikeChancePlusPctFinal;

    public static int SecondSightMeleeCritMore(bool melee, Func<uint, int> player, Func<uint, int>? skill = null)
    {
        if (!melee) return 0;
        long explicitMore = (long)player(Stat.KeystoneBlindMonkMeleeCriticalStrikeChancePlusPctFinal)
            + (skill?.Invoke(Stat.KeystoneBlindMonkMeleeCriticalStrikeChancePlusPctFinal) ?? 0);
        if (explicitMore != 0) return ActorScale.Saturate(explicitMore);
        return player(Stat.KeystoneBlindMonk) != 0 ? SecondSightMeleeCritMorePct : 0;
    }

    public static int ApplySecondSightMeleeCritChance(int perMyriad, bool melee, Func<uint, int> player, Func<uint, int>? skill = null)
    {
        if (perMyriad <= 0) return 0;
        int more = SecondSightMeleeCritMore(melee, player, skill);
        if (more == 0) return Math.Min(10_000, perMyriad);
        BigInteger numerator = (BigInteger)perMyriad * BigInteger.Max(0, 100L + more);
        return (int)BigInteger.Min(10_000, (numerator + 50) / 100);
    }

    public static void ApplyTimelessKeystoneStats(Dictionary<uint, int> stats, double manaDerivedRagePerMinute = 0)
    {
        if (stats.GetValueOrDefault(Stat.KeystoneBlindMonk) != 0)
        {
            stats[Stat.ShouldBeBlindFromKeystone] = 1;
            stats.TryAdd(Stat.KeystoneBlindMonkMeleeCriticalStrikeChancePlusPctFinal, SecondSightMeleeCritMorePct);
        }

        if (stats.GetValueOrDefault(Stat.KeystoneFocusedRage) != 0)
        {
            int baseRagePerMinute = stats.GetValueOrDefault(Stat.BaseRageRegenerationPerMinute);
            int manaRegenRatePct = ChainbreakerRageRegenRatePlusPct(stats.GetValueOrDefault);
            int scaledBaseRagePerMinute = ChainbreakerScaledBaseRageRegenerationPerMinute(stats.GetValueOrDefault);

            stats[Stat.TotalBaseRageRegenerationRatePerMinute] = baseRagePerMinute;
            stats[Stat.VirtualRageRegenerationRatePlusPct] = manaRegenRatePct;
            double totalPerMinute = Math.Max(0, scaledBaseRagePerMinute) + Math.Max(0, manaDerivedRagePerMinute);
            stats[Stat.VirtualRageRegenerationRatePerMinute] = (int)Math.Clamp(
                Math.Floor(totalPerMinute + 1e-9), 0, int.MaxValue);
        }
    }

    public static int ChainbreakerRageRegenRatePlusPct(Func<uint, int> get)
    {
        if (get(Stat.KeystoneFocusedRage) == 0) return 0;
        return ActorScale.Saturate((long)get(Stat.ManaRegenerationRatePlusPct) + get(Stat.CombinedManaRegenerationRatePlusPct));
    }

    public static int ChainbreakerScaledBaseRageRegenerationPerMinute(Func<uint, int> get)
    {
        int basePerMinute = get(Stat.BaseRageRegenerationPerMinute);
        if (basePerMinute <= 0 || get(Stat.KeystoneFocusedRage) == 0) return basePerMinute;
        int ratePct = ChainbreakerRageRegenRatePlusPct(get);
        double scaled = basePerMinute * Math.Max(0d, 1d + ratePct / 100d);
        return (int)Math.Clamp(Math.Floor(scaled + 1e-9), 0, int.MaxValue);
    }
}

public static partial class Game
{
    internal static bool GrantWarcryMasteryRageLocked(Player player, (int X, int Y) at, int radius, double now,
        string effectId, IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.WarcryGrantXRagePer5Power) <= 0
            || player.RageRetired || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0)
            return false;
        int power = WarcryPowerAt(player, at, radius, now, effectId, stats, 0, 0);
        int rage = TimelessAndRageMasteryMechanics.WarcryMasteryRageGrant(power, stats.GetValueOrDefault);
        if (rage <= 0) return false;
        int Get(uint key) => RageStat(stats, key);
        return player.Rage.Gain(rage, now, RageStats.Inputs(player, Get), Get(Stat.HasSoulGainPrevention) != 0);
    }
}
