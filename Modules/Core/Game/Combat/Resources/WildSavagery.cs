public static partial class Game
{
    const ushort WildSavageryBuffRow = 2673;
    static readonly Dictionary<uint, int> WildSavageryStats = new()
    {
        [Stat.PhysicalDamagePlusPct] = 100,
        [Stat.ActionSpeedMinusPct] = -10,
        [Stat.BaseCannotBeStunned] = 1,
        [Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction] = 1,
    };

    sealed record WildSavageryState(GameArea Area, double Until);
    static readonly RuleTable<Player, WildSavageryState> WildSavagery = new();

    internal static void ConfigureWildSavagery(Player player, Func<uint, int> get)
    {
        int ragePerSecond = get(Stat.RemoveRageOnReachingMaxToGainAdrenalineFor1SecondPerXRageLost);
        if (ragePerSecond <= 0 || !CurrentGameWork || player.PlayerLife == 0 || player.Closed || player.LeavingArea)
        {
            player.Rage.SpentAtMaximum = null;
            return;
        }
        bool loyalty = get(MaxRageInPresenceTrigger) != 0;
        double expiryRate = RecipientEffectTime.Rate(1, get);
        player.Rage.SpentAtMaximum = (spent, now) =>
        {
            var area = player.Area;
            double seconds = spent / (ragePerSecond * expiryRate);
            var state = new WildSavageryState(area, now + seconds);
            WildSavagery.AddOrUpdate(player, state);
            area.Buffs.Set(player.Id, BuffRows.Spec(WildSavageryBuffRow, player.Id, WildSavageryStats, seconds));
            MarkPlayerStats(player, PlayerStatStep.Sources);
            // The cap can be reached while rebuilding Rage stats. Defer the tattoo's stat lookup to the area frame.
            if (loyalty)
                area.Defer(_ =>
                {
                    if (ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea)
                        LoyaltyMaxRageLocked(player, CharacterPlayerStats(player));
                });
        };
    }

    static void AddWildSavageryStats(Player player, Dictionary<uint, int> stats)
    {
        double now = ProjectileWorldTime(player);
        if (player.PlayerLife == 0 || player.LeavingArea || !WildSavagery.TryGetValue(player, out var state)
            || !ReferenceEquals(state.Area, player.Area) || state.Until <= now) return;
        StatsChangeAt(state.Until, () => ProjectileWorldTime(player));
        foreach (var (key, value) in WildSavageryStats)
            stats[key] = ActorScale.Add(key, stats.GetValueOrDefault(key), value);
    }

    internal static Task TickWildSavagery(Player player)
    {
        if (WildSavagery.TryGetValue(player, out var state)
            && (player.PlayerLife == 0 || ProjectileWorldTime(player) >= state.Until))
            ClearWildSavagery(player);
        return Task.CompletedTask;
    }

    static void ClearWildSavagery(Player player)
    {
        if (!WildSavagery.TryGetValue(player, out var state)) return;
        WildSavagery.Remove(player);
        state.Area.Buffs.Clear(player.Id, WildSavageryBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }
}
