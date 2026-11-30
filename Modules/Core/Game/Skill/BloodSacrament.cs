public static partial class Game
{
    const string BloodSacramentEffect = "BloodSacramentUnique";
    // The client skill row omits the base radius. Path of Building's skill definition supplies five grid cells.
    const int BloodSacramentBaseRadius = 5;

    sealed class BloodSacramentReservation
    {
        public int Stages, Reserved;
        public uint MaximumLife, Withheld;
    }

    static int BloodSacramentRequired(Player player, ushort skill, int stages)
    {
        if (SupportedReservationCost(player, skill) is not { } cost) return 0;
        long efficiency = Math.Max(1, 100L + player.Pools.LifeReservationEfficiencyPct + ReservationContext(player, skill).Efficiency);
        long flatPerStage = (100L * cost.LifeFlat + efficiency / 2) / efficiency;
        long percentPerStage = (100L * cost.LifePercent + efficiency / 2) / efficiency;
        double percentageLife = player.Pools.Life * (double)percentPerStage * stages / 10_000;
        return ActorScale.Saturate(stages * flatPerStage + (long)Math.Ceiling(percentageLife));
    }

    static bool CanStartBloodSacrament(Player player, ushort skill)
    {
        int required = BloodSacramentRequired(player, skill, 1);
        return required > 0 && required < LifeCap(player) && required < player.PlayerLife;
    }

    static bool TryReserveBloodSacramentStage(Player player, ushort skill, BloodSacramentReservation reservation)
    {
        int required = BloodSacramentRequired(player, skill, reservation.Stages + 1);
        int extra = required - reservation.Reserved;
        uint cap = LifeCap(player);
        uint before = player.PlayerLife;
        if (required == 0 || extra < 0 || extra >= cap || extra >= before) return false;

        reservation.Stages++;
        reservation.Reserved = required;
        reservation.MaximumLife = player.Pools.Life;
        player.TemporarySkillLifeReserved = required;
        _ = LifeReservationOf(player);
        reservation.Withheld += before - player.PlayerLife;
        player.Frames.Area?.Life.ChangedLife(player);
        return true;
    }

    static void ClearBloodSacramentReservation(Player player, BloodSacramentReservation reservation)
    {
        if (player.TemporarySkillLifeReserved == 0) return;
        player.TemporarySkillLifeReserved = 0;
        if (player.PlayerLife > 0)
        {
            uint cap = LifeCap(player);
            // Return only the life that the temporary cap withheld. Damage taken during the hold still counts.
            player.PlayerLife = (uint)Math.Min(cap, (long)player.PlayerLife + reservation.Withheld);
        }
        player.Frames.Area?.Life.ChangedLife(player);
    }

    static (int Radius, double HitMore, double AilmentMore) BloodSacramentRelease(
        IReadOnlyDictionary<uint, int> stats, int reserved, uint maximum)
    {
        int radius = BloodSacramentBaseRadius + (int)((long)reserved
            * stats.GetValueOrDefault(Stat.FlameblastHundredTimesRadiusPlusPer1PctLifeReserved) / Math.Max(1, maximum));
        int tens = reserved / 10;
        double hit = 1 + tens * (stats.GetValueOrDefault(Stat.FlameblastDamagePlusPctFinalPer10LifeReserved) / 100d);
        double ailments = 1 + tens * (stats.GetValueOrDefault(Stat.FlameblastAilmentDamagePlusPctFinalPer10LifeReserved) / 100d);
        return (radius, hit, ailments);
    }
}
