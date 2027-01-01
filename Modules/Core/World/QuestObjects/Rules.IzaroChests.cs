using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    // Izaro's Treasure: the Ascendancy Chamber (boss_ascendancy.arm) marks ten chest places (IzaroChestMarker). Each holds a
    // chest drawn from LabyrinthIzaroChests for the Labyrinth's tier (SpawnWeight, or the hard-mode rows' own weight in a
    // hard-mode league); every Izaro chest needs a Treasure Key (Chests.UnlockItem = BaseItemTypes BronzeKey), which the
    // opening consumes. Izaro drops the keys as his last trial ends: one, plus labyrinth_darkshrine_izaro_drops_x_additional_
    // treasure_keys. Chest-specific reward modifiers come from Chests.ModsKeys.
    const string IzaroChestMarker = "Metadata/Terrain/Labyrinth/Objects/IzaroChestMarker";
    const string Reliquary = "Metadata/Chests/Labyrinth/LabyrinthTrinketChest";
    const string SilverKeyType = "Metadata/Items/Labyrinth/SilverKey";
    const string SilverReward = "Metadata/Terrain/Labyrinth/Objects/Rewards/RewardSilver";
    const string SilverPrefix = "Metadata/Chests/Labyrinth/LabyrinthRewardSilver";
    const string TreasureKeyType = "Metadata/Items/Labyrinth/BronzeKey";
    const string IzaroChestsStateKey = "Labyrinth/IzaroChests";
    const int IzaroChestReach = 4;

    sealed record SavedIzaroChest(uint Id, string Type, int X, int Y, float Rotation, bool Opened);

    sealed class IzaroChest
    {
        public uint Id;
        public required string Type;
        public int X, Y;
        public float Rotation;
        public bool Opened;
        public bool Opening;
    }

    static readonly RuleTable<InstanceState, List<IzaroChest>> IzaroChests = new();

    static void SaveIzaroChestsLocked(InstanceState instance, List<IzaroChest> chests) =>
        instance.ContentState[IzaroChestsStateKey] = JsonSerializer.Serialize(
            chests.Select(c => new SavedIzaroChest(c.Id, c.Type, c.X, c.Y, c.Rotation, c.Opened)).ToArray());

    static List<IzaroChest>? EnsureIzaroChestsLoaded(InstanceState instance)
    {
        lock (IzaroChests)
        {
            if (IzaroChests.TryGetValue(instance, out var existing)) return existing;
            if (!instance.ContentState.TryGetValue(IzaroChestsStateKey, out var json)) return null;
            SavedIzaroChest[]? saved;
            try { saved = JsonSerializer.Deserialize<SavedIzaroChest[]>(json); }
            catch (JsonException) { return null; }
            if (saved is null) return null;
            var restored = saved.Select(s => new IzaroChest
            {
                Id = s.Id, Type = s.Type, X = s.X, Y = s.Y, Rotation = s.Rotation, Opened = s.Opened,
            }).ToList();
            IzaroChests.AddOrUpdate(instance, restored);
            return restored;
        }
    }

    internal static void RestoreIzaroChests(Player player)
    {
        if (player.Instance is { } instance) EnsureIzaroChestsLoaded(instance);
    }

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

    // The chamber's chests, placed once as the instance is generated (GameEvents.AreaGenerated): shared area objects
    // that a party member entering later is replayed with the area.
    internal static async Task SpawnIzaroChests(Player player)
    {
        if (LabyrinthDay.DifficultyOf(player.Layout.Id) is not int tier
            || player.Instance is not { } instance) return;
        List<IzaroChest> placed;
        lock (IzaroChests)
        {
            if (IzaroChests.TryGetValue(instance, out _) || instance.ContentState.ContainsKey(IzaroChestsStateKey)) return;
            var markers = player.Layout.Level?.RoomObjects.Where(o => o.Type == IzaroChestMarker).ToList() ?? [];
            var vaults = player.Layout.Level?.RoomObjects.Where(o => o.Type == SilverReward).ToList() ?? [];
            var reliquaries = player.Layout.Level?.RoomObjects.Where(o => o.Type == Reliquary).ToList() ?? [];
            if (reliquaries.Count != 0 && LabyrinthDay.TrinketFor(player.Layout.Id, player.Seed) < 0) reliquaries.Clear();
            if (markers.Count == 0 && vaults.Count == 0 && reliquaries.Count == 0) return;
            int chestTier = IzaroChestTier(player, tier);
            bool hardMode = LeagueFor(player).HardMode;
            var types = RollIzaroChestTypes(chestTier, hardMode, markers.Count, AreaRng(player));
            if (types.Count == 0 && hardMode && chestTier > tier)
                types = RollIzaroChestTypes(tier, hardMode: true, markers.Count, AreaRng(player));
            if (types.Count == 0 && hardMode)
                types = RollIzaroChestTypes(chestTier, hardMode: false, markers.Count, AreaRng(player));
            placed = [.. markers.Zip(types, (m, type) => new IzaroChest
            {
                Id = player.TakeObjectId(), Type = type, X = m.X, Y = m.Y, Rotation = m.Rotation,
            })];
            foreach (var box in reliquaries)
                placed.Add(new IzaroChest { Id = player.TakeObjectId(), Type = Reliquary, X = box.X, Y = box.Y, Rotation = box.Rotation });
            string[] silverTypes = ["SkillGems", "CorruptedVaal", "Unique1"];
            foreach (var vault in vaults)
                placed.Add(new IzaroChest
                {
                    Id = player.TakeObjectId(), Type = SilverPrefix + silverTypes[AreaRng(player).Next(silverTypes.Length)],
                    X = vault.X, Y = vault.Y, Rotation = vault.Rotation,
                });
            IzaroChests.AddOrUpdate(instance, placed);
            SaveIzaroChestsLocked(instance, placed);
            Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's Treasure: {placed.Count} chest(s) of tier {chestTier} "
                + $"on {markers.Count} marker(s): {string.Join(", ", placed.Select(c => c.Type[(c.Type.LastIndexOf('/') + 1)..]))}");
        }
        foreach (var chest in placed) await SendIzaroChest(player, chest, "placed");
    }

    static Task SendIzaroChest(Player player, IzaroChest chest, string what)
    {
        if (QuestObjectTypes.Find(chest.Type) is not { } info || !QuestObject.CanSerialize(info.Components))
            return Task.CompletedTask;
        var obj = new QuestObject(chest.X, chest.Y, info.Components, chest.Rotation, Opened: chest.Opened)
        {
            Model = info.AnimatedModel ?? info.Model,
        };
        return SendWorldCreate(player, chest.Id,
            () => InstanceEntities.CreateObject(chest.Id, InstanceEntities.ObjectTypeHash(chest.Type), obj.Blob()),
            $"0x02bb Izaro's Treasure 0x{chest.Id:x} {what} at ({chest.X}, {chest.Y})", wake: true);
    }

    // Opening a chest takes one Treasure Key from the main or expanded inventory, once Izaro is beaten (the chamber's
    // chests stand behind his arena's locked door). The chest is reserved before the key is taken, so two players
    // clicking it at once spend one key; the opening finishes for the party even if the opener leaves meanwhile.
    internal static async Task<bool> OpenIzaroChest(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || EnsureIzaroChestsLoaded(instance) is not { } chests) return false;
        IzaroChest? chest;
        lock (IzaroChests) chest = chests.FirstOrDefault(c => c.Id == use.TargetId);
        if (chest is null) return false;
        bool trinket = chest.Type == Reliquary;
        bool silver = chest.Type.StartsWith(SilverPrefix, StringComparison.Ordinal);
        if (chest.Opened) return true;
        if (silver)
        {
            if (NearestTrialObject(player, LabyrinthTrials.SilverDoor, (chest.X, chest.Y), closed: false) is not { } door
                || !instance.Transitioned(door.Object.Type, door.Object.X, door.Object.Y)) return true;
        }
        else if (!trinket && !instance.HasState(IzaroFights.Beaten)) return true;
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, IzaroChestReach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, chest.X, chest.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: chest.Id), null, still: () => PlayerActionCurrent(player, action));
        try
        {
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (chest.X, chest.Y), IzaroChestReach))
                return true;
            lock (IzaroChests)
            {
                if (chest.Opened || chest.Opening) return true;
                chest.Opening = true;
            }
            // The key is spent and the chest marked opened before anything is sent, so a disconnect cannot leave it
            // reserved with the key gone.
            byte[]? keyUsed = null;
            int trinketRow = -1;
            uint oldId = 0;
            try
            {
                if (trinket)
                {
                    trinketRow = LabyrinthDay.TrinketFor(player.Layout.Id, player.Seed);
                    if (LabyrinthDay.ChangeTrinket(player.Character.Name, trinketRow, true))
                        keyUsed = [];
                }
                else if (!silver) keyUsed = TakeLabyrinthKey(player, TreasureKeyType);
            }
            finally
            {
                lock (IzaroChests)
                {
                    chest.Opening = false;
                    oldId = chest.Id;
                    if (silver || keyUsed is not null)
                    {
                        chest.Opened = true;
                        chest.Id = player.TakeObjectId();
                        SaveIzaroChestsLocked(instance, chests);
                    }
                }
            }
            if (!silver && keyUsed is null)
            {
                await PlayerOf(player).Tell(trinket
                    ? "You cannot claim another Labyrinth trinket from this reliquary."
                    : "Izaro's Treasure needs a Treasure Key.");
                return true;
            }
            try
            {
                if (trinket)
                    await PlayerOf(player).Tell($"Obtained {TrinketDisplayName(trinketRow)}.");
                else if (keyUsed is { Length: > 0 })
                    await Send(player, keyUsed, "0x00bf Treasure Key used on Izaro's Treasure");
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
            if (LiveAreaPlayer(player, instance) is not { } carrier) return true;
            await SendWorldRecord(carrier, oldId, InstanceProtocol.AnimationUpdate(oldId, 0, 0, 1), $"0x02bc Izaro's Treasure 0x{oldId:x} opens");
            await AreaDelay(carrier, 0.6);
            if (LiveAreaPlayer(carrier, instance) is not { } live) return true;
            await SendWorldRemoval(live, oldId, null);
            await SendIzaroChest(live, chest, "opened");
            if (!trinket && LiveAreaPlayer(live, instance) is { } dropper) await DropIzaroChestLoot(dropper, chest);
            return true;
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
    }

    // Spends one Treasure Key and returns its inventory update (0x00bf) for the opener, or null without a key.
    static byte[]? TakeLabyrinthKey(Player player, string keyType)
    {
        var items = ItemsOf(player);
        if (ItemsFor(player).Find(keyType) is not { } key) return null;
        foreach (byte row in new[] { PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory })
            foreach (var found in items.Items(row).Where(i => i.Item.TypeHash == key.Hash).ToList())
            {
                // An offered stack (in a trade window) is refused: the next one in the row is tried.
                if (items.ConsumeOne(row, found.Id) is not { } taken) continue;
                return InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row),
                    [found.Id], taken.Left is { } left ? [left] : []);
            }
        return null;
    }

    static string TrinketDisplayName(int row)
    {
        if (row >= 0 && ClientTables.Has("LabyrinthTrinkets") && ClientTables.Has("BaseItemTypes"))
        {
            var trinkets = ClientTables.Table("LabyrinthTrinkets");
            if (row < trinkets.Count && trinkets[row].IntOrNull("BaseItemTypesKey") is int baseRow
                && ClientTables.Table("BaseItemTypes").Row(baseRow)?.Text("Name") is { Length: > 0 } name)
                return name;
        }
        return "Labyrinth Trinket";
    }

    static readonly string[] LabUniques = ["Death's Door", "The Scales of Justice", "Steelworm", "Unyielding Flame", "Winds of Change", "Xirgil's Crank"];

    // As the keys below: everything is on the ground before the first is shown.
    static async Task DropIzaroChestLoot(Player player, IzaroChest chest)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        int level = Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
        var rng = AreaRng(player);
        var drops = DropsFor(player);
        var rolled = RollIzaroTreasure(player, chest.Type, level, rng);
        if (drops.Gold(level, MonsterRarity.Rare, rng, multiplier: 1, increasedRarity: 0, quantityFactor: 1) is { } gold) rolled.Add(gold);
        List<(uint Id, WorldItemObject Item, string Log)> placed = [];
        foreach (var drop in ItemDrops.Stacked(rolled))
        {
            var at = player.Layout.Near((chest.X + rng.Next(-3, 4), chest.Y + rng.Next(-3, 4)));
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drop.Type.Name;
            placed.Add((player.Instance.Ground.Add(ground, player), ground, $"Izaro's Treasure drops {name}"));
        }
        await PresentDrops(player, placed);
    }

    // Izaro's last trial: his Treasure Keys fall where the winner stands. Everything is on the ground before the first
    // is shown: a winner who disconnects or changes instance during a send neither loses the rest nor takes it along.
    static async Task DropTreasureKeys(Player player)
    {
        if (player.Instance is not { } instance || LiveAreaPlayer(player, instance) is not { } live) return;
        int bonus = 0;
        foreach (var peer in IzaroClients(live))
            bonus = Math.Max(bonus, CharacterPlayerStats(peer).GetValueOrDefault(Stat.LabyrinthDarkshrineIzaroDropsXAdditionalTreasureKeys));
        int count = 1 + bonus;
        var where = live.Walk.Position(AreaTime(live));
        List<(uint Id, WorldItemObject Item, string Log)> drops = [];
        if (IzaroClients(live).Any(p => DarkshrineActive(p, Stat.LabyrinthDarkshrineIzaroDroppedUniqueItemsPlus)))
        {
            var rng = AreaRng(live);
            if (Uniques.Create(LabUniques[rng.Next(LabUniques.Length)], rng) is { } unique)
            {
                var ground = new WorldItemObject(where.X, where.Y, unique);
                drops.Add((instance.Ground.Add(ground, live), ground, "Izaro drops an additional unique"));
            }
        }
        PlaceTreasureKeys(live, where, count, "Izaro drops a Treasure Key", drops);
        await PresentDrops(live, drops);
    }

    static async Task DropTreasureKeysAt(Player player, (int X, int Y) where, int count, string what)
    {
        List<(uint Id, WorldItemObject Item, string Log)> drops = [];
        PlaceTreasureKeys(player, where, count, what, drops);
        await PresentDrops(player, drops);
    }

    static void PlaceTreasureKeys(Player player, (int X, int Y) where, int count, string what,
        List<(uint Id, WorldItemObject Item, string Log)> drops)
    {
        if (ItemsFor(player).Find(TreasureKeyType) is not { } key) return;
        var rng = AreaRng(player);
        for (int i = 0; i < count; i++)
        {
            var at = player.Layout.Near((where.X + rng.Next(-4, 5), where.Y + rng.Next(-4, 5)));
            var ground = new WorldItemObject(at.X, at.Y, ItemCatalog.Create(key));
            drops.Add((player.Instance.Ground.Add(ground, player), ground, what));
        }
    }
}
