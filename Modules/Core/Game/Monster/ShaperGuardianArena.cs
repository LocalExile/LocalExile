using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly RuleTable<GameArea, SemaphoreSlim> GuardianArenaGates = new();
    static volatile bool guardianArenasUnloading;

    static bool GuardianRunner(Player player) => !guardianArenasUnloading && CurrentGameWork
        && !player.Closed && !player.LeavingArea && !player.Paused && player.PendingTransfer is null
        && IsMonsterRunner(player);

    internal static Func<Player, Func<Player, double, Task>?> GuardianAreaTick(string area, Func<Player, Task> tick) =>
        GameEvents.InArea(area, async player =>
        {
            if (!GuardianRunner(player)) return;
            var gate = GuardianArenaGates.GetValue(player.Area, _ => new(1, 1));
            // The new runner can take the next frame if the old one's tick is still waiting for a birth.
            if (!gate.Wait(0)) return;
            try { await tick(player); }
            finally { gate.Release(); }
        });
}
