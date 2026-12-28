/// <summary>Public mod hook: removes a monster from its area without killing it.</summary>
public static partial class Game
{
    /// <summary>
    /// Removes the monster <paramref name="objectId"/> from the player's area. No death animation, no loot, no rewards,
    /// and no kill events; every client in the area is told the object is gone (a late joiner never sees it: its origin
    /// goes too). Takes the combat lock: do not call it from a handler that already runs under it (a damage event).
    /// Only a hostile monster of the area that has risen is accepted: a minion, companion or other friendly actor has
    /// an
    /// owner that must retire it, and a buried or lurking monster still waits for its emergence. Returns false for
    /// those
    /// and when the area holds no such monster.
    /// </summary>
    public static bool DespawnMonster(Player player, uint objectId)
    {
        using (ProjectileMutation(player))
        {
            if (!player.Area.Monsters.TryGetValue(objectId, out var m)) return false;
            if (m.OwnerId is not null || !m.OriginallyHostile || m.IsAlliedCompanion
                || player.MinionOrigins.ContainsKey(objectId)) return false;
            if (player.Area.DormantMonsters.ContainsKey(objectId) || player.Area.EmergeGround.Lurking.Contains(objectId)
                || !double.IsNaN(m.ScheduledEmergeAt)) return false;
            CampaignBossHelpers.RetireMonsters(player.Area, player.Instance.World, [objectId]);
        }
        return true;
    }
}
