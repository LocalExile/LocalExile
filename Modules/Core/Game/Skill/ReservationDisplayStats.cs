// The Reservation column of a skill's tooltip. The client reads the skill's own final reservation stats and network
// stats run no calculators, so a reservation skill sent without them showed no Reservation at all. They are the
// reservation the server applies (AuraCatalog.Required): the skill's GEPL reservation after its supports
// (SupportedReservationCost), divided by its own and the character's reservation efficiency, the percent rounded to
// hundredths of a percent as PoB rounds it.
public static partial class Game
{
    static void AddReservationDisplayStats(Player player, ushort skillId, IDictionary<uint, int> stats)
    {
        if (SupportedReservationCost(player, skillId) is not { } cost) return;
        var (reservesLife, efficiency) = ReservationContext(player, skillId);
        bool explicitLife = cost.LifeFlat != 0 || cost.LifePercent != 0;
        int manaFlat = cost.ManaFlat, manaPercent = cost.ManaPercent, lifeFlat = cost.LifeFlat, lifePercent = cost.LifePercent;
        if (reservesLife && !explicitLife) (lifeFlat, lifePercent, manaFlat, manaPercent) = (manaFlat, manaPercent, 0, 0);
        var pools = player.Pools;
        double Efficiency(int global, bool fixedCost) =>
            fixedCost ? 1 : Math.Max(-99L, (long)global + efficiency) / 100.0 + 1;
        double manaEfficiency = Efficiency(pools.ManaReservationEfficiencyPct, cost.FixedMana);
        double lifeEfficiency = Efficiency(pools.LifeReservationEfficiencyPct, cost.FixedLife);
        static int Flat(int flat, double efficiency) => (int)Math.Round(flat / efficiency, MidpointRounding.AwayFromZero);
        static int Permyriad(int permyriad, double efficiency) =>
            (int)Math.Round(Math.Round(permyriad / 100.0 / efficiency, 2, MidpointRounding.AwayFromZero) * 100);
        void Put(uint key, int value)
        {
            if (value > 0) stats[key] = value;
            else stats.Remove(key);
        }
        Put(Stat.ManaReservation, Flat(manaFlat, manaEfficiency));
        Put(Stat.ManaReservationPermyriad, Permyriad(manaPercent, manaEfficiency));
        Put(Stat.LifeReservation, Flat(lifeFlat, lifeEfficiency));
        Put(Stat.LifeReservationPermyriad, Permyriad(lifePercent, lifeEfficiency));
    }
}
