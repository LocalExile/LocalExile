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
            if (!await global::Game.SendWorldCreate(player, wall.Id, InstanceEntities.CreateObject(wall.Id,
                    InstanceEntities.ObjectTypeHash(WallPath), wall.Blob()), $"Delve fractured wall {wall.Id:x} at ({wall.X},{wall.Y}), hull {cells.Count}", intact))
                continue;

            // Presence starts before the wall's create. Register only viewers who received it.
            // If detonation won during the send, this viewer still needs the transition once.
            lock (player.DoorBarriers)
            {
                if (intact())
                {
                    player.DoorBarriers[wall.Id] = cells;
                    if (cells.Count == 0) player.SetBlocker(wall.Id, wall.X, wall.Y, 4);
                    else
                    {
                        player.SightDoorBarriers[wall.Id] = ServerLevels.ModelSightCells(WallPath + ".ao", wall.X, wall.Y, wall.Rotation, 1);
                        player.UpdateBarrier();
                    }
                    continue;
                }
            }
            await SendBrokenWall(player, wall.Id);
        }
    }

    static bool ClearWall(Player player, uint id)
    {
        lock (player.DoorBarriers)
        {
            if (!player.DoorBarriers.Remove(id, out var cells)) return false;
            if (cells.Count == 0) player.RemoveBlocker(id);
            else
            {
                player.SightDoorBarriers.Remove(id);
                player.UpdateBarrier();
            }
            return true;
        }
    }

    static async Task SendBrokenWall(Player member, uint id)
    {
        var previous = Program.ViewOf.Value;
        try
        {
            Program.ViewOf.Value = member;
            await global::Game.SendWorldRecords(member, id, () =>
            [
                InstanceEntities.BlockageUpdate(id, false),
                InstanceEntities.TransitionableUpdate(id, 7, 2),
                InstanceEntities.StateMachineUpdate(id, 8, new StateMachineData([3], 0, ["damage"])),
            ], $"Delve fractured wall {id:x} destroyed", () => !member.Closed && !member.LeavingArea);
        }
        // A departing observer must not cancel other views or the dynamite's monster hits.
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        finally { Program.ViewOf.Value = previous; }
    }

    static async Task BreakWalls(Player player, (int X, int Y) spot, int radius)
    {
        var instance = player.Instance;
        foreach (var wall in Walls(player))
        {
            int dx = spot.X - wall.X, dy = spot.Y - wall.Y;
            if (dx * dx + dy * dy > radius * radius || !instance.ContentState.TryAdd(wall.Broken, "1")) continue;
            // Release every barrier before awaiting any viewer's output.
            var observers = instance.PlayersExcept(player.Id).Prepend(player)
                .Where(p => !p.Closed && !p.LeavingArea && p.Instance == instance && ClearWall(p, wall.Id)).ToArray();
            foreach (var observer in observers) await SendBrokenWall(observer, wall.Id);
            if (!player.Character.LeagueQuestFlags.Contains(Quests.League.NikoDestroyedWall))
                await SetLeagueQuestFlags(player, [Quests.League.NikoDestroyedWall]);
        }
    }
}
