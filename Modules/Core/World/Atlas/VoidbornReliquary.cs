using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Reliquary Vaults (Voidborn, Ancient, Timeworn, Vaal, and all 10 Uber Pinnacle Reliquaries), each opened by its
/// corresponding Reliquary Key through MapDeviceRecipes: no monsters, one Relic Vault chest
/// (<c>Metadata/Chests/Legacy/ForgottenReliquary*</c>) holding a foil unique. Vault specs and non-Voidborn reward
/// pools are loaded from world.db (<c>reliquary_vaults</c>, <c>reliquary_vault_rewards</c>); Voidborn Reliquary draws
/// from weighted <c>voidborn_reliquary_outcomes</c> (ilvl 75, RelicItemEffectVariations 1–6).
/// </summary>
public static class VoidbornReliquary
{
    public const string AreaId = "ClassicTreasury_Cosmic";
    const string ChestPath = "Metadata/Chests/Legacy/ForgottenReliquaryCosmic";

    sealed record Outcome(string Reward, byte Foil, double Weight);

    internal sealed record VaultSpec(
        string AreaId,
        string ChestPath,
        byte ItemLevel,
        byte[] Foils,
        bool Corrupted,
        bool UseVoidbornTable,
        string[] Pool);

    static Dictionary<string, VaultSpec> _vaults = new(StringComparer.Ordinal);
    static IReadOnlyList<Outcome> _outcomes = [];

    internal static IReadOnlyDictionary<string, VaultSpec> LoadedVaults => _vaults;

    /// <summary>The chest's unique name, Words "Voidborn Chest" (row 915, Text2): over the Chests row's "Relic Vault"
    /// it shows the unique nameplate, and the client adds its own FlavourText line (ChestForgottenReliquaryCosmic).</summary>
    static uint? _nameWord;

    sealed class ChestState
    {
        public uint Id;
        public int X, Y;
        public bool Opened;
        public required VaultSpec Vault;
    }
    static readonly RuleTable<object, ChestState> Chests = new();

    public static void LoadData()
    {
        _nameWord = ClientTables.TableOrEmpty("Words").Where(r => r.Text("Text2") == "Voidborn Chest")
            .Select(r => (uint?)r.UInt("HASH32")).FirstOrDefault();
        if (GameData.Store is not { } store) return;
        _outcomes = [.. store.LoadRows("voidborn_reliquary_outcomes", "reward, foil").Select(r => new Outcome(
            (string)r["reward"]!, (byte)Convert.ToInt64(r["foil"]), Convert.ToDouble(r["weight"])))];
        var rewards = store.LoadRows("reliquary_vault_rewards", "area_id, reward")
            .GroupBy(r => (string)r["area_id"]!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(r => (string)r["reward"]!).ToArray(), StringComparer.Ordinal);
        _vaults = store.LoadRows("reliquary_vaults", "area_id").Select(r =>
        {
            string areaId = (string)r["area_id"]!;
            byte[] foils = [.. ((string)r["foils"]!).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(byte.Parse)];
            return new VaultSpec(
                areaId,
                (string)r["chest_path"]!,
                (byte)Convert.ToInt64(r["item_level"]),
                foils,
                Convert.ToInt64(r["corrupted"]) != 0,
                Convert.ToInt64(r["use_voidborn_table"]) != 0,
                rewards.GetValueOrDefault(areaId, []));
        }).ToDictionary(v => v.AreaId, StringComparer.Ordinal);
    }

    internal static void ClearTables() => Chests.Clear();

    public static void Register(string owner)
    {
        GameEvents.AreaGenerated.Add(owner, PlaceChest);
        GameEvents.ObjectUse.Add(owner, OpenChest);
    }

    static async Task PlaceChest(Player player)
    {
        if (!_vaults.TryGetValue(player.Layout.Id, out var vault) || player.Instance is not { } instance || Chests.TryGetValue(instance, out _)) return;
        string chestPath = vault.ChestPath;
        if (QuestObjectTypes.Find(chestPath) is not { } info || !QuestObject.CanSerialize(info.Components))
        {
            chestPath = ChestPath;
            if (QuestObjectTypes.Find(chestPath) is not { } fallback || !QuestObject.CanSerialize(fallback.Components))
            {
                Console.WriteLine($"[reliquary] {player.Connection.Remote} no {vault.ChestPath} object type: the reliquary stays empty");
                return;
            }
            info = fallback;
        }
        // The room's own chest placement when the level data has one; else, as the vault stands in the area, at its far
        // end: the open cell farthest (by walk) from the arrival and its portal.
        var placed = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects
            .FirstOrDefault(o => o.Type.StartsWith("Metadata/Chests/Legacy/ForgottenReliquary", StringComparison.Ordinal));
        var (x, y) = placed is { } o ? player.Layout.Near((o.X, o.Y))
            : FarthestOpenCell(player.Layout) ?? player.Layout.Near((player.Layout.SpawnX + 20, player.Layout.SpawnY));
        var chest = new ChestState { Id = player.TakeObjectId(), X = x, Y = y, Vault = vault with { ChestPath = chestPath } };
        Chests.AddOrUpdate(instance, chest);
        await SendChest(player, info, chest, "placed");
        Console.WriteLine($"[reliquary] {player.Connection.Remote} {vault.AreaId}: Relic Vault 0x{chest.Id:x} ({chestPath}) at ({x}, {y})"
            + (placed is null ? " (the far end from the arrival)" : " (room placement)"));
    }

