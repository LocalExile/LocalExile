using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    const string WallPath = "Metadata/Terrain/Leagues/Delve/Objects/DelveWall";

    // A wall belongs to the generated room. Keep its identity and destruction in the instance,
    // independent of the Crawler's per-player scene resets and of subsequent visits to this cell.
    readonly record struct Wall(uint Id, int X, int Y, float Rotation)
    {
        public string Broken => $"delve.wall.broken.{X}.{Y}";

        public byte[] Blob()
        {
            var w = new BlobWriter().U8(2).U8(0).Positioned(X, Y, Rotation, dynamic: true);
            w.U8(0); // Animated, the .ot starts paused in damage state 0.
            w.U8(0).U32(0).U32(0).U8(0).U16(0); // Stats defaults, no buffs
            foreach (uint pool in new uint[] { 1000, 0, 0 })
                w.U32(pool).U32(0).U16(0).U32(0).U32(0);
            w.U8(0).U8(1).U8(0).U8(1); // Life flags, TriggerableBlockage, Transitionable
            new StateMachineData([0], 0, ["damage"]).Write(w);
            return w.U8(0).U8(0).ToArray(); // MinimapIcon, tasks
        }
    }

    static IEnumerable<Wall> Walls(Player player)
    {
        if (player.Layout.Id != MineId || player.Layout.Level?.RoomObjects is not { } objects) yield break;
        foreach (var obj in objects)
        {
            if (obj.Type != WallPath) continue;
            var key = $"delve.wall.id.{obj.X}.{obj.Y}";
            string id = player.Instance.ContentState.GetOrAdd(key, _ => player.TakeObjectId().ToString());
            if (uint.TryParse(id, out var value)) yield return new(value, obj.X, obj.Y, obj.Rotation);
        }
    }

    static async Task CreateWalls(Player player)
    {
        foreach (var wall in Walls(player))
        {
            bool intact() => !player.Instance.ContentState.ContainsKey(wall.Broken);
            if (!intact()) continue;
            var cells = ServerLevels.ModelWalkCells(WallPath + ".ao", wall.X, wall.Y, wall.Rotation, 1);
            if (cells.Count > 0)
            {
                player.DoorBarriers[wall.Id] = cells;
                player.SightDoorBarriers[wall.Id] = ServerLevels.ModelSightCells(WallPath + ".ao", wall.X, wall.Y, wall.Rotation, 1);
                player.UpdateBarrier();
            }
            else player.SetBlocker(wall.Id, wall.X, wall.Y, 4);
            if (!await global::Game.SendWorldCreate(player, wall.Id, InstanceEntities.CreateObject(wall.Id,
                    InstanceEntities.ObjectTypeHash(WallPath), wall.Blob()), $"Delve fractured wall {wall.Id:x} at ({wall.X},{wall.Y}), hull {cells.Count}", intact))
                ClearWall(player, wall.Id);
        }
    }

    static void ClearWall(Player player, uint id)
    {
        player.RemoveBlocker(id);
        if (player.DoorBarriers.Remove(id) | player.SightDoorBarriers.Remove(id)) player.UpdateBarrier();
    }

    static async Task BreakWalls(Player player, (int X, int Y) spot, int radius)
    {
        var instance = player.Instance;
        foreach (var wall in Walls(player))
        {
            int dx = spot.X - wall.X, dy = spot.Y - wall.Y;
            if (dx * dx + dy * dy > radius * radius || !instance.ContentState.TryAdd(wall.Broken, "1")) continue;
            var members = instance.PlayersExcept(player.Id).Prepend(player)
                .Where(p => !p.Closed && !p.LeavingArea && p.Instance == instance).ToArray();
            foreach (var member in members) ClearWall(member, wall.Id);
            // Walls are published on entry for each viewer. Keep the three changes in one view and
            // one output batch so nobody receives the transition before the blockage is released.
            var previous = Program.ViewOf.Value;
            try
            {
                foreach (var member in members)
                {
                    Program.ViewOf.Value = member;
                    await global::Game.SendWorldRecords(member, wall.Id, () =>
                    [
                        InstanceEntities.BlockageUpdate(wall.Id, false),
                        InstanceEntities.TransitionableUpdate(wall.Id, 7, 2),
                        InstanceEntities.StateMachineUpdate(wall.Id, 8, new StateMachineData([3], 0, ["damage"])),
                    ], $"Delve fractured wall {wall.Id:x} destroyed",
                        () => !member.Closed && !member.LeavingArea && member.Instance == instance);
                }
            }
            finally { Program.ViewOf.Value = previous; }
        }
    }
}
