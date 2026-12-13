/// <summary>
/// Rage Mastery 4 (<see cref="Stat.WarcryGrantXRagePer5Power"/>) and the Timeless Jewel keystone
/// Second Sight (<see cref="Stat.KeystoneBlindMonk"/>) melee critical strike multiplier.
/// </summary>
public static class TimelessAndRageMasteryMechanics
{
    static readonly string[] WarcryRageInputs = ["power", "per_5"];
    public const int WarcryMasteryRageCap = 5;
    public const int SecondSightMeleeCritMorePct = 25;

    /// <summary>Rage Mastery 4: "Warcries grant {0} Rage per 5 Enemy Power, up to 5".</summary>
    public static int WarcryMasteryRageGrant(int power, Func<uint, int> get)
    {
        int per5 = get(Stat.WarcryGrantXRagePer5Power);
        if (per5 <= 0 || power < 5) return 0;
        long raw = (long)(power / 5) * per5;
        return !Quantities.HasOverrides ? (int)Math.Min(WarcryMasteryRageCap, raw)
            : (int)Math.Clamp(Quantities.Of("wave12_warcry_rage_from_power", raw, WarcryRageInputs,
                [power, per5]), 0, WarcryMasteryRageCap);
    }

    /// <summary>"25% more Melee Critical Strike Chance while Blinded": the keystone's self-Blind is cleared by Cannot be Blinded.</summary>
    public static int ApplySecondSightMeleeCritChance(int perMyriad, bool melee, Func<uint, int> player)
    {
        if (perMyriad <= 0) return 0;
        if (!melee || player(Stat.KeystoneBlindMonk) == 0 || player(Stat.CannotBeBlinded) != 0)
            return Math.Min(10_000, perMyriad);
        return (int)Math.Min(10_000, ((long)perMyriad * (100 + SecondSightMeleeCritMorePct) + 50) / 100);
    }
}

public static partial class Game
{
    internal static void GrantWarcryMasteryRageLocked(Player player, (int X, int Y) at, int radius, double now,
        string effectId, IReadOnlyDictionary<uint, int> stats)
    {
        if ((stats.GetValueOrDefault(Stat.WarcryGrantXRagePer5Power) <= 0
                && stats.GetValueOrDefault(Stat.BerserkerWarcryGrantXRagePer5PowerWhileLessThan25Rage) <= 0)
            || player.RageRetired || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0)
            return;
        GainWarcryMasteryRage(player, now, stats,
            // Enemy Power only: Rallying Cry's id would also count allied minions.
            WarcryPowerAt(player, at, radius, now, effectId == "RallyingCry" ? "" : effectId, stats, 0, 0));
    }

    // Separate so the stat getter closure is only allocated once the mastery is allocated.
    static void GainWarcryMasteryRage(Player player, double now, IReadOnlyDictionary<uint, int> stats, int power)
    {
        int Get(uint key) => RageStat(stats, key);
        var rageInputs = RageStats.Inputs(player, Get);
        int currentRage = player.Rage.Read(now, rageInputs).Current;
        int rage = ActorScale.Saturate((long)TimelessAndRageMasteryMechanics.WarcryMasteryRageGrant(power, Get)
            + BerserkerWarcryRageGrant(power, currentRage, Get));
        if (rage > 0) player.Rage.Gain(rage, now, rageInputs, Get(Stat.HasSoulGainPrevention) != 0);
    }
}