    /// <summary>The walkable cell with room around it (clearance 3) the longest walk from the arrival: a flood fill over
    /// the area's walkable cells. Null when the layout has no walk data.</summary>
    static (int X, int Y)? FarthestOpenCell(AreaLayout layout)
    {
        int w = layout.GridW, h = layout.GridH;
        if (w <= 0 || h <= 0 || !layout.WalkableFor(layout.SpawnX, layout.SpawnY, 0)) return null;
        var distance = new int[w * h];
        Array.Fill(distance, -1);
        var queue = new Queue<(int X, int Y)>();
        distance[layout.SpawnY * w + layout.SpawnX] = 0;
        queue.Enqueue((layout.SpawnX, layout.SpawnY));
        (int X, int Y)? best = null;
        int bestDistance = -1;
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            int d = distance[cy * w + cx];
            if (d > bestDistance && layout.WalkableFor(cx, cy, 3)) (best, bestDistance) = ((cx, cy), d);
            foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                if (nx >= 0 && ny >= 0 && nx < w && ny < h && distance[ny * w + nx] < 0 && layout.WalkableFor(nx, ny, 0))
                {
                    distance[ny * w + nx] = d + 1;
                    queue.Enqueue((nx, ny));
                }
        }
        return best;
    }

    static Task<bool> SendChest(Player player, QuestObjectTypes.Info info, ChestState chest, string what)
    {
        bool isVoidborn = chest.Vault.UseVoidbornTable;
        var obj = new QuestObject(chest.X, chest.Y, info.Components, Opened: chest.Opened)
        {
            Model = info.AnimatedModel,
            Rarity = (byte)ItemRarity.Unique,
            NameWords = isVoidborn && _nameWord is uint word ? [word] : [],
        };
        return SendWorldCreate(player, chest.Id,
            () => InstanceEntities.CreateObject(chest.Id, InstanceEntities.ObjectTypeHash(chest.Vault.ChestPath), obj.Blob()),
            $"0x02bb {chest.Vault.AreaId} Relic Vault 0x{chest.Id:x} {what} at ({chest.X}, {chest.Y})", wake: true);
    }

    const int ChestReach = 4;

    static async Task<bool> OpenChest(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !Chests.TryGetValue(instance, out var chest) || use.TargetId != chest.Id) return false;
        if (chest.Opened) return true;
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, ChestReach, out var walk)) return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (chest.X, chest.Y), ChestReach))
            return true;
        uint oldId;
        lock (chest)
        {
            if (chest.Opened) return true;
            chest.Opened = true;
            // A Chest has no update reader: the opened one is a new object (CampaignChests.Open).
            oldId = chest.Id;
            chest.Id = player.TakeObjectId();
        }
        var targetInstance = player.Instance;
        var targetArea = player.Area;
        await SendWorldRecord(player, oldId, InstanceProtocol.AnimationUpdate(oldId, 0, 0, 1),
            $"0x02bc {chest.Vault.AreaId} Relic Vault 0x{oldId:x} opens");
        await AreaDelay(player, 0.8);
        bool stillHere = CurrentGameWork && !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Instance, targetInstance) && ReferenceEquals(player.Area, targetArea);
        if (stillHere)
        {
            await SendWorldRemoval(player, oldId, null);
            if (QuestObjectTypes.Find(chest.Vault.ChestPath) is { } info)
                await SendChest(player, info, chest, "opened");
        }
        if (!ReferenceEquals(player.Instance, targetInstance)) return true;
        var random = AreaRng(player);
        if (RollReward(player, chest.Vault, random) is not var (rewardName, foil, item))
        {
            Console.WriteLine($"[reliquary] {player.Connection.Remote} {chest.Vault.AreaId} Relic Vault opened: no reward ({_outcomes.Count} outcomes in world.db)");
            if (stillHere) await PlayerOf(player).Tell("The Relic Vault is empty: no matching unique could be created.");
            return true;
        }
        var at = player.Layout.Near((chest.X + 1, chest.Y + 1));
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = targetInstance.Ground.Add(ground, player);
        if (stillHere)
            await SendGroundItem(player, id, ground, $"{chest.Vault.AreaId} reward {rewardName} (foil {foil})", justDropped: true);
        Console.WriteLine($"[reliquary] {player.Connection.Remote} {chest.Vault.AreaId} Relic Vault opened: {rewardName} (foil {foil}) at ({at.X}, {at.Y})");
        return true;
    }

    static (string Name, byte Foil, Item Item)? RollReward(Player player, VaultSpec vault, Random random)
    {
        if (vault.UseVoidbornTable)
        {
            for (int attempt = 0; attempt < 8; attempt++)
                if (RollVoidborn(random) is { } outcome && Create(player, outcome.Reward, outcome.Foil, vault.ItemLevel, vault.Corrupted, random) is { } item)
                    return (outcome.Reward, outcome.Foil, item);
            return null;
        }
        if (vault.Pool.Length > 0)
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                string name = vault.Pool[random.Next(vault.Pool.Length)];
                byte foil = vault.Foils.Length > 0 ? vault.Foils[random.Next(vault.Foils.Length)] : (byte)2;
                if (Create(player, name, foil, vault.ItemLevel, vault.Corrupted, random) is { } item)
                    return (name, foil, item);
            }
        }
        return null;
    }

    static Outcome? RollVoidborn(Random random)
    {
        double total = _outcomes.Sum(o => o.Weight);
        if (total <= 0) return null;
        double pick = random.NextDouble() * total;
        foreach (var outcome in _outcomes)
            if ((pick -= outcome.Weight) < 0) return outcome;
        return _outcomes[^1];
    }

    /// <summary>The outcome's unique (a unique map by its name when it is one), foil, at the vault's item level.</summary>
    static Item? Create(Player player, string reward, byte foil, byte itemLevel, bool corrupted, Random random)
    {
        var item = FoilRewards.Create(player, reward, random);
        return item is null ? null : item with { RelicStyle = foil, ItemLevel = itemLevel, Corrupted = corrupted || item.Corrupted };
    }
}
