using GameServer.Core;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    // Excludes scattered monsters from quest-sealed pockets and post-boss crafting exit rooms once an instance
    // is generated:
    //  1. Act 3 The Sewers (1_3_10_1): the short dead-end tunnel sealed behind the Undying Blockage (BioWall /
    //     BioWallBlocker) leading to The Ebony Barracks (1_3_13).
    //  2. Act 6 Shavronne's Tower (2_6_7_2): the post-boss crafting recipe room (boss_brutus_exit.arm) behind the
    //     locked spiral staircase after Shavronne and Brutus.
    const string SpawnExclusionsPrunedState = "questobjects.spawnExclusionsPruned";
    const string SewersBioWall = "Metadata/QuestObjects/Sewers/BioWall";
    const string SewersBioWallBlocker = "Metadata/QuestObjects/Sewers/BioWallBlocker";

    internal static async Task PruneQuestExcludedSpawns(Player player)
    {
        string areaId = player.Layout.Id;
        if (areaId is not (Act3Areas.Sewers or Act6Areas.ShavronnesTower)
            || player.Instance is not { } instance
            || player.Layout.Level is not { } level
            || player.Layout.Walkable is not { } walkable
            || !instance.SetState(SpawnExclusionsPrunedState))
            return;

        Func<int, int, bool>? exclude = areaId switch
        {
            Act3Areas.Sewers => SewersBehindBlockagePredicate(player.Layout, level, walkable),
            Act6Areas.ShavronnesTower => ShavronneExitRoomPredicate(level),
            _ => null,
        };
        if (exclude is null) return;

        int removed = 0;
        List<uint> removedIds = [];
        double now = AreaTime(player);
        using (ProjectileMutation(player, advance: false))
        {
            var held = instance.World.HeldBackMonsters;
            for (int i = held.Count - 1; i >= 0; i--)
            {
                var m = held[i];
                if (m.Rarity == MonsterRarity.Unique) continue;
                if (!exclude(m.X, m.Y)) continue;
                held.RemoveAt(i);
                removed++;
            }

            foreach (var (id, monster) in player.Area.Monsters.ToArray())
            {
                if (monster.Dead || monster.Rarity == MonsterRarity.Unique || monster.Variety?.BossHealthBar == true) continue;
                var pos = monster.Walk.Position(now);
                if (!exclude(pos.X, pos.Y)) continue;
                if (player.Area.Monsters.Remove(id, out var gone))
                {
                    gone.Dead = true;
                    gone.Life = 0;
                    gone.ActionGeneration++;
                }
                instance.World.MonsterOrigins.TryRemove(id, out _);
                removedIds.Add(id);
                removed++;
            }
        }

        foreach (uint id in removedIds)
            await SendWorldRemoval(player, id, null);

        if (removed > 0)
            await SendRemainingMonsters(player, force: true);
    }

    static Func<int, int, bool>? SewersBehindBlockagePredicate(AreaLayout layout, ServerLevels.Level level, Func<int, int, bool> walkable)
    {
        var blockers = level.RoomObjects
            .Where(o => o.Type is SewersBioWallBlocker or SewersBioWall)
            .ToList();
        if (blockers.Count == 0) return null;

        ushort? barracksHash = AreaTransitionCatalog.HashOf(Act3Areas.EbonyBarracks);
        if (barracksHash is null) return null;
        var backExit = layout.AreaTransitions
            .Select(t => t.Transition)
            .FirstOrDefault(t => t.TeleportTo is null && t.DestinationHash16 == barracksHash.Value);
        if (backExit is null) return null;

        var blocked = new HashSet<(int X, int Y)>();
        foreach (var b in blockers)
            for (int dy = -6; dy <= 6; dy++)
                for (int dx = -6; dx <= 6; dx++)
                    blocked.Add((b.X + dx, b.Y + dy));

        bool OpenWalkable(int x, int y) => walkable(x, y) && !blocked.Contains((x, y));

        // Anchor the main sewer side on the waypoint (always placed in front of BioWall) or an entrance to Slums/Marketplace.
        (int X, int Y) mainAnchor;
        if (layout.Waypoint is { } wp)
            mainAnchor = layout.Near((wp.GridX, wp.GridY));
        else if (layout.AreaTransitions.Select(t => t.Transition).FirstOrDefault(t => t.TeleportTo is null && t.DestinationHash16 != barracksHash.Value) is { } frontExit)
            mainAnchor = layout.Near((frontExit.GridX, frontExit.GridY));
        else
            mainAnchor = layout.Anchor;

        var backAnchor = layout.Near((backExit.GridX, backExit.GridY));
        var reachMain = AreaPopulation.Reachable(layout.GridW, layout.GridH, OpenWalkable, mainAnchor);
        var reachBack = AreaPopulation.Reachable(layout.GridW, layout.GridH, OpenWalkable, backAnchor);
        if (reachMain is null || reachBack is null) return null;

        int w = layout.GridW, h = layout.GridH;
        // Prune strictly the pocket sealed behind BioWall (reachable from Ebony Barracks exit, unreachable from main sewer),
        // leaving disconnected sub-areas such as the Hideout Claim room untouched.
        return (x, y) => (uint)x < (uint)w && (uint)y < (uint)h && !reachMain[y * w + x] && reachBack[y * w + x];
    }

    static Func<int, int, bool>? ShavronneExitRoomPredicate(ServerLevels.Level level)
    {
        var boxes = new List<(int X0, int Y0, int X1, int Y1)>();
        foreach (var record in level.Records)
            foreach (var room in record.Rooms)
                if (room.Room.Path.EndsWith("/boss_brutus_exit.arm", StringComparison.OrdinalIgnoreCase))
                    boxes.Add((room.X * 23, room.Y * 23, (room.X + room.Width) * 23, (room.Y + room.Height) * 23));
        if (boxes.Count == 0) return null;
        return (x, y) =>
        {
            for (int i = 0; i < boxes.Count; i++)
            {
                var b = boxes[i];
                if (x >= b.X0 && y >= b.Y0 && x < b.X1 && y < b.Y1) return true;
            }
            return false;
        };
    }
}
