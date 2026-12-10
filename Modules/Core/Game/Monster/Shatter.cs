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
        player.ReleaseCorpseBody(id, m);
        foreach (var peer in player.Frames.Players()) peer.ReleaseCorpseBody(id, m);
        return true;
    }

    /// <summary>The shatter burst where the monster stood (sized by its MonsterVarieties row), the monster's removal in the
    /// same frame, and the burst's removal 3 s later.</summary>
    public static async Task SendShatter(Player player, uint id, SpawnedMonster m, (int X, int Y) at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
        uint effect = player.TakeObjectId();
        // shortcut: the official facing looks random; this spreads it by object id, upgrade if the facing is ever decoded.
        var shatter = new ShatterObject(id, at.X, at.Y, id % 628 / 100f, m.Variety?.ShatterSize ?? 2);
        await SendWorldCreate(player, effect, () => InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(shatter.TypePath),
                shatter.Blob()),
            $"0x02bb create {shatter.TypePath} 0x{effect:x} at ({at.X}, {at.Y}) (0x{id:x} {m.Label} shattered)",
            wake: true, awaitBirth: false);
        await SendWorldRemoval(player, id, $"0x02bd monster 0x{id:x} ({m.Label}) shattered");
        var area = player.Area;
        SendAfter(player, ShatterArtSeconds, async () =>
        {
            if (!CurrentGameWork) return;
            if (!player.Closed && !player.LeavingArea) { await SendWorldRemoval(player, effect, null); return; }
            var remove = InstanceProtocol.RemoveObject(effect);
            if (area.Owned) area.Delta.RemoveSharedObject(effect, remove);
            else area.Objects.RecordDirect(effect, remove, AreaDelta.Kind.Remove, player);
        });
    }
}
