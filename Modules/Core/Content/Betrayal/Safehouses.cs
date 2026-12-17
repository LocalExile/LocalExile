using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

internal static partial class Safehouses
{
    public const ushort OpenId = 0x024f;
    const string Key = "Betrayal.safehouse";
    internal sealed record Raid(Guid Token, Job Job, int Leader, Member[] Members, bool Invited = false)
    {
        public int Level { get; init; }
    }

    // AtlasNode 174–177 point to the same WorldAreas as BetrayalJobs. The invitation
    // substitutes for intelligence. Freeze the division before a guest can enter first.
    internal static Dictionary<string, string>? Invitation(Player owner, int area, int level)
    {
        var division = ClientTables.TableOrEmpty("BetrayalJobs").FirstOrDefault(j => j.IntOrNull("WorldAreasKey") == area);
        if (division.Index is < 1 or > 4) return null;
        var job = (Job)division.Index;
        var board = BetrayalBoard.Load(owner);
        // Run the board's ordinary succession rules on the private snapshot only.
        // If the whole division is imprisoned, use its authored opening roster.
        board.AddIntel(job, 100);
        if (!board.Free(board.Leaders.GetValueOrDefault(job))) board = BetrayalBoard.Read(null, null);
        return Snapshot(board, job) is { } raid
            ? new() { [Key] = JsonSerializer.Serialize(raid with { Invited = true, Level = level }) } : null;
    }

    static Raid? Snapshot(BetrayalBoard board, Job job)
    {
        int leader = board.Leaders.GetValueOrDefault(job);
        var members = board.Available().Where(m => m.Job == job).OrderByDescending(m => m.Row == leader).ToArray();
        if (members.Length == 0 || members[0].Row != leader || members.Any(m => Monsters.Find(m.Variety) is not { Supported: true }))
            return null;
        return new(Guid.NewGuid(), job, leader, members);
    }

    internal static MapDevice.MapArea? Area(Job job, int progressLevel = 0)
    {
        if (ClientTables.TableOrEmpty("BetrayalJobs").Row((int)job)?.IntOrNull("WorldAreasKey") is not int row
            || ClientTables.TableOrEmpty("WorldAreas").Row(row) is not { } area
            || area.Text("Id") is not { } id || area.Text("Name") is not { } name || !ServerLevels.Supported.Contains(id)) return null;
        int level = progressLevel > 0 ? progressLevel : area.Int("AreaLevel");
        return new((ushort)area.Int("HASH16"), id, name, Math.Clamp(level - 67, 1, 16))
        {
            Level = level, UsesAtlas = false, TierStats = false, IsMapArea = false,
        };
    }

    // The client indexes its error table by result + 1 (0x14039a820).
    enum Access : byte { Ready, Busy, NotOwner, NoJun, Town, Insufficient, NoRoom, Locked = 10 }

    // WorldAreas 2_9_town grants QuestFlags 1501. Jun and device portals
    // both check the character's first visit to Act 9 Highgate since 3.27.
    static bool ReachedHighgate(Player player) => ClientHasQuestFlag(player, "Visited-9_town");
    const string HighgateRequired = "You must enter Highgate in Act 9 before raiding a Safehouse.";

    internal static string? PortalRefusal(Player player, MapDevice.OpenMap map) =>
        map.ContentData?.ContainsKey(Key) == true && !ReachedHighgate(player) ? HighgateRequired : null;

    static async ValueTask<Access> Location(Player player)
    {
        if (InTown(player)) return Access.Town;
        if (!ReachedHighgate(player)) return Access.Locked;
        if (MapDevices.IsMapArea(player.Layout.Hash))
        {
            // No mission in a Mirage (BetrayalEncounter), so no Jun to open the safehouses.
            if (IsRecreatedArea(player)) return Access.NoJun;
            var owner = MapRunOf(player)?.Owner ?? player.Instance.ContentState.GetValueOrDefault("Betrayal.owner");
            if (!string.Equals(owner, CharacterName(player), StringComparison.OrdinalIgnoreCase))
                return Access.NotOwner;
            if (Current(player) != null || !Investigation.RegisterJun(player)) return Access.NoJun;
            if (!ClientHasQuestFlag(player, BetrayalEncounter.CompleteFlag)) return Access.Locked;
            return FieldOf(player) == null ? Access.Ready : Access.Busy;
        }
        if (!OwnHideout(player)) return Access.NotOwner;
        if (MapDeviceHere(player) is null || MapDevice.OpenPortalsFromDevice is null) return Access.Locked;
        lock (player.Npcs)
            if (!player.Npcs.Values.Any(n => n.Npc.Id == "Metadata/NPC/League/Betrayal/BetrayalNinjaCopHideout"))
                return Access.NoJun;
        return await MissionDeviceAvailable(player) ? Access.Ready : Access.Busy;
    }

