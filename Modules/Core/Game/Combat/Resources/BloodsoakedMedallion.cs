public static partial class Game
{
    sealed record EquipmentRotation(GameArea Area, int Epoch, double Started)
    {
        public bool Current(Player player) =>
            Epoch == player.ProjectileEpoch && ReferenceEquals(Area, player.Area);

        public double Elapsed(double now) => Math.Max(0, now - Started);

        public bool PeriodActiveAt(double now, double interval, double duration)
        {
            double elapsed = Elapsed(now);
            return elapsed >= interval && elapsed % interval < duration;
        }

        public bool PeriodActive(Player player, double interval, double duration)
        {
            double now = ResourceEffectsTime(player);
            double within = Elapsed(now) % interval;
            bool active = PeriodActiveAt(now, interval, duration);
            StatsChangeAt(now + (active ? duration : interval) - within, () => ResourceEffectsTime(player));
            return active;
        }
    }

    static readonly RuleTable<Player, EquipmentRotation> BloodsoakedCycles = new();

    static void ReconcileBloodsoakedMedallion(Player player, IReadOnlyDictionary<uint, int> sources)
        => ReconcileEquipmentRotation(player, sources, Stat.UniqueRecoverPctMaximumLifeOnXAltenator, BloodsoakedCycles);

    static EquipmentRotation? ReconcileEquipmentRotation(Player player, IReadOnlyDictionary<uint, int> sources,
        uint source, RuleTable<Player, EquipmentRotation> rotations)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || sources.GetValueOrDefault(source) == 0)
        {
            rotations.Remove(player);
            return null;
        }
        if (rotations.TryGetValue(player, out var active) && active.Current(player)) return active;
        active = new(player.Area, player.ProjectileEpoch, ResourceEffectsTime(player));
        rotations.AddOrUpdate(player, active);
        return active;
    }

    static int BloodsoakedRecoveryPct(Player player, bool attackHit)
    {
        if (!BloodsoakedCycles.TryGetValue(player, out var active) || !active.Current(player)) return 0;
        double withinCycle = active.Elapsed(ResourceEffectsTime(player)) % 10;
        // BuffTemplates[531] specifies 2% on attack hits and 5% on kills, alternating every five seconds.
        return attackHit ? withinCycle < 5 ? 2 : 0 : withinCycle >= 5 ? 5 : 0;
    }
}
