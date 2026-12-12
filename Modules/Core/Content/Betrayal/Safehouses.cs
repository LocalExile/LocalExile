using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

internal static class Safehouses
{
    public const ushort OpenId = 0x024f;
    const string Key = "Betrayal.safehouse";
    internal sealed record Raid(Guid Token, Job Job, int Leader, Member[] Members);

    internal static MapDevice.MapArea? Area(Job job)
    {
        if (ClientTables.TableOrEmpty("BetrayalJobs").Row((int)job)?.IntOrNull("WorldAreasKey") is not int row
            || ClientTables.TableOrEmpty("WorldAreas").Row(row) is not { } area
            || area.Text("Id") is not { } id || area.Text("Name") is not { } name || !ServerLevels.Supported.Contains(id)) return null;
        int level = area.Int("AreaLevel");
        return new((ushort)area.Int("HASH16"), id, name, Math.Clamp(level - 67, 1, 16))
        {
            Level = level, UsesAtlas = false, TierStats = false, IsMapArea = false,
        };
    }

    // The native button sends a BetrayalJobs row. Keep the earned intelligence until the leader is actually dealt with.
    public static async Task<bool> Open(Player player, byte[] bytes)
    {
        if (bytes is not [_, _, >= 1 and <= 4] || player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        var job = (Job)bytes[2];
        var user = PlayerOf(player);
        if (!OwnHideout(player) || MapDeviceHere(player) is null || MapDevice.OpenPortalsFromDevice is not { } open)
        {
            await user.Tell("Speak to Jun in your hideout with a Map Device to raid a Safehouse.");
            return true;
        }
        lock (player.Npcs)
            if (!player.Npcs.Values.Any(n => n.Npc.Id == "Metadata/NPC/League/Betrayal/BetrayalNinjaCopHideout")) return true;
        if (Area(job) is not { } area)
        {
            await user.Tell(ServerLevels.UnsupportedMessage);
            return true;
        }
        if (MapDevice.OpenOf(CharacterName(player)) is { Left.Count: > 0 })
        {
            await user.Tell("Your Map Device already has open portals.");
            return true;
        }
        var board = BetrayalBoard.Load(player);
        int leader = board.Leaders.GetValueOrDefault(job);
        if (board.Intelligence.GetValueOrDefault(job) < 100 || !board.Free(leader)) return true;
        var members = board.Available().Where(m => m.Job == job).OrderByDescending(m => m.Row == leader).ToArray();
        if (members.Length == 0 || members[0].Row != leader || members.Any(m => Monsters.Find(m.Variety) is not { Supported: true }))
            return true;
        var raid = new Raid(Guid.NewGuid(), job, leader, members);
        if (!BetrayalBoard.Change(player, b =>
        {
            if (b.Revision != board.Revision) return false;
            b.RaidToken = raid.Token;
            return true;
        })) return true;
        var data = new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(raid) };
        if (await open(player, area, MapMods.None, data, MapDevice.PortalCount) is null)
            await user.Tell("Unable to open Safehouse portals.");
        else
            await user.Tell("Defeat the Safehouse leader to unlock the reward chests.");
        return true;
    }

    internal static Raid? Current(Player player) =>
        MapRunOf(player)?.ContentData?.GetValueOrDefault(Key) is { } text ? JsonSerializer.Deserialize<Raid>(text) : null;

    // The local AreaTransition leads to a disconnected arena. Test reachability from its destination.
    internal static List<BetrayalEncounter.Live> Place(AreaPopulated area, Raid raid, Random rng)
    {
        var layout = area.Player.Layout;
        if (layout.Level is { } level && level.RoomObjects.FirstOrDefault(o =>
                o.Type == "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalSafehouseController") is { } controller
            && level.Exits.FirstOrDefault(e => e.Enabled && e.Target is { } cell
                && double.Hypot(controller.X - cell.X, controller.Y - cell.Y) < 200)?.Target is { } arrival
            && Plan(layout, raid, area.Level, rng, arrival, (controller.X, controller.Y)) is { Count: > 0 } defenders)
            return defenders;
        var spawn = (X: layout.SpawnX, Y: layout.SpawnY);
        var spot = AreaPopulation.EncounterSpot(area, area.Taken, rng) ?? spawn;
        var fallback = Plan(layout, raid, area.Level, rng, spawn, spot);
        return fallback.Count > 0 ? fallback : Plan(layout, raid, area.Level, rng, spawn, spawn);
    }

