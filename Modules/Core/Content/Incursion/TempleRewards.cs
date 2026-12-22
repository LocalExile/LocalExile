using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Incursion;

/// <summary>The present room .arm files place chest markers. Chests.dat supplies each marker's real chest,
/// inherited components and model. Keep the cells authoritative across visitors, re-entry and a module reload.</summary>
static class TempleRewards
{
    const string BombChest = "Metadata/Chests/IncursionChests/IncursionChestBomb";
    const string Keg = "Metadata/Items/Incursion/IncursionBomb";
    const string Door = "Metadata/Terrain/Leagues/Incursion/Objects/ClosedDoorPresent";
    static QuestObjectTypes.Info? Bomb;
    static byte? TempleRules;
    public static (byte Row, byte? PreloadGroup)? Ruleset(Player player) =>
        TempleRules is byte row && TempleRun.IsTemple(player) ? (row, null) : null;
    sealed record Choice(int MinLevel, int MaxLevel, int Weight, QuestObjectTypes.Info? Chest = null, string? Box = null, string? Unique = null);
    sealed record Prize(PlacedTileObject Marker, Choice Choice, string Kind);
    sealed record Reward(string Marker, string Kind, int Count, Choice[] Choices);
    sealed record Cache(PlacedTileObject Marker, QuestObjectTypes.Info Chest, string Kind);
    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly ConcurrentDictionary<uint, Cache> Closed = [];
    }
    static readonly ConditionalWeakTable<InstanceState, State> Areas = new();
    static readonly Dictionary<string, (Reward Normal, Reward Hard)> Rewards = new(StringComparer.OrdinalIgnoreCase);

    public static void LoadGameData()
    {
        Rewards.Clear();
        TempleLoot.Load();
        TempleRules = ClientTables.TableOrEmpty("Rulesets").FirstOrDefault(r => r.Text("Id") == "IncursionTempleRules")
            is { Table: not null, Index: >= 0 and <= 255 } rule ? (byte)rule.Index : null;
        var chests = ClientTables.TableOrEmpty("Chests");
        Bomb = null;
        foreach (var row in chests)
            if (row.TextOrNull("Id") == BombChest && row.TextOrNull("InheritsFrom") is { } parent
                && QuestObjectTypes.Find(parent) is { } chest && QuestObject.CanSerialize(chest.Components)
                && row.Texts("AOFiles").FirstOrDefault() is { } model)
                Bomb = chest with { Type = BombChest, Model = model };
        // Some native strongboxes inherit from Chest. Never fall back to an
        // unguarded cache if the shared strongbox catalog cannot create one.
        var strongboxes = ClientTables.TableOrEmpty("Strongboxes")
            .Select(row => row.IntOrNull("ChestsKey")).OfType<int>().ToHashSet();
        var choices = new Dictionary<int, Choice>();
        foreach (var row in ClientTables.TableOrEmpty("IncursionChests"))
        {
            if (row.Int("Weight") <= 0) continue;
            var choice = new Choice(row.Int("MinLevel"), row.Int("MaxLevel"), row.Int("Weight"));
            if (row.IntOrNull("UniqueChestsKey") is int key && ClientTables.Table("UniqueChests").Row(key)?.TextOrNull("Id") is { } unique)
            {
                if (StrongboxCatalog.FindUnique(unique) is { } box)
                    choices[row.Index] = choice with { Unique = box.Id };
                continue;
            }
            if (row.IntOrNull("ChestsKey") is not int index || chests.Row(index)?.TextOrNull("Id") is not { } type) continue;
            if (strongboxes.Contains(index))
            {
                if (StrongboxCatalog.Find(type) is { } box)
                    choices[row.Index] = choice with { Box = box.Id };
                continue;
            }
            if (chests[index].TextOrNull("InheritsFrom") is { } parent
                && QuestObjectTypes.Find(parent) is { } info && QuestObject.CanSerialize(info.Components)
                && chests[index].Texts("AOFiles").FirstOrDefault() is { } model)
                choices[row.Index] = choice with { Chest = info with { Type = type, Model = model } };
        }
        var rooms = ClientTables.TableOrEmpty("IncursionRooms");
        foreach (var row in ClientTables.TableOrEmpty("IncursionChestRewards"))
        {
            if (row.IntOrNull("IncursionRoomsKey") is not int index || index < 0 || index >= rooms.Count
                || rooms[index].TextOrNull("PresentARMFile") is not { } path || row.TextOrNull("ChestMarkerMetadata") is not { } marker) continue;
            string kind = Path.GetFileName(marker).Replace("ChestMarker", "", StringComparison.Ordinal);
            if (kind is not ("Currency" or "Maps" or "Gems" or "Armour" or "Weapon" or "Trinkets" or "Chests" or "Storm"
                or "Explosives" or "Strongbox")
                && !RoomUniques.ContainsKey(kind)) continue;
            // Both pairs of min/max counts agree in every 3.29.3d row. Rooms with fixed
            // contents have zero random chests and the exact number in their descriptions.
            int fixedCount = kind == "Explosives" ? rooms[index].Int("Tier")
                : RoomUniques.ContainsKey(kind) || kind == "Storm" ? 1 : 0;
            Reward Pool(string column, string count) => new(marker, kind, Math.Max(fixedCount, row.IntOrNull(count) ?? 0),
                [.. row.Ints(column).Select(key => choices.GetValueOrDefault(key)).OfType<Choice>()]);
            Rewards[path] = (Pool("IncursionChestsKeys", "__col5"), Pool("RuthlessIncursionChestsKeys", "__col7"));
        }
    }

    static IEnumerable<PlacedTileObject> Markers(ServerLevels.Level level)
    {
        foreach (var marker in level.RoomObjects)
            if (marker.SourceRoom is not null && marker.Type.EndsWith("ChestMarker", StringComparison.Ordinal))
                yield return marker;
        // Armour and weapon markers are in the individual tiles, not the room's object list.
        // Resolve their owning room before looking up the tier and chest pool.
        foreach (var marker in level.TileChests)
        {
            if (!marker.Type.EndsWith("ChestMarker", StringComparison.Ordinal)) continue;
            int x = marker.X / 23, y = marker.Y / 23;
            var owner = level.Records.SelectMany(r => r.Rooms).FirstOrDefault(room =>
                x >= room.X && x < room.X + room.Width && y >= room.Y && y < room.Y + room.Height
                && Rewards.TryGetValue(room.Room.Path, out var pool) && pool.Normal.Marker == marker.Type);
            if (owner is not null) yield return marker with { SourceRoom = owner };
        }
    }

    static IEnumerable<Prize> Plan(ServerLevels.Level level, int areaLevel, uint seed, bool hardMode)
    {
        var rng = new Random(unchecked((int)seed) ^ 0x43484553);
        foreach (var group in Markers(level).GroupBy(m => m.SourceRoom))
        {
            if (!Rewards.TryGetValue(group.Key!.Room.Path, out var rewards)) continue;
            var reward = hardMode ? rewards.Hard : rewards.Normal;
            var pool = reward.Choices.Where(c => areaLevel >= c.MinLevel && areaLevel <= c.MaxLevel).ToList();
            int weight = pool.Sum(c => c.Weight);
            if (weight <= 0) continue;
            var spots = group.Where(m => m.Type == reward.Marker).ToArray();
            rng.Shuffle(spots);
            foreach (var marker in spots.Take(reward.Count))
            {
                int roll = rng.Next(weight);
                foreach (var choice in pool)
                    if ((roll -= choice.Weight) < 0)
                    {
                        yield return new(marker, choice, reward.Kind);
                        break;
                    }
            }
        }
    }

    public static async Task Entered(Player player)
    {
        if (!TempleRun.IsTemple(player) || player.Layout.Level is not { } level) return;
        var state = Areas.GetOrCreateValue(player.Instance);
        await state.Gate.WaitAsync();
        try
        {
            var run = MapRunOf(player)!;
            foreach (var (spot, choice, kind) in Plan(level, run.Area.Level, player.Seed, LeagueFor(player).HardMode))
            {
                if (choice.Chest is { } chest)
                {
                    await Present(player, state, new(spot, chest, kind));
                    continue;
                }
                // SpawnAt keeps its own guards, opened state and presentation for late joiners.
                string key = $"Incursion.strongbox.{spot.X}.{spot.Y}";
                if (!player.Instance.SetState(key)) continue;
                var request = new MapStrongboxes.SpawnRequest(spot.X, spot.Y, null, run.Area.Level, run.Mods)
                    { TypeId = choice.Box, Unique = choice.Unique };
                if (await MapStrongboxes.SpawnAt(player, [request], AreaRng(player)) == 0) player.Instance.ClearState(key);
            }
            if (Bomb is { } bomb)
                foreach (var at in level.RoomObjects.Where(m => m.Type == BombChest))
                    await Present(player, state, new(at, bomb, "Bomb"));
            if (QuestObjectTypes.Find(Door) is { } door && QuestObject.CanSerialize(door.Components))
                foreach (var at in level.TileQuestObjects.Where(m => m.Type == Door))
                    await Present(player, state, new(at, door with { Model = at.Model }, "Door"));
            foreach (var at in level.RoomObjects.Where(m => TempleSacrifice.Altar(m.Type)))
                await Present(player, state, new(at, new(at.Type, ["Positioned", "BaseEvents", "Animated", "InteractionAction",
                    "Transitionable", "MinimapIcon"], 2, 4, false, null), "Sacrifice"));
            foreach (var (at, info, currency) in TempleDevices.Plan(level))
                if (!player.Instance.ChestOpened(at.X, at.Y)) await Present(player, state, new(at, info, currency));
        }
        finally { state.Gate.Release(); }
    }

    static async Task Present(Player player, State state, Cache cache)
    {
        var at = cache.Marker;
        var info = cache.Chest;
        bool opened = player.Instance.ChestOpened(at.X, at.Y);
        string key = $"Incursion.chest.{at.X}.{at.Y}";
        if (!uint.TryParse(player.Instance.ContentState.GetValueOrDefault(key), out uint id) || !player.Area.Objects.Has(id))
        {
            id = player.TakeObjectId();
            var obj = new QuestObject(at.X, at.Y, info.Components, at.Rotation, float.IsNaN(at.Z) ? null : at.Z,
                info.Model, TransitionState: (byte)(opened ? info.States : 1), Opened: opened, Blocked: cache.Kind == "Door" && !opened)
                { InteractionFlags = (byte)(cache.Kind is "Door" or "Explosives" && !opened ? 1 : 0) };
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(info.Type), obj.Blob()), $"{info.Type} at ({at.X}, {at.Y})", wake: true, awaitBirth: false)) return;
            player.Instance.ContentState[key] = id.ToString();
        }
        if (!opened) state.Closed[id] = cache;
        if (cache.Kind == "Door") BlockDoor(player, id, at, opened);
        else if (info.Blocking) player.SetObjectBlocker(id, at.X, at.Y, info.Size, info.ActorOrChest,
            collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(info.Type));
    }

    static void BlockDoor(Player player, uint id, PlacedTileObject at, bool opened)
    {
        if (opened)
        {
            player.RemoveBlocker(id);
            player.DoorBarriers.Remove(id);
            player.SightDoorBarriers.Remove(id);
        }
        else if (ServerLevels.ModelWalkCells(at.Model, at.X, at.Y, at.Rotation) is { Count: > 0 } cells)
        {
            player.DoorBarriers[id] = cells;
            player.SightDoorBarriers[id] = ServerLevels.ModelSightCells(at.Model, at.X, at.Y, at.Rotation);
        }
        else player.SetBlocker(id, at.X, at.Y, 4);
        player.UpdateBarrier();
    }

    // IncursionTempleRules (0x14172ade0, 0x14172afb0) listens to the bag, cursor and expanded
    // inventory for IncursionBomb. The client enables targeting on untransitioned doors only while held.
    static readonly byte[] Bags = [PlayerInventories.MainInventory, PlayerInventories.Cursor, PlayerInventories.ExpandedInventory];
    static IEnumerable<(byte Row, uint Id)> Kegs(Player player)
    {
        if (ItemsFor(player).Find(Keg) is not { Supported: true } keg) yield break;
        var items = ItemsOf(player);
        foreach (byte row in Bags)
            foreach (var entry in items.Items(row))
                if (entry.Item.TypeHash == keg.Hash && !items.IsOffered(entry.Id)) yield return (row, entry.Id);
    }

    // ClientStrings.IncursionBombDescription: unused kegs drop on the ground upon leaving the Temple.
    public static async Task DropKegs(Player player, string reason)
    {
        if (!TempleRun.IsTemple(player)) return;
        var instance = player.Instance;
        List<(uint Id, WorldItemObject Item, string Log)> placed = [];
        var at = player.Walk.Position(AreaTime(player));
        foreach (var (row, itemId) in Kegs(player))
        {
            if (ItemsOf(player).Remove(row, itemId) is not { } item) continue;
            var ground = new WorldItemObject(at.X, at.Y, item.Item);
            placed.Add((instance.Ground.Add(ground, player), ground, "Flashpowder Keg dropped on leaving"));
        }
        if (placed.Count > 0)
            await IncursionEncounter.PresentRewards(player, placed);
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance) return false;
        if (!Areas.TryGetValue(instance, out var state))
        {
            // Hot reload preserves area objects but drops the module's interaction bindings.
            if (!TempleRun.IsTemple(player)) return false;
            await Entered(player);
            if (!Areas.TryGetValue(instance, out state)) return false;
        }
        if (!state.Closed.TryGetValue(use.TargetId, out var cache)) return false;
        var at = cache.Marker;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !await WorldOf(player).WalkUpTo(at.X, at.Y, cache.Chest.Size, requestedAt)) return true;
        await state.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.Instance != instance || player.PlayerLife == 0) return true;
            if (cache.Kind is "Door" or "Explosives")
            {
                uint id = use.TargetId;
                if (!state.Closed.ContainsKey(id) || instance.ChestOpened(at.X, at.Y)) return true;
                var (row, itemId) = Kegs(player).FirstOrDefault();
                var items = ItemsOf(player);
                if (itemId == 0 || items.Remove(row, itemId) is not { } spent)
                {
                    await PlayerOf(player).Tell(cache.Kind == "Door" ? "You need a Flashpowder Keg to destroy this wall."
                        : "You need a Flashpowder Keg to open this Sealed Coffer.");
                    return true;
                }
                if (!instance.OpenChest(at.X, at.Y))
                {
                    items.Put(row, spent);
                    return true;
                }
                state.Closed.TryRemove(id, out _);
                if (cache.Kind == "Door")
                    foreach (var member in instance.PlayersExcept(player.Id).Prepend(player))
                        if (member.Instance == instance) BlockDoor(member, id, at, true);
                var drops = cache.Kind == "Door" ? null : Commit(player, cache);
                await IncursionEncounter.Delivered(player, Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                    items.NextRevision(row), [itemId], []), "Place Explosives"));
                int index = QuestObject.TransitionableIndex(cache.Chest.Components);
                await IncursionEncounter.EndRecord(player, id, "Flashpowder Keg detonates", InstanceEntities.TransitionableUpdate(id, (byte)index, 2));
                if (drops is null) await IncursionEncounter.EndRecord(player, id, change: InstanceEntities.BlockageUpdate(id, false));
                else await ShowDrops(player, drops);
                return true;
            }
            if (cache.Kind is "Sacrifice" or VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt
                && !TempleDevices.ActiveOwner(player))
            {
                await PlayerOf(player).Tell("You must be the map owner to do this."); // ClientStrings ItemErrorNotTheMapOwner
                return true;
            }
            if (cache.Kind == "Sacrifice")
            {
                await TempleSacrifice.Open(player, use.TargetId, at, cache.Chest.Size);
                return true;
            }
            if (cache.Kind is VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt)
            {
                await TempleDevices.Open(player, use.TargetId, at, cache.Chest.Size, cache.Kind);
                return true;
            }
            if (!state.Closed.TryRemove(use.TargetId, out _) || !instance.OpenChest(at.X, at.Y)) return true;
            var placed = Commit(player, cache);
            await IncursionEncounter.EndRecord(player, use.TargetId, $"0x01bd chest 0x{use.TargetId:x} opened by 0x{player.Id:x}",
                InstanceProtocol.ChestUpdate(use.TargetId, opened: true, openerId: player.Id));
            await ShowDrops(player, placed);
        }
        finally { state.Gate.Release(); }
        return true;
    }

    // IncursionUniqueUpgradeComponents.BaseUnique -> Words.Text, keyed by the matching Vial family.
    static readonly Dictionary<string, string> RoomUniques = new()
    {
        ["BossMinion"] = "Coward's Chains", ["BossFire"] = "Story of the Vaal", ["BossLightning"] = "Dance of the Offered",
        ["Poison"] = "Apep's Slumber", ["Trap"] = "Architect's Hand", ["Healing"] = "Mask of the Spirit Drinker",
    };

    // The claim and every ground item must survive a failed inventory, chest or drop packet.
    // Keep the opener as the allocator even when a party member publishes the animation and loot.
    static List<(uint Id, WorldItemObject Item, string Log)> Commit(Player player, Cache cache)
    {
        List<(uint Id, WorldItemObject Item, string Log)> placed = [];
        var at = (cache.Marker.X, cache.Marker.Y);
        void Drop(Item item)
        {
            var cell = player.Layout.Near(at);
            var ground = new WorldItemObject(cell.X, cell.Y, item);
            uint id = player.Instance.Ground.Add(ground, player);
            placed.Add((id, ground, $"{cache.Chest.Type} 0x{id:x} at ({cell.X}, {cell.Y})"));
        }

        int level = MapRunOf(player)!.Area.Level;
        List<Item>? special = null;
        if (cache.Kind == "Bomb")
        {
            special = [];
            if (ItemsFor(player).Find(Keg) is { Supported: true } keg) special.Add(ItemCatalog.Create(keg));
        }
        else if (RoomUniques.TryGetValue(cache.Kind, out string? name))
        {
            special = [];
            var rng = AreaRng(player);
            var catalog = ItemsFor(player);
            var uniques = UniquesFor(player);
            // [ESTIMATE] Roomba's six T3 samples total 446 uniques in 1,647 chests.
            // No separate Ruthless rate is known. A failed roll there can yield a Sacrifice
            // fragment instead of equipment with Incursion modifiers.
            bool named = false;
            if (rng.Next(1647) < 446 && uniques.Find(name) is { } definition
                && catalog.Find(definition.BaseTypeId) is { Supported: true } type && type.DropLevel <= level
                && uniques.Create(definition with { ItemLevel = (byte)level }, rng) is { } unique)
            {
                var item = UniqueCatalog.WithUniqueSockets(unique, type, catalog, rng, naturalDropSockets: true);
                special.Add(item with { Identified = false });
                named = true;
            }
            if (!LeagueFor(player).HardMode)
            {
                special.AddRange(IncursionRares.Room(player, cache.Kind, !named, level, rng));
            }
            else if (!named)
            {
                var fragments = Enumerable.Range(1, 4)
                    .Select(i => catalog.Find($"Metadata/Items/MapFragments/CurrencyVaalFragment1_{i}"))
                    .Where(t => t is { Supported: true } && t.DropLevel <= level).ToArray();
                if (fragments.Length > 0) special.Add(ItemCatalog.Create(fragments[rng.Next(fragments.Length)]!));
            }
        }
        else if (cache.Kind == "Storm")
        {
            special = [];
            if (DropsFor(player).UniqueDrop(level, AreaRng(player)) is { } unique)
                special.Add(unique.Item with { ItemLevel = (byte)level, Identified = false });
        }
        else
            foreach (var prize in ItemDrops.Stacked(TempleLoot.Roll(player, cache.Chest.Type, cache.Kind, level, at)))
                Drop(prize.Item);
        if (special is not null)
        {
            var catalog = ItemsFor(player);
            var drops = new List<ItemDrops.Drop>();
            var untyped = new List<Item>();
            foreach (var item in special)
                if (catalog.ByHash(item.TypeHash) is { } type) drops.Add(new(item, type));
                else untyped.Add(item);
            GameEvents.RunChestDrops(player, "chest", cache.Chest.Type, drops);
            foreach (var prize in ItemDrops.Stacked(drops)) Drop(prize.Item);
            foreach (var item in untyped) Drop(item);
        }
        return placed;
    }

    static Task ShowDrops(Player player, List<(uint Id, WorldItemObject Item, string Log)> placed) =>
        IncursionEncounter.PresentRewards(player, placed, ChestAnimations.ChestDropDelaySeconds);

    static readonly (uint Stat, string Suffix)[] Vials =
    [
        (Stat.MapIncursionBossChanceToDropTrapVialPct, "Trap"),
        (Stat.MapIncursionBossChanceToDropHealingVialPct, "Healing"),
        (Stat.MapIncursionBossChanceToDropPoisonVialPct, "Poison"),
        (Stat.MapIncursionBossChanceToDropLightningVialPct, "Lightning"),
        (Stat.MapIncursionBossChanceToDropFireVialPct, "Fire"),
        (Stat.MapIncursionBossChanceToDropMinionVialPct, "Minion"),
        (Stat.MapIncursionBossChanceToDropFlaskVialPct, "BossFlask"),
        (Stat.MapIncursionBossChanceToDropJewelVialPct, "BossJewel"),
        (Stat.MapIncursionBossChanceToDropAmuletVialPct, "BossAmulet"),
    ];

    public static void Drops(DropRoll roll)
    {
        if (!TempleRun.IsTemple(roll.Player) || MapRunOf(roll.Player) is not { } run) return;
        int level = run.Area.Level;
        if (Omnitect.IsArchitect(roll.Monster.VarietyId))
        {
            // Only the normal descriptions of the three sacrifice rooms promise Ahuana's extra unique.
            if (roll.Monster.VarietyId == "Metadata/Monsters/VaalArchitect/TempleVaalArchitect2_"
                && !LeagueFor(roll.Player).HardMode
                && DropsFor(roll.Player).UniqueDrop(level, AreaRng(roll.Player)) is { } unique)
                roll.Made.Add(unique.Item);
            if (run.Mods.Get(Stat.MapArchitectsDropsAdditionalMapCurrency) > 0
                && run.Mods.Get(Stat.MapDisableScarabDrops) <= 0
                && DropsFor(roll.Player).Scarab(AreaRng(roll.Player), level, run.Mods) is { } scarab)
                roll.Made.Add(scarab.Item);
            return;
        }
        if (roll.Monster.VarietyId != Omnitect.Boss) return;
        IncursionRares.Omnitect(roll, run);
        var rng = AreaRng(roll.Player);
        if (level >= 80)
        {
            RollBossAspect(roll, level);

            // About one in 46 belts has two implicits. The first is a property of the unique itself.
            roll.AddTransform(drops =>
            {
                for (int i = 0; i < drops.Count; i++)
                {
                    var drop = drops[i];
                    if (drop.Type.Id != "Metadata/Items/Belts/Belt4"
                        || UniquesFor(roll.Player).NameOf(drop.Item) != "String of Servitude") continue;
                    if (rng.Next(46) == 0)
                        drops[i] = drop with { Item = VaalCorruption.TwoCorruptedImplicits(
                            ItemsFor(roll.Player), RollsFor(roll.Player), drop.Type, drop.Item, rng) };
                    break;
                }
            });
        }

        // [ESTIMATE] One bonus roll. All nine tier-three stats sum to 9932. At a scale of 100000
        // a typical mix gives a few percent (45/1623 observed). Unlike primary Vials, room bonuses
        // were also recorded below area level 50 (Roomba 556, 620, 622 and 661).
        const string prefix = "Metadata/Items/Currency/CurrencyIncursionVial";
        int choice = rng.Next(Math.Max(100000, Vials.Sum(v => run.Mods.Get(v.Stat))));
        foreach (var (stat, suffix) in Vials)
            if ((choice -= run.Mods.Get(stat)) < 0)
            {
                if (ItemsFor(roll.Player).Find(prefix + suffix) is { Supported: true } type)
                    roll.Items.Add(type.Id);
                return;
            }
    }
}
