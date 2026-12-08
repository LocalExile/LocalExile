using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort DivineChargeBuffRow = 34, DivinityBuffRow = 1292;
    const int DivinityElementalMore = 75, DivinityElementalTaken = -25;
    const double DivineChargeInterval = 1;
    static readonly RuleTable<Player, DivineChargeWindow> DivineCharges = new();

    sealed class DivineChargeWindow
    {
        public GameArea? Area;
        public int Held;
        public double NextCharge;
        public double DivinityUntil;
    }

    static void GainDivineChargeOnHitLocked(Player player, SpawnedMonster target, double now,
        IReadOnlyDictionary<uint, int>? stats)
    {
        if (!target.Hostile || target.Invulnerable || target.EntranceGrace || player.PlayerLife == 0
            || player.Closed || player.LeavingArea || player.Reservations.Secondary) return;
        stats ??= StatSourceValues(player);
        int cap = Math.Clamp(stats.GetValueOrDefault(Stat.MaximumDivineCharges), 0, ushort.MaxValue);
        int chance = stats.GetValueOrDefault(Stat.GainDivineChargeOnHitPct);
        if (cap == 0 || chance <= 0 || stats.GetValueOrDefault(Stat.CannotGainDivineCharges) != 0) return;

        if (DivineCharges.TryGetValue(player, out var current) && !ReferenceEquals(current.Area, player.Area))
            ClearDivineCharges(player);
        var state = DivineCharges.GetOrCreateValue(player);
        if (now < state.DivinityUntil || now < state.NextCharge || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        state.Area = player.Area;
        state.NextCharge = now + DivineChargeInterval;
        state.Held = Math.Min(cap, state.Held + 1);
        int milliseconds = stats.GetValueOrDefault(Stat.GainDivinityMsWhenReachingMaximumDivineCharges);
        if (state.Held == cap && milliseconds > 0)
        {
            double seconds = milliseconds / 1000d;
            state.Held = 0;
            state.DivinityUntil = now + seconds;
            player.Area.Buffs.Clear(player.Id, DivineChargeBuffRow, player.Id);
            player.Area.Buffs.Set(player.Id, BuffRows.Spec(DivinityBuffRow, player.Id,
                new Dictionary<uint, int>
                {
                    [Stat.DivinityElementalDamagePlusPctFinal] = DivinityElementalMore,
                    [Stat.DivinityElementalDamageTakenPlusPctFinal] = DivinityElementalTaken,
                    [Stat.CannotGainDivineCharges] = 1,
                    [Stat.ImmuneToCurses] = 1,
                }, seconds));
        }
        else player.Area.Buffs.Set(player.Id, BuffRows.Spec(DivineChargeBuffRow, player.Id, null) with { Stacks = (ushort)state.Held });
        MarkPlayerStats(player, PlayerStatStep.PanelDefaults);
    }

    static void ApplyDivinityStats(Player player, StatMap stats)
    {
        if (player.PlayerLife == 0 || !DivineCharges.TryGetValue(player, out var state)
            || !ReferenceEquals(state.Area, player.Area)) return;
        int held = Math.Min(stats.GetValueOrDefault(Stat.MaximumDivineCharges), state.Held);
        if (held > 0)
        {
            stats[Stat.CurrentDivineCharges] = held;
            AddTo(stats, Stat.ElementalDamagePlusPct,
                (long)stats.GetValueOrDefault(Stat.ElementalDamagePlusPctPerDivineCharge) * held);
        }
        if (ProjectileWorldTime(player) >= state.DivinityUntil) return;
        StatsChangeAt(state.DivinityUntil, () => ProjectileWorldTime(player));
        stats[Stat.CannotGainDivineCharges] = 1;
        stats[Stat.ImmuneToCurses] = 1;
        stats[Stat.DivinityElementalDamagePlusPctFinal] = DivinityElementalMore;
        stats[Stat.DivinityElementalDamageTakenPlusPctFinal] = DivinityElementalTaken;
        int combined = stats.GetValueOrDefault(Stat.CombinedElementalDamagePlusPctFinal);
        stats[Stat.CombinedElementalDamagePlusPctFinal] =
            ActorScale.Saturate((Math.Max(0, 100L + combined) * (100 + DivinityElementalMore)) / 100 - 100);
    }

    static double DivinityTakenFactor(DamageType type, Func<uint, int> get) => DamageTypes.IsElemental(type)
        ? Math.Max(0, 1 + get(Stat.DivinityElementalDamageTakenPlusPctFinal) / 100d) : 1;

    static void ReconcileDivineChargeLimit(Player player, int maximum)
    {
        if (!DivineCharges.TryGetValue(player, out var state) || state.Held == 0 || state.Held <= maximum) return;
        state.Held = Math.Max(0, maximum);
        if (state.Held == 0) state.Area?.Buffs.Clear(player.Id, DivineChargeBuffRow, player.Id);
        else state.Area?.Buffs.Set(player.Id, BuffRows.Spec(DivineChargeBuffRow, player.Id, null) with { Stacks = (ushort)state.Held });
    }

    static void ClearDivineCharges(Player player)
    {
        if (!DivineCharges.TryGetValue(player, out var state)) return;
        DivineCharges.Remove(player);
        state.Area?.Buffs.Clear(player.Id, DivineChargeBuffRow, player.Id);
        state.Area?.Buffs.Clear(player.Id, DivinityBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.PanelDefaults);
    }
}
