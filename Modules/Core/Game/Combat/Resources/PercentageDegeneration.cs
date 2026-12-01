using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    public static double PercentageDegenerationPerMinute(IReadOnlyDictionary<uint, int> stats,
        DamageType type, double maximumLife, double maximumEnergyShield) => type switch
    {
        DamageType.Physical => maximumLife * stats.GetValueOrDefault(Stat.BasePhysicalDamagePctOfMaximumLifeTakenPerMinute) / 100d
            + maximumEnergyShield * stats.GetValueOrDefault(Stat.BasePhysicalDamagePctOfMaximumEnergyShieldTakenPerMinute) / 100d,
        DamageType.Fire => (maximumLife + maximumEnergyShield)
            * stats.GetValueOrDefault(Stat.BaseFireDamagePctOfMaximumLifePlusMaximumESTakenPerMinute) / 100d,
        _ => 0,
    };
}
