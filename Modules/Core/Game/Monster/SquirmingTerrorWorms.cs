public static partial class Game
{
    const int SquirmingTerrorIntervalMs = 2_000;

    sealed class SquirmingTerrorTimer(int count)
    {
        public readonly int Count = count;
    }

    static readonly RuleTable<PlayerUpdatesState, SquirmingTerrorTimer> SquirmingTerrorTimers = new();

    /// <summary>Total number of Writhing Worms spawned per 2-second pulse from active equipped items
    /// (Squirming Terror rings and mutated Null's Inclination).</summary>
    public static int SquirmingTerrorWormCount(Player player)
    {
        int total = 0;
        var mods = ItemsFor(player).Mods;
        foreach (var (_, equipped) in ItemsOf(player).EquipmentSnapshot())
        {
            if (IsInactive(player, equipped.Id)) continue;
            int value = ItemModStats.LocalValue(equipped.Item, mods, Stat.LocalDisplaySummonWrithingWormEvery2000Ms);
            if (value > 0) total += value;
        }
        return total;
    }

    static void ReconcileSquirmingTerrorLocked(Player player)
    {
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)) return;
        int count = SquirmingTerrorWormCount(player);
        if (count > 0)
        {
            if (SquirmingTerrorTimers.TryGetValue(updates, out var running) && running.Count == count) return;
            var timer = new SquirmingTerrorTimer(count);
            SquirmingTerrorTimers.AddOrUpdate(updates, timer);
            EveryAsPlayer(player, SquirmingTerrorIntervalMs,
                () => PlayerUpdatesCurrent(player, updates)
                    && SquirmingTerrorTimers.TryGetValue(updates, out var current) && current == timer,
                p => TriggerSquirmingTerrorWorms(p, updates, timer));
            return;
        }
        SquirmingTerrorTimers.Remove(updates);
    }

    static Task TriggerSquirmingTerrorWorms(Player player, PlayerUpdatesState updates, SquirmingTerrorTimer timer)
    {
        if (!CurrentGameWork || !PlayerUpdatesCurrent(player, updates)
            || !SquirmingTerrorTimers.TryGetValue(updates, out var current) || current != timer
            || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || InGracePeriod(player))
            return Task.CompletedTask;

        int count = SquirmingTerrorWormCount(player);
        if (count <= 0)
        {
            SquirmingTerrorTimers.Remove(updates);
            return Task.CompletedTask;
        }
        QueueWrithingWorms(player, count, AreaTime(player));
        return Task.CompletedTask;
    }
}
