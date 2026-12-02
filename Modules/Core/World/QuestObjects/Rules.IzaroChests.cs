using GameServer.Core;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    // Izaro's Treasure: the Ascendancy Chamber (boss_ascendancy.arm) marks ten chest places (IzaroChestMarker). Each holds a
    // chest drawn from LabyrinthIzaroChests for the Labyrinth's tier (SpawnWeight, or the hard-mode rows' own weight in a
    // hard-mode league); every Izaro chest needs a Treasure Key (Chests.UnlockItem = BaseItemTypes BronzeKey), which the
    // opening consumes. Izaro drops the keys as his last trial ends: one, plus labyrinth_darkshrine_izaro_drops_x_additional_
    // treasure_keys. The chests' themed contents are not modelled: a chest drops a rich chest's roll (CampaignChests).
    const string IzaroChestMarker = "Metadata/Terrain/Labyrinth/Objects/IzaroChestMarker";
    const string TreasureKeyType = "Metadata/Items/Labyrinth/BronzeKey";
    const int IzaroChestReach = 4;

    sealed class IzaroChest
    {
        public uint Id;
        public required string Type;
        public int X, Y;
        public float Rotation;
        public bool Opened;
    }

    static readonly RuleTable<InstanceState, List<IzaroChest>> IzaroChests = new();

    static List<string> RollIzaroChestTypes(int tier, bool hardMode, int count, Random rng)
    {
        if (!ClientTables.Has("LabyrinthIzaroChests") || !ClientTables.Has("Chests")) return [];
        var chests = ClientTables.Table("Chests");
        var pool = new List<(string Type, int Weight)>();
        foreach (var row in ClientTables.Table("LabyrinthIzaroChests"))
        {
            if (row.Int("MinLabyrinthTier") > tier || row.Int("MaxLabyrinthTier") < tier) continue;
            int weight = hardMode ? row.Int("__col5") : row.Int("SpawnWeight");
            if (weight <= 0 || row.IntOrNull("ChestsKey") is not int key || key < 0 || key >= chests.Count) continue;
            if (chests[key].Text("Id") is { Length: > 0 } type) pool.Add((type, weight));
        }
        var picked = new List<string>();
        long total = pool.Sum(p => (long)p.Weight);
        for (int i = 0; i < count && total > 0; i++)
        {
            long roll = (long)(rng.NextDouble() * total);
            foreach (var (type, weight) in pool)
                if ((roll -= weight) < 0) { picked.Add(type); break; }
        }
        return picked;
    }

    // The chamber's chests, placed once per instance and sent to whoever enters.
    internal static async Task SpawnIzaroChests(Player player)
    {
        if (!LabyrinthDay.IsChamber(player.Layout.Id) || LabyrinthDay.DifficultyOf(player.Layout.Id) is not int tier
            || player.Instance is not { } instance) return;
        List<IzaroChest> placed;
        lock (IzaroChests)
        {
            if (!IzaroChests.TryGetValue(instance, out placed!))
            {
                var markers = player.Layout.Level?.RoomObjects.Where(o => o.Type == IzaroChestMarker).ToList() ?? [];
                var types = RollIzaroChestTypes(tier, LeagueFor(player).HardMode, markers.Count, AreaRng(player));
                placed = [.. markers.Zip(types, (m, type) => new IzaroChest
                {
                    Id = player.TakeObjectId(), Type = type, X = m.X, Y = m.Y, Rotation = m.Rotation,
                })];
                IzaroChests.AddOrUpdate(instance, placed);
                Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's Treasure: {placed.Count} chest(s) of tier {tier} "
                    + $"on {markers.Count} marker(s): {string.Join(", ", placed.Select(c => c.Type[(c.Type.LastIndexOf('/') + 1)..]))}");
            }
        }
        foreach (var chest in placed) await SendIzaroChest(player, chest, "placed");
    }

    static Task SendIzaroChest(Player player, IzaroChest chest, string what)
    {
        if (QuestObjectTypes.Find(chest.Type) is not { } info || !QuestObject.CanSerialize(info.Components))
            return Task.CompletedTask;
        var obj = new QuestObject(chest.X, chest.Y, info.Components, chest.Rotation, Opened: chest.Opened)
        {
            Model = info.AnimatedModel,
        };
        return SendWorldCreate(player, chest.Id,
            () => InstanceEntities.CreateObject(chest.Id, InstanceEntities.ObjectTypeHash(chest.Type), obj.Blob()),
            $"0x02bb Izaro's Treasure 0x{chest.Id:x} {what} at ({chest.X}, {chest.Y})", wake: true);
    }

    // Opening a chest takes one Treasure Key from the main or expanded inventory.
    internal static async Task<bool> OpenIzaroChest(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !IzaroChests.TryGetValue(instance, out var chests)) return false;
        IzaroChest? chest;
        lock (IzaroChests) chest = chests.FirstOrDefault(c => c.Id == use.TargetId);
        if (chest is null) return false;
        if (chest.Opened) return true;
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, IzaroChestReach, out var walk)) return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        if (!await TakeTreasureKey(player))
        {
            await PlayerOf(player).Tell("Izaro's Treasure needs a Treasure Key.");
            return true;
        }
        uint oldId;
        lock (IzaroChests)
        {
            if (chest.Opened) return true;
            chest.Opened = true;
            oldId = chest.Id;
            chest.Id = player.TakeObjectId();
        }
        await SendWorldRecord(player, oldId, InstanceProtocol.AnimationUpdate(oldId, 0, 0, 1), $"0x02bc Izaro's Treasure 0x{oldId:x} opens");
        await AreaDelay(player, 0.6);
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return true;
        await SendWorldRemoval(player, oldId, null);
        await SendIzaroChest(player, chest, "opened");
        await DropIzaroChestLoot(player, chest);
        return true;
    }

    static async Task<bool> TakeTreasureKey(Player player)
    {
        var items = ItemsOf(player);
        if (ItemsFor(player).Find(TreasureKeyType) is not { } key) return false;
        foreach (byte row in new[] { PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory })
        {
            if (items.Items(row).FirstOrDefault(i => i.Item.TypeHash == key.Hash) is not { } found) continue;
            if (items.ConsumeOne(row, found.Id) is not { } taken) continue;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row),
                [found.Id], taken.Left is { } left ? [left] : []), "0x00bf Treasure Key used on Izaro's Treasure");
            return true;
        }
        return false;
    }

    static async Task DropIzaroChestLoot(Player player, IzaroChest chest)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        int level = Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        var rng = AreaRng(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var rolled = new List<ItemDrops.Drop>();
        for (int i = 0; i < 2; i++)
            rolled.AddRange(drops.Roll(level, MonsterRarity.Rare, rng, increasedRarity: 0, quantityMultiplier: 1, rarityMultiplier: 1,
                mapTier: 0, mods: null, areaId: player.Layout.Id, characterLevel: player.Pools.Level, areaLevel: level, context: context));
        if (drops.Gold(level, MonsterRarity.Rare, rng, multiplier: 1, increasedRarity: 0, quantityFactor: 1) is { } gold) rolled.Add(gold);
        foreach (var drop in ItemDrops.Stacked(rolled))
        {
            var at = player.Layout.Near((chest.X + rng.Next(-3, 4), chest.Y + rng.Next(-3, 4)));
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, id, ground, $"Izaro's Treasure drops {drop.Type.Name}", justDropped: true);
        }
    }

    // Izaro's last trial: his Treasure Keys fall where the winner stands.
    static async Task DropTreasureKeys(Player player)
    {
        int count = 1 + Math.Max(0, CharacterPlayerStats(player).GetValueOrDefault(Stat.LabyrinthDarkshrineIzaroDropsXAdditionalTreasureKeys));
        await DropTreasureKeysAt(player, player.Walk.Position(AreaTime(player)), count, "Izaro drops a Treasure Key");
    }

    static async Task DropTreasureKeysAt(Player player, (int X, int Y) where, int count, string what)
    {
        if (ItemsFor(player).Find(TreasureKeyType) is not { } key) return;
        var rng = AreaRng(player);
        for (int i = 0; i < count; i++)
        {
            var at = player.Layout.Near((where.X + rng.Next(-4, 5), where.Y + rng.Next(-4, 5)));
            var ground = new WorldItemObject(at.X, at.Y, ItemCatalog.Create(key));
            uint id = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, id, ground, what, justDropped: true);
        }
    }
}