    static bool Eligible(BetrayalBoard board, Job job) => board.Intelligence.GetValueOrDefault(job) >= 100
        && board.Free(board.Leaders.GetValueOrDefault(job));

    // 0x1421bb9a0 reads five raw little-endian u32 values. Row 0 has the -1 sentinel; rows 1..4 are the divisions.
    internal static async ValueTask<uint[]> AvailabilityValues(Player player, BetrayalBoard board)
    {
        var location = await Location(player);
        var results = new uint[5];
        results[0] = uint.MaxValue;
        for (var job = Job.Fortification; job <= Job.Research; job++)
            results[(int)job] = (uint)(location != Access.Ready ? location : !Eligible(board, job) ? Access.Insufficient
                : Area(job) is null ? Access.Locked : Access.Ready);
        return results;
    }

    internal static async ValueTask<byte[]> Availability(Player player, BetrayalBoard board) =>
        InstanceBetrayal.Availability(await AvailabilityValues(player, board));

    // The native button sends a BetrayalJobs row. Keep the earned intelligence until the leader is actually dealt with.
    public static async Task<bool> Open(Player player, byte[] bytes)
    {
        if (bytes is not [_, _, >= 1 and <= 4] || player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        var job = (Job)bytes[2];
        async Task<bool> Reply(Access result)
        {
            await Send(player, new LoginWriter().U16(0x0253).U8((byte)result).ToArray(), $"0x0253 {job} raid: {result}");
            return true;
        }
        var access = await Location(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (access == Access.Locked && !ReachedHighgate(player)) await PlayerOf(player).Tell(HighgateRequired);
        if (access != Access.Ready) return await Reply(access);
        var board = BetrayalBoard.Load(player);
        if (Area(job, board.AreaLevel(job, LeagueFor(player).HardMode)) is not { } area)
            return await Reply(Access.Locked);
        if (!Eligible(board, job)) return await Reply(Access.Insufficient);
        if (Snapshot(board, job) is not { } raid) return await Reply(Access.Locked);
        raid = raid with { Level = area.Level };
        var gates = MapDevices.IsMapArea(player.Layout.Hash) ? Positions(player) : null;
        if (gates is { Length: 0 }) return await Reply(Access.NoRoom);
        if (!BetrayalBoard.Change(player, b =>
        {
            if (b.Revision != board.Revision) return false;
            b.RaidTokens[raid.Job] = raid.Token;
            return true;
        })) return await Reply(Access.Insufficient);
        var data = new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(raid) };
        bool opened = gates != null ? await OpenField(player, raid, area.Hash16, gates)
            : MapDevice.OpenPortalsFromDevice is { } open && await open(player, area, MapMods.None, data, MapDevice.PortalCount) != null;
        if (!opened)
        {
            BetrayalBoard.Change(player, b =>
            {
                if (!b.Owns(raid)) return false;
                if (board.RaidTokens.TryGetValue(raid.Job, out var prior)) b.RaidTokens[raid.Job] = prior;
                else b.RaidTokens.Remove(raid.Job);
                return true;
            });
            return await Reply(Access.NoRoom);
        }
        await Reply(Access.Ready);
        await PlayerOf(player).Tell("Defeat the Safehouse leader to unlock the reward chests.");
        return true;
    }

    internal static bool IsRaid(Player player) => MapRunOf(player)?.ContentData?.ContainsKey(Key) == true;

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

    // 3.29 doubled average scarab chest quantities. Use the estimated means
    // for each rank, including when a missing chest has to pay out directly.
    static int ChestCount(Player player, Member member)
    {
        int rank = Math.Max(1, member.Rank);
        bool scarabs = LeagueFor(player).HardMode
            ? RuthlessRewards.Scarab(member) != null : BetrayalRewards.Scarab(member) != null;
        return scarabs ? 2 * (Math.Min(rank, 3) + 1) : rank;
    }

    internal static async Task CreateChest(Player player, BetrayalRun run)
    {
        if (run.Cache != 0) return;
        if (run.Plan.RewardCell is not { } cell || BetrayalRewards.Chest(run.Plan.Member, LeagueFor(player).HardMode) is not { } chest)
        {
            await BetrayalRewards.Drop(player, run, ChestCount(player, run.Plan.Member));
            return;
        }
        if (await Cadiro.Create(player, run, cell)) return;
        if (!LeagueFor(player).HardMode && run.Plan.Member is { Job: Job.Transportation, Id: "Haku" }
            && StrongboxCatalog.RollUnique(run.Level, AreaRng(player)) is { } special)
        {
            var request = new MapStrongboxes.SpawnRequest(cell.X, cell.Y, null, run.Level, MapMods.None)
                { Unique = special.Unique.Id, MapOwnerOnly = true };
            if (await MapStrongboxes.SpawnAt(player, [request], AreaRng(player)) > 0) return;
        }
        var obj = new QuestObject(cell.X, cell.Y, chest.Components, Model: chest.Model) { InteractionFlags = 1 };
        var id = player.Instance.World.TakeObjectId();
        var objects = player.Area.Objects;
        try
        {
            if (await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(chest.Type), obj.Blob()),
                $"0x02bb {run.Plan.Member.Id} reward chest 0x{id:x} at {cell}", awaitBirth: false))
            {
                run.Cache = id;
                return;
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            // A direct create can already be retained for re-entry when the write
            // fails. Bind that exact chest, or let the next runner create it once.
            if (objects.Has(id)) run.Cache = id;
            else run.After(0, BetrayalRun.Due.Cache);
            throw;
        }
        await BetrayalRewards.Drop(player, run, ChestCount(player, run.Plan.Member));
    }

