using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>How long the official server keeps a shatter burst before it removes it (captures 2026-12-09: 2997-3032 ms
    /// for 3593 bursts that were removed in sight).</summary>
    const double ShatterArtSeconds = 3.0;

    /// <summary>Takes a shattered monster's corpse out of the area in the kill commit (official: every frozen kill removes
    /// the monster in the frame its burst appears, 443/443 in the Blood Aqueduct capture). It does not mark the corpse
    /// consumed: its cast-on-death skills still go off, as the official Blood Champions' blood projectiles do when shattered
    /// (attack-on-death spine novas are skipped in MonsterKits.ExecuteDeathSkills).
    /// Returns true when the caller should send <see cref="SendShatter"/>.</summary>
    internal static bool ShatterCorpseLocked(Player player, uint id, SpawnedMonster m)
    {
        if (!m.Ailments.Shattered || m.CorpseConsumed || player.Area.Monsters.GetValueOrDefault(id) != m) return false;
        player.Area.Monsters.Remove(id);
        player.Instance?.World?.MonsterOrigins.TryRemove(id, out _);
        player.ReleaseCorpseBody(id, m);
        foreach (var peer in player.Frames.Players()) peer.ReleaseCorpseBody(id, m);
        return true;
    }

    /// <summary>The shatter burst where the monster stood (sized by its MonsterVarieties row), the monster's removal in the
    /// same frame, and the burst's removal 3 s later.</summary>
    public static Task SendShatter(Player player, uint id, SpawnedMonster m, (int X, int Y) at) =>
        SendShatter(player, id, m, at, player.Area, player.Instance, player.ProjectileEpoch);

    internal static async Task SendShatter(Player player, uint id, SpawnedMonster m, (int X, int Y) at,
        GameArea area, InstanceState? instance, int epoch)
    {
        Player? LiveViewer()
        {
            if (!player.Closed && !player.LeavingArea && !player.Connection.WorldOutput.Closed
                && player.ProjectileEpoch == epoch && ReferenceEquals(player.Area, area))
                return player;
            return instance is not null && LiveAreaPlayer(player, instance) is { } peer
                && ReferenceEquals(peer.Area, area) && !peer.Connection.WorldOutput.Closed
                ? peer : null;
        }
        if (!CurrentGameWork || LiveViewer() is not { } viewer)
        {
            area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
            return;
        }
        uint effect = viewer.TakeObjectId();
        int effectEpoch = viewer.ProjectileEpoch;
        // shortcut: the official facing looks random; this spreads it by object id, upgrade if the facing is ever decoded.
        var shatter = new ShatterObject(id, at.X, at.Y, id % 628 / 100f, m.Variety?.ShatterSize ?? 2);
        bool created = false;
        // Presentation only: a failed burst/removal write must not abort the kill settlement that follows.
        static bool SendFailed(Exception ex) =>
            ex is IOException or SocketException or InvalidOperationException or OperationCanceledException;
        try
        {
            created = await SendWorldCreate(viewer, effect, () => InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(shatter.TypePath),
                    shatter.Blob()),
                $"0x02bb create {shatter.TypePath} 0x{effect:x} at ({at.X}, {at.Y}) (0x{id:x} {m.Label} shattered)",
                wake: true, awaitBirth: false);
        }
        catch (Exception ex) when (SendFailed(ex)) { }
        // The corpse leaves also when the burst could not be shown.
        try
        {
            if (CurrentGameWork)
                await RemoveThroughPlayersHere(player, area, instance, id,
                    $"0x01a8+0x02bd monster 0x{id:x} ({m.Label}) shattered", destroy: true);
            else
                area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
        }
        catch (Exception ex) when (SendFailed(ex))
        {
            area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
        }
        if (created)
            RemoveSharedEffectAfter(viewer, area, instance, effectEpoch, effect, ShatterArtSeconds);
    }
}
