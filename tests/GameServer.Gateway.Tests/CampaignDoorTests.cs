using GameServer.Modules.M_questobjects;

namespace GameServer.Gateway.Tests;

public class CampaignDoorTests
{
    [Fact]
    public void The_Ossuary_lever_requires_the_Sign_and_opens_only_this_instances_wall()
    {
        using var registration = Quests.Register("campaign-door-test", QuestObjectsModule.Acts());
        var rules = Quests.For(new HashSet<string> { "campaign-door-test" });
        Assert.Empty(rules.OnUsed(Act5Areas.Ossuary, Act5Objects.OssuaryLever, _ => false));
        string flag = Assert.Single(rules.OnUsed(Act5Areas.Ossuary, Act5Objects.OssuaryLever, f => f == "a5q6-SeenItem"));
        var wall = Assert.Single(rules.Blockers(Act5Areas.Ossuary));
        Assert.Equal(flag, wall.UnblockedBy);
        Assert.True(Quests.IsInstanceFlag(flag));
        var layout = new AreaLayout(1, Act5Areas.Ossuary, 100, 100, 5, 5, null, []);
        var player = new Player(layout, 1, 1) { Instance = new(), QuestBlockers = [(wall, 50, 50)] };
        Game.UpdateQuestBlockers(player);
        Assert.Single(player.StationaryBlockers);
        player.Instance.SetState(flag);
        Game.UpdateQuestBlockers(player);
        Assert.Empty(player.StationaryBlockers);
        Assert.False(new InstanceState().HasState(flag));
    }

    [GameFilesFact]
    public void Ossuary_hidden_door_seals_corridor_with_full_model_hull_until_unblocked()
    {
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf(Act5Areas.Ossuary)!.Value, 1);
        var placed = new QuestObjectTypes.AreaPlacements(Act5Areas.Ossuary, 1, []);
        var door = Assert.Single(placed.Of(Act5Objects.OssuaryDoor));
        var info = QuestObjectTypes.Find(Act5Objects.OssuaryDoor)!;
        var player = new Player(layout, 1, 1) { Instance = new() };

        const uint id = 0x5001;
        Game.ApplyQuestObjectBarrier(player, id, door, info, blocked: true);
        Assert.True(player.DoorBarriers.TryGetValue(id, out var hull));
        Assert.True(hull.Count > 500);
        Assert.True(player.SightDoorBarriers.TryGetValue(id, out var sight));
        Assert.NotEmpty(sight);

        // Local corridor BFS across the secret wall: blocked by full model hull, open once unblocked.
        bool CanCrossCorridor()
        {
            var walk = layout.Walkable!;
            var barrier = player.Barrier;
            (int X, int Y)? left = null, right = null;
            for (int d = 15; d <= 50 && left is null; d++)
            {
                if (walk(door.X - d, door.Y) && !barrier.Contains((door.X - d, door.Y))) left = (door.X - d, door.Y);
                else if (walk(door.X, door.Y - d) && !barrier.Contains((door.X, door.Y - d))) left = (door.X, door.Y - d);
            }
            for (int d = 15; d <= 50 && right is null; d++)
            {
                if (walk(door.X + d, door.Y) && !barrier.Contains((door.X + d, door.Y))) right = (door.X + d, door.Y);
                else if (walk(door.X, door.Y + d) && !barrier.Contains((door.X, door.Y + d))) right = (door.X, door.Y + d);
            }
            if (left is null || right is null) return false;
            var seen = new HashSet<(int, int)> { left.Value };
            var queue = new Queue<(int X, int Y)>();
            queue.Enqueue(left.Value);
            while (queue.Count > 0)
            {
                var (x, y) = queue.Dequeue();
                if ((x, y) == right.Value) return true;
                foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                {
                    if (Math.Abs(nx - door.X) > 65 || Math.Abs(ny - door.Y) > 65) continue;
                    if (!walk(nx, ny) || barrier.Contains((nx, ny)) || !seen.Add((nx, ny))) continue;
                    queue.Enqueue((nx, ny));
                }
            }
            return false;
        }

        Assert.False(CanCrossCorridor());
        Game.ApplyQuestObjectBarrier(player, id, door, info, blocked: false);
        Assert.Empty(player.DoorBarriers);
        Assert.Empty(player.SightDoorBarriers);
        Assert.True(CanCrossCorridor());
    }

    [GameFilesFact]
    public void A_guardian_door_only_blocks_a_room_with_a_working_inbound_teleport()
    {
        const string module = "guardian-door-test";
        using var registration = Quests.Register(module, QuestObjectsModule.Acts());
        foreach (var (area, expected) in new[] { (Act4Areas.Belly2, 1), (Act4Areas.Harvest, 3) })
        {
            foreach (uint seed in new uint[] { 1, 2 })
            {
                var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf(area)!.Value, seed);
                var placed = new QuestObjectTypes.AreaPlacements(area, seed, []);
                var entry = new Player(layout, 1, seed) { Instance = new() };
                entry.LeagueModule = new(new GameServer.Core.Accounts.League("test", "Standard", false, false), new HashSet<string> { module });
                var doors = Game.PlacedQuestDoors(entry, placed);
                var arena = doors.Where(d => !d.Object.OpensOnUse).ToList();
                Assert.Equal(expected, arena.Count);
                Assert.All(doors, d => Assert.True(d.Object.GoneWhenTransitioned));
                Assert.Equal(doors.Count, doors.Select(d => d.Object.TransitionedBy).Distinct().Count());

                var entrances = layout.AreaTransitions.Where(t => t.Transition.SourceType == Act4Objects.ArenaEntrance).ToList();
                Assert.Equal(expected, entrances.Count);
                foreach (var gate in entrances)
                {
                    Assert.True(Game.TransitionShown(entry, gate.Id, gate.Transition));
                    var missing = layout with { AreaTransitions = [.. layout.AreaTransitions.Where(t => t.Id != gate.Id)] };
                    var peer = new Player(missing, 1, seed) { Instance = entry.Instance, LeagueModule = entry.LeagueModule };
                    var remaining = Game.PlacedQuestDoors(peer, placed);
                    var removed = Assert.Single(doors.Except(remaining));
                    Assert.False(removed.Object.OpensOnUse);
                    var landing = Game.GateArrival(layout, gate.Transition);
                    var at = removed.At;
                    long sides = (long)(gate.Transition.GridX - at.X) * (landing.X - at.X)
                        + (long)(gate.Transition.GridY - at.Y) * (landing.Y - at.Y);
                    Assert.True(sides < 0);
                    Assert.True(layout.WalkableFor(landing.X, landing.Y, 1));
                }
            }
        }
    }
}