    internal static bool Trapped(Member member, bool hardMode) =>
        ClientTables.TableOrEmpty("BetrayalTraitorRewards").Any(row =>
            row.IntOrNull("BetrayalTargetsKey") == member.Row && row.IntOrNull("BetrayalJobsKey") == (int)member.Job
            && row.IntOrNull("BetrayalRanksKey") == member.Rank
            && row.TextOrNull(hardMode ? "Description2" : "Description")?.Contains("Trapped Chests", StringComparison.Ordinal) == true);

    // BetrayalTraitorRewards identifies trapped caches, but does not give the relative weights
    // of chest spells and guard waves. Use the ordinary chest daemons, or the division's guards.
    // All eight have default SpawnWeight 1000 in Mods. One equal slot for the guard wave is tuning.
    internal static readonly string[] Traps = ["ChestIceNova", "ChestExplosion", "ChestFreeze", "ChestIgnite",
        "ChestRandomCurse", "ChestFireStorm", "ChestLightningStorm", "ChestPoisonCloud"];

    static async Task Ambush(Player player, BetrayalRun run, (int X, int Y) cell)
    {
        var (melee, ranged) = run.Plan.Member.Job switch
        {
            Job.Fortification => ("Metadata/Monsters/LeagueBetrayal/BetrayalSkeletonMeleeSiegeGuard",
                "Metadata/Monsters/LeagueBetrayal/BetrayalSkeletonRangedSiegeGuard"),
            Job.Research => ("Metadata/Monsters/LeagueBetrayal/LaboratoryScientist1Safehouse_",
                "Metadata/Monsters/LeagueBetrayal/LaboratoryScientist2Safehouse"),
            _ => ("Metadata/Monsters/LeagueBetrayal/BetrayalOriathBlackguardMelee1",
                "Metadata/Monsters/LeagueBetrayal/BetrayalOriathBlackguardRanged"),
        };
        var layout = player.Layout;
        bool Floor(int x, int y) => (uint)x < layout.GridW && (uint)y < layout.GridH
            && layout.WalkableFor(x, y, 1) && !player.Barrier.Contains((x, y));
        int count = 2 + run.Plan.Member.Rank;
        for (int i = 0; i < count; i++)
        {
            if (Monsters.Find(i % 2 == 0 ? melee : ranged) is not { Supported: true } guard) continue;
            double angle = Math.Tau * i / count;
            var target = (cell.X + (int)Math.Round(Math.Cos(angle) * 9), cell.Y + (int)Math.Round(Math.Sin(angle) * 9));
            if (BetrayalPlan.Snap(Floor, target, 6) is { } at)
                await SpawnMonster(player, guard, run.Level, MonsterRarity.Normal, at.X, at.Y);
        }
    }

    internal static async Task OpenChest(Player player, BetrayalRun run, Action persist)
    {
        uint id = run.Cache;
        if (id == 0 || run.Plan.Raid == null) return;
        if (await BetrayalEncounter.OpenCraft(player, run)) return;
        // The encounter gate covers consumption and every ground item. A disconnect
        // or module reload during the opening clip cannot lose or repeat the payout.
        var placed = BetrayalRewards.Place(player, run, ChestCount(player, run.Plan.Member), fromChest: true);
        if (placed.Count == 0) return;
        run.Cache = 0;
        persist();
        await PresentDrops(player, placed, ChestAnimations.ChestDropDelaySeconds, () => ChestAnimations.Open(player, id));
        await Trap(player, run, id);
    }

    internal static async Task Trap(Player player, BetrayalRun run, uint id)
    {
        if (run.Plan.RewardCell is { } cell && Trapped(run.Plan.Member, LeagueFor(player).HardMode))
        {
            int roll = AreaRng(player).Next(Traps.Length + 1);
            if (roll == Traps.Length || !await MapStrongboxes.TriggerChestTrap(player, id, cell, Traps[roll]))
                await Ambush(player, run, cell);
        }
    }
}
