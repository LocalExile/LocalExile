using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Blight;

/// <summary>One spawned Blight reward chest (lane cyst/pustule/sack, Blightheart GigaChest, or Templar Ingenuity salvaged tower).</summary>
public sealed class BlightChestState
{
    public uint Id;
    public int Lane;
    public int X, Y;
    public string ChestType = "";
    public string RewardId = "";
    public bool Opened;
    public bool IsLucky;
    public bool IsGiga;
    public bool IsSalvagedTower;
    public int SalvagedRank;
    public int ReopenCount;
}

/// <summary>
/// Spawns end-of-lane Blight reward chests (<c>BlightChestTypes</c> / <c>BlightRewardTypes</c>), Blightheart <c>GigaChest</c>,
/// and Templar Ingenuity salvaged tower chests (<c>BlightTowerChestRank1..4</c>) on victory; bursts banked monster drops at
/// the pump (lootsplosion); handles Lucky chests, Bounty re-opening, Oil tier upgrades, Blooming Blight-ravaged map drops,
/// Oil Extractor drops, and Blight Unique / Stranglegasp drops.
/// </summary>
public static class BlightChests
{
    /// <summary>Base chests spawned per lane on victory (2 in regular maps/campaign, 3 in Blighted/Blight-ravaged maps).</summary>
    public const int ChestsPerLane = 2, BlightedChestsPerLane = 3;

    const int MaxReopensPerChest = 5;
    const string CordBeltId = "Metadata/Items/Belts/BeltFaridun";

    /// <summary>3.27.0: "Opening a Blight chest now opens other Blight chests within 1.5 metres" (10 cells per metre).</summary>
    public const int ClusterOpenRadius = 15;

    static readonly string[] BlightUniqueNames =
    [
        "Sporeguard",
        "The Stampede",
        "Breathstealer",
        "Cowl of the Cryophile",
        "Cowl of the Ceraunophile",
        "Cowl of the Thermophile",
    ];

    static readonly (string Id, int Weight)[] StandardRewards =
    [
        ("Blight", 18),
        ("Currency", 14),
        ("Generic", 12),
        ("Armour", 10),
        ("Weapon", 10),
        ("Trinkets", 10),
        ("Gems", 8),
        ("Maps", 8),
        ("Uniques", 6),
        ("DivinationCards", 6),
        ("Essences", 6),
        ("Fragments", 5),
        ("Scarabs", 5),
        ("Harbinger", 4),
        ("Breach", 4),
    ];

    static readonly (string Id, int Weight)[] HardModeRewards =
    [
        ("HardModeBlight", 22),
        ("HardModeGeneric", 18),
        ("HardModeCurrency", 14),
        ("HardModeArmour", 12),
        ("HardModeWeapon", 12),
        ("HardModeTrinkets", 10),
        ("HardModeGems", 8),
        ("HardModeMaps", 8),
    ];

    /// <summary>Lane reward category weights from <c>drop_reward_pools</c> (entry_id = category Id); the literal tables above
    /// are the fallback when the pool is missing.</summary>
    static (string Id, int Weight)[] CategoryTable(bool hardMode)
    {
        var rows = LootConstants.RewardPool(hardMode ? "blight_chest_categories_hardmode" : "blight_chest_categories");
        if (rows is null) return hardMode ? HardModeRewards : StandardRewards;
        return [.. rows.Select(r => (r.EntryId, Math.Max(1, (int)Math.Round(r.Weight))))];
    }

    static string PickAnyCategory(Random rng)
    {
        var table = CategoryTable(false);
        return table[rng.Next(table.Length)].Id;
    }

    static (string Id, double Weight)[] RewardCurrency =
        [.. ItemDrops.Currency.Where(c => !c.Id.EndsWith("/CurrencyIdentification", StringComparison.Ordinal) && !c.Id.EndsWith("/CurrencyPortal", StringComparison.Ordinal))];

    /// <summary>Assigns a reward category Id per lane (guaranteeing at least one Blight oil/map lane, scaled by Atlas oil/blight reward weight stats).</summary>
    public static Dictionary<int, string> PickLaneRewards(int laneCount, bool hardMode, IReadOnlyDictionary<uint, int> areaStats, Random rng)
    {
        var result = new Dictionary<int, string>();
        if (laneCount <= 0) return result;
        var baseTable = CategoryTable(hardMode);
        int blightBonusPct = areaStats.GetValueOrDefault(Stat.MapBlightEncounterBlightRewardTypeChancePlusPct)
            + areaStats.GetValueOrDefault(Stat.MapBlightEncounterOilRewardChancePlusPct);
        var weighted = baseTable.Select(x =>
            (x.Id, Weight: x.Id.EndsWith("Blight", StringComparison.Ordinal)
                ? Math.Max(1, x.Weight * (100 + Math.Max(0, blightBonusPct)) / 100)
                : x.Weight)).ToArray();
        int totalWeight = weighted.Sum(x => x.Weight);
        int guaranteedBlightLane = rng.Next(laneCount);
        for (int i = 0; i < laneCount; i++)
        {
            if (i == guaranteedBlightLane)
            {
                result[i] = hardMode ? "HardModeBlight" : "Blight";
                continue;
            }
            int roll = rng.Next(totalWeight);
            string picked = weighted[0].Id;
            foreach (var (id, w) in weighted)
            {
                if ((roll -= w) < 0) { picked = id; break; }
            }
            result[i] = picked;
        }
        return result;
    }

    /// <summary>Picks an authentic BlightChestTypes Chests.Id matching a reward category (using BlightMushrunes /
    /// BlightInfectedMaps for Blight lanes, never BlightTowerChest which is reserved for Templar Ingenuity).</summary>
    public static string PickChestType(string rewardId, bool uberBlighted, Random rng)
    {
        string key = rewardId.Replace("HardMode", "", StringComparison.Ordinal);
        if (key is "Faridun" or "FaridunBossWave")
        {
            string faridunChest = key == "Faridun" ? "Metadata/Chests/BlightFaridunChest" : "Metadata/Chests/BlightFaridunBossChest";
            if (BlightTables.Chests.Any(c => c.Id == faridunChest)) return faridunChest;
            key = "Blight";
        }
        if (key == "Blight")
        {
            var blightChests = BlightTables.Chests.Where(c =>
                (c.Id.Contains("Mushrune", StringComparison.OrdinalIgnoreCase)
                    || c.Id.Contains("BlightInfectedMaps", StringComparison.OrdinalIgnoreCase))
                && !c.Id.Contains("BlightTowerChest", StringComparison.OrdinalIgnoreCase)).ToList();
            if (uberBlighted)
            {
                var ravaged = blightChests.Where(c => c.Id.Contains("BlightRavaged", StringComparison.OrdinalIgnoreCase)
                    || c.Id.Contains("Uber", StringComparison.OrdinalIgnoreCase)).ToList();
                if (ravaged.Count > 0) return ravaged[rng.Next(ravaged.Count)].Id;
            }
            if (blightChests.Count > 0) return blightChests[rng.Next(blightChests.Count)].Id;
            return BlightTables.BlightChestBaseType;
        }
        string prefix = key switch
        {
            "Currency" => "Metadata/Chests/BlightCurrency",
            "Uniques" => "Metadata/Chests/BlightUnique",
            "Gems" => "Metadata/Chests/BlightGems",
            "Maps" => "Metadata/Chests/BlightMaps",
            "Trinkets" => "Metadata/Chests/BlightTrinkets",
            "Armour" => "Metadata/Chests/BlightArmour",
            "Weapon" => "Metadata/Chests/BlightWeapon",
            "Harbinger" => "Metadata/Chests/BlightHarbinger",
            "Breach" => "Metadata/Chests/BlightBreach",
            "Essences" or "Essences2" => "Metadata/Chests/BlightEssence",
            "Fragments" => "Metadata/Chests/BlightFragment",
            "Scarabs" => "Metadata/Chests/BlightScarab",
            "Fossils" => "Metadata/Chests/BlightDelve",
            "DivinationCards" => "Metadata/Chests/BlightDivination",
            _ => "Metadata/Chests/BlightGeneric",
        };
        var matching = BlightTables.Chests.Where(c => c.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matching.Count > 0) return matching[rng.Next(matching.Count)].Id;
        var generic = BlightTables.Chests.Where(c => !c.Id.Contains("BlightTowerChest", StringComparison.OrdinalIgnoreCase)).ToList();
        if (generic.Count > 0) return generic[rng.Next(generic.Count)].Id;
        return BlightTables.BlightChestBaseType;
    }