    internal static List<BetrayalEncounter.Live> Plan(AreaLayout layout, Raid raid, byte level, Random rng,
        (int X, int Y) arrival, (int X, int Y) target)
    {
        if (layout.Walkable is not { } walkable) return [];
        var reachable = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, layout.Near(arrival));
        bool Floor(int x, int y) => (uint)x < layout.GridW && (uint)y < layout.GridH
            && (reachable == null || reachable[y * layout.GridW + x]) && layout.WalkableFor(x, y, 1);
        if (BetrayalPlan.Snap(Floor, target, 25) is not { } spot) return [];
        var result = new List<BetrayalEncounter.Live>();
        var rooms = layout.Level?.Rooms;
        var halls = rooms?.Where(r => r.Path.Contains("/Arena/Rooms/loothallway", StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        var used = new List<(int X, int Y)>();
        bool Free(int x, int y) => Floor(x, y) && used.All(t => double.Hypot(t.X - x, t.Y - y) >= 10);
        foreach (var member in raid.Members)
        {
            var cell = BetrayalPlan.Snap(Floor, (spot.X + rng.Next(-12, 13), spot.Y + rng.Next(-12, 13)), 10) ?? spot;
            // Some layouts contain only the loot hallways. Spread the caches across those instead.
            var room = rooms?.FirstOrDefault(r => r.Path.Equals(member.RewardRoom, StringComparison.OrdinalIgnoreCase))
                ?? (halls.Length > 0 ? halls[result.Count % halls.Length] : null);
            var centre = room == null ? cell : (room.X + room.Width / 2, room.Y + room.Height / 2);
            var reward = BetrayalPlan.Snap(Free, centre, 40) ?? BetrayalPlan.Snap(Free, cell, 20) ?? cell;
            used.Add(reward);
            var plan = new BetrayalPlan.Plan(member, cell, 0, spot, 0, 0, [], [], [])
                { Raid = raid, ActivationCell = spot, RewardCell = reward };
            result.Add(new(new(plan, level)) { Reinforcement = member.Row != raid.Leader });
        }
        Console.WriteLine($"[betrayal] {raid.Job} leader at {spot}, caches at {string.Join(", ", used)}");
        return result;
    }

    internal static async Task CreateChest(Player player, BetrayalRun run)
    {
        if (run.Cache != 0) return;
        if (run.Plan.RewardCell is not { } cell || BetrayalRewards.Chest(run.Plan.Member) is not { } chest)
        {
            await BetrayalRewards.Drop(player, run, Math.Max(1, run.Plan.Member.Rank));
            return;
        }
        if (!LeagueFor(player).HardMode && run.Plan.Member is { Job: Job.Transportation, Id: "Haku" }
            && StrongboxCatalog.RollUnique(run.Level, AreaRng(player)) is { } special)
        {
            var request = new MapStrongboxes.SpawnRequest(cell.X, cell.Y, null, run.Level, MapMods.None)
                { Unique = special.Unique.Id };
            if (await MapStrongboxes.SpawnAt(player, [request], AreaRng(player)) > 0) return;
        }
        var obj = new QuestObject(cell.X, cell.Y, chest.Components, Model: chest.Model) { InteractionFlags = 1 };
        var id = player.Instance.World.TakeObjectId();
        if (await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(chest.Type), obj.Blob()),
            $"0x02bb {run.Plan.Member.Id} reward chest 0x{id:x} at {cell}", awaitBirth: false))
            run.Cache = id;
        else await BetrayalRewards.Drop(player, run, Math.Max(1, run.Plan.Member.Rank));
    }

    internal static async Task OpenChest(Player player, BetrayalRun run)
    {
        uint id = run.Cache;
        if (id == 0 || run.Plan.Raid == null) return;
        run.Cache = 0;
        await ChestAnimations.Open(player, id);
        await BetrayalRewards.Drop(player, run, Math.Max(1, run.Plan.Member.Rank), fromChest: true);
    }
}
