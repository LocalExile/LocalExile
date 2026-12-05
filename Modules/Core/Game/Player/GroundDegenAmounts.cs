using GameServer.Core.World;

public static partial class Game
{
    static double GroundDegenAmounts(Player player, double groundSeconds, ref double elementalSeconds, Func<uint, int> incomingStat,
        bool healsChaos, bool observe, Span<double> amounts, out double chaosHealing)
    {
        if (observe) player.Degens.GetTypedRates(amounts);
        double chaos = player.Degens.Other * groundSeconds;
        chaosHealing = healsChaos ? chaos : 0;
        if (healsChaos) amounts[(int)DamageType.Chaos] = 0;
        return chaos - chaosHealing;
    }
}
