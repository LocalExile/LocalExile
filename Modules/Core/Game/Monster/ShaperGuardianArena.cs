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

    static void SetGuardianMarker(GameArea area, InstanceWorld world, CampaignBossHelpers.ArenaMarker? marker, byte state)
    {
        if (marker is null || !world.SceneObjects.TryGetValue(marker.Key, out var entry)) return;
        state = Math.Clamp(state, (byte)1, (byte)2);
        if (entry.Object.TransitionState == state) return;
        int index = QuestObject.TransitionableIndex(entry.Object.Components);
        if (index < 0) return;
        world.SceneObjects[marker.Key] = (entry.Id, entry.Type, entry.Object with { TransitionState = state });
        if (area.Objects.Has(entry.Id))
            area.Delta.Add(entry.Id, InstanceEntities.TransitionableUpdate(entry.Id, (byte)index, state));
    }
}
