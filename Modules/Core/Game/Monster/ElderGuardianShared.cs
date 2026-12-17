using GameServer.Core.Protocol.Instance;

/// <summary>
/// Shared lifecycle helpers for the Elder Guardian map scene and its arena: player-independent locks (a scene keeps
/// running with whoever is still in the instance), shared world sends, area-thread cleanup and the guardian AI hold.
/// </summary>
public static partial class Game
{
    /// <summary>A live player who can drive a shared world send or an area timer in <paramref name="instance"/>. The
    /// preferred player is kept while it is still in the instance; another party member takes over when it leaves.</summary>
    static Player? ElderLivePlayer(InstanceState instance, Player? preferred = null)
    {
        static bool Ready(Player p) => !p.Closed && !p.LeavingArea && p.PendingTransfer is null;
        if (preferred is { } player && Ready(player) && ReferenceEquals(player.Instance, instance)) return player;
        foreach (var peer in instance.PlayersExcept(0))
            if (Ready(peer) && ReferenceEquals(peer.Instance, instance)) return peer;
        return null;
    }

    /// <summary>Waits area time for a scene step; null when the module unloaded or no player remains to drive it.</summary>
    static async Task<Player?> ElderDelay(InstanceState instance, Player? preferred, double seconds)
    {
        if (seconds > 0)
        {
            var player = ElderLivePlayer(instance, preferred);
            if (player is null || elderMapsUnloading) return null;
            try { await AreaDelay(player, seconds); }
            catch (OperationCanceledException) { return null; }
        }
        return !elderMapsUnloading ? ElderLivePlayer(instance, preferred) : null;
    }

    static async Task<Player?> ElderSendCreate(InstanceState instance, Player? preferred, uint id,
        Func<byte[]> create, string? log = null, bool wake = false)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var player = ElderLivePlayer(instance, preferred);
            if (player is null || elderMapsUnloading) return null;
            bool sent = await SendWorldCreate(player, id, create, log, wake: wake, awaitBirth: false);
            if (sent) return ElderLivePlayer(instance, player);
        }
        return null;
    }

    static async Task<Player?> ElderSendRecord(InstanceState instance, Player? preferred, uint id, byte[] bytes, string? log = null)
    {
        var player = ElderLivePlayer(instance, preferred);
        if (player is null || elderMapsUnloading) return null;
        await SendWorldRecord(player, id, bytes, log);
        return ElderLivePlayer(instance, player);
    }

    static async Task<Player?> ElderSendRemoval(InstanceState instance, Player? preferred, uint id, string? log = null)
    {
        var player = ElderLivePlayer(instance, preferred);
        if (player is null || elderMapsUnloading) return null;
        await SendWorldRemoval(player, id, log);
        return ElderLivePlayer(instance, player);
    }

    static async Task<Player?> ElderRetire(InstanceState instance, GameArea? area, Player? preferred, params uint[] ids)
    {
        if (ids.Length == 0) return ElderLivePlayer(instance, preferred);
        var player = ElderLivePlayer(instance, preferred);
        if (player is not null)
        {
            await CampaignBossHelpers.RetireMonsters(player, ids);
            return ElderLivePlayer(instance, player);
        }
        if (area is not null)
            OnElderArea(area, a => CampaignBossHelpers.RetireMonsters(a, instance.World, ids));
        return null;
    }

    // Capture the old encounters at lifetime disposal. A running area applies its delta on its own frame, before new
    // ticks, without consulting the disposed module's rule tables.
    static void OnElderArea(GameArea area, Action<GameArea> cleanup)
    {
        if (area.Driven && !area.Owned) area.Defer(cleanup);
        else if (area.Owned) cleanup(area);
    }

    static void RemoveElderObject(GameArea area, uint id)
    {
        if (id != 0) area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
    }

    static (int X, int Y) ElderSpot(Player player, (int X, int Y) at) =>
        player.Layout.Walkable?.Invoke(at.X, at.Y) == true ? at : player.Layout.Near(at);

    // Scripted hold: no AI order, target or damage while the cocoon/phase cutscene is playing. ScriptHeld plus
    // EntranceGrace keeps MonsterTargeting from clearing the infinite BusyUntil; releasing resets all three.
    static void HoldElderGuardian(SpawnedMonster monster)
    {
        monster.ScriptHeld = true;
        monster.BusyUntil = double.PositiveInfinity;
        monster.EntranceGrace = true;
        monster.Aggro = false;
        monster.Target = null;
    }

    static void ReleaseElderGuardianHold(SpawnedMonster monster, Player? player)
    {
        monster.ScriptHeld = false;
        monster.EntranceGrace = false;
        monster.BusyUntil = player is not null ? AreaTime(player) : 0;
        monster.Aggro = false;
        monster.Target = null;
    }
}