    static QuestObjectTypes.Info? ResolveChestInfo(string chestType)
    {
        string fallback = chestType.Contains("BlightTowerChest", StringComparison.OrdinalIgnoreCase)
            ? BlightTables.BlightTowerChestBaseType
            : BlightTables.BlightChestBaseType;
        var info = QuestObjectTypes.Find(chestType) ?? QuestObjectTypes.Find(fallback);
        return info is not null && QuestObject.CanSerialize(info.Components) ? info : null;
    }

    static QuestObject BuildChestObject(BlightChestState chest, QuestObjectTypes.Info info) =>
        new(chest.X, chest.Y, info.Components, 0f, null, null,
            TransitionState: (byte)Math.Clamp(chest.Opened ? 2 : 1, 1, Math.Max(1, info.States)), Opened: chest.Opened);

    /// <summary>Computes chest count for one lane honoring Blighted/Blight-ravaged Map IIQ scaling (25% / 50%),
    /// Violet Oil / Atlas additional chest chance, and flat additional lane chests.</summary>
    public static int ComputeLaneChestCount(Defence d, IReadOnlyDictionary<uint, int> areaStats, Random rng)
    {
        int baseCount = d.Blighted || d.UberBlighted ? BlightedChestsPerLane : ChestsPerLane;
        int flatExtra = Math.Max(0, areaStats.GetValueOrDefault(Stat.MapBlightLaneAdditionalChests));
        int extraPct = Math.Max(0, areaStats.GetValueOrDefault(Stat.MapBlightLaneAdditionalChestChancePct));
        // Blighted Maps apply 25% of map IIQ to chest count; Blight-ravaged Maps apply 50%!
        if (d.Blighted || d.UberBlighted)
        {
            int mapIiq = Math.Max(0, areaStats.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct));
            int scaledIiqPct = d.UberBlighted
                ? mapIiq / Math.Max(1, (int)LootConstants.Get("blight.chest.ravaged_map_iiq_divisor", 2))
                : mapIiq / Math.Max(1, (int)LootConstants.Get("blight.chest.blighted_map_iiq_divisor", 4));
            extraPct += scaledIiqPct;
        }
        int total = baseCount + flatExtra + (extraPct / 100);
        if (extraPct % 100 > 0 && rng.Next(100) < (extraPct % 100)) total++;
        return Math.Max(1, total);
    }

    /// <summary>Bursts the monster drops banked during the defence (<see cref="BlightEncounter.BankPumpLoot"/>)
    /// around the pump, whether the encounter was won or lost. <paramref name="area"/>, <paramref name="instance"/> and
    /// <paramref name="layout"/> are the pump's, captured before the encounter's end awaited anything: the player who ended
    /// it may have left since. The burst is shown by that player while still there, else by another player in the area;
    /// with nobody left the items still land on the instance's ground (seen on re-entry).</summary>
    public static async Task BurstPumpLoot(Player player, Defence d, GameArea area, InstanceState instance, AreaLayout layout)
    {
        bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area);
        List<(Item Item, string? Killer)> banked;
        lock (d)
        {
            banked = [.. d.BankedPumpLoot.Select(i => (i, d.BankedPumpKillers.GetValueOrDefault(i)))];
            d.BankedPumpLoot.Clear();
            d.BankedPumpKillers.Clear();
        }
        if (banked.Count == 0 || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var actor = DeathBursts.Actor(player, instance.PlayersExcept(player.Id), Here);
        Player[] present = [.. instance.PlayersExcept(player.Id).Prepend(player).Where(Here)];
        Player? Live(string? name) => name is null ? null
            : Array.Find(present, p => string.Equals(p.Character.Name, name, StringComparison.OrdinalIgnoreCase));
        // each item is dropped by its killer while still here (ground allocation), else by whoever shows the burst, else
        // under the killer's name (the instance ground hands it to that character later, also when the shower's loot is
        // refused); a mod refusing loot to a present player keeps only that player's own items off the ground (a
        // name-owned item is checked when its owner enters). Drops are stacked across the defence so a currency dropped
        // one at a time by many monsters falls as its stacks.
        var items = new List<(Item Item, object? By)>();
        var catalog = ItemsFor(player);
        foreach (var group in banked.GroupBy(b => b.Killer ?? "", StringComparer.OrdinalIgnoreCase))
        {
            string? killer = group.Key.Length == 0 ? null : group.Key;
            var by = BurstOwner(Live(killer), actor, killer, GameEvents.AllowsLoot);
            if (by is Player refused && !GameEvents.AllowsLoot(refused)) continue;
            var drops = new List<ItemDrops.Drop>();
            foreach (var b in group)
            {
                if (catalog.ByHash(b.Item.TypeHash) is { } type) drops.Add(new ItemDrops.Drop(b.Item, type));
                else items.Add((b.Item, by));
            }
            foreach (var drop in ItemDrops.Stacked(drops)) items.Add((drop.Item, by));
        }
        var placed = PlaceItemsAround(instance, layout, ItemsFor(player), d.Cell.X, d.Cell.Y, items, "Blight pump lootsplosion",
            actor is null ? Random.Shared : AreaRng(actor));
        var failed = new HashSet<Player>();
        bool CanShow(Player p) => !failed.Contains(p) && Here(p);
        foreach (var (id, ground, log) in placed)
        {
            // a viewer that leaves or whose send fails mid-burst hands the rest to another player still here
            while (actor is not null)
            {
                if (!CanShow(actor)) { actor = DeathBursts.Actor(actor, instance.PlayersExcept(actor.Id), CanShow); continue; }
                try { await SendGroundItem(actor, id, ground, log, justDropped: true); break; }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { failed.Add(actor); }
            }
            if (actor is null) break;  // nobody left: the rest is seen on re-entry
        }
    }

    /// <summary>Who a banked item is dropped by: its killer while present, else the player showing the burst (unless a
    /// mod refuses them loot and the killer is known), else the killer's name; null with neither.</summary>
    internal static object? BurstOwner<T>(T? live, T? actor, string? killer, Func<T, bool> allowsLoot) where T : class =>
        live ?? (actor is not null && (killer is null || allowsLoot(actor)) ? actor : (object?)killer);

    /// <summary>Spawns victory reward chests (standard/Blighted lane chests, Blightheart GigaChest, or Templar Ingenuity
    /// salvaged tower chests).</summary>
    public static async Task SpawnVictoryChests(Player player, Defence d,
        Func<Player, Func<Player, Task>, Task> shared,
        Func<Player, IReadOnlyList<Player>> membersOf)
    {
        if (d.Plan is not { } plan || plan.Lanes.Count == 0) return;
        var rng = AreaRng(player);
        var areaStats = BlightEncounter.AreaStats(player);
        bool giga = areaStats.GetValueOrDefault(Stat.MapGigaBlightEncounters) > 0;
        bool towersAreChests = areaStats.GetValueOrDefault(Stat.MapBlightTowersAreChests) > 0;
        int luckyBudget = Math.Max(0, areaStats.GetValueOrDefault(Stat.BlightedMapChestRewardLuckyCount));
        var created = new List<BlightChestState>();

        lock (d)
        {
            if (d.Chests.Count > 0) return;

            if (giga)
            {
                // Blight Scarab of the Blightheart: replaces standard lane chests with one giant Blighted Chest scaling with kills!
                var cell = player.Layout.Near((d.Cell.X + 6, d.Cell.Y + 6));
                var gigaChest = new BlightChestState
                {
                    Id = player.Instance.World.TakeObjectId(),
                    Lane = 0,
                    X = cell.X,
                    Y = cell.Y,
                    ChestType = PickChestType("Blight", d.UberBlighted, rng),
                    RewardId = Program.LeagueFor(player).HardMode ? "HardModeBlight" : "Blight",
                    IsLucky = luckyBudget > 0,
                    IsGiga = true,
                };
                d.Chests[gigaChest.Id] = gigaChest;
                created.Add(gigaChest);
            }
            else
            {
                int bonusBossChests = d.ExtraBossChests;
                for (int lane = 0; lane < plan.Lanes.Count; lane++)
                {
                    var end = plan.Lanes[lane].End;
                    string rewardId = d.LaneRewards.GetValueOrDefault(lane, "Generic");
                    int perLane = ComputeLaneChestCount(d, areaStats, rng);
                    if (bonusBossChests > 0 && d.BossLanes.Contains(lane))
                    {
                        perLane++;
                        bonusBossChests--;
                    }
                    for (int k = 0; k < perLane; k++)
                    {
                        double angle = k * (Math.Tau / Math.Max(1, perLane)) + lane * 0.7;
                        var cell = player.Layout.Near((end.X + (int)Math.Round(Math.Cos(angle) * 5), end.Y + (int)Math.Round(Math.Sin(angle) * 5)));
                        var chest = new BlightChestState
                        {
                            Id = player.Instance.World.TakeObjectId(),
                            Lane = lane,
                            X = cell.X,
                            Y = cell.Y,
                            ChestType = PickChestType(rewardId, d.UberBlighted, rng),
                            RewardId = rewardId,
                        };
                        d.Chests[chest.Id] = chest;
                        created.Add(chest);
                    }
                }
                // Distribute Lucky chest budget randomly across spawned lane chests (Azure/Crimson/Opalescent Oil + Epidemiology).
                if (luckyBudget > 0 && created.Count > 0)
                {
                    var indices = Enumerable.Range(0, created.Count).OrderBy(_ => rng.Next()).Take(Math.Min(luckyBudget, created.Count));
                    foreach (int idx in indices) created[idx].IsLucky = true;
                }
            }

            // Atlas Notable Templar Ingenuity (map_blight_towers_are_chests): built towers become Salvaged Tower Chests (Rank 1..4)!
            if (towersAreChests)
            {
                foreach (var spot in d.Spots.Values)
                {
                    if (spot.Row <= 0 || spot.Row >= BlightTables.Towers.Count) continue;
                    int rank = Math.Clamp(BlightTowers.TierNumberOf(BlightTables.Towers[spot.Row]), 1, 4);
                    var cell = player.Layout.Near((spot.X, spot.Y));
                    var salvaged = new BlightChestState
                    {
                        Id = player.Instance.World.TakeObjectId(),
                        Lane = -1,
                        X = cell.X,
                        Y = cell.Y,
                        ChestType = BlightTables.SalvagedTowerChests[rank - 1],
                        RewardId = "Blight",
                        IsSalvagedTower = true,
                        SalvagedRank = rank,
                    };
                    d.Chests[salvaged.Id] = salvaged;
                    created.Add(salvaged);
                }
            }
        }

        foreach (var chest in created)
            await ShowChest(player, chest, shared, membersOf);
    }

    /// <summary>Creates a chest object in the area (and blocks walking on it).</summary>
    public static async Task ShowChest(Player player, BlightChestState chest,
        Func<Player, Func<Player, Task>, Task> shared,
        Func<Player, IReadOnlyList<Player>> membersOf)
    {
        if (ResolveChestInfo(chest.ChestType) is not { } info) return;
        if (player.Area.Objects.Has(chest.Id))
        {
            if (info.Blocking && !chest.Opened)
                player.SetObjectBlocker(chest.Id, chest.X, chest.Y, Math.Max(1, info.Size), info.ActorOrChest,
                    collisionRadius: null, blocks: null, phased: true);
            return;
        }
        byte[] blob = BuildChestObject(chest, info).Blob();
        uint hash = InstanceEntities.ObjectTypeHash(chest.ChestType);
        await shared(player, member => SendWorldCreate(member, chest.Id, () => InstanceEntities.CreateObject(chest.Id, hash, blob),
            $"0x02bb Blight chest 0x{chest.Id:x} ({chest.RewardId}{(chest.IsGiga ? ", Giga" : "")}{(chest.IsLucky ? ", Lucky" : "")}) at ({chest.X}, {chest.Y})",
            wake: true, awaitBirth: false));
        if (info.Blocking && !chest.Opened)
            foreach (var member in membersOf(player))
                member.SetObjectBlocker(chest.Id, chest.X, chest.Y, Math.Max(1, info.Size), info.ActorOrChest,
                    collisionRadius: null, blocks: null, phased: true);
    }

    /// <summary>Handles clicking an unopened Blight reward chest: walks up, opens it, drops themed loot, and handles
    /// Bounty / Epidemiology re-closing (<c>map_blight_chest_close_after_opening_chance_%</c>).</summary>
    public static async Task<bool> UseChest(Player player, Run run, InstanceTransfer.UseSkillOnObject use, double requestedAt,
        Func<Player, Func<Player, Task>, Task> shared,
        Func<Player, IReadOnlyList<Player>> membersOf,
        Action<Player, Run> save,
        Func<Player, Defence, Task>? onChestOpened = null)
    {
        Defence? owner = null;
        BlightChestState? chest = null;
        lock (run.Gate)
            foreach (var d in run.Defences)
                lock (d)
                    if (d.Chests.TryGetValue(use.TargetId, out var c)) { owner = d; chest = c; break; }
        if (owner is null || chest is null) return false;
        // The durable Opened check runs under ChestOpenGate after the walk-up: another click may be committing a cluster
        // (before its save settles) and must not observe pre-save state as final.
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InGracePeriod(player)) return true;

        var info = ResolveChestInfo(chest.ChestType);
        int reach = Math.Max(2, info?.Size ?? 2);
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, chest.X, chest.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: chest.Id), null,
                still: () => PlayerActionCurrent(player, action));
        try
        {
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (chest.X, chest.Y), reach)) return true;

            await owner.ChestOpenGate.WaitAsync();
            try
            {
                if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                    return true;
                var rng = AreaRng(player);
                var areaStats = BlightEncounter.AreaStats(player);
                int reopenChance = Math.Clamp(areaStats.GetValueOrDefault(Stat.MapBlightChestCloseAfterOpeningChancePct), 0, 80);

                uint oldId = use.TargetId;
                List<(BlightChestState Live, BlightChestState Next, bool Reopened)> batch = [];
                lock (owner)
                {
                    if (!owner.Chests.TryGetValue(oldId, out var live) || live.Opened) return true;
                    var candidates = new List<BlightChestState> { live };
                    foreach (var other in owner.Chests.Values)
                    {
                        if (other.Opened || other.Id == oldId) continue;
                        long dx = other.X - live.X, dy = other.Y - live.Y;
                        if (dx * dx + dy * dy > ClusterOpenRadius * ClusterOpenRadius) continue;
                        candidates.Add(other);
                    }
                    foreach (var other in candidates)
                    {
                        bool reopen = reopenChance > 0 && other.ReopenCount < MaxReopensPerChest && rng.Next(100) < reopenChance;
                        var next = new BlightChestState
                        {
                            Id = other.Id,
                            Lane = other.Lane,
                            X = other.X,
                            Y = other.Y,
                            ChestType = other.ChestType,
                            RewardId = other.RewardId,
                            Opened = !reopen,
                            IsLucky = other.IsLucky,
                            IsGiga = other.IsGiga,
                            IsSalvagedTower = other.IsSalvagedTower,
                            SalvagedRank = other.SalvagedRank,
                            ReopenCount = reopen ? other.ReopenCount + 1 : other.ReopenCount,
                        };
                        batch.Add((other, next, reopen));
                    }
                }
                // Roll every chest's loot before mutating state or awaiting: a roll failure leaves the batch untouched.
                var rolled = new List<(BlightChestState Live, BlightChestState Next, bool Reopened, List<Item> Items)>(batch.Count);
                foreach (var (live, nextState, reopened) in batch)
                    rolled.Add((live, nextState, reopened, RollChestLoot(player, owner, nextState)));
                // Commit all chest states atomically and persist them before any ground item, animation or notification.
                // A failed save restores the previous states and leaves no loot on the ground to duplicate.
                lock (owner)
                {
                    foreach (var (live, nextState, _, _) in rolled) owner.Chests[live.Id] = nextState;
                }
                try { save(player, run); }
                catch
                {
                    lock (owner)
                    {
                        foreach (var (live, _, _, _) in rolled) owner.Chests[live.Id] = live;
                    }
                    throw;
                }
                var placed = new List<(uint Id, WorldItemObject Ground, string Log)>();
                bool anyOpened = false;
                foreach (var (live, _, _, items) in rolled)
                {
                    if (items.Count > 0)
                        placed.AddRange(PlaceItemsAround(player, live.X, live.Y, items,
                            $"Blight chest 0x{live.Id:x} ({live.RewardId})", rng));
                }
                foreach (var (live, nextState, reopened, _) in rolled)
                {
                    var entryInfo = ResolveChestInfo(nextState.ChestType);
                    if (!reopened)
                    {
                        anyOpened = true;
                        foreach (var member in membersOf(player)) member.RemoveBlocker(live.Id);
                        if (entryInfo?.Components.ToList().IndexOf("MinimapIcon") is int miIdx and >= 0)
                            await shared(player, member => SendWorldRecord(member, live.Id, InstanceEntities.HideMinimapIcon(live.Id, (byte)miIdx), null));
                        await shared(player, member => ChestAnimations.Open(member, live.Id, openerId: player.Id));
                    }
                    else if (!live.IsSalvagedTower && entryInfo?.Components.Contains("Animated") == true)
                    {
                        // Reopened by Bounty/Epidemiology: keep the chest closed and clickable while playing the open clip.
                        await shared(player, member => ChestAnimations.PlayOpen(member, live.Id, 1));
                    }
                }
                if (placed.Count > 0)
                    await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds,
                        viewer => PresentPlacedLoot(viewer, placed));
                if (anyOpened && onChestOpened is not null)
                    await onChestOpened(player, owner);
            }
            finally { owner.ChestOpenGate.Release(); }
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    /// <summary>Rolls items for an opened Blight chest (supports Lucky double-rolls, GigaChest kill scaling,
    /// Salvaged Tower ranks, Oil Tier Upgrades, Blooming Blight-ravaged maps, Oil Extractors, and Blight Uniques).</summary>
    public static List<Item> RollChestItems(Player player, string rewardId, int level, Random rng,
        bool lucky = false, bool uberBlighted = false, bool giga = false, int gigaKills = 0, int salvagedRank = 0,
        bool blighted = false)
    {
        var areaStats = BlightEncounter.AreaStats(player);
        int rollsCount = 1 + Math.Max(0, areaStats.GetValueOrDefault(Stat.MapBlightChestsRepeatDropsCount));
        if (giga)
        {
            int bonus = areaStats.GetValueOrDefault(Stat.MapBlightGigaChestAdditionalRewards);
            rollsCount = Math.Clamp(3 + gigaKills / 15 + Math.Max(0, bonus), 3, 18);
        }
        else if (salvagedRank > 0)
        {
            rollsCount = Math.Clamp(salvagedRank, 1, 4);
        }

        bool corrupted = MapRunOf(player)?.Mods.Corrupted == true;
        var total = new List<Item>();
        for (int r = 0; r < rollsCount; r++)
        {
            // Blightheart GigaChest showers both guaranteed Blight oil/map rolls and mixed reward categories.
            string passReward = giga && r % 2 == 1
                ? PickAnyCategory(rng)
                : rewardId;
            var first = RollSingleChestPass(player, passReward, level, areaStats, uberBlighted, blighted, corrupted, rng);
            if (lucky)
            {
                var second = RollSingleChestPass(player, passReward, level, areaStats, uberBlighted, blighted, corrupted, rng);
                total.AddRange(ScoreLoot(second, player) > ScoreLoot(first, player) ? second : first);
            }
            else total.AddRange(first);
        }

        // Duplicate reward chance (map_blight_chest_duplicate_rewards_chance_permillage).
        int dupPerm = areaStats.GetValueOrDefault(Stat.MapBlightChestDuplicateRewardsChancePermillage);
        if (dupPerm > 0 && rng.Next(1000) < dupPerm)
            total.AddRange(total.Select(i => i with { }));

        return total;
    }

    static int ScoreLoot(IReadOnlyList<Item> items, Player player)
    {
        var catalog = ItemsFor(player);
        int score = items.Count * 10;
        foreach (var item in items)
        {
            if (item.Rarity == ItemRarity.Unique) score += 200;
            else if (item.Rarity == ItemRarity.Rare) score += 25;
            if (catalog.ByHash(item.TypeHash) is { } bt)
            {
                if (BlightTables.OilByItemId.TryGetValue(bt.Id, out var oil)) score += oil.Tier * oil.Tier * 15;
                if (item.Mods.Any(m => m.Hash == BlightTables.UberInfectedMapModHash)) score += 500;
                else if (item.Mods.Any(m => m.Hash == BlightTables.InfectedMapModHash)) score += 250;
            }
        }
        return score;
    }

    static List<Item> RollSingleChestPass(Player player, string rewardId, int level,
        IReadOnlyDictionary<uint, int> areaStats, bool uberBlighted, bool blighted, bool corrupted, Random rng)
    {
        var items = new List<Item>();
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);
        var league = Program.LeagueFor(player);

        string kind = rewardId.Replace("HardMode", "", StringComparison.Ordinal);
        int extraDropChance = areaStats.GetValueOrDefault(Stat.MapBlightChestPctChanceForAdditionalDrop);
        int baseCount = (int)LootConstants.Get("blight.chest.base_drop_count", 3) + (extraDropChance > 0 && rng.Next(100) < extraDropChance ? 1 : 0);

        switch (kind)
        {
            case "Blight":
            case "Faridun":
            case "FaridunBossWave":
            {
                // Oils from BlightCraftingItems weighted by tier, area level, Blight-ravaged bonus, and Atlas Oil tier-up chance.
                int oilBonusPct = areaStats.GetValueOrDefault(Stat.MapBlightChestOilChancePlusPct);
                int tierUpChance = areaStats.GetValueOrDefault(Stat.MapBlightOilsChanceToDropATierHigherPct);
                int oilRolls = rng.Next((int)LootConstants.Get("blight.chest.oil_rolls_min", 1), (int)LootConstants.Get("blight.chest.oil_rolls_max", 3) + 1) + (uberBlighted ? (int)LootConstants.Get("blight.chest.oil_rolls_ravaged_bonus", 2) : 0) + (oilBonusPct > 0 && rng.Next(100) < oilBonusPct ? 1 : 0);
                for (int i = 0; i < oilRolls; i++)
                    if (RollOil(catalog, level, rng, tierUpChance, uberBlighted, blighted, corrupted) is { } oil) items.Add(oil);

                // Chance for a Blighted Map (or Blight-ravaged Map if Blooming + T14+, or inside Blighted/Ravaged maps!).
                int blightedMapChance = (int)LootConstants.Get("blight.chest.blighted_map_chance_pct", 20) + areaStats.GetValueOrDefault(Stat.MapBlightChestBlightedMapChancePlusPct) / 5
                    + areaStats.GetValueOrDefault(Stat.MapBlightEncounterBlightedMapRewardChancePlusPct) / 5;
                if (level >= 68 && rng.Next(100) < Math.Clamp(blightedMapChance, (int)LootConstants.Get("blight.chest.blighted_map_chance_min_pct", 5), (int)LootConstants.Get("blight.chest.blighted_map_chance_max_pct", 95))
                    && RollBlightedMap(player, level, areaStats, uberBlighted, rng) is { } bmap)
                    items.Add(bmap);

                // shortcut: estimated 1% reward roll until retail drop rates are measured.
                if (uberBlighted && rng.Next(100) == 0
                    && BlightAnointing.RollDoubleAnointedAmulet(player, level, rng) is { } amulet)
                    items.Add(amulet);

                // Blight Uniques drop only in Blighted and Blight-ravaged maps (poewiki: "Can drop after completing a
                // Blight encounter in a Blighted map"); Stranglegasp exclusively in Blight-ravaged maps.
                if (level >= 68 && (blighted || uberBlighted) && RollBlightUnique(player, level, uberBlighted, rng) is { } unique)
                    items.Add(unique);

                // Mirage's Afarud lane (BlightRewardTypes Faridun/FaridunBossWave): the Blight oils above plus a Cord Belt (poewiki, Mirage).
                if (kind != "Blight" && rng.Next(100) < LootConstants.Get("blight.chest.faridun_cord_belt_chance_pct", 25)
                    && catalog.Find(CordBeltId) is { Supported: true } belt)
                {
                    var cord = ItemCatalog.Create(belt) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
                    if (!league.HardMode && cord.Rarity == ItemRarity.Normal && belt.Components.Contains("Mods"))
                        cord = rolls.Roll(cord, ItemRarity.Rare, rng) with { Identified = false };
                    items.Add(cord);
                }
                break;
            }
            case "Currency":
            {
                var candidates = RewardCurrency
                    .Select(c => (Type: catalog.Find(c.Id), c.Weight))
                    .Where(x => x.Type is { Supported: true } bt && bt.DropLevel <= level)
                    .ToList();
                double total = candidates.Sum(x => x.Weight);
                for (int i = 0; i < baseCount && candidates.Count > 0; i++)
                {
                    double pick = rng.NextDouble() * total;
                    var chosen = candidates[0];
                    foreach (var c in candidates) { chosen = c; if ((pick -= c.Weight) < 0) break; }
                    int stack = chosen.Weight >= LootConstants.Get("blight.chest.currency_multi_stack_weight_min", 50) ? rng.Next(1, (int)LootConstants.Get("blight.chest.currency_multi_stack_max", 2) + 1) : 1;
                    items.Add(ItemCatalog.Create(chosen.Type!) with { ItemLevel = (byte)level, StackSize = (ushort)Math.Min(chosen.Type!.MaxStack, stack) });
                }
                break;
            }
            case "Uniques":
            {
                var uniques = UniquesFor(player);
                var eligible = uniques.All
                    .Where(u => drops.IsDropEligibleUnique(u, level) && catalog.Find(u.BaseTypeId) is { } bt && ItemDrops.Droppable(bt) && bt.DropLevel <= level)
                    .ToList();
                for (int i = 0; i < Math.Max(1, baseCount - 1) && eligible.Count > 0; i++)
                    if (drops.PickUnique(eligible, rng) is { } u && uniques.Create(u, rng) is { } item)
                        items.Add(item with { ItemLevel = (byte)level, Identified = false });
                break;
            }
            case "Maps":
            {
                // Fixed Blight reward chests must NOT leak Area IIQ or Atlas map-drop chance via RollMapDropForKill.
                int tier = level >= 68 ? Math.Clamp(level - 67, 1, 16) : 0;
                int voidstones = tier > 0 ? System.Numerics.BitOperations.PopCount((uint)SocketedVoidstoneMask(player)) : 0;
                int count = Math.Max(1, (int)Math.Round(baseCount * Math.Max(LootConstants.Get("blight.chest.item_drop_multiplier_floor", 0.2), LeagueFor(player).Rules.ItemDropMultiplier)));
                if (tier > 0)
                {
                    var mapMods = global::Game.MapModsOf(player);
                    for (int i = 0; i < count; i++)
                        if (drops.Map(mapMods, global::MapInfluence.MapRollFor(player), level, MonsterRarity.Rare, tier, rng, voidstones: voidstones, chanceFactor: LootConstants.Get("blight.chest.map_chance_factor", 1000), tierUpgradePermillage: 0, increasedRarity: 0, corruptEightMods: false, nightmareChancePermyriad: 0,
                            elevatedRegion: mapMods?.ContentFlags.Contains(MapInfluence.ElevatedVoidstoneQuadrant) == true, equity: player.Instance is { } eqInst ? global::Game.LootStateOf(eqInst).Equity : null) is { } map)
                            items.Add(map.Item);
                }
                if (items.Count == 0) items.AddRange(drops.Container(level, count, 100, rng, null, null, LeagueFor(player).Rules.EquipmentRarityMultiplier).Select(d => d.Item));
                break;
            }
            case "Scarabs":
            {
                int count = Math.Max(1, (int)Math.Round(baseCount * Math.Max(LootConstants.Get("blight.chest.item_drop_multiplier_floor", 0.2), LeagueFor(player).Rules.ItemDropMultiplier)));
                for (int i = 0; i < count; i++)
                    if (drops.Scarab(rng, level) is { } scarab) items.Add(scarab.Item with { ItemLevel = (byte)level });
                if (items.Count == 0) items.AddRange(drops.Container(level, count, 100, rng, null, null, LeagueFor(player).Rules.EquipmentRarityMultiplier).Select(d => d.Item));
                break;
            }
            case "DivinationCards":
            {
                for (int i = 0; i < baseCount; i++)
                    if (drops.Card(rng, level) is { } card) items.Add(card.Item);
                if (items.Count == 0) items.AddRange(drops.Container(level, baseCount, 100, rng).Select(d => d.Item));
                break;
            }
            case "Trinkets":
            case "Armour":
            case "Weapon":
            {
                Func<ItemCatalog.BaseType, bool> accepts = kind switch
                {
                    "Trinkets" => t => t.Class is "Ring" or "Amulet" or "Belt",
                    "Armour" => t => t.Class is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield",
                    _ => t => ItemDrops.EquipmentClasses.Contains(t.Class) && (t.Components.Contains("Weapon") || t.Class == "Quiver"),
                };
                foreach (var drop in drops.Container(level, baseCount, 300, rng, accepts))
                {
                    var item = drop.Item;
                    if (!league.HardMode && item.Rarity == ItemRarity.Normal && drop.Type.Components.Contains("Mods"))
                        item = rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false };
                    items.Add(item);
                }
                break;
            }
            case "Essences":
            case "Essences2":
            case "Gems":
            case "Breach":
            case "Harbinger":
            case "Fragments":
            {
                var pool = PoolFor(catalog, kind, level);
                for (int i = 0; i < baseCount && pool.Count > 0; i++)
                {
                    var bt = pool[rng.Next(pool.Count)];
                    bool corruptGem = kind == "Gems" && bt.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal);
                    items.Add(ItemCatalog.Create(bt) with { ItemLevel = (byte)level, Corrupted = corruptGem });
                }
                if (items.Count == 0) items.AddRange(drops.Container(level, baseCount, 100, rng).Select(d => d.Item));
                break;
            }
            default:
                items.AddRange(drops.Container(level, baseCount, 100, rng).Select(d => d.Item));
                break;
        }
        return items;
    }

    sealed class ChestPoolCache
    {
        public long GemRevision = -1;
        public long ItemRevision = -1;
        public IReadOnlySet<int>? GemRows;
        public readonly Dictionary<string, ItemCatalog.BaseType[]> ByKind = new(StringComparer.Ordinal);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemCatalog, ChestPoolCache> PoolCaches = new();

    internal static void ClearCache() => PoolCaches.Clear();

    /// <summary>Returns cached droppable items for a pooled Blight chest reward kind at <paramref name="level"/>,
    /// filtering placeholders, uncreatable/removed gems, corruption-only essences.</summary>
    public static IReadOnlyList<ItemCatalog.BaseType> PoolFor(ItemCatalog catalog, string kind, int level)
    {
        string normalizedKind = kind == "Essences2" ? "Essences" : kind;
        var cache = PoolCaches.GetOrCreateValue(catalog);
        ItemCatalog.BaseType[] allForKind;
        lock (cache)
        {
            long gemRev = GemSources.Revision;
            long itemRev = catalog.Revision;
            if (cache.GemRevision != gemRev || cache.ItemRevision != itemRev)
            {
                cache.ByKind.Clear();
                cache.GemRows = null;
                cache.GemRevision = gemRev;
                cache.ItemRevision = itemRev;
            }
            if (!cache.ByKind.TryGetValue(normalizedKind, out allForKind!))
            {
                IReadOnlySet<int>? gemRows = normalizedKind == "Gems" ? cache.GemRows ??= GemSources.DropPool(catalog) : null;
                allForKind = [.. catalog.All
                    .Where(t => IsEligiblePoolBase(t) && MatchesPool(normalizedKind, t, catalog, gemRows))
                    .OrderBy(t => t.DropLevel)];
                cache.ByKind[normalizedKind] = allForKind;
            }
        }
        return [.. allForKind.Where(t => t.DropLevel <= level)];
    }

    static bool IsEligiblePoolBase(ItemCatalog.BaseType t) =>
        t.Supported
        && t.DropLevel >= 0
        && !t.Components.Contains("Quest")
        && t.Name.Length > 0
        && !t.Name.StartsWith('[')
        && !t.Name.StartsWith("WIP", StringComparison.OrdinalIgnoreCase);

    static readonly string[] NonDropEssences = ["Hysteria1", "Insanity1", "Horror1", "Delirium1", "Faridun1"];
    static readonly HashSet<string> LiveHarbingerShards =
        HarbingerCatalog.Shards.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

    static bool MatchesPool(string kind, ItemCatalog.BaseType t, ItemCatalog catalog, IReadOnlySet<int>? gemRows) => kind switch
    {
        "Essences" or "Essences2" => t.Id.Contains("/Currency/CurrencyEssence", StringComparison.Ordinal)
            && !t.Name.StartsWith("Deafening ", StringComparison.Ordinal)
            && !NonDropEssences.Any(e => t.Id.EndsWith(e, StringComparison.Ordinal)),
        "Gems" => catalog.Gem(t) is { Variants: [{ Creatable: true }, ..] }
            && (gemRows!.Contains(t.Row) || t.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal)),
        "Breach" => t.Id.Contains("/Currency/CurrencyBreach", StringComparison.Ordinal) && t.Id.EndsWith("Shard", StringComparison.Ordinal),
        // 3.29: only live Harbinger currency shards (excludes Breach/Legion/Simulacrum splinters, retired Horizon/Engineer's/Harbinger's shards, and Foreboding Incubator).
        "Harbinger" => LiveHarbingerShards.Contains(t.Id),
        "Fragments" => t.Id.Contains("/CurrencyVaalFragment1_", StringComparison.Ordinal) || t.Id.EndsWith("/CurrencyOfferingToTheGoddess", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Rolls an eligible oil from BlightCraftingItems, with tier upgrades for ordinary oils.</summary>
    public static Item? RollOil(ItemCatalog catalog, int level, Random rng, int tierUpgradeChancePct = 0,
        bool uberBlighted = false, bool blighted = false, bool corrupted = false)
    {
        if ((blighted || uberBlighted) && rng.Next(100) < LootConstants.Get("blight.oil.special_chance_pct", 6))
        {
            var specials = BlightTables.Oils
                .Where(o => o.UseType == 2 || o.NameShort == "Prismatic" || corrupted && o.UseType == 1)
                .Select(o => catalog.Find(o.Id))
                .OfType<ItemCatalog.BaseType>()
                .Where(t => t.Supported && level >= t.DropLevel)
                .ToArray();
            if (specials.Length > 0)
                return ItemCatalog.Create(specials[rng.Next(specials.Length)]) with { ItemLevel = (byte)Math.Clamp(level, 1, 100), StackSize = 1 };
        }

        int maxTier = level switch
        {
            < 15 => 3,
            < 35 => 5,
            < 55 => 7,
            < 68 => 9,
            < 75 => 11,
            < 80 => 12,
            _ => 13,
        };
        var eligible = new List<(BlightTables.OilItem Oil, ItemCatalog.BaseType Type, int Weight)>();
        int total = 0;
        foreach (var oil in BlightTables.Oils)
        {
            if (oil.Tier <= 0 || oil.Tier > maxTier || oil.UseType != 0) continue;
            if (catalog.Find(oil.Id) is not { Supported: true } bt) continue;
            int shift = uberBlighted ? Math.Clamp(11 - oil.Tier, 0, 10) : Math.Clamp(13 - oil.Tier, 0, 12);
            int weight = Math.Max(1, 1 << shift);
            eligible.Add((oil, bt, weight));
            total += weight;
        }
        if (eligible.Count == 0) return null;
        int roll = rng.Next(total);
        var picked = eligible[0];
        foreach (var entry in eligible)
            if ((roll -= entry.Weight) < 0) { picked = entry; break; }

        // Oil tier upgrade (map_blight_oils_chance_to_drop_a_tier_higher_%): upgrade to Tier + 1 up to Golden (13).
        var finalBt = picked.Type;
        if (tierUpgradeChancePct > 0 && picked.Oil.Tier < 13 && rng.Next(100) < tierUpgradeChancePct)
        {
            var higher = BlightTables.Oils.FirstOrDefault(o => o.UseType == 0 && o.Tier == picked.Oil.Tier + 1);
            if (higher is not null && catalog.Find(higher.Id) is { Supported: true } upBt) finalBt = upBt;
        }
        return ItemCatalog.Create(finalBt) with { ItemLevel = (byte)Math.Clamp(level, 1, 100), StackSize = 1 };
    }

    /// <summary>Creates a Blighted or Blight-ravaged map from an existing map item using exact Mods.dat stat values
    /// (<c>InfectedMap</c> [1, 1, 1] or <c>UberInfectedMap__</c> [1, 1, 9, 20, 200, 85, 1]) and exact oil anoint values.</summary>
    public static Item MakeBlightedMap(Item mapItem, bool uber, bool randomAnoints, Random rng, ModCatalog? modCatalog = null)
    {
        ushort modHash = uber && BlightTables.UberInfectedMapModHash != 0
            ? BlightTables.UberInfectedMapModHash
            : BlightTables.InfectedMapModHash;
        if (modHash == 0) return mapItem;
        if (mapItem.Mods.Any(m => m.Hash == BlightTables.InfectedMapModHash || m.Hash == BlightTables.UberInfectedMapModHash))
            return mapItem;
        int[] values = modCatalog?.ByHash(modHash) is { Stats.Count: > 0 } implicitRow
            ? [.. implicitRow.Stats.Select(s => s.Min)]
            // Exact Mods.dat fallback order: map_nuke_everything, map_spread_doodads_index, is_blighted_map[, ms, life, ilvl, is_uber_blighted_map].
            : (uber ? [1, 1, 9, 20, 200, 85, 1] : [1, 1, 1]);
        var mods = new List<ItemMod> { new(ModSection.Implicit, modHash, values) };
        if (randomAnoints)
        {
            var mapRecipes = BlightTables.Recipes.Where(r => r.CraftingType == 2 && r.ModHash != 0).ToList();
            if (mapRecipes.Count > 0)
            {
                int count = rng.Next(1, 4);
                for (int i = 0; i < count; i++)
                {
                    var rec = mapRecipes[rng.Next(mapRecipes.Count)];
                    int[] enchValues = modCatalog?.ByHash(rec.ModHash) is { Stats.Count: > 0 } eRow
                        ? [.. eRow.Stats.Select(s => s.Min)]
                        : [1];
                    mods.Add(new ItemMod(ModSection.Enchant, rec.ModHash, enchValues));
                }
            }
        }
        mods.AddRange(mapItem.Mods);
        return mapItem with { Mods = mods, MapKey = WithLayout(mapItem, rng) };
    }

    /// <summary>A Blighted map's key names a normal map layout to open (the client refuses one without it on the Blighted
    /// Lands node): the item's own key, given a random normal layout when it has none.</summary>
    static MapKeyData? WithLayout(Item mapItem, Random rng)
    {
        MapKeyData? mapKey = mapItem.MapKey;
        if ((mapKey?.Area is null or 0) && MapDevices.Atlas is { Layouts.Count: > 0 } atlas && atlas.TierOf(mapItem.TypeHash) is not null)
        {
            var normalLayouts = atlas.Layouts.Where(l => !l.RequiresSpecificItem).ToList();
            if (normalLayouts.Count > 0)
            {
                var picked = normalLayouts[rng.Next(normalLayouts.Count)];
                mapKey = (mapKey ?? new MapKeyData()) with { Area = picked.Hash16 };
            }
        }
        return mapKey;
    }

    static bool IsBlighted(Item item) =>
        item.Mods.Any(m => (BlightTables.InfectedMapModHash != 0 && m.Hash == BlightTables.InfectedMapModHash)
            || (BlightTables.UberInfectedMapModHash != 0 && m.Hash == BlightTables.UberInfectedMapModHash));

    /// <summary>GameEvents.InventoryChanged: a Blighted map put in the map device without a layout (made before drops
    /// got one, or given the implicit by a command) gets one, as a dropped one has, so the client lets it open.</summary>
    public static async Task GiveDeviceMapsALayout(Player player, byte row)
    {
        if (row != PlayerInventories.MapDevice || player.Closed || player.LeavingArea) return;
        var items = ItemsOf(player);
        foreach (var slot in items.Items(PlayerInventories.MapDevice).ToList())
        {
            if (slot.Item.MapKey?.Area is not (null or 0) || !IsBlighted(slot.Item)) continue;
            var keyed = WithLayout(slot.Item, Random.Shared);
            if (keyed?.Area is null or 0) continue;
            // Another run (a drag and a Ctrl+click at once) may have keyed it first: that one sends it.
            bool mine = false;
            var changed = items.Change(row, slot.Id, it =>
            {
                if (it.MapKey?.Area is not (null or 0)) return it;
                mine = true;
                return it with { MapKey = keyed };
            });
            if (changed is null || !mine) continue;
            uint inventory = PlayerInventories.InventoryId(row);
            // Clear and refill the slot in separate changes, so the device window sees the item replaced; the refill is
            // sent even when the clear failed, so the client is not left without the map.
            try
            {
                await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(row), [changed.Id], []),
                    $"blighted map {changed.Id}: remove from the map device");
            }
            finally
            {
                await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(row), [], [changed]),
                    $"blighted map {changed.Id}: back with map layout 0x{keyed.Area:x4}");
            }
        }
    }

    /// <summary>Rolls a Blighted Map (or Blight-ravaged Map if Scarab of Blooming + T14+, or inside a Blighted/Ravaged T14+ map).</summary>
    public static Item? RollBlightedMap(Player player, int level, IReadOnlyDictionary<uint, int> areaStats, bool fromUber, Random rng)
    {
        if (BlightTables.InfectedMapModHash == 0) return null;
        int tier = Math.Clamp(level - 67, 1, 16);
        var catalog = ItemsFor(player);
        var mapType = catalog.Find($"Metadata/Items/Maps/MapKeyTier{tier}")
            ?? catalog.All.FirstOrDefault(t => t.Supported && CurrencyEffects.IsMap(t));
        if (mapType is null || !mapType.Supported) return null;
        var baseMap = ItemCatalog.Create(mapType) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
        bool blooming = areaStats.GetValueOrDefault(Stat.MapBlightMapsDropAsUberBlightMaps) > 0;
        bool dropUber = tier >= 14 && (blooming || (fromUber && rng.Next(100) < LootConstants.Get("blight.ravaged_map.uber_upgrade_chance_pct", 30)));
        bool randomAnoints = areaStats.GetValueOrDefault(Stat.MapBlightedMapsDropWithRandomAnoints) > 0;
        return MakeBlightedMap(baseMap, dropUber, randomAnoints, rng, catalog.Mods);
    }

    static Item? RollBlightUnique(Player player, int level, bool uberBlighted, Random rng)
    {
        var uniques = UniquesFor(player);
        // Stranglegasp is Blight-ravaged exclusive!
        if (uberBlighted && rng.Next(100) < LootConstants.Get("blight.unique.stranglegasp_chance_pct", 5))
        {
            var strangle = uniques.All.FirstOrDefault(u => u.Name.Equals("Stranglegasp", StringComparison.OrdinalIgnoreCase));
            if (strangle is not null && uniques.Create(strangle, rng) is { } sItem)
                return sItem with { ItemLevel = (byte)Math.Clamp(level, 1, 100), Identified = false };
        }
        if (rng.Next(100) < LootConstants.Get(uberBlighted ? "blight.unique.ravaged_chance_pct" : "blight.unique.chance_pct", uberBlighted ? 12 : 4))
        {
            string pick = BlightUniqueNames[rng.Next(BlightUniqueNames.Length)];
            var u = uniques.All.FirstOrDefault(x => x.Name.Equals(pick, StringComparison.OrdinalIgnoreCase));
            if (u is not null && uniques.Create(u, rng) is { } uItem)
                return uItem with { ItemLevel = (byte)Math.Clamp(level, 1, 100), Identified = false };
        }
        // Legacy/retired uniques such as Rotting Legion are not returned to a stock Blight chest roll; the optional
        // LocalExile-Mods `legacydrops` mod adds its own Blighted/Blight-ravaged rule through GameEvents.ChestDrops.
        return null;
    }

    static List<Item> RollChestLoot(Player player, Defence d, BlightChestState chest)
    {
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return [];
        var rng = AreaRng(player);
        int level = Math.Clamp((int)d.Level, 1, 100);
        int kills;
        bool uber;
        bool blighted;
        lock (d) { kills = d.KilledCount; uber = d.UberBlighted; blighted = d.Blighted; }
        var items = RollChestItems(player, chest.RewardId, level, rng,
            lucky: chest.IsLucky, uberBlighted: uber, giga: chest.IsGiga, gigaKills: kills, salvagedRank: chest.SalvagedRank,
            blighted: blighted);
        // A reward chest is a chest to GameEvents.ChestDrops, as other containers are: subscribers change its loot.
        var catalog = ItemsFor(player);
        var drops = items.Select(item => catalog.ByHash(item.TypeHash) is { } type ? new ItemDrops.Drop(item, type) : null)
            .OfType<ItemDrops.Drop>().ToList();
        GameEvents.RunChestDrops(player, "chest", chest.ChestType, drops);
        return [.. drops.Select(drop => drop.Item)];
    }

    static List<(uint Id, WorldItemObject Ground, string Log)> PlaceItemsAround(Player player, int x, int y,
        IReadOnlyList<Item> items, string label, Random rng) =>
        PlaceItemsAround(player.Instance, player.Layout, ItemsFor(player), x, y, [.. items.Select(i => (i, (object?)player))],
            label, rng);

    /// <summary>Farthest a burst item lands from its source, in cells [estimated]: a big burst (the pump's loot
    /// explosion) spreads one more cell per 25 items up to this.</summary>
    internal const int MaxBurstDistance = 12;

    internal static int BurstDistance(int i) => Math.Min(MaxBurstDistance, 3 + (i % 5) + i / 25);

    static List<(uint Id, WorldItemObject Ground, string Log)> PlaceItemsAround(InstanceState instance, AreaLayout layout,
        ItemCatalog catalog, int x, int y, IReadOnlyList<(Item Item, object? By)> items, string label, Random rng)
    {
        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var (item, by) = items[i];
            double angle = i * 2.399963229728653 + rng.NextDouble();
            int dist = BurstDistance(i);
            var at = layout.Near((x + (int)Math.Round(Math.Cos(angle) * dist), y + (int)Math.Round(Math.Sin(angle) * dist)));
            var ground = new WorldItemObject(at.X, at.Y, item);
            uint id = instance.Ground.Add(ground, by);
            string name = catalog.ByHash(item.TypeHash)?.Name ?? "item";
            placed.Add((id, ground, $"{label} drops {name} x{item.StackSize}"));
        }
        return placed;
    }

    static async Task PresentPlacedLoot(Player viewer, IReadOnlyList<(uint Id, WorldItemObject Ground, string Log)> placed)
    {
        foreach (var (id, ground, log) in placed)
            await SendGroundItem(viewer, id, ground, log, justDropped: true);
    }
}
